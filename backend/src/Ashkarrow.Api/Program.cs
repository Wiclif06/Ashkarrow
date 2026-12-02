using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Endpoints;
using Ashkarrow.Api.Infrastructure;
using Ashkarrow.Api.Services;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// ---------------------------------------------------------------------------
// Options (all secrets come from environment variables / secret store)
// ---------------------------------------------------------------------------
builder.Services.Configure<JwtOptions>(config.GetSection("Jwt"));
builder.Services.Configure<GameServerOptions>(config.GetSection("GameServer"));
builder.Services.Configure<BootstrapOptions>(config.GetSection("Bootstrap"));
builder.Services.Configure<MaintenanceOptions>(config.GetSection("Maintenance"));
builder.Services.PostConfigure<JwtOptions>(o =>
{
    if (!string.IsNullOrEmpty(o.SigningKey) && o.SigningKey.Length >= 32) return;
    if (!builder.Environment.IsProduction())
    {
        // Development only: ephemeral key (tokens become invalid on restart).
        o.SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        return;
    }
    throw new InvalidOperationException("Jwt:SigningKey (env Jwt__SigningKey) must be set to at least 32 characters in production.");
});

// ---------------------------------------------------------------------------
// Database
// ---------------------------------------------------------------------------
var provider = config["Database:Provider"] ?? "Sqlite";
var connection = config.GetConnectionString("Game") ?? "Data Source=ashkarrow.db";
builder.Services.AddDbContext<GameDb>(o =>
{
    if (provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase)) o.UseNpgsql(connection);
    else o.UseSqlite(connection);
});

// ---------------------------------------------------------------------------
// Services
// ---------------------------------------------------------------------------
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(_ => new Random());
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<Idempotency>();
builder.Services.AddScoped<BanService>();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<CharacterService>();
builder.Services.AddScoped<InventoryService>();
builder.Services.AddScoped<BaseService>();
builder.Services.AddScoped<VehicleService>();
builder.Services.AddScoped<EconomyService>();
builder.Services.AddScoped<AdminService>();
builder.Services.AddScoped<ConfigService>();
builder.Services.AddHostedService<MaintenanceService>();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

// ---------------------------------------------------------------------------
// Authentication / authorization
// ---------------------------------------------------------------------------
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer()
    .AddScheme<AuthenticationSchemeOptions, GameServerAuthHandler>(GameServerAuthHandler.Scheme, null);
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<TokenService>((o, tokens) =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = tokens.ValidationParameters();
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("Player", p => p.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme).RequireAuthenticatedUser())
    .AddPolicy("GameServer", p => p.AddAuthenticationSchemes(GameServerAuthHandler.Scheme).RequireRole("game-server"));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    var perMinute = config.GetValue("RateLimits:AuthPerMinute", 20);
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

// ---------------------------------------------------------------------------
// Error handling: rule violations become JSON errors, never stack traces.
// ---------------------------------------------------------------------------
app.UseExceptionHandler(errorApp => errorApp.Run(async ctx =>
{
    var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (status, code, message) = ex switch
    {
        GameException g => (g.Status, g.Code, g.Message),
        DbUpdateConcurrencyException => (409, "conflict", "The data changed concurrently; reload and retry."),
        BadHttpRequestException b => (400, "bad_request", b.Message),
        _ => (500, "internal_error", "Unexpected server error."),
    };
    ctx.Response.StatusCode = status;
    await ctx.Response.WriteAsJsonAsync(new ErrorResponse(code, message));
}));

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapPublicEndpoints();
app.MapServerEndpoints();
app.MapAdminEndpoints();

// ---------------------------------------------------------------------------
// Startup: schema, seed data, bootstrap owner, configuration sanity checks.
// ---------------------------------------------------------------------------
_ = app.Services.GetRequiredService<IOptions<JwtOptions>>().Value; // fail fast if the signing key is missing in production

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<GameDb>();
    if (db.Database.IsNpgsql()) await db.Database.MigrateAsync();
    else
    {
        await db.Database.EnsureCreatedAsync();
        // Local SQLite databases are not migrated: top up columns added after they were created (mirrors the migrations).
        if (db.Database.IsSqlite())
        {
            var conn = db.Database.GetDbConnection();
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('LootSpawnPoints') WHERE name = 'LastDefinitionId'";
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 0)
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE LootSpawnPoints ADD COLUMN LastDefinitionId TEXT NULL");
                await db.Database.ExecuteSqlRawAsync("UPDATE Settings SET LootRespawnMinutes = 360 WHERE LootRespawnMinutes = 30");
            }
        }
    }
    await db.SeedAsync();
    await scope.ServiceProvider.GetRequiredService<AccountService>().EnsureBootstrapOwnerAsync(CancellationToken.None);

    var servers = scope.ServiceProvider.GetRequiredService<IOptions<GameServerOptions>>().Value;
    if (servers.ApiKeys.Count(k => k.Key.Length >= 32) == 0)
        app.Logger.LogWarning("No GameServer:ApiKeys of at least 32 characters configured; dedicated servers cannot connect.");
}

app.Run();

public partial class Program;
