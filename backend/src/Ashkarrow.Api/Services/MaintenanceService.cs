namespace Ashkarrow.Api.Services;

public class MaintenanceOptions
{
    public bool Enabled { get; set; } = true;
    public int IntervalSeconds { get; set; } = 60;
    public int LootPointsPerTick { get; set; } = 2000;
}

/// <summary>Background jobs: base upkeep/decay, corpse despawn and loot respawn.</summary>
public class MaintenanceService(IServiceScopeFactory scopes, Microsoft.Extensions.Options.IOptions<MaintenanceOptions> options, ILogger<MaintenanceService> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.Value.IntervalSeconds)));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var bases = scope.ServiceProvider.GetRequiredService<BaseService>();
                var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
                var upkeep = await bases.RunUpkeepAsync(stoppingToken);
                var despawned = await inventory.DespawnExpiredContainersAsync(stoppingToken);
                var spawned = await inventory.SpawnTickAsync(options.Value.LootPointsPerTick, stoppingToken);
                if (upkeep.Decayed + upkeep.BasesDeleted + despawned + spawned.Count > 0)
                    log.LogInformation("Maintenance: decayed {Decayed} bases, deleted {Deleted}, despawned {Despawned} containers, spawned {Spawned} loot",
                        upkeep.Decayed, upkeep.BasesDeleted, despawned, spawned.Count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Maintenance tick failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
