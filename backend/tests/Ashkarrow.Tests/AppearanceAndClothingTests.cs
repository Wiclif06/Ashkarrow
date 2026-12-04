using System.Net;
using System.Net.Http.Json;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Services;
using static Ashkarrow.Tests.TestHost;

namespace Ashkarrow.Tests;

public class AppearanceAndClothingTests
{
    [Fact]
    public async Task Join_stores_the_survivor_picked_in_the_menu_and_ignores_unknown_ids()
    {
        using var host = new TestHost();
        var auth = await host.RegisterAsync("picker");
        var server = host.GameServer();

        var first = await Post<JoinResult>(server, $"/server/players/{auth.AccountId}/join", new { spawn = new Vec3(1, 1, 0), model = "f_kate" });
        Assert.Equal("f_kate", first.Character.Model);

        var bogus = await Post<JoinResult>(server, $"/server/players/{auth.AccountId}/join", new { model = "../../etc/passwd" });
        Assert.Equal("f_kate", bogus.Character.Model);

        var changed = await Post<JoinResult>(server, $"/server/players/{auth.AccountId}/join", new { model = "m_leonard" });
        Assert.Equal("m_leonard", changed.Character.Model);
    }

    [Fact]
    public async Task Player_can_change_model_from_the_menu_with_a_valid_id_only()
    {
        using var host = new TestHost();
        var (auth, c) = await host.PlayerAsync("dresser");
        Assert.Equal(Appearance.DefaultModel, c.Model);
        var me = host.As(auth.Token);

        Assert.Equal(8, (await Get<string[]>(me, "/me/appearance/models")).Length);
        await Put<object>(me, "/me/appearance", new { model = "f_sophie" });
        Assert.Equal("f_sophie", (await Get<CharacterDto>(me, "/me/character")).Model);

        var bad = await me.PutAsJsonAsync("/me/appearance", new { model = "x_unknown" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("f_sophie", (await Get<CharacterDto>(me, "/me/character")).Model);
    }

    [Fact]
    public async Task Clothing_crates_spawn_wearable_clothes()
    {
        using var host = new TestHost();
        await host.PlayerAsync("looter");
        var server = host.GameServer();
        var points = Enumerable.Range(0, 20).Select(i => new
        {
            id = Guid.NewGuid(), region = "Vila", dangerTier = 1, categories = "Clothing", position = new Vec3(i * 5, 0, 0),
        }).ToArray();
        await Post<object>(server, "/server/loot/spawn-points", points);
        var spawned = await Post<List<SpawnedLoot>>(server, "/server/loot/tick", new { maxPoints = 100 });
        Assert.Equal(20, spawned.Count);
        Assert.All(spawned, s => Assert.True(s.DefinitionId.StartsWith("cloth_") || s.DefinitionId.StartsWith("bag_"), s.DefinitionId));   // clothes and bags (pochete, mochila escolar, de trilha)
        Assert.True(spawned.Select(s => s.DefinitionId).Distinct().Count() > 3);
    }

    [Fact]
    public async Task Mixed_crates_pick_a_category_first_so_clothing_does_not_crowd_out_food()
    {
        using var host = new TestHost();
        await host.PlayerAsync("looter2");
        var server = host.GameServer();
        var points = Enumerable.Range(0, 200).Select(i => new
        {
            id = Guid.NewGuid(), region = "Vila", dangerTier = 1, categories = "Food,Clothing", position = new Vec3(i * 5, 0, 0),
        }).ToArray();
        await Post<object>(server, "/server/loot/spawn-points", points);
        var spawned = await Post<List<SpawnedLoot>>(server, "/server/loot/tick", new { maxPoints = 1000 });
        var clothing = spawned.Count(s => s.DefinitionId.StartsWith("cloth_"));
        Assert.InRange(clothing, 60, 140);   // ~50 % with a fair category roll
    }
}
