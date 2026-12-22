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
    public bool Aim;
    /// <summary>On fire until this server time (see ServerGame.TickFire).</summary>
    public double BurnUntil;
    public int Peer;
    public Guid AccountId, CharacterId, Inventory;
    public string Name = "", Model = Survivors.Default;
    public readonly Dictionary<string, Guid> Worn = new();   // clothing slot → item
    public Vector3 Pos;
    public float Yaw, Pitch;
    public bool Sprint, Crouch, Prone, Airborne, Vault;
    /// <summary>Stance the hitbox was last shaped for (0 stand, 1 crouch, 2 prone).</summary>
    public int HitboxStance;
    public double Health = 100, Hunger = 100, Thirst = 100, Energy = 100, Stamina = 100, Temp = 36.6, Bleeding, Infection;
    /// <summary>Fever, 0 (none) to 100: raises the body temperature, tires, stops healing and makes the character cough.
    /// Persisted through the body temperature (a saved 37.8 °C or more comes back as a fever).</summary>
    public double Fever;
    public double NextCough;
    public bool LegFracture, ArmFracture;
    public bool Alive = true, Invincible, Invisible;
    /// <summary>Server time a shark started hunting this swimmer (out past the shallows), or -1.</summary>
    public double SharkSince = -1;
    /// <summary>Backend role (Owner / Admin / …). Owner and Admin may use the chat commands.</summary>
    public string Role = "";
    /// <summary>Admin fly mode: invisible, invincible, no collision and no speed check.</summary>
    public bool Noclip;
    /// <summary>Id of the vehicle this player is driving (0 = on foot).</summary>
    public int Vehicle;
    public bool IsAdmin => Role is "Owner" or "Admin";
    /// <summary>The short player ID of this server (Owner = 1), see ServerIds.</summary>
    public int GameId;
    public List<ItemDto> Items = [];
    public double InvWeight, InvMaxWeight = ItemRules.BaseCarryKg;
    public int InvMaxSlots = ItemRules.BaseCarrySlots;
    /// <summary>Carry limit last written to the backend (null until the first sync after joining).</summary>
    public (float Kg, int Slots)? CapacitySent;
    /// <summary>Definition id of the bag on the back, if any.</summary>
    public string? BackDef => Worn.TryGetValue("Back", out var b) ? Items.FirstOrDefault(i => i.Id == b)?.DefinitionId : null;
    public Guid? Equipped;
    /// <summary>Compartment each carried item sits in (see <see cref="Cargo"/>): pockets, a worn piece's id, shoulder…</summary>
    public Dictionary<Guid, string> Place = new();
    public readonly Dictionary<Guid, int> Mags = new();
    public double NextFire, ReloadUntil;
    public int PendingMag = -1;
    public bool Busy;
    public double NextSave;
    public double LastMoveAt;
    public double TeleportGraceUntil;
    /// <summary>Where the server just moved this player; client positions from before the jump are ignored until one arrives near it.</summary>
    public Vector3? PendingTeleport;
    /// <summary>The server moved this player (or they flew in noclip) since the last save: tell the backend the jump is legitimate.</summary>
    public bool JumpedSinceSave;
    public double PendingTeleportUntil;
    public Guid? OpenContainer;
    public StaticBody3D Hitbox = null!;

    public string Fractures => (LegFracture, ArmFracture) switch
    {
        (true, true) => "LeftArm, LeftLeg", (true, false) => "LeftLeg", (false, true) => "LeftArm", _ => "None",
    };

    public string SentWeapon = "", SentLook = "";
    /// <summary>Worn clothing shown on the character model (sorted definition ids), then the weapons hanging on the
    /// body as "@shoulder:rifle_kestrel", "@holster:pistol_vk9+sup", "@belt:melee_knife" (not the one in the hands).</summary>
    public string Look => Alive ? string.Join(",", Worn.Values.Select(id => Items.FirstOrDefault(i => i.Id == id)?.DefinitionId).Where(d => d is not null).Order()
        .Concat(Place.Where(kv => kv.Value is Cargo.Shoulder or Cargo.Holster or Cargo.Belt && kv.Key != Equipped)
            .Select(kv => (kv.Value, Item: Items.FirstOrDefault(i => i.Id == kv.Key)))
            .Where(x => x.Item is not null && ItemRules.Weapons.ContainsKey(x.Item.DefinitionId))
            .OrderBy(x => x.Value)
            .Select(x => $"@{x.Value}:{ItemRules.ViewId(x.Item!.DefinitionId, x.Item.Metadata)}"))) : "";
    public string HeldWeapon => Alive && EquippedItem is { } held && ItemRules.Weapons.ContainsKey(held.DefinitionId)
        ? ItemRules.ViewId(held.DefinitionId, held.Metadata) : "";
    public ItemDto? EquippedItem => Equipped is { } id ? Items.FirstOrDefault(i => i.Id == id) : null;
    public WeaponDef Weapon => EquippedItem is { } it && ItemRules.Weapons.TryGetValue(it.DefinitionId, out var w) ? w : ItemRules.Fists;

    IEnumerable<ClothingDef> WornDefs => Worn.Values.Select(id => Items.FirstOrDefault(i => i.Id == id))
        .Where(i => i is not null && ItemRules.Clothing.ContainsKey(i.DefinitionId)).Select(i => ItemRules.Clothing[i!.DefinitionId]);
    public double Warmth => WornDefs.Sum(c => c.Warmth);
    public double Armor => Math.Min(0.5, WornDefs.Sum(c => c.Armor));
    /// <summary>A combat helmet on the head (stops a head shot from all but heavy rifle rounds).</summary>
    public bool Helmet => Worn.TryGetValue("Head", out var id) && Items.FirstOrDefault(i => i.Id == id)?.DefinitionId == "mil_helmet";
    /// <summary>Protection of the body below the head (vest and clothes), capped at 50 %.</summary>
    public double BodyArmor => Math.Min(0.5, Worn.Where(kv => kv.Key != "Head").Select(kv => Items.FirstOrDefault(i => i.Id == kv.Value))
        .Where(i => i is not null && ItemRules.Clothing.ContainsKey(i.DefinitionId)).Sum(i => ItemRules.Clothing[i!.DefinitionId].Armor));
    public bool RainProof => WornDefs.Any(c => c.RainProof);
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
    readonly Dictionary<Guid, (Vector3 Pos, string Item, string Name, int Tier)> _loot = new();     // containerId → what lies there ("" = nothing)
    readonly Dictionary<Guid, (Vector3 Pos, string Name, double Expires, string Model)> _corpses = new();
    readonly RandomNumberGenerator _rng = new();
    ServerSettings _settings = new("Ashkarrow", 100, "FirstAndThird", "Dynamic", 6, null, 1, 1, 1, 1);
    float _hour = 9f;
    // Dynamic weather: a random sequence of spells (mostly clear, sometimes rain, now and then a storm or fog).
    string _wx = "Clear";
    double _wxUntil;
    string? _wxForced;
    bool _staffClock, _timeFrozen;

    /// <summary>What the sky is doing right now: the admin's fixed mode, or the current spell of the dynamic cycle.</summary>
    public string CurrentWeather => _wxForced ?? (_settings.Weather is "Dynamic" or "" ? _wx : _settings.Weather);

    void StepWeather()
    {
        if (_now < _wxUntil) return;
        // A fresh server starts dry for a while.
        if (_wxUntil == 0) { _wx = "Clear"; _wxUntil = _now + _rng.RandfRange(8, 25) * 60; return; }
        var r = _rng.Randf();
        var morning = _hour is > 4 and < 9;
        if (_wx != "Clear") { _wx = "Clear"; _wxUntil = _now + _rng.RandfRange(14, 32) * 60; }
        else if (r < 0.5f) { _wx = "Rain"; _wxUntil = _now + _rng.RandfRange(4, 10) * 60; }
        else if (r < 0.78f) { _wx = "Storm"; _wxUntil = _now + _rng.RandfRange(4, 8) * 60; }
        else if (morning || r < 0.88f) { _wx = "Fog"; _wxUntil = _now + _rng.RandfRange(5, 10) * 60; }
        else { _wx = "Clear"; _wxUntil = _now + _rng.RandfRange(10, 20) * 60; }
        GD.Print($"[server] weather -> {_wx} for {(_wxUntil - _now) / 60:0} min");
    }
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
            await _api.ResetOnline();   // players a crashed run left online would fill the server
            await _api.UpsertSpawnPoints(_world.LootPoints.Select(p => new
            {
                id = p.Id, region = p.Region, dangerTier = p.Tier, categories = p.Categories,
                position = new { x = p.Position.X, y = p.Position.Y, z = p.Position.Z },
            }).ToList());
            for (var i = 0; i < 4; i++) await _api.LootTick(5000);   // the backend caps one tick at 5000 points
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

    public async void OnHello(int peer, string token, string model, string name = "")
    {
        if (_players.ContainsKey(peer)) return;
        if (IpBanned(peer)) { Reject(peer, "Este endereço está banido do servidor."); return; }
        // Wait until loot and settings are loaded so the newcomer receives the full world state.
        for (var i = 0; i < 300 && !_ready; i++) await ToSignal(GetTree().CreateTimer(0.1), SceneTreeTimer.SignalName.Timeout);
        try
        {
            var who = await _api.Validate(token);
            if (who.Banned) { Reject(peer, "Conta banida: " + who.BanReason); return; }
            if (_players.Values.Any(p => p.AccountId == who.AccountId)) { Reject(peer, "Esta conta já está conectada."); return; }
            var spawn = _world.PlayerSpawns[_rng.RandiRange(0, _world.PlayerSpawns.Count - 1)];
            var join = await _api.Join(who.AccountId, new Vec3(spawn.X, spawn.Y, spawn.Z), Survivors.IsValid(model) ? model : null, name == "" ? null : name);
            if (!_net.Multiplayer.GetPeers().Contains(peer) && peer != _net.Multiplayer.GetUniqueId()) return; // left meanwhile
            var c = join.Character;
            var p = new ServerPlayer
            {
                Peer = peer, AccountId = who.AccountId, CharacterId = c.Id, Inventory = c.InventoryContainerId, Name = string.IsNullOrWhiteSpace(c.Name) ? who.Username : c.Name, Role = who.Role,
                Model = Survivors.Normalize(c.Model),
                Pos = new Vector3((float)c.Position.X, (float)c.Position.Y, (float)c.Position.Z), Yaw = (float)c.Yaw,
                Health = c.Health, Hunger = c.Hunger, Thirst = c.Thirst, Energy = c.Energy, Stamina = c.Stamina, Temp = c.BodyTemperature,
                Bleeding = c.BleedingRate, Infection = c.Infection, Alive = c.Alive, Fever = c.BodyTemperature >= 37.8 ? 40 : 0,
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
            p.GameId = AssignId(p);
            await RefreshInventory(p);
            AutoDress(p);
            // Resume on a fresh frame: on the host the client handles the welcome synchronously (thousands of ground items),
            // and doing it at the end of this chain of async continuations overflowed the main thread stack.
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!_players.ContainsKey(peer)) return;

            var welcome = new
            {
                characterId = c.Id, name = p.Name, alive = p.Alive, pos = V(p.Pos), yaw = p.Yaw, seed = _world.Seed, hour = _hour,
                weather = CurrentWeather, perspective = _settings.Perspective, newPlayerProtected = join.NewPlayerProtected,
                loot = _loot.Select(l => new { c = l.Key, p = V(l.Value.Pos), i = l.Value.Item, n = l.Value.Name, t = l.Value.Tier }),
                corpses = _corpses.Select(k => new { c = k.Key, p = V(k.Value.Pos), n = k.Value.Name, m = k.Value.Model }),
                doors = _openDoors,
                glass = _world.BrokenWindows,
                players = _players.Values.Where(o => o.Peer != peer).Select(o => new { peer = o.Peer, name = o.Name, model = o.Model, weapon = o.HeldWeapon, look = o.Look }),
                model = p.Model,
            };
            _net.RpcId(peer, GameNet.MethodName.Welcome, JsonSerializer.Serialize(welcome, Json));
            _net.Rpc(GameNet.MethodName.PlayerInfo, peer, p.Name, p.Model);
            SendVehiclesTo(peer);
            SendExplosivesTo(peer);
            SendStructuresTo(peer);
            SendChargesTo(peer);
            SendPrivate(p);
            SendInventory(p);
            if (!p.Alive) _net.RpcId(peer, GameNet.MethodName.Died, "Você estava morto ao entrar.");
            else await AutoArm(p);
            GD.Print($"[server] {p.Name} joined (peer {peer})");
        }
        catch (BackendException e)
        {
            Reject(peer, e.Status == 401 ? "Sessão inválida, faça login novamente." : e.Message);
        }
    }

    void Reject(int peer, string reason)
    {
        GD.Print($"[server] rejected peer {peer}: {reason}");
        _net.RpcId(peer, GameNet.MethodName.Rejected, reason);
        if (peer != _net.Multiplayer.GetUniqueId())
            GetTree().CreateTimer(0.5).Timeout += () => (_net.Multiplayer.MultiplayerPeer as ENetMultiplayerPeer)?.DisconnectPeer(peer);
    }

    async void OnPeerDisconnected(long id)
    {
        if (!_players.Remove((int)id, out var p)) return;
        if (p.Vehicle != 0) ReleaseVehicle(p);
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

    /// <summary>Test hook: the infected nearest a point — state, leg hits, speed when chasing, height above the ground under it.</summary>
    public string DebugZombieNear(Vector3 at)
    {
        var z = _zombies.Values.OrderBy(z => z.GlobalPosition.DistanceTo(at)).FirstOrDefault();
        if (z is null) return "none";
        var g = GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(z.GlobalPosition + Vector3.Up * 0.5f, z.GlobalPosition + Vector3.Down * 30, WorldGen.LayerWorld));
        var above = g.Count > 0 ? z.GlobalPosition.Y - ((Vector3)g["position"]).Y : 99;
        return FormattableString.Invariant($"state={z.State} legHits={z.LegHits} run={z.RunSpeed:0.00} health={z.Health:0} above={above:0.00} lastZone={DebugLastZombieZone} loot={DebugZombieLoot}");
    }
    bool _noLoot;

    public string DebugState(int peer)
    {
        var dead = _zombies.Values.Count(z => z.State == ZombieState.Dead);
        var p = _players.GetValueOrDefault(peer);
        return $"players={_players.Count} infectedDead={dead} zombieHits={DebugZombieHits} fires={DebugFires} health={p?.Health:0.0} alive={p?.Alive} corpses={_corpses.Count}";
    }

    public Vector3? DebugNearestZombie(Vector3 from) =>
        _zombies.Values.Where(z => z.State != ZombieState.Dead).OrderBy(z => z.GlobalPosition.DistanceTo(from)).Select(z => (Vector3?)z.GlobalPosition).FirstOrDefault();

    /// <summary>Test hook: puts a common infected <paramref name="distance"/> metres in front of a player.</summary>
    public Vector3? DebugZombieInFront(int peer, float distance)
    {
        if (!_players.TryGetValue(peer, out var p)) return null;
        var forward = new Vector3(-Mathf.Sin(p.Yaw), 0, -Mathf.Cos(p.Yaw));
        var pos = _world.Ground(p.Pos.X + forward.X * distance, p.Pos.Z + forward.Z * distance);
        var z = Zombie.Create(_nextZombieId++, ZombieKind.Common, pos + Vector3.Up * 0.05f);
        _zombies[z.Id] = z;
        AddChild(z);
        return pos;
    }

    /// <summary>Test hook: a common infected at a world position.</summary>
    public void DebugZombieAt(Vector3 pos)
    {
        var z = Zombie.Create(_nextZombieId++, ZombieKind.Common, pos + Vector3.Up * 0.05f);
        _zombies[z.Id] = z;
        AddChild(z);
    }

    /// <summary>
    /// Test hook: shots it takes to kill each kind of infected in each body part (through the real hit code), the
    /// zones a few sample impacts are classified as, and the player shot counts.
    /// </summary>
    public string DebugShotTest(int peer)
    {
        if (!_players.TryGetValue(peer, out var p)) return "no player";
        _noLoot = true;
        try { return ShotTable(p); } finally { _noLoot = false; }
    }

    string ShotTable(ServerPlayer p)
    {
        var parts = new List<string>();
        foreach (var kind in new[] { ZombieKind.Common, ZombieKind.Runner, ZombieKind.Military, ZombieKind.Brute })
            foreach (var zone in new[] { ItemRules.HitZone.Head, ItemRules.HitZone.Body, ItemRules.HitZone.Limb })
            {
                var z = Zombie.Create(_nextZombieId++, kind, p.Pos + new Vector3(0, -50, 0));
                _zombies[z.Id] = z;
                AddChild(z);
                var shots = 0;
                while (z.State != ZombieState.Dead && shots < 50) { ShootZombie(z, zone, z.GlobalPosition, p, 1f / ItemRules.ShotsToKill(zone, false)); shots++; }
                parts.Add($"{kind}/{zone}={shots}");
                _zombies.Remove(z.Id);
                z.QueueFree();
            }
        foreach (var zone in new[] { ItemRules.HitZone.Head, ItemRules.HitZone.Body, ItemRules.HitZone.Limb })
        {
            double health = 100;
            var shots = 0;
            while (health > 0 && shots < 50) { health -= 100f / ItemRules.ShotsToKill(zone, true) + 0.01f; shots++; }
            parts.Add($"Player/{zone}={shots}");
        }
        // Per gun, unarmoured player at 20 m: shots to kill in the body / limbs, and the head with and without a helmet.
        foreach (var id in new[] { "pistol_vk9", "smg_rook", "rifle_ranger", "rifle_akm", "rifle_mosin", "sniper_longwatch", "shotgun_tactical" })
        {
            var gw = ItemRules.Weapons[id];
            int Count(ItemRules.HitZone zone, bool helmet, float dist)
            {
                var n = gw.Pellets > 1 ? gw.Pellets : 1;
                float hp = 100; var c = 0;
                while (hp > 0 && c < 60) { hp -= ItemRules.PlayerDamage(gw, zone, n, dist, helmet, 0); c++; }
                return c;
            }
            parts.Add($"{id}: body={Count(ItemRules.HitZone.Body, false, 20)} limb={Count(ItemRules.HitZone.Limb, false, 20)} head={Count(ItemRules.HitZone.Head, false, 20)} headHelmet={Count(ItemRules.HitZone.Head, true, 20)} body3m={Count(ItemRules.HitZone.Body, false, 3)}");
        }
        var fwd = new Vector3(0, 0, -1);
        parts.Add($"zones: head={Zone(new Vector3(0, 1.6f, 0.2f), Vector3.Zero, 1.45f, fwd)} chest={Zone(new Vector3(0.05f, 1.2f, 0.35f), Vector3.Zero, 1.45f, fwd)}" +
                  $" arm={Zone(new Vector3(0.3f, 1.2f, 0.15f), Vector3.Zero, 1.45f, fwd)} leg={Zone(new Vector3(0.1f, 0.5f, 0.3f), Vector3.Zero, 1.45f, fwd)}");
        return string.Join(" ", parts);
    }

    /// <summary>Test hook: a crate whose item id starts with <paramref name="prefix"/> (asks the backend crate by crate).</summary>
    public async Task<(Vector3 Pos, string Item)?> DebugFindLoot(string prefix, int limit = 400)
    {
        foreach (var (cid, l) in _loot.Where(l => l.Value.Item != "").Take(limit).ToList())
        {
            try
            {
                var c = await _api.Container(cid);
                if (c.Items.FirstOrDefault(i => i.DefinitionId.StartsWith(prefix)) is { } it) return (l.Pos, it.DefinitionId);
            }
            catch (BackendException) { }
        }
        return null;
    }

    /// <summary>Test hook: what the player wears and the resulting warmth/protection.</summary>
    public string DebugLook(int peer) => _players.TryGetValue(peer, out var p) ? p.Look : "";
    public string DebugWorn(int peer) => _players.TryGetValue(peer, out var p)
        ? $"worn=[{string.Join(", ", p.Worn.Select(w => $"{w.Key}:{p.Items.FirstOrDefault(i => i.Id == w.Value)?.DefinitionId}"))}] warmth={p.Warmth:0.00} armor={p.Armor:0.00} temp={p.Temp:0.00} model={p.Model}"
        : "(no player)";

    /// <summary>Carry limit as the server and the backend see it (tests).</summary>
    public async Task<string> DebugCapacity(int peer)
    {
        if (!_players.TryGetValue(peer, out var p)) return "no player";
        var c = await _api.Container(p.Inventory);
        return $"back={p.BackDef ?? "-"} server={p.InvMaxWeight:0}kg/{p.InvMaxSlots} backend={c.MaxWeight:0}kg/{c.MaxSlots} carrying={c.CurrentWeight:0.0}kg/{p.Items.Count}";
    }

    public void DebugSetRole(int peer, string role)
    {
        if (_players.TryGetValue(peer, out var p)) p.Role = role;
    }

    public void DebugWeather(string? mode) { _wxForced = mode; _nextClock = 0; }
    public void DebugSetHour(float hour) { _staffClock = true; _hour = hour; _nextClock = 0; }

    /// <summary>Test hook: pays for and hands an item to the player (through the real trader purchase).</summary>
    public async Task<bool> DebugGive(int peer, string def)
    {
        if (!_players.TryGetValue(peer, out var p)) return false;
        try
        {
            await _api.DevGive(p.CharacterId, def);
        }
        catch (BackendException e) { GD.Print("[server] give failed: " + e.Message); return false; }
        await RefreshInventory(p);
        SendInventory(p);
        SendPrivate(p);
        return true;
    }

    /// <summary>Test hook: the effect kind of the last shot (20+ loud, 40+ suppressed) and its zombie hearing radius.</summary>
    public int DebugLastShotKind { get; private set; }
    public string DebugLastShotHit = "";
    public void DebugFire(int peer, Vector3 dir)
    {
        if (!_players.TryGetValue(peer, out var p)) return;
        p.NextFire = 0;
        DebugLastShotKind = 0;
        OnFire(peer, p.Pos + Vector3.Up * 1.6f, dir);
    }
    public void DebugFireFrom(int peer, Vector3 origin, Vector3 dir)
    {
        if (!_players.TryGetValue(peer, out var p)) return;
        p.NextFire = 0;
        OnFire(peer, origin, dir);
    }
    public string DebugItemMeta(int peer, string def) => _players.TryGetValue(peer, out var p)
        ? string.Join(";", p.Items.Where(i => i.DefinitionId == def).Select(i => i.Metadata ?? "-")) : "";

    public string DebugAdminState(int peer) => _players.TryGetValue(peer, out var p)
        ? FormattableString.Invariant($"role={p.Role} noclip={p.Noclip} invisible={p.Invisible} pos=({p.Pos.X:0},{p.Pos.Z:0})")
        : "(no player)";

    public void DebugInvincible(int peer, bool on)
    {
        if (_players.TryGetValue(peer, out var p)) p.Invincible = on;
    }

    public void DebugHeal(int peer)
    {
        if (_players.TryGetValue(peer, out var p) && p.Alive) { p.Health = 100; p.Bleeding = 0; p.LegFracture = false; SendPrivate(p); }
    }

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
        // After a server-side teleport, position updates the client sent before it got there are stale: taking them
        // put the player back at the old spot (and once the grace ran out the speed check pinned them there).
        if (p.PendingTeleport is { } tpTo)
        {
            if (new Vector2(pos.X - tpTo.X, pos.Z - tpTo.Z).Length() < 25)
            {
                p.PendingTeleport = null;
                p.TeleportGraceUntil = Math.Max(p.TeleportGraceUntil, _now + 2);
                p.LastMoveAt = _now;
            }
            else if (_now < p.PendingTeleportUntil)
            {
                // Still on the way: remind the client every so often in case it missed the correction.
                if (_now - p.LastMoveAt > 1.5) { _net.RpcId(peer, GameNet.MethodName.Correct, tpTo); p.LastMoveAt = _now; }
                return;
            }
            else p.PendingTeleport = null;
        }
        var dt = Math.Max(_now - p.LastMoveAt, 0.016);
        var horizontal = new Vector2(pos.X - p.Pos.X, pos.Z - p.Pos.Z).Length();
        var maxSpeed = p.Vehicle != 0 ? 75.0 : 11.0; // sprint ≈ 6.5 m/s, plus slack for jitter; cars much faster
        if (!p.Noclip && _now > p.TeleportGraceUntil && horizontal > maxSpeed * dt + 1.5)
        {
            _net.RpcId(peer, GameNet.MethodName.Correct, p.Pos);
            return;
        }
        p.Pos = pos;
        p.Yaw = yaw;
        p.Pitch = pitch;
        p.Sprint = (flags & 1) != 0 && p.Stamina > 1 && !p.LegFracture;
        p.Crouch = (flags & 2) != 0;
        p.Aim = (flags & 4) != 0;
        p.Prone = (flags & 8) != 0;
        p.Airborne = (flags & 16) != 0;
        p.Vault = (flags & 32) != 0;
        p.LastMoveAt = _now;
        ShapeHitbox(p);
        p.Hitbox.GlobalPosition = pos;
        p.Hitbox.Rotation = new Vector3(0, p.Prone ? yaw : 0, 0);
    }

    /// <summary>The hitbox follows the stance: a standing or crouched capsule, or one lying along the facing when prone.</summary>
    static void ShapeHitbox(ServerPlayer p)
    {
        var stance = p.Prone ? 2 : p.Crouch ? 1 : 0;
        if (stance == p.HitboxStance || p.Hitbox.GetChildCount() == 0 || p.Hitbox.GetChild(0) is not CollisionShape3D cs) return;
        p.HitboxStance = stance;
        cs.Shape = stance switch
        {
            2 => new CapsuleShape3D { Radius = 0.3f, Height = 1.8f },
            1 => new CapsuleShape3D { Radius = 0.35f, Height = 1.3f },
            _ => new CapsuleShape3D { Radius = 0.35f, Height = 1.8f },
        };
        // Prone: the capsule's axis lies along -Z (the facing), centred on the player, just above the ground.
        cs.Transform = stance == 2 ? new Transform3D(new Basis(Vector3.Right, Mathf.Pi / 2), new Vector3(0, 0.3f, 0)) : new Transform3D(Basis.Identity, new Vector3(0, stance == 1 ? 0.65f : 0.9f, 0));
    }

    /// <summary>Body part of a player hit: by height when standing or crouched, along the body when lying down.</summary>
    static ItemRules.HitZone PlayerZone(Vector3 at, ServerPlayer v, Vector3 shotDir)
    {
        if (v.Prone)
        {
            var local = (at - v.Pos).Rotated(Vector3.Up, -v.Yaw);
            var along = -local.Z;                       // towards the head
            if (along > 0.55f) return ItemRules.HitZone.Head;
            if (along < -0.2f || Mathf.Abs(local.X) > 0.27f) return ItemRules.HitZone.Limb;
            return ItemRules.HitZone.Body;
        }
        if (v.Crouch)
        {
            var dy = at.Y - v.Pos.Y;
            if (dy >= 0.98f) return ItemRules.HitZone.Head;
            if (dy < 0.5f) return ItemRules.HitZone.Limb;
            var flat = new Vector3(shotDir.X, 0, shotDir.Z);
            if (flat.LengthSquared() > 1e-4f && Mathf.Abs((at - v.Pos).Dot(new Vector3(-flat.Z, 0, flat.X).Normalized())) > 0.24f) return ItemRules.HitZone.Limb;
            return ItemRules.HitZone.Body;
        }
        return Zone(at, v.Pos, 1.45f, shotDir);
    }

    /// <summary>Test hook for the stance zones.</summary>
    public static ItemRules.HitZone DebugPlayerZone(Vector3 at, Vector3 pos, float yaw, bool crouch, bool prone, Vector3 dir) =>
        PlayerZone(at, new ServerPlayer { Pos = pos, Yaw = yaw, Crouch = crouch, Prone = prone }, dir);

    // ------------------------------------------------------------------ combat

    /// <param name="hintZombie">The infected the shooter's own client saw the round strike (-1: none; -2: no client
    /// judgement, the server traces the infected too). Infected are judged on the client's animated bodies, which is
    /// what the shooter aimed at; the server checks the claim is plausible (near that infected, nothing solid between).</param>
    public void OnFire(int peer, Vector3 origin, Vector3 dir, int hintZombie = -2, Vector3 hintAt = default, int hintZone = 0)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || _now < p.ReloadUntil) return;
        var w = p.Weapon;
        if (_now < p.NextFire) return;
        if ((origin - (p.Pos + Vector3.Up * 1.6f)).Length() > 1.5f) return;           // origin must be the player's eye
        if (_world.InSafeZone(p.Pos))
        {
            if (_now >= p.NextFire) Notice(p, "Armas não podem ser usadas na Zona Segura.");
            p.NextFire = _now + 1.5;
            return;
        }
        dir = dir.Normalized();
        DebugFires++;
        p.NextFire = _now + w.SecondsPerShot * (p.ArmFracture ? 1.4 : 1);

        if (w.Mode != FireMode.Melee)
        {
            var item = p.EquippedItem!;
            var mag = Mag(p, item);
            if (mag <= 0) { _net.RpcId(peer, GameNet.MethodName.Effect, 9, origin, origin); return; } // dry click
            p.Mags[item.Id] = mag - 1;
        }

        if (w.Mode == FireMode.Melee)
        {
            MeleeSwing(p, w, origin, dir);
            _net.Rpc(GameNet.MethodName.Effect, 6, origin, origin + dir * w.Range);
            return;
        }

        // 20+ = gunshot with a recorded sound per weapon (see ItemRules.GunSounds).
        // 40+ = the same weapon with a suppressor: a muffled crack that carries a fraction of the distance.
        var suppressed = w.Mode != FireMode.Melee && ItemRules.Suppressed(p.EquippedItem?.Metadata);
        var kind = (suppressed ? 40 : 20) + ItemRules.GunSoundIndex(w.ItemId);
        var space = GetWorld3D().DirectSpaceState;
        var endPoint = origin + dir * w.Range;
        var shotZombies = new Dictionary<Zombie, (ItemRules.HitZone Zone, Vector3 At, int N)>();
        var shotPlayers = new Dictionary<ServerPlayer, (ItemRules.HitZone Zone, Vector3 At, Vector3 Dir, int N)>();
        var shotVehicles = new Dictionary<ServerVehicle, bool>();
        for (var i = 0; i < w.Pellets; i++)
        {
            var d = (dir + new Vector3(_rng.RandfRange(-1, 1), _rng.RandfRange(-1, 1), _rng.RandfRange(-1, 1)) * w.Spread * (p.Sprint ? 2.5f : 1f) * ItemRules.HipSpreadFactor(p.HeldWeapon)).Normalized();
            var mask = WorldGen.LayerWorld | HitboxLayer | (hintZombie == -2 ? Zombie.Layer : 0u);
            var exclude = new Godot.Collections.Array<Rid> { p.Hitbox.GetRid() };
            var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(origin, origin + d * w.Range, mask, exclude));
            // Window glass: every hit cracks the pane and stops the bullet; the third shatters it and that bullet
            // (and every later one) carries on through the empty frame.
            var glassHit = false;
            for (var pass = 0; pass < 4 && WorldGen.WindowFromHit(hit) is var wid && wid >= 0; pass++)
            {
                var gat = (Vector3)hit["position"];
                if (!HitGlass(wid, gat, d)) { glassHit = true; break; }
                hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(gat + d * 0.09f, origin + d * w.Range, mask, exclude));
            }
            // Vehicles stop bullets (their bodies are not physics objects on the server: boxes tested here).
            var hitT = hit.Count == 0 ? w.Range : origin.DistanceTo((Vector3)hit["position"]);
            if (w.Mode != FireMode.Melee) ShotExplosives(origin, d, RayVehicle(origin, d, hitT) is { } vx ? vx.T : hitT, w.Damage, p);
            if (RayVehicle(origin, d, hitT) is { } vh)
            {
                var vat = origin + d * vh.T;
                if (i == 0) endPoint = vat;
                shotVehicles[vh.V] = shotVehicles.GetValueOrDefault(vh.V) || vh.Front;
                _net.Rpc(GameNet.MethodName.Effect, 3, vat, -d);
                continue;
            }
            if (hit.Count == 0) { if (i == 0) endPoint = origin + d * w.Range; continue; }
            var at = (Vector3)hit["position"];
            if (i == 0) { endPoint = at; DebugLastShotHit = $"{hit["collider"].As<Node>()?.Name} at {origin.DistanceTo(at):0.0} m"; }
            var collider = hit["collider"].As<Node>();
            if (collider is Zombie z)
            {
                var zone = Zone(at, z.GlobalPosition, z.HeadHeight, d);
                shotZombies[z] = shotZombies.TryGetValue(z, out var prev) ? (zone < prev.Zone ? zone : prev.Zone, zone < prev.Zone ? at : prev.At, prev.N + 1) : (zone, at, 1);
            }
            else if (collider is StaticBody3D sb && sb.HasMeta("peer") && _players.TryGetValue(sb.GetMeta("peer").AsInt32(), out var victim))
            {
                var zone = PlayerZone(at, victim, d);
                shotPlayers[victim] = shotPlayers.TryGetValue(victim, out var prev) ? (zone < prev.Zone ? zone : prev.Zone, zone < prev.Zone ? at : prev.At, d, prev.N + 1) : (zone, at, d, 1);
            }
            else if (w.Mode != FireMode.Melee && !glassHit) _net.Rpc(GameNet.MethodName.Effect, 3, at, (Vector3)hit["normal"]);
        }
        if (hintZombie >= 0 && _zombies.TryGetValue(hintZombie, out var hz) && hz.State != ZombieState.Dead && PlausibleHit(hz, origin, hintAt, w))
        {
            // Shot pellets: those of this blast that pass close to the point seen hit.
            var n = 1;
            if (w.Pellets > 1)
            {
                n = 0;
                var aim = (hintAt - origin).Normalized();
                var dist = origin.DistanceTo(hintAt);
                for (var i = 0; i < w.Pellets; i++)
                {
                    var d = (aim + new Vector3(_rng.RandfRange(-1, 1), _rng.RandfRange(-1, 1), _rng.RandfRange(-1, 1)) * w.Spread * ItemRules.HipSpreadFactor(p.HeldWeapon)).Normalized();
                    if ((origin + d * dist).DistanceTo(hintAt) < 0.3f) n++;
                }
                n = Math.Max(n, 1);
            }
            var zone = hintZone switch { 0 => ItemRules.HitZone.Head, 1 => ItemRules.HitZone.Body, 2 => ItemRules.HitZone.Limb, _ => ItemRules.HitZone.Leg };
            shotZombies[hz] = (zone, hintAt, n);
            endPoint = hintAt;
            DebugLastShotHit = $"infected {hintZombie} ({zone}) at {origin.DistanceTo(hintAt):0.0} m";
        }
        foreach (var (z, hitZ) in shotZombies) ShootZombie(z, hitZ.Zone, hitZ.At, p, ItemRules.ZombieShare(w, hitZ.Zone, hitZ.N, origin.DistanceTo(hitZ.At)));
        foreach (var (veh, front) in shotVehicles) DamageVehicle(veh, (front ? 1f : 0.25f) / VehicleSpecs.Get(veh.Type).FrontShots + 0.0001f);
        foreach (var (victim, hitP) in shotPlayers)
        {
            // The gun's own damage: head shots kill unless a helmet stops them, vests soften body hits.
            var damage = ItemRules.PlayerDamage(w, hitP.Zone, hitP.N, origin.DistanceTo(hitP.At), victim.Helmet, victim.BodyArmor)
                         * (float)_settings.PvpDamageMultiplier;
            if (hitP.Zone == ItemRules.HitZone.Head && victim.Helmet && !ItemRules.PiercesHelmet(w))
                _net.RpcId(victim.Peer, GameNet.MethodName.Notice, "O capacete segurou o tiro!");
            DamagePlayer(victim, damage, $"Morto por {p.Name}", p.CharacterId, hitP.At - origin, ignoreArmor: true);
            _net.Rpc(GameNet.MethodName.Effect, 2, hitP.At, -hitP.Dir);
            _net.RpcId(p.Peer, GameNet.MethodName.Effect, victim.Alive ? 10 : 11, hitP.At, hitP.At);
            if (hitP.Zone == ItemRules.HitZone.Head && !victim.Alive) _net.RpcId(p.Peer, GameNet.MethodName.Notice, "Tiro na cabeça");
        }
        _net.Rpc(GameNet.MethodName.Effect, kind, origin, endPoint);
        DebugLastShotKind = kind;
        if (w.Mode != FireMode.Melee)
            foreach (var z in _zombies.Values)
                if (z.GlobalPosition.DistanceTo(origin) < (suppressed ? 18 : w.Damage >= 80 || w.Pellets > 1 ? 220 : w.ItemId.StartsWith("pistol") ? 110 : 160)) z.Hear(origin, _now);
        SendPrivate(p);
    }

    /// <summary>
    /// Melee: hits the closest target within reach inside a 45° cone in front of the attacker (with line of sight),
    /// instead of a thin ray. Forgiving like real close combat and consistent in first and third person.
    /// </summary>
    void MeleeSwing(ServerPlayer p, WeaponDef w, Vector3 eye, Vector3 dir)
    {
        var flatDir = new Vector3(dir.X, 0, dir.Z).Normalized();
        var reach = w.Range + 0.5f;
        var space = GetWorld3D().DirectSpaceState;
        Node3D? best = null;
        var bestDist = float.MaxValue;
        Vector3 bestPoint = default;

        void Consider(Node3D target, Vector3 feet, float height)
        {
            var chest = feet + Vector3.Up * height * 0.7f;
            var to = chest - eye;
            var flat = new Vector3(to.X, 0, to.Z);
            var dist = flat.Length();
            if (dist > reach || Mathf.Abs(to.Y) > 1.8f) return;
            if (dist > 0.4f && flat.Normalized().Dot(flatDir) < Mathf.Cos(Mathf.DegToRad(45))) return;
            var los = space.IntersectRay(PhysicsRayQueryParameters3D.Create(eye, chest, WorldGen.LayerWorld));
            if (los.Count > 0) return;
            if (dist < bestDist) { bestDist = dist; best = target; bestPoint = chest; }
        }

        foreach (var z in _zombies.Values)
            if (z.State != ZombieState.Dead) Consider(z, z.GlobalPosition, z.HeadHeight + 0.2f);
        foreach (var o in _players.Values)
            if (o.Alive && o.Peer != p.Peer) Consider(o.Hitbox, o.Pos, 1.8f);

        if (best is Zombie hitZombie) DamageZombie(hitZombie, w, bestPoint, p);
        else if (best is StaticBody3D sb && sb.HasMeta("peer") && _players.TryGetValue(sb.GetMeta("peer").AsInt32(), out var victim))
        {
            DamagePlayer(victim, w.Damage * (float)_settings.PvpDamageMultiplier, $"Morto por {p.Name}", p.CharacterId, bestPoint - eye);
            _net.Rpc(GameNet.MethodName.Effect, 2, bestPoint, Vector3.Up);
            _net.RpcId(p.Peer, GameNet.MethodName.Effect, victim.Alive ? 10 : 11, bestPoint, bestPoint);
        }
    }

    /// <summary>
    /// Body part hit: head above the neck line; legs and feet low; arms and hands on the flanks, i.e. far to the side
    /// of the bullet's path through the body (every hit lands on the capsule's surface, so the side offset is what
    /// tells a torso hit from one on the arm held beside it).
    /// </summary>
    static ItemRules.HitZone Zone(Vector3 at, Vector3 feet, float headHeight, Vector3 shotDir)
    {
        var dy = at.Y - feet.Y;
        if (dy >= headHeight) return ItemRules.HitZone.Head;
        if (dy < 0.85f) return ItemRules.HitZone.Leg;
        var flat = new Vector3(shotDir.X, 0, shotDir.Z);
        if (flat.LengthSquared() > 1e-4f)
        {
            var side = new Vector3(-flat.Z, 0, flat.X).Normalized();
            if (Mathf.Abs((at - feet).Dot(side)) > 0.22f) return ItemRules.HitZone.Limb;
        }
        return ItemRules.HitZone.Body;
    }

    /// <summary>A client's "I hit that infected there": within the gun's reach, close to where the server has the
    /// body (it is drawn a moment behind), and nothing solid between the muzzle and the point.</summary>
    bool PlausibleHit(Zombie z, Vector3 origin, Vector3 at, WeaponDef w)
    {
        if (origin.DistanceTo(at) > w.Range + 1) return false;
        var rel = at - z.GlobalPosition;
        if (new Vector2(rel.X, rel.Z).Length() > 2.2f || rel.Y < -0.6f || rel.Y > 2.8f) return false;
        var back = (origin - at).Normalized() * 0.25f;
        var los = GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(origin, at + back, WorldGen.LayerWorld));
        return los.Count == 0;
    }

    /// <summary>Last zone a shot landed on an infected (tests).</summary>
    public ItemRules.HitZone DebugLastZombieZone;

    void ShootZombie(Zombie z, ItemRules.HitZone zone, Vector3 at, ServerPlayer by, float share)
    {
        if (z.State == ZombieState.Dead) return;
        DebugZombieHits++;
        DebugLastZombieZone = zone;
        if (zone == ItemRules.HitZone.Leg) z.LegHits++;
        z.Health -= Zombie.MaxHealth(z.Kind) * share + 0.01f;
        z.Hear(by.Pos, _now);
        z.Stagger(_now, 0.25, (z.GlobalPosition - by.Pos) with { Y = 0 });
        _net.Rpc(GameNet.MethodName.Effect, 2, at, Vector3.Up);
        if (z.Health <= 0)
        {
            z.Kill(_now);
            if (!_noLoot) _ = ZombieLoot(z);
            _net.RpcId(by.Peer, GameNet.MethodName.Effect, 11, at, at);
            if (zone == ItemRules.HitZone.Head) _net.RpcId(by.Peer, GameNet.MethodName.Notice, "Tiro na cabeça");
        }
        else _net.RpcId(by.Peer, GameNet.MethodName.Effect, 10, at, at);
    }

    /// <summary>Last zone hit, for tests.</summary>
    public static ItemRules.HitZone DebugZone(Vector3 at, Vector3 feet, float head, Vector3 dir) => Zone(at, feet, head, dir);

    static float Region(float heightAboveFeet, float head) =>
        heightAboveFeet >= head ? ItemRules.HeadshotMultiplier : heightAboveFeet < 0.85f ? ItemRules.LimbMultiplier : 1f;

    void DamageZombie(Zombie z, WeaponDef w, Vector3 at, ServerPlayer by)
    {
        if (z.State == ZombieState.Dead) return;
        DebugZombieHits++;
        var mult = Region(at.Y - z.GlobalPosition.Y, z.HeadHeight);
        z.Health -= w.Damage * mult;
        z.Hear(by.Pos, _now);
        z.Stagger(_now, w.Mode == FireMode.Melee ? 0.5 : 0.25, (z.GlobalPosition - by.Pos) with { Y = 0 });
        _net.Rpc(GameNet.MethodName.Effect, 2, at, Vector3.Up);
        if (z.Health <= 0)
        {
            z.Kill(_now);
            _ = ZombieLoot(z);
            _net.RpcId(by.Peer, GameNet.MethodName.Effect, 11, at, at);
            if (mult > 1) _net.RpcId(by.Peer, GameNet.MethodName.Notice, "Tiro na cabeça");
        }
        else _net.RpcId(by.Peer, GameNet.MethodName.Effect, 10, at, at);
    }

    void DamagePlayer(ServerPlayer p, float amount, string cause, Guid? attacker, Vector3 dir, bool ignoreArmor = false)
    {
        if (!p.Alive || p.Invincible || amount <= 0) return;
        if (_world.InSafeZone(p.Pos) && cause != "Teste automatizado") return;   // nobody gets hurt in the safe zone
        if (!ignoreArmor) amount *= (float)(1 - p.Armor);
        p.Health -= amount;
        _net.RpcId(p.Peer, GameNet.MethodName.Hurt, amount, dir);
        if (p.Health <= 0) _ = Die(p, cause, attacker);
        else SendPrivate(p);
    }

    /// <summary>
    /// Rounds in a gun's magazine. A gun this server has not seen loaded before (found in loot, on the ground, in a
    /// corpse) comes with 5 to 30 rounds in it, limited to what its magazine holds; the count is fixed per gun.
    /// </summary>
    int Mag(ServerPlayer p, ItemDto item)
    {
        if (p.Mags.TryGetValue(item.Id, out var n)) return n;
        if (!ItemRules.Weapons.TryGetValue(item.DefinitionId, out var w) || w.Mode == FireMode.Melee) return 0;
        if (!_foundRounds.TryGetValue(item.Id, out n))
        {
            var h = BitConverter.ToUInt32(item.Id.ToByteArray(), 0);
            n = Math.Min(w.Magazine, 5 + (int)(h % 26));
            _foundRounds[item.Id] = n;
        }
        p.Mags[item.Id] = n;
        return n;
    }

    /// <summary>Test hook: rounds a found gun of this id would hold.</summary>
    public int DebugFoundRounds(ItemDto item) => Mag(new ServerPlayer(), item);

    readonly Dictionary<Guid, int> _foundRounds = new();

    /// <summary>Spawn ready to fight: equip the best firearm in the inventory (the starter pistol) and load its
    /// magazine from the ammo carried (the rounds are consumed from the inventory through the backend).</summary>
    async Task AutoArm(ServerPlayer p)
    {
        if (p.Equipped is not null) return;
        var gun = p.Items.Where(i => ItemRules.Weapons.TryGetValue(i.DefinitionId, out var w) && w.Mode != FireMode.Melee)
            .OrderByDescending(i => ItemRules.Weapons[i.DefinitionId].Damage).FirstOrDefault();
        if (gun is null) return;
        var w = ItemRules.Weapons[gun.DefinitionId];
        p.Equipped = gun.Id;
        var loaded = 0;
        try
        {
            foreach (var stack in p.Items.Where(i => i.DefinitionId == w.Ammo).ToList())
            {
                var take = Math.Min(w.Magazine - loaded, stack.Quantity);
                if (take <= 0) break;
                await _api.Consume(BackendClient.NewOp(), stack.Id, take, p.CharacterId);
                loaded += take;
            }
        }
        catch (BackendException e) { GD.PushWarning($"[server] auto-load failed: {e.Message}"); }
        p.Mags[gun.Id] = loaded;
        await RefreshInventory(p);
        SendInventory(p);
        SendPrivate(p);
    }

    public async void OnReload(int peer)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Busy) return;
        var w = p.Weapon;
        var item = p.EquippedItem;
        if (w.Mode == FireMode.Melee || item is null || _now < p.ReloadUntil) return;
        var current = Mag(p, item);
        var needed = w.Magazine - current;
        if (needed <= 0) return;
        var ammo = p.Items.Where(i => i.DefinitionId == w.Ammo).ToList();
        if (ammo.Count == 0) { Notice(p, "Sem munição compatível no inventário."); return; }
        // The weapon is out of action from the moment the reload starts (not only once the backend has answered).
        p.ReloadUntil = _now + w.ReloadSeconds;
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
        if (loaded == 0) { p.ReloadUntil = 0; return; }
        p.PendingMag = current + loaded;
        var id = w.ItemId;
        var kind = id.StartsWith("smg_") ? 1 : id.StartsWith("shotgun_") || id == "rifle_lever" ? 3
            : id is "rifle_mosin" or "rifle_mosin_pu" or "rifle_enfield" or "sniper_harrow" or "sniper_longwatch" or "sniper_chassis" ? 4
            : id.StartsWith("rifle_") || id.StartsWith("lmg_") ? 2 : 0;
        _net.Rpc(GameNet.MethodName.Effect, 7, p.Pos + Vector3.Up * 1.4f, new Vector3(kind, 0, 0));
        await RefreshInventory(p);
        SendInventory(p);
        SendPrivate(p);
    }

    // ------------------------------------------------------------------ items & containers

    public async void OnUseItem(int peer, string itemIdText)
    {
        if (itemIdText.StartsWith("detach:"))
        {
            var rest = itemIdText[7..].Split(':');
            await Accessory(peer, rest[0], attach: false, rest.Length > 1 ? rest[1] : null);
            return;
        }
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Busy || !Guid.TryParse(itemIdText, out var itemId)) return;
        var item = p.Items.FirstOrDefault(i => i.Id == itemId);
        if (item is null) return;
        if (ItemRules.Attachments.ContainsKey(item.DefinitionId)) { await Accessory(peer, itemIdText, attach: true); return; }
        if (item.DefinitionId == "veh_repairkit") { await RepairVehicle(p, item); return; }
        if (item.DefinitionId == "veh_fuelcan") { await RefuelVehicle(p, item); return; }
        if (StorageKinds.IsStorage(item.DefinitionId)) { await PlaceChest(p, item); return; }
        if (item.DefinitionId == "exp_c4") { await PlantC4(p, item); return; }
        if (ItemRules.Weapons.ContainsKey(item.DefinitionId)) { OnEquip(peer, itemIdText); return; }
        if (ItemRules.Clothing.TryGetValue(item.DefinitionId, out var cloth)) { ToggleWear(p, item, cloth); return; }
        if (!ItemRules.Consumables.TryGetValue(item.DefinitionId, out var fx)) { Notice(p, "Este item não pode ser usado assim."); return; }
        p.Busy = true;
        try
        {
            // Eating, drinking and treating wounds take time: the client plays the animation, the effect lands at the end.
            var duration = ConsumeSeconds(item.DefinitionId);
            _net.RpcId(peer, GameNet.MethodName.ConsumeStart, item.DefinitionId, duration);
            await ToSignal(GetTree().CreateTimer(duration), SceneTreeTimer.SignalName.Timeout);
            if (!_players.ContainsKey(peer) || !p.Alive || p.Items.All(i => i.Id != item.Id)) return;
            await _api.Consume(BackendClient.NewOp(), item.Id, 1, p.CharacterId);
            p.Health = Math.Clamp(p.Health + fx.Health, 0, 100);
            p.Hunger = Math.Clamp(p.Hunger + fx.Hunger, 0, 100);
            p.Thirst = Math.Clamp(p.Thirst + fx.Thirst, 0, 100);
            p.Energy = Math.Clamp(p.Energy + fx.Energy, 0, 100);
            p.Stamina = Math.Clamp(p.Stamina + fx.Stamina, 0, 100);
            p.Infection = Math.Clamp(p.Infection + fx.Infection, 0, 100);
            if (fx.CureFever && p.Fever > 0) { p.Fever = 0; p.Temp = Math.Min(p.Temp, 37.2); Notice(p, "A febre baixou. Você se sente melhor."); }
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

    /// <summary>
    /// Screws the suppressor onto the held weapon (or the first one that takes it), or unscrews it. Takes a couple of
    /// seconds like any handling; the backend keeps it in the weapon's metadata so it survives drops and deaths.
    /// </summary>
    /// <summary>Mounts an accessory on the gun in the hands (or the first gun it fits), or takes one off a gun.</summary>
    async Task Accessory(int peer, string idText, bool attach, string? token = null)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Busy || !Guid.TryParse(idText, out var id)) return;
        ItemDto? gun;
        ItemRules.AttachmentDef? att = null;
        if (attach)
        {
            var acc = p.Items.FirstOrDefault(i => i.Id == id);
            if (acc is null || !ItemRules.Attachments.TryGetValue(acc.DefinitionId, out att)) return;
            var a = att;
            bool Free(ItemDto g) => ItemRules.Fits(g.DefinitionId, a.Id) && !ItemRules.Tokens(g.Metadata).Any(t => ItemRules.ByToken(t)?.Slot == a.Slot);
            gun = p.Items.FirstOrDefault(i => i.Id == p.Equipped && Free(i)) ?? p.Items.FirstOrDefault(Free);
            if (gun is null)
            {
                Notice(p, p.Items.Any(i => ItemRules.Fits(i.DefinitionId, a.Id))
                    ? $"{a.Name}: a arma compatível já tem um acessório nesse encaixe. Tire o atual primeiro."
                    : $"{a.Name}: nenhuma arma compatível no inventário ({a.Hint}).");
                return;
            }
        }
        else
        {
            gun = p.Items.FirstOrDefault(i => i.Id == id && ItemRules.Tokens(i.Metadata).Any());
            if (gun is not null && token is not null && !ItemRules.Tokens(gun.Metadata).Contains(token)) gun = null;
        }
        if (gun is null) return;
        p.Busy = true;
        try
        {
            _net.RpcId(peer, GameNet.MethodName.Effect, 12, p.Pos, p.Pos);   // click of the thread / rail clamp
            await ToSignal(GetTree().CreateTimer(1.6), SceneTreeTimer.SignalName.Timeout);
            if (!_players.ContainsKey(peer) || !p.Alive) return;
            if (attach) await _api.Attach(BackendClient.NewOp(), gun.Id, id, p.CharacterId);
            else await _api.Detach(BackendClient.NewOp(), gun.Id, p.CharacterId, token);
            var name = attach ? att!.Name : token is null ? "Silenciador" : ItemRules.ByToken(token)?.Name ?? token;
            Notice(p, attach ? $"{name} acoplado: {gun.Name}" : $"{name} removido: {gun.Name}");
        }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
        await RefreshInventory(p);
        SendInventory(p);
        SendPrivate(p);
    }

    public static float ConsumeSeconds(string def) => def switch
    {
        var d when d.StartsWith("drink_") => 2.4f,
        var d when d.StartsWith("food_") => 3.0f,
        "med_bandage" => 3.5f,
        "med_splint" or "med_bloodbag" => 4.5f,
        _ => 2.0f,
    };

    public void OnEquip(int peer, string itemIdText)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive) return;
        // What is in the hands has to go somewhere: shoulder, holster, belt or a compartment with room.
        if (p.Equipped is { } held && !CanStow(p, held))
        {
            Notice(p, "Sem lugar para guardar a arma da mão (ombro/coldre ocupados e sem espaço). Largue algo antes.");
            SendInventory(p);
            return;
        }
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

    void ToggleWear(ServerPlayer p, ItemDto item, ClothingDef cloth)
    {
        if (p.Worn.TryGetValue(cloth.Slot, out var current) && current == item.Id)
        {
            if (!CanTakeOff(p, item.Id))
            {
                Notice(p, $"Sem espaço para tirar {item.Name}: esvazie os bolsos dele ou largue-o no chão.");
                SendInventory(p);
                return;
            }
            p.Worn.Remove(cloth.Slot);
            Notice(p, $"Tirou: {item.Name}");
        }
        else
        {
            var had = LayoutOf(p).Overflow.ToHashSet();
            p.Worn[cloth.Slot] = item.Id;
            Notice(p, $"Vestiu: {item.Name} ({ItemRules.SlotPt(cloth.Slot)})");
            _ = SpillOverflow(p, had);   // a smaller piece replaced a bigger one: what no longer fits falls
        }
        SendInventory(p);
        SendPrivate(p);
    }

    /// <summary>On joining or respawning, put on the best piece the character carries for each empty slot
    /// (what is worn is not persisted separately: carried clothes are dressed again on login).</summary>
    static void AutoDress(ServerPlayer p)
    {
        foreach (var group in p.Items.Where(i => ItemRules.Clothing.ContainsKey(i.DefinitionId))
                     .GroupBy(i => ItemRules.Clothing[i.DefinitionId].Slot))
        {
            if (p.Worn.ContainsKey(group.Key)) continue;
            var best = group.OrderByDescending(i => ItemRules.Clothing[i.DefinitionId].Warmth + ItemRules.Clothing[i.DefinitionId].Armor * 3).First();
            p.Worn[group.Key] = best.Id;
        }
    }

    bool CanReach(ServerPlayer p, Guid containerId, out string title)
    {
        title = "";
        // In reach and in sight: nothing is taken through a wall or a closed door.
        if (_loot.TryGetValue(containerId, out var l) && l.Pos.DistanceTo(p.Pos) < 3.2f && FloorSnap.Clear(this, p.Pos + Vector3.Up * 1.4f, l.Pos + Vector3.Up * 0.12f)) { title = "Esconderijo"; return true; }
        if (_corpses.TryGetValue(containerId, out var c) && c.Pos.DistanceTo(p.Pos) < 3.2f && FloorSnap.Clear(this, p.Pos + Vector3.Up * 1.4f, c.Pos + Vector3.Up * 0.25f)) { title = $"Corpo de {c.Name}"; return true; }
        return CanReachChest(p, containerId, out title);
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
            var chest = Chests.FirstOrDefault(x => x.Id == cid);
            _net.RpcId(p.Peer, GameNet.MethodName.ContainerContents, JsonSerializer.Serialize(new { id = cid, title, items = c.Items, slots = chest?.Spec.Slots ?? 0, maxKg = chest?.Spec.MaxKg ?? 0, kind = chest?.Kind }, Json));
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
        var before = p.Items.Select(i => i.Id).ToHashSet();
        try
        {
            await _api.Move(BackendClient.NewOp(), itemId, p.Inventory, p.CharacterId);
            await RefreshInventory(p);
            AutoDress(p);
            await ReturnOverflow(p, before, cid);
        }
        catch (BackendException e) { Notice(p, e.Code == "container_overweight" ? "Peso máximo atingido." : e.Message); }
        finally { p.Busy = false; }
        await AfterContainerChange(p, cid, title, dress: true);
    }

    readonly HashSet<int> _openDoors = new();
    readonly Dictionary<int, int> _glassHits = new();
    /// <summary>Test hook: window panes shot out.</summary>
    public int DebugGlassBroken;
    public const int GlassShots = 3;

    /// <summary>A bullet reaches window <paramref name="id"/>: true when the pane is (now) gone and the bullet goes on.</summary>
    bool HitGlass(int id, Vector3 at, Vector3 dir)
    {
        if (_world.BrokenWindows.Contains(id)) return true;
        var n = _glassHits[id] = _glassHits.GetValueOrDefault(id) + 1;
        if (n < GlassShots)
        {
            _net.Rpc(GameNet.MethodName.GlassCracked, id, at, dir);
            return false;
        }
        _world.BreakWindow(id);
        _glassHits.Remove(id);
        _net.Rpc(GameNet.MethodName.GlassBroken, id, at, dir);
        DebugGlassBroken++;
        return true;
    }

    /// <summary>E on a door: the server keeps the state (players must be next to it) and tells everyone.</summary>
    public void OnToggleDoor(int peer, int doorId)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || doorId < 0 || doorId >= _world.Doors.Count) return;
        if (_world.Doors[doorId].Center.DistanceTo(p.Pos + Vector3.Up) > 3.0f) return;
        var open = _openDoors.Add(doorId) || !_openDoors.Remove(doorId);
        if (_world.DoorNodes.TryGetValue(doorId, out var node)) node.SetOpen(open);
        _net.Rpc(GameNet.MethodName.DoorState, doorId, open);
    }

    /// <summary>E on an item lying on the ground: everything on that spot goes straight into the backpack.</summary>
    public async void OnPickUp(int peer, string containerText)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Busy) return;
        if (!Guid.TryParse(containerText, out var cid) || !_loot.TryGetValue(cid, out var spot)) return;
        if (spot.Pos.DistanceTo(p.Pos) > 3.2f) { Notice(p, "Muito longe."); return; }
        if (!FloorSnap.Clear(this, p.Pos + Vector3.Up * 1.4f, spot.Pos + Vector3.Up * 0.12f)) { Notice(p, "Não alcança: tem algo no caminho."); return; }
        p.Busy = true;
        try
        {
            var c = await _api.Container(cid);
            if (c.Items.Count == 0) { Notice(p, "Alguém pegou primeiro."); SetLoot(cid, null); return; }
            foreach (var it in c.Items)
            {
                if (!HasRoom(p, it.DefinitionId, it.Category))
                {
                    Notice(p, $"Sem espaço para {it.Name} ({Cargo.Size(it.DefinitionId, it.Category)} slots). Abra o inventário (Tab).");
                    break;
                }
                try
                {
                    await _api.Move(BackendClient.NewOp(), it.Id, p.Inventory, p.CharacterId);
                    Notice(p, it.Quantity > 1 ? $"Pegou: {it.Name} ×{it.Quantity}" : $"Pegou: {it.Name}");
                    await RefreshInventory(p);
                    AutoDress(p);
                }
                catch (BackendException e) { Notice(p, e.Code == "container_overweight" ? "Mochila cheia: peso máximo atingido." : e.Message); break; }
            }
            var after = await _api.Container(cid);
            SetLoot(cid, after.Items.FirstOrDefault());
        }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
        await RefreshInventory(p);
        AutoDress(p);
        SendInventory(p);
        SendPrivate(p);
    }

    // ------------------------------------------------------------------ inventory screen (drag and drop)

    readonly Dictionary<Guid, DateTime> _piles = new();   // dropped piles → when the backend despawns them (UTC)

    /// <summary>Wear / take off a piece of clothing (or hold / holster a weapon) explicitly.</summary>
    public void OnSetWorn(int peer, string itemText, bool on)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || !Guid.TryParse(itemText, out var id)) return;
        if (p.Items.FirstOrDefault(i => i.Id == id) is not { } item) return;
        if (ItemRules.Weapons.ContainsKey(item.DefinitionId))
        {
            if (on != (p.Equipped == id)) OnEquip(peer, itemText);
            return;
        }
        if (!ItemRules.Clothing.TryGetValue(item.DefinitionId, out var cloth)) { Notice(p, "Isso não é de vestir."); SendInventory(p); return; }
        var wearing = p.Worn.TryGetValue(cloth.Slot, out var current) && current == id;
        if (on != wearing) ToggleWear(p, item, cloth);
    }

    /// <summary>Take one item from the ground (a loot spot, a dropped pile or an open corpse), optionally straight onto the body.</summary>
    public async void OnPickUpItem(int peer, string containerText, string itemText, bool wear)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Busy || !Guid.TryParse(containerText, out var cid)) return;
        if (!CanReach(p, cid, out var title)) { Notice(p, "Muito longe."); return; }
        p.Busy = true;
        Guid? taken = null;
        try
        {
            var c = await _api.Container(cid);
            var it = Guid.TryParse(itemText, out var wanted) ? c.Items.FirstOrDefault(i => i.Id == wanted) : c.Items.FirstOrDefault();
            if (it is null) Notice(p, "Alguém pegou primeiro.");
            else if (!(wear && ItemRules.Weapons.ContainsKey(it.DefinitionId) && p.Equipped is null) && !HasRoom(p, it.DefinitionId, it.Category))
                Notice(p, $"Sem espaço para {it.Name} ({Cargo.Size(it.DefinitionId, it.Category)} slots).");
            else
            {
                taken = (await _api.Move(BackendClient.NewOp(), it.Id, p.Inventory, p.CharacterId)).MovedItemId;
                Notice(p, it.Quantity > 1 ? $"Pegou: {it.Name} ×{it.Quantity}" : $"Pegou: {it.Name}");
            }
        }
        catch (BackendException e) { Notice(p, e.Code == "container_overweight" ? "Mochila cheia: peso máximo atingido." : e.Status == 404 ? "Não há mais nada aqui." : e.Message); }
        finally { p.Busy = false; }
        await RefreshInventory(p);
        if (wear && taken is { } t && p.Items.FirstOrDefault(i => i.Id == t) is { } got)
        {
            if (ItemRules.Clothing.TryGetValue(got.DefinitionId, out var cl)) { p.Worn[cl.Slot] = t; Notice(p, $"Vestiu: {got.Name} ({ItemRules.SlotPt(cl.Slot)})"); }
            else if (ItemRules.Weapons.ContainsKey(got.DefinitionId)) p.Equipped = t;
        }
        SendInventory(p);
        SendPrivate(p);
        await RefreshSpot(cid);
        if (p.OpenContainer == cid) await SendContainer(p, cid, title);
    }

    /// <summary>Drop an item on the ground in front of the player (a pile anyone can pick up until it despawns).</summary>
    public async void OnDrop(int peer, string itemText)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Busy || !Guid.TryParse(itemText, out var id)) return;
        if (p.Items.FirstOrDefault(i => i.Id == id) is not { } item) return;
        var hadOverflow = LayoutOf(p).Overflow.ToHashSet();
        if (p.Equipped == id) p.Equipped = null;
        foreach (var slot in p.Worn.Where(w => w.Value == id).Select(w => w.Key).ToList()) p.Worn.Remove(slot);
        var forward = new Vector3(-Mathf.Sin(p.Yaw), 0, -Mathf.Cos(p.Yaw));
        // On whatever is really under the spot in front of the player (the terrain is not the floor in buildings, on roads or slabs).
        var pos = FloorSnap.Snap(this, new Vector3(p.Pos.X + forward.X * 0.7f, p.Pos.Y + 0.4f, p.Pos.Z + forward.Z * 0.7f), 0.6f, 3.5f);
        p.Busy = true;
        try
        {
            var r = await _api.Drop(BackendClient.NewOp(), id, new Vec3(pos.X, pos.Y, pos.Z), p.CharacterId);
            _loot[r.ContainerId] = (pos, item.DefinitionId, item.Name, 0);
            _piles[r.ContainerId] = r.ExpiresAt;
            _net.Rpc(GameNet.MethodName.GroundAdded, r.ContainerId.ToString(), pos, item.DefinitionId, item.Name);
            Notice(p, $"Largou: {item.Name}");
        }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
        await RefreshInventory(p);
        await SpillOverflow(p, hadOverflow);   // dropped a bag or jacket: what was inside and fits nowhere falls too
        SendInventory(p);
        SendPrivate(p);
    }

    /// <summary>Re-reads what lies on a ground spot and updates everyone's view of it.</summary>
    async Task RefreshSpot(Guid cid)
    {
        if (!_loot.ContainsKey(cid)) return;
        try { SetLoot(cid, (await _api.Container(cid)).Items.FirstOrDefault()); }
        catch (BackendException e) when (e.Status == 404) { SetLoot(cid, null); if (_piles.Remove(cid)) _loot.Remove(cid); }
        catch (BackendException) { }
    }

    /// <summary>Dropped piles the backend has despawned disappear for everyone.</summary>
    void ExpirePiles()
    {
        foreach (var (cid, at) in _piles.Where(p => p.Value <= DateTime.UtcNow).ToList())
        {
            _piles.Remove(cid);
            SetLoot(cid, null);
            _loot.Remove(cid);
        }
    }

    void SetLoot(Guid cid, ItemDto? top)
    {
        if (!_loot.TryGetValue(cid, out var l)) return;
        var item = top?.DefinitionId ?? "";
        var name = top?.Name ?? "";
        if (item == l.Item) return;
        _loot[cid] = l with { Item = item, Name = name };
        _net.Rpc(GameNet.MethodName.LootState, cid.ToString(), item, name);
    }

    public async void OnPut(int peer, string containerText, string itemText)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Busy) return;
        if (!Guid.TryParse(containerText, out var cid) || !Guid.TryParse(itemText, out var itemId)) return;
        if (p.OpenContainer != cid || !CanReach(p, cid, out var title)) { Notice(p, "Muito longe."); return; }
        var hadOverflow = LayoutOf(p).Overflow.ToHashSet();
        if (p.Equipped == itemId) p.Equipped = null;
        foreach (var slot in p.Worn.Where(w => w.Value == itemId).Select(w => w.Key).ToList()) p.Worn.Remove(slot);
        p.Busy = true;
        try { await _api.Move(BackendClient.NewOp(), itemId, cid, p.CharacterId); }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
        await RefreshInventory(p);
        await SpillOverflow(p, hadOverflow);
        await AfterContainerChange(p, cid, title);
    }

    async Task AfterContainerChange(ServerPlayer p, Guid cid, string title, bool dress = false)
    {
        await RefreshInventory(p);
        if (dress) AutoDress(p);   // clothes picked up go straight onto an empty slot
        SendInventory(p);
        SendPrivate(p);
        await SendContainer(p, cid, title);
        if (_loot.ContainsKey(cid))
        {
            try
            {
                var c = await _api.Container(cid);
                SetLoot(cid, c.Items.FirstOrDefault());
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
            if (p.Equipped is { } e && p.Items.All(i => i.Id != e)) p.Equipped = null;
            foreach (var slot in p.Worn.Where(w => p.Items.All(i => i.Id != w.Value)).Select(w => w.Key).ToList()) p.Worn.Remove(slot);
        }
        catch (BackendException e) { GD.PushWarning($"[server] inventory refresh failed: {e.Message}"); }
    }

    // ------------------------------------------------------------------ black market

    const float TraderReach = 4.5f;
    List<TraderPriceDto> _prices = [];
    Dictionary<string, string> _itemNames = new();
    double _pricesAt = -999;

    bool AtTrader(ServerPlayer p) => TraderOf(p) is not null;

    /// <summary>The trader the player stands at (nearest within reach), or null.</summary>
    TraderSpot? TraderOf(ServerPlayer p) => !p.Alive ? null
        : _world.Traders.Where(t => t.Pos.DistanceTo(p.Pos) < TraderReach).OrderBy(t => t.Pos.DistanceTo(p.Pos)).FirstOrDefault();

    /// <summary>Price at a trader: licensed merchants charge the legal markup on the black-market price.</summary>
    static long PriceAt(TraderSpot t, int basePrice) => t.Market == "legal" ? (long)Math.Ceiling(basePrice * LegalMarkup) : basePrice;
    public const double LegalMarkup = 1.5;   // same as the backend's EconomyService.LegalMarkup

    /// <summary>Whether this trader deals in the item (legal stalls only carry their own categories).</summary>
    bool Carries(TraderSpot t, string def) => t.Market != "legal" || t.Categories.Contains(_itemCats.GetValueOrDefault(def, ""));
    Dictionary<string, string> _itemCats = new();

    async Task<Dictionary<string, TraderPriceDto>> Prices()
    {
        if (_now - _pricesAt > 60 || _prices.Count == 0)
        {
            _prices = await _api.TraderPrices();
            if (_itemNames.Count == 0)
            {
                var defs = await _api.ItemDefinitions();
                _itemNames = defs.ToDictionary(d => d.Id, d => d.Name);
                _itemCats = defs.ToDictionary(d => d.Id, d => d.Category);
            }
            _pricesAt = _now;
        }
        return _prices.Where(x => x.Enabled).ToDictionary(x => x.ItemDefinitionId);
    }

    async Task SendTrader(ServerPlayer p)
    {
        if (TraderOf(p) is not { } trader) return;
        var prices = await Prices();
        var balance = await _api.Balance(p.AccountId);
        await RefreshInventory(p);
        var legal = trader.Market == "legal";
        var sell = legal ? [] : p.Items
            .Where(i => prices.TryGetValue(i.DefinitionId, out var pr) && pr.SellPrice > 0 && i.Id != p.Equipped && !p.Worn.ContainsValue(i.Id))
            .Select(i => new { id = i.Id, name = i.Name, qty = i.Quantity, price = (long)Math.Floor(prices[i.DefinitionId].SellPrice * Math.Max(0.1, i.Durability / 100)) })
            .ToList();
        var buy = prices.Values.Where(x => x.BuyPrice > 0 && Carries(trader, x.ItemDefinitionId)).OrderBy(x => x.BuyPrice)
            .Select(x => new { def = x.ItemDefinitionId, name = _itemNames.GetValueOrDefault(x.ItemDefinitionId, x.ItemDefinitionId) + (ItemRules.BagRoom.TryGetValue(x.ItemDefinitionId, out var room) ? $"  (+{room.Kg:0} kg, +{room.Slots} itens)" : ""), price = PriceAt(trader, x.BuyPrice) })
            .ToList();
        DebugTraderJson = JsonSerializer.Serialize(new { wallet = balance.Wallet, market = trader.Market, title = trader.Title, sell, buy }, Json);
        _net.RpcId(p.Peer, GameNet.MethodName.TraderData, DebugTraderJson);
    }

    /// <summary>Test hook: what each trader asks for the storage containers ("TITLE: id=price,…" per line).</summary>
    public async Task<string> DebugStorageOffers()
    {
        var prices = await Prices();
        var lines = _world.Traders.Select(t => t.Title + "|" + t.Market + ": " + string.Join(",", StorageKinds.All
            .Where(k => prices.TryGetValue(k.Id, out var pr) && pr.BuyPrice > 0 && Carries(t, k.Id))
            .Select(k => $"{k.Id}={PriceAt(t, prices[k.Id].BuyPrice)}")));
        return string.Join('\n', lines);
    }

    /// <summary>Last trader screen sent (tests).</summary>
    public string DebugTraderJson { get; private set; } = "";

    public async void OnTraderOpen(int peer)
    {
        if (!_players.TryGetValue(peer, out var p) || !AtTrader(p)) return;
        try { await SendTrader(p); }
        catch (BackendException e) { Notice(p, e.Message); }
    }

    public async void OnTraderSell(int peer, string itemText, int quantity)
    {
        if (!_players.TryGetValue(peer, out var p) || !AtTrader(p) || p.Busy || !Guid.TryParse(itemText, out var itemId)) return;
        if (TraderOf(p)!.Market == "legal") { Notice(p, "Comerciantes da zona segura não compram. Venda no mercado negro."); return; }
        if (itemId == p.Equipped || p.Worn.ContainsValue(itemId)) { Notice(p, "Guarde ou tire o item antes de vender."); return; }
        p.Busy = true;
        try
        {
            var r = await _api.Sell(BackendClient.NewOp(), p.CharacterId, itemId, Math.Max(1, quantity));
            p.Mags.Remove(itemId);
            Notice(p, $"Vendido por $ {r.Price:N0}.");
            await SendTrader(p);
            SendInventory(p);
        }
        catch (BackendException e) { Notice(p, e.Code == "not_buying" ? "O mercado não compra isso." : e.Message); }
        finally { p.Busy = false; }
    }

    public async void OnTraderBuy(int peer, string definitionId)
    {
        if (!_players.TryGetValue(peer, out var p) || TraderOf(p) is not { } trader || p.Busy) return;
        await Prices();
        if (!Carries(trader, definitionId)) { Notice(p, "Este comerciante não vende isso."); return; }
        try { _itemDefsCache ??= await _api.ItemDefinitions(); } catch (BackendException) { }
        if (!HasRoom(p, definitionId)) { Notice(p, $"Sem espaço no inventário ({Cargo.Size(definitionId, CategoryOf(definitionId))} slots)."); return; }
        p.Busy = true;
        try
        {
            var r = await _api.Buy(BackendClient.NewOp(), p.CharacterId, definitionId, 1, trader.Market == "legal" ? "legal" : null);
            Notice(p, $"Comprado por $ {r.Price:N0}.");
            await SendTrader(p);
            SendInventory(p);
        }
        catch (BackendException e) { Notice(p, e.Code == "insufficient_funds" ? "Dinheiro insuficiente." : e.Message); }
        finally { p.Busy = false; }
    }

    // ------------------------------------------------------------------ death

    async Task Die(ServerPlayer p, string cause, Guid? killer)
    {
        if (!p.Alive) return;
        if (p.Vehicle != 0) ReleaseVehicle(p);
        p.Alive = false;
        p.Health = 0;
        p.Equipped = null;
        p.Worn.Clear();
        p.Mags.Clear();
        p.Hitbox.CollisionLayer = 0;
        SendPrivate(p);
        _net.RpcId(p.Peer, GameNet.MethodName.Died, cause);
        try
        {
            await SaveState(p, force: true);
            var death = await _api.Die(BackendClient.NewOp(), p.CharacterId, killer, cause);
            _corpses[death.CorpseContainerId] = (p.Pos, p.Name, _now + 60 * 60, p.Model);
            _net.Rpc(GameNet.MethodName.CorpseAdded, death.CorpseContainerId.ToString(), p.Pos, p.Name, p.Model);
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
            p.Temp = c.BodyTemperature; p.Bleeding = 0; p.Infection = 0; p.Fever = 0; p.LegFracture = p.ArmFracture = false;
            p.Pos = spawn;
            p.TeleportGraceUntil = _now + 5;
            p.PendingTeleport = spawn; p.PendingTeleportUntil = _now + 20;
            p.Hitbox.CollisionLayer = HitboxLayer;
            p.Hitbox.GlobalPosition = spawn;
            await RefreshInventory(p);
            _net.RpcId(peer, GameNet.MethodName.Respawned, spawn);
            AutoDress(p);
            p.Busy = false;
            await AutoArm(p);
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
        if (TryCommand(p, text)) return;
        // Proximity chat: only players within 50 m read it.
        foreach (var o in _players.Values)
            if (o.Pos.DistanceTo(p.Pos) <= ChatRange) _net.RpcId(o.Peer, GameNet.MethodName.ChatMessage, p.Name, text);
    }

    public const float ChatRange = 50f;

    /// <summary>
    /// Admin chat commands (Owner / Admin role only, checked here on the server):
    /// <c>/aviso texto</c> broadcasts an announcement to everyone, <c>/nc</c> toggles fly mode (invisible, fast, no
    /// collision), <c>/tp x z</c> teleports (the client fills in the map marker), <c>/tp nome</c> goes to a player.
    /// The slash is optional for admins. Returns true when the text was handled as a command.
    /// </summary>
    bool TryCommand(ServerPlayer p, string text)
    {
        var slash = text.StartsWith('/');
        var parts = text.TrimStart('/').Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return slash;
        var cmd = parts[0].ToLowerInvariant();
        var arg = parts.Length > 1 ? parts[1] : "";
        if (slash && TryPlayerCommand(p, cmd, arg)) return true;
        if (slash && cmd is "ids" or "kick" or "expulsar" or "ban" or "banir" or "unban" or "desbanir" or "ir" or "goto" or "puxar" or "bring" or "darbase")
        {
            if (!p.IsAdmin) Notice(p, "Você não tem permissão para usar comandos de administrador.");
            else _ = TryIdCommand(p, cmd, arg);
            return true;
        }
        var known = cmd is "aviso" or "anuncio" or "anúncio" or "a" or "nc" or "noclip" or "tp" or "clima" or "tempo" or "ajuda" or "help" or "comandos";
        if (!known) { if (slash) Notice(p, "Comando desconhecido. Digite /ajuda."); return slash; }
        if (!p.IsAdmin)
        {
            if (!slash) return false;   // plain words like "nc" are just chat for players
            Notice(p, "Você não tem permissão para usar comandos de administrador.");
            return true;
        }
        switch (cmd)
        {
            case "ajuda" or "help" or "comandos":
                Notice(p, "Admin: /aviso texto · /nc · /tp · /tp x z · /clima limpo|chuva|tempestade|neblina|auto · /ids · /kick ID · /ban ID [horas] [motivo] · /unban ID · /ir ID · /puxar ID · /darbase ID tipo · Todos: /id · /base · /base senha 1234");
                break;
            case "aviso" or "anuncio" or "anúncio" or "a":
                if (arg == "") { Notice(p, "Use: /aviso mensagem"); break; }
                _net.Rpc(GameNet.MethodName.Announcement, p.Name, arg);
                GD.Print($"[server] announcement by {p.Name}: {arg}");
                break;
            case "nc" or "noclip":
                SetNoclip(p, !p.Noclip);
                Notice(p, p.Noclip ? "Noclip ATIVADO: invisível, voando (Espaço sobe, Ctrl desce, Shift acelera)." : "Noclip desativado.");
                break;
            case "clima" or "tempo":
                var mode = arg.ToLowerInvariant() switch
                {
                    "limpo" or "sol" or "clear" => "Clear", "chuva" or "rain" => "Rain", "tempestade" or "storm" => "Storm",
                    "neblina" or "nevoa" or "névoa" or "fog" => "Fog", "auto" or "dinamico" or "dinâmico" => "",
                    _ => null,
                };
                if (mode is null) { Notice(p, $"Clima agora: {CurrentWeather}. Use: /clima limpo|chuva|tempestade|neblina|auto"); break; }
                _wxForced = mode == "" ? null : mode;
                _nextClock = 0;
                Notice(p, _wxForced is null ? "Clima automático." : $"Clima: {arg}.");
                break;
            case "tp":
                var nums = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                Vector3? dest = null;
                if (nums.Length >= 2 && float.TryParse(nums[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
                    && float.TryParse(nums[^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z))
                    dest = SafeGround(x, z);
                else if (arg != "" && _players.Values.FirstOrDefault(o => o != p && o.Name.Equals(arg, StringComparison.OrdinalIgnoreCase)) is { } target)
                    dest = target.Pos + new Vector3(1.5f, 0.2f, 0);
                if (dest is not { } d) { Notice(p, arg == "" ? "Marque um ponto no mapa (M, botão direito) e digite /tp." : "Destino inválido."); break; }
                if (Mathf.Abs(d.X) > 2600 || Mathf.Abs(d.Z) > 2600) { Notice(p, "Fora do mapa."); break; }
                p.Pos = d;
                p.TeleportGraceUntil = _now + 5;
                p.PendingTeleport = d; p.PendingTeleportUntil = _now + 20;
                p.JumpedSinceSave = true;
                p.Hitbox.GlobalPosition = d;
                _net.RpcId(p.Peer, GameNet.MethodName.Correct, d);
                Notice(p, $"Teleportado para {d.X:0}, {d.Z:0}.");
                break;
        }
        return true;
    }

    /// <summary>Highest walkable surface at x, z (roof, floor or terrain), so a teleport never lands inside a wall or slab.</summary>
    Vector3 SafeGround(float x, float z)
    {
        var h = _world.Height(x, z);
        var space = GetViewport().World3D.DirectSpaceState;
        var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(new Vector3(x, h + 120, z), new Vector3(x, h - 3, z), WorldGen.LayerWorld));
        var y = hit.Count > 0 ? ((Vector3)hit["position"]).Y : h;
        return new Vector3(x, Mathf.Max(y, h) + 0.3f, z);
    }

    void SetNoclip(ServerPlayer p, bool on)
    {
        p.Noclip = on;
        p.JumpedSinceSave = true;
        p.Invisible = on;
        p.Invincible = on;
        p.Hitbox.CollisionLayer = on ? 0 : HitboxLayer;
        p.TeleportGraceUntil = _now + 2;
        SendPrivate(p);
    }

    // ------------------------------------------------------------------ persistence

    async Task SaveState(ServerPlayer p, bool force = false)
    {
        if (!p.Alive && !force) return;
        var state = new
        {
            position = new { x = p.Pos.X, y = p.Pos.Y, z = p.Pos.Z }, yaw = p.Yaw, health = Math.Max(p.Health, 0), hunger = p.Hunger,
            thirst = p.Thirst, energy = p.Energy, stamina = p.Stamina, bodyTemperature = p.Temp, bleedingRate = p.Bleeding,
            infection = p.Infection, fractures = p.Fractures, teleported = p.JumpedSinceSave || p.Noclip || p.Vehicle != 0,
        };
        p.JumpedSinceSave = p.Noclip;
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
        using var __prof = Ashkarrow.Core.Prof.S("ServerGame.P");
        _now += delta;
        if (!_ready) return;
        if ((int)_now != (int)(_now - delta)) ExpirePiles();   // once a second
        var night = _hour < 6 || _hour > 19;

        var __pz = Ashkarrow.Core.Prof.S("Server.zombies");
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

        __pz.Dispose();
        foreach (var p in _players.Values)
            if (p.PendingMag >= 0 && _now >= p.ReloadUntil && p.EquippedItem is { } it)
            {
                p.Mags[it.Id] = p.PendingMag;
                p.PendingMag = -1;
                SendPrivate(p);
            }

        if (_now >= _nextSnapshot)
        {
            _nextSnapshot = _now + 0.05;
            using (Ashkarrow.Core.Prof.S("Server.snapshots")) BroadcastSnapshots();
            using (Ashkarrow.Core.Prof.S("Server.snapOther")) { BroadcastVehicles(); TickBaseDoors(); TickCharges(); SyncBaseBodies(); }
        }
        if (_now >= _nextSurvival) { _nextSurvival = _now + 1; SurvivalTick(1, night); }
        if (_now >= _nextClock)
        {
            _nextClock = _now + 2;
            StepWeather();
            _net.Rpc(GameNet.MethodName.Clock, _hour, CurrentWeather);
        }
        // The staff panel's clock wins over the configured fixed hour; it can also be stopped.
        if (!_staffClock && _settings.FixedWorldHour is { } fixedHour) _hour = (float)fixedHour;
        else if (!_timeFrozen) _hour = (_hour + (float)(delta * Math.Max(_settings.WorldTimeScale, _staffClock ? 1 : 0) / 3600.0)) % 24f;
        if (_now >= _nextLootPoll) { _nextLootPoll = _now + 20; _ = RefreshLoot(broadcast: true); }
        if (_now >= _nextCommands) { _nextCommands = _now + 4; _ = ProcessAdminCommands(); }
        if (_now >= _nextSettings) { _nextSettings = _now + 60; _ = RefreshSettings(); }
        if (_now >= _nextZombieRespawn) { _nextZombieRespawn = _now + 15; RecycleZombies(); TickExplosives(); }
        if (_now >= _nextNight) { _nextNight = _now + 6; TickNight(); }
        if (_now >= _nextFire) { _nextFire = _now + 0.25; TickFire(0.25f); TickSharks(); }
        if (_vehicles.Count > 0) TickRunOver((float)delta);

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

    /// <summary>Metres past the waist-deep line where the open sea's shark finds a swimmer, and how long it circles.</summary>
    public const float SharkRange = 50f;
    public const double SharkCircle = 8.0;
    /// <summary>Test hook: swimmers taken by the shark.</summary>
    public int DebugSharkKills;
    public string DebugSharkState(int peer) => _players.TryGetValue(peer, out var p)
        ? FormattableString.Invariant($"since={(p.SharkSince < 0 ? -1 : _now - p.SharkSince):0.0} off={_world.Offshore(p.Pos):0} y={p.Pos.Y:0.00} alive={p.Alive}") : "-";

    /// <summary>
    /// Swim out past ~50 m and a shark comes: a fin circles for a few seconds (time to turn back), then it strikes.
    /// Getting back to within ~40 m of the shallows (or out of the water) and it loses interest.
    /// </summary>
    void TickSharks()
    {
        foreach (var p in _players.Values)
        {
            if (!p.Alive) { p.SharkSince = -1; continue; }
            // In the water (riding the swell, so up to half a metre above the still level) over deep bottom.
            var inSea = p.Pos.Y < WorldGen.WaterLevel + 0.6f && _world.Height(p.Pos.X, p.Pos.Z) < WorldGen.WaterLevel - 1.3f;
            var off = _world.Offshore(p.Pos);
            if (inSea && off > SharkRange)
            {
                if (p.SharkSince < 0)
                {
                    p.SharkSince = _now;
                    _net.RpcId(p.Peer, GameNet.MethodName.Shark, 1, p.Pos);
                    _net.RpcId(p.Peer, GameNet.MethodName.Notice, "Uma barbatana corta a água perto de você… volte para a praia!");
                }
                else if (_now - p.SharkSince > SharkCircle && !p.Invincible)
                {
                    p.SharkSince = -1;
                    _net.RpcId(p.Peer, GameNet.MethodName.Shark, 2, p.Pos);
                    _net.Rpc(GameNet.MethodName.Effect, 2, p.Pos + Vector3.Up * 1.2f, Vector3.Up);
                    DebugSharkKills++;
                    DamagePlayer(p, 10000, "Devorado por um tubarão", null, Vector3.Down, ignoreArmor: true);
                }
            }
            else if (p.SharkSince >= 0 && (!inSea || off < SharkRange - 10))
            {
                p.SharkSince = -1;
                _net.RpcId(p.Peer, GameNet.MethodName.Shark, 0, p.Pos);
            }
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
            p.Stamina = p.Sprint ? Math.Max(0, p.Stamina - 3.6 * seconds) : Math.Min(100, p.Stamina + (p.Energy > 10 ? 7 : 2) * seconds);
            // Unclothed: comfortable by day, cold at night and in the rain. Clothing (warmth) compensates.
            var rain = Atmosphere.RainAt(CurrentWeather, _hour);
            var targetTemp = (night ? 35.3 : 36.5) - (p.RainProof ? 0.15 : 0.6) * rain + p.Warmth;
            if (p.Sprint) targetTemp += 0.6;
            targetTemp = Math.Min(targetTemp, 37.4);
            // Fever: caught from the cold and the rain (soaked without a raincoat), or from an infection that is
            // getting worse. It climbs slowly until dipyrone brings it down.
            if (p.Fever <= 0 && !p.Invincible)
            {
                var risk = (p.Temp < 35.8 ? 0.05 : 0) + (p.RainProof ? 0 : 0.03 * rain) + (p.Infection > 30 ? 0.04 : 0);   // per minute
                if (risk > 0 && _rng.Randf() < risk * m)
                {
                    p.Fever = 10;
                    p.NextCough = _now + 5;
                    Notice(p, "Você está com febre. Tome dipirona (farmácia, hospital ou mercado).");
                }
            }
            if (p.Fever > 0)
            {
                p.Fever = Math.Min(100, p.Fever + 1.2 * m);
                targetTemp = 38.1 + 1.4 * p.Fever / 100;
                p.Energy = Math.Max(0, p.Energy - 0.8 * m);
                if (_now >= p.NextCough) Cough(p);
            }
            p.Temp += (targetTemp - p.Temp) * 0.02 * seconds;
            var damage = p.Bleeding * m;
            if (p.Hunger <= 0) damage += 6 * m;
            if (p.Thirst <= 0) damage += 9 * m;
            if (p.Infection > 0) p.Infection = Math.Min(100, p.Infection + 0.6 * m);
            if (p.Infection > 50) damage += 3 * m;
            if (p.Temp < 35) damage += 2 * m;
            if (p.Fever > 70) damage += 1 * m;
            if (damage > 0) p.Health -= damage;
            else if (p.Hunger > 60 && p.Thirst > 60 && p.Infection < 20 && p.Fever <= 0) p.Health = Math.Min(100, p.Health + 1.5 * m);
            if (p.Health <= 0)
            {
                var cause = p.Bleeding > 0 ? "Sangramento" : p.Thirst <= 0 ? "Desidratação" : p.Hunger <= 0 ? "Fome" : p.Infection > 50 ? "Infecção" : "Hipotermia";
                _ = Die(p, cause, null);
                continue;
            }
            SendPrivate(p);
        }
    }

    /// <summary>A fit of coughing: heard by everyone close (and by the infected), more often as the fever climbs.</summary>
    void Cough(ServerPlayer p)
    {
        p.NextCough = _now + Mathf.Lerp(45f, 14f, (float)(p.Fever / 100)) * _rng.RandfRange(0.7f, 1.3f);
        var female = Survivors.All.FirstOrDefault(e => e.Id == Survivors.Normalize(p.Model))?.Female == true;
        _net.Rpc(GameNet.MethodName.Effect, 13, p.Pos + Vector3.Up * 1.55f, new Vector3(female ? 1.3f : 1f, p.Peer, 0));
        foreach (var z in _zombies.Values)
            if (z.GlobalPosition.DistanceTo(p.Pos) < 14) z.Hear(p.Pos, _now);
        DebugCoughs++;
    }

    /// <summary>Test hooks: coughs so far; give a player a fever of the given strength.</summary>
    public int DebugCoughs;
    public void DebugFever(int peer, double fever)
    {
        if (!_players.TryGetValue(peer, out var p)) return;
        p.Fever = fever;
        p.NextCough = _now;
        SendPrivate(p);
    }
    public double DebugFeverOf(int peer) => _players.TryGetValue(peer, out var p) ? p.Fever : -1;

    void SendPrivate(ServerPlayer p)
    {
        var w = p.Weapon;
        var item = p.EquippedItem;
        var reserve = w.Ammo == "" ? 0 : p.Items.Where(i => i.DefinitionId == w.Ammo).Sum(i => i.Quantity);
        var json = JsonSerializer.Serialize(new
        {
            health = p.Health, hunger = p.Hunger, thirst = p.Thirst, energy = p.Energy, stamina = p.Stamina, temp = p.Temp,
            bleeding = p.Bleeding, infection = p.Infection, fever = p.Fever, legFracture = p.LegFracture, armFracture = p.ArmFracture,
            alive = p.Alive, equipped = item?.Id, weapon = w.ItemId, weaponName = item?.Name ?? "Mãos",
            suppressed = w.Mode != FireMode.Melee && ItemRules.Suppressed(item?.Metadata),
            view = w.Mode != FireMode.Melee && item is not null ? ItemRules.ViewId(item.DefinitionId, item.Metadata) : w.ItemId,
            mag = item is null ? 0 : Mag(p, item), magSize = w.Magazine, reserve,
            reloading = _now < p.ReloadUntil, invincible = p.Invincible, invisible = p.Invisible, noclip = p.Noclip, admin = p.IsAdmin,
            warmth = p.Warmth, armor = p.Armor,
        }, Json);
        _net.RpcId(p.Peer, GameNet.MethodName.PrivateState, json);
    }

    void SendInventory(ServerPlayer p)
    {
        SyncCapacity(p);
        _net.RpcId(p.Peer, GameNet.MethodName.Inventory,
            JsonSerializer.Serialize(new { weight = p.InvWeight, maxWeight = p.InvMaxWeight, slots = p.Items.Count, maxSlots = p.InvMaxSlots,
                equipped = p.Equipped, worn = p.Worn.Values, items = p.Items, cargo = CargoJson(p) }, Json));
    }

    /// <summary>The bag on the back sets how much the character carries: pockets only (20 kg / 12 itens) up to
    /// the expedition pack. Written to the backend (which enforces it on every move) whenever it changes.</summary>
    void SyncCapacity(ServerPlayer p)
    {
        // Room is counted in compartment slots (Cargo) on the game server; the backend only keeps a generous ceiling.
        (float Kg, int Slots) cap = (500f, 200);
        p.InvMaxWeight = cap.Kg;
        p.InvMaxSlots = cap.Slots;
        if (p.CapacitySent == cap) return;
        p.CapacitySent = cap;
        _ = PushCapacity(p.CharacterId, cap);
    }

    async Task PushCapacity(Guid characterId, (float Kg, int Slots) cap)
    {
        try { await _api.SetCapacity(characterId, cap.Kg, cap.Slots); }
        catch (BackendException e) { GD.PushWarning($"[server] capacity update failed: {e.Message}"); }
    }

    void Notice(ServerPlayer p, string text) => _net.RpcId(p.Peer, GameNet.MethodName.Notice, text);

    /// <summary>Infected farther than this from a survivor are not sent to them.</summary>
    public const float ZombieViewRange = 200f;

    void BroadcastSnapshots()
    {
        if (_net.Multiplayer.MultiplayerPeer is null || _net.Multiplayer.MultiplayerPeer.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Connected) return;
        var visible = _players.Values.Where(p => !p.Invisible).ToList();
        var ids = new int[visible.Count];
        var data = new float[visible.Count * 6];
        for (var i = 0; i < visible.Count; i++)
        {
            var p = visible[i];
            ids[i] = p.Peer;
            data[i * 6] = p.Pos.X; data[i * 6 + 1] = p.Pos.Y; data[i * 6 + 2] = p.Pos.Z;
            data[i * 6 + 3] = p.Yaw; data[i * 6 + 4] = p.Pitch;
            data[i * 6 + 5] = (p.Alive ? 1 : 0) | (p.Sprint ? 2 : 0) | (p.Crouch ? 4 : 0) | (p.Aim ? 8 : 0) | (p.Prone ? 16 : 0) | (p.Airborne ? 32 : 0) | (p.Vault ? 64 : 0) | (p.LegFracture || p.Alive && p.Health < 25 ? 128 : 0) | (p.Alive && p.BurnUntil > _now ? 256 : 0);
        }
        _net.Rpc(GameNet.MethodName.Players, ids, data);
        foreach (var p in _players.Values)
            if (p.HeldWeapon != p.SentWeapon)
            {
                p.SentWeapon = p.HeldWeapon;
                _net.Rpc(GameNet.MethodName.PlayerWeapon, p.Peer, p.SentWeapon);
            }
        foreach (var p in _players.Values)
            if (p.Look != p.SentLook)
            {
                p.SentLook = p.Look;
                _net.Rpc(GameNet.MethodName.PlayerLook, p.Peer, p.SentLook);
            }

        // Each survivor only hears about the infected around them (the whole map's 700+ bodies every 50 ms made every
        // client build, move and animate them all).
        foreach (var viewer in _players.Values)
        {
            var at = viewer.Pos;
            var look = new Vector3(-Mathf.Sin(viewer.Yaw), 0, -Mathf.Cos(viewer.Yaw));
            // Around the survivor, plus a narrow cone ahead out to scope range (a sniper sees them 800 m away).
            bool Sent(Zombie z)
            {
                var to = z.GlobalPosition - at;
                var d2 = to.LengthSquared();
                if (d2 < ZombieViewRange * ZombieViewRange) return true;
                if (d2 > 900f * 900f) return false;
                var flat = new Vector3(to.X, 0, to.Z);
                return flat.Normalized().Dot(look) > 0.985f;
            }
            var zs = _zombies.Values.Where(Sent).ToList();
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
            _net.RpcId(viewer.Peer, GameNet.MethodName.Zombies, zids, zdata);
        }
    }

    // ------------------------------------------------------------------ infected population

    void SpawnInitialZombies()
    {
        var total = (int)Math.Clamp(650 * _settings.InfectedDensity, 0, 1400);   // 7 × 7 km map; far from players they sleep
        for (var i = 0; i < total; i++) SpawnZombie(far: false);
        GD.Print($"[server] spawned {total} infected");
    }

    void SpawnZombie(bool far)
    {
        for (var tries = 0; tries < 30; tries++)
        {
            Vector3 pos;
            int tier;
            if (_world.FavelaAlleys.Count > 0 && _rng.Randf() < 0.08f)
            {
                // The favela's alleys.
                pos = _world.FavelaAlleys[_rng.RandiRange(0, _world.FavelaAlleys.Count - 1)];
                tier = 3;
            }
            else if (_rng.Randf() < 0.5f)
            {
                // The towns and cities: streets, yards and squares (cities count double, they have more people).
                var towns = WorldGen.Towns;
                var weight = towns.Sum(t => t.City ? 2 : 1);
                var pick = _rng.RandiRange(0, weight - 1);
                var town = towns[0];
                foreach (var t in towns) { pick -= t.City ? 2 : 1; if (pick < 0) { town = t; break; } }
                var a = _rng.Randf() * Mathf.Tau;
                var d = Mathf.Sqrt(_rng.Randf()) * town.R * 0.85f;
                pos = _world.Ground(town.X + Mathf.Cos(a) * d, town.Z + Mathf.Sin(a) * d);
                tier = town.Tier;
            }
            else if (_rng.Randf() < 0.6f)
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
                pos = _world.Ground(_rng.RandfRange(-WorldGen.Size / 2f + 700, WorldGen.Size / 2f - 700), _rng.RandfRange(-WorldGen.Size / 2f + 700, WorldGen.Size / 2f - 700));
                tier = 1;
            }
            if (pos.Y < WorldGen.WaterLevel + 0.3f) continue;
            if (pos.DistanceTo(_world.SafeZoneCenter) < WorldGen.SafeZoneSpec.R + 80) continue;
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

    /// <summary>What a dead infected still has on it: a piece or two of the clothes it died in, sometimes something
    /// from its pockets. Lies by the body (Tab / E) like a dropped pile, for as long as the body stays.</summary>
    async Task ZombieLoot(Zombie z)
    {
        string Pick(params string[] pool) => pool[_rng.RandiRange(0, pool.Length - 1)];
        var items = new List<string>();
        switch (z.Kind)
        {
            case ZombieKind.Military:
                items.Add(Pick("cloth_cargo", "cloth_boots", "cloth_cargo", "cloth_gloves"));
                if (_rng.Randf() < 0.12f) items.Add("mil_helmet");
                if (_rng.Randf() < 0.25f) items.Add(Pick("med_bandage", "food_mre"));
                break;
            case ZombieKind.Brute:
                items.Add(Pick("cloth_jacket_leather", "cloth_boots", "cloth_jeans", "cloth_flannel"));
                if (_rng.Randf() < 0.3f) items.Add(Pick("drink_water", "food_beans"));
                break;
            default:
                items.Add(Pick("cloth_tshirt", "cloth_jeans", "cloth_sneakers", "cloth_cap", "cloth_flannel", "cloth_hoodie", "cloth_tshirt", "cloth_jeans"));
                if (_rng.Randf() < 0.35f) items.Add(Pick("cloth_tshirt", "cloth_jeans", "cloth_sneakers", "cloth_beanie"));
                if (_rng.Randf() < 0.2f) items.Add(Pick("med_bandage", "drink_water", "food_beans"));
                break;
        }
        var pos = z.GlobalPosition + Vector3.Up * 0.02f;
        try
        {
            var r = await _api.SpawnPile(BackendClient.NewOp(), items, new Vec3(pos.X, pos.Y, pos.Z), (int)(CorpseSeconds / 60));
            var top = (await _api.Container(r.ContainerId)).Items.FirstOrDefault();
            if (top is null) return;
            _loot[r.ContainerId] = (pos, top.DefinitionId, top.Name, 0);
            _piles[r.ContainerId] = r.ExpiresAt;
            _net.Rpc(GameNet.MethodName.GroundAdded, r.ContainerId.ToString(), pos, top.DefinitionId, top.Name);
            DebugZombieLoot++;
        }
        catch (BackendException e) { GD.PushWarning($"[server] infected loot failed: {e.Message}"); }
    }

    public int DebugZombieLoot;
    /// <summary>How long a dead infected stays where it fell.</summary>
    const double CorpseSeconds = 600;
    const int MaxBodies = 90;
    readonly HashSet<int> _replaced = new();

    void RecycleZombies()
    {
        // Infected that wander into the safe zone are dealt with by its guards.
        foreach (var z in _zombies.Values.Where(z => z.State != ZombieState.Dead && z.GlobalPosition.DistanceTo(_world.SafeZoneCenter) < WorldGen.SafeZoneSpec.R + 6).ToList())
        {
            _zombies.Remove(z.Id);
            z.QueueFree();
            SpawnZombie(far: true);
        }
        // Bodies stay (10 min, the oldest go first past a limit); the living population is topped up meanwhile.
        var dead = _zombies.Values.Where(z => z.State == ZombieState.Dead).OrderBy(z => z.DiedAt).ToList();
        foreach (var z in dead.Where(z => _now - z.DiedAt > 20 && !_replaced.Contains(z.Id)))
        {
            _replaced.Add(z.Id);
            if (!_nightZombies.Remove(z.Id)) SpawnZombie(far: true);   // the night horde is not replaced
        }
        for (var i = 0; i < dead.Count; i++)
        {
            var z = dead[i];
            if (_now - z.DiedAt < CorpseSeconds && dead.Count - i <= MaxBodies) continue;
            if (!_replaced.Remove(z.Id) && !_nightZombies.Remove(z.Id)) SpawnZombie(far: true);
            _zombies.Remove(z.Id);
            z.QueueFree();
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
                var item = sp.HasItems ? sp.ItemId ?? "" : "";
                _loot[sp.ContainerId] = (pos, item, sp.HasItems ? sp.ItemName ?? "" : "", sp.DangerTier);
                if (broadcast && had && old.Item != item)
                    _net.Rpc(GameNet.MethodName.LootState, sp.ContainerId.ToString(), item, _loot[sp.ContainerId].Name);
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
                    p.PendingTeleport = p.Pos; p.PendingTeleportUntil = _now + 20;
                    p.JumpedSinceSave = true;
                    _net.RpcId(p.Peer, GameNet.MethodName.Correct, p.Pos);
                    break;
                case "heal":
                    p.Health = p.Hunger = p.Thirst = p.Energy = p.Stamina = 100; p.Bleeding = 0; p.Infection = 0; p.Fever = 0; p.LegFracture = p.ArmFracture = false;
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
