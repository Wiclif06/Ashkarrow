using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Endpoints;
using Ashkarrow.Api.Services;
using static Ashkarrow.Tests.TestHost;

namespace Ashkarrow.Tests;

public class AuthAndAdminTests
{
    [Fact]
    public async Task Register_login_and_me()
    {
        using var host = new TestHost();
        var reg = await host.RegisterAsync("survivor_1");
        Assert.Equal(RoleNames.Player, reg.Role);

        var client = host.CreateClient();
        var bad = await client.PostAsJsonAsync("/auth/login", new { username = "survivor_1", password = "wrong-password!!" });
        await Expect(bad, HttpStatusCode.Unauthorized);
        var dup = await client.PostAsJsonAsync("/auth/register", new { username = "SURVIVOR_1", password = "another-password" });
        await Expect(dup, HttpStatusCode.Conflict);
        var weak = await client.PostAsJsonAsync("/auth/register", new { username = "weakling", password = "123" });
        await Expect(weak, HttpStatusCode.BadRequest);

        var login = await Post<AuthResult>(client, "/auth/login", new { username = "survivor_1", password = "correct-horse-battery" });
        var me = await Get<MeResponse>(host.As(login.Token), "/me");
        Assert.Equal(reg.AccountId, me.AccountId);
        Assert.Equal(250, me.Wallet);

        await Expect(await client.GetAsync("/me"), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Tokens_expire()
    {
        using var host = new TestHost { TokenLifetimeMinutes = 60 };
        var p = await host.RegisterAsync("short_lived");
        await Expect(await host.As(p.Token).GetAsync("/me"), HttpStatusCode.OK);
        host.Clock.Advance(TimeSpan.FromMinutes(61));
        await Expect(await host.As(p.Token).GetAsync("/me"), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task First_owner_is_promoted_from_configuration_without_hardcoded_credentials()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"ashkarrow-boot-{Guid.NewGuid():N}.db");
        Guid accountId;
        using (var first = new TestHost(dbPath))
        {
            accountId = (await first.RegisterAsync("founder")).AccountId;
        }
        using var second = new TestHost(dbPath) { BootstrapOwner = accountId };
        var login = await Post<AuthResult>(second.CreateClient(), "/auth/login", new { username = "founder", password = "correct-horse-battery" });
        Assert.Equal(RoleNames.Owner, login.Role);

        var audit = await Get<List<AuditDto>>(second.As(login.Token), "/admin/audit?action=role.bootstrap_owner");
        var entry = Assert.Single(audit);
        Assert.Equal("system", entry.ActorName);
        Assert.Equal(accountId, entry.TargetAccountId);
    }

    [Fact]
    public async Task Game_server_endpoints_require_a_valid_server_key()
    {
        using var host = new TestHost();
        await Expect(await host.CreateClient().GetAsync("/server/settings"), HttpStatusCode.Unauthorized);
        var wrong = host.CreateClient();
        wrong.DefaultRequestHeaders.Add("X-Server-Key", "not-the-key-but-long-enough-0123456789");
        await Expect(await wrong.GetAsync("/server/settings"), HttpStatusCode.Unauthorized);
        // A player token is not a server credential either.
        var player = await host.RegisterAsync("sneaky");
        await Expect(await host.As(player.Token).GetAsync("/server/settings"), HttpStatusCode.Unauthorized);
        await Expect(await host.GameServer().GetAsync("/server/settings"), HttpStatusCode.OK);
    }

    [Fact]
    public async Task Game_server_validates_client_tokens()
    {
        using var host = new TestHost();
        var p = await host.RegisterAsync("client1");
        var ok = await Post<ValidateTokenResponse>(host.GameServer(), "/server/auth/validate", new { token = p.Token });
        Assert.Equal(p.AccountId, ok.AccountId);
        var res = await host.GameServer().PostAsJsonAsync("/server/auth/validate", new { token = p.Token + "x" });
        await Expect(res, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Permissions_and_rank_are_enforced()
    {
        using var host = new TestHost();
        var player = await host.RegisterAsync("plain_player");
        var mod = await host.StaffAsync("moderator1", RoleNames.Moderator);
        var admin = await host.StaffAsync("admin1", RoleNames.Admin);

        await Expect(await host.As(player.Token).GetAsync("/admin/players"), HttpStatusCode.Forbidden);
        await Expect(await host.As(mod.Token).GetAsync("/admin/players"), HttpStatusCode.OK);
        await Expect(await host.As(mod.Token).GetAsync("/admin/config/settings"), HttpStatusCode.Forbidden);

        // Moderator may kick players but not staff of higher rank.
        var kick = await host.As(mod.Token).PostAsJsonAsync($"/admin/players/{player.AccountId}/kick", new { reason = "afk" });
        await Expect(kick, HttpStatusCode.NoContent);
        var banAdmin = await host.As(mod.Token).PostAsJsonAsync($"/admin/players/{admin.AccountId}/ban", new { reason = "coup" });
        await Expect(banAdmin, HttpStatusCode.Forbidden);

        // Admin cannot manage roles by default (Owner only).
        var promote = await host.As(admin.Token).PutAsJsonAsync($"/admin/players/{player.AccountId}/role", new { role = "Moderator" });
        await Expect(promote, HttpStatusCode.Forbidden);

        // Demotion takes effect immediately, even with the old token.
        await host.WithDb(async db =>
        {
            (await db.Accounts.FirstAsync(a => a.Id == mod.AccountId)).Role = RoleNames.Player;
            await db.SaveChangesAsync();
        });
        await Expect(await host.As(mod.Token).GetAsync("/admin/players"), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Owner_can_edit_role_permissions_and_assign_roles()
    {
        using var host = new TestHost();
        var owner = await host.StaffAsync("owner1", RoleNames.Owner);
        var target = await host.RegisterAsync("helper1");
        var o = host.As(owner.Token);

        await Expect(await o.PutAsJsonAsync($"/admin/players/{target.AccountId}/role", new { role = "Support" }), HttpStatusCode.NoContent);
        await Expect(await host.As(target.Token).GetAsync("/admin/players"), HttpStatusCode.OK);
        await Expect(await host.As(target.Token).GetAsync("/admin/vehicles"), HttpStatusCode.Forbidden);

        var role = await Put<RoleDto>(o, "/admin/roles/Support", new { permissions = new[] { "players.view", "vehicles.manage" } });
        Assert.Contains("vehicles.manage", role.Permissions);
        await Expect(await host.As(target.Token).GetAsync("/admin/vehicles"), HttpStatusCode.OK);

        await Expect(await o.PutAsJsonAsync("/admin/roles/Owner", new { permissions = Array.Empty<string>() }), HttpStatusCode.Forbidden);
        await Expect(await o.PutAsJsonAsync("/admin/roles/Support", new { permissions = new[] { "nope" } }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Ban_blocks_login_and_join_and_queues_kick()
    {
        using var host = new TestHost();
        var admin = await host.StaffAsync("admin2", RoleNames.Admin);
        var (victim, _) = await host.PlayerAsync("cheater");

        var ban = await Post<PunishmentDto>(host.As(admin.Token), $"/admin/players/{victim.AccountId}/ban", new { reason = "aimbot", hours = 48 });
        Assert.NotNull(ban.ExpiresAt);

        var login = await host.CreateClient().PostAsJsonAsync("/auth/login", new { username = "cheater", password = "correct-horse-battery" });
        await Expect(login, HttpStatusCode.Forbidden);
        var join = await host.GameServer().PostAsJsonAsync($"/server/players/{victim.AccountId}/join", new { });
        await Expect(join, HttpStatusCode.Forbidden);
        await Expect(await host.As(victim.Token).GetAsync("/me"), HttpStatusCode.Forbidden);

        var pending = await Get<List<AdminCommandDto>>(host.GameServer(), "/server/commands/pending");
        Assert.Contains(pending, c => c.TargetAccountId == victim.AccountId && c.Type == "kick");

        // Temporary ban expires on its own.
        host.Clock.Advance(TimeSpan.FromHours(49));
        await Expect(await host.CreateClient().PostAsJsonAsync("/auth/login", new { username = "cheater", password = "correct-horse-battery" }), HttpStatusCode.OK);

        // Permanent ban + unban.
        await Post<PunishmentDto>(host.As(admin.Token), $"/admin/players/{victim.AccountId}/ban", new { reason = "again" });
        await Expect(await host.CreateClient().PostAsJsonAsync("/auth/login", new { username = "cheater", password = "correct-horse-battery" }), HttpStatusCode.Forbidden);
        await Expect(await host.As(admin.Token).PostAsync($"/admin/players/{victim.AccountId}/unban", null), HttpStatusCode.NoContent);
        await Expect(await host.CreateClient().PostAsJsonAsync("/auth/login", new { username = "cheater", password = "correct-horse-battery" }), HttpStatusCode.OK);

        var history = await Get<List<PunishmentDto>>(host.As(admin.Token), $"/admin/players/{victim.AccountId}/punishments");
        Assert.Equal(2, history.Count(p => p.Type == "ban"));
    }

    [Fact]
    public async Task Admin_commands_persist_and_are_delivered_to_game_server()
    {
        using var host = new TestHost();
        var admin = await host.StaffAsync("admin3", RoleNames.Admin);
        var (p, character) = await host.PlayerAsync("wanderer");
        var a = host.As(admin.Token);

        var tp = await Post<CommandIdResponse>(a, $"/admin/players/{p.AccountId}/commands", new { type = "teleport", position = new Vec3(4000, 4000, 50) });
        var me = await Get<CharacterDto>(host.As(p.Token), "/me/character");
        Assert.Equal(4000, me.Position.X);

        var pending = await Get<List<AdminCommandDto>>(host.GameServer(), "/server/commands/pending");
        Assert.Contains(pending, c => c.Id == tp.CommandId && c.Type == "teleport");
        await Expect(await host.GameServer().PostAsJsonAsync($"/server/commands/{tp.CommandId}/ack", new { result = "ok" }), HttpStatusCode.NoContent);
        pending = await Get<List<AdminCommandDto>>(host.GameServer(), "/server/commands/pending");
        Assert.DoesNotContain(pending, c => c.Id == tp.CommandId);

        // Teleport allowance prevents a false anti-cheat flag on the next autosave.
        var save = await Put<StateSaveResult>(host.GameServer(), $"/server/characters/{character.Id}/state", State(new Vec3(4000, 4000, 50)));
        Assert.False(save.PositionRejected);

        // Heal and revive
        await Post<DeathResult>(host.GameServer(), $"/server/characters/{character.Id}/death", new { operationId = Op(), cause = "fall" });
        await Expect(await a.PostAsJsonAsync($"/admin/players/{p.AccountId}/commands", new { type = "heal" }), HttpStatusCode.Conflict);
        await Post<CommandIdResponse>(a, $"/admin/players/{p.AccountId}/commands", new { type = "revive" });
        Assert.True((await Get<CharacterDto>(host.As(p.Token), "/me/character")).Alive);

        // Admin modes only on yourself (non-owner).
        await Expect(await a.PostAsJsonAsync($"/admin/players/{p.AccountId}/commands", new { type = "invisible" }), HttpStatusCode.Forbidden);
        await Post<CommandIdResponse>(a, $"/admin/players/{admin.AccountId}/commands", new { type = "invincible", enabled = true });

        var audit = await Get<List<AuditDto>>(a, $"/admin/audit?target={p.AccountId}");
        Assert.Contains(audit, e => e.Action == "player.teleport" && e.ActorAccountId == admin.AccountId);
        Assert.Contains(audit, e => e.Action == "player.revive");
    }

    [Fact]
    public async Task Anti_teleport_rejects_impossible_movement()
    {
        using var host = new TestHost();
        var (_, c) = await host.PlayerAsync("speedy", new Vec3(0, 0, 0));
        host.Clock.Advance(TimeSpan.FromSeconds(31)); // past join grace
        var ok = await Put<StateSaveResult>(host.GameServer(), $"/server/characters/{c.Id}/state", State(new Vec3(150, 0, 0))); // ~4.8 m/s
        Assert.False(ok.PositionRejected);
        host.Clock.Advance(TimeSpan.FromSeconds(10));
        var bad = await Put<StateSaveResult>(host.GameServer(), $"/server/characters/{c.Id}/state", State(new Vec3(5150, 0, 0))); // 500 m/s
        Assert.True(bad.PositionRejected);
        Assert.Equal(150, bad.Position.X);
        Assert.Equal(1, await host.WithDb(db => db.AntiCheatEvents.CountAsync()));
    }

    [Fact]
    public async Task Server_vouched_teleport_is_kept()
    {
        // A staff /tp or noclip flight done by the game server itself: the next save carries teleported=true.
        using var host = new TestHost();
        var (_, c) = await host.PlayerAsync("jumper", new Vec3(0, 0, 0));
        host.Clock.Advance(TimeSpan.FromSeconds(31));
        host.Clock.Advance(TimeSpan.FromSeconds(10));
        var jump = State(new Vec3(2000, 0, 1500)) with { Teleported = true };
        var res = await Put<StateSaveResult>(host.GameServer(), $"/server/characters/{c.Id}/state", jump);
        Assert.False(res.PositionRejected);
        Assert.Equal(0, await host.WithDb(db => db.AntiCheatEvents.CountAsync()));
    }

    [Fact]
    public async Task Game_server_restart_clears_players_left_online()
    {
        using var host = new TestHost();
        await host.PlayerAsync("ghost", new Vec3(0, 0, 0));
        Assert.Equal(1, await host.WithDb(db => db.Accounts.CountAsync(a => a.IsOnline)));
        var r = await host.GameServer().PostAsync("/server/players/reset-online", null);
        r.EnsureSuccessStatusCode();
        Assert.Equal(0, await host.WithDb(db => db.Accounts.CountAsync(a => a.IsOnline)));
    }

    [Fact]
    public async Task Settings_changes_are_validated_and_audited()
    {
        using var host = new TestHost();
        var admin = await host.StaffAsync("admin4", RoleNames.Admin);
        var a = host.As(admin.Token);
        var settings = await Get<GameSettings>(a, "/admin/config/settings");
        settings.LootMultiplier = 2.5;
        settings.RaidWindows = [new RaidWindow { Day = DayOfWeek.Saturday, StartHour = 18, EndHour = 23 }];
        var saved = await Put<GameSettings>(a, "/admin/config/settings", settings);
        Assert.Equal(2.5, saved.LootMultiplier);
        Assert.Single(saved.RaidWindows);

        settings.MaxPlayers = 0;
        await Expect(await a.PutAsJsonAsync("/admin/config/settings", settings, JsonOpts), HttpStatusCode.BadRequest);

        var log = await Get<List<AuditDto>>(a, "/admin/audit?action=config.settings");
        var entry = Assert.Single(log);
        Assert.Contains("\"lootMultiplier\":1", entry.Details);
        Assert.Contains("\"lootMultiplier\":2.5", entry.Details);
    }

    [Fact]
    public async Task Admin_money_and_items_are_logged()
    {
        using var host = new TestHost();
        var admin = await host.StaffAsync("admin5", RoleNames.Admin);
        var (p, _) = await host.PlayerAsync("lucky");
        var a = host.As(admin.Token);
        var bal = await Put<BalanceDto>(a, $"/admin/players/{p.AccountId}/money", new { wallet = 10_000L, bank = 500L });
        Assert.Equal(10_000, bal.Wallet);
        await Post<object>(a, $"/admin/players/{p.AccountId}/items", new { definitionId = "rifle_ranger", quantity = 1 });
        var inv = await Get<ContainerDto>(a, $"/admin/players/{p.AccountId}/inventory");
        var rifle = Assert.Single(inv.Items, i => i.DefinitionId == "rifle_ranger");
        await Expect(await a.DeleteAsync($"/admin/players/{p.AccountId}/items/{rifle.Id}"), HttpStatusCode.NoContent);
        inv = await Get<ContainerDto>(a, $"/admin/players/{p.AccountId}/inventory");
        Assert.DoesNotContain(inv.Items, i => i.DefinitionId == "rifle_ranger");

        var log = await Get<List<AuditDto>>(a, $"/admin/audit?target={p.AccountId}");
        Assert.Contains(log, e => e.Action == "money.admin_set");
        Assert.Contains(log, e => e.Action == "player.item_give");
        Assert.Contains(log, e => e.Action == "player.item_remove");
    }

    public static CharacterStateUpdate State(Vec3 pos) => new(pos, 0, 90, 80, 70, 60, 100, 36.6, 0, 0, Fracture.None);
}

public record CommandIdResponse(Guid CommandId);
