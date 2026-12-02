using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;

namespace Ashkarrow.Api.Infrastructure;

public class JwtOptions
{
    public string Issuer { get; set; } = "ashkarrow-backend";
    public string Audience { get; set; } = "ashkarrow";
    /// <summary>At least 32 bytes. Must come from environment/secret store, never from source code.</summary>
    public string? SigningKey { get; set; }
    public int LifetimeMinutes { get; set; } = 720;
}

public class GameServerKey
{
    public string Name { get; set; } = "";
    public string Key { get; set; } = "";
}

public class GameServerOptions
{
    public List<GameServerKey> ApiKeys { get; set; } = [];
}

public class BootstrapOptions
{
    /// <summary>Account id (GUID) that is promoted to Owner on startup / login.</summary>
    public Guid? OwnerAccountId { get; set; }
}

public class TokenService(IOptions<JwtOptions> options, TimeProvider clock)
{
    public string Issue(Account account)
    {
        var o = options.Value;
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(o.SigningKey!));
        var now = clock.GetUtcNow().UtcDateTime;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = o.Issuer,
            Audience = o.Audience,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, account.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.UniqueName, account.Username),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            ]),
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(o.LifetimeMinutes),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        });
    }

    public TokenValidationParameters ValidationParameters()
    {
        var o = options.Value;
        return new TokenValidationParameters
        {
            ValidIssuer = o.Issuer,
            ValidAudience = o.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(o.SigningKey!)),
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = JwtRegisteredClaimNames.UniqueName,
            // Validate lifetime against the same clock that issued the token.
            LifetimeValidator = (notBefore, expires, _, p) =>
            {
                var now = clock.GetUtcNow().UtcDateTime;
                return (notBefore is null || notBefore.Value <= now + p.ClockSkew) && expires is not null && expires.Value > now - p.ClockSkew;
            },
        };
    }

    /// <summary>Used by the dedicated server to verify a token a connecting client presented.</summary>
    public async Task<Guid?> ValidateAndGetAccountIdAsync(string token)
    {
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, ValidationParameters());
        if (!result.IsValid || !result.Claims.TryGetValue(JwtRegisteredClaimNames.Sub, out var sub)) return null;
        return Guid.TryParse(sub?.ToString(), out var id) ? id : null;
    }
}

/// <summary>Authenticates dedicated game servers via the X-Server-Key header.</summary>
public class GameServerAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    IOptionsMonitor<GameServerOptions> servers)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme = "GameServer";
    public const string Header = "X-Server-Key";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(Header, out var provided) || string.IsNullOrEmpty(provided))
            return Task.FromResult(AuthenticateResult.NoResult());

        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided.ToString()));
        foreach (var k in servers.CurrentValue.ApiKeys.Where(k => k.Key.Length >= 32))
        {
            var expected = SHA256.HashData(Encoding.UTF8.GetBytes(k.Key));
            if (CryptographicOperations.FixedTimeEquals(providedHash, expected))
            {
                var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, k.Name), new Claim(ClaimTypes.Role, "game-server")], Scheme);
                return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
            }
        }
        return Task.FromResult(AuthenticateResult.Fail("Invalid server key."));
    }
}

public record StaffUser(Account Account, Role Role, IReadOnlySet<string> Permissions)
{
    public Actor Actor => new(Account.Id, Account.Username);
    public bool Has(string permission) => Role.Name == RoleNames.Owner || Permissions.Contains(permission);
}

/// <summary>Resolves the calling account from the JWT and its *current* role/permissions from the database,
/// so demotions and bans take effect immediately without waiting for token expiry.</summary>
public class CurrentUser(IHttpContextAccessor http, GameDb db, BanService bans)
{
    StaffUser? _cached;

    public Guid? AccountId =>
        Guid.TryParse(http.HttpContext?.User.FindFirstValue(JwtRegisteredClaimNames.Sub)
                      ?? http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public async Task<StaffUser> RequireAsync(CancellationToken ct = default)
    {
        if (_cached is not null) return _cached;
        var id = AccountId ?? throw new GameException(401, "unauthenticated", "Login required.");
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct)
                      ?? throw new GameException(401, "unauthenticated", "Account no longer exists.");
        if (await bans.ActiveBanAsync(account.Id, ct) is { } ban)
            throw GameException.Forbidden("banned", $"Account banned: {ban.Reason}");
        var role = await db.Roles.FirstAsync(r => r.Name == account.Role, ct);
        return _cached = new StaffUser(account, role, role.PermissionSet());
    }

    public async Task<StaffUser> RequirePermissionAsync(string permission, CancellationToken ct = default)
    {
        var user = await RequireAsync(ct);
        if (!user.Has(permission))
            throw GameException.Forbidden("missing_permission", $"Permission '{permission}' required.");
        return user;
    }
}

public class BanService(GameDb db, TimeProvider clock)
{
    public async Task<Ban?> ActiveBanAsync(Guid accountId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return await db.Bans.AsNoTracking()
            .Where(b => b.AccountId == accountId && b.RevokedAt == null && (b.ExpiresAt == null || b.ExpiresAt > now))
            .OrderByDescending(b => b.IssuedAt)
            .FirstOrDefaultAsync(ct);
    }
}

public static class EndpointPermissionExtensions
{
    /// <summary>Rejects the request unless the caller's current role grants the permission.</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission) where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var current = ctx.HttpContext.RequestServices.GetRequiredService<CurrentUser>();
            await current.RequirePermissionAsync(permission, ctx.HttpContext.RequestAborted);
            return await next(ctx);
        });
        return builder;
    }
}
