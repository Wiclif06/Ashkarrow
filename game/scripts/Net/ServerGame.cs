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
    public int Peer;
    public Guid AccountId, CharacterId, Inventory;
    public string Name = "", Model = Survivors.Default;
    public readonly Dictionary<string, Guid> Worn = new();   // clothing slot → item
    public Vector3 Pos;
    public float Yaw, Pitch;
    public bool Sprint, Crouch, Prone, Airborne;
    /// <summary>Stance the hitbox was last shaped for (0 stand, 1 crouch, 2 prone).</summary>
    public int HitboxStance;
    public double Health = 100, Hunger = 100, Thirst = 100, Energy = 100, Stamina = 100, Temp = 36.6, Bleeding, Infection;
    public bool LegFracture, ArmFracture;
    public bool Alive = true, Invincible, Invisible;
    /// <summary>Backend role (Owner / Admin / …). Owner and Admin may use the chat commands.</summary>
    public string Role = "";
    /// <summary>Admin fly mode: invisible, invincible, no collision and no speed check.</summary>
    public bool Noclip;
    public bool IsAdmin => Role is "Owner" or "Admin";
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

    public string SentWeapon = "", SentLook = "";
    /// <summary>Worn clothing shown on the character model (sorted definition ids).</summary>
    public string Look => Alive ? string.Join(",", Worn.Values.Select(id => Items.FirstOrDefault(i => i.Id == id)?.DefinitionId).Where(d => d is not null).Order()) : "";
    public string HeldWeapon => Alive && EquippedItem is { } held && ItemRules.Weapons.ContainsKey(held.DefinitionId) ? held.DefinitionId : "";
    public ItemDto? EquippedItem => Equipped is { } id ? Items.FirstOrDefault(i => i.Id == id) : null;
    public WeaponDef Weapon => EquippedItem is { } it && ItemRules.Weapons.TryGetValue(it.DefinitionId, out var w) ? w : ItemRules.Fists;

    IEnumerable<ClothingDef> WornDefs => Worn.Values.Select(id => Items.FirstOrDefault(i => i.Id == id))
        .Where(i => i is not null && ItemRules.Clothing.ContainsKey(i.DefinitionId)).Select(i => ItemRules.Clothing[i!.DefinitionId]);
    public double Warmth => WornDefs.Sum(c => c.Warmth);
    public double Armor => Math.Min(0.5, WornDefs.Sum(c => c.Armor));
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

    public async void OnHello(int peer, string token, string model)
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
            var join = await _api.Join(who.AccountId, new Vec3(spawn.X, spawn.Y, spawn.Z), Survivors.IsValid(model) ? model : null);
            if (!_net.Multiplayer.GetPeers().Contains(peer) && peer != _net.Multiplayer.GetUniqueId()) return; // left meanwhile
            var c = join.Character;
            var p = new ServerPlayer
            {
                Peer = peer, AccountId = who.AccountId, CharacterId = c.Id, Inventory = c.InventoryContainerId, Name = who.Username, Role = who.Role,
                Model = Survivors.Normalize(c.Model),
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
            AutoDress(p);

            var welcome = new
            {
                characterId = c.Id, name = p.Name, alive = p.Alive, pos = V(p.Pos), yaw = p.Yaw, seed = _world.Seed, hour = _hour,
                weather = _settings.Weather, perspective = _settings.Perspective, newPlayerProtected = join.NewPlayerProtected,
                loot = _loot.Select(l => new { c = l.Key, p = V(l.Value.Pos), i = l.Value.Item, n = l.Value.Name, t = l.Value.Tier }),
                corpses = _corpses.Select(k => new { c = k.Key, p = V(k.Value.Pos), n = k.Value.Name, m = k.Value.Model }),
                doors = _openDoors,
                players = _players.Values.Where(o => o.Peer != peer).Select(o => new { peer = o.Peer, name = o.Name, model = o.Model, weapon = o.HeldWeapon, look = o.Look }),
                model = p.Model,
            };
            _net.RpcId(peer, GameNet.MethodName.Welcome, JsonSerializer.Serialize(welcome, Json));
            _net.Rpc(GameNet.MethodName.PlayerInfo, peer, p.Name, p.Model);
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

    /// <summary>
    /// Test hook: shots it takes to kill each kind of infected in each body part (through the real hit code), the
    /// zones a few sample impacts are classified as, and the player shot counts.
    /// </summary>
    public string DebugShotTest(int peer)
    {
        if (!_players.TryGetValue(peer, out var p)) return "no player";
        var parts = new List<string>();
        foreach (var kind in new[] { ZombieKind.Common, ZombieKind.Runner, ZombieKind.Military, ZombieKind.Brute })
            foreach (var zone in new[] { ItemRules.HitZone.Head, ItemRules.HitZone.Body, ItemRules.HitZone.Limb })
            {
                var z = Zombie.Create(_nextZombieId++, kind, p.Pos + new Vector3(0, -50, 0));
                _zombies[z.Id] = z;
                AddChild(z);
                var shots = 0;
                while (z.State != ZombieState.Dead && shots < 50) { ShootZombie(z, zone, z.GlobalPosition, p); shots++; }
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
    public string DebugWorn(int peer) => _players.TryGetValue(peer, out var p)
        ? $"worn=[{string.Join(", ", p.Worn.Select(w => $"{w.Key}:{p.Items.FirstOrDefault(i => i.Id == w.Value)?.DefinitionId}"))}] warmth={p.Warmth:0.00} armor={p.Armor:0.00} temp={p.Temp:0.00} model={p.Model}"
        : "(no player)";

    public void DebugSetRole(int peer, string role)
    {
        if (_players.TryGetValue(peer, out var p)) p.Role = role;
    }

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
        var dt = Math.Max(_now - p.LastMoveAt, 0.016);
        var horizontal = new Vector2(pos.X - p.Pos.X, pos.Z - p.Pos.Z).Length();
        var maxSpeed = 11.0; // sprint ≈ 6.5 m/s, plus slack for jitter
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

    public void OnFire(int peer, Vector3 origin, Vector3 dir)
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

        var kind = w.Pellets > 1 ? 4 : w.Damage >= 80 ? 5 : 1;
        var space = GetWorld3D().DirectSpaceState;
        var endPoint = origin + dir * w.Range;
        var shotZombies = new Dictionary<Zombie, (ItemRules.HitZone Zone, Vector3 At)>();
        var shotPlayers = new Dictionary<ServerPlayer, (ItemRules.HitZone Zone, Vector3 At, Vector3 Dir)>();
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
            if (collider is Zombie z)
            {
                var zone = Zone(at, z.GlobalPosition, z.HeadHeight, d);
                if (!shotZombies.TryGetValue(z, out var prev) || zone < prev.Zone) shotZombies[z] = (zone, at);
            }
            else if (collider is StaticBody3D sb && sb.HasMeta("peer") && _players.TryGetValue(sb.GetMeta("peer").AsInt32(), out var victim))
            {
                var zone = PlayerZone(at, victim, d);
                if (!shotPlayers.TryGetValue(victim, out var prev) || zone < prev.Zone) shotPlayers[victim] = (zone, at, d);
            }
            else if (w.Mode != FireMode.Melee) _net.Rpc(GameNet.MethodName.Effect, 3, at, (Vector3)hit["normal"]);
        }
        foreach (var (z, hitZ) in shotZombies) ShootZombie(z, hitZ.Zone, hitZ.At, p);
        foreach (var (victim, hitP) in shotPlayers)
        {
            // Fixed shot counts: a share of full health per hit (armour does not change the count).
            var damage = 100f / ItemRules.ShotsToKill(hitP.Zone, true) + 0.01f;
            DamagePlayer(victim, damage, $"Morto por {p.Name}", p.CharacterId, hitP.At - origin, ignoreArmor: true);
            _net.Rpc(GameNet.MethodName.Effect, 2, hitP.At, -hitP.Dir);
            _net.RpcId(p.Peer, GameNet.MethodName.Effect, victim.Alive ? 10 : 11, hitP.At, hitP.At);
            if (hitP.Zone == ItemRules.HitZone.Head && !victim.Alive) _net.RpcId(p.Peer, GameNet.MethodName.Notice, "Tiro na cabeça");
        }
        _net.Rpc(GameNet.MethodName.Effect, kind, origin, endPoint);
        if (w.Mode != FireMode.Melee)
            foreach (var z in _zombies.Values)
                if (z.GlobalPosition.DistanceTo(origin) < 80) z.Hear(origin, _now);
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
        if (dy < 0.85f) return ItemRules.HitZone.Limb;
        var flat = new Vector3(shotDir.X, 0, shotDir.Z);
        if (flat.LengthSquared() > 1e-4f)
        {
            var side = new Vector3(-flat.Z, 0, flat.X).Normalized();
            if (Mathf.Abs((at - feet).Dot(side)) > 0.22f) return ItemRules.HitZone.Limb;
        }
        return ItemRules.HitZone.Body;
    }

    void ShootZombie(Zombie z, ItemRules.HitZone zone, Vector3 at, ServerPlayer by)
    {
        if (z.State == ZombieState.Dead) return;
        DebugZombieHits++;
        z.Health -= Zombie.MaxHealth(z.Kind) / ItemRules.ShotsToKill(zone, false) + 0.01f;
        z.Hear(by.Pos, _now);
        z.Stagger(_now, 0.25, (z.GlobalPosition - by.Pos) with { Y = 0 });
        _net.Rpc(GameNet.MethodName.Effect, 2, at, Vector3.Up);
        if (z.Health <= 0)
        {
            z.Kill(_now);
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
            p.Worn.Remove(cloth.Slot);
            Notice(p, $"Tirou: {item.Name}");
        }
        else
        {
            p.Worn[cloth.Slot] = item.Id;
            Notice(p, $"Vestiu: {item.Name} ({ItemRules.SlotPt(cloth.Slot)})");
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
        await AfterContainerChange(p, cid, title, dress: true);
    }

    readonly HashSet<int> _openDoors = new();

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
        p.Busy = true;
        try
        {
            var c = await _api.Container(cid);
            if (c.Items.Count == 0) { Notice(p, "Alguém pegou primeiro."); SetLoot(cid, null); return; }
            foreach (var it in c.Items)
            {
                try
                {
                    await _api.Move(BackendClient.NewOp(), it.Id, p.Inventory, p.CharacterId);
                    Notice(p, it.Quantity > 1 ? $"Pegou: {it.Name} ×{it.Quantity}" : $"Pegou: {it.Name}");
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
        if (p.Equipped == id) p.Equipped = null;
        foreach (var slot in p.Worn.Where(w => w.Value == id).Select(w => w.Key).ToList()) p.Worn.Remove(slot);
        var forward = new Vector3(-Mathf.Sin(p.Yaw), 0, -Mathf.Cos(p.Yaw));
        var pos = _world.Ground(p.Pos.X + forward.X * 0.7f, p.Pos.Z + forward.Z * 0.7f);
        if (pos.Y < p.Pos.Y - 1.5f || pos.Y > p.Pos.Y + 1.5f) pos = p.Pos;   // inside buildings the terrain is not the floor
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
        if (p.Equipped == itemId) p.Equipped = null;
        foreach (var slot in p.Worn.Where(w => w.Value == itemId).Select(w => w.Key).ToList()) p.Worn.Remove(slot);
        p.Busy = true;
        try { await _api.Move(BackendClient.NewOp(), itemId, cid, p.CharacterId); }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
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
            p.InvMaxWeight = c.MaxWeight;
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

    bool AtTrader(ServerPlayer p) => p.Alive && _world.Traders.Any(t => t.Pos.DistanceTo(p.Pos) < TraderReach);

    async Task<Dictionary<string, TraderPriceDto>> Prices()
    {
        if (_now - _pricesAt > 60 || _prices.Count == 0)
        {
            _prices = await _api.TraderPrices();
            if (_itemNames.Count == 0) _itemNames = (await _api.ItemDefinitions()).ToDictionary(d => d.Id, d => d.Name);
            _pricesAt = _now;
        }
        return _prices.Where(x => x.Enabled).ToDictionary(x => x.ItemDefinitionId);
    }

    async Task SendTrader(ServerPlayer p)
    {
        var prices = await Prices();
        var balance = await _api.Balance(p.AccountId);
        await RefreshInventory(p);
        var sell = p.Items
            .Where(i => prices.TryGetValue(i.DefinitionId, out var pr) && pr.SellPrice > 0 && i.Id != p.Equipped && !p.Worn.ContainsValue(i.Id))
            .Select(i => new { id = i.Id, name = i.Name, qty = i.Quantity, price = (long)Math.Floor(prices[i.DefinitionId].SellPrice * Math.Max(0.1, i.Durability / 100)) })
            .ToList();
        var buy = prices.Values.Where(x => x.BuyPrice > 0).OrderBy(x => x.BuyPrice)
            .Select(x => new { def = x.ItemDefinitionId, name = _itemNames.GetValueOrDefault(x.ItemDefinitionId, x.ItemDefinitionId), price = x.BuyPrice })
            .ToList();
        DebugTraderJson = JsonSerializer.Serialize(new { wallet = balance.Wallet, sell, buy }, Json);
        _net.RpcId(p.Peer, GameNet.MethodName.TraderData, DebugTraderJson);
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
        if (!_players.TryGetValue(peer, out var p) || !AtTrader(p) || p.Busy) return;
        p.Busy = true;
        try
        {
            var r = await _api.Buy(BackendClient.NewOp(), p.CharacterId, definitionId, 1);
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
            p.Temp = c.BodyTemperature; p.Bleeding = 0; p.Infection = 0; p.LegFracture = p.ArmFracture = false;
            p.Pos = spawn;
            p.TeleportGraceUntil = _now + 5;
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
        var known = cmd is "aviso" or "anuncio" or "anúncio" or "a" or "nc" or "noclip" or "tp" or "ajuda" or "help" or "comandos";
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
                Notice(p, "Admin: /aviso texto · /nc (voar invisível) · /tp (vai até o marcador do mapa) · /tp x z · /tp jogador");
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
        if ((int)_now != (int)(_now - delta)) ExpirePiles();   // once a second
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
            // Unclothed: comfortable by day, cold at night and in the rain. Clothing (warmth) compensates.
            var rain = Atmosphere.RainAt(_settings.Weather, _hour);
            var targetTemp = (night ? 35.3 : 36.5) - (p.RainProof ? 0.15 : 0.6) * rain + p.Warmth;
            if (p.Sprint) targetTemp += 0.6;
            targetTemp = Math.Min(targetTemp, 37.4);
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
            mag = item is null ? 0 : Mag(p, item), magSize = w.Magazine, reserve,
            reloading = _now < p.ReloadUntil, invincible = p.Invincible, invisible = p.Invisible, noclip = p.Noclip, admin = p.IsAdmin,
            warmth = p.Warmth, armor = p.Armor,
        }, Json);
        _net.RpcId(p.Peer, GameNet.MethodName.PrivateState, json);
    }

    void SendInventory(ServerPlayer p) =>
        _net.RpcId(p.Peer, GameNet.MethodName.Inventory,
            JsonSerializer.Serialize(new { weight = p.InvWeight, maxWeight = p.InvMaxWeight, equipped = p.Equipped, worn = p.Worn.Values, items = p.Items }, Json));

    void Notice(ServerPlayer p, string text) => _net.RpcId(p.Peer, GameNet.MethodName.Notice, text);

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
            data[i * 6 + 5] = (p.Alive ? 1 : 0) | (p.Sprint ? 2 : 0) | (p.Crouch ? 4 : 0) | (p.Aim ? 8 : 0) | (p.Prone ? 16 : 0) | (p.Airborne ? 32 : 0);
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
        var total = (int)Math.Clamp(240 * _settings.InfectedDensity, 0, 600);   // 4 × 4 km map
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
                pos = _world.Ground(_rng.RandfRange(-WorldGen.Size / 2f + 250, WorldGen.Size / 2f - 250), _rng.RandfRange(-WorldGen.Size / 2f + 250, WorldGen.Size / 2f - 250));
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

    void RecycleZombies()
    {
        // Infected that wander into the safe zone are dealt with by its guards.
        foreach (var z in _zombies.Values.Where(z => z.State != ZombieState.Dead && z.GlobalPosition.DistanceTo(_world.SafeZoneCenter) < WorldGen.SafeZoneSpec.R + 6).ToList())
        {
            _zombies.Remove(z.Id);
            z.QueueFree();
            SpawnZombie(far: true);
        }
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
