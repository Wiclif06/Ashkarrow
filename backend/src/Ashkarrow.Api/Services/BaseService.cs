using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Infrastructure;

namespace Ashkarrow.Api.Services;

public record StructureDto(Guid Id, StructureKind Kind, double Hp, double MaxHp, bool Destroyed, bool HasCode, Guid? ContainerId, Vec3 Position, double Yaw);
public record BaseDto(Guid Id, string Name, Guid? OwnerAccountId, Guid? ClanId, int Tier, string Material, Vec3 Position, double Radius,
    DateTime UpkeepPaidUntil, DateTime? ProtectedUntil, int MaxMembers, IReadOnlyList<BaseMemberDto> Members, IReadOnlyList<StructureDto> Structures);
public record BaseMemberDto(Guid AccountId, BasePermission Permission);
public record DamageResult(Guid StructureId, double Damage, double HpAfter, bool Destroyed, bool AlarmTriggered, string? BlockedReason);
public record DamageEventDto(DateTime At, Guid StructureId, Guid? AttackerAccountId, Guid? AttackerCharacterId, string Source, double Amount, double HpAfter, bool Destroyed);
public record CodeCheckResult(bool Granted, int AttemptsLeft, DateTime? LockedUntil);

public class BaseService(GameDb db, TimeProvider clock, Idempotency idempotency, AuditService audit)
{
    static readonly PasswordHasher<Structure> CodeHasher = new();

    /// <summary>HP of each structure kind relative to a standard defensive structure of the same tier.</summary>
    static readonly Dictionary<StructureKind, double> HpFactor = new()
    {
        [StructureKind.Foundation] = 1.5, [StructureKind.Wall] = 1, [StructureKind.Door] = 1, [StructureKind.Gate] = 1,
        [StructureKind.Window] = 0.5, [StructureKind.Safe] = 1, [StructureKind.Chest] = 0.25, [StructureKind.Garage] = 1,
        [StructureKind.Generator] = 0.3, [StructureKind.Light] = 0.1, [StructureKind.Camera] = 0.1, [StructureKind.Tower] = 1,
        [StructureKind.Alarm] = 0.1, [StructureKind.Workbench] = 0.3, [StructureKind.PropertyTerminal] = 0.5,
    };

    /// <summary>Raid explosive strength, in "C4 units".</summary>
    static readonly Dictionary<string, double> ExplosiveUnits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["c4"] = 1, ["exp_c4"] = 1, ["grenade"] = 0.1, ["exp_grenade"] = 0.1,
    };

    DateTime Now => clock.GetUtcNow().UtcDateTime;

    // -----------------------------------------------------------------------
    // Queries
    // -----------------------------------------------------------------------

    public async Task<BaseDto> GetAsync(Guid baseId, CancellationToken ct)
    {
        var b = await db.Bases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == baseId, ct) ?? throw GameException.NotFound("Base");
        var tier = await db.BaseTiers.AsNoTracking().FirstAsync(t => t.Level == b.Tier, ct);
        var members = await db.BaseMembers.AsNoTracking().Where(m => m.BaseId == baseId).ToListAsync(ct);
        var structures = await db.Structures.AsNoTracking().Where(s => s.BaseId == baseId).OrderBy(s => s.CreatedAt).ToListAsync(ct);
        return new BaseDto(b.Id, b.Name, b.OwnerAccountId, b.ClanId, b.Tier, tier.Material, new Vec3(b.PosX, b.PosY, b.PosZ), b.Radius,
            b.UpkeepPaidUntil, b.ProtectedUntil, tier.MaxMembers,
            members.Select(m => new BaseMemberDto(m.AccountId, m.Permission)).ToList(),
            structures.Select(ToDto).ToList());
    }

    static StructureDto ToDto(Structure s) =>
        new(s.Id, s.Kind, s.Hp, s.MaxHp, s.Destroyed, s.CodeHash is not null, s.ContainerId, new Vec3(s.PosX, s.PosY, s.PosZ), s.Yaw);

    public async Task<IReadOnlyList<DamageEventDto>> DamageHistoryAsync(Guid baseId, int take, CancellationToken ct) =>
        await db.DamageEvents.AsNoTracking().Where(d => d.BaseId == baseId).OrderByDescending(d => d.At).ThenByDescending(d => d.Id)
            .Take(Math.Clamp(take, 1, 1000))
            .Select(d => new DamageEventDto(d.At, d.StructureId, d.AttackerAccountId, d.AttackerCharacterId, d.Source, d.Amount, d.HpAfter, d.Destroyed))
            .ToListAsync(ct);

    // -----------------------------------------------------------------------
    // Building
    // -----------------------------------------------------------------------

    public async Task<BaseDto> CreateAsync(Guid? ownerAccountId, Guid? clanId, string name, Vec3 position, int tier, Actor actor, bool bypassLimits, CancellationToken ct)
    {
        var settings = await db.Settings.AsNoTracking().FirstAsync(ct);
        var tierCfg = await db.BaseTiers.AsNoTracking().FirstOrDefaultAsync(t => t.Level == tier, ct)
                      ?? throw GameException.Invalid("invalid_tier", "Tier must be 1-5.");
        name = string.IsNullOrWhiteSpace(name) ? "Base" : name.Trim();
        if (name.Length > 48) name = name[..48];

        const double radius = 30;
        var nearby = await db.Bases.AsNoTracking()
            .Where(b => b.PosX > position.X - 2 * radius - 100 && b.PosX < position.X + 2 * radius + 100
                        && b.PosY > position.Y - 2 * radius - 100 && b.PosY < position.Y + 2 * radius + 100)
            .ToListAsync(ct);
        if (nearby.Any(b => Geometry.Distance(b.PosX, b.PosY, 0, position.X, position.Y, 0) < b.Radius + radius))
            throw GameException.Conflict("area_claimed", "This area overlaps another base.");

        if (!bypassLimits && ownerAccountId is { } owner &&
            await db.Bases.CountAsync(b => b.OwnerAccountId == owner, ct) >= settings.MaxBasesPerPlayer)
            throw GameException.Conflict("base_limit", $"Limit of {settings.MaxBasesPerPlayer} bases per player reached.");

        var b = new Base
        {
            Name = name, OwnerAccountId = ownerAccountId, ClanId = clanId, Tier = tier, PosX = position.X, PosY = position.Y, PosZ = position.Z,
            Radius = radius, CreatedAt = Now, UpkeepPaidUntil = Now.AddHours(settings.InitialUpkeepHours),
        };
        db.Bases.Add(b);
        if (ownerAccountId is { } o)
            db.BaseMembers.Add(new BaseMember { BaseId = b.Id, AccountId = o, Permission = BasePermission.Admin, AddedAt = Now });
        AddStructureInternal(b, StructureKind.PropertyTerminal, position, 0, tierCfg, settings);
        audit.Log(actor, "base.create", ownerAccountId, "base", b.Id.ToString(), new { name, tier, position, clanId });
        await db.SaveChangesAsync(ct);
        return await GetAsync(b.Id, ct);
    }

    Structure AddStructureInternal(Base b, StructureKind kind, Vec3 pos, double yaw, BaseTierConfig tier, GameSettings settings)
    {
        var maxHp = tier.StructureHp * settings.BaseHpMultiplier * HpFactor[kind];
        var s = new Structure { BaseId = b.Id, Kind = kind, MaxHp = maxHp, Hp = maxHp, PosX = pos.X, PosY = pos.Y, PosZ = pos.Z, Yaw = yaw, CreatedAt = Now };
        if (kind is StructureKind.Chest or StructureKind.Safe)
        {
            var container = new Container
            {
                Kind = kind == StructureKind.Safe ? ContainerKind.Safe : ContainerKind.Storage, OwnerRefId = s.Id,
                MaxWeight = kind == StructureKind.Safe ? 150 : 300, MaxSlots = kind == StructureKind.Safe ? 20 : 40,
                PosX = pos.X, PosY = pos.Y, PosZ = pos.Z, CreatedAt = Now,
            };
            db.Containers.Add(container);
            s.ContainerId = container.Id;
        }
        db.Structures.Add(s);
        return s;
    }

    public async Task<StructureDto> AddStructureAsync(Guid baseId, Guid actorAccountId, StructureKind kind, Vec3 pos, double yaw, string serverName, CancellationToken ct)
    {
        var b = await db.Bases.FirstOrDefaultAsync(x => x.Id == baseId, ct) ?? throw GameException.NotFound("Base");
        await RequireBasePermissionAsync(b, actorAccountId, BasePermission.Build, ct);
        if (kind == StructureKind.PropertyTerminal) throw GameException.Invalid("invalid_kind", "A base has exactly one property terminal.");
        if (Geometry.Distance(b.PosX, b.PosY, 0, pos.X, pos.Y, 0) > b.Radius)
            throw GameException.Invalid("outside_property", "Structure is outside the property area.");
        var tier = await db.BaseTiers.AsNoTracking().FirstAsync(t => t.Level == b.Tier, ct);
        var settings = await db.Settings.AsNoTracking().FirstAsync(ct);
        var s = AddStructureInternal(b, kind, pos, yaw, tier, settings);
        audit.Log(Actor.GameServer(serverName), "base.structure_add", actorAccountId, "structure", s.Id.ToString(), new { baseId, kind });
        await db.SaveChangesAsync(ct);
        return ToDto(s);
    }

    async Task RequireBasePermissionAsync(Base b, Guid accountId, BasePermission needed, CancellationToken ct)
    {
        if (b.OwnerAccountId == accountId) return;
        var m = await db.BaseMembers.AsNoTracking().FirstOrDefaultAsync(x => x.BaseId == b.Id && x.AccountId == accountId, ct);
        if (m is null || m.Permission < needed)
            throw GameException.Forbidden("base_permission", $"Base permission '{needed}' required.");
    }

    public async Task SetMemberAsync(Guid baseId, Guid actorAccountId, Guid memberAccountId, BasePermission? permission, Actor actor, bool asAdmin, CancellationToken ct)
    {
        var b = await db.Bases.FirstOrDefaultAsync(x => x.Id == baseId, ct) ?? throw GameException.NotFound("Base");
        if (!asAdmin) await RequireBasePermissionAsync(b, actorAccountId, BasePermission.Admin, ct);
        if (!await db.Accounts.AnyAsync(a => a.Id == memberAccountId, ct)) throw GameException.NotFound("Account");
        var existing = await db.BaseMembers.FirstOrDefaultAsync(m => m.BaseId == baseId && m.AccountId == memberAccountId, ct);
        if (permission is null)
        {
            if (b.OwnerAccountId == memberAccountId) throw GameException.Invalid("owner", "Transfer ownership before removing the owner.");
            if (existing is not null) db.BaseMembers.Remove(existing);
        }
        else if (existing is null)
        {
            var tier = await db.BaseTiers.AsNoTracking().FirstAsync(t => t.Level == b.Tier, ct);
            if (await db.BaseMembers.CountAsync(m => m.BaseId == baseId, ct) >= tier.MaxMembers)
                throw GameException.Conflict("base_full", $"Tier {b.Tier} allows {tier.MaxMembers} members.");
            db.BaseMembers.Add(new BaseMember { BaseId = baseId, AccountId = memberAccountId, Permission = permission.Value, AddedAt = Now });
        }
        else existing.Permission = permission.Value;
        audit.Log(actor, "base.member_set", memberAccountId, "base", baseId.ToString(), new { permission });
        await db.SaveChangesAsync(ct);
    }

    public async Task<BaseDto> UpgradeAsync(Guid baseId, Guid? actorAccountId, int? targetTier, Actor actor, CancellationToken ct)
    {
        var b = await db.Bases.FirstOrDefaultAsync(x => x.Id == baseId, ct) ?? throw GameException.NotFound("Base");
        if (actorAccountId is { } a) await RequireBasePermissionAsync(b, a, BasePermission.Admin, ct);
        var newTier = targetTier ?? b.Tier + 1;
        if (newTier is < 1 or > 5 || (actorAccountId is not null && newTier != b.Tier + 1))
            throw GameException.Invalid("invalid_tier", "Bases upgrade one tier at a time (1-5).");
        await ChangeTierAsync(b, newTier, ct);
        audit.Log(actor, "base.tier_change", b.OwnerAccountId, "base", b.Id.ToString(), new { to = newTier });
        await db.SaveChangesAsync(ct);
        return await GetAsync(b.Id, ct);
    }

    /// <summary>Changes tier without rebuilding: every structure keeps its relative health.</summary>
    async Task ChangeTierAsync(Base b, int newTier, CancellationToken ct)
    {
        var tier = await db.BaseTiers.AsNoTracking().FirstAsync(t => t.Level == newTier, ct);
        var settings = await db.Settings.AsNoTracking().FirstAsync(ct);
        foreach (var s in await db.Structures.Where(x => x.BaseId == b.Id).ToListAsync(ct))
        {
            var ratio = s.MaxHp > 0 ? s.Hp / s.MaxHp : 1;
            s.MaxHp = tier.StructureHp * settings.BaseHpMultiplier * HpFactor[s.Kind];
            s.Hp = s.Destroyed ? 0 : s.MaxHp * ratio;
            s.Version++;
        }
        b.Tier = newTier;
        b.Version++;
    }

    public async Task SetCodeAsync(Guid structureId, Guid? actorAccountId, string code, Actor actor, CancellationToken ct)
    {
        if (code.Length is < 4 or > 8 || !code.All(char.IsAsciiDigit))
            throw GameException.Invalid("invalid_code", "Code must be 4-8 digits.");
        var s = await db.Structures.FirstOrDefaultAsync(x => x.Id == structureId, ct) ?? throw GameException.NotFound("Structure");
        if (s.Kind is not (StructureKind.Door or StructureKind.Gate or StructureKind.Safe or StructureKind.Garage))
            throw GameException.Invalid("no_lock", "This structure has no code lock.");
        var b = await db.Bases.FirstAsync(x => x.Id == s.BaseId, ct);
        if (actorAccountId is { } a) await RequireBasePermissionAsync(b, a, BasePermission.Admin, ct);
        s.CodeHash = CodeHasher.HashPassword(s, code);
        s.FailedCodeAttempts = 0;
        s.CodeLockedUntil = null;
        s.Version++;
        audit.Log(actor, "base.code_set", b.OwnerAccountId, "structure", s.Id.ToString(), new { baseId = b.Id }); // code itself is never logged
        await db.SaveChangesAsync(ct);
    }

    public async Task<CodeCheckResult> CheckCodeAsync(Guid structureId, Guid accountId, string? code, CancellationToken ct)
    {
        const int maxAttempts = 5;
        var s = await db.Structures.FirstOrDefaultAsync(x => x.Id == structureId, ct) ?? throw GameException.NotFound("Structure");
        if (s.Destroyed || s.CodeHash is null) return new CodeCheckResult(true, maxAttempts, null);
        var b = await db.Bases.AsNoTracking().FirstAsync(x => x.Id == s.BaseId, ct);
        if (b.OwnerAccountId == accountId || await db.BaseMembers.AnyAsync(m => m.BaseId == b.Id && m.AccountId == accountId, ct))
            return new CodeCheckResult(true, maxAttempts, null);
        if (s.CodeLockedUntil is { } locked && locked > Now) return new CodeCheckResult(false, 0, locked);

        if (code is not null && CodeHasher.VerifyHashedPassword(s, s.CodeHash, code) != PasswordVerificationResult.Failed)
        {
            s.FailedCodeAttempts = 0;
            await db.SaveChangesAsync(ct);
            return new CodeCheckResult(true, maxAttempts, null);
        }
        s.FailedCodeAttempts++;
        if (s.FailedCodeAttempts >= maxAttempts)
        {
            s.CodeLockedUntil = Now.AddMinutes(5);
            s.FailedCodeAttempts = 0;
        }
        await db.SaveChangesAsync(ct);
        return new CodeCheckResult(false, s.CodeLockedUntil > Now ? 0 : maxAttempts - s.FailedCodeAttempts, s.CodeLockedUntil > Now ? s.CodeLockedUntil : null);
    }

    public async Task<StructureDto> RepairAsync(Guid structureId, Guid? actorAccountId, double amount, bool full, Actor actor, CancellationToken ct)
    {
        var s = await db.Structures.FirstOrDefaultAsync(x => x.Id == structureId, ct) ?? throw GameException.NotFound("Structure");
        var b = await db.Bases.FirstAsync(x => x.Id == s.BaseId, ct);
        if (actorAccountId is { } a)
        {
            await RequireBasePermissionAsync(b, a, BasePermission.Build, ct);
            var settings = await db.Settings.AsNoTracking().FirstAsync(ct);
            if (s.LastDamagedAt is { } hit && hit.AddSeconds(settings.RepairBlockedAfterDamageSeconds) > Now)
                throw GameException.Conflict("recently_damaged", "Structure was damaged recently and cannot be repaired yet.");
            if (s.Destroyed) throw GameException.Conflict("destroyed", "Destroyed structures must be rebuilt.");
        }
        var before = s.Hp;
        s.Hp = full ? s.MaxHp : Math.Min(s.MaxHp, s.Hp + Math.Max(0, amount));
        if (s.Hp > 0) s.Destroyed = false;
        s.Version++;
        audit.Log(actor, "base.structure_repair", b.OwnerAccountId, "structure", s.Id.ToString(), new { before, after = s.Hp });
        await db.SaveChangesAsync(ct);
        return ToDto(s);
    }

    public async Task<BaseDto> PayUpkeepAsync(Guid baseId, double hours, Actor actor, CancellationToken ct)
    {
        if (hours <= 0 || hours > 24 * 30) throw GameException.Invalid("invalid_hours", "Hours must be between 0 and 720.");
        var b = await db.Bases.FirstOrDefaultAsync(x => x.Id == baseId, ct) ?? throw GameException.NotFound("Base");
        var start = b.UpkeepPaidUntil > Now ? b.UpkeepPaidUntil : Now;
        b.UpkeepPaidUntil = Min(start.AddHours(hours), Now.AddDays(30));
        b.LastDecayAt = null;
        b.Version++;
        audit.Log(actor, "base.upkeep_paid", b.OwnerAccountId, "base", b.Id.ToString(), new { hours, until = b.UpkeepPaidUntil });
        await db.SaveChangesAsync(ct);
        return await GetAsync(b.Id, ct);
    }

    static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    // -----------------------------------------------------------------------
    // Raids
    // -----------------------------------------------------------------------

    public record DamageRequest(string OperationId, Guid StructureId, Guid? AttackerCharacterId, string Source, double Amount);

    /// <summary>
    /// Applies damage to one structure. Explosives deal (MaxHp / C4Required) per C4 unit, so the configured
    /// C4 count always destroys a standard defensive structure of that tier. Other structures are unaffected.
    /// </summary>
    public Task<DamageResult> ApplyDamageAsync(DamageRequest r, string serverName, CancellationToken ct) =>
        idempotency.RunAsync(r.OperationId, "base.damage", async () =>
        {
            var s = await db.Structures.FirstOrDefaultAsync(x => x.Id == r.StructureId, ct) ?? throw GameException.NotFound("Structure");
            if (s.Destroyed) return new DamageResult(s.Id, 0, 0, true, false, "already_destroyed");
            var b = await db.Bases.FirstAsync(x => x.Id == s.BaseId, ct);
            var tier = await db.BaseTiers.AsNoTracking().FirstAsync(t => t.Level == b.Tier, ct);
            var settings = await db.Settings.AsNoTracking().FirstAsync(ct);

            Guid? attackerAccount = null;
            if (r.AttackerCharacterId is { } cid)
                attackerAccount = (await db.Characters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct))?.AccountId;

            if (attackerAccount is { } atk && (b.OwnerAccountId == atk || await db.BaseMembers.AnyAsync(m => m.BaseId == b.Id && m.AccountId == atk, ct)))
                return new DamageResult(s.Id, 0, s.Hp, false, false, "own_base");

            var blocked = await RaidBlockReasonAsync(b, settings, ct);
            if (blocked is not null) return new DamageResult(s.Id, 0, s.Hp, false, false, blocked);

            double damage;
            if (ExplosiveUnits.TryGetValue(r.Source, out var unitsPerCharge))
            {
                if (r.Amount <= 0 || r.Amount > 100) throw GameException.Invalid("invalid_amount", "Explosive count must be 1-100.");
                var standardHp = tier.StructureHp * settings.BaseHpMultiplier;
                damage = r.Amount * unitsPerCharge * standardHp / tier.C4Required * settings.C4DamageMultiplier;
            }
            else
            {
                // Melee, bullets and vehicles only damage wooden (tier 1) structures.
                if (r.Amount < 0 || r.Amount > 10_000) throw GameException.Invalid("invalid_amount", "Invalid damage amount.");
                damage = b.Tier == 1 ? r.Amount * settings.PvpDamageMultiplier : 0;
            }

            if (damage <= 0) return new DamageResult(s.Id, 0, s.Hp, false, false, "immune_to_source");
            if (settings.OfflineProtectionEnabled && !await AnyMemberOnlineAsync(b, ct))
                damage *= settings.OfflineDamageMultiplier;
            if (damage <= 0) return new DamageResult(s.Id, 0, s.Hp, false, false, "offline_protection");

            // Small epsilon so that N charges of floating-point damage reliably finish a structure needing N.
            s.Hp = s.Hp - damage <= 1e-6 ? 0 : s.Hp - damage;
            s.Destroyed = s.Hp <= 0;
            s.LastDamagedAt = Now;
            s.Version++;

            var alarm = await db.Structures.AnyAsync(x => x.BaseId == b.Id && x.Kind == StructureKind.Alarm && !x.Destroyed, ct);
            db.DamageEvents.Add(new DamageEvent
            {
                At = Now, BaseId = b.Id, StructureId = s.Id, AttackerAccountId = attackerAccount, AttackerCharacterId = r.AttackerCharacterId,
                Source = r.Source.ToLowerInvariant(), Amount = damage, HpAfter = s.Hp, Destroyed = s.Destroyed,
            });
            db.RaidAlerts.Add(new RaidAlert
            {
                At = Now, BaseId = b.Id, StructureId = s.Id, AlarmTriggered = alarm,
                Message = s.Destroyed ? $"{s.Kind} destroyed" : $"{s.Kind} under attack ({s.Hp:F0}/{s.MaxHp:F0})",
            });
            if (s.Destroyed)
                audit.Log(Actor.GameServer(serverName), "raid.structure_destroyed", attackerAccount, "structure", s.Id.ToString(),
                    new { baseId = b.Id, owner = b.OwnerAccountId, s.Kind, source = r.Source });
            return new DamageResult(s.Id, damage, s.Hp, s.Destroyed, alarm, null);
        }, ct);

    async Task<string?> RaidBlockReasonAsync(Base b, GameSettings settings, CancellationToken ct)
    {
        if (!settings.RaidingEnabled) return "raiding_disabled";
        if (b.ProtectedUntil is { } p && p > Now) return "base_protected";
        if (!IsInsideRaidWindow(settings, Now)) return "outside_raid_window";
        if (b.OwnerAccountId is { } owner)
        {
            var createdAt = await db.Accounts.AsNoTracking().Where(a => a.Id == owner).Select(a => a.CreatedAt).FirstOrDefaultAsync(ct);
            if (createdAt.AddHours(settings.NewPlayerProtectionHours) > Now) return "new_player_protection";
        }
        return null;
    }

    async Task<bool> AnyMemberOnlineAsync(Base b, CancellationToken ct)
    {
        var ids = await db.BaseMembers.AsNoTracking().Where(m => m.BaseId == b.Id).Select(m => m.AccountId).ToListAsync(ct);
        if (b.OwnerAccountId is { } o) ids.Add(o);
        return await db.Accounts.AnyAsync(a => ids.Contains(a.Id) && a.IsOnline, ct);
    }

    public static bool IsInsideRaidWindow(GameSettings settings, DateTime utcNow)
    {
        if (settings.RaidWindows.Count == 0) return true;
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZoneId); }
        catch (TimeZoneNotFoundException) { tz = TimeZoneInfo.Utc; }
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), tz);
        var hour = local.Hour + local.Minute / 60.0;
        var yesterday = local.AddDays(-1).DayOfWeek;
        foreach (var w in settings.RaidWindows)
        {
            if (w.StartHour < w.EndHour)
            {
                if ((w.Day is null || w.Day == local.DayOfWeek) && hour >= w.StartHour && hour < w.EndHour) return true;
            }
            else // wraps midnight, e.g. 20 -> 2
            {
                if ((w.Day is null || w.Day == local.DayOfWeek) && hour >= w.StartHour) return true;
                if ((w.Day is null || w.Day == yesterday) && hour < w.EndHour) return true;
            }
        }
        return false;
    }

    // -----------------------------------------------------------------------
    // Upkeep / decay of abandoned bases
    // -----------------------------------------------------------------------

    public record UpkeepReport(int Decayed, int StructuresDestroyed, int BasesDeleted);

    public async Task<UpkeepReport> RunUpkeepAsync(CancellationToken ct)
    {
        var settings = await db.Settings.AsNoTracking().FirstAsync(ct);
        var overdue = await db.Bases.Where(b => b.UpkeepPaidUntil < Now).ToListAsync(ct);
        int decayed = 0, destroyed = 0, deleted = 0;
        foreach (var b in overdue)
        {
            if (b.UpkeepPaidUntil.AddHours(settings.AbandonedDeleteHours) <= Now)
            {
                await DeleteInternalAsync(b, ct);
                audit.Log(Actor.System, "base.deleted_abandoned", b.OwnerAccountId, "base", b.Id.ToString(), new { b.UpkeepPaidUntil });
                deleted++;
                continue;
            }
            var from = b.LastDecayAt ?? b.UpkeepPaidUntil;
            var hours = (Now - from).TotalHours;
            if (hours <= 0) continue;
            foreach (var s in await db.Structures.Where(x => x.BaseId == b.Id && !x.Destroyed).ToListAsync(ct))
            {
                var loss = s.MaxHp * settings.DecayPercentPerHour / 100 * hours;
                s.Hp = Math.Max(0, s.Hp - loss);
                s.Version++;
                if (s.Hp <= 0)
                {
                    s.Destroyed = true;
                    destroyed++;
                    db.DamageEvents.Add(new DamageEvent { At = Now, BaseId = b.Id, StructureId = s.Id, Source = "decay", Amount = loss, HpAfter = 0, Destroyed = true });
                }
            }
            b.LastDecayAt = Now;
            decayed++;
        }
        await db.SaveChangesAsync(ct);
        return new UpkeepReport(decayed, destroyed, deleted);
    }

    async Task DeleteInternalAsync(Base b, CancellationToken ct)
    {
        var structures = await db.Structures.Where(s => s.BaseId == b.Id).ToListAsync(ct);
        var containerIds = structures.Where(s => s.ContainerId != null).Select(s => s.ContainerId!.Value).ToList();
        db.Items.RemoveRange(await db.Items.Where(i => containerIds.Contains(i.ContainerId)).ToListAsync(ct));
        db.Containers.RemoveRange(await db.Containers.Where(c => containerIds.Contains(c.Id)).ToListAsync(ct));
        db.Structures.RemoveRange(structures);
        db.BaseMembers.RemoveRange(await db.BaseMembers.Where(m => m.BaseId == b.Id).ToListAsync(ct));
        db.Bases.Remove(b);
    }

    // -----------------------------------------------------------------------
    // Admin
    // -----------------------------------------------------------------------

    public async Task DeleteAsync(Guid baseId, Actor actor, CancellationToken ct)
    {
        var b = await db.Bases.FirstOrDefaultAsync(x => x.Id == baseId, ct) ?? throw GameException.NotFound("Base");
        await DeleteInternalAsync(b, ct);
        audit.Log(actor, "base.delete", b.OwnerAccountId, "base", b.Id.ToString(), new { b.Name, b.Tier });
        await db.SaveChangesAsync(ct);
    }

    public record AdminBaseUpdate(Guid? OwnerAccountId, Guid? ClanId, Vec3? Position, int? Tier, DateTime? ProtectedUntil, bool ClearProtection, double? MaxHpOverride, string? Name);

    public async Task<BaseDto> AdminUpdateAsync(Guid baseId, AdminBaseUpdate u, Actor actor, CancellationToken ct)
    {
        var b = await db.Bases.FirstOrDefaultAsync(x => x.Id == baseId, ct) ?? throw GameException.NotFound("Base");
        var before = new { b.OwnerAccountId, b.ClanId, b.Tier, b.ProtectedUntil, b.PosX, b.PosY, b.PosZ, b.Name };
        if (u.OwnerAccountId is { } owner)
        {
            if (!await db.Accounts.AnyAsync(a => a.Id == owner, ct)) throw GameException.NotFound("Account");
            b.OwnerAccountId = owner;
            if (!await db.BaseMembers.AnyAsync(m => m.BaseId == b.Id && m.AccountId == owner, ct))
                db.BaseMembers.Add(new BaseMember { BaseId = b.Id, AccountId = owner, Permission = BasePermission.Admin, AddedAt = Now });
        }
        if (u.ClanId is not null) b.ClanId = u.ClanId;
        if (u.Name is { Length: > 0 } n) b.Name = n.Length > 48 ? n[..48] : n;
        if (u.Position is { } p) { b.PosX = p.X; b.PosY = p.Y; b.PosZ = p.Z; }
        if (u.ProtectedUntil is not null) b.ProtectedUntil = u.ProtectedUntil;
        if (u.ClearProtection) b.ProtectedUntil = null;
        if (u.Tier is { } t && t != b.Tier)
        {
            if (t is < 1 or > 5) throw GameException.Invalid("invalid_tier", "Tier must be 1-5.");
            await ChangeTierAsync(b, t, ct);
        }
        if (u.MaxHpOverride is { } hp)
        {
            if (hp <= 0) throw GameException.Invalid("invalid_hp", "HP must be positive.");
            foreach (var s in await db.Structures.Where(x => x.BaseId == b.Id && !x.Destroyed).ToListAsync(ct))
            {
                var ratio = s.Hp / s.MaxHp;
                s.MaxHp = hp * HpFactor[s.Kind];
                s.Hp = s.MaxHp * ratio;
                s.Version++;
            }
        }
        b.Version++;
        audit.Log(actor, "base.admin_update", b.OwnerAccountId, "base", b.Id.ToString(), new { before, change = u });
        await db.SaveChangesAsync(ct);
        return await GetAsync(b.Id, ct);
    }

    public async Task<int> RepairAllAsync(Guid baseId, Actor actor, CancellationToken ct)
    {
        var b = await db.Bases.FirstOrDefaultAsync(x => x.Id == baseId, ct) ?? throw GameException.NotFound("Base");
        var list = await db.Structures.Where(s => s.BaseId == baseId).ToListAsync(ct);
        foreach (var s in list) { s.Hp = s.MaxHp; s.Destroyed = false; s.Version++; }
        audit.Log(actor, "base.repair_all", b.OwnerAccountId, "base", b.Id.ToString(), new { structures = list.Count });
        await db.SaveChangesAsync(ct);
        return list.Count;
    }
}
