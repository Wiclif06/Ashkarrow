using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Infrastructure;
using Ashkarrow.Api.Services;

namespace Ashkarrow.Api.Endpoints;

public record RegisterRequest(string Username, string Password);
public record LoginRequest(string Username, string Password);
public record MeResponse(Guid AccountId, string Username, string Role, IReadOnlyList<string> Permissions, long Wallet, long Bank, DateTime CreatedAt);
public record AlertDto(long Id, DateTime At, Guid BaseId, string BaseName, Guid StructureId, bool AlarmTriggered, string Message);

public static class PublicEndpoints
{
    public static void MapPublicEndpoints(this WebApplication app)
    {
        app.MapGet("/health", async (GameDb db, CancellationToken ct) =>
            Results.Ok(new { status = "ok", database = await db.Database.CanConnectAsync(ct) }));

        var auth = app.MapGroup("/auth").RequireRateLimiting("auth");
        auth.MapPost("/register", (RegisterRequest r, AccountService s, CancellationToken ct) => s.RegisterAsync(r.Username, r.Password, ct));
        auth.MapPost("/login", (LoginRequest r, AccountService s, CancellationToken ct) => s.LoginAsync(r.Username, r.Password, ct));

        var me = app.MapGroup("/me").RequireAuthorization("Player");
        me.MapGet("/", async (CurrentUser cu, CancellationToken ct) =>
        {
            var u = await cu.RequireAsync(ct);
            var perms = u.Role.Name == Domain.RoleNames.Owner ? Domain.Permissions.All : u.Permissions.ToArray();
            return new MeResponse(u.Account.Id, u.Account.Username, u.Role.Name, perms, u.Account.Wallet, u.Account.Bank, u.Account.CreatedAt);
        });
        me.MapGet("/character", async (CurrentUser cu, GameDb db, CancellationToken ct) =>
        {
            var u = await cu.RequireAsync(ct);
            var c = await db.Characters.AsNoTracking().FirstOrDefaultAsync(x => x.AccountId == u.Account.Id, ct);
            return c is null ? Results.NotFound() : Results.Ok(CharacterDto.From(c));
        });
        me.MapGet("/appearance/models", () => Domain.Appearance.Models);
        me.MapPut("/appearance", async (AppearanceRequest r, CurrentUser cu, GameDb db, CancellationToken ct) =>
        {
            var u = await cu.RequireAsync(ct);
            if (!Domain.Appearance.IsValid(r.Model)) throw GameException.Invalid("invalid_model", "Unknown character model.");
            var c = await db.Characters.FirstOrDefaultAsync(x => x.AccountId == u.Account.Id, ct);
            // Before the first join there is no character yet: the game sends the choice again when joining.
            if (c is null) return Results.Ok(new { model = r.Model, saved = false });
            Domain.Appearance.SetModel(c, r.Model);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { model = r.Model, saved = true });
        });
        me.MapGet("/inventory",async (CurrentUser cu, GameDb db, InventoryService inv, CancellationToken ct) =>
        {
            var u = await cu.RequireAsync(ct);
            var c = await db.Characters.AsNoTracking().FirstOrDefaultAsync(x => x.AccountId == u.Account.Id, ct) ?? throw GameException.NotFound("Character");
            return await inv.GetContainerAsync(c.InventoryContainerId, ct);
        });
        me.MapGet("/transactions", async (CurrentUser cu, EconomyService eco, int? take, CancellationToken ct) =>
            await eco.HistoryAsync((await cu.RequireAsync(ct)).Account.Id, take ?? 50, ct));
        me.MapGet("/bases", async (CurrentUser cu, GameDb db, BaseService bases, CancellationToken ct) =>
        {
            var id = (await cu.RequireAsync(ct)).Account.Id;
            var ids = await db.BaseMembers.AsNoTracking().Where(m => m.AccountId == id).Select(m => m.BaseId)
                .Union(db.Bases.AsNoTracking().Where(b => b.OwnerAccountId == id).Select(b => b.Id)).ToListAsync(ct);
            var list = new List<BaseDto>();
            foreach (var b in ids) list.Add(await bases.GetAsync(b, ct));
            return list;
        });
        me.MapGet("/vehicles", async (CurrentUser cu, VehicleService v, CancellationToken ct) =>
            await v.ListAsync((await cu.RequireAsync(ct)).Account.Id, ct));
        me.MapGet("/alerts", async (CurrentUser cu, GameDb db, int? take, CancellationToken ct) =>
        {
            var id = (await cu.RequireAsync(ct)).Account.Id;
            var baseIds = await db.BaseMembers.AsNoTracking().Where(m => m.AccountId == id).Select(m => m.BaseId)
                .Union(db.Bases.AsNoTracking().Where(b => b.OwnerAccountId == id).Select(b => b.Id)).ToListAsync(ct);
            return await (from a in db.RaidAlerts.AsNoTracking()
                          join b in db.Bases.AsNoTracking() on a.BaseId equals b.Id
                          where baseIds.Contains(a.BaseId)
                          orderby a.Id descending
                          select new AlertDto(a.Id, a.At, a.BaseId, b.Name, a.StructureId, a.AlarmTriggered, a.Message))
                .Take(Math.Clamp(take ?? 50, 1, 500)).ToListAsync(ct);
        });
    }
}
