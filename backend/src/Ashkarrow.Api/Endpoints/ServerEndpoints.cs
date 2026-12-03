using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Infrastructure;
using Ashkarrow.Api.Services;

namespace Ashkarrow.Api.Endpoints;

public record ValidateTokenRequest(string Token);
public record ValidateTokenResponse(Guid AccountId, string Username, string Role, bool Banned, string? BanReason);
public record JoinRequest(Vec3? Spawn, string? Model = null);
public record AppearanceRequest(string Model);
public record DeathRequest(string OperationId, Guid? KillerCharacterId, string Cause);
public record RespawnRequest(Vec3 Position);
public record AckRequest(string Result);
public record ConsumeRequest(string OperationId, Guid ItemId, int Quantity, Guid? ActorCharacterId);
public record DurabilityRequest(double Durability);
public record LootTickRequest(int MaxPoints = 500);
public record CreateBaseRequest(Guid OwnerAccountId, string Name, Vec3 Position);
public record AddStructureRequest(Guid ActorAccountId, StructureKind Kind, Vec3 Position, double Yaw);
public record SetMemberRequest(Guid ActorAccountId, Guid MemberAccountId, BasePermission? Permission);
public record ActorRequest(Guid ActorAccountId);
public record UpkeepRequest(double Hours);
public record RepairRequest(Guid ActorAccountId, double Amount);
public record SetCodeRequest(Guid ActorAccountId, string Code);
public record CheckCodeRequest(Guid AccountId, string? Code);
public record LockRequest(Guid CharacterId, bool Locked);
public record BuyRequest(string OperationId, Guid CharacterId, string DefinitionId, int Quantity);
public record SellRequest(string OperationId, Guid CharacterId, Guid ItemId, int Quantity);
public record TransferRequest(string OperationId, Guid FromAccountId, Guid ToAccountId, long Amount, string Reason);
public record BankRequest(string OperationId, Guid AccountId, long Amount, bool Deposit);
public record RewardRequest(string OperationId, Guid AccountId, long Amount, string Reason);

/// <summary>Endpoints for the authoritative dedicated server (UE5). Clients never call these directly.</summary>
public static class ServerEndpoints
{
    static string ServerName(ClaimsPrincipal user) => user.Identity?.Name ?? "unknown";

    public static void MapServerEndpoints(this WebApplication app)
    {
        var s = app.MapGroup("/server").RequireAuthorization("GameServer");

        // Sessions -------------------------------------------------------------
        s.MapPost("/auth/validate", async (ValidateTokenRequest r, TokenService tokens, GameDb db, BanService bans, CancellationToken ct) =>
        {
            var id = await tokens.ValidateAndGetAccountIdAsync(r.Token) ?? throw new GameException(401, "invalid_token", "Invalid or expired token.");
            var a = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw GameException.NotFound("Account");
            var ban = await bans.ActiveBanAsync(id, ct);
            return new ValidateTokenResponse(a.Id, a.Username, a.Role, ban is not null, ban?.Reason);
        });
        s.MapPost("/players/{accountId:guid}/join", (Guid accountId, JoinRequest r, CharacterService cs, ClaimsPrincipal u, CancellationToken ct) =>
            cs.JoinAsync(accountId, ServerName(u), r.Spawn, ct, r.Model));
        s.MapPost("/players/{accountId:guid}/leave", async (Guid accountId, CharacterService cs, ClaimsPrincipal u, CancellationToken ct) =>
        {
            await cs.LeaveAsync(accountId, ServerName(u), ct);
            return Results.NoContent();
        });
        s.MapPut("/characters/{id:guid}/state", (Guid id, CharacterStateUpdate r, CharacterService cs, CancellationToken ct) => cs.SaveStateAsync(id, r, ct));
        s.MapPost("/characters/{id:guid}/death", (Guid id, DeathRequest r, CharacterService cs, ClaimsPrincipal u, CancellationToken ct) =>
            cs.DieAsync(r.OperationId, id, r.KillerCharacterId, r.Cause, ServerName(u), ct));
        s.MapPost("/characters/{id:guid}/respawn", (Guid id, RespawnRequest r, CharacterService cs, CancellationToken ct) => cs.RespawnAsync(id, r.Position, ct));
        s.MapGet("/commands/pending", (CharacterService cs, CancellationToken ct) => cs.PendingCommandsAsync(null, ct));
        s.MapPost("/commands/{id:guid}/ack", async (Guid id, AckRequest r, CharacterService cs, ClaimsPrincipal u, CancellationToken ct) =>
        {
            await cs.AckCommandAsync(id, r.Result, ServerName(u), ct);
            return Results.NoContent();
        });

        // Static data / config ---------------------------------------------------
        s.MapGet("/settings", (ConfigService c, CancellationToken ct) => c.GetSettingsAsync(ct));
        s.MapGet("/items/definitions", async (GameDb db, CancellationToken ct) => await db.ItemDefinitions.AsNoTracking().ToListAsync(ct));
        s.MapGet("/base-tiers", (ConfigService c, CancellationToken ct) => c.GetBaseTiersAsync(ct));
        s.MapGet("/vehicle-types", (ConfigService c, CancellationToken ct) => c.GetVehicleTypesAsync(ct));
        s.MapGet("/trader-prices", (ConfigService c, CancellationToken ct) => c.GetPricesAsync(ct));

        // Inventory & loot -------------------------------------------------------
        s.MapGet("/containers/{id:guid}", (Guid id, InventoryService inv, CancellationToken ct) => inv.GetContainerAsync(id, ct));
        s.MapPost("/items/move", (MoveItemRequest r, InventoryService inv, CancellationToken ct) => inv.MoveAsync(r, ct));
        s.MapPost("/items/{id:guid}/drop", (Guid id, DropItemRequest r, InventoryService inv, CancellationToken ct) => inv.DropAsync(id, r, ct));
        s.MapPost("/items/consume", (ConsumeRequest r, InventoryService inv, CancellationToken ct) => inv.ConsumeAsync(r.OperationId, r.ItemId, r.Quantity, r.ActorCharacterId, ct));
        s.MapPut("/items/{id:guid}/durability", (Guid id, DurabilityRequest r, InventoryService inv, CancellationToken ct) => inv.SetDurabilityAsync(id, r.Durability, ct));
        s.MapPost("/loot/spawn-points", async (List<InventoryService.SpawnPointInput> points, InventoryService inv, CancellationToken ct) =>
            new { upserted = await inv.UpsertSpawnPointsAsync(points, ct) });
        s.MapGet("/loot/spawn-points", (InventoryService inv, CancellationToken ct) => inv.ListSpawnPointsAsync(ct));
        s.MapPost("/loot/tick", (LootTickRequest r, InventoryService inv, CancellationToken ct) => inv.SpawnTickAsync(r.MaxPoints, ct));

        // Bases & raids ------------------------------------------------------------
        s.MapPost("/bases", (CreateBaseRequest r, BaseService b, ClaimsPrincipal u, CancellationToken ct) =>
            b.CreateAsync(r.OwnerAccountId, null, r.Name, r.Position, 1, Actor.GameServer(ServerName(u)), false, ct));
        s.MapGet("/bases/{id:guid}", (Guid id, BaseService b, CancellationToken ct) => b.GetAsync(id, ct));
        s.MapPost("/bases/{id:guid}/structures", (Guid id, AddStructureRequest r, BaseService b, ClaimsPrincipal u, CancellationToken ct) =>
            b.AddStructureAsync(id, r.ActorAccountId, r.Kind, r.Position, r.Yaw, ServerName(u), ct));
        s.MapPut("/bases/{id:guid}/members", async (Guid id, SetMemberRequest r, BaseService b, ClaimsPrincipal u, CancellationToken ct) =>
        {
            await b.SetMemberAsync(id, r.ActorAccountId, r.MemberAccountId, r.Permission, Actor.GameServer(ServerName(u)), false, ct);
            return await b.GetAsync(id, ct);
        });
        s.MapPost("/bases/{id:guid}/upgrade", (Guid id, ActorRequest r, BaseService b, ClaimsPrincipal u, CancellationToken ct) =>
            b.UpgradeAsync(id, r.ActorAccountId, null, Actor.GameServer(ServerName(u)), ct));
        s.MapPost("/bases/{id:guid}/upkeep", (Guid id, UpkeepRequest r, BaseService b, ClaimsPrincipal u, CancellationToken ct) =>
            b.PayUpkeepAsync(id, r.Hours, Actor.GameServer(ServerName(u)), ct));
        s.MapGet("/bases/{id:guid}/damage", (Guid id, int? take, BaseService b, CancellationToken ct) => b.DamageHistoryAsync(id, take ?? 100, ct));
        s.MapPost("/structures/{id:guid}/damage", (Guid id, DamageBody r, BaseService b, ClaimsPrincipal u, CancellationToken ct) =>
            b.ApplyDamageAsync(new BaseService.DamageRequest(r.OperationId, id, r.AttackerCharacterId, r.Source, r.Amount), ServerName(u), ct));
        s.MapPost("/structures/{id:guid}/repair", (Guid id, RepairRequest r, BaseService b, ClaimsPrincipal u, CancellationToken ct) =>
            b.RepairAsync(id, r.ActorAccountId, r.Amount, false, Actor.GameServer(ServerName(u)), ct));
        s.MapPut("/structures/{id:guid}/code", async (Guid id, SetCodeRequest r, BaseService b, ClaimsPrincipal u, CancellationToken ct) =>
        {
            await b.SetCodeAsync(id, r.ActorAccountId, r.Code, Actor.GameServer(ServerName(u)), ct);
            return Results.NoContent();
        });
        s.MapPost("/structures/{id:guid}/code/check", (Guid id, CheckCodeRequest r, BaseService b, CancellationToken ct) => b.CheckCodeAsync(id, r.AccountId, r.Code, ct));

        // Vehicles -----------------------------------------------------------------
        s.MapGet("/vehicles", (VehicleService v, CancellationToken ct) => v.ListAsync(null, ct));
        s.MapPut("/vehicles/{id:guid}/state", (Guid id, VehicleStateUpdate r, VehicleService v, CancellationToken ct) => v.SaveStateAsync(id, r, ct));
        s.MapPost("/vehicles/{id:guid}/lock", (Guid id, LockRequest r, VehicleService v, CancellationToken ct) => v.SetLockedAsync(id, r.CharacterId, r.Locked, ct));
        s.MapPost("/vehicles/{id:guid}/refuel", (Guid id, VehicleService.UseItemOnVehicle r, VehicleService v, CancellationToken ct) => v.RefuelWithItemAsync(id, r, ct));
        s.MapPost("/vehicles/{id:guid}/repair", (Guid id, VehicleService.UseItemOnVehicle r, VehicleService v, CancellationToken ct) => v.RepairPartAsync(id, r, ct));

        // Economy ------------------------------------------------------------------
        s.MapPost("/economy/buy", (BuyRequest r, EconomyService e, CancellationToken ct) => e.BuyAsync(r.OperationId, r.CharacterId, r.DefinitionId, r.Quantity, ct));
        s.MapPost("/economy/sell", (SellRequest r, EconomyService e, CancellationToken ct) => e.SellAsync(r.OperationId, r.CharacterId, r.ItemId, r.Quantity, ct));
        s.MapPost("/economy/transfer", (TransferRequest r, EconomyService e, CancellationToken ct) => e.TransferAsync(r.OperationId, r.FromAccountId, r.ToAccountId, r.Amount, r.Reason, ct));
        s.MapPost("/economy/bank", (BankRequest r, EconomyService e, CancellationToken ct) => e.BankAsync(r.OperationId, r.AccountId, r.Amount, r.Deposit, ct));
        s.MapPost("/economy/reward", (RewardRequest r, EconomyService e, CancellationToken ct) => e.RewardAsync(r.OperationId, r.AccountId, r.Amount, r.Reason, ct));
        s.MapGet("/economy/balance/{accountId:guid}", (Guid accountId, EconomyService e, CancellationToken ct) => e.BalanceAsync(accountId, ct));
    }
}

public record DamageBody(string OperationId, Guid? AttackerCharacterId, string Source, double Amount);
