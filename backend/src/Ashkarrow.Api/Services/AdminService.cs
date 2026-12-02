using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Infrastructure;

namespace Ashkarrow.Api.Services;

public record PlayerSummary(Guid AccountId, string Username, string Role, bool Online, DateTime CreatedAt, DateTime? LastSeenAt,
    Guid? CharacterId, bool? Alive, Vec3? Position, long Wallet, long Bank, bool Banned);
public record PunishmentDto(string Type, Guid Id, string Reason, Guid? IssuedById, DateTime IssuedAt, DateTime? ExpiresAt, DateTime? RevokedAt);
public record AuditDto(long Id, DateTime At, Guid? ActorAccountId, string ActorName, string Action, Guid? TargetAccountId, string? TargetType, string? TargetId, string Details);

public static class AdminCommandTypes
{
    public const string Teleport = "teleport", Revive = "revive", Heal = "heal", Spectate = "spectate", Kick = "kick",
        Invisible = "invisible", Invincible = "invincible";
}

public class AdminService(GameDb db, TimeProvider clock, AuditService audit, BanService bans, InventoryService inventory)
{
    DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<IReadOnlyList<PlayerSummary>> ListPlayersAsync(bool? online, string? search, int skip, int take, CancellationToken ct)
    {
        var q = db.Accounts.AsNoTracking().AsQueryable();
        if (online is { } o) q = q.Where(a => a.IsOnline == o);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToUpperInvariant();
            q = q.Where(a => a.NormalizedUsername.Contains(s));
        }
        var accounts = await q.OrderBy(a => a.Username).Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 200)).ToListAsync(ct);
        var ids = accounts.Select(a => a.Id).ToList();
        var chars = await db.Characters.AsNoTracking().Where(c => ids.Contains(c.AccountId)).ToDictionaryAsync(c => c.AccountId, ct);
        var banned = await db.Bans.AsNoTracking()
            .Where(b => ids.Contains(b.AccountId) && b.RevokedAt == null && (b.ExpiresAt == null || b.ExpiresAt > Now))
            .Select(b => b.AccountId).Distinct().ToListAsync(ct);
        return accounts.Select(a =>
        {
            chars.TryGetValue(a.Id, out var c);
            return new PlayerSummary(a.Id, a.Username, a.Role, a.IsOnline, a.CreatedAt, a.LastSeenAt, c?.Id, c?.Alive,
                c is null ? null : new Vec3(c.PosX, c.PosY, c.PosZ), a.Wallet, a.Bank, banned.Contains(a.Id));
        }).ToList();
    }

    public async Task<PlayerSummary> GetPlayerAsync(Guid accountId, CancellationToken ct) =>
        (await ListPlayersFilteredAsync(accountId, ct)) ?? throw GameException.NotFound("Player");

    async Task<PlayerSummary?> ListPlayersFilteredAsync(Guid id, CancellationToken ct)
    {
        var a = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return null;
        var c = await db.Characters.AsNoTracking().FirstOrDefaultAsync(x => x.AccountId == id, ct);
        var banned = await bans.ActiveBanAsync(id, ct) is not null;
        return new PlayerSummary(a.Id, a.Username, a.Role, a.IsOnline, a.CreatedAt, a.LastSeenAt, c?.Id, c?.Alive,
            c is null ? null : new Vec3(c.PosX, c.PosY, c.PosZ), a.Wallet, a.Bank, banned);
    }

    public async Task<ContainerDto> InventoryAsync(Guid accountId, CancellationToken ct)
    {
        var c = await db.Characters.AsNoTracking().FirstOrDefaultAsync(x => x.AccountId == accountId, ct) ?? throw GameException.NotFound("Character");
        return await inventory.GetContainerAsync(c.InventoryContainerId, ct);
    }

    /// <summary>Staff may only act on accounts of strictly lower rank (Owner excepted for self-service).</summary>
    async Task<Account> TargetBelowAsync(StaffUser actor, Guid targetId, CancellationToken ct)
    {
        var target = await db.Accounts.FirstOrDefaultAsync(a => a.Id == targetId, ct) ?? throw GameException.NotFound("Player");
        var targetRank = (await db.Roles.AsNoTracking().FirstAsync(r => r.Name == target.Role, ct)).Rank;
        if (target.Id != actor.Account.Id && targetRank >= actor.Role.Rank)
            throw GameException.Forbidden("insufficient_rank", "Cannot act on staff of equal or higher rank.");
        return target;
    }

    public async Task<PunishmentDto> BanAsync(StaffUser actor, Guid targetId, string reason, double? hours, CancellationToken ct)
    {
        var target = await TargetBelowAsync(actor, targetId, ct);
        if (target.Id == actor.Account.Id) throw GameException.Invalid("self", "Cannot ban yourself.");
        if (string.IsNullOrWhiteSpace(reason)) throw GameException.Invalid("reason_required", "A reason is required.");
        if (hours is <= 0) throw GameException.Invalid("invalid_duration", "Duration must be positive (omit for permanent).");
        var ban = new Ban
        {
            AccountId = target.Id, Reason = reason.Trim(), IssuedById = actor.Account.Id, IssuedAt = Now,
            ExpiresAt = hours is { } h ? Now.AddHours(h) : null,
        };
        db.Bans.Add(ban);
        QueueCommand(actor, target.Id, AdminCommandTypes.Kick, new { reason = $"Banned: {ban.Reason}" });
        audit.Log(actor.Actor, "player.ban", target.Id, "account", target.Id.ToString(), new { reason, hours, permanent = hours is null });
        await db.SaveChangesAsync(ct);
        return new PunishmentDto("ban", ban.Id, ban.Reason, ban.IssuedById, ban.IssuedAt, ban.ExpiresAt, null);
    }

    public async Task UnbanAsync(StaffUser actor, Guid targetId, CancellationToken ct)
    {
        await TargetBelowAsync(actor, targetId, ct);
        var active = await db.Bans.Where(b => b.AccountId == targetId && b.RevokedAt == null).ToListAsync(ct);
        foreach (var b in active) { b.RevokedAt = Now; b.RevokedById = actor.Account.Id; }
        audit.Log(actor.Actor, "player.unban", targetId, "account", targetId.ToString(), new { revoked = active.Count });
        await db.SaveChangesAsync(ct);
    }

    public async Task KickAsync(StaffUser actor, Guid targetId, string reason, CancellationToken ct)
    {
        var target = await TargetBelowAsync(actor, targetId, ct);
        db.Kicks.Add(new Kick { AccountId = target.Id, Reason = reason, IssuedById = actor.Account.Id, IssuedAt = Now });
        QueueCommand(actor, target.Id, AdminCommandTypes.Kick, new { reason });
        audit.Log(actor.Actor, "player.kick", target.Id, "account", target.Id.ToString(), new { reason });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<PunishmentDto>> PunishmentsAsync(Guid accountId, CancellationToken ct)
    {
        var bansList = await db.Bans.AsNoTracking().Where(b => b.AccountId == accountId).ToListAsync(ct);
        var kicks = await db.Kicks.AsNoTracking().Where(k => k.AccountId == accountId).ToListAsync(ct);
        return bansList.Select(b => new PunishmentDto("ban", b.Id, b.Reason, b.IssuedById, b.IssuedAt, b.ExpiresAt, b.RevokedAt))
            .Concat(kicks.Select(k => new PunishmentDto("kick", k.Id, k.Reason, k.IssuedById, k.IssuedAt, null, null)))
            .OrderByDescending(p => p.IssuedAt).ToList();
    }

    public async Task SetRoleAsync(StaffUser actor, Guid targetId, string roleName, CancellationToken ct)
    {
        var target = await TargetBelowAsync(actor, targetId, ct);
        if (target.Id == actor.Account.Id) throw GameException.Invalid("self", "Cannot change your own role.");
        var role = await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Name == roleName, ct) ?? throw GameException.NotFound("Role");
        if (role.Rank >= actor.Role.Rank)
            throw GameException.Forbidden("insufficient_rank", "Can only assign roles below your own.");
        var before = target.Role;
        target.Role = role.Name;
        target.Version++;
        audit.Log(actor.Actor, "player.role", target.Id, "account", target.Id.ToString(), new { from = before, to = role.Name });
        await db.SaveChangesAsync(ct);
    }

    void QueueCommand(StaffUser actor, Guid target, string type, object payload) =>
        db.AdminCommands.Add(new AdminCommand
        {
            TargetAccountId = target, Type = type, PayloadJson = Json.Serialize(payload), IssuedById = actor.Account.Id, IssuedAt = Now,
        });

    /// <summary>
    /// In-game actions. Persistent effects (position, vitals) are applied to the database immediately so they survive
    /// even if the player is offline; the dedicated server receives the command to apply it to the live pawn.
    /// </summary>
    public async Task<Guid> IssueCommandAsync(StaffUser actor, Guid targetId, string type, Vec3? position, bool? enabled, CancellationToken ct)
    {
        var target = await TargetBelowAsync(actor, targetId, ct);
        var needs = type switch
        {
            AdminCommandTypes.Teleport or AdminCommandTypes.Revive or AdminCommandTypes.Heal or AdminCommandTypes.Spectate => Permissions.PlayersCommands,
            AdminCommandTypes.Invisible or AdminCommandTypes.Invincible => Permissions.AdminModes,
            _ => throw GameException.Invalid("unknown_command", $"Unknown command '{type}'."),
        };
        if (!actor.Has(needs)) throw GameException.Forbidden("missing_permission", $"Permission '{needs}' required.");
        if (type is AdminCommandTypes.Invisible or AdminCommandTypes.Invincible && target.Id != actor.Account.Id && actor.Role.Name != RoleNames.Owner)
            throw GameException.Forbidden("self_only", "Admin modes can only be toggled on yourself.");

        var character = await db.Characters.FirstOrDefaultAsync(c => c.AccountId == target.Id, ct);
        object payload = new { };
        switch (type)
        {
            case AdminCommandTypes.Teleport:
                if (position is null) throw GameException.Invalid("position_required", "Position required.");
                if (character is null) throw GameException.NotFound("Character");
                character.PosX = position.X; character.PosY = position.Y; character.PosZ = position.Z;
                character.TeleportAllowedUntil = Now.AddMinutes(2);
                character.Version++;
                payload = new { position };
                break;
            case AdminCommandTypes.Revive:
                if (character is null) throw GameException.NotFound("Character");
                if (character.Alive) throw GameException.Conflict("not_dead", "Character is alive.");
                CharacterService.ResetVitals(character);
                character.TeleportAllowedUntil = Now.AddMinutes(2);
                character.Version++;
                break;
            case AdminCommandTypes.Heal:
                if (character is null) throw GameException.NotFound("Character");
                if (!character.Alive) throw GameException.Conflict("dead", "Use revive for dead characters.");
                CharacterService.ResetVitals(character);
                character.Version++;
                break;
            case AdminCommandTypes.Spectate:
                payload = new { spectatorAccountId = actor.Account.Id };
                break;
            case AdminCommandTypes.Invisible:
            case AdminCommandTypes.Invincible:
                payload = new { enabled = enabled ?? true };
                break;
        }
        var cmd = new AdminCommand
        {
            TargetAccountId = type == AdminCommandTypes.Spectate ? actor.Account.Id : target.Id,
            Type = type, PayloadJson = Json.Serialize(type == AdminCommandTypes.Spectate ? new { targetAccountId = target.Id } : payload),
            IssuedById = actor.Account.Id, IssuedAt = Now,
        };
        db.AdminCommands.Add(cmd);
        audit.Log(actor.Actor, $"player.{type}", target.Id, "account", target.Id.ToString(), payload);
        await db.SaveChangesAsync(ct);
        return cmd.Id;
    }

    public async Task<IReadOnlyList<Guid>> GiveItemAsync(StaffUser actor, Guid targetId, string definitionId, int quantity, CancellationToken ct)
    {
        await TargetBelowAsync(actor, targetId, ct);
        var c = await db.Characters.AsNoTracking().FirstOrDefaultAsync(x => x.AccountId == targetId, ct) ?? throw GameException.NotFound("Character");
        var items = await inventory.CreateItemsAsync(definitionId, quantity, c.InventoryContainerId, "admin", ct);
        audit.Log(actor.Actor, "player.item_give", targetId, "item", definitionId, new { quantity, items = items.Select(i => i.Id) });
        await db.SaveChangesAsync(ct);
        return items.Select(i => i.Id).ToList();
    }

    public async Task RemoveItemAsync(StaffUser actor, Guid targetId, Guid itemId, int? quantity, CancellationToken ct)
    {
        await TargetBelowAsync(actor, targetId, ct);
        var c = await db.Characters.AsNoTracking().FirstOrDefaultAsync(x => x.AccountId == targetId, ct) ?? throw GameException.NotFound("Character");
        var item = await db.Items.FirstOrDefaultAsync(i => i.Id == itemId && i.ContainerId == c.InventoryContainerId, ct) ?? throw GameException.NotFound("Item");
        var qty = Math.Clamp(quantity ?? item.Quantity, 1, item.Quantity);
        item.Quantity -= qty;
        item.Version++;
        if (item.Quantity == 0) db.Items.Remove(item);
        audit.Log(actor.Actor, "player.item_remove", targetId, "item", itemId.ToString(), new { item.DefinitionId, removed = qty });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AuditDto>> AuditAsync(Guid? targetAccountId, string? action, int take, CancellationToken ct)
    {
        var q = db.AuditLogs.AsNoTracking().AsQueryable();
        if (targetAccountId is { } t) q = q.Where(l => l.TargetAccountId == t);
        if (!string.IsNullOrWhiteSpace(action)) q = q.Where(l => l.Action.StartsWith(action));
        return await q.OrderByDescending(l => l.Id).Take(Math.Clamp(take, 1, 1000))
            .Select(l => new AuditDto(l.Id, l.At, l.ActorAccountId, l.ActorName, l.Action, l.TargetAccountId, l.TargetType, l.TargetId, l.Details))
            .ToListAsync(ct);
    }
}
