using System.ComponentModel.DataAnnotations;

namespace Ashkarrow.Api.Domain;

// ---------------------------------------------------------------------------
// Accounts, roles and punishments
// ---------------------------------------------------------------------------

public class Account
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(32)] public string Username { get; set; } = "";
    [MaxLength(32)] public string NormalizedUsername { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    [MaxLength(32)] public string Role { get; set; } = RoleNames.Player;
    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public bool IsOnline { get; set; }
    /// <summary>Virtual currency carried by the character (lost on death if dropped as cash item in future).</summary>
    public long Wallet { get; set; }
    /// <summary>Virtual bank balance (safe from death).</summary>
    public long Bank { get; set; }
    [ConcurrencyCheck] public int Version { get; set; }
}

public class Role
{
    [Key, MaxLength(32)] public string Name { get; set; } = "";
    /// <summary>Higher rank can manage lower ranks. Owner = 100.</summary>
    public int Rank { get; set; }
    /// <summary>Comma separated permission keys (see <see cref="Permissions"/>).</summary>
    public string PermissionsCsv { get; set; } = "";

    public IReadOnlySet<string> PermissionSet() =>
        PermissionsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
}

public class Ban
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    [MaxLength(500)] public string Reason { get; set; } = "";
    public Guid? IssuedById { get; set; }
    public DateTime IssuedAt { get; set; }
    /// <summary>null = permanent.</summary>
    public DateTime? ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public Guid? RevokedById { get; set; }
}

public class Kick
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    [MaxLength(500)] public string Reason { get; set; } = "";
    public Guid? IssuedById { get; set; }
    public DateTime IssuedAt { get; set; }
}

public class AuditLog
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    /// <summary>null = system or game server.</summary>
    public Guid? ActorAccountId { get; set; }
    [MaxLength(64)] public string ActorName { get; set; } = "";
    [MaxLength(64)] public string Action { get; set; } = "";
    public Guid? TargetAccountId { get; set; }
    [MaxLength(32)] public string? TargetType { get; set; }
    [MaxLength(64)] public string? TargetId { get; set; }
    /// <summary>JSON describing the change (before/after where applicable).</summary>
    public string Details { get; set; } = "{}";
}

public class AntiCheatEvent
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public Guid AccountId { get; set; }
    public Guid? CharacterId { get; set; }
    [MaxLength(64)] public string Kind { get; set; } = "";
    public string Details { get; set; } = "{}";
}

/// <summary>Commands issued by staff that the dedicated server must execute in-game (teleport, revive, ...).</summary>
public class AdminCommand
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TargetAccountId { get; set; }
    [MaxLength(32)] public string Type { get; set; } = "";
    public string PayloadJson { get; set; } = "{}";
    public Guid IssuedById { get; set; }
    public DateTime IssuedAt { get; set; }
    public DateTime? AckedAt { get; set; }
    [MaxLength(200)] public string? Result { get; set; }
}

// ---------------------------------------------------------------------------
// Characters and survival state
// ---------------------------------------------------------------------------

[Flags]
public enum Fracture { None = 0, LeftArm = 1, RightArm = 2, LeftLeg = 4, RightLeg = 8 }

public class Character
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    [MaxLength(32)] public string Name { get; set; } = "";
    [MaxLength(2000)] public string AppearanceJson { get; set; } = "{}";
    public bool Alive { get; set; } = true;

    public double Health { get; set; } = 100;
    public double Hunger { get; set; } = 100;      // 100 = satiated
    public double Thirst { get; set; } = 100;      // 100 = hydrated
    public double Energy { get; set; } = 100;
    public double Stamina { get; set; } = 100;
    public double BodyTemperature { get; set; } = 36.6;
    public double BleedingRate { get; set; }       // HP lost per minute
    public double Infection { get; set; }          // 0..100
    public Fracture Fractures { get; set; }

    public double PosX { get; set; }
    public double PosY { get; set; }
    public double PosZ { get; set; }
    public double Yaw { get; set; }
    public DateTime? LastStateAt { get; set; }
    /// <summary>Position jumps are allowed until this time (admin teleport, respawn).</summary>
    public DateTime? TeleportAllowedUntil { get; set; }

    public Guid InventoryContainerId { get; set; }
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public DateTime CreatedAt { get; set; }
    [ConcurrencyCheck] public int Version { get; set; }
}

// ---------------------------------------------------------------------------
// Items, containers and loot
// ---------------------------------------------------------------------------

public enum ItemCategory { Weapon, Ammo, Food, Medical, BuildingMaterial, Explosive, VehiclePart, Clothing, MilitaryGear, Tool, Rare, Key, Resource, Storage }
public enum Rarity { Common, Uncommon, Rare, Epic, Legendary }

public class ItemDefinition
{
    [Key, MaxLength(64)] public string Id { get; set; } = "";
    [MaxLength(64)] public string Name { get; set; } = "";
    public ItemCategory Category { get; set; }
    public Rarity Rarity { get; set; }
    public double Weight { get; set; }
    public int MaxStack { get; set; } = 1;
    public bool HasDurability { get; set; }
}

public enum ContainerKind { CharacterInventory, Corpse, WorldLoot, Storage, Safe, VehicleTrunk, Trader, GroundPile }

public class Container
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ContainerKind Kind { get; set; }
    /// <summary>Character id, structure id, vehicle id or spawn point id depending on <see cref="Kind"/>.</summary>
    public Guid? OwnerRefId { get; set; }
    public double MaxWeight { get; set; } = 50;
    public int MaxSlots { get; set; } = 40;
    public double PosX { get; set; }
    public double PosY { get; set; }
    public double PosZ { get; set; }
    public DateTime CreatedAt { get; set; }
    /// <summary>Corpses and dropped piles despawn after this time.</summary>
    public DateTime? ExpiresAt { get; set; }
}

public class ItemInstance
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(64)] public string DefinitionId { get; set; } = "";
    public int Quantity { get; set; } = 1;
    public double Durability { get; set; } = 100;
    public Guid ContainerId { get; set; }
    public int? Slot { get; set; }
    /// <summary>Free-form data (e.g. vehicle key id, attached accessories).</summary>
    [MaxLength(1000)] public string? Metadata { get; set; }
    [MaxLength(32)] public string Origin { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    [ConcurrencyCheck] public int Version { get; set; }
}

public class LootSpawnPoint
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(64)] public string Region { get; set; } = "";
    /// <summary>1 (safe village) .. 5 (military / contaminated zone).</summary>
    public int DangerTier { get; set; } = 1;
    /// <summary>Comma separated categories this point may spawn ("" = any).</summary>
    [MaxLength(200)] public string Categories { get; set; } = "";
    public double PosX { get; set; }
    public double PosY { get; set; }
    public double PosZ { get; set; }
    public Guid ContainerId { get; set; }
    /// <summary>When the point may spawn again; null while its loot is still lying there.</summary>
    public DateTime? NextSpawnAt { get; set; }
    /// <summary>The item that lay here last, so the next restock brings something different.</summary>
    [MaxLength(64)] public string? LastDefinitionId { get; set; }
}

/// <summary>Idempotency record: every state-changing game server call carries an operation id.
/// A retried call (lost connection, server restart) returns the stored result instead of applying twice.</summary>
public class ProcessedOperation
{
    [Key, MaxLength(80)] public string OperationId { get; set; } = "";
    [MaxLength(64)] public string Kind { get; set; } = "";
    public string ResultJson { get; set; } = "{}";
    public DateTime At { get; set; }
}

// ---------------------------------------------------------------------------
// Bases and raids
// ---------------------------------------------------------------------------

public class BaseTierConfig
{
    [Key] public int Level { get; set; }
    [MaxLength(32)] public string Name { get; set; } = "";
    [MaxLength(32)] public string Material { get; set; } = "";
    /// <summary>HP of a standard defensive structure (wall/door) of this tier.</summary>
    public double StructureHp { get; set; }
    /// <summary>C4 charges needed to destroy one standard defensive structure.</summary>
    public int C4Required { get; set; }
    public int MaxMembers { get; set; }
    public int UpgradeCost { get; set; }
    public int UpkeepCostPerDay { get; set; }
}

public enum BasePermission { Access = 1, Build = 2, Admin = 3 }

public class Base
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(48)] public string Name { get; set; } = "";
    public Guid? OwnerAccountId { get; set; }
    /// <summary>Reserved for the clan system (Etapa 6).</summary>
    public Guid? ClanId { get; set; }
    public int Tier { get; set; } = 1;
    public double PosX { get; set; }
    public double PosY { get; set; }
    public double PosZ { get; set; }
    public double Radius { get; set; } = 30;
    public DateTime CreatedAt { get; set; }
    public DateTime UpkeepPaidUntil { get; set; }
    public DateTime? LastDecayAt { get; set; }
    /// <summary>Admin-granted raid protection.</summary>
    public DateTime? ProtectedUntil { get; set; }
    [ConcurrencyCheck] public int Version { get; set; }
}

public class BaseMember
{
    public Guid BaseId { get; set; }
    public Guid AccountId { get; set; }
    public BasePermission Permission { get; set; }
    public DateTime AddedAt { get; set; }
}

public enum StructureKind
{
    Foundation, Wall, Door, Gate, Window, Safe, Chest, Garage, Generator, Light, Camera,
    Tower, Alarm, Workbench, PropertyTerminal
}

public class Structure
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BaseId { get; set; }
    public StructureKind Kind { get; set; }
    public double MaxHp { get; set; }
    public double Hp { get; set; }
    public bool Destroyed { get; set; }
    public double PosX { get; set; }
    public double PosY { get; set; }
    public double PosZ { get; set; }
    public double Yaw { get; set; }
    public string? CodeHash { get; set; }
    public int FailedCodeAttempts { get; set; }
    public DateTime? CodeLockedUntil { get; set; }
    public Guid? ContainerId { get; set; }
    public DateTime? LastDamagedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    [ConcurrencyCheck] public int Version { get; set; }
}

public class DamageEvent
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public Guid BaseId { get; set; }
    public Guid StructureId { get; set; }
    public Guid? AttackerAccountId { get; set; }
    public Guid? AttackerCharacterId { get; set; }
    [MaxLength(32)] public string Source { get; set; } = "";
    public double Amount { get; set; }
    public double HpAfter { get; set; }
    public bool Destroyed { get; set; }
}

public class RaidAlert
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public Guid BaseId { get; set; }
    public Guid StructureId { get; set; }
    public bool AlarmTriggered { get; set; }
    [MaxLength(200)] public string Message { get; set; } = "";
}

// ---------------------------------------------------------------------------
// Vehicles
// ---------------------------------------------------------------------------

public enum VehicleType { Hatchback, Sedan, Pickup4x4, Suv, Motorcycle, CargoTruck, MilitaryJeep, ArmoredCarrier, DirtBike, Helicopter }

public class VehicleTypeConfig
{
    [Key] public VehicleType Type { get; set; }
    [MaxLength(48)] public string Name { get; set; } = "";
    public double MaxSpeedKmh { get; set; }
    public int Seats { get; set; }
    public double TrunkCapacityKg { get; set; }
    public double FuelCapacityL { get; set; }
    public double ConsumptionLPer100Km { get; set; }
    public double BodyHp { get; set; }
    public int Price { get; set; }
}

public class Vehicle
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public VehicleType Type { get; set; }
    public Guid? OwnerAccountId { get; set; }
    public Guid KeyId { get; set; } = Guid.NewGuid();
    public bool Locked { get; set; }
    public double Fuel { get; set; }
    public double BodyHp { get; set; }
    public double EngineHp { get; set; } = 100;
    public double BatteryCharge { get; set; } = 100;
    public double TireFL { get; set; } = 100;
    public double TireFR { get; set; } = 100;
    public double TireRL { get; set; } = 100;
    public double TireRR { get; set; } = 100;
    public bool HeadlightsOk { get; set; } = true;
    public double PosX { get; set; }
    public double PosY { get; set; }
    public double PosZ { get; set; }
    public double Yaw { get; set; }
    public Guid TrunkContainerId { get; set; }
    public bool Destroyed { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastStateAt { get; set; }
    [ConcurrencyCheck] public int Version { get; set; }
}

// ---------------------------------------------------------------------------
// Economy (virtual currency only)
// ---------------------------------------------------------------------------

public class WalletTransaction
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public Guid AccountId { get; set; }
    [MaxLength(16)] public string Account { get; set; } = "wallet"; // wallet | bank
    public long Amount { get; set; }
    public long BalanceAfter { get; set; }
    [MaxLength(32)] public string Kind { get; set; } = "";
    [MaxLength(200)] public string Reference { get; set; } = "";
}

public class TraderPrice
{
    [Key, MaxLength(64)] public string ItemDefinitionId { get; set; } = "";
    public int BuyPrice { get; set; }
    public int SellPrice { get; set; }
    public bool Enabled { get; set; } = true;
}
