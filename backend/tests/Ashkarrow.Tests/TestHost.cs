using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Services;

namespace Ashkarrow.Tests;

/// <summary>Boots the real API (all middleware, auth and EF Core) on a temporary SQLite database file.</summary>
public sealed class TestHost : WebApplicationFactory<Program>
{
    public const string ServerKey = "test-server-key-0123456789-abcdefghijklmnop";
    public static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public string DbPath { get; }
    public Guid? BootstrapOwner { get; init; }
    /// <summary>Long by default because many tests fast-forward the clock by days.</summary>
    public int TokenLifetimeMinutes { get; init; } = 60 * 24 * 60;
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero)); // Tuesday

    readonly bool _ownsDb;

    public TestHost(string? dbPath = null)
    {
        _ownsDb = dbPath is null;
        DbPath = dbPath ?? Path.Combine(Path.GetTempPath(), $"ashkarrow-test-{Guid.NewGuid():N}.db");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        if (PostgresBase is { } pg)
        {
            builder.UseSetting("ConnectionStrings:Game", $"{pg};Database={PostgresDbName}");
            builder.UseSetting("Database:Provider", "Postgres");
        }
        else
        {
            builder.UseSetting("ConnectionStrings:Game", $"Data Source={DbPath};Pooling=False");
            builder.UseSetting("Database:Provider", "Sqlite");
        }
        builder.UseSetting("GameServer:ApiKeys:0:Name", "test-server");
        builder.UseSetting("GameServer:ApiKeys:0:Key", ServerKey);
        builder.UseSetting("Maintenance:Enabled", "false");
        builder.UseSetting("RateLimits:AuthPerMinute", "100000");
        builder.UseSetting("Jwt:SigningKey", "test-signing-key-only-for-automated-tests-000000");
        builder.UseSetting("Jwt:LifetimeMinutes", TokenLifetimeMinutes.ToString());
        if (BootstrapOwner is { } owner) builder.UseSetting("Bootstrap:OwnerAccountId", owner.ToString());
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(Clock);
            s.RemoveAll<Random>();
            s.AddSingleton(new Random(42));
        });
    }

    public HttpClient GameServer()
    {
        var c = CreateClient();
        c.DefaultRequestHeaders.Add("X-Server-Key", ServerKey);
        return c;
    }

    public HttpClient As(string token)
    {
        var c = CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    public async Task<AuthResult> RegisterAsync(string username, string password = "correct-horse-battery")
    {
        var res = await CreateClient().PostAsJsonAsync("/auth/register", new { username, password });
        await Expect(res, HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<AuthResult>(JsonOpts))!;
    }

    /// <summary>Registers a player and joins the game server; returns token, account and character.</summary>
    public async Task<(AuthResult Auth, CharacterDto Character)> PlayerAsync(string username, Vec3? spawn = null)
    {
        var auth = await RegisterAsync(username);
        var join = await Post<JoinResult>(GameServer(), $"/server/players/{auth.AccountId}/join", new { spawn = spawn ?? new Vec3(100, 100, 0) });
        return (auth, join.Character);
    }

    /// <summary>Test-only shortcut to give an account a role directly in the database.</summary>
    public async Task<AuthResult> StaffAsync(string username, string role)
    {
        var auth = await RegisterAsync(username);
        await WithDb(async db =>
        {
            var a = await db.Accounts.FirstAsync(x => x.Id == auth.AccountId);
            a.Role = role;
            await db.SaveChangesAsync();
        });
        return auth;
    }

    public async Task WithDb(Func<GameDb, Task> action)
    {
        using var scope = Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<GameDb>());
    }

    public async Task<T> WithDb<T>(Func<GameDb, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<GameDb>());
    }

    public static async Task<T> Post<T>(HttpClient c, string url, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var res = await c.PostAsJsonAsync(url, body, JsonOpts);
        await Expect(res, expected);
        return (await res.Content.ReadFromJsonAsync<T>(JsonOpts))!;
    }

    public static async Task<T> Put<T>(HttpClient c, string url, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var res = await c.PutAsJsonAsync(url, body, JsonOpts);
        await Expect(res, expected);
        return (await res.Content.ReadFromJsonAsync<T>(JsonOpts))!;
    }

    public static async Task<T> Get<T>(HttpClient c, string url)
    {
        var res = await c.GetAsync(url);
        await Expect(res, HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<T>(JsonOpts))!;
    }

    public static async Task<string> Error(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;

    public static async Task Expect(HttpResponseMessage res, HttpStatusCode expected)
    {
        if (res.StatusCode != expected)
            Assert.Fail($"{res.RequestMessage?.Method} {res.RequestMessage?.RequestUri?.PathAndQuery}: expected {(int)expected}, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
    }

    public static string Op() => "op-" + Guid.NewGuid().ToString("N");

    /// <summary>Set ASHKARROW_TEST_POSTGRES (e.g. "Host=localhost;Username=ashkarrow;Password=...") to run every test
    /// against PostgreSQL with migrations instead of SQLite. Each test gets its own database.</summary>
    static readonly string? PostgresBase = Environment.GetEnvironmentVariable("ASHKARROW_TEST_POSTGRES");
    string PostgresDbName => "ashkarrow_test_" + Path.GetFileNameWithoutExtension(DbPath).Replace("-", "_");

    protected override void Dispose(bool disposing)
    {
        if (_ownsDb && PostgresBase is not null)
        {
            try { WithDb(db => db.Database.EnsureDeletedAsync()).GetAwaiter().GetResult(); } catch (Exception) { }
        }
        base.Dispose(disposing);
        if (_ownsDb && PostgresBase is null) try { File.Delete(DbPath); } catch (IOException) { }
    }
}
