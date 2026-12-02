using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Ashkarrow.Ai;
using Ashkarrow.Core;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.Net;

public class ServerPlayer
{
    public int Peer;
    public Guid AccountId, CharacterId, Inventory;
    public string Name = "";
    public Vector3 Pos;
    public float Yaw, Pitch;
    public bool Sprint, Crouch;
    public double Health = 100, Hunger = 100, Thirst = 100, Energy = 100, Stamina = 100, Temp = 36.6, Bleeding, Infection;
    public bool LegFracture, ArmFracture;
    public bool Alive = true, Invincible, Invisible;
    public List<ItemDto> Items = [];
    public double InvWeight, InvMaxWeight = 35;
    public Guid? Equipped;
    public readonly Dictionary<Guid, int> Mags = new();
    public double NextFire, ReloadUntil;
    public int PendingMag = -1;
    public bool Busy;
    public double NextSave;
    public double LastMoveAt;
    public double TeleportGraceUntil;
    public Guid? OpenContainer;
    public StaticBody3D Hitbox = null!;

    public string Fractures => (LegFracture, ArmFracture) switch
    {
        (true, true) => "LeftArm, LeftLeg", (true, false) => "LeftLeg", (false, true) => "LeftArm", _ => "None",
    };

    public ItemDto? EquippedItem => Equipped is { } id ? Items.FirstOrDefault(i => i.Id == id) : null;
    public WeaponDef Weapon => EquippedItem is { } it && ItemRules.Weapons.TryGetValue(it.DefinitionId, out var w) ? w : ItemRules.Fists;
}

/// <summary>Authoritative game simulation. Runs on the dedicated server or on the host of a local match.</summary>
public partial class ServerGame : Node3D
{
    public const uint HitboxLayer = 4;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    readonly GameNet _net;
    readonly BackendClient _api;
    readonly WorldGen _world;
    readonly Dictionary<int, ServerPlayer> _players = new();
    readonly Dictionary<int, Zombie> _zombies = new();
    readonly Dictionary<Guid, (Vector3 Pos, bool Has, int Tier)> _loot = new();     // containerId → state
    readonly Dictionary<Guid, (Vector3 Pos, string Name, double Expires)> _corpses = new();
    readonly RandomNumberGenerator _rng = new();
    ServerSettings _settings = new("Ashkarrow", 100, "FirstAndThird", "Dynamic", 6, null, 1, 1, 1, 1);
    float _hour = 9f;
    double _now, _nextSnapshot, _nextSurvival, _nextClock, _nextLootPoll, _nextCommands, _nextSettings, _nextZombieRespawn;
    int _nextZombieId = 1;
    bool _ready;

    public IReadOnlyDictionary<int, ServerPlayer> Players => _players;

    public ServerGame(GameNet net, BackendClient api, WorldGen world)
    {
        _net = net;
        _api = api;
        _world = world;
        Name = "ServerGame";
    }

    public override async void _Ready()
    {
        _net.Multiplayer.PeerDisconnected += OnPeerDisconnected;
        try
        {
            _settings = await _api.Settings();
            _hour = (float)(_settings.FixedWorldHour ?? 9);
            await _api.UpsertSpawnPoints(_world.LootPoints.Select(p => new
            {
                id = p.Id, region = p.Region, dangerTier = p.Tier, categories = p.Categories,
                position = new { x = p.Position.X, y = p.Position.Y, z = p.Position.Z },
            }).ToList());
            await _api.LootTick(5000);
            await RefreshLoot(broadcast: false);
            GD.Print($"[server] backend ok: {_loot.Count} loot containers, settings '{_settings.ServerName}'");
        }
        catch (BackendException e)
        {
            GD.PushError($"[server] backend error at startup: {e.Message}");
        }
        SpawnInitialZombies();
        _ready = true;
    }

    // ------------------------------------------------------------------ sessions

    public async void OnHello(int peer, string token)
    {
        if (_players.ContainsKey(peer)) return;
        // Wait until loot and settings are loaded so the newcomer receives the full world state.
        for (var i = 0; i < 300 && !_ready; i++) await ToSignal(GetTree().CreateTimer(0.1), SceneTreeTimer.SignalName.Timeout);
        try
        {
            var who = await _api.Validate(token);
            if (who.Banned) { Reject(peer, "Conta banida: " + who.BanReason); return; }
            if (_players.Values.Any(p => p.AccountId == who.AccountId)) { Reject(peer, "Esta conta já está conectada."); return; }
            var spawn = _world.PlayerSpawns[_rng.RandiRange(0, _world.PlayerSpawns.Count - 1)];
            var join = await _api.Join(who.AccountId, new Vec3(spawn.X, spawn.Y, spawn.Z));
            if (!_net.Multiplayer.GetPeers().Contains(peer) && peer != _net.Multiplayer.GetUniqueId()) return; // left meanwhile
            var c = join.Character;
            var p = new ServerPlayer
            {
                Peer = peer, AccountId = who.AccountId, CharacterId = c.Id, Inventory = c.InventoryContainerId, Name = who.Username,
                Pos = new Vector3((float)c.Position.X, (float)c.Position.Y, (float)c.Position.Z), Yaw = (float)c.Yaw,
                Health = c.Health, Hunger = c.Hunger, Thirst = c.Thirst, Energy = c.Energy, Stamina = c.Stamina, Temp = c.BodyTemperature,
                Bleeding = c.BleedingRate, Infection = c.Infection, Alive = c.Alive,
                LegFracture = c.Fractures.Contains("Leg"), ArmFracture = c.Fractures.Contains("Arm"),
                TeleportGraceUntil = _now + 10, NextSave = _now + 20, LastMoveAt = _now,
            };
            var ground = _world.Height(p.Pos.X, p.Pos.Z);
            if (p.Pos.Y < ground - 1 || p.Pos == Vector3.Zero) p.Pos = spawn;
            p.Hitbox = new StaticBody3D { CollisionLayer = HitboxLayer, CollisionMask = 0, Name = $"Hitbox_{peer}" };
            p.Hitbox.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = 0.35f, Height = 1.8f }, Position = new Vector3(0, 0.9f, 0) });
            p.Hitbox.SetMeta("peer", peer);
            AddChild(p.Hitbox);
            p.Hitbox.GlobalPosition = p.Pos;
            _players[peer] = p;
            await RefreshInventory(p);

            var welcome = new
            {
                characterId = c.Id, name = p.Name, alive = p.Alive, pos = V(p.Pos), yaw = p.Yaw, seed = _world.Seed, hour = _hour,
                weather = _settings.Weather, perspective = _settings.Perspective, newPlayerProtected = join.NewPlayerProtected,
                loot = _loot.Select(l => new { c = l.Key, p = V(l.Value.Pos), h = l.Value.Has, t = l.Value.Tier }),
                corpses = _corpses.Select(k => new { c = k.Key, p = V(k.Value.Pos), n = k.Value.Name }),
                players = _players.Values.Where(o => o.Peer != peer).Select(o => new { peer = o.Peer, name = o.Name }),
            };
            _net.RpcId(peer, GameNet.MethodName.Welcome, JsonSerializer.Serialize(welcome, Json));
            _net.Rpc(GameNet.MethodName.PlayerInfo, peer, p.Name);
            SendPrivate(p);
            SendInventory(p);
            if (!p.Alive) _net.RpcId(peer, GameNet.MethodName.Died, "Você estava morto ao entrar.");
            GD.Print($"[server] {p.Name} joined (peer {peer})");
        }
        catch (BackendException e)
        {
            Reject(peer, e.Status == 401 ? "Sessão inválida, faça login novamente." : e.Message);
        }
    }

    void Reject(int peer, string reason)
    {
        _net.RpcId(peer, GameNet.MethodName.Rejected, reason);
        if (peer != _net.Multiplayer.GetUniqueId())
            GetTree().CreateTimer(0.5).Timeout += () => (_net.Multiplayer.MultiplayerPeer as ENetMultiplayerPeer)?.DisconnectPeer(peer);
    }

    async void OnPeerDisconnected(long id)
    {
        if (!_players.Remove((int)id, out var p)) return;
        p.Hitbox.QueueFree();
        _net.Rpc(GameNet.MethodName.PlayerLeft, (int)id);
        try
        {
            if (p.Alive) await SaveState(p);
            await _api.Leave(p.AccountId);
        }
        catch (BackendException e) { GD.PushWarning($"[server] save on leave failed: {e.Message}"); }
        GD.Print($"[server] {p.Name} left");
    }

    public async Task ShutdownAsync()
    {
        foreach (var p in _players.Values.ToList())
        {
            try { if (p.Alive) await SaveState(p); await _api.Leave(p.AccountId); } catch (BackendException) { }
        }
    }

    static float[] V(Vector3 v) => [v.X, v.Y, v.Z];

    public int DebugZombieHits, DebugFires;

    public string DebugState(int peer)
    {
        var dead = _zombies.Values.Count(z => z.State == ZombieState.Dead);
        var p = _players.GetValueOrDefault(peer);
        return $"players={_players.Count} infectedDead={dead} zombieHits={DebugZombieHits} fires={DebugFires} health={p?.Health:0.0} alive={p?.Alive} corpses={_corpses.Count}";
    }

    public Vector3? DebugNearestZombie(Vector3 from) =>
        _zombies.Values.Where(z => z.State != ZombieState.Dead).OrderBy(z => z.GlobalPosition.DistanceTo(from)).Select(z => (Vector3?)z.GlobalPosition).FirstOrDefault();

    public void DebugKill(int peer)
    {
        if (_players.TryGetValue(peer, out var p)) DamagePlayer(p, 1000, "Teste automatizado", null, Vector3.Forward);
    }

    /// <summary>Used by the automated test on a local host only.</summary>
    public void DebugTeleport(int peer, Vector3 pos)
    {
        if (!_players.TryGetValue(peer, out var p)) return;
        p.Pos = pos;
        p.TeleportGraceUntil = _now + 3;
        p.Hitbox.GlobalPosition = pos;
    }

    // ------------------------------------------------------------------ movement

    public void OnMove(int peer, Vector3 pos, float yaw, float pitch, int flags)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive) return;
        var dt = Math.Max(_now - p.LastMoveAt, 0.016);
        var horizontal = new Vector2(pos.X - p.Pos.X, pos.Z - p.Pos.Z).Length();
        var maxSpeed = 11.0; // sprint ≈ 6.5 m/s, plus slack for jitter
        if (_now > p.TeleportGraceUntil && horizontal > maxSpeed * dt + 1.5)
        {
            _net.RpcId(peer, GameNet.MethodName.Correct, p.Pos);
            return;
        }
        p.Pos = pos;
        p.Yaw = yaw;
        p.Pitch = pitch;
        p.Sprint = (flags & 1) != 0 && p.Stamina > 1 && !p.LegFracture;
        p.Crouch = (flags & 2) != 0;
        p.LastMoveAt = _now;
        p.Hitbox.GlobalPosition = pos;
    }

    // ------------------------------------------------------------------ combat

    public void OnFire(int peer, Vector3 origin, Vector3 dir)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || _now < p.ReloadUntil) return;
        var w = p.Weapon;
        if (_now < p.NextFire) return;
        if ((origin - (p.Pos + Vector3.Up * 1.6f)).Length() > 1.5f) return;           // origin must be the player's eye
        dir = dir.Normalized();
        DebugFires++;
        p.NextFire = _now + w.SecondsPerShot * (p.ArmFracture ? 1.4 : 1);

        if (w.Mode != FireMode.Melee)
        {
            var item = p.EquippedItem!;
            var mag = p.Mags.GetValueOrDefault(item.Id);
            if (mag <= 0) { _net.RpcId(peer, GameNet.MethodName.Effect, 9, origin, origin); return; } // dry click
            p.Mags[item.Id] = mag - 1;
        }

        var kind = w.Mode == FireMode.Melee ? 6 : w.Pellets > 1 ? 4 : w.Damage >= 80 ? 5 : 1;
        var space = GetWorld3D().DirectSpaceState;
        var endPoint = origin + dir * w.Range;
        for (var i = 0; i < w.Pellets; i++)
        {
            var d = (dir + new Vector3(_rng.RandfRange(-1, 1), _rng.RandfRange(-1, 1), _rng.RandfRange(-1, 1)) * w.Spread * (p.Sprint ? 2.5f : 1f)).Normalized();
            var query = PhysicsRayQueryParameters3D.Create(origin, origin + d * w.Range, WorldGen.LayerWorld | HitboxLayer | Zombie.Layer,
                new Godot.Collections.Array<Rid> { p.Hitbox.GetRid() });
            var hit = space.IntersectRay(query);
            if (hit.Count == 0) { if (i == 0) endPoint = origin + d * w.Range; continue; }
            var at = (Vector3)hit["position"];
            if (i == 0) endPoint = at;
            var collider = hit["collider"].As<Node>();
            if (collider is Zombie z) DamageZombie(z, w, at, p);
            else if (collider is StaticBody3D sb && sb.HasMeta("peer") && _players.TryGetValue(sb.GetMeta("peer").AsInt32(), out var victim))
            {
                var mult = Region(at.Y - victim.Pos.Y, 1.45f);
                DamagePlayer(victim, w.Damage * mult * (float)_settings.PvpDamageMultiplier, $"Morto por {p.Name}", p.CharacterId, at - origin);
                _net.Rpc(GameNet.MethodName.Effect, 2, at, -d);
            }
            else if (w.Mode != FireMode.Melee) _net.Rpc(GameNet.MethodName.Effect, 3, at, (Vector3)hit["normal"]);
        }
        _net.Rpc(GameNet.MethodName.Effect, kind, origin, endPoint);
        if (w.Mode != FireMode.Melee)
            foreach (var z in _zombies.Values)
                if (z.GlobalPosition.DistanceTo(origin) < 80) z.Hear(origin, _now);
        SendPrivate(p);
    }

    static float Region(float heightAboveFeet, float head) =>
        heightAboveFeet >= head ? ItemRules.HeadshotMultiplier : heightAboveFeet < 0.85f ? ItemRules.LimbMultiplier : 1f;

    void DamageZombie(Zombie z, WeaponDef w, Vector3 at, ServerPlayer by)
    {
        if (z.State == ZombieState.Dead) return;
        DebugZombieHits++;
        var mult = Region(at.Y - z.GlobalPosition.Y, z.HeadHeight);
        z.Health -= w.Damage * mult;
        z.Hear(by.Pos, _now);
        _net.Rpc(GameNet.MethodName.Effect, 2, at, Vector3.Up);
        if (z.Health <= 0)
        {
            z.Kill(_now);
            if (mult > 1) _net.RpcId(by.Peer, GameNet.MethodName.Notice, "Tiro na cabeça");
        }
    }

    void DamagePlayer(ServerPlayer p, float amount, string cause, Guid? attacker, Vector3 dir)
    {
        if (!p.Alive || p.Invincible || amount <= 0) return;
        p.Health -= amount;
        _net.RpcId(p.Peer, GameNet.MethodName.Hurt, amount, dir);
        if (p.Health <= 0) _ = Die(p, cause, attacker);
        else SendPrivate(p);
    }

    public async void OnReload(int peer)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Busy) return;
        var w = p.Weapon;
        var item = p.EquippedItem;
        if (w.Mode == FireMode.Melee || item is null || _now < p.ReloadUntil) return;
        var current = p.Mags.GetValueOrDefault(item.Id);
        var needed = w.Magazine - current;
        if (needed <= 0) return;
        var ammo = p.Items.Where(i => i.DefinitionId == w.Ammo).ToList();
        if (ammo.Count == 0) { Notice(p, "Sem munição compatível no inventário."); return; }
        p.Busy = true;
        var loaded = 0;
        try
        {
            foreach (var stack in ammo)
            {
                var take = Math.Min(needed - loaded, stack.Quantity);
                if (take <= 0) break;
                await _api.Consume(BackendClient.NewOp(), stack.Id, take, p.CharacterId);
                loaded += take;
            }
        }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
        if (!_players.ContainsKey(peer)) return;
        p.ReloadUntil = _now + w.ReloadSeconds;
        p.PendingMag = current + loaded;
        _net.Rpc(GameNet.MethodName.Effect, 7, p.Pos + Vector3.Up * 1.4f, Vector3.Zero);
        await RefreshInventory(p);
        SendInventory(p);
        SendPrivate(p);
    }

    // ------------------------------------------------------------------ items & containers

    public async void OnUseItem(int peer, string itemIdText)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Busy || !Guid.TryParse(itemIdText, out var itemId)) return;
        var item = p.Items.FirstOrDefault(i => i.Id == itemId);
        if (item is null) return;
        if (ItemRules.Weapons.ContainsKey(item.DefinitionId)) { OnEquip(peer, itemIdText); return; }
        if (!ItemRules.Consumables.TryGetValue(item.DefinitionId, out var fx)) { Notice(p, "Este item não pode ser usado assim."); return; }
        p.Busy = true;
        try
        {
            await _api.Consume(BackendClient.NewOp(), item.Id, 1, p.CharacterId);
            p.Health = Math.Clamp(p.Health + fx.Health, 0, 100);
            p.Hunger = Math.Clamp(p.Hunger + fx.Hunger, 0, 100);
            p.Thirst = Math.Clamp(p.Thirst + fx.Thirst, 0, 100);
            p.Energy = Math.Clamp(p.Energy + fx.Energy, 0, 100);
            p.Stamina = Math.Clamp(p.Stamina + fx.Stamina, 0, 100);
            p.Infection = Math.Clamp(p.Infection + fx.Infection, 0, 100);
            if (fx.StopBleeding) p.Bleeding = 0;
            if (fx.FixFractures) { p.LegFracture = false; p.ArmFracture = false; }
            _net.RpcId(peer, GameNet.MethodName.Effect, 8, p.Pos, Vector3.Zero);
            Notice(p, $"Usou: {item.Name}");
        }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
        await RefreshInventory(p);
        SendInventory(p);
        SendPrivate(p);
    }

    public void OnEquip(int peer, string itemIdText)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive) return;
        if (string.IsNullOrEmpty(itemIdText) || !Guid.TryParse(itemIdText, out var id) || p.Equipped == id) p.Equipped = null;
        else if (p.Items.FirstOrDefault(i => i.Id == id) is { } item && ItemRules.Weapons.ContainsKey(item.DefinitionId))
        {
            p.Equipped = id;
            if (item.Durability <= 0) Notice(p, "Arma quebrada.");
        }
        p.ReloadUntil = 0;
        p.PendingMag = -1;
        SendPrivate(p);
        SendInventory(p);
    }

    bool CanReach(ServerPlayer p, Guid containerId, out string title)
    {
        title = "";
        if (_loot.TryGetValue(containerId, out var l) && l.Pos.DistanceTo(p.Pos) < 3.2f) { title = "Esconderijo"; return true; }
        if (_corpses.TryGetValue(containerId, out var c) && c.Pos.DistanceTo(p.Pos) < 3.2f) { title = $"Corpo de {c.Name}"; return true; }
        return false;
    }

    public async void OnOpenContainer(int peer, string containerText)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || !Guid.TryParse(containerText, out var cid)) return;
        if (!CanReach(p, cid, out var title)) { Notice(p, "Muito longe."); return; }
        p.OpenContainer = cid;
        await SendContainer(p, cid, title);
    }

    async Task SendContainer(ServerPlayer p, Guid cid, string title)
    {
        try
        {
            var c = await _api.Container(cid);
            _net.RpcId(p.Peer, GameNet.MethodName.ContainerContents, JsonSerializer.Serialize(new { id = cid, title, items = c.Items }, Json));
        }
        catch (BackendException e)
        {
            if (e.Status == 404) { _corpses.Remove(cid); _net.Rpc(GameNet.MethodName.CorpseRemoved, cid.ToString()); }
            Notice(p, e.Status == 404 ? "Não há mais nada aqui." : e.Message);
        }
    }

    public async void OnTake(int peer, string containerText, string itemText)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Busy) return;
        if (!Guid.TryParse(containerText, out var cid) || !Guid.TryParse(itemText, out var itemId)) return;
        if (p.OpenContainer != cid || !CanReach(p, cid, out var title)) { Notice(p, "Muito longe."); return; }
        p.Busy = true;
        try { await _api.Move(BackendClient.NewOp(), itemId, p.Inventory, p.CharacterId); }
        catch (BackendException e) { Notice(p, e.Code == "container_overweight" ? "Peso máximo atingido." : e.Message); }
        finally { p.Busy = false; }
        await AfterContainerChange(p, cid, title);
    }

    public async void OnPut(int peer, string containerText, string itemText)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Busy) return;
        if (!Guid.TryParse(containerText, out var cid) || !Guid.TryParse(itemText, out var itemId)) return;
        if (p.OpenContainer != cid || !CanReach(p, cid, out var title)) { Notice(p, "Muito longe."); return; }
        if (p.Equipped == itemId) p.Equipped = null;
        p.Busy = true;
        try { await _api.Move(BackendClient.NewOp(), itemId, cid, p.CharacterId); }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
        await AfterContainerChange(p, cid, title);
    }

    async Task AfterContainerChange(ServerPlayer p, Guid cid, string title)
    {
        await RefreshInventory(p);
        SendInventory(p);
        SendPrivate(p);
        await SendContainer(p, cid, title);
        if (_loot.ContainsKey(cid))
        {
            try
            {
                var c = await _api.Container(cid);
                var has = c.Items.Count > 0;
                var l = _loot[cid];
                if (has != l.Has) { _loot[cid] = l with { Has = has }; _net.Rpc(GameNet.MethodName.LootState, cid.ToString(), has); }
            }
            catch (BackendException) { }
        }
    }

    async Task RefreshInventory(ServerPlayer p)
    {
        try
        {
            var c = await _api.Container(p.Inventory);
            p.Items = c.Items;
            p.InvWeight = c.CurrentWeight;
            p.InvMaxWeight = c.MaxWeight;
            if (p.Equipped is { } e && p.Items.All(i => i.Id != e)) p.Equipped = null;
        }
        catch (BackendException e) { GD.PushWarning($"[server] inventory refresh failed: {e.Message}"); }
    }

    // ------------------------------------------------------------------ death

    async Task Die(ServerPlayer p, string cause, Guid? killer)
    {
        if (!p.Alive) return;
        p.Alive = false;
        p.Health = 0;
        p.Equipped = null;
        p.Mags.Clear();
        p.Hitbox.CollisionLayer = 0;
        SendPrivate(p);
        _net.RpcId(p.Peer, GameNet.MethodName.Died, cause);
        try
        {
            await SaveState(p, force: true);
            var death = await _api.Die(BackendClient.NewOp(), p.CharacterId, killer, cause);
            _corpses[death.CorpseContainerId] = (p.Pos, p.Name, _now + 60 * 60);
            _net.Rpc(GameNet.MethodName.CorpseAdded, death.CorpseContainerId.ToString(), p.Pos, p.Name);
            await RefreshInventory(p);
            SendInventory(p);
        }
        catch (BackendException e) { GD.PushError($"[server] death failed: {e.Message}"); }
        GD.Print($"[server] {p.Name} died: {cause}");
    }

    public async void OnRespawn(int peer)
    {
        if (!_players.TryGetValue(peer, out var p) || p.Alive || p.Busy) return;
        p.Busy = true;
        try
        {
            var spawn = _world.PlayerSpawns[_rng.RandiRange(0, _world.PlayerSpawns.Count - 1)];
            var c = await _api.Respawn(p.CharacterId, new Vec3(spawn.X, spawn.Y, spawn.Z));
            p.Alive = true;
            p.Health = c.Health; p.Hunger = c.Hunger; p.Thirst = c.Thirst; p.Energy = c.Energy; p.Stamina = c.Stamina;
            p.Temp = c.BodyTemperature; p.Bleeding = 0; p.Infection = 0; p.LegFracture = p.ArmFracture = false;
            p.Pos = spawn;
            p.TeleportGraceUntil = _now + 5;
            p.Hitbox.CollisionLayer = HitboxLayer;
            p.Hitbox.GlobalPosition = spawn;
            await RefreshInventory(p);
            _net.RpcId(peer, GameNet.MethodName.Respawned, spawn);
            SendInventory(p);
            SendPrivate(p);
        }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
    }

    public void OnChat(int peer, string text)
    {
        if (!_players.TryGetValue(peer, out var p)) return;
        text = text.Trim();
        if (text.Length == 0) return;
        if (text.Length > 200) text = text[..200];
        // Proximity chat: only players within 60 m hear it.
        foreach (var o in _players.Values)
            if (o.Pos.DistanceTo(p.Pos) <= 60) _net.RpcId(o.Peer, GameNet.MethodName.ChatMessage, p.Name, text);
    }

    // ------------------------------------------------------------------ persistence

    async Task SaveState(ServerPlayer p, bool force = false)
    {
        if (!p.Alive && !force) return;
        var state = new
        {
            position = new { x = p.Pos.X, y = p.Pos.Y, z = p.Pos.Z }, yaw = p.Yaw, health = Math.Max(p.Health, 0), hunger = p.Hunger,
            thirst = p.Thirst, energy = p.Energy, stamina = p.Stamina, bodyTemperature = p.Temp, bleedingRate = p.Bleeding,
            infection = p.Infection, fractures = p.Fractures,
        };
        var res = await _api.SaveState(p.CharacterId, state);
        if (res.PositionRejected)
        {
            p.Pos = new Vector3((float)res.Position.X, (float)res.Position.Y, (float)res.Position.Z);
            _net.RpcId(p.Peer, GameNet.MethodName.Correct, p.Pos);
        }
    }

    // ------------------------------------------------------------------ simulation

    public override void _PhysicsProcess(double delta)
    {
        _now += delta;
        if (!_ready) return;
        var night = _hour < 6 || _hour > 19;

        foreach (var z in _zombies.Values)
        {
            if (z.Tick(delta, _now, _players, night) is { } hit && _players.TryGetValue(hit.Peer, out var victim))
            {
                DamagePlayer(victim, hit.Damage * (float)_settings.PveDamageMultiplier, "Morto por infectados", null, victim.Pos - z.GlobalPosition);
                if (_rng.Randf() < 0.3f) victim.Bleeding = Math.Max(victim.Bleeding, 12);
                if (_rng.Randf() < 0.12f) victim.Infection = Math.Min(100, victim.Infection + 15);
                if (_rng.Randf() < 0.03f) victim.LegFracture = true;
                _net.Rpc(GameNet.MethodName.Effect, 2, victim.Pos + Vector3.Up * 1.2f, Vector3.Up);
            }
        }

        foreach (var p in _players.Values)
            if (p.PendingMag >= 0 && _now >= p.ReloadUntil && p.EquippedItem is { } it)
            {
                p.Mags[it.Id] = p.PendingMag;
                p.PendingMag = -1;
                SendPrivate(p);
            }

        if (_now >= _nextSnapshot) { _nextSnapshot = _now + 0.05; BroadcastSnapshots(); }
        if (_now >= _nextSurvival) { _nextSurvival = _now + 1; SurvivalTick(1, night); }
        if (_now >= _nextClock)
        {
            _nextClock = _now + 2;
            _net.Rpc(GameNet.MethodName.Clock, _hour, _settings.Weather);
        }
        if (_settings.FixedWorldHour is { } fixedHour) _hour = (float)fixedHour;
        else _hour = (_hour + (float)(delta * _settings.WorldTimeScale / 3600.0)) % 24f;
        if (_now >= _nextLootPoll) { _nextLootPoll = _now + 20; _ = RefreshLoot(broadcast: true); }
        if (_now >= _nextCommands) { _nextCommands = _now + 4; _ = ProcessAdminCommands(); }
        if (_now >= _nextSettings) { _nextSettings = _now + 60; _ = RefreshSettings(); }
        if (_now >= _nextZombieRespawn) { _nextZombieRespawn = _now + 15; RecycleZombies(); }

        foreach (var p in _players.Values.Where(p => p.Alive && _now >= p.NextSave).ToList())
        {
            p.NextSave = _now + 20;
            _ = SaveSafe(p);
        }
        foreach (var (cid, c) in _corpses.Where(c => c.Value.Expires < _now).ToList())
        {
            _corpses.Remove(cid);
            _net.Rpc(GameNet.MethodName.CorpseRemoved, cid.ToString());
        }
    }

    async Task SaveSafe(ServerPlayer p)
    {
        try { await SaveState(p); } catch (BackendException e) { GD.PushWarning($"[server] autosave failed: {e.Message}"); }
    }

    void SurvivalTick(double seconds, bool night)
    {
        var m = seconds / 60.0;
        foreach (var p in _players.Values.Where(p => p.Alive))
        {
            p.Hunger = Math.Max(0, p.Hunger - 1.1 * m * (p.Sprint ? 1.8 : 1));
            p.Thirst = Math.Max(0, p.Thirst - 1.6 * m * (p.Sprint ? 2.0 : 1));
            p.Energy = Math.Max(0, p.Energy - 0.4 * m * (p.Sprint ? 2.5 : 1));
            p.Stamina = p.Sprint ? Math.Max(0, p.Stamina - 9 * seconds) : Math.Min(100, p.Stamina + (p.Energy > 10 ? 7 : 2) * seconds);
            var targetTemp = night ? 35.9 : 36.8;
            if (p.Sprint) targetTemp += 0.6;
            p.Temp += (targetTemp - p.Temp) * 0.02 * seconds;
            var damage = p.Bleeding * m;
            if (p.Hunger <= 0) damage += 6 * m;
            if (p.Thirst <= 0) damage += 9 * m;
            if (p.Infection > 0) p.Infection = Math.Min(100, p.Infection + 0.6 * m);
            if (p.Infection > 50) damage += 3 * m;
            if (p.Temp < 35) damage += 2 * m;
            if (damage > 0) p.Health -= damage;
            else if (p.Hunger > 60 && p.Thirst > 60 && p.Infection < 20) p.Health = Math.Min(100, p.Health + 1.5 * m);
            if (p.Health <= 0)
            {
                var cause = p.Bleeding > 0 ? "Sangramento" : p.Thirst <= 0 ? "Desidratação" : p.Hunger <= 0 ? "Fome" : p.Infection > 50 ? "Infecção" : "Hipotermia";
                _ = Die(p, cause, null);
                continue;
            }
            SendPrivate(p);
        }
    }

    void SendPrivate(ServerPlayer p)
    {
        var w = p.Weapon;
        var item = p.EquippedItem;
        var reserve = w.Ammo == "" ? 0 : p.Items.Where(i => i.DefinitionId == w.Ammo).Sum(i => i.Quantity);
        var json = JsonSerializer.Serialize(new
        {
            health = p.Health, hunger = p.Hunger, thirst = p.Thirst, energy = p.Energy, stamina = p.Stamina, temp = p.Temp,
            bleeding = p.Bleeding, infection = p.Infection, legFracture = p.LegFracture, armFracture = p.ArmFracture,
            alive = p.Alive, equipped = item?.Id, weapon = w.ItemId, weaponName = item?.Name ?? "Mãos",
            mag = item is null ? 0 : p.Mags.GetValueOrDefault(item.Id), magSize = w.Magazine, reserve,
            reloading = _now < p.ReloadUntil, invincible = p.Invincible, invisible = p.Invisible,
        }, Json);
        _net.RpcId(p.Peer, GameNet.MethodName.PrivateState, json);
    }

    void SendInventory(ServerPlayer p) =>
        _net.RpcId(p.Peer, GameNet.MethodName.Inventory,
            JsonSerializer.Serialize(new { weight = p.InvWeight, maxWeight = p.InvMaxWeight, equipped = p.Equipped, items = p.Items }, Json));

    void Notice(ServerPlayer p, string text) => _net.RpcId(p.Peer, GameNet.MethodName.Notice, text);

    void BroadcastSnapshots()
    {
        var visible = _players.Values.Where(p => !p.Invisible).ToList();
        var ids = new int[visible.Count];
        var data = new float[visible.Count * 6];
        for (var i = 0; i < visible.Count; i++)
        {
            var p = visible[i];
            ids[i] = p.Peer;
            data[i * 6] = p.Pos.X; data[i * 6 + 1] = p.Pos.Y; data[i * 6 + 2] = p.Pos.Z;
            data[i * 6 + 3] = p.Yaw; data[i * 6 + 4] = p.Pitch;
            data[i * 6 + 5] = (p.Alive ? 1 : 0) | (p.Sprint ? 2 : 0) | (p.Crouch ? 4 : 0);
        }
        _net.Rpc(GameNet.MethodName.Players, ids, data);

        var zs = _zombies.Values.ToList();
        var zids = new int[zs.Count];
        var zdata = new float[zs.Count * 6];
        for (var i = 0; i < zs.Count; i++)
        {
            var z = zs[i];
            zids[i] = z.Id;
            var gp = z.GlobalPosition;
            zdata[i * 6] = gp.X; zdata[i * 6 + 1] = gp.Y; zdata[i * 6 + 2] = gp.Z;
            zdata[i * 6 + 3] = z.Yaw; zdata[i * 6 + 4] = (int)z.State; zdata[i * 6 + 5] = (int)z.Kind * 100 + Mathf.Min(z.SpeedNow, 9);
        }
        _net.Rpc(GameNet.MethodName.Zombies, zids, zdata);
    }

    // ------------------------------------------------------------------ infected population

    void SpawnInitialZombies()
    {
        var total = (int)Math.Clamp(45 * _settings.InfectedDensity, 0, 200);
        for (var i = 0; i < total; i++) SpawnZombie(far: false);
        GD.Print($"[server] spawned {total} infected");
    }

    void SpawnZombie(bool far)
    {
        for (var tries = 0; tries < 30; tries++)
        {
            Vector3 pos;
            int tier;
            if (_rng.Randf() < 0.75f)
            {
                // Weighted towards dangerous regions.
                var r = _world.Regions[_rng.RandiRange(0, _world.Regions.Count - 1)];
                if (_rng.Randf() * 5 > r.DangerTier + 1) continue;
                var a = _rng.Randf() * Mathf.Tau;
                var d = _rng.Randf() * r.Radius;
                pos = _world.Ground(r.Center.X + Mathf.Cos(a) * d, r.Center.Z + Mathf.Sin(a) * d);
                tier = r.DangerTier;
            }
            else
            {
                pos = _world.Ground(_rng.RandfRange(-220, 220), _rng.RandfRange(-220, 220));
                tier = 1;
            }
            if (pos.Y < WorldGen.WaterLevel + 0.3f) continue;
            if (far && _players.Values.Any(p => p.Pos.DistanceTo(pos) < 70)) continue;
            var roll = _rng.Randf();
            var kind = tier >= 5 && roll < 0.6f ? ZombieKind.Military
                : roll < 0.18f ? ZombieKind.Runner
                : roll < 0.23f + tier * 0.01f ? ZombieKind.Brute
                : ZombieKind.Common;
            var z = Zombie.Create(_nextZombieId++, kind, pos + Vector3.Up * 0.5f);
            _zombies[z.Id] = z;
            AddChild(z);
            return;
        }
    }

    void RecycleZombies()
    {
        foreach (var z in _zombies.Values.Where(z => z.State == ZombieState.Dead && _now - z.DiedAt > 25).ToList())
        {
            _zombies.Remove(z.Id);
            z.QueueFree();
            SpawnZombie(far: true);
        }
    }

    // ------------------------------------------------------------------ backend polling

    async Task RefreshLoot(bool broadcast)
    {
        try
        {
            var points = await _api.SpawnPoints();
            var tiers = _world.LootPoints.ToDictionary(p => p.Id, p => p.Tier);
            foreach (var sp in points)
            {
                if (!tiers.ContainsKey(sp.Id)) continue; // points from other maps
                var pos = new Vector3((float)sp.Position.X, (float)sp.Position.Y, (float)sp.Position.Z);
                var had = _loot.TryGetValue(sp.ContainerId, out var old);
                _loot[sp.ContainerId] = (pos, sp.HasItems, sp.DangerTier);
                if (broadcast && had && old.Has != sp.HasItems)
                    _net.Rpc(GameNet.MethodName.LootState, sp.ContainerId.ToString(), sp.HasItems);
            }
        }
        catch (BackendException e) { GD.PushWarning($"[server] loot refresh failed: {e.Message}"); }
    }

    async Task RefreshSettings()
    {
        try { _settings = await _api.Settings(); }
        catch (BackendException) { }
    }

    async Task ProcessAdminCommands()
    {
        List<AdminCommandDto> cmds;
        try { cmds = await _api.PendingCommands(); }
        catch (BackendException) { return; }
        foreach (var cmd in cmds)
        {
            var p = _players.Values.FirstOrDefault(x => x.AccountId == cmd.TargetAccountId);
            if (p is null) continue; // applied when the player is online (persistent effects are already in the database)
            var payload = JsonDocument.Parse(cmd.PayloadJson).RootElement;
            var result = "ok";
            switch (cmd.Type)
            {
                case "teleport":
                    var pos = payload.GetProperty("position");
                    p.Pos = new Vector3(pos.GetProperty("x").GetSingle(), pos.GetProperty("y").GetSingle(), pos.GetProperty("z").GetSingle());
                    if (p.Pos.Y < _world.Height(p.Pos.X, p.Pos.Z)) p.Pos = _world.Ground(p.Pos.X, p.Pos.Z) + Vector3.Up;
                    p.TeleportGraceUntil = _now + 5;
                    _net.RpcId(p.Peer, GameNet.MethodName.Correct, p.Pos);
                    break;
                case "heal":
                    p.Health = p.Hunger = p.Thirst = p.Energy = p.Stamina = 100; p.Bleeding = 0; p.Infection = 0; p.LegFracture = p.ArmFracture = false;
                    break;
                case "revive":
                    if (!p.Alive) { OnRespawn(p.Peer); result = "respawned"; }
                    break;
                case "kick":
                    _net.RpcId(p.Peer, GameNet.MethodName.Kicked, payload.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "");
                    var peer = p.Peer;
                    if (peer != _net.Multiplayer.GetUniqueId())
                        GetTree().CreateTimer(0.5).Timeout += () => (_net.Multiplayer.MultiplayerPeer as ENetMultiplayerPeer)?.DisconnectPeer(peer);
                    break;
                case "invincible":
                    p.Invincible = !payload.TryGetProperty("enabled", out var e1) || e1.GetBoolean();
                    break;
                case "invisible":
                    p.Invisible = !payload.TryGetProperty("enabled", out var e2) || e2.GetBoolean();
                    break;
                default:
                    result = "unsupported in this build";
                    break;
            }
            Notice(p, $"Ação administrativa: {cmd.Type}");
            SendPrivate(p);
            try { await _api.AckCommand(cmd.Id, result); } catch (BackendException) { }
        }
    }
}
