using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Ashkarrow.Api.Domain;

namespace Ashkarrow.Api.Data;

public class GameDb(DbContextOptions<GameDb> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Ban> Bans => Set<Ban>();
    public DbSet<Kick> Kicks => Set<Kick>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<AntiCheatEvent> AntiCheatEvents => Set<AntiCheatEvent>();
    public DbSet<AdminCommand> AdminCommands => Set<AdminCommand>();
    public DbSet<GameSettings> Settings => Set<GameSettings>();
    public DbSet<Character> Characters => Set<Character>();
    public DbSet<ItemDefinition> ItemDefinitions => Set<ItemDefinition>();
    public DbSet<Container> Containers => Set<Container>();
    public DbSet<ItemInstance> Items => Set<ItemInstance>();
    public DbSet<LootSpawnPoint> LootSpawnPoints => Set<LootSpawnPoint>();
    public DbSet<ProcessedOperation> ProcessedOperations => Set<ProcessedOperation>();
    public DbSet<BaseTierConfig> BaseTiers => Set<BaseTierConfig>();
    public DbSet<Base> Bases => Set<Base>();
    public DbSet<BaseMember> BaseMembers => Set<BaseMember>();
    public DbSet<Structure> Structures => Set<Structure>();
    public DbSet<DamageEvent> DamageEvents => Set<DamageEvent>();
    public DbSet<RaidAlert> RaidAlerts => Set<RaidAlert>();
    public DbSet<VehicleTypeConfig> VehicleTypes => Set<VehicleTypeConfig>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<WalletTransaction> WalletTransactions => Set<WalletTransaction>();
    public DbSet<TraderPrice> TraderPrices => Set<TraderPrice>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Account>().HasIndex(a => a.NormalizedUsername).IsUnique();
        b.Entity<Ban>().HasIndex(x => x.AccountId);
        b.Entity<AuditLog>().HasIndex(x => x.At);
        b.Entity<AuditLog>().HasIndex(x => x.TargetAccountId);
        b.Entity<AdminCommand>().HasIndex(x => new { x.AckedAt, x.IssuedAt });
        b.Entity<Character>().HasIndex(c => c.AccountId).IsUnique();
        b.Entity<ItemInstance>().HasIndex(i => i.ContainerId);
        b.Entity<Container>().HasIndex(c => new { c.Kind, c.OwnerRefId });
        b.Entity<BaseMember>().HasKey(m => new { m.BaseId, m.AccountId });
        b.Entity<Structure>().HasIndex(s => s.BaseId);
        b.Entity<DamageEvent>().HasIndex(d => new { d.BaseId, d.At });
        b.Entity<RaidAlert>().HasIndex(r => new { r.BaseId, r.At });
        b.Entity<Vehicle>().HasIndex(v => v.OwnerAccountId);
        b.Entity<WalletTransaction>().HasIndex(t => new { t.AccountId, t.At });

        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        b.Entity<GameSettings>().Property(s => s.RaidWindows)
            .HasConversion(
                v => JsonSerializer.Serialize(v, json),
                v => JsonSerializer.Deserialize<List<RaidWindow>>(v, json) ?? new List<RaidWindow>(),
                new ValueComparer<List<RaidWindow>>(
                    (a, c) => JsonSerializer.Serialize(a, json) == JsonSerializer.Serialize(c, json),
                    v => JsonSerializer.Serialize(v, json).GetHashCode(),
                    v => JsonSerializer.Deserialize<List<RaidWindow>>(JsonSerializer.Serialize(v, json), json)!));

        // Store enums as strings so the database stays readable and reorder-safe.
        b.Entity<ItemDefinition>().Property(x => x.Category).HasConversion<string>().HasMaxLength(32);
        b.Entity<ItemDefinition>().Property(x => x.Rarity).HasConversion<string>().HasMaxLength(16);
        b.Entity<Container>().Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
        b.Entity<Structure>().Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
        b.Entity<BaseMember>().Property(x => x.Permission).HasConversion<string>().HasMaxLength(16);
        b.Entity<VehicleTypeConfig>().Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
        b.Entity<Vehicle>().Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
        b.Entity<GameSettings>().Property(x => x.Perspective).HasConversion<string>().HasMaxLength(32);
        b.Entity<GameSettings>().Property(x => x.Weather).HasConversion<string>().HasMaxLength(16);
    }

    /// <summary>Inserts default rows that do not exist yet. Never overwrites admin changes.</summary>
    public async Task SeedAsync(CancellationToken ct = default)
    {
        if (!await Settings.AnyAsync(ct)) Settings.Add(new GameSettings());
        await AddMissing(Roles, Permissions.DefaultRoles(), r => r.Name, ct);
        await AddMissing(ItemDefinitions, SeedData.Items(), i => i.Id, ct);
        // Portuguese names: rename items that still have the old default English name (admin edits are kept).
        var names = SeedData.Items().ToDictionary(i => i.Id, i => i.Name);
        foreach (var item in await ItemDefinitions.ToListAsync(ct))
            if ((SeedData.LegacyItemNames.TryGetValue(item.Id, out var old) && item.Name == old
                 || SeedData.PreviousItemNames.TryGetValue(item.Id, out var previous) && item.Name == previous) && names.TryGetValue(item.Id, out var pt))
                item.Name = pt;
        // The wooden chest moved from building materials to the storage category (sold by the storage merchant).
        if (await ItemDefinitions.FindAsync(["base_chest"], ct) is { Category: ItemCategory.BuildingMaterial } chest) chest.Category = ItemCategory.Storage;
        await AddMissing(BaseTiers, SeedData.BaseTiers(), t => t.Level, ct);
        await AddMissing(VehicleTypes, SeedData.VehicleTypes(), v => v.Type, ct);
        await AddMissing(TraderPrices, SeedData.TraderPrices(), p => p.ItemDefinitionId, ct);
        await SaveChangesAsync(ct);
    }

    static async Task AddMissing<T, TKey>(DbSet<T> set, IEnumerable<T> defaults, Func<T, TKey> key, CancellationToken ct)
        where T : class
    {
        var existing = (await set.ToListAsync(ct)).Select(key).ToHashSet();
        set.AddRange(defaults.Where(d => !existing.Contains(key(d))));
    }
}
