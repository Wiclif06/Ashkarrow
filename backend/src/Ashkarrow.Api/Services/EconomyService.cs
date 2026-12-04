using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Infrastructure;

namespace Ashkarrow.Api.Services;

public record BalanceDto(Guid AccountId, long Wallet, long Bank);
public record TransactionDto(long Id, DateTime At, string Account, long Amount, long BalanceAfter, string Kind, string Reference);
public record TradeResult(long Wallet, long Price, IReadOnlyList<Guid> ItemIds);

/// <summary>Virtual-currency economy. Every balance change writes a ledger row in the same transaction.</summary>
public class EconomyService(GameDb db, TimeProvider clock, Idempotency idempotency, AuditService audit, InventoryService inventory)
{
    DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<BalanceDto> BalanceAsync(Guid accountId, CancellationToken ct)
    {
        var a = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == accountId, ct) ?? throw GameException.NotFound("Account");
        return new BalanceDto(a.Id, a.Wallet, a.Bank);
    }

    public async Task<IReadOnlyList<TransactionDto>> HistoryAsync(Guid accountId, int take, CancellationToken ct) =>
        await db.WalletTransactions.AsNoTracking().Where(t => t.AccountId == accountId)
            .OrderByDescending(t => t.Id).Take(Math.Clamp(take, 1, 500))
            .Select(t => new TransactionDto(t.Id, t.At, t.Account, t.Amount, t.BalanceAfter, t.Kind, t.Reference))
            .ToListAsync(ct);

    void Apply(Account a, string which, long amount, string kind, string reference)
    {
        if (which == "bank")
        {
            if (a.Bank + amount < 0) throw GameException.Conflict("insufficient_funds", "Insufficient bank balance.");
            a.Bank += amount;
        }
        else
        {
            if (a.Wallet + amount < 0) throw GameException.Conflict("insufficient_funds", "Insufficient funds.");
            a.Wallet += amount;
        }
        a.Version++;
        db.WalletTransactions.Add(new WalletTransaction
        {
            At = Now, AccountId = a.Id, Account = which, Amount = amount, BalanceAfter = which == "bank" ? a.Bank : a.Wallet,
            Kind = kind, Reference = reference.Length > 200 ? reference[..200] : reference,
        });
    }

    async Task<Account> AccountAsync(Guid id, CancellationToken ct) =>
        await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw GameException.NotFound("Account");

    public Task<BalanceDto> BankAsync(string operationId, Guid accountId, long amount, bool deposit, CancellationToken ct) =>
        idempotency.RunAsync(operationId, deposit ? "bank.deposit" : "bank.withdraw", async () =>
        {
            if (amount <= 0) throw GameException.Invalid("invalid_amount", "Amount must be positive.");
            var a = await AccountAsync(accountId, ct);
            Apply(a, "wallet", deposit ? -amount : amount, deposit ? "bank_deposit" : "bank_withdraw", "");
            Apply(a, "bank", deposit ? amount : -amount, deposit ? "bank_deposit" : "bank_withdraw", "");
            return new BalanceDto(a.Id, a.Wallet, a.Bank);
        }, ct);

    public Task<BalanceDto> TransferAsync(string operationId, Guid fromAccountId, Guid toAccountId, long amount, string reason, CancellationToken ct) =>
        idempotency.RunAsync(operationId, "money.transfer", async () =>
        {
            if (amount <= 0) throw GameException.Invalid("invalid_amount", "Amount must be positive.");
            if (fromAccountId == toAccountId) throw GameException.Invalid("same_account", "Cannot transfer to yourself.");
            var from = await AccountAsync(fromAccountId, ct);
            var to = await AccountAsync(toAccountId, ct);
            Apply(from, "wallet", -amount, "transfer_out", $"to {to.Username}: {reason}");
            Apply(to, "wallet", amount, "transfer_in", $"from {from.Username}: {reason}");
            return new BalanceDto(from.Id, from.Wallet, from.Bank);
        }, ct);

    /// <summary>Contract/event rewards paid by the game server.</summary>
    public Task<BalanceDto> RewardAsync(string operationId, Guid accountId, long amount, string reason, CancellationToken ct) =>
        idempotency.RunAsync(operationId, "money.reward", async () =>
        {
            if (amount <= 0 || amount > 1_000_000) throw GameException.Invalid("invalid_amount", "Invalid amount.");
            var a = await AccountAsync(accountId, ct);
            Apply(a, "wallet", amount, "reward", reason);
            return new BalanceDto(a.Id, a.Wallet, a.Bank);
        }, ct);

    /// <summary>Safe-zone merchants charge this much more than the black market for the same item.</summary>
    public const double LegalMarkup = 1.5;

    public static long LegalPrice(int blackMarketPrice) => (long)Math.Ceiling(blackMarketPrice * LegalMarkup);

    public Task<TradeResult> BuyAsync(string operationId, Guid characterId, string definitionId, int quantity, CancellationToken ct, string? market = null) =>
        idempotency.RunAsync(operationId, "trader.buy", async () =>
        {
            if (quantity is <= 0 or > 1000) throw GameException.Invalid("invalid_quantity", "Invalid quantity.");
            var c = await db.Characters.AsNoTracking().FirstOrDefaultAsync(x => x.Id == characterId && x.Alive, ct) ?? throw GameException.NotFound("Living character");
            var price = await db.TraderPrices.AsNoTracking().FirstOrDefaultAsync(p => p.ItemDefinitionId == definitionId && p.Enabled, ct)
                        ?? throw GameException.NotFound("Trader offer");
            // A zero buy price means the trader only buys the item, never sells it.
            if (price.BuyPrice <= 0) throw GameException.Conflict("not_selling", "Traders do not sell this item.");
            var total = (market == "legal" ? LegalPrice(price.BuyPrice) : price.BuyPrice) * (long)quantity;
            var a = await AccountAsync(c.AccountId, ct);
            Apply(a, "wallet", -total, "trader_buy", $"{quantity}x {definitionId}");
            var items = await inventory.CreateItemsAsync(definitionId, quantity, c.InventoryContainerId, "trader", ct);
            return new TradeResult(a.Wallet, total, items.Select(i => i.Id).ToList());
        }, ct);

    public Task<TradeResult> SellAsync(string operationId, Guid characterId, Guid itemId, int quantity, CancellationToken ct) =>
        idempotency.RunAsync(operationId, "trader.sell", async () =>
        {
            var c = await db.Characters.AsNoTracking().FirstOrDefaultAsync(x => x.Id == characterId && x.Alive, ct) ?? throw GameException.NotFound("Living character");
            var item = await db.Items.FirstOrDefaultAsync(i => i.Id == itemId && i.ContainerId == c.InventoryContainerId, ct)
                       ?? throw GameException.NotFound("Item in inventory");
            if (quantity <= 0 || quantity > item.Quantity) throw GameException.Invalid("invalid_quantity", "Invalid quantity.");
            var price = await db.TraderPrices.AsNoTracking().FirstOrDefaultAsync(p => p.ItemDefinitionId == item.DefinitionId && p.Enabled, ct)
                        ?? throw GameException.Conflict("not_buying", "Traders do not buy this item.");
            if (price.SellPrice <= 0) throw GameException.Conflict("not_buying", "Traders do not buy this item.");
            var durabilityFactor = Math.Max(0.1, item.Durability / 100);
            var total = (long)Math.Floor(price.SellPrice * quantity * durabilityFactor);
            item.Quantity -= quantity;
            item.Version++;
            if (item.Quantity == 0) db.Items.Remove(item);
            var a = await AccountAsync(c.AccountId, ct);
            Apply(a, "wallet", total, "trader_sell", $"{quantity}x {item.DefinitionId}");
            return new TradeResult(a.Wallet, total, [item.Id]);
        }, ct);

    public async Task<BalanceDto> AdminSetAsync(Guid accountId, long? wallet, long? bank, Actor actor, CancellationToken ct)
    {
        var a = await AccountAsync(accountId, ct);
        var before = new { a.Wallet, a.Bank };
        if (wallet is { } w) { if (w < 0) throw GameException.Invalid("invalid_amount", "Negative balance."); Apply(a, "wallet", w - a.Wallet, "admin_set", actor.Name); }
        if (bank is { } b) { if (b < 0) throw GameException.Invalid("invalid_amount", "Negative balance."); Apply(a, "bank", b - a.Bank, "admin_set", actor.Name); }
        audit.Log(actor, "money.admin_set", a.Id, "account", a.Id.ToString(), new { before, after = new { a.Wallet, a.Bank } });
        await db.SaveChangesAsync(ct);
        return new BalanceDto(a.Id, a.Wallet, a.Bank);
    }
}
