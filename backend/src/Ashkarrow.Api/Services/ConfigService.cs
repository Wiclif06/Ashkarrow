using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Infrastructure;

namespace Ashkarrow.Api.Services;

public record RoleDto(string Name, int Rank, IReadOnlyList<string> Permissions);

/// <summary>Runtime server configuration editable from the admin panel. Every change is audited with before/after.</summary>
public class ConfigService(GameDb db, AuditService audit)
{
    public Task<GameSettings> GetSettingsAsync(CancellationToken ct) => db.Settings.AsNoTracking().FirstAsync(ct);

    public async Task<GameSettings> UpdateSettingsAsync(GameSettings incoming, Actor actor, CancellationToken ct)
    {
        Validate(incoming);
        var current = await db.Settings.FirstAsync(ct);
        var before = Json.Serialize(current);
        incoming.Id = current.Id;
        db.Entry(current).CurrentValues.SetValues(incoming);
        current.RaidWindows = incoming.RaidWindows.Select(w => new RaidWindow { Day = w.Day, StartHour = w.StartHour, EndHour = w.EndHour }).ToList();
        audit.Log(actor, "config.settings", details: new { before = System.Text.Json.JsonDocument.Parse(before).RootElement, after = incoming });
        await db.SaveChangesAsync(ct);
        return current;
    }

    static void Validate(GameSettings s)
    {
        void Range(double v, double min, double max, string name)
        {
            if (double.IsNaN(v) || v < min || v > max) throw GameException.Invalid("invalid_setting", $"{name} must be between {min} and {max}.");
        }
        Range(s.MaxPlayers, 1, 1000, nameof(s.MaxPlayers));
        foreach (var (v, n) in new[]
                 {
                     (s.LootMultiplier, nameof(s.LootMultiplier)), (s.XpMultiplier, nameof(s.XpMultiplier)),
                     (s.PvpDamageMultiplier, nameof(s.PvpDamageMultiplier)), (s.PveDamageMultiplier, nameof(s.PveDamageMultiplier)),
                     (s.C4DamageMultiplier, nameof(s.C4DamageMultiplier)), (s.InfectedDensity, nameof(s.InfectedDensity)),
                     (s.EventFrequency, nameof(s.EventFrequency)),
                 })
            Range(v, 0, 100, n);
        Range(s.BaseHpMultiplier, 0.01, 100, nameof(s.BaseHpMultiplier));
        Range(s.OfflineDamageMultiplier, 0, 1, nameof(s.OfflineDamageMultiplier));
        Range(s.WorldTimeScale, 0, 120, nameof(s.WorldTimeScale));
        if (s.FixedWorldHour is { } h) Range(h, 0, 24, nameof(s.FixedWorldHour));
        Range(s.LootRespawnMinutes, 1, 10_080, nameof(s.LootRespawnMinutes));
        Range(s.CorpseDespawnMinutes, 1, 10_080, nameof(s.CorpseDespawnMinutes));
        Range(s.NewPlayerProtectionHours, 0, 720, nameof(s.NewPlayerProtectionHours));
        Range(s.RepairBlockedAfterDamageSeconds, 0, 3600, nameof(s.RepairBlockedAfterDamageSeconds));
        Range(s.MaxBasesPerPlayer, 0, 100, nameof(s.MaxBasesPerPlayer));
        Range(s.InitialUpkeepHours, 1, 720, nameof(s.InitialUpkeepHours));
        Range(s.DecayPercentPerHour, 0, 100, nameof(s.DecayPercentPerHour));
        Range(s.AbandonedDeleteHours, 1, 8760, nameof(s.AbandonedDeleteHours));
        Range(s.MaxPlausibleSpeed, 5, 1000, nameof(s.MaxPlausibleSpeed));
        Range(s.StartingWallet, 0, 1_000_000, nameof(s.StartingWallet));
        if (string.IsNullOrWhiteSpace(s.ServerName)) throw GameException.Invalid("invalid_setting", "ServerName is required.");
        try { TimeZoneInfo.FindSystemTimeZoneById(s.TimeZoneId); }
        catch (Exception) { throw GameException.Invalid("invalid_setting", $"Unknown time zone '{s.TimeZoneId}'."); }
        s.RaidWindows ??= [];
        foreach (var w in s.RaidWindows)
            if (w.StartHour is < 0 or > 23 || w.EndHour is < 1 or > 24 || w.StartHour == w.EndHour)
                throw GameException.Invalid("invalid_setting", "Raid windows need StartHour 0-23 and EndHour 1-24 (different).");
    }

    public Task<List<BaseTierConfig>> GetBaseTiersAsync(CancellationToken ct) => db.BaseTiers.AsNoTracking().OrderBy(t => t.Level).ToListAsync(ct);

    public async Task<BaseTierConfig> UpdateBaseTierAsync(BaseTierConfig t, Actor actor, CancellationToken ct)
    {
        var current = await db.BaseTiers.FirstOrDefaultAsync(x => x.Level == t.Level, ct) ?? throw GameException.NotFound("Tier");
        if (t.StructureHp <= 0 || t.C4Required < 1 || t.MaxMembers < 1 || t.UpgradeCost < 0 || t.UpkeepCostPerDay < 0)
            throw GameException.Invalid("invalid_tier", "StructureHp > 0, C4Required >= 1, MaxMembers >= 1, costs >= 0.");
        var before = new { current.StructureHp, current.C4Required, current.MaxMembers, current.UpgradeCost, current.UpkeepCostPerDay, current.Name, current.Material };
        db.Entry(current).CurrentValues.SetValues(t);
        audit.Log(actor, "config.base_tier", details: new { level = t.Level, before, after = t });
        await db.SaveChangesAsync(ct);
        return current;
    }

    public Task<List<VehicleTypeConfig>> GetVehicleTypesAsync(CancellationToken ct) => db.VehicleTypes.AsNoTracking().ToListAsync(ct);

    public async Task<VehicleTypeConfig> UpdateVehicleTypeAsync(VehicleTypeConfig v, Actor actor, CancellationToken ct)
    {
        var current = await db.VehicleTypes.FirstOrDefaultAsync(x => x.Type == v.Type, ct) ?? throw GameException.NotFound("Vehicle type");
        if (v.MaxSpeedKmh <= 0 || v.Seats < 1 || v.FuelCapacityL <= 0 || v.BodyHp <= 0 || v.TrunkCapacityKg < 0 || v.ConsumptionLPer100Km < 0 || v.Price < 0)
            throw GameException.Invalid("invalid_vehicle_type", "Invalid vehicle values.");
        var before = Json.Serialize(current);
        db.Entry(current).CurrentValues.SetValues(v);
        audit.Log(actor, "config.vehicle_type", details: new { type = v.Type, before, after = v });
        await db.SaveChangesAsync(ct);
        return current;
    }

    public Task<List<TraderPrice>> GetPricesAsync(CancellationToken ct) => db.TraderPrices.AsNoTracking().OrderBy(p => p.ItemDefinitionId).ToListAsync(ct);

    public async Task<TraderPrice> UpsertPriceAsync(TraderPrice p, Actor actor, CancellationToken ct)
    {
        if (!await db.ItemDefinitions.AnyAsync(d => d.Id == p.ItemDefinitionId, ct)) throw GameException.NotFound("Item definition");
        if (p.BuyPrice < 0 || p.SellPrice < 0) throw GameException.Invalid("invalid_price", "Prices must be >= 0.");
        if (p.SellPrice > p.BuyPrice) throw GameException.Invalid("invalid_price", "Sell price above buy price would create an infinite money loop.");
        var current = await db.TraderPrices.FirstOrDefaultAsync(x => x.ItemDefinitionId == p.ItemDefinitionId, ct);
        var before = current is null ? null : new { current.BuyPrice, current.SellPrice, current.Enabled };
        if (current is null) db.TraderPrices.Add(current = new TraderPrice { ItemDefinitionId = p.ItemDefinitionId });
        current.BuyPrice = p.BuyPrice; current.SellPrice = p.SellPrice; current.Enabled = p.Enabled;
        audit.Log(actor, "config.trader_price", details: new { item = p.ItemDefinitionId, before, after = new { p.BuyPrice, p.SellPrice, p.Enabled } });
        await db.SaveChangesAsync(ct);
        return current;
    }

    public async Task<IReadOnlyList<RoleDto>> GetRolesAsync(CancellationToken ct) =>
        (await db.Roles.AsNoTracking().OrderByDescending(r => r.Rank).ToListAsync(ct))
        .Select(r => new RoleDto(r.Name, r.Rank, r.PermissionSet().Order().ToList())).ToList();

    public async Task<RoleDto> SetRolePermissionsAsync(StaffUser actor, string roleName, IReadOnlyList<string> permissions, CancellationToken ct)
    {
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Name == roleName, ct) ?? throw GameException.NotFound("Role");
        if (role.Name == RoleNames.Owner) throw GameException.Forbidden("owner_immutable", "Owner always has every permission.");
        if (role.Rank >= actor.Role.Rank) throw GameException.Forbidden("insufficient_rank", "Can only edit roles below your own.");
        var unknown = permissions.Except(Permissions.All).ToList();
        if (unknown.Count > 0) throw GameException.Invalid("unknown_permission", $"Unknown permissions: {string.Join(", ", unknown)}");
        var notHeld = permissions.Where(p => !actor.Has(p)).ToList();
        if (notHeld.Count > 0) throw GameException.Forbidden("missing_permission", $"Cannot grant permissions you do not hold: {string.Join(", ", notHeld)}");
        var before = role.PermissionsCsv;
        role.PermissionsCsv = string.Join(',', permissions.Distinct());
        audit.Log(actor.Actor, "config.role_permissions", details: new { role = roleName, before, after = role.PermissionsCsv });
        await db.SaveChangesAsync(ct);
        return new RoleDto(role.Name, role.Rank, role.PermissionSet().Order().ToList());
    }
}
