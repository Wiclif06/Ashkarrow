using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Services;
using Ashkarrow.Api.Endpoints;
using static Ashkarrow.Tests.TestHost;

namespace Ashkarrow.Tests;

public class InventoryTests
{
    [Fact]
    public async Task Join_creates_persistent_character_with_starter_kit()
    {
        using var host = new TestHost();
        var (auth, c) = await host.PlayerAsync("newbie");
        var inv = await Get<ContainerDto>(host.As(auth.Token), "/me/inventory");
        Assert.Equal(5, inv.Items.Count);

        var again = await Post<JoinResult>(host.GameServer(), $"/server/players/{auth.AccountId}/join", new { });
        Assert.False(again.Created);
        Assert.Equal(c.Id, again.Character.Id);
        Assert.True(again.NewPlayerProtected);
    }

    [Fact]
    public async Task Retried_move_is_applied_exactly_once()
    {
        using var host = new TestHost();
        var (a, ca) = await host.PlayerAsync("alice");
        var server = host.GameServer();
        var crate = await StorageContainerAsync(host);
        var beans = (await Get<ContainerDto>(server, $"/server/containers/{ca.InventoryContainerId}")).Items.Single(i => i.DefinitionId == "drink_water");

        var op = Op();
        var body = new MoveItemRequest(op, beans.Id, crate, null, null, null, ca.Id, beans.Version);
        var first = await Post<MoveItemResult>(server, "/server/items/move", body);
        var retry = await Post<MoveItemResult>(server, "/server/items/move", body); // e.g. response lost, server retries
        Assert.Equal(first, retry);

        Assert.Equal(1, await host.WithDb(db => db.Items.CountAsync(i => i.DefinitionId == "drink_water")));
        var stored = await Get<ContainerDto>(server, $"/server/containers/{crate}");
        Assert.Single(stored.Items);

        // Reusing an operation id for another action is rejected.
        var reuse = await server.PostAsJsonAsync("/server/items/consume", new { operationId = op, itemId = beans.Id, quantity = 1 });
        await Expect(reuse, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Dropped_item_lies_in_a_pile_that_vanishes_once_picked_up()
    {
        using var host = new TestHost();
        var (_, c) = await host.PlayerAsync("dropper");
        var server = host.GameServer();
        var water = (await Get<ContainerDto>(server, $"/server/containers/{c.InventoryContainerId}")).Items.Single(i => i.DefinitionId == "drink_water");

        var op = Op();
        var drop = await Post<DropItemResult>(server, $"/server/items/{water.Id}/drop", new DropItemRequest(op, new Vec3(10, 2, 20), c.Id));
        var again = await Post<DropItemResult>(server, $"/server/items/{water.Id}/drop", new DropItemRequest(op, new Vec3(10, 2, 20), c.Id));
        Assert.Equal(drop.ContainerId, again.ContainerId);   // retried drop is applied once
        var pile = await Get<ContainerDto>(server, $"/server/containers/{drop.ContainerId}");
        Assert.Equal(ContainerKind.GroundPile, pile.Kind);
        Assert.Equal(water.Id, pile.Items.Single().Id);
        Assert.NotNull(pile.ExpiresAt);
        Assert.DoesNotContain((await Get<ContainerDto>(server, $"/server/containers/{c.InventoryContainerId}")).Items, i => i.Id == water.Id);

        await Post<MoveItemResult>(server, "/server/items/move", new MoveItemRequest(Op(), water.Id, c.InventoryContainerId, null, null, null, c.Id, null));
        Assert.Contains((await Get<ContainerDto>(server, $"/server/containers/{c.InventoryContainerId}")).Items, i => i.Id == water.Id);
        Assert.False(await host.WithDb(db => db.Containers.AnyAsync(x => x.Id == drop.ContainerId)));
    }

    [Fact]
    public async Task Suppressor_screws_onto_a_rifle_and_comes_back_off()
    {
        using var host = new TestHost();
        var (_, c) = await host.PlayerAsync("silent");
        var server = host.GameServer();
        Guid gunId = default, supId = default, shotgunId = default;
        await host.WithDb(async db =>
        {
            var gun = new ItemInstance { DefinitionId = "rifle_ranger", Quantity = 1, ContainerId = c.InventoryContainerId, Origin = "test", CreatedAt = DateTime.UtcNow };
            var sup = new ItemInstance { DefinitionId = "att_suppressor_556", Quantity = 1, ContainerId = c.InventoryContainerId, Origin = "test", CreatedAt = DateTime.UtcNow };
            var sg = new ItemInstance { DefinitionId = "shotgun_brakk", Quantity = 1, ContainerId = c.InventoryContainerId, Origin = "test", CreatedAt = DateTime.UtcNow };
            db.Items.AddRange(gun, sup, sg);
            await db.SaveChangesAsync();
            gunId = gun.Id; supId = sup.Id; shotgunId = sg.Id;
        });

        // Shotguns take no suppressor.
        await Expect(await server.PostAsJsonAsync($"/server/items/{shotgunId}/attach", new AttachRequest(Op(), supId, c.Id), JsonOpts), HttpStatusCode.BadRequest);

        var op = Op();
        var gun = await Post<ItemDto>(server, $"/server/items/{gunId}/attach", new AttachRequest(op, supId, c.Id));
        var retry = await Post<ItemDto>(server, $"/server/items/{gunId}/attach", new AttachRequest(op, supId, c.Id));
        Assert.Equal("suppressor_556", gun.Metadata);
        Assert.Equal(gun.Version, retry.Version);   // retried attach applied once
        var inv = await Get<ContainerDto>(server, $"/server/containers/{c.InventoryContainerId}");
        Assert.DoesNotContain(inv.Items, i => i.DefinitionId == "att_suppressor_556");

        var off = await Post<ItemDto>(server, $"/server/items/{gunId}/detach", new DetachRequest(Op(), c.Id));
        Assert.Null(off.Metadata);
        inv = await Get<ContainerDto>(server, $"/server/containers/{c.InventoryContainerId}");
        Assert.Single(inv.Items, i => i.DefinitionId == "att_suppressor_556");
        await Expect(await server.PostAsJsonAsync($"/server/items/{gunId}/detach", new DetachRequest(Op(), c.Id), JsonOpts), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Stale_version_and_double_spend_are_rejected()
    {
        using var host = new TestHost();
        var (_, c) = await host.PlayerAsync("bob");
        var server = host.GameServer();
        var crateA = await StorageContainerAsync(host);
        var crateB = await StorageContainerAsync(host);
        var bandage = (await Get<ContainerDto>(server, $"/server/containers/{c.InventoryContainerId}")).Items.Single(i => i.DefinitionId == "ammo_9mm");

        await Post<MoveItemResult>(server, "/server/items/move", new MoveItemRequest(Op(), bandage.Id, crateA, null, null, null, c.Id, bandage.Version));
        // A second move based on the old snapshot (different op id) must fail instead of duplicating.
        var stale = await server.PostAsJsonAsync("/server/items/move", new MoveItemRequest(Op(), bandage.Id, crateB, null, null, null, null, bandage.Version), JsonOpts);
        await Expect(stale, HttpStatusCode.Conflict);
        Assert.Equal(50, await host.WithDb(db => db.Items.Where(i => i.DefinitionId == "ammo_9mm").SumAsync(i => i.Quantity)));
    }

    [Fact]
    public async Task Concurrent_moves_of_the_same_item_never_duplicate_it()
    {
        using var host = new TestHost();
        var (_, c) = await host.PlayerAsync("racer");
        var server = host.GameServer();
        var targets = new List<Guid>();
        for (var i = 0; i < 6; i++) targets.Add(await StorageContainerAsync(host));
        var item = (await Get<ContainerDto>(server, $"/server/containers/{c.InventoryContainerId}")).Items.Single(i => i.DefinitionId == "food_beans");

        var tasks = targets.Select(t => host.GameServer().PostAsJsonAsync("/server/items/move",
            new MoveItemRequest(Op(), item.Id, t, null, null, null, null, item.Version), JsonOpts)).ToList();
        var results = await Task.WhenAll(tasks);
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(1, await host.WithDb(db => db.Items.CountAsync(i => i.DefinitionId == "food_beans")));
    }

    [Fact]
    public async Task Split_and_merge_conserve_quantity()
    {
        using var host = new TestHost();
        var (_, c) = await host.PlayerAsync("stacker");
        var server = host.GameServer();
        var crate = await StorageContainerAsync(host);
        var bandages = (await Get<ContainerDto>(server, $"/server/containers/{c.InventoryContainerId}")).Items.Single(i => i.DefinitionId == "ammo_9mm");

        var split = await Post<MoveItemResult>(server, "/server/items/move", new MoveItemRequest(Op(), bandages.Id, crate, 1, null, null, c.Id, null));
        Assert.NotEqual(bandages.Id, split.MovedItemId);
        Assert.Equal(bandages.Id, split.RemainderItemId);
        var merged = await Post<MoveItemResult>(server, "/server/items/move", new MoveItemRequest(Op(), bandages.Id, crate, null, null, split.MovedItemId, c.Id, null));
        Assert.Equal(split.MovedItemId, merged.MovedItemId);
        var crateItems = (await Get<ContainerDto>(server, $"/server/containers/{crate}")).Items;
        Assert.Equal(50, Assert.Single(crateItems).Quantity);
        Assert.Equal(0, await host.WithDb(db => db.Items.CountAsync(i => i.Id == bandages.Id)));
    }

    [Fact]
    public async Task Players_cannot_take_from_other_inventories_or_exceed_weight()
    {
        using var host = new TestHost();
        var (_, alice) = await host.PlayerAsync("alice2");
        var (_, bob) = await host.PlayerAsync("bob2");
        var server = host.GameServer();
        var aliceItem = (await Get<ContainerDto>(server, $"/server/containers/{alice.InventoryContainerId}")).Items.First();
        var steal = await server.PostAsJsonAsync("/server/items/move",
            new MoveItemRequest(Op(), aliceItem.Id, bob.InventoryContainerId, null, null, null, bob.Id, null), JsonOpts);
        await Expect(steal, HttpStatusCode.Forbidden);
        Assert.Equal("not_your_inventory", await Error(steal));

        // Character inventory holds 35 kg; a 60 kg pile cannot fit.
        var admin = await host.StaffAsync("admin_w", RoleNames.Admin);
        var res = await host.As(admin.Token).PostAsJsonAsync($"/admin/players/{bob.AccountId}/items", new { definitionId = "veh_battery", quantity = 5 });
        await Expect(res, HttpStatusCode.Conflict);
        Assert.Equal("container_overweight", await Error(res));
    }

    [Fact]
    public async Task Death_leaves_all_items_on_a_lootable_corpse()
    {
        using var host = new TestHost();
        var (victimAuth, victim) = await host.PlayerAsync("victim", new Vec3(500, 500, 10));
        var (_, killer) = await host.PlayerAsync("killer");
        var server = host.GameServer();

        var op = Op();
        var death = await Post<DeathResult>(server, $"/server/characters/{victim.Id}/death", new { operationId = op, killerCharacterId = killer.Id, cause = "gunshot" });
        Assert.Equal(5, death.ItemsDropped);
        Assert.Equal(death, await Post<DeathResult>(server, $"/server/characters/{victim.Id}/death", new { operationId = op, killerCharacterId = killer.Id, cause = "gunshot" }));

        var corpse = await Get<ContainerDto>(server, $"/server/containers/{death.CorpseContainerId}");
        Assert.Equal(ContainerKind.Corpse, corpse.Kind);
        Assert.Equal(500, corpse.Position.X);
        Assert.Equal(5, corpse.Items.Count);
        Assert.Empty((await Get<ContainerDto>(server, $"/server/containers/{victim.InventoryContainerId}")).Items);

        // Another player loots the corpse.
        var loot = corpse.Items.First();
        await Post<MoveItemResult>(server, "/server/items/move", new MoveItemRequest(Op(), loot.Id, killer.InventoryContainerId, null, null, null, killer.Id, null));
        Assert.Contains((await Get<ContainerDto>(server, $"/server/containers/{killer.InventoryContainerId}")).Items, i => i.Id == loot.Id);
        Assert.Equal(1, await host.WithDb(db => db.Characters.Where(c => c.Id == killer.Id).Select(c => c.Kills).FirstAsync()));

        // Dead characters cannot act; respawn gives a fresh kit, corpse keeps the old gear.
        var respawned = await Post<CharacterDto>(server, $"/server/characters/{victim.Id}/respawn", new { position = new Vec3(0, 0, 0) });
        Assert.True(respawned.Alive);
        Assert.Equal(100, respawned.Health);
        Assert.Equal(1, respawned.Deaths);
        Assert.Equal(5, (await Get<ContainerDto>(host.As(victimAuth.Token), "/me/inventory")).Items.Count);
        Assert.Equal(4, (await Get<ContainerDto>(server, $"/server/containers/{death.CorpseContainerId}")).Items.Count);

        // Corpses despawn after the configured time.
        host.Clock.Advance(TimeSpan.FromMinutes(61));
        using (var scope = host.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<InventoryService>().DespawnExpiredContainersAsync(default);
        await Expect(await server.GetAsync($"/server/containers/{death.CorpseContainerId}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Loot_spawns_once_per_point_and_respawns_after_pickup()
    {
        using var host = new TestHost();
        var (_, c) = await host.PlayerAsync("looter");
        var server = host.GameServer();
        var pointId = Guid.NewGuid();
        await Post<object>(server, "/server/loot/spawn-points", new[]
        {
            new { id = pointId, region = "Hospital", dangerTier = 3, categories = "Medical", position = new Vec3(10, 10, 0) },
        });

        var listed = Assert.Single(await Get<List<InventoryService.SpawnPointDto>>(server, "/server/loot/spawn-points"));
        Assert.Equal(pointId, listed.Id);
        Assert.False(listed.HasItems);

        var first = await Post<List<SpawnedLoot>>(server, "/server/loot/tick", new { maxPoints = 100 });
        var spawned = Assert.Single(first);
        Assert.True(Assert.Single(await Get<List<InventoryService.SpawnPointDto>>(server, "/server/loot/spawn-points")).HasItems);
        Assert.Single((await Get<ContainerDto>(server, $"/server/containers/{listed.ContainerId}")).Items);
        Assert.StartsWith("med_", spawned.DefinitionId);
        // Repeated ticks (or a server restart) never stack more loot on the same point.
        Assert.Empty(await Post<List<SpawnedLoot>>(server, "/server/loot/tick", new { maxPoints = 100 }));

        // The ground listing says what lies there, for the client to show it.
        var lying = Assert.Single(await Get<List<InventoryService.SpawnPointDto>>(server, "/server/loot/spawn-points"));
        Assert.Equal(spawned.DefinitionId, lying.ItemId);
        Assert.False(string.IsNullOrEmpty(lying.ItemName));

        await Post<MoveItemResult>(server, "/server/items/move", new MoveItemRequest(Op(), spawned.ItemId, c.InventoryContainerId, null, null, null, c.Id, null));
        Assert.Empty(await Post<List<SpawnedLoot>>(server, "/server/loot/tick", new { maxPoints = 100 }));
        // Restock is every 6 hours at the same spot.
        host.Clock.Advance(TimeSpan.FromHours(5.9));
        Assert.Empty(await Post<List<SpawnedLoot>>(server, "/server/loot/tick", new { maxPoints = 100 }));
        host.Clock.Advance(TimeSpan.FromMinutes(7));
        var again = Assert.Single(await Post<List<SpawnedLoot>>(server, "/server/loot/tick", new { maxPoints = 100 }));
        Assert.Equal(pointId, again.SpawnPointId);
        // ... and brings something different from what lay there before.
        Assert.NotEqual(spawned.DefinitionId, again.DefinitionId);
        Assert.StartsWith("med_", again.DefinitionId);
    }

    [Fact]
    public async Task Restocked_spot_never_repeats_the_previous_item()
    {
        using var host = new TestHost();
        var server = host.GameServer();
        await Post<object>(server, "/server/loot/spawn-points", new[]
        {
            new { id = Guid.NewGuid(), region = "Delegacia", dangerTier = 3, categories = "Weapon,Ammo", position = new Vec3(1, 1, 1) },
        });
        string? previous = null;
        for (var round = 0; round < 12; round++)
        {
            var s = Assert.Single(await Post<List<SpawnedLoot>>(server, "/server/loot/tick", new { maxPoints = 10 }));
            Assert.NotEqual(previous, s.DefinitionId);
            previous = s.DefinitionId;
            // A different survivor each round, so backpack weight never blocks the pickup.
            var (_, c) = await host.PlayerAsync($"collector{round}");
            await Post<MoveItemResult>(server, "/server/items/move", new MoveItemRequest(Op(), s.ItemId, c.InventoryContainerId, null, null, null, c.Id, null));
            host.Clock.Advance(TimeSpan.FromHours(6.1));
        }
    }

    [Fact]
    public async Task Consume_reduces_stack_and_removes_empty_items()
    {
        using var host = new TestHost();
        var (_, c) = await host.PlayerAsync("eater");
        var server = host.GameServer();
        var bandage = (await Get<ContainerDto>(server, $"/server/containers/{c.InventoryContainerId}")).Items.Single(i => i.DefinitionId == "ammo_9mm");
        var r1 = await Post<ConsumeResult>(server, "/server/items/consume", new { operationId = Op(), itemId = bandage.Id, quantity = 49, actorCharacterId = c.Id });
        Assert.Equal(1, r1.RemainingQuantity);
        var r2 = await Post<ConsumeResult>(server, "/server/items/consume", new { operationId = Op(), itemId = bandage.Id, quantity = 1, actorCharacterId = c.Id });
        Assert.Equal(0, r2.RemainingQuantity);
        Assert.Equal(0, await host.WithDb(db => db.Items.CountAsync(i => i.Id == bandage.Id)));
    }

    /// <summary>Creates a free-standing storage container (stands in for a crate placed by the game server).</summary>
    static Task<Guid> StorageContainerAsync(TestHost host) => host.WithDb(async db =>
    {
        var container = new Container { Kind = ContainerKind.Storage, MaxWeight = 300, MaxSlots = 40, CreatedAt = DateTime.UtcNow };
        db.Containers.Add(container);
        await db.SaveChangesAsync();
        return container.Id;
    });
}
