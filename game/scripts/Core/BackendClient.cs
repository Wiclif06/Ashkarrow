using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace Ashkarrow.Core;

public class BackendException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

public record Vec3(double X, double Y, double Z);
public record AuthResult(string Token, Guid AccountId, string Username, string Role);
public record ValidateResult(Guid AccountId, string Username, string Role, bool Banned, string? BanReason);
public record CharacterDto(Guid Id, Guid AccountId, string Name, bool Alive, double Health, double Hunger, double Thirst,
    double Energy, double Stamina, double BodyTemperature, double BleedingRate, double Infection, string Fractures,
    Vec3 Position, double Yaw, Guid InventoryContainerId, int Kills, int Deaths, string? Model = null);
public record JoinResult(CharacterDto Character, bool Created, bool NewPlayerProtected, List<AdminCommandDto> PendingCommands);
public record AdminCommandDto(Guid Id, Guid TargetAccountId, string Type, string PayloadJson, DateTime IssuedAt);
public record ItemDto(Guid Id, string DefinitionId, string Name, string Category, string Rarity, int Quantity, double Durability,
    double Weight, int? Slot, string? Metadata, int Version);
public record ContainerDto(Guid Id, string Kind, Guid? OwnerRefId, double MaxWeight, int MaxSlots, double CurrentWeight, Vec3 Position,
    DateTime? ExpiresAt, List<ItemDto> Items);
public record MoveResult(Guid MovedItemId, Guid? RemainderItemId, int MovedQuantity, Guid FromContainerId, Guid ToContainerId);
public record TraderPriceDto(string ItemDefinitionId, int BuyPrice, int SellPrice, bool Enabled);
public record BalanceDto(Guid AccountId, long Wallet, long Bank);
public record TradeResult(long Wallet, long Price, List<Guid> ItemIds);
public record ItemDefinitionDto(string Id, string Name, string Category = "", string Rarity = "Common");
public record ConsumeResult(Guid ItemId, int ConsumedQuantity, int RemainingQuantity, string DefinitionId);
public record DeathResult(Guid CharacterId, Guid CorpseContainerId, int ItemsDropped, Vec3 Position);
public record StaffBanDto(Guid AccountId, string Username, string Reason, DateTime IssuedAt, DateTime? ExpiresAt);
public record StaffBaseDto(Guid Id, string Name, string? Owner, Vec3 Position, double Radius, int Tier);
public record SpawnedLoot(Guid SpawnPointId, Guid ItemId, string DefinitionId, int Quantity);
public record DropResult(Guid ContainerId, Guid ItemId, Vec3 Position, DateTime ExpiresAt);
public record SpawnPointDto(Guid Id, Guid ContainerId, string Region, int DangerTier, Vec3 Position, bool HasItems, string? ItemId = null, string? ItemName = null);
public record StateSaveResult(bool Accepted, bool PositionRejected, Vec3 Position, string? Reason);
public record ServerSettings(string ServerName, int MaxPlayers, string Perspective, string Weather, double WorldTimeScale,
    double? FixedWorldHour, double LootMultiplier, double PvpDamageMultiplier, double PveDamageMultiplier, double InfectedDensity);

/// <summary>HTTP client for the Ashkarrow backend. Clients use the auth endpoints; the game server also sends its X-Server-Key.</summary>
public class BackendClient
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    readonly HttpClient _http;

    public BackendClient(string baseUrl, string? serverKey = null)
    {
        _http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(10) };
        if (!string.IsNullOrEmpty(serverKey)) _http.DefaultRequestHeaders.Add("X-Server-Key", serverKey);
    }

    public static string NewOp() => "op-" + Guid.NewGuid().ToString("N");

    async Task<T> Send<T>(HttpMethod method, string path, object? body = null)
    {
        using var req = new HttpRequestMessage(method, path.TrimStart('/'));
        if (body is not null) req.Content = JsonContent.Create(body, options: Json);
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new BackendException(0, "unreachable", "Backend indisponível: " + ex.Message);
        }
        using (res)
        {
            if (!res.IsSuccessStatusCode)
            {
                string code = "error", message = $"HTTP {(int)res.StatusCode}";
                try
                {
                    var err = await res.Content.ReadFromJsonAsync<JsonElement>();
                    code = err.GetProperty("error").GetString() ?? code;
                    message = err.GetProperty("message").GetString() ?? message;
                }
                catch (Exception) { /* empty body */ }
                throw new BackendException((int)res.StatusCode, code, message);
            }
            if (typeof(T) == typeof(bool)) return (T)(object)true;
            return (await res.Content.ReadFromJsonAsync<T>(Json))!;
        }
    }

    // Player -----------------------------------------------------------------
    public Task<AuthResult> Login(string user, string pass) => Send<AuthResult>(HttpMethod.Post, "/auth/login", new { username = user, password = pass });
    public Task<AuthResult> Register(string user, string pass) => Send<AuthResult>(HttpMethod.Post, "/auth/register", new { username = user, password = pass });

    // Game server ---------------------------------------------------------------
    public Task<ValidateResult> Validate(string token) => Send<ValidateResult>(HttpMethod.Post, "/server/auth/validate", new { token });
    public Task<JoinResult> Join(Guid accountId, Vec3? spawn, string? model = null, string? name = null) => Send<JoinResult>(HttpMethod.Post, $"/server/players/{accountId}/join", new { spawn, model, name });
    public Task<bool> Leave(Guid accountId) => Send<bool>(HttpMethod.Post, $"/server/players/{accountId}/leave");
    public Task<ServerSettings> Settings() => Send<ServerSettings>(HttpMethod.Get, "/server/settings");
    public Task<StateSaveResult> SaveState(Guid characterId, object state) => Send<StateSaveResult>(HttpMethod.Put, $"/server/characters/{characterId}/state", state);
    public Task<DeathResult> Die(string op, Guid characterId, Guid? killer, string cause) =>
        Send<DeathResult>(HttpMethod.Post, $"/server/characters/{characterId}/death", new { operationId = op, killerCharacterId = killer, cause });
    public Task<CharacterDto> Respawn(Guid characterId, Vec3 pos) => Send<CharacterDto>(HttpMethod.Post, $"/server/characters/{characterId}/respawn", new { position = pos });
    public Task<ContainerDto> Container(Guid id) => Send<ContainerDto>(HttpMethod.Get, $"/server/containers/{id}");
    public record StorageCreated(Guid Id);
    /// <summary>A new empty storage container (a placed chest) at a spot in the world.</summary>
    public Task<StorageCreated> CreateStorage(Vec3 pos, double maxWeight, int maxSlots) => Send<StorageCreated>(HttpMethod.Post, "/server/containers/storage", new { position = pos, maxWeight, maxSlots });
    public Task<MoveResult> Move(string op, Guid itemId, Guid to, Guid? actor, int? qty = null) =>
        Send<MoveResult>(HttpMethod.Post, "/server/items/move", new { operationId = op, itemId, toContainerId = to, quantity = qty, actorCharacterId = actor });
    public Task<DropResult> SpawnPile(string op, List<string> defs, Vec3 pos, int minutes) =>
        Send<DropResult>(HttpMethod.Post, "/server/loot/pile", new { operationId = op, definitionIds = defs, position = pos, minutes });
    public Task<DropResult> Drop(string op, Guid itemId, Vec3 pos, Guid? actor) =>
        Send<DropResult>(HttpMethod.Post, $"/server/items/{itemId}/drop", new { operationId = op, position = pos, actorCharacterId = actor });
    public Task<ConsumeResult> Consume(string op, Guid itemId, int qty, Guid? actor) =>
        Send<ConsumeResult>(HttpMethod.Post, "/server/items/consume", new { operationId = op, itemId, quantity = qty, actorCharacterId = actor });
    public Task<BalanceDto> Reward(string op, Guid accountId, long amount, string reason) =>
        Send<BalanceDto>(HttpMethod.Post, "/server/economy/reward", new { operationId = op, accountId, amount, reason });
    public Task<ItemDto> Attach(string op, Guid weaponId, Guid accessoryId, Guid? actor) =>
        Send<ItemDto>(HttpMethod.Post, $"/server/items/{weaponId}/attach", new { operationId = op, accessoryItemId = accessoryId, actorCharacterId = actor });
    public Task<ItemDto> Detach(string op, Guid weaponId, Guid? actor, string? accessory = null) =>
        Send<ItemDto>(HttpMethod.Post, $"/server/items/{weaponId}/detach", new { operationId = op, actorCharacterId = actor, accessory });
    public Task<List<TraderPriceDto>> TraderPrices() => Send<List<TraderPriceDto>>(HttpMethod.Get, "/server/trader-prices");
    public Task<List<ItemDefinitionDto>> ItemDefinitions() => Send<List<ItemDefinitionDto>>(HttpMethod.Get, "/server/items/definitions");
    public Task<BalanceDto> Balance(Guid accountId) => Send<BalanceDto>(HttpMethod.Get, $"/server/economy/balance/{accountId}");
    public Task<TradeResult> Buy(string op, Guid characterId, string definitionId, int qty, string? market = null) =>
        Send<TradeResult>(HttpMethod.Post, "/server/economy/buy", new { operationId = op, characterId, definitionId, quantity = qty, market });
    public Task<bool> SetCapacity(Guid characterId, double maxWeight, int maxSlots) =>
        Send<bool>(HttpMethod.Put, $"/server/characters/{characterId}/capacity", new { maxWeight, maxSlots });
    public Task<TradeResult> Sell(string op, Guid characterId, Guid itemId, int qty) =>
        Send<TradeResult>(HttpMethod.Post, "/server/economy/sell", new { operationId = op, characterId, itemId, quantity = qty });
    public Task<bool> UpsertSpawnPoints(object points) => Send<bool>(HttpMethod.Post, "/server/loot/spawn-points", points);
    public Task<List<SpawnPointDto>> SpawnPoints() => Send<List<SpawnPointDto>>(HttpMethod.Get, "/server/loot/spawn-points");
    public Task<bool> ResetOnline() => Send<bool>(HttpMethod.Post, "/server/players/reset-online");
    public Task<List<SpawnedLoot>> LootTick(int max) => Send<List<SpawnedLoot>>(HttpMethod.Post, "/server/loot/tick", new { maxPoints = max });
    public Task<List<AdminCommandDto>> PendingCommands() => Send<List<AdminCommandDto>>(HttpMethod.Get, "/server/commands/pending");
    public Task<bool> AckCommand(Guid id, string result) => Send<bool>(HttpMethod.Post, $"/server/commands/{id}/ack", new { result });

    // Staff panel (Owner only; the backend re-checks the role) ------------------------
    /// <summary>Development backends only: put any item in a character's inventory (autotests).</summary>
    public Task<bool> DevGive(Guid characterId, string def, int qty = 1) => Send<bool>(HttpMethod.Post, "/server/dev/give", new { characterId, definitionId = def, quantity = qty });
    public Task<bool> StaffGive(Guid actor, string def, int qty) => Send<bool>(HttpMethod.Post, "/server/staff/give", new { actorAccountId = actor, definitionId = def, quantity = qty });
    public Task<bool> StaffBan(Guid actor, Guid target, string reason, double? hours) =>
        Send<bool>(HttpMethod.Post, "/server/staff/ban", new { actorAccountId = actor, targetAccountId = target, reason, hours });
    public Task<bool> StaffUnban(Guid actor, string username) => Send<bool>(HttpMethod.Post, "/server/staff/unban", new { actorAccountId = actor, username });
    public Task<List<StaffBanDto>> StaffBans() => Send<List<StaffBanDto>>(HttpMethod.Get, "/server/staff/bans");
    public Task<List<StaffBaseDto>> StaffBases() => Send<List<StaffBaseDto>>(HttpMethod.Get, "/server/staff/bases");
    public Task<bool> StaffClaimBase(Guid actor, string name, Vec3 pos) => Send<bool>(HttpMethod.Post, "/server/staff/bases", new { actorAccountId = actor, name, position = pos });
    public Task<bool> StaffDeleteBase(Guid actor, Guid id) => Send<bool>(HttpMethod.Delete, $"/server/staff/bases/{id}?actorAccountId={actor}");
    public Task<bool> StaffVehicle(Guid actor, string type, Vec3 pos, double yaw) =>
        Send<bool>(HttpMethod.Post, "/server/staff/vehicles", new { actorAccountId = actor, type, position = pos, yaw });
}
