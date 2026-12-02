using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Services;
using static Ashkarrow.Tests.TestHost;

namespace Ashkarrow.Tests;

public class BaseAndRaidTests
{
    record Setup(TestHost Host, HttpClient Admin, AuthResult Owner, CharacterDto OwnerChar, CharacterDto Raider, BaseDto Base, StructureDto Wall, StructureDto Door);

    static async Task<Setup> SetupAsync(TestHost host, int tier, bool skipProtection = true)
    {
        var admin = host.As((await host.StaffAsync("admin_" + Guid.NewGuid().ToString("N")[..8], RoleNames.Admin)).Token);
        var (owner, ownerChar) = await host.PlayerAsync("owner_" + Guid.NewGuid().ToString("N")[..8]);
        var (_, raider) = await host.PlayerAsync("raider_" + Guid.NewGuid().ToString("N")[..8]);
        var pos = new Vec3(tier * 1000, 2000, 0);
        var b = await Post<BaseDto>(admin, "/admin/bases", new { ownerAccountId = owner.AccountId, name = $"Tier {tier}", position = pos, tier });
        var server = host.GameServer();
        var wall = await Post<StructureDto>(server, $"/server/bases/{b.Id}/structures", new { actorAccountId = owner.AccountId, kind = "Wall", position = new Vec3(pos.X + 5, pos.Y, 0), yaw = 0 });
        var door = await Post<StructureDto>(server, $"/server/bases/{b.Id}/structures", new { actorAccountId = owner.AccountId, kind = "Door", position = new Vec3(pos.X - 5, pos.Y, 0), yaw = 0 });
        if (skipProtection) host.Clock.Advance(TimeSpan.FromHours(25)); // past new-player protection (24h default)
        return new Setup(host, admin, owner, ownerChar, raider, await Get<BaseDto>(server, $"/server/bases/{b.Id}"), wall, door);
    }

    static Task<DamageResult> C4(Setup s, Guid structureId, int count, string? op = null) =>
        Post<DamageResult>(s.Host.GameServer(), $"/server/structures/{structureId}/damage",
            new { operationId = op ?? Op(), attackerCharacterId = s.Raider.Id, source = "c4", amount = count });

    [Theory]
    [InlineData(1, 1_000, 1)]
    [InlineData(2, 2_500, 2)]
    [InlineData(3, 5_000, 4)]
    [InlineData(4, 10_000, 8)]
    [InlineData(5, 20_000, 16)]
    public async Task Each_tier_needs_exactly_its_configured_C4_count(int tier, double hp, int c4)
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, tier);
        Assert.Equal(hp, s.Wall.MaxHp);

        if (c4 > 1)
        {
            var almost = await C4(s, s.Wall.Id, c4 - 1);
            Assert.False(almost.Destroyed);
            Assert.True(almost.HpAfter > 0);
        }
        var last = await C4(s, s.Wall.Id, 1);
        Assert.True(last.Destroyed);

        // Only that structure falls: the rest of the base is intact.
        var b = await Get<BaseDto>(host.GameServer(), $"/server/bases/{s.Base.Id}");
        Assert.True(b.Structures.Single(x => x.Id == s.Wall.Id).Destroyed);
        Assert.All(b.Structures.Where(x => x.Id != s.Wall.Id), x => Assert.Equal(x.MaxHp, x.Hp));

        // History records who did it.
        var history = await Get<List<DamageEventDto>>(s.Admin, $"/admin/bases/{s.Base.Id}/raids");
        Assert.All(history, h => Assert.Equal(s.Raider.Id, h.AttackerCharacterId));
        Assert.Contains(history, h => h.Destroyed);
    }

    [Fact]
    public async Task Retried_explosion_is_not_applied_twice()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 3);
        var op = Op();
        var first = await C4(s, s.Wall.Id, 1, op);
        var retry = await C4(s, s.Wall.Id, 1, op);
        Assert.Equal(first, retry);
        Assert.Equal(3_750, first.HpAfter);
    }

    [Fact]
    public async Task Admin_can_reconfigure_hp_and_c4_count()
    {
        using var host = new TestHost();
        var admin = host.As((await host.StaffAsync("cfg_admin", RoleNames.Admin)).Token);
        await Put<BaseTierConfig>(admin, "/admin/config/base-tiers/2", new { name = "Nível 2", material = "Metal", structureHp = 3000, c4Required = 3, maxMembers = 4, upgradeCost = 500, upkeepCostPerDay = 120 });
        var s = await SetupAsync(host, 2);
        Assert.Equal(3000, s.Wall.MaxHp);
        Assert.False((await C4(s, s.Wall.Id, 2)).Destroyed);
        Assert.True((await C4(s, s.Wall.Id, 1)).Destroyed);
    }

    [Fact]
    public async Task New_player_protection_blocks_raids()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 1, skipProtection: false);
        var r = await C4(s, s.Wall.Id, 1);
        Assert.Equal("new_player_protection", r.BlockedReason);
        Assert.Equal(1_000, r.HpAfter);
    }

    [Fact]
    public async Task Raid_windows_and_admin_protection_are_respected()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 1); // now Wednesday 13:00 UTC
        var settings = await Get<GameSettings>(s.Admin, "/admin/config/settings");
        settings.RaidWindows = [new RaidWindow { Day = DayOfWeek.Wednesday, StartHour = 20, EndHour = 2 }];
        await Put<GameSettings>(s.Admin, "/admin/config/settings", settings);

        Assert.Equal("outside_raid_window", (await C4(s, s.Wall.Id, 1)).BlockedReason);
        host.Clock.Advance(TimeSpan.FromHours(12)); // Thursday 01:00 — still inside the wrapped window
        Assert.Null((await C4(s, s.Door.Id, 1)).BlockedReason);

        await Patch<BaseDto>(s.Admin, $"/admin/bases/{s.Base.Id}", new { protectedUntil = host.Clock.GetUtcNow().UtcDateTime.AddHours(1) });
        Assert.Equal("base_protected", (await C4(s, s.Wall.Id, 1)).BlockedReason);
    }

    [Fact]
    public async Task Offline_protection_reduces_damage_when_nobody_is_home()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 3);
        var settings = await Get<GameSettings>(s.Admin, "/admin/config/settings");
        settings.OfflineProtectionEnabled = true;
        settings.OfflineDamageMultiplier = 0.5;
        await Put<GameSettings>(s.Admin, "/admin/config/settings", settings);

        var online = await C4(s, s.Wall.Id, 1); // owner still online
        Assert.Equal(1_250, online.Damage);
        await Expect(await host.GameServer().PostAsync($"/server/players/{s.Owner.AccountId}/leave", null), HttpStatusCode.NoContent);
        var offline = await C4(s, s.Wall.Id, 1);
        Assert.Equal(625, offline.Damage);
    }

    [Fact]
    public async Task Melee_only_hurts_wood_and_owners_cannot_raid_themselves()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 2);
        var melee = await Post<DamageResult>(host.GameServer(), $"/server/structures/{s.Wall.Id}/damage",
            new { operationId = Op(), attackerCharacterId = s.Raider.Id, source = "melee", amount = 500 });
        Assert.Equal("immune_to_source", melee.BlockedReason);
        var own = await Post<DamageResult>(host.GameServer(), $"/server/structures/{s.Wall.Id}/damage",
            new { operationId = Op(), attackerCharacterId = s.OwnerChar.Id, source = "c4", amount = 1 });
        Assert.Equal("own_base", own.BlockedReason);
    }

    [Fact]
    public async Task Raid_alerts_reach_base_owner_and_alarm_flag_is_set()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 1);
        await Post<StructureDto>(host.GameServer(), $"/server/bases/{s.Base.Id}/structures", new { actorAccountId = s.Owner.AccountId, kind = "Alarm", position = new Vec3(1000, 2001, 0), yaw = 0 });
        var hit = await C4(s, s.Wall.Id, 1);
        Assert.True(hit.AlarmTriggered);
        var alerts = await Get<List<Ashkarrow.Api.Endpoints.AlertDto>>(host.As(s.Owner.Token), "/me/alerts");
        Assert.Contains(alerts, a => a.StructureId == s.Wall.Id && a.AlarmTriggered);
    }

    [Fact]
    public async Task Destroyed_safe_becomes_lootable_by_raiders()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 1);
        var server = host.GameServer();
        var safe = await Post<StructureDto>(server, $"/server/bases/{s.Base.Id}/structures", new { actorAccountId = s.Owner.AccountId, kind = "Safe", position = new Vec3(1000, 2002, 0), yaw = 0 });
        var ownerItem = (await Get<ContainerDto>(server, $"/server/containers/{s.OwnerChar.InventoryContainerId}")).Items.First();
        await Post<MoveItemResult>(server, "/server/items/move", new MoveItemRequest(Op(), ownerItem.Id, safe.ContainerId!.Value, null, null, null, s.OwnerChar.Id, null));

        var locked = await server.PostAsJsonAsync("/server/items/move", new MoveItemRequest(Op(), ownerItem.Id, s.Raider.InventoryContainerId, null, null, null, s.Raider.Id, null), JsonOpts);
        await Expect(locked, HttpStatusCode.Forbidden);
        Assert.True((await C4(s, safe.Id, 1)).Destroyed);
        await Post<MoveItemResult>(server, "/server/items/move", new MoveItemRequest(Op(), ownerItem.Id, s.Raider.InventoryContainerId, null, null, null, s.Raider.Id, null));
    }

    [Fact]
    public async Task Upgrade_keeps_structures_and_relative_health()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 1);
        var server = host.GameServer();
        await Post<DamageResult>(server, $"/server/structures/{s.Wall.Id}/damage", new { operationId = Op(), attackerCharacterId = s.Raider.Id, source = "melee", amount = 500 });
        host.Clock.Advance(TimeSpan.FromMinutes(1));

        var upgraded = await Post<BaseDto>(server, $"/server/bases/{s.Base.Id}/upgrade", new { actorAccountId = s.Owner.AccountId });
        Assert.Equal(2, upgraded.Tier);
        Assert.Equal("Metal", upgraded.Material);
        var wall = upgraded.Structures.Single(x => x.Id == s.Wall.Id);
        Assert.Equal(2_500, wall.MaxHp);
        Assert.Equal(1_250, wall.Hp);
        Assert.Equal(s.Base.Structures.Count, upgraded.Structures.Count);

        // Non-admins cannot upgrade.
        var res = await server.PostAsJsonAsync($"/server/bases/{s.Base.Id}/upgrade", new { actorAccountId = s.Raider.AccountId });
        await Expect(res, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Member_capacity_follows_tier()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 1); // tier 1 = 2 members (owner + 1)
        var server = host.GameServer();
        var friend = await host.RegisterAsync("friend1");
        var other = await host.RegisterAsync("friend2");
        await Put<BaseDto>(server, $"/server/bases/{s.Base.Id}/members", new { actorAccountId = s.Owner.AccountId, memberAccountId = friend.AccountId, permission = "Build" });
        var full = await server.PutAsJsonAsync($"/server/bases/{s.Base.Id}/members", new { actorAccountId = s.Owner.AccountId, memberAccountId = other.AccountId, permission = "Access" });
        await Expect(full, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Repair_is_blocked_right_after_damage()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 3);
        await C4(s, s.Wall.Id, 1);
        var res = await host.GameServer().PostAsJsonAsync($"/server/structures/{s.Wall.Id}/repair", new { actorAccountId = s.Owner.AccountId, amount = 1000 });
        await Expect(res, HttpStatusCode.Conflict);
        host.Clock.Advance(TimeSpan.FromSeconds(31));
        var repaired = await Post<StructureDto>(host.GameServer(), $"/server/structures/{s.Wall.Id}/repair", new { actorAccountId = s.Owner.AccountId, amount = 1000 });
        Assert.Equal(4_750, repaired.Hp);
    }

    [Fact]
    public async Task Door_codes_lock_out_after_repeated_failures()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 1);
        var server = host.GameServer();
        await Expect(await server.PutAsJsonAsync($"/server/structures/{s.Door.Id}/code", new { actorAccountId = s.Owner.AccountId, code = "4821" }), HttpStatusCode.NoContent);

        Assert.True((await Post<CodeCheckResult>(server, $"/server/structures/{s.Door.Id}/code/check", new { accountId = s.Owner.AccountId })).Granted);
        Assert.True((await Post<CodeCheckResult>(server, $"/server/structures/{s.Door.Id}/code/check", new { accountId = s.Raider.AccountId, code = "4821" })).Granted);
        CodeCheckResult r = null!;
        for (var i = 0; i < 5; i++)
            r = await Post<CodeCheckResult>(server, $"/server/structures/{s.Door.Id}/code/check", new { accountId = s.Raider.AccountId, code = "0000" });
        Assert.NotNull(r.LockedUntil);
        Assert.False((await Post<CodeCheckResult>(server, $"/server/structures/{s.Door.Id}/code/check", new { accountId = s.Raider.AccountId, code = "4821" })).Granted);
        var log = await Get<List<AuditDto>>(s.Admin, "/admin/audit?action=base.code_set");
        Assert.DoesNotContain("4821", Assert.Single(log).Details);
    }

    [Fact]
    public async Task Unpaid_bases_decay_and_are_eventually_deleted()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 1, skipProtection: false);
        async Task<BaseService.UpkeepReport> Tick()
        {
            using var scope = host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<BaseService>().RunUpkeepAsync(default);
        }

        host.Clock.Advance(TimeSpan.FromHours(71));
        Assert.Equal(0, (await Tick()).Decayed); // still paid (72h initial)

        host.Clock.Advance(TimeSpan.FromHours(11)); // 10h overdue at 2%/h = 20%
        Assert.Equal(1, (await Tick()).Decayed);
        var wall = (await Get<BaseDto>(host.GameServer(), $"/server/bases/{s.Base.Id}")).Structures.Single(x => x.Id == s.Wall.Id);
        Assert.Equal(800, wall.Hp, 3);

        await Post<BaseDto>(host.GameServer(), $"/server/bases/{s.Base.Id}/upkeep", new { hours = 48 });
        host.Clock.Advance(TimeSpan.FromHours(47));
        Assert.Equal(0, (await Tick()).Decayed);

        host.Clock.Advance(TimeSpan.FromHours(170));
        Assert.Equal(1, (await Tick()).BasesDeleted);
        await Expect(await host.GameServer().GetAsync($"/server/bases/{s.Base.Id}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Admin_base_management()
    {
        using var host = new TestHost();
        var s = await SetupAsync(host, 1);
        var newOwner = await host.RegisterAsync("heir");
        var updated = await Patch<BaseDto>(s.Admin, $"/admin/bases/{s.Base.Id}", new { ownerAccountId = newOwner.AccountId, tier = 4, position = new Vec3(7000, 7000, 0) });
        Assert.Equal(newOwner.AccountId, updated.OwnerAccountId);
        Assert.Equal(4, updated.Tier);
        Assert.Equal(10_000, updated.Structures.Single(x => x.Id == s.Wall.Id).MaxHp);
        await Expect(await s.Admin.PutAsJsonAsync($"/admin/structures/{s.Door.Id}/code", new { code = "9999" }), HttpStatusCode.NoContent);
        await Expect(await s.Admin.DeleteAsync($"/admin/bases/{s.Base.Id}"), HttpStatusCode.NoContent);
        var log = await Get<List<AuditDto>>(s.Admin, "/admin/audit?action=base.");
        Assert.Contains(log, e => e.Action == "base.admin_update");
        Assert.Contains(log, e => e.Action == "base.delete");
    }

    static async Task<T> Patch<T>(HttpClient c, string url, object body)
    {
        var res = await c.PatchAsJsonAsync(url, body, JsonOpts);
        await Expect(res, HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<T>(JsonOpts))!;
    }
}
