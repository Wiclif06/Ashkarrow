using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Infrastructure;

namespace Ashkarrow.Api.Services;

public record VehicleDto(Guid Id, VehicleType Type, string Name, Guid? OwnerAccountId, bool Locked, double Fuel, double FuelCapacity,
    double BodyHp, double MaxBodyHp, double EngineHp, double BatteryCharge, double[] Tires, bool HeadlightsOk,
    Vec3 Position, double Yaw, Guid TrunkContainerId, bool Destroyed, int Seats, double MaxSpeedKmh);

public record VehicleStateUpdate(Vec3 Position, double Yaw, double Fuel, double BodyHp, double EngineHp, double BatteryCharge,
    double TireFL, double TireFR, double TireRL, double TireRR, bool HeadlightsOk);

public enum VehiclePart { Engine, Battery, TireFL, TireFR, TireRL, TireRR, Body, Headlights }

public class VehicleService(GameDb db, TimeProvider clock, AuditService audit, Idempotency idempotency, InventoryService inventory)
{
    DateTime Now => clock.GetUtcNow().UtcDateTime;

    static VehicleDto ToDto(Vehicle v, VehicleTypeConfig t) => new(
        v.Id, v.Type, t.Name, v.OwnerAccountId, v.Locked, v.Fuel, t.FuelCapacityL, v.BodyHp, t.BodyHp, v.EngineHp, v.BatteryCharge,
        [v.TireFL, v.TireFR, v.TireRL, v.TireRR], v.HeadlightsOk, new Vec3(v.PosX, v.PosY, v.PosZ), v.Yaw, v.TrunkContainerId,
        v.Destroyed, t.Seats, t.MaxSpeedKmh);

    async Task<(Vehicle V, VehicleTypeConfig T)> LoadAsync(Guid id, CancellationToken ct)
    {
        var v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw GameException.NotFound("Vehicle");
        var t = await db.VehicleTypes.AsNoTracking().FirstAsync(x => x.Type == v.Type, ct);
        return (v, t);
    }

    public async Task<VehicleDto> GetAsync(Guid id, CancellationToken ct)
    {
        var (v, t) = await LoadAsync(id, ct);
        return ToDto(v, t);
    }

    public async Task<IReadOnlyList<VehicleDto>> ListAsync(Guid? ownerAccountId, CancellationToken ct)
    {
        var types = await db.VehicleTypes.AsNoTracking().ToDictionaryAsync(t => t.Type, ct);
        var q = db.Vehicles.AsNoTracking().AsQueryable();
        if (ownerAccountId is { } o) q = q.Where(v => v.OwnerAccountId == o);
        return (await q.OrderBy(v => v.CreatedAt).Take(2000).ToListAsync(ct)).Select(v => ToDto(v, types[v.Type])).ToList();
    }

    public async Task<VehicleDto> SpawnAsync(VehicleType type, Vec3 pos, double yaw, Guid? ownerAccountId, Actor actor, CancellationToken ct)
    {
        var t = await db.VehicleTypes.AsNoTracking().FirstOrDefaultAsync(x => x.Type == type, ct) ?? throw GameException.NotFound("Vehicle type");
        var trunk = new Container { Kind = ContainerKind.VehicleTrunk, MaxWeight = t.TrunkCapacityKg, MaxSlots = Math.Max(5, (int)(t.TrunkCapacityKg / 10)), CreatedAt = Now };
        var v = new Vehicle
        {
            Type = type, Fuel = t.FuelCapacityL, BodyHp = t.BodyHp, PosX = pos.X, PosY = pos.Y, PosZ = pos.Z, Yaw = yaw,
            TrunkContainerId = trunk.Id, CreatedAt = Now, LastStateAt = Now,
        };
        trunk.OwnerRefId = v.Id;
        db.Containers.Add(trunk);
        db.Vehicles.Add(v);
        if (ownerAccountId is { } owner) await AssignOwnerAsync(v, owner, ct);
        audit.Log(actor, "vehicle.spawn", ownerAccountId, "vehicle", v.Id.ToString(), new { type, pos });
        await db.SaveChangesAsync(ct);
        return ToDto(v, t);
    }

    /// <summary>Sets the owner, invalidates every old key and puts a new key in the owner's inventory.</summary>
    async Task AssignOwnerAsync(Vehicle v, Guid ownerAccountId, CancellationToken ct)
    {
        if (!await db.Accounts.AnyAsync(a => a.Id == ownerAccountId, ct)) throw GameException.NotFound("Account");
        v.OwnerAccountId = ownerAccountId;
        v.KeyId = Guid.NewGuid();
        v.Locked = true;
        var character = await db.Characters.AsNoTracking().FirstOrDefaultAsync(c => c.AccountId == ownerAccountId, ct);
        if (character is not null)
        {
            try { await inventory.CreateItemsAsync("key_vehicle", 1, character.InventoryContainerId, "vehicle_key", ct, v.KeyId.ToString()); }
            catch (GameException) { /* inventory full: owner can still unlock as owner */ }
        }
    }

    public async Task<VehicleDto> SetOwnerAsync(Guid id, Guid? ownerAccountId, Actor actor, CancellationToken ct)
    {
        var (v, t) = await LoadAsync(id, ct);
        var before = v.OwnerAccountId;
        if (ownerAccountId is { } o) await AssignOwnerAsync(v, o, ct);
        else { v.OwnerAccountId = null; v.KeyId = Guid.NewGuid(); v.Locked = false; }
        v.Version++;
        audit.Log(actor, "vehicle.set_owner", ownerAccountId, "vehicle", v.Id.ToString(), new { from = before, to = ownerAccountId });
        await db.SaveChangesAsync(ct);
        return ToDto(v, t);
    }

    public async Task<VehicleDto> AdminRepairAsync(Guid id, Actor actor, CancellationToken ct)
    {
        var (v, t) = await LoadAsync(id, ct);
        v.BodyHp = t.BodyHp; v.EngineHp = 100; v.BatteryCharge = 100; v.TireFL = v.TireFR = v.TireRL = v.TireRR = 100;
        v.HeadlightsOk = true; v.Destroyed = false; v.Version++;
        audit.Log(actor, "vehicle.repair", v.OwnerAccountId, "vehicle", v.Id.ToString());
        await db.SaveChangesAsync(ct);
        return ToDto(v, t);
    }

    public async Task<VehicleDto> AdminRefuelAsync(Guid id, double? liters, Actor actor, CancellationToken ct)
    {
        var (v, t) = await LoadAsync(id, ct);
        var before = v.Fuel;
        v.Fuel = Math.Min(t.FuelCapacityL, liters is { } l ? v.Fuel + Math.Max(0, l) : t.FuelCapacityL);
        v.Version++;
        audit.Log(actor, "vehicle.refuel", v.OwnerAccountId, "vehicle", v.Id.ToString(), new { before, after = v.Fuel });
        await db.SaveChangesAsync(ct);
        return ToDto(v, t);
    }

    public async Task<VehicleDto> AdminTeleportAsync(Guid id, Vec3 pos, Actor actor, CancellationToken ct)
    {
        var (v, t) = await LoadAsync(id, ct);
        var before = new Vec3(v.PosX, v.PosY, v.PosZ);
        v.PosX = pos.X; v.PosY = pos.Y; v.PosZ = pos.Z; v.Version++;
        audit.Log(actor, "vehicle.teleport", v.OwnerAccountId, "vehicle", v.Id.ToString(), new { before, after = pos });
        await db.SaveChangesAsync(ct);
        return ToDto(v, t);
    }

    public async Task DeleteAsync(Guid id, Actor actor, CancellationToken ct)
    {
        var (v, _) = await LoadAsync(id, ct);
        db.Items.RemoveRange(await db.Items.Where(i => i.ContainerId == v.TrunkContainerId).ToListAsync(ct));
        if (await db.Containers.FirstOrDefaultAsync(c => c.Id == v.TrunkContainerId, ct) is { } trunk) db.Containers.Remove(trunk);
        db.Vehicles.Remove(v);
        audit.Log(actor, "vehicle.delete", v.OwnerAccountId, "vehicle", v.Id.ToString(), new { v.Type });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Periodic persistence from the game server. Fuel and part health may only go down here;
    /// increases must go through refuel/repair calls that consume real items.</summary>
    public async Task<VehicleDto> SaveStateAsync(Guid id, VehicleStateUpdate s, CancellationToken ct)
    {
        var (v, t) = await LoadAsync(id, ct);
        v.PosX = s.Position.X; v.PosY = s.Position.Y; v.PosZ = s.Position.Z; v.Yaw = s.Yaw;
        v.Fuel = Math.Clamp(s.Fuel, 0, v.Fuel);
        v.BodyHp = Math.Clamp(s.BodyHp, 0, v.BodyHp);
        v.EngineHp = Math.Clamp(s.EngineHp, 0, v.EngineHp);
        v.BatteryCharge = Math.Clamp(s.BatteryCharge, 0, 100); // battery recharges while the engine runs
        v.TireFL = Math.Clamp(s.TireFL, 0, v.TireFL);
        v.TireFR = Math.Clamp(s.TireFR, 0, v.TireFR);
        v.TireRL = Math.Clamp(s.TireRL, 0, v.TireRL);
        v.TireRR = Math.Clamp(s.TireRR, 0, v.TireRR);
        v.HeadlightsOk = v.HeadlightsOk && s.HeadlightsOk;
        v.Destroyed = v.BodyHp <= 0;
        v.LastStateAt = Now;
        v.Version++;
        await db.SaveChangesAsync(ct);
        return ToDto(v, t);
    }

    async Task<bool> HasAccessAsync(Vehicle v, Guid characterId, CancellationToken ct)
    {
        var c = await db.Characters.AsNoTracking().FirstOrDefaultAsync(x => x.Id == characterId, ct) ?? throw GameException.NotFound("Character");
        if (v.OwnerAccountId == c.AccountId) return true;
        var key = v.KeyId.ToString();
        return await db.Items.AnyAsync(i => i.ContainerId == c.InventoryContainerId && i.DefinitionId == "key_vehicle" && i.Metadata == key, ct);
    }

    public async Task<VehicleDto> SetLockedAsync(Guid id, Guid characterId, bool locked, CancellationToken ct)
    {
        var (v, t) = await LoadAsync(id, ct);
        if (!await HasAccessAsync(v, characterId, ct)) throw GameException.Forbidden("no_key", "You need this vehicle's key.");
        v.Locked = locked;
        v.Version++;
        await db.SaveChangesAsync(ct);
        return ToDto(v, t);
    }

    public record UseItemOnVehicle(string OperationId, Guid ItemId, Guid CharacterId, VehiclePart? Part);

    /// <summary>Refuel with a fuel canister (consumed).</summary>
    public Task<VehicleDto> RefuelWithItemAsync(Guid id, UseItemOnVehicle r, CancellationToken ct) =>
        idempotency.RunAsync(r.OperationId, "vehicle.refuel_item", async () =>
        {
            var (v, t) = await LoadAsync(id, ct);
            await ConsumeOwnedItemAsync(r.CharacterId, r.ItemId, "veh_fuelcan", ct);
            v.Fuel = Math.Min(t.FuelCapacityL, v.Fuel + 20);
            v.Version++;
            return ToDto(v, t);
        }, ct);

    static readonly Dictionary<VehiclePart, string> RepairItem = new()
    {
        [VehiclePart.Engine] = "veh_sparkplug", [VehiclePart.Battery] = "veh_battery", [VehiclePart.Body] = "mat_metal",
        [VehiclePart.TireFL] = "veh_tire", [VehiclePart.TireFR] = "veh_tire", [VehiclePart.TireRL] = "veh_tire", [VehiclePart.TireRR] = "veh_tire",
        [VehiclePart.Headlights] = "mat_metal",
    };

    /// <summary>Replace / repair a part using the matching item (consumed).</summary>
    public Task<VehicleDto> RepairPartAsync(Guid id, UseItemOnVehicle r, CancellationToken ct) =>
        idempotency.RunAsync(r.OperationId, "vehicle.repair_part", async () =>
        {
            var part = r.Part ?? throw GameException.Invalid("part_required", "Part is required.");
            var (v, t) = await LoadAsync(id, ct);
            await ConsumeOwnedItemAsync(r.CharacterId, r.ItemId, RepairItem[part], ct);
            switch (part)
            {
                case VehiclePart.Engine: v.EngineHp = 100; break;
                case VehiclePart.Battery: v.BatteryCharge = 100; break;
                case VehiclePart.Body: v.BodyHp = Math.Min(t.BodyHp, v.BodyHp + t.BodyHp * 0.25); v.Destroyed = false; break;
                case VehiclePart.TireFL: v.TireFL = 100; break;
                case VehiclePart.TireFR: v.TireFR = 100; break;
                case VehiclePart.TireRL: v.TireRL = 100; break;
                case VehiclePart.TireRR: v.TireRR = 100; break;
                case VehiclePart.Headlights: v.HeadlightsOk = true; break;
            }
            v.Version++;
            return ToDto(v, t);
        }, ct);

    async Task ConsumeOwnedItemAsync(Guid characterId, Guid itemId, string expectedDef, CancellationToken ct)
    {
        var c = await db.Characters.AsNoTracking().FirstOrDefaultAsync(x => x.Id == characterId, ct) ?? throw GameException.NotFound("Character");
        var item = await db.Items.FirstOrDefaultAsync(i => i.Id == itemId && i.ContainerId == c.InventoryContainerId, ct)
                   ?? throw GameException.NotFound("Item in inventory");
        if (item.DefinitionId != expectedDef) throw GameException.Invalid("wrong_item", $"Requires '{expectedDef}'.");
        item.Quantity--;
        item.Version++;
        if (item.Quantity <= 0) db.Items.Remove(item);
    }
}
