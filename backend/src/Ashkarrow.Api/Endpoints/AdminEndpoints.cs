using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Infrastructure;
using Ashkarrow.Api.Services;

namespace Ashkarrow.Api.Endpoints;

public record GiveItemRequest(string DefinitionId, int Quantity);
public record MoneyRequest(long? Wallet, long? Bank);
public record ReasonRequest(string Reason);
public record BanRequest(string Reason, double? Hours);
public record RoleRequest(string Role);
public record CommandRequest(string Type, Vec3? Position, bool? Enabled);
public record SpawnVehicleRequest(VehicleType Type, Vec3 Position, double Yaw, Guid? OwnerAccountId);
public record OwnerRequest(Guid? OwnerAccountId);
public record RefuelRequest(double? Liters);
public record PositionRequest(Vec3 Position);
public record AdminCreateBaseRequest(Guid? OwnerAccountId, Guid? ClanId, string Name, Vec3 Position, int Tier);
public record AdminMemberRequest(Guid AccountId, BasePermission? Permission);
public record AdminCodeRequest(string Code);
public record PermissionsRequest(List<string> Permissions);
public record BaseListItem(Guid Id, string Name, Guid? OwnerAccountId, Guid? ClanId, int Tier, Vec3 Position, DateTime UpkeepPaidUntil, DateTime? ProtectedUntil);

/// <summary>Admin panel API. Every route checks the caller's current role permissions; every mutation is audited.</summary>
public static class AdminEndpoints
{
    public static void MapAdminEndpoints(this WebApplication app)
    {
        var a = app.MapGroup("/admin").RequireAuthorization("Player");

        // Players ---------------------------------------------------------------
        a.MapGet("/players", (AdminService s, bool? online, string? search, int? skip, int? take, CancellationToken ct) =>
            s.ListPlayersAsync(online, search, skip ?? 0, take ?? 50, ct)).RequirePermission(Permissions.PlayersView);
        a.MapGet("/players/{id:guid}", (Guid id, AdminService s, CancellationToken ct) => s.GetPlayerAsync(id, ct)).RequirePermission(Permissions.PlayersView);
        a.MapGet("/players/{id:guid}/inventory", (Guid id, AdminService s, CancellationToken ct) => s.InventoryAsync(id, ct))
            .RequirePermission(Permissions.PlayersInventoryView);
        a.MapPost("/players/{id:guid}/items", async (Guid id, GiveItemRequest r, AdminService s, CurrentUser cu, CancellationToken ct) =>
            new { items = await s.GiveItemAsync(await cu.RequireAsync(ct), id, r.DefinitionId, r.Quantity, ct) })
            .RequirePermission(Permissions.PlayersInventoryEdit);
        a.MapDelete("/players/{id:guid}/items/{itemId:guid}", async (Guid id, Guid itemId, int? quantity, AdminService s, CurrentUser cu, CancellationToken ct) =>
        {
            await s.RemoveItemAsync(await cu.RequireAsync(ct), id, itemId, quantity, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PlayersInventoryEdit);
        a.MapPut("/players/{id:guid}/money", async (Guid id, MoneyRequest r, EconomyService e, CurrentUser cu, CancellationToken ct) =>
            await e.AdminSetAsync(id, r.Wallet, r.Bank, (await cu.RequireAsync(ct)).Actor, ct)).RequirePermission(Permissions.PlayersMoney);
        a.MapPost("/players/{id:guid}/kick", async (Guid id, ReasonRequest r, AdminService s, CurrentUser cu, CancellationToken ct) =>
        {
            await s.KickAsync(await cu.RequireAsync(ct), id, r.Reason, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PlayersKick);
        a.MapPost("/players/{id:guid}/ban", async (Guid id, BanRequest r, AdminService s, CurrentUser cu, CancellationToken ct) =>
            await s.BanAsync(await cu.RequireAsync(ct), id, r.Reason, r.Hours, ct)).RequirePermission(Permissions.PlayersBan);
        a.MapPost("/players/{id:guid}/unban", async (Guid id, AdminService s, CurrentUser cu, CancellationToken ct) =>
        {
            await s.UnbanAsync(await cu.RequireAsync(ct), id, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PlayersBan);
        a.MapGet("/players/{id:guid}/punishments", (Guid id, AdminService s, CancellationToken ct) => s.PunishmentsAsync(id, ct))
            .RequirePermission(Permissions.PunishmentsView);
        a.MapPut("/players/{id:guid}/role", async (Guid id, RoleRequest r, AdminService s, CurrentUser cu, CancellationToken ct) =>
        {
            await s.SetRoleAsync(await cu.RequireAsync(ct), id, r.Role, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.RolesManage);
        a.MapPost("/players/{id:guid}/commands", async (Guid id, CommandRequest r, AdminService s, CurrentUser cu, CancellationToken ct) =>
            new { commandId = await s.IssueCommandAsync(await cu.RequireAsync(ct), id, r.Type, r.Position, r.Enabled, ct) });

        // Vehicles --------------------------------------------------------------
        var v = a.MapGroup("/vehicles").RequirePermission(Permissions.VehiclesManage);
        v.MapGet("/", (VehicleService s, Guid? owner, CancellationToken ct) => s.ListAsync(owner, ct));
        v.MapGet("/{id:guid}", (Guid id, VehicleService s, CancellationToken ct) => s.GetAsync(id, ct));
        v.MapPost("/", async (SpawnVehicleRequest r, VehicleService s, CurrentUser cu, CancellationToken ct) =>
            await s.SpawnAsync(r.Type, r.Position, r.Yaw, r.OwnerAccountId, (await cu.RequireAsync(ct)).Actor, ct));
        v.MapPut("/{id:guid}/owner", async (Guid id, OwnerRequest r, VehicleService s, CurrentUser cu, CancellationToken ct) =>
            await s.SetOwnerAsync(id, r.OwnerAccountId, (await cu.RequireAsync(ct)).Actor, ct));
        v.MapPost("/{id:guid}/repair", async (Guid id, VehicleService s, CurrentUser cu, CancellationToken ct) =>
            await s.AdminRepairAsync(id, (await cu.RequireAsync(ct)).Actor, ct));
        v.MapPost("/{id:guid}/refuel", async (Guid id, RefuelRequest r, VehicleService s, CurrentUser cu, CancellationToken ct) =>
            await s.AdminRefuelAsync(id, r.Liters, (await cu.RequireAsync(ct)).Actor, ct));
        v.MapPost("/{id:guid}/teleport", async (Guid id, PositionRequest r, VehicleService s, CurrentUser cu, CancellationToken ct) =>
            await s.AdminTeleportAsync(id, r.Position, (await cu.RequireAsync(ct)).Actor, ct));
        v.MapDelete("/{id:guid}", async (Guid id, VehicleService s, CurrentUser cu, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, (await cu.RequireAsync(ct)).Actor, ct);
            return Results.NoContent();
        });

        // Bases -------------------------------------------------------------------
        var b = a.MapGroup("/bases").RequirePermission(Permissions.BasesManage);
        b.MapGet("/", async (GameDb db, Guid? owner, CancellationToken ct) =>
        {
            var q = db.Bases.AsNoTracking().AsQueryable();
            if (owner is { } o) q = q.Where(x => x.OwnerAccountId == o);
            return (await q.OrderBy(x => x.CreatedAt).Take(1000).ToListAsync(ct))
                .Select(x => new BaseListItem(x.Id, x.Name, x.OwnerAccountId, x.ClanId, x.Tier, new Vec3(x.PosX, x.PosY, x.PosZ), x.UpkeepPaidUntil, x.ProtectedUntil));
        });
        b.MapGet("/{id:guid}", (Guid id, BaseService s, CancellationToken ct) => s.GetAsync(id, ct));
        b.MapGet("/{id:guid}/raids", (Guid id, int? take, BaseService s, CancellationToken ct) => s.DamageHistoryAsync(id, take ?? 200, ct));
        b.MapPost("/", async (AdminCreateBaseRequest r, BaseService s, CurrentUser cu, CancellationToken ct) =>
            await s.CreateAsync(r.OwnerAccountId, r.ClanId, r.Name, r.Position, r.Tier, (await cu.RequireAsync(ct)).Actor, true, ct));
        b.MapPatch("/{id:guid}", async (Guid id, BaseService.AdminBaseUpdate r, BaseService s, CurrentUser cu, CancellationToken ct) =>
            await s.AdminUpdateAsync(id, r, (await cu.RequireAsync(ct)).Actor, ct));
        b.MapPut("/{id:guid}/members", async (Guid id, AdminMemberRequest r, BaseService s, CurrentUser cu, CancellationToken ct) =>
        {
            var u = await cu.RequireAsync(ct);
            await s.SetMemberAsync(id, u.Account.Id, r.AccountId, r.Permission, u.Actor, true, ct);
            return await s.GetAsync(id, ct);
        });
        b.MapPost("/{id:guid}/repair", async (Guid id, BaseService s, CurrentUser cu, CancellationToken ct) =>
            new { repaired = await s.RepairAllAsync(id, (await cu.RequireAsync(ct)).Actor, ct) });
        b.MapDelete("/{id:guid}", async (Guid id, BaseService s, CurrentUser cu, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, (await cu.RequireAsync(ct)).Actor, ct);
            return Results.NoContent();
        });
        a.MapPut("/structures/{id:guid}/code", async (Guid id, AdminCodeRequest r, BaseService s, CurrentUser cu, CancellationToken ct) =>
        {
            await s.SetCodeAsync(id, null, r.Code, (await cu.RequireAsync(ct)).Actor, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.BasesPassword);
        a.MapPost("/structures/{id:guid}/repair", async (Guid id, BaseService s, CurrentUser cu, CancellationToken ct) =>
            await s.RepairAsync(id, null, 0, true, (await cu.RequireAsync(ct)).Actor, ct)).RequirePermission(Permissions.BasesManage);

        // Configuration -------------------------------------------------------------
        var c = a.MapGroup("/config").RequirePermission(Permissions.ConfigEdit);
        c.MapGet("/settings", (ConfigService s, CancellationToken ct) => s.GetSettingsAsync(ct));
        c.MapPut("/settings", async (GameSettings r, ConfigService s, CurrentUser cu, CancellationToken ct) =>
            await s.UpdateSettingsAsync(r, (await cu.RequireAsync(ct)).Actor, ct));
        c.MapGet("/base-tiers", (ConfigService s, CancellationToken ct) => s.GetBaseTiersAsync(ct));
        c.MapPut("/base-tiers/{level:int}", async (int level, BaseTierConfig r, ConfigService s, CurrentUser cu, CancellationToken ct) =>
        {
            r.Level = level;
            return await s.UpdateBaseTierAsync(r, (await cu.RequireAsync(ct)).Actor, ct);
        });
        c.MapGet("/vehicle-types", (ConfigService s, CancellationToken ct) => s.GetVehicleTypesAsync(ct));
        c.MapPut("/vehicle-types", async (VehicleTypeConfig r, ConfigService s, CurrentUser cu, CancellationToken ct) =>
            await s.UpdateVehicleTypeAsync(r, (await cu.RequireAsync(ct)).Actor, ct));
        c.MapGet("/trader-prices", (ConfigService s, CancellationToken ct) => s.GetPricesAsync(ct));
        c.MapPut("/trader-prices", async (TraderPrice r, ConfigService s, CurrentUser cu, CancellationToken ct) =>
            await s.UpsertPriceAsync(r, (await cu.RequireAsync(ct)).Actor, ct));

        // Roles & logs --------------------------------------------------------------
        a.MapGet("/roles", (ConfigService s, CancellationToken ct) => s.GetRolesAsync(ct)).RequirePermission(Permissions.PlayersView);
        a.MapPut("/roles/{name}", async (string name, PermissionsRequest r, ConfigService s, CurrentUser cu, CancellationToken ct) =>
            await s.SetRolePermissionsAsync(await cu.RequireAsync(ct), name, r.Permissions, ct)).RequirePermission(Permissions.RolesManage);
        a.MapGet("/audit", (AdminService s, Guid? target, string? action, int? take, CancellationToken ct) =>
            s.AuditAsync(target, action, take ?? 100, ct)).RequirePermission(Permissions.LogsView);
        a.MapGet("/anticheat", async (GameDb db, int? take, CancellationToken ct) =>
            await db.AntiCheatEvents.AsNoTracking().OrderByDescending(e => e.Id).Take(Math.Clamp(take ?? 100, 1, 1000)).ToListAsync(ct))
            .RequirePermission(Permissions.LogsView);
    }
}
