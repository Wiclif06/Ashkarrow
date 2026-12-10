using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Ashkarrow.Api.Data;
using Ashkarrow.Api.Domain;
using Ashkarrow.Api.Infrastructure;
using Ashkarrow.Api.Services;

namespace Ashkarrow.Api.Endpoints;

public record ValidateTokenRequest(string Token);
public record ValidateTokenResponse(Guid AccountId, string Username, string Role, bool Banned, string? BanReason);
public record JoinRequest(Vec3? Spawn, string? Model = null, string? Name = null);
public record StorageRequest(Vec3 Position, double MaxWeight, int MaxSlots);
public record AppearanceRequest(string Model);
public record DeathRequest(string OperationId, Guid? KillerCharacterId, string Cause);
public record RespawnRequest(Vec3 Position);
public record AckRequest(string Result);
public record ConsumeRequest(string OperationId, Guid ItemId, int Quantity, Guid? ActorCharacterId);
public record DurabilityRequest(double Durability);
public record AttachRequest(string OperationId, Guid AccessoryItemId, Guid? ActorCharacterId);
public record DetachRequest(string OperationId, Guid? ActorCharacterId, string? Accessory = null);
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
/// <summary><paramref name="Market"/>: "black" (default, the black market) or "legal" (safe-zone merchants, dearer).</summary>
public record BuyRequest(string OperationId, Guid CharacterId, string DefinitionId, int Quantity, string? Market = null);
public record CapacityRequest(double MaxWeight, int MaxSlots);
public record SellRequest(string OperationId, Guid CharacterId, Guid ItemId, int Quantity);
public record TransferRequest(string OperationId, Guid FromAccountId, Guid ToAccountId, long Amount, string Reason);
public record BankRequest(string OperationId, Guid AccountId, long Amount, bool Deposit);
public record RewardRequest(string OperationId, Guid AccountId, long Amount, string Reason);
// In-game staff panel (/painelstaff): the dedicated server forwards the Owner's actions, naming the acting account.
public record StaffGiveRequest(Guid ActorAccountId, string DefinitionId, int Quantity);
public record StaffBanRequest(Guid ActorAccountId, Guid TargetAccountId, string Reason, double? Hours);
public record StaffUnbanRequest(Guid ActorAccountId, string Username);
public record StaffBaseRequest(Guid ActorAccountId, string? Name, Vec3 Position);
public record StaffVehicleRequest(Guid ActorAccountId, string Type, Vec3 Position, double Yaw);
public record StaffBanDto(Guid AccountId, string Username, string Reason, DateTime IssuedAt, DateTime? ExpiresAt);
public record StaffBaseDto(Guid Id, string Name, string? Owner, Vec3 Position, double Radius, int Tier);

/// <summary>Endpoints for the authoritative dedicated server (UE5). Clients never call these directly.</summary>
public static class ServerEndpoints
{
    static string ServerName(ClaimsPrincipal user) => user.Identity?.Name ?? "unknown";

    public static void MapServerEndpoints(this WebApplication app)
    {
        var s = app.MapGroup("/server").RequireAuthorization("GameServer");
        // Development and test builds only: the game server's autotests hand out any item (never mapped in production).
        if (!app.Environment.IsProduction())
            s.MapPost("/dev/give", async (DevGiveRequest r, GameDb db, InventoryService inv, CancellationToken ct) =>
            {
                var c = await db.Characters.FirstOrDefaultAsync(x => x.Id == r.CharacterId, ct) ?? throw GameException.NotFound("Character");
                var items = await inv.CreateItemsAsync(r.DefinitionId, Math.Clamp(r.Quantity, 1, 1000), c.InventoryContainerId, "dev", ct);
                await db.SaveChangesAsync(ct);
                return new { items = items.Select(i => i.Id) };
            });

        // Staff panel -----------------------------------------------------------
        // Every action re-checks in the database that the acting account really is the Owner (the panel is theirs alone).
        static async Task<StaffUser> OwnerAsync(GameDb db, Guid accountId, CancellationToken ct)
        {
            var a = await db.Accounts.FirstOrDefaultAsync(x => x.Id == accountId, ct) ?? throw GameException.NotFound("Account");
            if (a.Role != RoleNames.Owner) throw GameException.Forbidden("owner_only", "Only the owner can use the staff panel.");
            var role = await db.Roles.AsNoTracking().FirstAsync(r => r.Name == a.Role, ct);
            return new StaffUser(a, role, new HashSet<string>());
        }
        s.MapPost("/staff/give", async (StaffGiveRequest r, GameDb db, AdminService adm, CancellationToken ct) =>
        {
            if (r.Quantity is < 1 or > 1000) throw GameException.Invalid("invalid_quantity", "Quantity must be 1-1000.");
            var o = await OwnerAsync(db, r.ActorAccountId, ct);
            return new { items = await adm.GiveItemAsync(o, o.Account.Id, r.DefinitionId, r.Quantity, ct) };
        });
        s.MapPost("/staff/ban", async (StaffBanRequest r, GameDb db, AdminService adm, CancellationToken ct) =>
            await adm.BanAsync(await OwnerAsync(db, r.ActorAccountId, ct), r.TargetAccountId, r.Reason, r.Hours, ct));
        s.MapPost("/staff/unban", async (StaffUnbanRequest r, GameDb db, AdminService adm, CancellationToken ct) =>
        {
            var o = await OwnerAsync(db, r.ActorAccountId, ct);
            var name = r.Username.Trim().ToLowerInvariant();
            var t = await db.Accounts.FirstOrDefaultAsync(a => a.Username.ToLower() == name, ct) ?? throw GameException.NotFound("Player");
            await adm.UnbanAsync(o, t.Id, ct);
            return Results.NoContent();
        });
        s.MapGet("/staff/bans", async (GameDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            return await (from b in db.Bans.AsNoTracking()
                          join a in db.Accounts.AsNoTracking() on b.AccountId equals a.Id
                          where b.RevokedAt == null && (b.ExpiresAt == null || b.ExpiresAt > now)
                          orderby b.IssuedAt descending
                          select new StaffBanDto(a.Id, a.Username, b.Reason, b.IssuedAt, b.ExpiresAt)).Take(200).ToListAsync(ct);
        });
        s.MapGet("/staff/bases", async (GameDb db, CancellationToken ct) =>
            await (from b in db.Bases.AsNoTracking()
                   join a in db.Accounts.AsNoTracking() on b.OwnerAccountId equals a.Id into owners
                   from a in owners.DefaultIfEmpty()
                   select new StaffBaseDto(b.Id, b.Name, a == null ? null : a.Username, new Vec3(b.PosX, b.PosY, b.PosZ), b.Radius, b.Tier)).Take(2000).ToListAsync(ct));
        s.MapPost("/staff/bases", async (StaffBaseRequest r, GameDb db, BaseService bs, CancellationToken ct) =>
        {
            var o = await OwnerAsync(db, r.ActorAccountId, ct);
            return await bs.CreateAsync(o.Account.Id, null, r.Name ?? "Base", r.Position, 1, o.Actor, true, ct);
        });
        s.MapDelete("/staff/bases/{id:guid}", async (Guid id, Guid actorAccountId, GameDb db, BaseService bs, CancellationToken ct) =>
        {
            var o = await OwnerAsync(db, actorAccountId, ct);
            await bs.DeleteAsync(id, o.Actor, ct);
            return Results.NoContent();
        });
        s.MapPost("/staff/vehicles", async (StaffVehicleRequest r, GameDb db, VehicleService vs, CancellationToken ct) =>
        {
            var o = await OwnerAsync(db, r.ActorAccountId, ct);
            if (!Enum.TryParse<VehicleType>(r.Type, true, out var type)) throw GameException.Invalid("invalid_type", "Unknown vehicle type.");
            return await vs.SpawnAsync(type, r.Position, r.Yaw, null, o.Actor, ct);
        });

        // Sessions -------------------------------------------------------------
        s.MapPost("/auth/validate", async (ValidateTokenRequest r, TokenService tokens, GameDb db, BanService bans, CancellationToken ct) =>
        {
            var id = await tokens.ValidateAndGetAccountIdAsync(r.Token) ?? throw new GameException(401, "invalid_token", "Invalid or expired token.");
            var a = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw GameException.NotFound("Account");
            var ban = await bans.ActiveBanAsync(id, ct);
            return new ValidateTokenResponse(a.Id, a.Username, a.Role, ban is not null, ban?.Reason);
        });
        s.MapPost("/players/{accountId:guid}/join", (Guid accountId, JoinRequest r, CharacterService cs, ClaimsPrincipal u, CancellationToken ct) =>
            cs.JoinAsync(accountId, ServerName(u), r.Spawn, ct, r.Model, r.Name));
        // The game server (re)started: nobody is connected to it any more. Clears players left marked online by a crash.
        s.MapPost("/players/reset-online", async (GameDb db, CancellationToken ct) =>
            Results.Ok(new { cleared = await db.Accounts.Where(x => x.IsOnline).ExecuteUpdateAsync(x => x.SetProperty(a => a.IsOnline, false), ct) }));
        s.MapPost("/players/{accountId:guid}/leave", async (Guid accountId, CharacterService cs, ClaimsPrincipal u, CancellationToken ct) =>
        {
            await cs.LeaveAsync(accountId, ServerName(u), ct);
            return Results.NoContent();
        });
        s.MapPut("/characters/{id:guid}/capacity", (Guid id, CapacityRequest r, CharacterService cs, CancellationToken ct) => cs.SetCapacityAsync(id, r.MaxWeight, r.MaxSlots, ct));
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
        // A placed storage chest: an empty container at a spot in the world (the game server keeps where and who may open it).
        s.MapPost("/containers/storage", async (StorageRequest r, GameDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var c = new Container
            {
                Kind = ContainerKind.Storage, MaxWeight = Math.Clamp(r.MaxWeight, 10, 500), MaxSlots = Math.Clamp(r.MaxSlots, 5, 100),
                PosX = r.Position.X, PosY = r.Position.Y, PosZ = r.Position.Z, CreatedAt = clock.GetUtcNow().UtcDateTime,
            };
            db.Containers.Add(c);
            await db.SaveChangesAsync(ct);
            return new { id = c.Id };
        });
        s.MapPost("/items/move", (MoveItemRequest r, InventoryService inv, CancellationToken ct) => inv.MoveAsync(r, ct));
        s.MapPost("/items/{id:guid}/drop", (Guid id, DropItemRequest r, InventoryService inv, CancellationToken ct) => inv.DropAsync(id, r, ct));
        s.MapPost("/loot/pile", (SpawnPileRequest r, InventoryService inv, CancellationToken ct) => inv.SpawnPileAsync(r, ct));
        s.MapPost("/items/consume", (ConsumeRequest r, InventoryService inv, CancellationToken ct) => inv.ConsumeAsync(r.OperationId, r.ItemId, r.Quantity, r.ActorCharacterId, ct));
        s.MapPost("/items/{id:guid}/attach", (Guid id, AttachRequest r, InventoryService inv, CancellationToken ct) => inv.AttachAsync(r.OperationId, id, r.AccessoryItemId, r.ActorCharacterId, ct));
        s.MapPost("/items/{id:guid}/detach", (Guid id, DetachRequest r, InventoryService inv, CancellationToken ct) => inv.DetachAsync(r.OperationId, id, r.ActorCharacterId, ct, r.Accessory));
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
        s.MapPost("/economy/buy", (BuyRequest r, EconomyService e, CancellationToken ct) => e.BuyAsync(r.OperationId, r.CharacterId, r.DefinitionId, r.Quantity, ct, r.Market));
        s.MapPost("/economy/sell", (SellRequest r, EconomyService e, CancellationToken ct) => e.SellAsync(r.OperationId, r.CharacterId, r.ItemId, r.Quantity, ct));
        s.MapPost("/economy/transfer", (TransferRequest r, EconomyService e, CancellationToken ct) => e.TransferAsync(r.OperationId, r.FromAccountId, r.ToAccountId, r.Amount, r.Reason, ct));
        s.MapPost("/economy/bank", (BankRequest r, EconomyService e, CancellationToken ct) => e.BankAsync(r.OperationId, r.AccountId, r.Amount, r.Deposit, ct));
        s.MapPost("/economy/reward", (RewardRequest r, EconomyService e, CancellationToken ct) => e.RewardAsync(r.OperationId, r.AccountId, r.Amount, r.Reason, ct));
        s.MapGet("/economy/balance/{accountId:guid}", (Guid accountId, EconomyService e, CancellationToken ct) => e.BalanceAsync(accountId, ct));
    }
}

public record DamageBody(string OperationId, Guid? AttackerCharacterId, string Source, double Amount);

public sealed record DevGiveRequest(Guid CharacterId, string DefinitionId, int Quantity = 1);
