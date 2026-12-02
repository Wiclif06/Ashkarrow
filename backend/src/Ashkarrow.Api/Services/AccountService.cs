using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Infrastructure;

namespace Ashkarrow.Api.Services;

public record AuthResult(string Token, Guid AccountId, string Username, string Role);

public partial class AccountService(
    GameDb db, TimeProvider clock, AuditService audit, BanService bans, TokenService tokens,
    IOptions<BootstrapOptions> bootstrap, ILogger<AccountService> log)
{
    static readonly PasswordHasher<Account> Hasher = new();

    [GeneratedRegex("^[A-Za-z0-9_-]{3,24}$")]
    private static partial Regex UsernameRegex();

    public async Task<AuthResult> RegisterAsync(string username, string password, CancellationToken ct)
    {
        username = username?.Trim() ?? "";
        if (!UsernameRegex().IsMatch(username))
            throw GameException.Invalid("invalid_username", "Username must be 3-24 characters: letters, digits, _ or -.");
        if (password is null || password.Length < 10 || password.Length > 128)
            throw GameException.Invalid("weak_password", "Password must be 10-128 characters.");

        var normalized = username.ToUpperInvariant();
        if (await db.Accounts.AnyAsync(a => a.NormalizedUsername == normalized, ct))
            throw GameException.Conflict("username_taken", "Username already in use.");

        var settings = await db.Settings.AsNoTracking().FirstAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var account = new Account
        {
            Username = username, NormalizedUsername = normalized, CreatedAt = now, LastLoginAt = now,
            Wallet = settings.StartingWallet,
        };
        account.PasswordHash = Hasher.HashPassword(account, password);
        db.Accounts.Add(account);
        db.WalletTransactions.Add(new WalletTransaction
        {
            AccountId = account.Id, At = now, Amount = settings.StartingWallet, BalanceAfter = settings.StartingWallet,
            Kind = "starting_funds",
        });
        audit.Log(new Actor(account.Id, username), "account.register", account.Id, "account", account.Id.ToString());
        ApplyBootstrap(account);
        await db.SaveChangesAsync(ct);
        return new AuthResult(tokens.Issue(account), account.Id, account.Username, account.Role);
    }

    public async Task<AuthResult> LoginAsync(string username, string password, CancellationToken ct)
    {
        var normalized = (username ?? "").Trim().ToUpperInvariant();
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.NormalizedUsername == normalized, ct);
        var verify = account is null ? PasswordVerificationResult.Failed : Hasher.VerifyHashedPassword(account, account.PasswordHash, password ?? "");
        if (account is null || verify == PasswordVerificationResult.Failed)
            throw new GameException(401, "invalid_credentials", "Invalid username or password.");

        if (await bans.ActiveBanAsync(account.Id, ct) is { } ban)
            throw GameException.Forbidden("banned",
                ban.ExpiresAt is null ? $"Permanently banned: {ban.Reason}" : $"Banned until {ban.ExpiresAt:u}: {ban.Reason}");

        if (verify == PasswordVerificationResult.SuccessRehashNeeded)
            account.PasswordHash = Hasher.HashPassword(account, password!);
        account.LastLoginAt = clock.GetUtcNow().UtcDateTime;
        ApplyBootstrap(account);
        await db.SaveChangesAsync(ct);
        return new AuthResult(tokens.Issue(account), account.Id, account.Username, account.Role);
    }

    /// <summary>Promotes the configured bootstrap account to Owner (on startup and on every login).</summary>
    public async Task EnsureBootstrapOwnerAsync(CancellationToken ct)
    {
        if (bootstrap.Value.OwnerAccountId is not { } id) return;
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null)
        {
            log.LogWarning("Bootstrap owner {AccountId} does not exist yet; it will be promoted when it is created.", id);
            return;
        }
        if (ApplyBootstrap(account)) await db.SaveChangesAsync(ct);
    }

    bool ApplyBootstrap(Account account)
    {
        if (bootstrap.Value.OwnerAccountId != account.Id || account.Role == RoleNames.Owner) return false;
        var previous = account.Role;
        account.Role = RoleNames.Owner;
        audit.Log(Actor.System, "role.bootstrap_owner", account.Id, "account", account.Id.ToString(),
            new { from = previous, to = RoleNames.Owner, source = "Bootstrap:OwnerAccountId" });
        log.LogWarning("Account {Username} ({AccountId}) promoted to Owner via bootstrap configuration.", account.Username, account.Id);
        return true;
    }
}
