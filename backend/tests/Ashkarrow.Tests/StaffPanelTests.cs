using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Endpoints;
using Ashkarrow.Api.Services;
using static Ashkarrow.Tests.TestHost;

namespace Ashkarrow.Tests;

/// <summary>The in-game /painelstaff: only the Owner may act through it, and every action lands in the audit log.</summary>
public class StaffPanelTests
{
    [Fact]
    public async Task Only_the_owner_can_use_the_staff_panel()
    {
        using var host = new TestHost();
        var owner = await host.StaffAsync("dono", RoleNames.Owner);
        await Post<JoinResult>(host.GameServer(), $"/server/players/{owner.AccountId}/join", new { spawn = new Vec3(0, 0, 0) });
        var admin = await host.StaffAsync("adm", RoleNames.Admin);
        await Post<JoinResult>(host.GameServer(), $"/server/players/{admin.AccountId}/join", new { spawn = new Vec3(5, 0, 0) });

        // Items: the owner takes any quantity; an Admin is refused.
        var gs = host.GameServer();
        Task<int> Ammo() => host.WithDb(async db =>
        {
            var c = await db.Characters.FirstAsync(x => x.AccountId == owner.AccountId);
            return await db.Items.Where(i => i.ContainerId == c.InventoryContainerId && i.DefinitionId == "ammo_9mm").SumAsync(i => i.Quantity);
        });
        var before = await Ammo();   // the starter kit already carries some
        await Post<object>(gs, "/server/staff/give", new { actorAccountId = owner.AccountId, definitionId = "ammo_9mm", quantity = 40 });
        Assert.Equal(before + 40, await Ammo());
        await Expect(await gs.PostAsJsonAsync("/server/staff/give", new { actorAccountId = admin.AccountId, definitionId = "ammo_9mm", quantity = 1 }), HttpStatusCode.Forbidden);

        // Ban by account, listed, then unban by name.
        var (victim, _) = await host.PlayerAsync("alvo");
        await Post<PunishmentDto>(gs, "/server/staff/ban", new { actorAccountId = owner.AccountId, targetAccountId = victim.AccountId, reason = "teste", hours = 24.0 });
        var bans = await Get<List<StaffBanDto>>(gs, "/server/staff/bans");
        Assert.Contains(bans, b => b.Username == "alvo");
        await Expect(await gs.PostAsJsonAsync("/server/staff/unban", new { actorAccountId = owner.AccountId, username = "ALVO" }), HttpStatusCode.NoContent);
        Assert.DoesNotContain(await Get<List<StaffBanDto>>(gs, "/server/staff/bans"), b => b.Username == "alvo");

        // Bases: claim where you stand, list, delete.
        var b = await Post<BaseDto>(gs, "/server/staff/bases", new { actorAccountId = owner.AccountId, name = "QG", position = new Vec3(400, 300, 20) });
        Assert.Contains(await Get<List<StaffBaseDto>>(gs, "/server/staff/bases"), x => x.Id == b.Id && x.Owner == "dono");
        await Expect(await gs.DeleteAsync($"/server/staff/bases/{b.Id}?actorAccountId={admin.AccountId}"), HttpStatusCode.Forbidden);
        await Expect(await gs.DeleteAsync($"/server/staff/bases/{b.Id}?actorAccountId={owner.AccountId}"), HttpStatusCode.NoContent);

        // Vehicles.
        await Post<object>(gs, "/server/staff/vehicles", new { actorAccountId = owner.AccountId, type = "Sedan", position = new Vec3(10, 0, 10), yaw = 0.0 });
        Assert.Equal(1, await host.WithDb(db => db.Vehicles.CountAsync()));

        var audit = await host.WithDb(db => db.AuditLogs.Select(a => a.Action).ToListAsync());
        Assert.Contains("player.item_give", audit);
        Assert.Contains("player.ban", audit);
        Assert.Contains("player.unban", audit);
        Assert.Contains("base.create", audit);
        Assert.Contains("vehicle.spawn", audit);
    }
}
