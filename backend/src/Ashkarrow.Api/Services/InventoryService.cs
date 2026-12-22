using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Infrastructure;

namespace Ashkarrow.Api.Services;

public record ItemDto(Guid Id, string DefinitionId, string Name, ItemCategory Category, Rarity Rarity, int Quantity,
    double Durability, double Weight, int? Slot, string? Metadata, int Version);

public record ContainerDto(Guid Id, ContainerKind Kind, Guid? OwnerRefId, double MaxWeight, int MaxSlots, double CurrentWeight,
    Vec3 Position, DateTime? ExpiresAt, IReadOnlyList<ItemDto> Items);

public record MoveItemRequest(string OperationId, Guid ItemId, Guid ToContainerId, int? Quantity, int? Slot,
    Guid? MergeIntoItemId, Guid? ActorCharacterId, int? ExpectedVersion);

public record MoveItemResult(Guid MovedItemId, Guid? RemainderItemId, int MovedQuantity, Guid FromContainerId, Guid ToContainerId);
public record ConsumeResult(Guid ItemId, int ConsumedQuantity, int RemainingQuantity, string DefinitionId);
public record SpawnedLoot(Guid SpawnPointId, Guid ItemId, string DefinitionId, int Quantity);
public record DropItemRequest(string OperationId, Vec3 Position, Guid? ActorCharacterId);
public record SpawnPileRequest(string OperationId, List<string> DefinitionIds, Vec3 Position, int? Minutes = null);
public record DropItemResult(Guid ContainerId, Guid ItemId, Vec3 Position, DateTime ExpiresAt);

public class InventoryService(GameDb db, TimeProvider clock, Idempotency idempotency, AuditService audit, Random random)
{
    DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<ContainerDto> GetContainerAsync(Guid containerId, CancellationToken ct)
    {
        var c = await db.Containers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == containerId, ct) ?? throw GameException.NotFound("Container");
        var defs = await db.ItemDefinitions.AsNoTracking().ToDictionaryAsync(d => d.Id, ct);
        var items = await db.Items.AsNoTracking().Where(i => i.ContainerId == containerId).ToListAsync(ct);
        var dtos = items.OrderBy(i => i.Slot ?? int.MaxValue).ThenBy(i => i.CreatedAt)
            .Select(i => ToDto(i, defs[i.DefinitionId])).ToList();
        return new ContainerDto(c.Id, c.Kind, c.OwnerRefId, c.MaxWeight, c.MaxSlots, dtos.Sum(d => d.Weight * d.Quantity),
            new Vec3(c.PosX, c.PosY, c.PosZ), c.ExpiresAt, dtos);
    }

    static ItemDto ToDto(ItemInstance i, ItemDefinition d) =>
        new(i.Id, i.DefinitionId, d.Name, d.Category, d.Rarity, i.Quantity, i.Durability, d.Weight, i.Slot, i.Metadata, i.Version);

    public Task<MoveItemResult> MoveAsync(MoveItemRequest r, CancellationToken ct) =>
        idempotency.RunAsync(r.OperationId, "item.move", async () =>
        {
            var item = await db.Items.FirstOrDefaultAsync(i => i.Id == r.ItemId, ct) ?? throw GameException.NotFound("Item");
            if (r.ExpectedVersion is { } v && v != item.Version)
                throw GameException.Conflict("stale_item", "Item changed since it was read.");
            var def = await db.ItemDefinitions.FirstAsync(d => d.Id == item.DefinitionId, ct);
            var from = await db.Containers.FirstAsync(c => c.Id == item.ContainerId, ct);
            var to = await db.Containers.FirstOrDefaultAsync(c => c.Id == r.ToContainerId, ct) ?? throw GameException.NotFound("Target container");
            if (to.ExpiresAt is { } exp && exp <= Now) throw GameException.Conflict("container_expired", "Target container no longer exists.");

            if (r.ActorCharacterId is { } actorId)
            {
                await EnsureAccessAsync(actorId, from, ct);
                await EnsureAccessAsync(actorId, to, ct);
            }

            var qty = r.Quantity ?? item.Quantity;
            if (qty <= 0 || qty > item.Quantity) throw GameException.Invalid("invalid_quantity", "Invalid quantity.");

            if (to.Id != from.Id)
            {
                var usedWeight = await ContainerWeightAsync(to.Id, ct);
                if (usedWeight + def.Weight * qty > to.MaxWeight + 1e-9)
                    throw GameException.Conflict("container_overweight", "Not enough capacity in target container.");
            }

            Guid movedId;
            Guid? remainderId = null;

            if (r.MergeIntoItemId is { } targetStackId)
            {
                var stack = await db.Items.FirstOrDefaultAsync(i => i.Id == targetStackId && i.ContainerId == to.Id, ct)
                            ?? throw GameException.NotFound("Target stack");
                if (stack.DefinitionId != item.DefinitionId || stack.Id == item.Id)
                    throw GameException.Invalid("not_stackable", "Items cannot be stacked.");
                if (stack.Quantity + qty > def.MaxStack)
                    throw GameException.Conflict("stack_full", "Target stack is full.");
                stack.Quantity += qty;
                stack.Version++;
                Take(item, qty);
                movedId = stack.Id;
                if (item.Quantity > 0) remainderId = item.Id;
            }
            else
            {
                if (to.Id != from.Id)
                {
                    var slotsUsed = await db.Items.CountAsync(i => i.ContainerId == to.Id, ct);
                    if (slotsUsed + 1 > to.MaxSlots) throw GameException.Conflict("container_full", "No free slot in target container.");
                }
                if (r.Slot is { } slot && await db.Items.AnyAsync(i => i.ContainerId == to.Id && i.Slot == slot && i.Id != item.Id, ct))
                    throw GameException.Conflict("slot_occupied", "Slot is occupied.");

                if (qty == item.Quantity)
                {
                    item.ContainerId = to.Id;
                    item.Slot = r.Slot;
                    item.Version++;
                    movedId = item.Id;
                }
                else
                {
                    // Split: the new stack is a new unique item; the original keeps the remainder.
                    var split = new ItemInstance
                    {
                        DefinitionId = item.DefinitionId, Quantity = qty, Durability = item.Durability, ContainerId = to.Id,
                        Slot = r.Slot, Metadata = item.Metadata, Origin = "split", CreatedAt = Now,
                    };
                    db.Items.Add(split);
                    item.Quantity -= qty;
                    item.Version++;
                    movedId = split.Id;
                    remainderId = item.Id;
                }
            }

            await OnContainerMaybeEmptiedAsync(from, item, ct);
            return new MoveItemResult(movedId, remainderId, qty, from.Id, to.Id);
        }, ct);

    /// <summary>Puts a whole item stack on the ground: a new pile container at the position that despawns like a corpse.</summary>
    public Task<DropItemResult> DropAsync(Guid itemId, DropItemRequest r, CancellationToken ct) =>
        idempotency.RunAsync(r.OperationId, "item.drop", async () =>
        {
            var item = await db.Items.FirstOrDefaultAsync(i => i.Id == itemId, ct) ?? throw GameException.NotFound("Item");
            var from = await db.Containers.FirstAsync(c => c.Id == item.ContainerId, ct);
            if (r.ActorCharacterId is { } actorId) await EnsureAccessAsync(actorId, from, ct);
            var settings = await db.Settings.AsNoTracking().FirstAsync(ct);
            var pile = new Container
            {
                Kind = ContainerKind.GroundPile, MaxWeight = 1_000, MaxSlots = 20,
                PosX = r.Position.X, PosY = r.Position.Y, PosZ = r.Position.Z,
                CreatedAt = Now, ExpiresAt = Now.AddMinutes(settings.CorpseDespawnMinutes),
            };
            db.Containers.Add(pile);
            item.ContainerId = pile.Id;
            item.Slot = null;
            item.Version++;
            await OnContainerMaybeEmptiedAsync(from, item, ct);
            audit.Log(Actor.System, "item.drop", details: new { item = item.Id, item.DefinitionId, pile = pile.Id, actor = r.ActorCharacterId });
            return new DropItemResult(pile.Id, item.Id, r.Position, pile.ExpiresAt.Value);
        }, ct);

    /// <summary>A new ground pile made of fresh items (what a dead infected carried): despawns like a dropped pile.</summary>
    public Task<DropItemResult> SpawnPileAsync(SpawnPileRequest r, CancellationToken ct) =>
        idempotency.RunAsync(r.OperationId, "loot.pile", async () =>
        {
            if (r.DefinitionIds.Count is 0 or > 6) throw GameException.Invalid("invalid_items", "1 to 6 items.");
            var settings = await db.Settings.AsNoTracking().FirstAsync(ct);
            var pile = new Container
            {
                Kind = ContainerKind.GroundPile, MaxWeight = 1_000, MaxSlots = 20,
                PosX = r.Position.X, PosY = r.Position.Y, PosZ = r.Position.Z,
                CreatedAt = Now, ExpiresAt = Now.AddMinutes(Math.Clamp(r.Minutes ?? settings.CorpseDespawnMinutes, 1, 240)),
            };
            db.Containers.Add(pile);
            await db.SaveChangesAsync(ct);
            var first = Guid.Empty;
            foreach (var def in r.DefinitionIds)
            {
                var made = await CreateItemsAsync(def, 1, pile.Id, "infected", ct);
                if (first == Guid.Empty && made.Count > 0) first = made[0].Id;
            }
            audit.Log(Actor.System, "loot.pile", details: new { pile = pile.Id, r.DefinitionIds });
            return new DropItemResult(pile.Id, first, r.Position, pile.ExpiresAt.Value);
        }, ct);

    void Take(ItemInstance item, int qty)
    {
        item.Quantity -= qty;
        item.Version++;
        if (item.Quantity <= 0) db.Items.Remove(item);
    }

    public Task<ConsumeResult> ConsumeAsync(string operationId, Guid itemId, int quantity, Guid? actorCharacterId, CancellationToken ct) =>
        idempotency.RunAsync(operationId, "item.consume", async () =>
        {
            var item = await db.Items.FirstOrDefaultAsync(i => i.Id == itemId, ct) ?? throw GameException.NotFound("Item");
            if (quantity <= 0 || quantity > item.Quantity) throw GameException.Invalid("invalid_quantity", "Invalid quantity.");
            var from = await db.Containers.FirstAsync(c => c.Id == item.ContainerId, ct);
            if (actorCharacterId is { } actor) await EnsureAccessAsync(actor, from, ct);
            Take(item, quantity);
            await OnContainerMaybeEmptiedAsync(from, item, ct);
            return new ConsumeResult(item.Id, quantity, Math.Max(item.Quantity, 0), item.DefinitionId);
        }, ct);

    /// <summary>Weapon accessories: item id → (token kept in the weapon's metadata, slot). One accessory per slot.
    /// Same table as the game's ItemRules.Attachments.</summary>
    public static readonly Dictionary<string, (string Token, string Slot)> Attachments = new()
    {
        ["att_suppressor"] = ("suppressor", "muzzle"), ["att_suppressor_556"] = ("suppressor_556", "muzzle"), ["att_suppressor_762"] = ("suppressor_762", "muzzle"),
        ["att_reddot"] = ("reddot", "optic"), ["att_holo"] = ("holo", "optic"), ["att_acog"] = ("acog", "optic"), ["att_scope8"] = ("scope8", "optic"),
        ["att_vgrip"] = ("vgrip", "grip"), ["att_agrip"] = ("agrip", "grip"),
        ["att_laser"] = ("laser", "rail"), ["att_flashlight"] = ("light", "rail"),
    };

    static bool Pistol(string w) => w.StartsWith("pistol_");
    static bool Smg(string w) => w.StartsWith("smg_");
    static bool Assault(string w) => w is "rifle_ranger" or "rifle_kestrel" or "rifle_akm" or "rifle_akwood" or "lmg_rpk" or "rifle_m4dmr" or "rifle_fal" or "rifle_t17" or "rifle_bullpup";
    static bool Shotgun(string w) => w.StartsWith("shotgun_");
    static bool BuiltInOptic(string w) => w is "rifle_m4dmr" or "rifle_mosin_pu" or "rifle_akm" or "shotgun_tactical" or "sniper_harrow" or "sniper_longwatch" or "rifle_svd" or "sniper_chassis";

    /// <summary>Does an accessory fit a weapon (calibre for suppressors, rails for optics/grips/lights)?</summary>
    public static bool Fits(string w, string att) => att switch
    {
        "att_suppressor" => Pistol(w) && w is not ("pistol_luger" or "pistol_magnum" or "pistol_nagant") || Smg(w),
        "att_suppressor_556" => w is "rifle_ranger" or "rifle_m4dmr" or "rifle_bullpup",
        "att_suppressor_762" => w is "rifle_kestrel" or "rifle_akm" or "rifle_akwood" or "lmg_rpk" or "rifle_mosin" or "rifle_mosin_pu" or "rifle_enfield" or "rifle_hunting" or "sniper_harrow" or "rifle_fal" or "rifle_t17" or "rifle_sks" or "rifle_svd" or "sniper_chassis",
        "att_reddot" or "att_holo" => (Assault(w) || Smg(w) || Shotgun(w) && w != "shotgun_double") && !BuiltInOptic(w),
        "att_acog" => Assault(w) && !BuiltInOptic(w),
        "att_scope8" => (Assault(w) || w is "rifle_mosin" or "rifle_enfield" or "rifle_hunting") && !BuiltInOptic(w),
        "att_vgrip" => Assault(w) || Smg(w) || w == "shotgun_tactical",
        "att_agrip" => Assault(w) || Smg(w),
        "att_laser" or "att_flashlight" => Pistol(w) || Smg(w) || Assault(w) || Shotgun(w),
        _ => false,
    };

    /// <summary>Kept for older callers: any suppressor fits this weapon.</summary>
    public static bool AcceptsSuppressor(string weaponId) => Fits(weaponId, "att_suppressor") || Fits(weaponId, "att_suppressor_556") || Fits(weaponId, "att_suppressor_762");

    static List<string> Tokens(string? metadata) => (metadata ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>
    /// Mounts an accessory (suppressor, optic, grip, laser, light) on a weapon in the same container: the accessory item
    /// is used up and the weapon's metadata records it, so it stays on the gun when it is dropped, traded or looted.
    /// </summary>
    public Task<ItemDto> AttachAsync(string operationId, Guid weaponId, Guid accessoryId, Guid? actorCharacterId, CancellationToken ct) =>
        idempotency.RunAsync(operationId, "item.attach", async () =>
        {
            var gun = await db.Items.FirstOrDefaultAsync(i => i.Id == weaponId, ct) ?? throw GameException.NotFound("Item");
            var acc = await db.Items.FirstOrDefaultAsync(i => i.Id == accessoryId, ct) ?? throw GameException.NotFound("Accessory");
            if (!Attachments.TryGetValue(acc.DefinitionId, out var info)) throw GameException.Invalid("not_accessory", "Item is not a weapon accessory.");
            if (!Fits(gun.DefinitionId, acc.DefinitionId)) throw GameException.Invalid("incompatible", "This accessory does not fit this weapon.");
            if (gun.ContainerId != acc.ContainerId) throw GameException.Invalid("not_together", "Weapon and accessory must be in the same inventory.");
            var tokens = Tokens(gun.Metadata);
            if (tokens.Any(t => Attachments.Values.Any(a => a.Token == t && a.Slot == info.Slot)))
                throw GameException.Conflict("already_attached", info.Slot == "muzzle" ? "Weapon already has a suppressor." : "That slot of the weapon is already taken.");
            var from = await db.Containers.FirstAsync(c => c.Id == gun.ContainerId, ct);
            if (actorCharacterId is { } actor) await EnsureAccessAsync(actor, from, ct);
            Take(acc, 1);
            tokens.Add(info.Token);
            gun.Metadata = string.Join(',', tokens);
            gun.Version++;
            await db.SaveChangesAsync(ct);
            var def = await db.ItemDefinitions.FirstAsync(d => d.Id == gun.DefinitionId, ct);
            return ToDto(gun, def);
        }, ct);

    /// <summary>Takes an accessory off (the suppressor when none is named): it goes back into the weapon's container.</summary>
    public Task<ItemDto> DetachAsync(string operationId, Guid weaponId, Guid? actorCharacterId, CancellationToken ct, string? accessory = null) =>
        idempotency.RunAsync(operationId, "item.detach", async () =>
        {
            var gun = await db.Items.FirstOrDefaultAsync(i => i.Id == weaponId, ct) ?? throw GameException.NotFound("Item");
            var tokens = Tokens(gun.Metadata);
            var token = accessory is null ? tokens.FirstOrDefault(t => t.StartsWith("suppressor")) : tokens.FirstOrDefault(t => t == accessory);
            if (token is null) throw GameException.Invalid("no_accessory", "Weapon has no such accessory.");
            var from = await db.Containers.FirstAsync(c => c.Id == gun.ContainerId, ct);
            if (actorCharacterId is { } actor) await EnsureAccessAsync(actor, from, ct);
            var defId = Attachments.First(kv => kv.Value.Token == token).Key;
            await CreateItemsAsync(defId, 1, gun.ContainerId, "detach", ct);
            tokens.Remove(token);
            gun.Metadata = tokens.Count > 0 ? string.Join(',', tokens) : null;
            gun.Version++;
            await db.SaveChangesAsync(ct);
            var def = await db.ItemDefinitions.FirstAsync(d => d.Id == gun.DefinitionId, ct);
            return ToDto(gun, def);
        }, ct);

    /// <summary>Applies wear to a weapon/tool/clothing item. Durability 0 = broken but kept.</summary>
    public async Task<ItemDto> SetDurabilityAsync(Guid itemId, double durability, CancellationToken ct)
    {
        var item = await db.Items.FirstOrDefaultAsync(i => i.Id == itemId, ct) ?? throw GameException.NotFound("Item");
        var def = await db.ItemDefinitions.FirstAsync(d => d.Id == item.DefinitionId, ct);
        if (!def.HasDurability) throw GameException.Invalid("no_durability", "Item has no durability.");
        item.Durability = Math.Clamp(durability, 0, 100);
        item.Version++;
        await db.SaveChangesAsync(ct);
        return ToDto(item, def);
    }

    /// <summary>Creates new items (admin give, trader purchase, crafting). Caller is responsible for saving.</summary>
    public async Task<List<ItemInstance>> CreateItemsAsync(string definitionId, int quantity, Guid containerId, string origin, CancellationToken ct, string? metadata = null)
    {
        var def = await db.ItemDefinitions.FirstOrDefaultAsync(d => d.Id == definitionId, ct) ?? throw GameException.NotFound($"Item definition '{definitionId}'");
        if (quantity <= 0 || quantity > 10_000) throw GameException.Invalid("invalid_quantity", "Invalid quantity.");
        var container = await db.Containers.FirstOrDefaultAsync(c => c.Id == containerId, ct) ?? throw GameException.NotFound("Container");
        var weight = await ContainerWeightAsync(containerId, ct);
        if (weight + def.Weight * quantity > container.MaxWeight + 1e-9)
            throw GameException.Conflict("container_overweight", "Not enough capacity in target container.");

        var created = new List<ItemInstance>();
        var remaining = quantity;
        while (remaining > 0)
        {
            var n = Math.Min(remaining, Math.Max(def.MaxStack, 1));
            var item = new ItemInstance { DefinitionId = def.Id, Quantity = n, ContainerId = containerId, Origin = origin, CreatedAt = Now, Metadata = metadata };
            db.Items.Add(item);
            created.Add(item);
            remaining -= n;
        }
        var slotsUsed = await db.Items.CountAsync(i => i.ContainerId == containerId, ct);
        if (slotsUsed + created.Count > container.MaxSlots)
            throw GameException.Conflict("container_full", "No free slot in target container.");
        return created;
    }

    async Task<double> ContainerWeightAsync(Guid containerId, CancellationToken ct)
    {
        var rows = await (from i in db.Items
                          join d in db.ItemDefinitions on i.DefinitionId equals d.Id
                          where i.ContainerId == containerId
                          select new { i.Quantity, d.Weight }).ToListAsync(ct);
        return rows.Sum(r => r.Quantity * r.Weight);
    }

    /// <summary>Server-side access rules for containers (the game server additionally enforces physical proximity).</summary>
    async Task EnsureAccessAsync(Guid characterId, Container container, CancellationToken ct)
    {
        var character = await db.Characters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == characterId, ct) ?? throw GameException.NotFound("Character");
        if (!character.Alive) throw GameException.Forbidden("character_dead", "Dead characters cannot move items.");
        switch (container.Kind)
        {
            case ContainerKind.CharacterInventory when container.OwnerRefId != characterId:
                throw GameException.Forbidden("not_your_inventory", "Cannot access another player's inventory.");
            case ContainerKind.Safe:
            {
                var structure = await db.Structures.AsNoTracking().FirstOrDefaultAsync(s => s.ContainerId == container.Id, ct);
                if (structure is null || structure.Destroyed) break; // destroyed safe = raided, open to everyone
                var member = await db.BaseMembers.AnyAsync(m => m.BaseId == structure.BaseId && m.AccountId == character.AccountId, ct)
                             || await db.Bases.AnyAsync(b => b.Id == structure.BaseId && b.OwnerAccountId == character.AccountId, ct);
                if (!member) throw GameException.Forbidden("safe_locked", "Safe is locked.");
                break;
            }
            case ContainerKind.VehicleTrunk:
            {
                var vehicle = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.TrunkContainerId == container.Id, ct);
                if (vehicle is { Locked: true, Destroyed: false } && vehicle.OwnerAccountId != character.AccountId)
                    throw GameException.Forbidden("vehicle_locked", "Vehicle is locked.");
                break;
            }
            case ContainerKind.Trader:
                throw GameException.Forbidden("trader_container", "Use the trader endpoints.");
        }
    }

    /// <summary>When a world loot container is emptied, its spawn point starts the respawn timer.</summary>
    async Task OnContainerMaybeEmptiedAsync(Container from, ItemInstance movedItem, CancellationToken ct)
    {
        if (from.Kind is not (ContainerKind.WorldLoot or ContainerKind.GroundPile)) return;
        var stillHasItems = await db.Items.AnyAsync(i => i.ContainerId == from.Id && i.Id != movedItem.Id, ct)
                            || (movedItem.ContainerId == from.Id && movedItem.Quantity > 0 && db.Entry(movedItem).State != EntityState.Deleted);
        if (stillHasItems) return;
        if (from.Kind == ContainerKind.GroundPile) { db.Containers.Remove(from); return; }   // picked clean: the pile is gone
        var point = await db.LootSpawnPoints.FirstOrDefaultAsync(p => p.ContainerId == from.Id, ct);
        if (point is null) return;
        var settings = await db.Settings.AsNoTracking().FirstAsync(ct);
        point.NextSpawnAt = Now.AddMinutes(settings.LootRespawnMinutes);
    }

    // -----------------------------------------------------------------------
    // Loot spawning
    // -----------------------------------------------------------------------

    public record SpawnPointInput(Guid? Id, string Region, int DangerTier, string? Categories, Vec3 Position);
    public record SpawnPointDto(Guid Id, Guid ContainerId, string Region, int DangerTier, Vec3 Position, bool HasItems, string? ItemId = null, string? ItemName = null);

    public async Task<IReadOnlyList<SpawnPointDto>> ListSpawnPointsAsync(CancellationToken ct)
    {
        var points = await db.LootSpawnPoints.AsNoTracking().ToListAsync(ct);
        // What lies on each spot (first item), so clients can show the right model on the ground.
        var lying = (await db.Items.AsNoTracking()
            .Where(i => db.LootSpawnPoints.Any(p => p.ContainerId == i.ContainerId))
            .Select(i => new { i.ContainerId, i.DefinitionId }).ToListAsync(ct))
            .GroupBy(i => i.ContainerId).ToDictionary(g => g.Key, g => g.Min(i => i.DefinitionId)!);
        var names = await db.ItemDefinitions.AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        return points.Select(p => new SpawnPointDto(p.Id, p.ContainerId, p.Region, p.DangerTier, new Vec3(p.PosX, p.PosY, p.PosZ),
            lying.ContainsKey(p.ContainerId), lying.GetValueOrDefault(p.ContainerId),
            lying.TryGetValue(p.ContainerId, out var d) ? names.GetValueOrDefault(d) : null)).ToList();
    }

    public async Task<int> UpsertSpawnPointsAsync(IReadOnlyList<SpawnPointInput> points, CancellationToken ct)
    {
        foreach (var p in points)
        {
            if (p.DangerTier is < 1 or > 5) throw GameException.Invalid("invalid_tier", "DangerTier must be 1-5.");
            var existing = p.Id is { } id ? await db.LootSpawnPoints.FirstOrDefaultAsync(x => x.Id == id, ct) : null;
            if (existing is null)
            {
                var container = new Container { Kind = ContainerKind.WorldLoot, MaxWeight = 200, MaxSlots = 10, PosX = p.Position.X, PosY = p.Position.Y, PosZ = p.Position.Z, CreatedAt = Now };
                existing = new LootSpawnPoint { Id = p.Id ?? Guid.NewGuid(), ContainerId = container.Id, NextSpawnAt = Now };
                container.OwnerRefId = existing.Id;
                db.Containers.Add(container);
                db.LootSpawnPoints.Add(existing);
            }
            existing.Region = p.Region;
            existing.DangerTier = p.DangerTier;
            if (existing.Categories != (p.Categories ?? "") && db.Entry(existing).State != EntityState.Added)
            {
                // The map changed what this spot holds: clear the stale loot and restock it on the next tick.
                db.Items.RemoveRange(await db.Items.Where(i => i.ContainerId == existing.ContainerId && i.Origin == "loot").ToListAsync(ct));
                existing.NextSpawnAt = Now;
                existing.LastDefinitionId = null;
            }
            existing.Categories = p.Categories ?? "";
            existing.PosX = p.Position.X; existing.PosY = p.Position.Y; existing.PosZ = p.Position.Z;
        }
        await db.SaveChangesAsync(ct);
        return points.Count;
    }

    /// <summary>
    /// Spawns loot on every due, empty spawn point. State lives in the database, so restarts or repeated ticks
    /// never stack duplicate loot: a point only spawns when its container is empty and its timer elapsed.
    /// </summary>
    public async Task<IReadOnlyList<SpawnedLoot>> SpawnTickAsync(int maxPoints, CancellationToken ct)
    {
        var settings = await db.Settings.AsNoTracking().FirstAsync(ct);
        var defs = await db.ItemDefinitions.AsNoTracking().Where(d => d.Category != ItemCategory.Key).ToListAsync(ct);
        var due = await db.LootSpawnPoints
            .Where(p => p.NextSpawnAt != null && p.NextSpawnAt <= Now && !db.Items.Any(i => i.ContainerId == p.ContainerId))
            .OrderBy(p => p.NextSpawnAt).Take(Math.Clamp(maxPoints, 1, 5_000)).ToListAsync(ct);

        var spawned = new List<SpawnedLoot>();
        foreach (var point in due)
        {
            // Timer is cleared while loot lies there; it restarts when a player takes the last item.
            point.NextSpawnAt = null;
            var def = RollDefinition(defs, point, settings.LootMultiplier);
            if (def is null) continue;
            var maxQty = def.MaxStack == 1 ? 1 : Math.Max(1, (int)Math.Round(Math.Min(def.MaxStack, 10) * Math.Min(settings.LootMultiplier, 5) / 2));
            var qty = random.Next(1, maxQty + 1);
            var durability = def.HasDurability ? random.Next(35, 101) : 100;
            var item = new ItemInstance { DefinitionId = def.Id, Quantity = qty, Durability = durability, ContainerId = point.ContainerId, Origin = "loot", CreatedAt = Now };
            point.LastDefinitionId = def.Id;
            db.Items.Add(item);
            spawned.Add(new SpawnedLoot(point.Id, item.Id, def.Id, qty));
        }
        await db.SaveChangesAsync(ct);
        return spawned;
    }

    /// <summary>Rarity weights shift towards rare items in more dangerous regions; the loot multiplier boosts rarer tiers.</summary>
    static readonly double[][] RarityWeightsByTier =
    [
        [70, 22, 7, 1, 0],      // tier 1: villages, farms
        [55, 28, 13, 3.5, 0.5], // tier 2: towns, gas stations
        [40, 30, 20, 8, 2],     // tier 3: cities, hospitals, police
        [25, 30, 27, 14, 4],    // tier 4: industrial, airport
        [10, 25, 33, 22, 10],   // tier 5: military, bunkers, contaminated zones
    ];

    ItemDefinition? RollDefinition(List<ItemDefinition> defs, LootSpawnPoint point, double lootMultiplier)
    {
        var categories = point.Categories.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => Enum.TryParse<ItemCategory>(c, true, out var cat) ? cat : (ItemCategory?)null)
            .Where(c => c is not null).Select(c => c!.Value).ToHashSet();
        var pool = categories.Count == 0 ? defs : defs.Where(d => categories.Contains(d.Category)).ToList();
        // Same spot, different find: never restock the item that lay here last (unless it is the only option).
        if (point.LastDefinitionId is { } last && pool.Count > 1) pool = pool.Where(d => d.Id != last).ToList();
        if (pool.Count == 0) return null;
        // Pick the category first so a large category (e.g. many clothing items) does not crowd out the others.
        var present = pool.Select(d => d.Category).Distinct().ToList();
        if (present.Count > 1)
        {
            // Guns and their ammo turn up more often than an even share (players asked to find more weapons lying around).
            static double Share(ItemCategory c) => c switch { ItemCategory.Weapon => 2.4, ItemCategory.Ammo => 1.6, _ => 1.0 };
            var pick = random.NextDouble() * present.Sum(Share);
            var category = present[^1];
            foreach (var c in present) { pick -= Share(c); if (pick <= 0) { category = c; break; } }
            pool = pool.Where(d => d.Category == category).ToList();
        }

        var weights = RarityWeightsByTier[point.DangerTier - 1].Select((w, i) => i == 0 ? w : w * lootMultiplier).ToArray();
        var available = pool.Select(d => d.Rarity).Distinct().ToHashSet();
        var total = Enumerable.Range(0, 5).Where(i => available.Contains((Rarity)i)).Sum(i => weights[i]);
        if (total <= 0) return pool[random.Next(pool.Count)];
        var roll = random.NextDouble() * total;
        var rarity = Rarity.Common;
        for (var i = 0; i < 5; i++)
        {
            if (!available.Contains((Rarity)i)) continue;
            roll -= weights[i];
            if (roll <= 0) { rarity = (Rarity)i; break; }
            rarity = (Rarity)i;
        }
        var candidates = pool.Where(d => d.Rarity == rarity).ToList();
        return candidates[random.Next(candidates.Count)];
    }

    public async Task<int> DespawnExpiredContainersAsync(CancellationToken ct)
    {
        var expired = await db.Containers.Where(c => c.ExpiresAt != null && c.ExpiresAt <= Now).ToListAsync(ct);
        if (expired.Count == 0) return 0;
        var ids = expired.Select(c => c.Id).ToList();
        db.Items.RemoveRange(await db.Items.Where(i => ids.Contains(i.ContainerId)).ToListAsync(ct));
        db.Containers.RemoveRange(expired);
        audit.Log(Actor.System, "containers.despawn", details: new { count = expired.Count });
        await db.SaveChangesAsync(ct);
        return expired.Count;
    }
}
