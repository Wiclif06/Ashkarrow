using System.Net;
using System.Net.Http.Json;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Services;
using static Ashkarrow.Tests.TestHost;

namespace Ashkarrow.Tests;

public class VehicleAndEconomyTests
{
    [Fact]
    public async Task All_ten_vehicle_types_are_configured_with_distinct_stats()
    {
        using var host = new TestHost();
        var types = await Get<List<VehicleTypeConfig>>(host.GameServer(), "/server/vehicle-types");
        Assert.Equal(10, types.Count);
        Assert.Equal(10, types.Select(t => (t.MaxSpeedKmh, t.Seats, t.TrunkCapacityKg)).Distinct().Count());
    }

    [Fact]
    public async Task Admin_spawns_vehicle_for_player_who_receives_a_key()
    {
        using var host = new TestHost();
        var admin = host.As((await host.StaffAsync("veh_admin", RoleNames.Admin)).Token);
        var (owner, ownerChar) = await host.PlayerAsync("driver");
        var (_, thief) = await host.PlayerAsync("thief");
        var server = host.GameServer();

        var v = await Post<VehicleDto>(admin, "/admin/vehicles", new { type = "Pickup4x4", position = new Vec3(1, 2, 3), yaw = 90, ownerAccountId = owner.AccountId });
        Assert.Equal(80, v.Fuel);
        Assert.True(v.Locked);
        var key = (await Get<ContainerDto>(host.As(owner.Token), "/me/inventory")).Items.Single(i => i.DefinitionId == "key_vehicle");

        await Expect(await server.PostAsJsonAsync($"/server/vehicles/{v.Id}/lock", new { characterId = thief.Id, locked = false }), HttpStatusCode.Forbidden);
        var unlocked = await Post<VehicleDto>(server, $"/server/vehicles/{v.Id}/lock", new { characterId = ownerChar.Id, locked = false });
        Assert.False(unlocked.Locked);

        // Key holder (not owner) can lock it after the key is handed over.
        await Post<MoveItemResult>(server, "/server/items/move", new MoveItemRequest(Op(), key.Id, thief.InventoryContainerId, null, null, null, null, null));
        Assert.True((await Post<VehicleDto>(server, $"/server/vehicles/{v.Id}/lock", new { characterId = thief.Id, locked = true })).Locked);

        // Transfer ownership rotates the key: the old key stops working.
        var newOwner = await host.RegisterAsync("buyer");
        await Put<VehicleDto>(admin, $"/admin/vehicles/{v.Id}/owner", new { ownerAccountId = newOwner.AccountId });
        await Expect(await server.PostAsJsonAsync($"/server/vehicles/{v.Id}/lock", new { characterId = thief.Id, locked = false }), HttpStatusCode.Forbidden);

        var mine = await Get<List<VehicleDto>>(host.As(newOwner.Token), "/me/vehicles");
        Assert.Single(mine);
    }

    [Fact]
    public async Task Vehicle_state_persists_but_cannot_gain_fuel_or_health_without_items()
    {
        using var host = new TestHost();
        var admin = host.As((await host.StaffAsync("veh_admin2", RoleNames.Admin)).Token);
        var (_, c) = await host.PlayerAsync("mechanic");
        var server = host.GameServer();
        var v = await Post<VehicleDto>(admin, "/admin/vehicles", new { type = "Sedan", position = new Vec3(0, 0, 0), yaw = 0 });

        var damaged = await Put<VehicleDto>(server, $"/server/vehicles/{v.Id}/state",
            new VehicleStateUpdate(new Vec3(300, 400, 5), 45, 20, 600, 40, 80, 100, 0, 100, 100, true));
        Assert.Equal(20, damaged.Fuel);
        Assert.Equal(0, damaged.Tires[1]);
        var cheat = await Put<VehicleDto>(server, $"/server/vehicles/{v.Id}/state",
            new VehicleStateUpdate(new Vec3(300, 400, 5), 45, 55, 1000, 100, 80, 100, 100, 100, 100, true));
        Assert.Equal(20, cheat.Fuel);
        Assert.Equal(600, cheat.BodyHp);
        Assert.Equal(0, cheat.Tires[1]);

        // Repair with real items.
        var items = await Post<GiveResponse>(admin, $"/admin/players/{c.AccountId}/items", new { definitionId = "veh_tire", quantity = 1 });
        var tired = await Post<VehicleDto>(server, $"/server/vehicles/{v.Id}/repair", new { operationId = Op(), itemId = items.Items[0], characterId = c.Id, part = "TireFR" });
        Assert.Equal(100, tired.Tires[1]);
        var can = await Post<GiveResponse>(admin, $"/admin/players/{c.AccountId}/items", new { definitionId = "veh_fuelcan", quantity = 1 });
        var fueled = await Post<VehicleDto>(server, $"/server/vehicles/{v.Id}/refuel", new { operationId = Op(), itemId = can.Items[0], characterId = c.Id });
        Assert.Equal(40, fueled.Fuel);
        var wrong = await server.PostAsJsonAsync($"/server/vehicles/{v.Id}/refuel", new { operationId = Op(), itemId = can.Items[0], characterId = c.Id });
        await Expect(wrong, HttpStatusCode.NotFound); // canister was consumed

        // Admin tools.
        Assert.Equal(55, (await Post<VehicleDto>(admin, $"/admin/vehicles/{v.Id}/refuel", new { })).Fuel);
        Assert.Equal(1000, (await Post<VehicleDto>(admin, $"/admin/vehicles/{v.Id}/repair", new { })).BodyHp);
        Assert.Equal(9, (await Post<VehicleDto>(admin, $"/admin/vehicles/{v.Id}/teleport", new { position = new Vec3(9, 9, 9) })).Position.X);
        await Expect(await admin.DeleteAsync($"/admin/vehicles/{v.Id}"), HttpStatusCode.NoContent);
        Assert.Empty(await Get<List<VehicleDto>>(server, "/server/vehicles"));
    }

    [Fact]
    public async Task Trader_purchase_is_charged_once_even_if_retried()
    {
        using var host = new TestHost();
        var (p, c) = await host.PlayerAsync("shopper");
        var admin = host.As((await host.StaffAsync("bank_admin", RoleNames.Admin)).Token);
        await Put<BalanceDto>(admin, $"/admin/players/{p.AccountId}/money", new { wallet = 1000L });
        var server = host.GameServer();
        var op = Op();
        var buy = await Post<TradeResult>(server, "/server/economy/buy", new { operationId = op, characterId = c.Id, definitionId = "pistol_vk9", quantity = 1 });
        Assert.Equal(400, buy.Price);
        var retry = await Post<TradeResult>(server, "/server/economy/buy", new { operationId = op, characterId = c.Id, definitionId = "pistol_vk9", quantity = 1 });
        Assert.Equal(buy.ItemIds, retry.ItemIds);

        Assert.Equal(600, (await Get<BalanceDto>(server, $"/server/economy/balance/{p.AccountId}")).Wallet);
        var inv = await Get<ContainerDto>(host.As(p.Token), "/me/inventory");
        Assert.Equal(2, inv.Items.Count(i => i.DefinitionId == "pistol_vk9")); // starter pistol + exactly one purchased
    }

    [Fact]
    public async Task Legal_merchants_charge_half_again_the_black_market_price()
    {
        using var host = new TestHost();
        var (p, c) = await host.PlayerAsync("legal_buyer");
        var admin = host.As((await host.StaffAsync("bank_admin2", RoleNames.Admin)).Token);
        await Put<BalanceDto>(admin, $"/admin/players/{p.AccountId}/money", new { wallet = 2000L });
        var server = host.GameServer();
        var black = await Post<TradeResult>(server, "/server/economy/buy", new { operationId = Op(), characterId = c.Id, definitionId = "pistol_vk9", quantity = 1 });
        var legal = await Post<TradeResult>(server, "/server/economy/buy", new { operationId = Op(), characterId = c.Id, definitionId = "pistol_vk9", quantity = 1, market = "legal" });
        Assert.Equal(400, black.Price);
        Assert.Equal(600, legal.Price);
        Assert.Equal(1000, (await Get<BalanceDto>(server, $"/server/economy/balance/{p.AccountId}")).Wallet);
    }

    [Fact]
    public async Task Game_server_sets_inventory_capacity_from_the_worn_bag()
    {
        using var host = new TestHost();
        var (p, c) = await host.PlayerAsync("packer");
        var server = host.GameServer();
        Assert.Equal(20, (await Get<ContainerDto>(host.As(p.Token), "/me/inventory")).MaxWeight);   // pockets only
        await Expect(await server.PutAsJsonAsync($"/server/characters/{c.Id}/capacity", new { maxWeight = 52.0, maxSlots = 32 }), HttpStatusCode.OK);
        var inv = await Get<ContainerDto>(host.As(p.Token), "/me/inventory");
        Assert.Equal(52, inv.MaxWeight);
        Assert.Equal(32, inv.MaxSlots);
        await Expect(await server.PutAsJsonAsync($"/server/characters/{c.Id}/capacity", new { maxWeight = 9000.0, maxSlots = 32 }), HttpStatusCode.BadRequest);
        // Players cannot change their own capacity.
        Assert.NotEqual(HttpStatusCode.OK, (await host.As(p.Token).PutAsJsonAsync($"/server/characters/{c.Id}/capacity", new { maxWeight = 500.0, maxSlots = 200 })).StatusCode);
    }

    [Fact]
    public async Task Economy_rejects_overspending_and_keeps_a_ledger()
    {
        using var host = new TestHost();
        var (p, c) = await host.PlayerAsync("trader_joe");
        var (q, _) = await host.PlayerAsync("friend_q");
        var server = host.GameServer();

        var broke = await server.PostAsJsonAsync("/server/economy/buy", new { operationId = Op(), characterId = c.Id, definitionId = "pistol_vk9", quantity = 1 });
        await Expect(broke, HttpStatusCode.Conflict);
        Assert.Equal("insufficient_funds", await Error(broke));
        Assert.Equal(5, (await Get<ContainerDto>(host.As(p.Token), "/me/inventory")).Items.Count); // nothing was created

        var bought = await Post<TradeResult>(server, "/server/economy/buy", new { operationId = Op(), characterId = c.Id, definitionId = "food_beans", quantity = 2 });
        Assert.Equal(220, bought.Wallet);
        var sold = await Post<TradeResult>(server, "/server/economy/sell", new { operationId = Op(), characterId = c.Id, itemId = bought.ItemIds[0], quantity = 2 });
        Assert.Equal(230, sold.Wallet);

        await Post<BalanceDto>(server, "/server/economy/bank", new { operationId = Op(), accountId = p.AccountId, amount = 100, deposit = true });
        var t = await Post<BalanceDto>(server, "/server/economy/transfer", new { operationId = Op(), fromAccountId = p.AccountId, toAccountId = q.AccountId, amount = 30, reason = "ammo" });
        Assert.Equal(100, t.Wallet);
        Assert.Equal(100, t.Bank);
        Assert.Equal(280, (await Get<BalanceDto>(server, $"/server/economy/balance/{q.AccountId}")).Wallet);

        var ledger = await Get<List<TransactionDto>>(host.As(p.Token), "/me/transactions");
        Assert.Equal(new[] { "starting_funds", "trader_buy", "trader_sell", "bank_deposit", "bank_deposit", "transfer_out" },
            ledger.OrderBy(x => x.Id).Select(x => x.Kind).ToArray());
    }

    [Fact]
    public async Task Sell_price_above_buy_price_is_rejected()
    {
        using var host = new TestHost();
        var admin = host.As((await host.StaffAsync("eco_admin", RoleNames.Admin)).Token);
        var res = await admin.PutAsJsonAsync("/admin/config/trader-prices", new { itemDefinitionId = "food_beans", buyPrice = 10, sellPrice = 20, enabled = true });
        await Expect(res, HttpStatusCode.BadRequest);
        var ok = await Put<TraderPrice>(admin, "/admin/config/trader-prices", new { itemDefinitionId = "food_beans", buyPrice = 30, sellPrice = 10, enabled = true });
        Assert.Equal(30, ok.BuyPrice);
    }
}

public record GiveResponse(List<Guid> Items);
