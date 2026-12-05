using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Infrastructure;

namespace Ashkarrow.Api.Services;

public record Vec3(double X, double Y, double Z);

public record CharacterDto(
    Guid Id, Guid AccountId, string Name, bool Alive,
    double Health, double Hunger, double Thirst, double Energy, double Stamina, double BodyTemperature,
    double BleedingRate, double Infection, Fracture Fractures,
    Vec3 Position, double Yaw, Guid InventoryContainerId, int Kills, int Deaths, string Model)
{
    public static CharacterDto From(Character c) => new(
        c.Id, c.AccountId, c.Name, c.Alive, c.Health, c.Hunger, c.Thirst, c.Energy, c.Stamina, c.BodyTemperature,
        c.BleedingRate, c.Infection, c.Fractures, new Vec3(c.PosX, c.PosY, c.PosZ), c.Yaw, c.InventoryContainerId,
        c.Kills, c.Deaths, Appearance.ModelOf(c));
}

public record JoinResult(CharacterDto Character, bool Created, bool NewPlayerProtected, IReadOnlyList<AdminCommandDto> PendingCommands);
public record AdminCommandDto(Guid Id, Guid TargetAccountId, string Type, string PayloadJson, DateTime IssuedAt);

public record CharacterStateUpdate(
    Vec3 Position, double Yaw, double Health, double Hunger, double Thirst, double Energy, double Stamina,
    double BodyTemperature, double BleedingRate, double Infection, Fracture Fractures,
    // Set by the dedicated server when it moved the player itself since the last save (staff /tp, noclip flight).
    bool Teleported = false);

public record StateSaveResult(bool Accepted, bool PositionRejected, Vec3 Position, string? Reason);
public record DeathResult(Guid CharacterId, Guid CorpseContainerId, int ItemsDropped, Vec3 Position);

public class CharacterService(GameDb db, TimeProvider clock, BanService bans, AuditService audit, Idempotency idempotency)
{
    /// <summary>Every new or respawned character starts with a pistol, 50 rounds, a knife, water and food.</summary>
    static readonly (string Def, int Qty)[] StarterKit = [("pistol_vk9", 1), ("ammo_9mm", 50), ("melee_knife", 1), ("drink_water", 1), ("food_beans", 1)];

    DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<JoinResult> JoinAsync(Guid accountId, string serverName, Vec3? spawn, CancellationToken ct, string? model = null, string? name = null)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, ct) ?? throw GameException.NotFound("Account");
        if (await bans.ActiveBanAsync(accountId, ct) is { } ban)
            throw GameException.Forbidden("banned", $"Account banned: {ban.Reason}");

        var settings = await db.Settings.AsNoTracking().FirstAsync(ct);
        var onlineCount = await db.Accounts.CountAsync(a => a.IsOnline && a.Id != accountId, ct);
        if (onlineCount >= settings.MaxPlayers)
            throw GameException.Conflict("server_full", "Server is full.");

        var character = await db.Characters.FirstOrDefaultAsync(c => c.AccountId == accountId, ct);
        var created = false;
        if (character is null)
        {
            created = true;
            character = NewCharacter(account, spawn ?? new Vec3(0, 0, 0));
        }
        // The survivor picked in the game menu; unknown ids are ignored (the previous choice is kept).
        if (Appearance.IsValid(model) && Appearance.ModelOf(character) != model) Appearance.SetModel(character, model!);
        // The name typed in the character creator (first and last name): given to a new character, or to one that
        // still carries the account's login name. Letters, spaces, apostrophes and hyphens; 3 to 32 characters.
        if (CleanName(name) is { } clean && (created || character.Name == account.Username)) character.Name = clean;

        account.IsOnline = true;
        account.LastSeenAt = Now;
        character.TeleportAllowedUntil = Now.AddSeconds(30); // initial placement / loading
        audit.Log(Actor.GameServer(serverName), "session.join", accountId, "character", character.Id.ToString());
        await db.SaveChangesAsync(ct);

        var pending = await PendingCommandsAsync(accountId, ct);
        var protectedNew = account.CreatedAt.AddHours(settings.NewPlayerProtectionHours) > Now;
        return new JoinResult(CharacterDto.From(character), created, protectedNew, pending);
    }

    public static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (n.Length is < 3 or > 32) return null;
        return n.All(ch => char.IsLetter(ch) || ch is ' ' or '\'' or '-') ? n : null;
    }

    Character NewCharacter(Account account, Vec3 spawn)
    {
        var container = new Container { Kind = ContainerKind.CharacterInventory, MaxWeight = 20, MaxSlots = 12, CreatedAt = Now };
        var character = new Character
        {
            AccountId = account.Id, Name = account.Username, CreatedAt = Now, InventoryContainerId = container.Id,
            PosX = spawn.X, PosY = spawn.Y, PosZ = spawn.Z, LastStateAt = Now,
        };
        container.OwnerRefId = character.Id;
        db.Containers.Add(container);
        db.Characters.Add(character);
        GiveStarterKit(container.Id);
        return character;
    }

    void GiveStarterKit(Guid containerId)
    {
        foreach (var (def, qty) in StarterKit)
            db.Items.Add(new ItemInstance { DefinitionId = def, Quantity = qty, ContainerId = containerId, Origin = "starter", CreatedAt = Now });
    }

    public async Task LeaveAsync(Guid accountId, string serverName, CancellationToken ct)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, ct) ?? throw GameException.NotFound("Account");
        account.IsOnline = false;
        account.LastSeenAt = Now;
        audit.Log(Actor.GameServer(serverName), "session.leave", accountId);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Periodic autosave from the dedicated server. Rejects implausible position jumps.</summary>
    /// <summary>The game server sets how much the character can carry (base pockets plus the backpack worn).</summary>
    public async Task<bool> SetCapacityAsync(Guid characterId, double maxWeight, int maxSlots, CancellationToken ct)
    {
        if (maxWeight is < 1 or > 500 || maxSlots is < 1 or > 200) throw GameException.Invalid("invalid_capacity", "Invalid capacity.");
        var c = await db.Characters.AsNoTracking().FirstOrDefaultAsync(x => x.Id == characterId, ct) ?? throw GameException.NotFound("Character");
        var container = await db.Containers.FirstOrDefaultAsync(x => x.Id == c.InventoryContainerId, ct) ?? throw GameException.NotFound("Inventory");
        container.MaxWeight = maxWeight;
        container.MaxSlots = maxSlots;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<StateSaveResult> SaveStateAsync(Guid characterId, CharacterStateUpdate s, CancellationToken ct)
    {
        var c = await db.Characters.FirstOrDefaultAsync(x => x.Id == characterId, ct) ?? throw GameException.NotFound("Character");
        if (!c.Alive) throw GameException.Conflict("character_dead", "Character is dead.");
        var settings = await db.Settings.AsNoTracking().FirstAsync(ct);

        var positionRejected = false;
        string? reason = null;
        var teleportAllowed = s.Teleported || c.TeleportAllowedUntil is { } until && until > Now;
        if (c.LastStateAt is { } last && !teleportAllowed)
        {
            var seconds = Math.Max((Now - last).TotalSeconds, 0.5);
            var distance = Geometry.Distance(c.PosX, c.PosY, c.PosZ, s.Position.X, s.Position.Y, s.Position.Z);
            var speed = distance / seconds;
            if (speed > settings.MaxPlausibleSpeed)
            {
                positionRejected = true;
                reason = $"speed {speed:F1} m/s exceeds {settings.MaxPlausibleSpeed} m/s";
                db.AntiCheatEvents.Add(new AntiCheatEvent
                {
                    At = Now, AccountId = c.AccountId, CharacterId = c.Id, Kind = "speed_or_teleport",
                    Details = Json.Serialize(new { from = new Vec3(c.PosX, c.PosY, c.PosZ), to = s.Position, seconds, distance, speed }),
                });
            }
        }

        if (!positionRejected)
        {
            c.PosX = s.Position.X; c.PosY = s.Position.Y; c.PosZ = s.Position.Z; c.Yaw = s.Yaw;
        }
        c.Health = Math.Clamp(s.Health, 0, 100);
        c.Hunger = Math.Clamp(s.Hunger, 0, 100);
        c.Thirst = Math.Clamp(s.Thirst, 0, 100);
        c.Energy = Math.Clamp(s.Energy, 0, 100);
        c.Stamina = Math.Clamp(s.Stamina, 0, 100);
        c.BodyTemperature = Math.Clamp(s.BodyTemperature, 25, 44);
        c.BleedingRate = Math.Clamp(s.BleedingRate, 0, 100);
        c.Infection = Math.Clamp(s.Infection, 0, 100);
        c.Fractures = s.Fractures & (Fracture.LeftArm | Fracture.RightArm | Fracture.LeftLeg | Fracture.RightLeg);
        c.LastStateAt = Now;
        c.Version++;

        var account = await db.Accounts.FirstAsync(a => a.Id == c.AccountId, ct);
        account.LastSeenAt = Now;
        await db.SaveChangesAsync(ct);
        return new StateSaveResult(true, positionRejected, new Vec3(c.PosX, c.PosY, c.PosZ), reason);
    }

    /// <summary>Character died: every item stays on a lootable corpse at the death position.</summary>
    public Task<DeathResult> DieAsync(string operationId, Guid characterId, Guid? killerCharacterId, string cause, string serverName, CancellationToken ct) =>
        idempotency.RunAsync(operationId, "character.death", async () =>
        {
            var c = await db.Characters.FirstOrDefaultAsync(x => x.Id == characterId, ct) ?? throw GameException.NotFound("Character");
            if (!c.Alive) throw GameException.Conflict("already_dead", "Character is already dead.");
            var settings = await db.Settings.AsNoTracking().FirstAsync(ct);

            var corpse = new Container
            {
                Kind = ContainerKind.Corpse, OwnerRefId = c.Id, MaxWeight = 1_000, MaxSlots = 200,
                PosX = c.PosX, PosY = c.PosY, PosZ = c.PosZ, CreatedAt = Now, ExpiresAt = Now.AddMinutes(settings.CorpseDespawnMinutes),
            };
            db.Containers.Add(corpse);

            var items = await db.Items.Where(i => i.ContainerId == c.InventoryContainerId).ToListAsync(ct);
            foreach (var item in items)
            {
                item.ContainerId = corpse.Id;
                item.Slot = null;
                item.Version++;
            }

            c.Alive = false;
            c.Health = 0;
            c.Deaths++;
            c.Version++;
            if (killerCharacterId is { } kid && kid != c.Id && await db.Characters.FirstOrDefaultAsync(x => x.Id == kid, ct) is { } killer)
            {
                killer.Kills++;
                killer.Version++;
            }
            audit.Log(Actor.GameServer(serverName), "character.death", c.AccountId, "character", c.Id.ToString(),
                new { cause, killerCharacterId, corpse = corpse.Id, items = items.Count });
            return new DeathResult(c.Id, corpse.Id, items.Count, new Vec3(c.PosX, c.PosY, c.PosZ));
        }, ct);

    public async Task<CharacterDto> RespawnAsync(Guid characterId, Vec3 spawn, CancellationToken ct)
    {
        var c = await db.Characters.FirstOrDefaultAsync(x => x.Id == characterId, ct) ?? throw GameException.NotFound("Character");
        if (c.Alive) throw GameException.Conflict("not_dead", "Character is alive.");
        ResetVitals(c);
        c.PosX = spawn.X; c.PosY = spawn.Y; c.PosZ = spawn.Z;
        c.TeleportAllowedUntil = Now.AddSeconds(30);
        c.LastStateAt = Now;
        c.Version++;
        GiveStarterKit(c.InventoryContainerId);
        await db.SaveChangesAsync(ct);
        return CharacterDto.From(c);
    }

    public static void ResetVitals(Character c)
    {
        c.Alive = true;
        c.Health = 100; c.Hunger = 100; c.Thirst = 100; c.Energy = 100; c.Stamina = 100;
        c.BodyTemperature = 36.6; c.BleedingRate = 0; c.Infection = 0; c.Fractures = Fracture.None;
    }

    public async Task<IReadOnlyList<AdminCommandDto>> PendingCommandsAsync(Guid? accountId, CancellationToken ct)
    {
        var q = db.AdminCommands.AsNoTracking().Where(c => c.AckedAt == null);
        if (accountId is { } id) q = q.Where(c => c.TargetAccountId == id);
        var list = await q.OrderBy(c => c.IssuedAt).Take(200).ToListAsync(ct);
        return list.Select(c => new AdminCommandDto(c.Id, c.TargetAccountId, c.Type, c.PayloadJson, c.IssuedAt)).ToList();
    }

    public async Task AckCommandAsync(Guid commandId, string result, string serverName, CancellationToken ct)
    {
        var cmd = await db.AdminCommands.FirstOrDefaultAsync(c => c.Id == commandId, ct) ?? throw GameException.NotFound("Command");
        if (cmd.AckedAt is not null) return;
        cmd.AckedAt = Now;
        cmd.Result = result.Length > 200 ? result[..200] : result;
        audit.Log(Actor.GameServer(serverName), "admin_command.executed", cmd.TargetAccountId, "admin_command", cmd.Id.ToString(),
            new { cmd.Type, result });
        await db.SaveChangesAsync(ct);
    }
}
