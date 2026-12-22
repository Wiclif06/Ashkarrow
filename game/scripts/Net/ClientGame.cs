using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Ashkarrow.Ai;
using Ashkarrow.Core;
using Ashkarrow.Player;
using Ashkarrow.UI;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.Net;

/// <summary>Everything the player sees: world visuals, remote entities, effects and UI. Holds no authority.</summary>
public partial class ClientGame : Node3D
{
    readonly GameNet _net;
    WorldGen? _world;
    Atmosphere _atmo = null!;
    public Atmosphere DebugAtmo => _atmo;
    LocalPlayer? _me;
    CanvasLayer _ui = null!;
    Hud _hud = null!;
    InventoryUi _inv = null!;
    MapUi _map = null!;
    TraderUi _trader = null!;
    DeathScreen _death = null!;
    PauseMenu _pause = null!;
    LineEdit _chat = null!;

    readonly Dictionary<int, (Humanoid Body, Label3D Tag, Vector3 Target, float Yaw)> _others = new();
    readonly Dictionary<int, string> _names = new();
    readonly Dictionary<int, string> _models = new();
    readonly Dictionary<int, string> _held = new();
    readonly Dictionary<int, string> _looks = new();
    readonly Dictionary<int, (Humanoid Body, Vector3 Target, float Yaw, double NextGroan)> _zombies = new();
    /// <summary>Every loot spot / pile on the map; only those near the camera have a model in the scene (<see cref="StreamLoot"/>).</summary>
    readonly Dictionary<string, (Node3D? Node, Vector3 Pos, string Item, string Name)> _loot = new();
    double _nextLootStream;
    readonly List<string> _nearLoot = new();
    readonly List<DoorDef> _nearDoors = new();
    public int DebugLootModels => _loot.Values.Count(l => l.Node is not null);

    /// <summary>
    /// Builds the models of the items lying within 75 m of the camera and frees those beyond 95 m. (All 16 000 spots
    /// of the map as live models were most of the scene: hundreds of thousands of nodes processed every frame.)
    /// </summary>
    void StreamLoot()
    {
        var now = Time.GetTicksMsec() / 1000.0;
        if (now < _nextLootStream) return;
        _nextLootStream = now + 0.35;
        var eye = GetViewport().GetCamera3D()?.GlobalPosition ?? _me?.GlobalPosition ?? Vector3.Zero;
        var built = 0;
        // Shortlists for the per-frame interaction search (15 000 items and thousands of doors are too many to
        // scan every frame): what lies within 12 m of the player, refreshed with the streaming.
        var me = _me?.GlobalPosition ?? eye;
        _nearLoot.Clear();
        _nearDoors.Clear();
        if (_world is not null)
            foreach (var def in _world.Doors)
                if (def.Center.DistanceSquaredTo(me) < 12f * 12f) _nearDoors.Add(def);
        foreach (var id in _loot.Keys.ToList())
        {
            var l = _loot[id];
            var d2 = l.Pos.DistanceSquaredTo(eye);
            if (l.Item != "" && l.Pos.DistanceSquaredTo(me) < 12f * 12f) _nearLoot.Add(id);
            if (l.Node is null && l.Item != "" && d2 < 75f * 75f && built < 120)
            {
                var anchor = new Node3D { Name = "Loot" };
                AddChild(anchor);
                anchor.GlobalPosition = l.Pos;
                anchor.AddChild(GroundItems.Build(l.Item, id));
                _loot[id] = l with { Node = anchor };
                built++;
            }
            else if (l.Node is not null && (d2 > 95f * 95f || l.Item == ""))
            {
                l.Node.QueueFree();
                _loot[id] = l with { Node = null };
            }
        }
    }
    readonly Dictionary<string, (Node3D Node, Vector3 Pos)> _corpses = new();

    string _weapon = "fists";
    int _mag;
    /// <summary>Test hook: own coughs heard.</summary>
    public int DebugCoughsHeard;
    bool _suppressed;
    int _predictedShots;   // own shots already heard locally; the server's echo of them stays silent
    bool _alive = true;
    double _nextShot;
    string? _nearContainer;
    int _nearDoor = -1;
    float _hour = 9;
    /// <summary>Model id of the gun in the hands with its accessories ("rifle_ranger+sup+acog").</summary>
    string _view = "";
    public string DebugView => _view;
    public Action? OnLeave;
    public Action<string>? OnDisconnected;
    public bool Welcomed { get; private set; }
    public LocalPlayer? Me => _me;
    public Hud Hud => _hud;
    public InventoryUi InventoryScreen => _inv;
    public MapUi MapScreen => _map;
    /// <summary>Test hook: the world as this client built it.</summary>
    public WorldGen? World => _world;

    public ClientGame(GameNet net)
    {
        _net = net;
        Name = "ClientGame";
    }

    void ToServer(StringName method, params Variant[] args) => _net.RpcId(1, method, args);

    public override void _Ready()
    {
        _atmo = new Atmosphere { Name = "Atmosphere" };
        AddChild(_atmo);
        _ui = new CanvasLayer { Layer = 10 };
        AddChild(_ui);
        var root = new Control { Theme = Ui.CreateTheme(), MouseFilter = Control.MouseFilterEnum.Ignore };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect, true);
        _ui.AddChild(root);
        _hud = new Hud();
        root.AddChild(_hud);
        _inv = new InventoryUi
        {
            OnUse = id => ToServer(GameNet.MethodName.UseItem, id),
            OnEquip = id => ToServer(GameNet.MethodName.Equip, id),
            OnTake = (c, i) => ToServer(GameNet.MethodName.TakeItem, c, i),
            OnPut = (c, i) => ToServer(GameNet.MethodName.PutItem, c, i),
            OnWear = (i, on) => ToServer(GameNet.MethodName.SetWorn, i, on),
            OnDrop = i => ToServer(GameNet.MethodName.DropItem, i),
            OnMove = (i, comp) => ToServer(GameNet.MethodName.MoveToCompartment, i, comp),
            OnPickUp = (c, i, wear) => ToServer(GameNet.MethodName.PickUpItem, c, i, wear),
            OnNotice = text => _hud.Notice(text),
            Nearby = NearbyGround,
        };
        root.AddChild(_inv);
        _map = new MapUi { Player = () => _me is null ? null : (_me.GlobalPosition, _me.Rotation.Y) };
        _hud.Mini.Texture = () => _map.CleanTexture ?? _map.Texture;
        _hud.Mini.Places = () => _world is null ? [] : _world.Regions.Select(r => (r.Name, new Vector2(r.Center.X, r.Center.Z), r.Radius > 150));
        _hud.Mini.WorldSize = Ashkarrow.World.WorldGen.Size;
        // In a vehicle the minimap turns with the vehicle, not with the (seated) body.
        _hud.Mini.Player = () => _driving is { } dv ? (dv.GlobalPosition, Mathf.Atan2(-dv.GlobalBasis.Z.X, -dv.GlobalBasis.Z.Z)) : _me is null ? null : (_me.GlobalPosition, _me.Rotation.Y);
        _hud.Mini.Marker = () => _map.Marker;
        _hud.Mini.Pinned = () => _map.Pinned;
        _hud.Mini.Place = () => _me is null || _world is null ? "" : _world.RegionAt(_me.GlobalPosition)?.Name ?? "";
        root.AddChild(_map);
        _trader = new TraderUi
        {
            OnSell = (id, qty) => ToServer(GameNet.MethodName.TraderSell, id, qty),
            OnBuy = def => ToServer(GameNet.MethodName.TraderBuy, def),
        };
        root.AddChild(_trader);
        SetupStaff(root);
        _death = new DeathScreen { OnRespawn = () => ToServer(GameNet.MethodName.RequestRespawn) };
        root.AddChild(_death);
        _pause = new PauseMenu
        {
            OnResume = () => { _pause.Visible = false; Input.MouseMode = Input.MouseModeEnum.Captured; },
            OnLeave = () => OnLeave?.Invoke(),
        };
        root.AddChild(_pause);
        _chat = new LineEdit { Visible = false, PlaceholderText = "Mensagem para quem está a 50 m…", CustomMinimumSize = new Vector2(420, 34) };
        _chat.SetAnchorsPreset(Control.LayoutPreset.BottomLeft, true);
        _chat.OffsetLeft = 28; _chat.OffsetTop = -240; _chat.OffsetRight = 448; _chat.OffsetBottom = -206;
        _chat.TextSubmitted += text =>
        {
            text = text.Trim();
            // "/tp" (or "tp") on its own goes to the map waypoint: the client adds the marker position.
            if (text.TrimStart('/').Equals("tp", System.StringComparison.OrdinalIgnoreCase))
            {
                if (_map.Marker is { } wp) text = FormattableString.Invariant($"/tp {wp.X:0.0} {wp.Y:0.0}");
                else if (_map.Pinned.Count > 0 && _me is not null)
                {
                    var me2 = new Vector2(_me.GlobalPosition.X, _me.GlobalPosition.Z);
                    var near = _map.Pinned.OrderBy(p => p.DistanceTo(me2)).First();
                    text = FormattableString.Invariant($"/tp {near.X:0.0} {near.Y:0.0}");
                }
            }
            if (LocalCommand(text)) text = "";
            if (text != "") ToServer(GameNet.MethodName.Chat, text);
            _chat.Text = "";
            _chat.Visible = false;
            _chat.ReleaseFocus();
            Input.MouseMode = Input.MouseModeEnum.Captured;
        };
        root.AddChild(_chat);
        OnLoadStep?.Invoke("Entrando no servidor…", 0.3f);
    }

    /// <summary>Loading screen hooks: a step text with its progress, and "the world is ready, fade it out".</summary>
    public System.Action<string, float>? OnLoadStep;
    public System.Action? OnLoaded;

    // ------------------------------------------------------------------ session

    public void OnWelcome(string json)
    {
        var w = JsonDocument.Parse(json).RootElement;
        _world = new WorldGen(w.GetProperty("seed").GetInt32());
        var worldRoot = new Node3D { Name = "WorldVisual" };
        AddChild(worldRoot);
        // On a host the server simulation already provides collision in this same physics space.
        OnLoadStep?.Invoke("Construindo cidades e florestas…", 0.55f);
        _world.Build(worldRoot, visuals: true, collision: !Multiplayer.IsServer());
        BuildExplosives(worldRoot);
        _map.Prepare(_world);
        var beams = new MarkerBeams { Name = "MarkerBeams" };
        beams.Attach(_map, _world);
        AddChild(beams);

        foreach (var l in w.GetProperty("loot").EnumerateArray())
            AddLoot(l.GetProperty("c").GetString()!, Vec(l.GetProperty("p")), l.GetProperty("i").GetString()!, l.GetProperty("n").GetString()!);
        if (w.TryGetProperty("doors", out var openDoors))
            foreach (var d in openDoors.EnumerateArray())
                if (_world.DoorNodes.TryGetValue(d.GetInt32(), out var door)) door.SetOpen(true, instant: true);
        if (w.TryGetProperty("glass", out var broken))
            foreach (var g in broken.EnumerateArray()) OnGlassBroken(g.GetInt32(), Vector3.Zero, Vector3.Zero, false);
        foreach (var c in w.GetProperty("corpses").EnumerateArray())
            OnCorpseAdded(c.GetProperty("c").GetString()!, Vec(c.GetProperty("p")), c.GetProperty("n").GetString()!, c.GetProperty("m").GetString()!);
        foreach (var p in w.GetProperty("players").EnumerateArray())
        {
            _names[p.GetProperty("peer").GetInt32()] = p.GetProperty("name").GetString()!;
            _models[p.GetProperty("peer").GetInt32()] = p.GetProperty("model").GetString()!;
            if (p.TryGetProperty("weapon", out var pw)) _held[p.GetProperty("peer").GetInt32()] = pw.GetString() ?? "";
            if (p.TryGetProperty("look", out var pl)) _looks[p.GetProperty("peer").GetInt32()] = pl.GetString() ?? "";
        }

        _me = new LocalPlayer { Name = "LocalPlayer", Perspective = w.GetProperty("perspective").GetString()!, Model = w.GetProperty("model").GetString()! };
        _me.RoadDistance = (x, z) => _world?.RoadDistance(x, z) ?? float.MaxValue;
        _inv.Model = _me.Model;
        _me.SetOutfit(_looks.GetValueOrDefault(Multiplayer.GetUniqueId(), ""));
        _me.SendMove = (pos, yaw, pitch, flags) => ToServer(GameNet.MethodName.Move, pos, yaw, pitch, flags);
        _me.Hint = text => _hud.Notice(text, Ui.Muted);
        AddChild(_me);
        _me.Teleport(Vec(w.GetProperty("pos")));
        _me.Rotation = new Vector3(0, w.GetProperty("yaw").GetSingle(), 0);
        _me.ApplyView();
        _atmo.Follow = _me;
        _atmo.AddLamps(_world.LampPositions);
        AddChild(new GrassField(_world) { Name = "Grass", Follow = _me });
        SpawnTraders();
        _hour = w.GetProperty("hour").GetSingle();
        _atmo.Hour = _hour;
        _atmo.Weather = w.GetProperty("weather").GetString()!;
        Input.MouseMode = Input.MouseModeEnum.Captured;
        Welcomed = true;
        _hud.SetPrompt("");
        OnLoadStep?.Invoke("Carregando terreno e texturas…", 0.85f);
        // Give the terrain streamer and shader compilation a moment before revealing the world.
        GetTree().CreateTimer(1.8).Timeout += () => OnLoaded?.Invoke();
        _hud.Notice($"Bem-vindo, {w.GetProperty("name").GetString()}.");
        if (w.GetProperty("newPlayerProtected").GetBoolean())
            _hud.Notice("Proteção de novato ativa: sua base não pode ser invadida nas primeiras horas.", Ui.Olive);
    }

    public void OnRejected(string reason) => OnDisconnected?.Invoke(reason);

    public void OnPlayerInfo(int peer, string name, string model)
    {
        _names[peer] = name;
        _models[peer] = model;
        if (peer != Multiplayer.GetUniqueId() && Welcomed) _hud.Notice($"{name} entrou no servidor.", Ui.Muted);
    }

    public void OnPlayerLeft(int peer)
    {
        _held.Remove(peer);
        if (_others.Remove(peer, out var o)) o.Body.QueueFree();
        if (_names.Remove(peer, out var name)) _hud.Notice($"{name} saiu.", Ui.Muted);
    }

    static Vector3 Vec(JsonElement a) => new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());

    // ------------------------------------------------------------------ snapshots

    public void OnPlayers(int[] ids, float[] data)
    {
        if (!Welcomed) return;
        var me = Multiplayer.GetUniqueId();
        var seen = new HashSet<int>();
        for (var i = 0; i < ids.Length; i++)
        {
            var id = ids[i];
            var flags = (int)data[i * 6 + 5];
            if (id == me)
            {
                if (_me is not null) SetOnFire(_me.BodyNode, id, (flags & 256) != 0);
                if ((flags & 256) != 0 && GD.Randf() < 0.25f) _hud.Flash(new Color(1f, 0.45f, 0.1f), 0.25f);
                SelfBurning = (flags & 256) != 0;
                continue;
            }
            seen.Add(id);
            var pos = new Vector3(data[i * 6], data[i * 6 + 1], data[i * 6 + 2]);
            if (!_others.TryGetValue(id, out var o))
            {
                var body = Humanoid.Create(HumanoidStyle.Survivor, _models.GetValueOrDefault(id));
                AddChild(body);
                body.GlobalPosition = pos;
                body.SetHeld(_held.GetValueOrDefault(id, ""));
                body.SetOutfit(_looks.GetValueOrDefault(id, ""));
                var tag = new Label3D { Text = _names.GetValueOrDefault(id, "?"), Position = new Vector3(0, 2.15f, 0), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, FontSize = 28, Modulate = new Color(1, 1, 1, 0.8f), NoDepthTest = false };
                body.AddChild(tag);
                o = (body, tag, pos, 0);
            }
            o.Target = pos;
            o.Yaw = data[i * 6 + 3];
            o.Body.Dead = (flags & 1) == 0;
            o.Body.Crouching = (flags & 4) != 0;
            o.Body.Prone = (flags & 16) != 0;
            o.Body.Airborne = (flags & 32) != 0;
            o.Body.Vaulting = (flags & 64) != 0;
            o.Body.Limp = (flags & 128) != 0;
            SetOnFire(o.Body, id, (flags & 256) != 0);
            o.Body.AimPitch = data[i * 6 + 4];
            o.Body.AimTarget = (flags & 8) != 0 ? 1f : 0f;
            o.Tag.Text = _names.GetValueOrDefault(id, "?");
            _others[id] = o;
        }
        foreach (var gone in _others.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _burning.Remove(gone);
            _others[gone].Body.QueueFree();
            _others.Remove(gone);
        }
    }

    readonly Dictionary<int, Node3D> _burning = new();
    public bool SelfBurning { get; private set; }

    /// <summary>Flames and smoke on a burning body (and the crackle), removed when the fire goes out.</summary>
    void SetOnFire(Node3D? body, int id, bool on)
    {
        var has = _burning.TryGetValue(id, out var fx) && IsInstanceValid(fx);
        if (on && !has && body is not null)
        {
            var f = Ashkarrow.World.Explosion.Burning(body, Vector3.Up * 0.35f, 9999f, 0.55f);
            _burning[id] = f;
            Sfx.PlayAt(this, "boom_crack", body.GlobalPosition, -14, 1.6f, 30);
        }
        else if (!on && has) { fx!.QueueFree(); _burning.Remove(id); }
    }

    public void OnZombies(int[] ids, float[] data)
    {
        if (!Welcomed) return;
        var seen = new HashSet<int>();
        for (var i = 0; i < ids.Length; i++)
        {
            var id = ids[i];
            seen.Add(id);
            var pos = new Vector3(data[i * 6], data[i * 6 + 1], data[i * 6 + 2]);
            var state = (ZombieState)(int)data[i * 6 + 4];
            var kindSpeed = data[i * 6 + 5];
            var kind = (ZombieKind)(int)(kindSpeed / 100);
            if (!_zombies.TryGetValue(id, out var z))
            {
                var style = kind switch
                {
                    ZombieKind.Runner => HumanoidStyle.InfectedRunner, ZombieKind.Military => HumanoidStyle.InfectedMilitary,
                    ZombieKind.Brute => HumanoidStyle.InfectedBrute, _ => HumanoidStyle.Infected,
                };
                var body = Humanoid.Create(style);
                AddChild(body);
                body.GlobalPosition = pos;
                z = (body, pos, 0, Time.GetTicksMsec() / 1000.0 + GD.RandRange(2, 8));
            }
            z.Target = pos;
            z.Yaw = data[i * 6 + 3];
            var wasDead = z.Body.Dead;
            var wasAttacking = z.Body.Attacking;
            z.Body.Dead = state == ZombieState.Dead;
            z.Body.Attacking = state == ZombieState.Attack;
            z.Body.Staggering = state == ZombieState.Stagger;
            z.Body.Speed = kindSpeed % 100;

            // Recorded voices: brutes deeper, runners higher; louder and more frequent when hunting.
            var now = Time.GetTicksMsec() / 1000.0;
            var voicePitch = (kind switch { ZombieKind.Brute => 0.72f, ZombieKind.Runner => 1.12f, ZombieKind.Military => 0.9f, _ => 1f }) * (float)GD.RandRange(0.93, 1.07);
            var head = pos + Vector3.Up * 1.6f;
            var near = _me is not null && pos.DistanceTo(_me.GlobalPosition) < 45;
            if (near && z.Body.Dead && !wasDead) Sfx.PlayVoice(this, "death", head, voicePitch, 0);
            else if (near && z.Body.Attacking && !wasAttacking) { Sfx.PlayVoice(this, "attack", head, voicePitch, 2); z.NextGroan = now + 1.5; }
            else if (near && !z.Body.Dead && now > z.NextGroan)
            {
                var hunting = state is ZombieState.Chase or ZombieState.Attack;
                z.NextGroan = now + (hunting ? GD.RandRange(2.5, 5) : GD.RandRange(7, 15));
                Sfx.PlayVoice(this, "moan", head, voicePitch, hunting ? 0 : -7);
            }
            _zombies[id] = z;
        }
        foreach (var gone in _zombies.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _zombies[gone].Body.QueueFree();
            _zombies.Remove(gone);
        }
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("ClientGame.I");
        StreamLoot();
        var t = (float)Math.Min(delta * 12, 1);
        foreach (var (_, o) in _others)
        {
            o.Body.GlobalPosition = o.Body.GlobalPosition.Lerp(o.Target, t);
            o.Body.Rotation = o.Body.Rotation with { Y = Mathf.LerpAngle(o.Body.Rotation.Y, o.Yaw, t) };
            o.Body.Speed = Mathf.Lerp(o.Body.Speed, o.Body.GlobalPosition.DistanceTo(o.Target) * 12, Mathf.Min(1, (float)delta * 10));
        }
        var eye = GetViewport().GetCamera3D()?.GlobalPosition ?? Vector3.Zero;
        foreach (var (_, z) in _zombies)
        {
            // Far infected are hidden and not animated (skinning 240 characters every frame costs more than drawing them).
            var reach = _me?.ScopeView == true ? 950f : 170f;   // through a scope the far ones are drawn too
            var far = z.Target.DistanceSquaredTo(eye) > reach * reach;
            if (far == z.Body.Visible)
            {
                z.Body.Visible = !far;
                z.Body.ProcessMode = far ? ProcessModeEnum.Disabled : ProcessModeEnum.Inherit;
            }
            if (far) { z.Body.GlobalPosition = z.Target; continue; }
            z.Body.GlobalPosition = z.Body.GlobalPosition.Lerp(z.Target, t);
            z.Body.Rotation = z.Body.Rotation with { Y = Mathf.LerpAngle(z.Body.Rotation.Y, z.Yaw, t) };
        }
        if (_me is null) return;

        // Region / clock.
        _hour = (_hour + (float)delta * 6f / 3600f) % 24f;
        var region = _world?.RegionAt(_me.GlobalPosition);
        _hud.SetRegion(region?.Name ?? "Floresta", region?.DangerTier ?? 1, _hour);
        _hud.SetCrosshair(!_inv.IsOpen && !_map.IsOpen && _alive);
        _hud.SetHeading(_me.Rotation.Y);
        if (_map.CompassTarget(_me.GlobalPosition) is { } mk)
        {
            var dx = mk.X - _me.GlobalPosition.X;
            var dz = mk.Y - _me.GlobalPosition.Z;
            _hud.SetMarker(Mathf.PosMod(-Mathf.RadToDeg(Mathf.Atan2(-dx, -dz)), 360f), Mathf.Sqrt(dx * dx + dz * dz));
        }
        else _hud.SetMarker(null, 0);

        // Interaction prompt: the item, body or door the player is facing wins over one that is merely closer, and
        // nothing is reachable through a wall or a closed door.
        _nearContainer = null;
        _nearDoor = -1;
        var eyeAt = _me.Eye;
        var look = -_me.Camera.GlobalBasis.Z;
        var lookFlat = new Vector2(look.X, look.Z).Normalized();
        float Score(Vector3 target, float dist)
        {
            var to = new Vector2(target.X - eyeAt.X, target.Z - eyeAt.Z);
            var facing = to.LengthSquared() > 1e-4f ? lookFlat.Dot(to.Normalized()) : 1f;
            return dist * (1.75f - 0.75f * facing);
        }
        var bestScore = float.MaxValue;
        foreach (var id in _nearLoot)
        {
            if (!_loot.TryGetValue(id, out var l) || l.Item == "") continue;   // empty spot: nothing lies there
            var d = l.Pos.DistanceTo(_me.GlobalPosition);
            if (d >= 2.6f) continue;
            var sc = Score(l.Pos, d);
            if (sc < bestScore && CanReach(eyeAt, l.Pos + Vector3.Up * 0.12f)) { bestScore = sc; _nearContainer = id; }
        }
        foreach (var (id, c) in _corpses)
        {
            var d = c.Pos.DistanceTo(_me.GlobalPosition);
            if (d >= 2.6f) continue;
            var sc = Score(c.Pos, d);
            if (sc < bestScore && CanReach(eyeAt, c.Pos + Vector3.Up * 0.25f)) { bestScore = sc; _nearContainer = id; }
        }
        if (_world is not null)
        {
            var chest = _me.GlobalPosition + Vector3.Up;
            foreach (var def in _nearDoors)
            {
                var dd = def.Center.DistanceTo(chest);
                if (dd >= 1.9f) continue;
                var sc = Score(def.Center, dd);
                if (sc < bestScore) { bestScore = sc; _nearDoor = def.Id; _nearContainer = null; }
            }
        }
        var nearSpot = _world is null || _nearDoor >= 0 ? null : _world.Traders.FirstOrDefault(t => t.Pos.DistanceTo(_me.GlobalPosition) < 3.8f);
        _nearTrader = nearSpot is not null;
        if (_nearTrader) _nearContainer = null;
        if (!_inv.IsOpen)
            _hud.SetPrompt(!_alive || _trader.IsOpen ? "" : _nearTrader ? (nearSpot!.Market == "legal" ? $"[E] Comprar — {nearSpot.Title.ToLowerInvariant()}" : "[E] Negociar no mercado negro") : _nearDoor >= 0 ? (_world!.DoorNodes.TryGetValue(_nearDoor, out var dn) && dn.IsOpen ? "[E] Fechar porta" : "[E] Abrir porta")
                : _nearContainer is null ? "" : _corpses.ContainsKey(_nearContainer) ? "[E] Revistar corpo" : $"[E] Pegar {_loot[_nearContainer].Name}");
        StructuresNear();
        TickCharges();
        if (!_inv.IsOpen && _alive && ChargePrompt() is { } chargeLine) _hud.SetPrompt(chargeLine);

        VehicleTick(delta);

        // Firing (automatic weapons fire while held).
        var w = ItemRules.Weapons.GetValueOrDefault(_weapon, ItemRules.Fists);
        var wantsFire = w.Mode == FireMode.Auto ? Input.IsActionPressed("fire") : Input.IsActionJustPressed("fire");
        if (wantsFire && CanAct() && !_me.Swimming && !_me.Consuming && !_me.Mantling && !IsReloading && Time.GetTicksMsec() / 1000.0 >= _nextShot)
        {
            _nextShot = Time.GetTicksMsec() / 1000.0 + w.SecondsPerShot;
            var origin = _me.ShotOrigin;
            var aim = AimTarget(_me.AimPoint(w.Range));
            var dir = (aim - origin).Normalized();
            // Infected are judged here, on the bodies as drawn (what was aimed at); the server checks the claim.
            if (w.Mode == FireMode.Melee) ToServer(GameNet.MethodName.Fire, origin, dir);
            else
            {
                var seen = SeenZombie(aim, w.Range);
                ToServer(GameNet.MethodName.FireSeen, origin, dir, seen?.Id ?? -1, seen?.At ?? Vector3.Zero, seen?.Zone ?? 0);
            }
            DebugShotsSent++;
            if (w.Mode == FireMode.Melee) _me.Swing();
            else if (_mag > 0)
            {
                _me.Kick(w.Recoil * ItemRules.RecoilFactor(_view));
                // Heard the instant the trigger breaks, not a network round trip later.
                Sfx.PlayGun(this, ItemRules.GunSounds[ItemRules.GunSoundIndex(_weapon)], _me.Eye, _me.Eye, _suppressed);
                _predictedShots = Mathf.Min(_predictedShots + 1, 8);
                _mag--;
            }
        }
        if (Input.IsActionJustPressed("light") && CanAct()) _me.ToggleTorch();
        if (Input.IsActionJustPressed("inspect") && CanAct()) _me.Inspect();
        if (Input.IsActionJustPressed("nvg") && CanAct()) ToggleThermal();
        if (_thermal) ThermalTick();
        Underwater();
        var aiming = (Input.IsActionPressed("aim") && CanAct() || DebugForceAim) && w.Mode != FireMode.Melee && _weapon != "";
        _me.Aiming = aiming;
        // Magnified scopes: once the rifle is at the eye, the view goes through the scope (picture + real zoom).
        var scoped = aiming && !_me.ThirdPerson && WeaponModels.Optic(_view) == "scope" && _me.AdsAmount > 0.85f;
        _me.ScopeView = scoped;
        _hud.SetScope(scoped, scoped ? 75f / (WeaponModels.ScopeFov(_view) / _scopeZoom) : 0);
        _hud.SetCrosshair(!scoped);
        if (!aiming) _scopeZoom = 1;
        if (scoped) _me.Camera.Fov = WeaponModels.ScopeFov(_view) / _scopeZoom;
        else
        {
            var fov = !aiming ? 75 : _weapon.StartsWith("sniper") ? 40 : _weapon.StartsWith("pistol") ? 62 : 54;
            _me.Camera.Fov = Mathf.Lerp(Mathf.Max(_me.Camera.Fov, 40), fov, (float)delta * 10);
        }
    }

    // ------------------------------------------------------------------ thermal night vision (rare_nvg, key N)

    bool _thermal;
    CanvasLayer? _thermalLayer;
    ShaderMaterial? _thermalPost;
    static ShaderMaterial? _bodyHeat;
    double _nextThermalScan;
    readonly List<GeometryInstance3D> _heated = new();
    public bool ThermalOn => _thermal;
    public void DebugThermalPost(bool on) { if (_thermalLayer is not null) _thermalLayer.Visible = on; }

    bool HasNightVision()
    {
        if (_lastInventory is not { } inv || !inv.TryGetProperty("items", out var items)) return false;
        foreach (var it in items.EnumerateArray())
            if (it.GetProperty("definitionId").GetString() == "rare_nvg") return true;
        return false;
    }

    public void ToggleThermal()
    {
        if (!_thermal && !HasNightVision()) { _hud.Notice("Você precisa dos óculos de visão noturna térmica.", Ui.Muted); return; }
        SetThermal(!_thermal);
        Sfx.Play2D(this, _thermal ? "beep" : "click", -12, _thermal ? 1.3f : 1f);
        _hud.Notice(_thermal ? "Visão térmica ligada (N)" : "Visão térmica desligada", Ui.Muted);
    }

    void SetThermal(bool on)
    {
        _thermal = on;
        _atmo.NightVision = on;
        if (on && _thermalLayer is null)
        {
            _thermalPost = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/thermal_post.gdshader") };
            _thermalLayer = new CanvasLayer { Name = "Thermal", Layer = -1 };
            _thermalLayer.AddChild(new ColorRect { Material = _thermalPost, MouseFilter = Control.MouseFilterEnum.Ignore, AnchorRight = 1, AnchorBottom = 1 });
            AddChild(_thermalLayer);
        }
        if (_thermalLayer is not null) _thermalLayer.Visible = on;
        if (!on)
        {
            foreach (var g in _heated) if (IsInstanceValid(g)) g.MaterialOverlay = null;
            _heated.Clear();
        }
        _nextThermalScan = 0;
    }

    /// <summary>Living bodies glow hot (the dead cool off); the goggles switch off if they leave the backpack.</summary>
    void ThermalTick()
    {
        var now = Time.GetTicksMsec() / 1000.0;
        _thermalPost?.SetShaderParameter("time_seed", (float)(now % 100));
        if (now < _nextThermalScan) return;
        _nextThermalScan = now + 0.3;
        if (!HasNightVision()) { SetThermal(false); _hud.Notice("Visão térmica desligada", Ui.Muted); return; }
        _bodyHeat ??= new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/thermal_body.gdshader") };
        foreach (var g in _heated) if (IsInstanceValid(g)) g.MaterialOverlay = null;
        _heated.Clear();
        void Heat(Humanoid body)
        {
            if (body.Dead || !body.Visible) return;
            foreach (var n in body.FindChildren("*", "GeometryInstance3D", true, false))
                if (n is GeometryInstance3D g && g is MeshInstance3D) { g.MaterialOverlay = _bodyHeat; _heated.Add(g); }
        }
        foreach (var (_, z) in _zombies) Heat(z.Body);
        foreach (var (_, o) in _others) Heat(o.Body);
    }

    float _scopeZoom = 1;
    public float ScopeZoom => _scopeZoom;
    public void DebugScopeWheel(bool zoomIn) => _scopeZoom = Mathf.Clamp(_scopeZoom * (zoomIn ? 1.15f : 1 / 1.15f), 1f, _weapon == "sniper_longwatch" ? 4f : _weapon.StartsWith("sniper") ? 3f : 1.75f);

    /// <summary>Clear line from the eye to the item: no wall, floor or closed door in between.</summary>
    bool CanReach(Vector3 from, Vector3 to)
    {
        var q = PhysicsRayQueryParameters3D.Create(from, to, WorldGen.LayerWorld);
        q.CollideWithAreas = false;
        if (_me is not null) q.Exclude = [_me.GetRid()];
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(q);
        return hit.Count == 0 || ((Vector3)hit["position"]).DistanceTo(to) < 0.3f;
    }

    bool CanAct() => _me is not null && _alive && !KeypadOpen && !_inv.IsOpen && !_map.IsOpen && !_trader.IsOpen && !_staff.IsOpen && _driving is null && !_pause.Visible && !_chat.Visible && Input.MouseMode == Input.MouseModeEnum.Captured;

    public override void _UnhandledInput(InputEvent e)
    {
        if (_me is null) return;
        if (e.IsActionPressed("ui_cancel"))
        {
            if (KeypadOpen) CloseKeypad();
            else if (_chat.Visible) { _chat.Visible = false; Input.MouseMode = Input.MouseModeEnum.Captured; }
            else if (_staff.IsOpen) _staff.Close();
            else if (_inv.IsOpen) _inv.Close();
            else if (_map.IsOpen) _map.Close();
            else if (_alive)
            {
                _pause.Visible = !_pause.Visible;
                Input.MouseMode = _pause.Visible ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Captured;
            }
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_chat.Visible || _pause.Visible || !_alive || _staff.IsOpen || KeypadOpen) return;
        if (e.IsActionPressed("vehicle")) { ToggleVehicle(); GetViewport().SetInputAsHandled(); return; }
        if (e.IsActionPressed("map"))
        {
            if (_inv.IsOpen) _inv.Close();
            _map.Toggle();
        }
        else if (_map.IsOpen) return;
        else if (_me.ScopeView && e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel)
        {
            // Variable-power scope: the wheel turns the magnification ring (snipers go much further).
            var max = _weapon == "sniper_longwatch" ? 4f : _weapon.StartsWith("sniper") ? 3f : 1.75f;
            _scopeZoom = Mathf.Clamp(_scopeZoom * (wheel.ButtonIndex == MouseButton.WheelUp ? 1.15f : 1 / 1.15f), 1f, max);
            Sfx.Play2D(this, "click", -18, 1.8f);
            GetViewport().SetInputAsHandled();
        }
        else if (e.IsActionPressed("inventory"))
        {
            if (_inv.IsOpen) _inv.Close(); else if (!OpenChestInventory()) _inv.Open();
        }
        else if (e.IsActionPressed("interact") && _driving is null)
        {
            if (_inv.IsOpen && _inv.ContainerId is not null) _inv.Close();
            else if (UseStructureNear()) { }
            else if (_nearDoor >= 0) ToServer(GameNet.MethodName.ToggleDoor, _nearDoor);
            else if (_nearTrader) ToServer(GameNet.MethodName.TraderOpen);
            else if (_nearContainer is not null && _loot.ContainsKey(_nearContainer)) PickUp(_nearContainer);
            else if (_nearContainer is not null) ToServer(GameNet.MethodName.OpenContainer, _nearContainer);
        }
        else if (e.IsActionPressed("reload")) StartReload();
        else if (e.IsActionPressed("weapon_1")) DrawSlot(1);
        else if (e.IsActionPressed("weapon_2")) DrawSlot(2);
        else if (e.IsActionPressed("weapon_3")) DrawSlot(3);
        else if (e.IsActionPressed("holster") && _equippedId is not null) ToServer(GameNet.MethodName.Equip, _equippedId);
        else if (e.IsActionPressed("chat"))
        {
            _chat.Visible = true;
            Input.MouseMode = Input.MouseModeEnum.Visible;
            _chat.GrabFocus();
            GetViewport().SetInputAsHandled();
        }
        else if (e is InputEventMouseButton { Pressed: true } && Input.MouseMode != Input.MouseModeEnum.Captured && !_inv.IsOpen && !_map.IsOpen && !_staff.IsOpen)
            Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    // ------------------------------------------------------------------ private state

    public void OnPrivateState(string json)
    {
        var s = JsonDocument.Parse(json).RootElement;
        _hud.SetState(s);
        _weapon = s.GetProperty("weapon").GetString()!;
        _mag = s.GetProperty("mag").GetInt32();
        if (_me is not null)
        {
            _me.Stamina = s.GetProperty("stamina").GetSingle();
            _me.LegFracture = s.GetProperty("legFracture").GetBoolean();
            if (s.TryGetProperty("health", out var hpEl)) _me.LowHealth = hpEl.GetSingle() < 25;
            var sup = s.TryGetProperty("suppressed", out var sp) && sp.GetBoolean();
            _suppressed = sup;
            _view = s.TryGetProperty("view", out var vw) ? vw.GetString() ?? _weapon : _weapon + (sup ? WeaponModels.SuppressedSuffix : "");
            _me.SetWeapon(_view, s.GetProperty("magSize").GetInt32() == 0);
            _me.Noclip = s.TryGetProperty("noclip", out var nc) && nc.GetBoolean();
            _me.Reloading = s.TryGetProperty("reloading", out var rl) && rl.GetBoolean();
        }
    }

    string? _equippedId;

    /// <summary>Keys 1/2/3: draw the best long gun / pistol / melee weapon in the backpack; same key again holsters it.</summary>
    public void DrawSlot(int slot)
    {
        if (_lastInventory is not { } inv) return;
        string? best = null;
        var bestRarity = -1;
        foreach (var it in inv.GetProperty("items").EnumerateArray())
        {
            var def = it.GetProperty("definitionId").GetString()!;
            if (!WeaponModels.InSlot(def, slot)) continue;
            var id = it.GetProperty("id").GetString()!;
            if (id == _equippedId) { best = id; break; }   // already in hand → toggles off
            var rarity = it.TryGetProperty("durability", out var d) && d.ValueKind == JsonValueKind.Number ? (int)d.GetSingle() : 0;
            if (rarity > bestRarity) { bestRarity = rarity; best = id; }
        }
        if (best is null) { _hud.Notice(slot switch { 1 => "Sem arma longa na mochila.", 2 => "Sem pistola na mochila.", _ => "Sem arma branca na mochila." }, Ui.Muted); return; }
        ToServer(GameNet.MethodName.Equip, best);
    }

    ColorRect? _underwater;

    /// <summary>Camera below the sea or lake surface: everything goes murky green-blue.</summary>
    void Underwater()
    {
        if (GetViewport().GetCamera3D() is not { } cam || _world is null) return;
        var c = cam.GlobalPosition;
        var under = c.Y < WorldGen.WaterLevel + 1.2f && c.Y < Waves.Surface(c) - 0.03f && _world.Height(c.X, c.Z) < WorldGen.WaterLevel;
        if (under && _underwater is null)
        {
            var layer = new CanvasLayer { Name = "Underwater", Layer = -2 };
            _underwater = new ColorRect { Color = new Color(0.05f, 0.22f, 0.24f, 0.78f), MouseFilter = Control.MouseFilterEnum.Ignore, AnchorRight = 1, AnchorBottom = 1 };
            layer.AddChild(_underwater);
            AddChild(layer);
        }
        if (_underwater is not null && _underwater.Visible != under) _underwater.Visible = under;
    }

    Shark? _shark;
    /// <summary>Test hook: the shark's state as this client sees it ("" when none).</summary>
    public Vector3? DebugSharkAt => _shark is not null && IsInstanceValid(_shark) ? _shark.GlobalPosition : null;
    public string DebugShark => _shark is not null && IsInstanceValid(_shark) ? _shark.State.ToString() : "";

    /// <summary>The open sea's shark: 1 = it comes circling, 2 = it strikes, 0 = it gives up and swims off.</summary>
    public void OnShark(int phase, Vector3 at)
    {
        if (_me is null) return;
        if (phase == 1)
        {
            if (_shark is not null && IsInstanceValid(_shark)) _shark.QueueFree();
            var start = at + new Vector3(18, 0, 0).Rotated(Vector3.Up, (float)GD.RandRange(0, Mathf.Tau));
            _shark = new Shark { Name = "Shark", Prey = _me, Position = start with { Y = WorldGen.WaterLevel - 0.5f } };
            AddChild(_shark);
            Sfx.Play2D(this, "groan_low", -14, 0.45f);
        }
        else if (_shark is not null && IsInstanceValid(_shark))
        {
            if (phase == 2)
            {
                _shark.Attack();
                _me.Shake(1.2f);
                Burst(at + Vector3.Up * 1.2f, new Color(0.45f, 0.02f, 0.02f), 40);
                Sfx.PlayAt(this, "impact_meat", at, 4, 0.7f, 60);
            }
            else _shark.Leave();
        }
    }

    readonly Dictionary<int, List<Node3D>> _glassCracks = new();
    /// <summary>Test hooks: cracks drawn and panes seen shattering.</summary>
    public int DebugGlassCracks, DebugGlassShattered;

    public void OnGlassCracked(int id, Vector3 at, Vector3 dir)
    {
        if (_world is null || id < 0 || id >= _world.Windows.Count) return;
        var crack = GlassFx.Crack(_world.Windows[id], at, dir);
        AddChild(crack);
        if (!_glassCracks.TryGetValue(id, out var list)) _glassCracks[id] = list = [];
        list.Add(crack);
        DebugGlassCracks++;
        Sfx.PlayAt(this, "glass_crack", at, -2, (float)GD.RandRange(0.9, 1.15), 70);
    }

    public void OnGlassBroken(int id, Vector3 at, Vector3 dir, bool fx)
    {
        if (_world is null || id < 0 || id >= _world.Windows.Count) return;
        _world.BreakWindow(id);
        if (_glassCracks.Remove(id, out var list))
            foreach (var c in list) if (IsInstanceValid(c)) c.QueueFree();
        if (!fx) return;
        var win = _world.Windows[id];
        AddChild(GlassFx.Shatter(win, at, dir));
        DebugGlassShattered++;
        Sfx.PlayAt(this, "glass_break", win.Xf.Origin, 3, (float)GD.RandRange(0.92, 1.08), 110);
    }

    public void OnDoorState(int id, bool open)
    {
        if (_world is not null && _world.DoorNodes.TryGetValue(id, out var door)) door.SetOpen(open);
    }

    /// <summary>Test hook: door nearest to the player, or -1.</summary>
    public int DebugNearDoor => _nearDoor;
    public string DebugPrompt => _hud.LastPrompt;
    public string? DebugNearContainer => _nearContainer;
    public List<(string Id, Vector3 Pos)> DebugLootSpots() => _loot.Where(kv => kv.Value.Item != "").Select(kv => (kv.Key, kv.Value.Pos)).ToList();

    /// <summary>Test hook: stand in front of a house door (outside), facing it.</summary>
    public bool DebugGoToDoor(int index)
    {
        if (_world is null || _me is null) return false;
        // Negative index: the n-th house front door (house doors are the 1.1 m wide ones).
        var houses = _world.Doors.FindAll(x => x.Width > 1.0f);
        if (index < 0) { if (-index - 1 >= houses.Count) return false; index = houses[-index - 1].Id; }
        if (index >= _world.Doors.Count) return false;
        var def = _world.Doors[index];
        var outward = def.Hinge.Basis.Z with { Y = 0 };
        outward = outward.Normalized();
        DebugTeleport(def.Center + outward * 1.5f, Mathf.Atan2(outward.X, outward.Z));
        return true;
    }

    /// <summary>Test hook: step through the door into the room behind it, looking in.</summary>
    public void DebugEnterDoor(int id, float depth = 2.6f)
    {
        var def = _world!.Doors[id];
        var outward = (def.Hinge.Basis.Z with { Y = 0 }).Normalized();
        var p = def.Center - outward * depth;
        DebugServerTeleport?.Invoke(p);
        _me!.Teleport(p with { Y = def.Hinge.Origin.Y + 0.1f });
        _me.Rotation = new Vector3(0, Mathf.Atan2(outward.X, outward.Z), 0);
    }

    public bool DebugDoorOpen(int id) => _world!.DoorNodes[id].IsOpen;

    public void DebugToggleDoor() { if (_nearDoor >= 0) ToServer(GameNet.MethodName.ToggleDoor, _nearDoor); }

    public void OnPlayerLook(int peer, string look)
    {
        _looks[peer] = look;
        if (peer == Multiplayer.GetUniqueId()) { _me?.SetOutfit(look); return; }
        if (_others.TryGetValue(peer, out var o)) o.Body.SetOutfit(look);
    }

    public void OnPlayerWeapon(int peer, string weaponId)
    {
        _held[peer] = weaponId;
        if (_others.TryGetValue(peer, out var o)) o.Body.SetHeld(weaponId);
    }

    public void OnInventory(string json)
    {
        _lastInventory = JsonDocument.Parse(json).RootElement;
        var eq = _lastInventory.Value.GetProperty("equipped");
        _equippedId = eq.ValueKind == JsonValueKind.String ? eq.GetString() : null;
        _inv.SetInventory(_lastInventory.Value);
    }

    public void OnContainer(string json)
    {
        _lastContainer = JsonDocument.Parse(json).RootElement;
        _inv.ShowContainer(_lastContainer.Value);
    }

    // ------------------------------------------------------------------ debug hooks (automated test)

    JsonElement? _lastInventory, _lastContainer;
    public Action<Vector3>? DebugServerTeleport;

    public string DebugSummary() =>
        $"loot={_loot.Count} withItems={_loot.Values.Count(l => l.Item != "")} infected={_zombies.Count} otherPlayers={_others.Count} corpses={_corpses.Count} " +
        $"inventoryItems={(_lastInventory?.GetProperty("items").GetArrayLength() ?? -1)} pos={_me?.GlobalPosition} " +
        $"fps={Engine.GetFramesPerSecond()} triangles={RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalPrimitivesInFrame):N0} drawCalls={RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalDrawCallsInFrame)}";

    public void DebugTeleport(Vector3 xz, float yaw)
    {
        if (_me is null || _world is null) return;
        var p = _world.Ground(xz.X, xz.Z) + Vector3.Up * 0.3f;
        DebugServerTeleport?.Invoke(p);
        _me.Teleport(p);
        _me.Rotation = new Vector3(0, yaw, 0);
    }

    /// <summary>Test hook: stand in the street in front of the n-th building signed <paramref name="text"/>, facing it.</summary>
    public bool DebugGoToLandmark(string text, int index = 0, float distance = 22)
    {
        var hits = _world?.Landmarks.FindAll(l => l.Text == text);
        if (hits is null || hits.Count <= index || _me is null) return false;
        var (_, pos, facing) = hits[index];
        var flat = new Vector3(facing.X, 0, facing.Z).Normalized();
        DebugTeleport(pos + flat * distance, Mathf.Atan2(flat.X, flat.Z));
        return true;
    }

    public bool DebugGoToLoot(Vector3? at = null)
    {
        var target = at ?? _loot.Where(l => l.Value.Item != "").Select(l => l.Value.Pos).Cast<Vector3?>().FirstOrDefault();
        if (target is not { } t || _me is null) return false;
        var p = t + new Vector3(0, 0.3f, 1.2f);
        DebugServerTeleport?.Invoke(p);
        _me.Teleport(p);
        _me.Rotation = Vector3.Zero;
        return true;
    }

    /// <summary>Stands 1.4 m from a point facing it and attacks with whatever is equipped.</summary>
    public void DebugFaceAndAttack(Vector3 target)
    {
        if (_me is null) return;
        var dir = (target - _me.GlobalPosition) with { Y = 0 };
        _me.Rotation = new Vector3(0, Mathf.Atan2(-dir.X, -dir.Z), 0);
        var eye = _me.Eye;
        ToServer(GameNet.MethodName.Fire, eye, ((target + Vector3.Up * 1.2f) - eye).Normalized());
    }

    public void DebugRespawn() => ToServer(GameNet.MethodName.RequestRespawn);
    public void DebugReload() => StartReload();

    // Reloading: the trigger is dead from the key press (before the server confirms) until the server says it is done.
    double _reloadPressedAt = -10;
    bool IsReloading => _me is not null && (_me.Reloading || Time.GetTicksMsec() / 1000.0 - _reloadPressedAt < 0.6);
    public bool DebugReloading => IsReloading;
    public int DebugMagCount => _mag;
    public int DebugShotsSent { get; private set; }
    public string DebugFireState => $"canAct={CanAct()} mouse={Input.MouseMode} consuming={_me?.Consuming} mantle={_me?.Mantling} reloading={IsReloading} weapon={_weapon} alive={_alive}";

    void StartReload()
    {
        var w = ItemRules.Weapons.GetValueOrDefault(_weapon, ItemRules.Fists);
        if (w.Mode != FireMode.Melee && _weapon != "" && _mag < w.Magazine) _reloadPressedAt = Time.GetTicksMsec() / 1000.0;
        ToServer(GameNet.MethodName.Reload);
    }

    public string DebugWeapon => $"{_weapon} mag={_mag}";

    /// <summary>Test hook: hold the aim button.</summary>
    public bool DebugForceAim;

    /// <summary>Test hook: drop the first carried item whose id starts with the prefix.</summary>
    /// <summary>Test hook: send a chat line exactly as if typed and submitted with Enter.</summary>
    public void DebugChat(string text) => _chat.EmitSignal(LineEdit.SignalName.TextSubmitted, text);

    /// <summary>Test hook: use (eat/drink/apply) the first carried item whose id starts with the prefix.</summary>
    public bool DebugUse(string prefix)
    {
        if (_lastInventory is not { } inv) return false;
        foreach (var it in inv.GetProperty("items").EnumerateArray())
            if (it.GetProperty("definitionId").GetString()!.StartsWith(prefix))
            {
                ToServer(GameNet.MethodName.UseItem, it.GetProperty("id").GetString()!);
                return true;
            }
        return false;
    }

    public string DebugHudText() => _hud.DebugText();

    public bool DebugDrop(string prefix)
    {
        if (_lastInventory is not { } inv) return false;
        foreach (var it in inv.GetProperty("items").EnumerateArray())
            if (it.GetProperty("definitionId").GetString()!.StartsWith(prefix))
            {
                ToServer(GameNet.MethodName.DropItem, it.GetProperty("id").GetString()!);
                return true;
            }
        return false;
    }

    public string DebugNearby() => string.Join(", ", NearbyGround().Select(n => n.Def));

    /// <summary>Test hook: pick the nearest ground item (as dragging it to the backpack, or onto the body).</summary>
    public void DebugPickUpNearest(bool wear)
    {
        if (NearbyGround() is { Count: > 0 } near) ToServer(GameNet.MethodName.PickUpItem, near[0].Cid, "", wear);
    }

    /// <summary>Test hook: put on / take off the first carried item whose id starts with the prefix.</summary>
    public bool DebugWear(string prefix, bool on)
    {
        if (_lastInventory is not { } inv) return false;
        foreach (var it in inv.GetProperty("items").EnumerateArray())
            if (it.GetProperty("definitionId").GetString()!.StartsWith(prefix))
            {
                ToServer(GameNet.MethodName.SetWorn, it.GetProperty("id").GetString()!, on);
                return true;
            }
        return false;
    }

    public bool DebugEquip(string definitionId)
    {
        if (_lastInventory is not { } inv) return false;
        foreach (var it in inv.GetProperty("items").EnumerateArray())
            if (it.GetProperty("definitionId").GetString() == definitionId)
            {
                ToServer(GameNet.MethodName.Equip, it.GetProperty("id").GetString()!);
                return true;
            }
        return false;
    }

    public void DebugUnscrew(string def)
    {
        if (_lastInventory is not { } inv) return;
        foreach (var it in inv.GetProperty("items").EnumerateArray())
            if (it.GetProperty("definitionId").GetString() == def)
                ToServer(GameNet.MethodName.UseItem, "detach:" + it.GetProperty("id").GetString()!);
    }

    public void DebugDetach(string def, string token)
    {
        if (_lastInventory is not { } inv) return;
        foreach (var it in inv.GetProperty("items").EnumerateArray())
            if (it.GetProperty("definitionId").GetString() == def)
            {
                ToServer(GameNet.MethodName.UseItem, "detach:" + it.GetProperty("id").GetString()! + ":" + token);
                return;
            }
    }

    public string DebugInventoryList() => _lastInventory is { } inv
        ? string.Join(", ", inv.GetProperty("items").EnumerateArray().Select(i => $"{i.GetProperty("definitionId").GetString()} x{i.GetProperty("quantity").GetInt32()}"))
        : "(none)";

    /// <summary>Performance probe: toggles one rendering feature.</summary>
    public void DebugToggle(string feature, bool on)
    {
        var env = _atmo.GetChildren().OfType<WorldEnvironment>().First().Environment;
        switch (feature)
        {
            case "volumetric": env.VolumetricFogEnabled = on; break;
            case "ssao": env.SsaoEnabled = on; break;
            case "glow": env.GlowEnabled = on; break;
            case "shadows": foreach (var l in _atmo.GetChildren().OfType<DirectionalLight3D>()) l.ShadowEnabled = on && l.LightEnergy > 0.2f; break;
            case "grass": foreach (var g in GetChildren().OfType<GrassField>()) g.Visible = on; break;
            case "vegetation":
                if (_world?.Streamer is { } streamer) streamer.ForceAll(on);
                else foreach (var m in GetNode("WorldVisual").GetChildren().OfType<MultiMeshInstance3D>()) m.Visible = on;
                break;
            case "terrain":
                foreach (var m in GetNode("WorldVisual").GetChildren().OfType<MeshInstance3D>().Where(n => n.Name.ToString().StartsWith("Terrain"))) m.Visible = on;
                break;
        }
    }

    public void DebugOpenNearest()
    {
        if (_nearContainer is not null) ToServer(GameNet.MethodName.OpenContainer, _nearContainer);
    }

    /// <summary>Test hook: press E on the nearest item lying on the ground.</summary>
    public string DebugPickNearest()
    {
        if (_nearContainer is null || !_loot.TryGetValue(_nearContainer, out var l)) return "";
        PickUp(_nearContainer);
        return l.Item;
    }

    void PickUp(string id)
    {
        ToServer(GameNet.MethodName.PickUp, id);
        Sfx.Play2D(this, "click", -6, 0.6f);
    }

    public void DebugTakeFirst()
    {
        if (_lastContainer is not { } c || c.GetProperty("items").GetArrayLength() == 0) return;
        ToServer(GameNet.MethodName.TakeItem, c.GetProperty("id").GetString()!, c.GetProperty("items")[0].GetProperty("id").GetString()!);
    }

    // ------------------------------------------------------------------ loot & corpses

    /// <summary>A loot spot: the item lies on the floor at the same place every restock (nothing shows when it is empty).</summary>
    public int DebugFloatingLoot;
    public Vector3 DebugFloatingAt;
    void AddLoot(string id, Vector3 pos, string item, string name)
    {
        // Rest it on the real floor: a pile reported a little high (or a spot whose shelf is gone) must not float.
        var floor = FloorSnap.Snap(this, pos, 0.25f, 2.5f);
        if (floor.Y < pos.Y - 0.12f) { DebugFloatingLoot++; DebugFloatingAt = pos; }
        if (floor.Y < pos.Y + 0.3f) pos = floor;
        _loot[id] = (null, pos, "", "");
        OnLootState(id, item, name);
        _nextLootStream = 0;
    }

    /// <summary>Items lying within reach of the local player, nearest first (inventory "No chão" panel).</summary>
    List<(string Cid, string Def, string Name)> NearbyGround()
    {
        if (_me is null) return [];
        var me = _me.GlobalPosition;
        return _loot.Where(l => l.Value.Item != "" && l.Value.Pos.DistanceTo(me) < 2.8f)
            .OrderBy(l => l.Value.Pos.DistanceTo(me)).Take(12)
            .Select(l => (l.Key, l.Value.Item, l.Value.Name)).ToList();
    }

    /// <summary>Something a player dropped: a new pile on the ground.</summary>
    public void OnGroundAdded(string id, Vector3 pos, string item, string name)
    {
        if (_loot.ContainsKey(id)) OnLootState(id, item, name);
        else AddLoot(id, pos, item, name);
    }

    public void OnLootState(string id, string item, string name)
    {
        if (!_loot.TryGetValue(id, out var l)) return;
        if (l.Item != item && l.Node is not null)
        {
            // The model is rebuilt by the streaming pass (now, if it is close).
            l.Node.QueueFree();
            l = l with { Node = null };
            _nextLootStream = 0;
        }
        _loot[id] = l with { Item = item, Name = name };
    }

    public void OnCorpseAdded(string id, Vector3 pos, string name, string model)
    {
        if (_corpses.ContainsKey(id)) return;
        var body = Humanoid.Create(HumanoidStyle.Survivor, model);
        body.Dead = true;
        AddChild(body);
        body.GlobalPosition = pos;
        body.AddChild(new Label3D { Text = name, Position = new Vector3(0, 0.6f, 0), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, FontSize = 22, Modulate = new Color(1, 1, 1, 0.5f) });
        _corpses[id] = (body, pos);
    }

    public void OnCorpseRemoved(string id)
    {
        if (_corpses.Remove(id, out var c)) c.Node.QueueFree();
    }

    // ------------------------------------------------------------------ effects

    public void OnEffect(int kind, Vector3 a, Vector3 b)
    {
        if (kind >= 20 && kind < 20 + ItemRules.GunSounds.Length || kind >= 40 && kind < 40 + ItemRules.GunSounds.Length)
        {
            var quiet = kind >= 40;
            if (_predictedShots > 0 && _me is not null && a.DistanceTo(_me.Eye) < 2.5f) _predictedShots--;
            else Sfx.PlayGun(this, ItemRules.GunSounds[kind - (quiet ? 40 : 20)], a, GetViewport().GetCamera3D()?.GlobalPosition ?? a, quiet);
            var gun = ItemRules.GunSounds[kind - (quiet ? 40 : 20)];
            Tracer(a, b, quiet, gun.StartsWith("pistol") || gun.StartsWith("smg") ? "pistol" : gun.StartsWith("shotgun") ? "shotgun" : "rifle");
            foreach (var o in _others.Values)
                if (o.Body.GlobalPosition.DistanceSquaredTo(a - Vector3.Up * 1.4f) < 1.4f) { o.Body.TriggerRecoil(); break; }
            if (!quiet) Flash(a);   // a suppressor also hides most of the muzzle flash
            return;
        }
        switch (kind)
        {
            case 1: case 4: case 5:
                Sfx.PlayAt(this, kind == 4 ? "shotgun" : kind == 5 ? "shot_heavy" : "shot", a, kind == 5 ? 4 : 0, (float)GD.RandRange(0.93, 1.07), 400);
                Tracer(a, b);
                Flash(a);
                break;
            case 6:
                Sfx.PlayAt(this, "slash", a, -6, (float)GD.RandRange(0.9, 1.15), 30);
                // Another player's strike: play it on their body (the local one animates when the button is pressed).
                foreach (var o in _others.Values)
                    if (o.Body.GlobalPosition.DistanceTo(a - Vector3.Up * 1.5f) < 1.2f) { o.Body.TriggerSlash(); break; }
                break;
            case 2: Burst(a, new Color(0.35f, 0.02f, 0.02f), 14); Sfx.PlayAt(this, "impact_meat", a, -8, (float)GD.RandRange(0.9, 1.1), 35); break;
            case 3:
                Ashkarrow.World.Explosion.Impact(this, a, b);
                Sfx.PlayAt(this, ImpactSound(a), a, -12, (float)GD.RandRange(0.85, 1.2), 45);
                break;
            case 7:
                Sfx.PlayAt(this, ReloadSound((int)b.X), a, -4, 1, 25);
                foreach (var o in _others.Values)
                    if (o.Body.GlobalPosition.DistanceSquaredTo(a - Vector3.Up * 1.4f) < 1.4f) { o.Body.TriggerReload(b.X is 0 or 1 ? 2f : 2.8f); break; }
                break;
            case 12: Sfx.Play2D(this, "reload", -10, 0.7f); break;   // screwing a suppressor on/off
            case 13:
                // Someone with a fever coughs (the local player: the view jerks with it).
                Sfx.Cough(this, a, b.X);
                if ((int)b.Y == Multiplayer.GetUniqueId() && _me is not null) { _me.Shake(0.5f); _me.Kick(1.2f); DebugCoughsHeard++; }
                break;
            case 14: BlastNear(b.X); break;
            case 8: Sfx.Play2D(this, "eat", -6); break;
            case 9: Sfx.Play2D(this, "click", -4); _hud.Notice("Sem munição — R para recarregar", Ui.Muted); break;
            case 10: _hud.HitMarker(false); Sfx.Play2D(this, "hit", -10, 1.4f); break;
            case 11: _hud.HitMarker(true); Sfx.Play2D(this, "hit", -6, 0.8f); break;
        }
    }

    /// <summary>Bullet hitting the world: dull stone on the ground and walls, wood or metal when something of that
    /// kind is right there (judged by the collider's name).</summary>
    string ImpactSound(Vector3 at)
    {
        var hit = GetWorld3D().DirectSpaceState.IntersectShape(new PhysicsShapeQueryParameters3D
        {
            Shape = new SphereShape3D { Radius = 0.08f }, Transform = new Transform3D(Basis.Identity, at), CollisionMask = Ashkarrow.World.WorldGen.LayerWorld,
        }, 1);
        if (hit.Count > 0 && hit[0]["collider"].AsGodotObject() is Node n)
        {
            var name = (n.Name.ToString() + " " + n.GetParent()?.Name).ToLowerInvariant();
            if (name.Contains("car") || name.Contains("vehicle") || name.Contains("metal") || name.Contains("pump") || name.Contains("container")) return "impact_metal";
            if (name.Contains("door") || name.Contains("wood") || name.Contains("crate") || name.Contains("fence")) return "impact_wood";
        }
        return "impact_stone";
    }

    /// <summary>Recorded reload for a weapon class (sent by the server in the reload effect).</summary>
    static string ReloadSound(int kind) => kind switch
    {
        1 => "reload_smg", 2 => "reload_rifle", 3 => "reload_shotgun", 4 => "reload_bolt", _ => "reload_pistol",
    };

    /// <summary>
    /// Shot visuals: the bullet's streak from the muzzle (not the eye — the shooter's own view would hide it), and
    /// the smoke puff at the muzzle. <paramref name="eye"/> is the shot origin from the server.
    /// </summary>
    void Tracer(Vector3 eye, Vector3 to, bool quiet = false, string weapon = "")
    {
        var dir = (to - eye).Normalized();
        if (dir == Vector3.Zero) return;
        Vector3 muzzle;
        var cam = GetViewport().GetCamera3D();
        var mine = _me is not null && eye.DistanceTo(_me.Eye) < 2.5f;
        if (mine && cam is not null && !_me!.ThirdPerson)
            muzzle = cam.GlobalTransform * new Vector3(_me.Aiming ? 0.0f : 0.2f, _me.Aiming ? -0.07f : -0.115f, _me.Aiming ? -0.95f : -0.8f);
        else
        {
            var right = dir.Cross(Vector3.Up).Normalized();
            muzzle = eye + dir * 0.85f + right * 0.12f + Vector3.Down * 0.2f;
        }
        var heavy = weapon.StartsWith("sniper") || weapon.StartsWith("shotgun") || weapon.StartsWith("rifle") || weapon.StartsWith("lmg");
        Ashkarrow.World.Explosion.Tracer(this, muzzle, to, quiet);
        // In first person the muzzle is under a metre from the eye: smaller puffs there, or they fill the screen.
        var near = mine && cam is not null && !_me!.ThirdPerson;
        Ashkarrow.World.Explosion.MuzzleSmoke(this, muzzle, dir, (quiet ? 0.6f : heavy ? 1.3f : 0.85f) * (near ? 0.45f : 1f));
    }

    /// <summary>
    /// The point under the crosshair: the world hit, or nearer, an infected or another survivor the camera ray passes
    /// through (bodies are not physics objects here: tested as upright capsules). The shot is aimed at it from the
    /// shot origin, so it lands under the crosshair at any distance, also in third person.
    /// </summary>
    /// <summary>Test hook: the shot ray the trigger would send now (origin, direction).</summary>
    public (Vector3 Origin, Vector3 Dir) DebugShotRay()
    {
        var w = ItemRules.Weapons.GetValueOrDefault(_weapon, ItemRules.Fists);
        var o = _me!.ShotOrigin;
        return (o, (AimTarget(_me.AimPoint(w.Range)) - o).Normalized());
    }

    /// <summary>The infected the crosshair ray strikes before anything solid: its id, the point and the body part.</summary>
    (int Id, Vector3 At, int Zone)? SeenZombie(Vector3 aim, float range)
    {
        var cam = _me!.Camera.GlobalPosition;
        return SeenZombie(cam, (aim - cam).Normalized(), cam.DistanceTo(_me.AimPoint(range)));
    }

    /// <summary>Test hook: fire the equipped gun from the eye straight at a world point, judged like a real shot.</summary>
    public void DebugFireSeenAt(Vector3 target)
    {
        if (_me is null) return;
        var cam = _me.Camera.GlobalPosition;
        var fwd = (target - cam).Normalized();
        var q = PhysicsRayQueryParameters3D.Create(cam, cam + fwd * 300, 1);
        q.Exclude = [_me.GetRid()];
        var wall = _me.GetWorld3D().DirectSpaceState.IntersectRay(q);
        var wallT = wall.Count > 0 ? cam.DistanceTo((Vector3)wall["position"]) : 300;
        var seen = SeenZombie(cam, fwd, wallT);
        ToServer(GameNet.MethodName.FireSeen, _me.ShotOrigin, ((cam + fwd * 50) - _me.ShotOrigin).Normalized(), seen?.Id ?? -1, seen?.At ?? Vector3.Zero, seen?.Zone ?? 0);
    }

    /// <summary>Test hook: world position of a bone of the nearest infected body as drawn here (null: none).</summary>
    public Vector3? DebugZombieBone(string suffix, bool dead = false)
    {
        if (_me is null) return null;
        var z = _zombies.Values.Where(v => v.Body.Dead == dead).OrderBy(v => v.Body.GlobalPosition.DistanceTo(_me.GlobalPosition)).FirstOrDefault();
        return z.Body is null ? null : z.Body.DebugBone(suffix);
    }

    public int DebugDeadBodies => _zombies.Values.Count(z => z.Body.Dead);

    (int Id, Vector3 At, int Zone)? SeenZombie(Vector3 cam, Vector3 fwd, float wallT)
    {
        (int Id, Vector3 At, int Zone)? best = null;
        var bestT = wallT + 0.05f;
        foreach (var (id, z) in _zombies)
        {
            if (z.Body.Dead || !z.Body.Visible) continue;
            if ((z.Body.GlobalPosition + Vector3.Up - cam).Length() > bestT + 2f) continue;
            if (z.Body.RayHit(cam, fwd, bestT) is { } h && h.T < bestT) { bestT = h.T; best = (id, cam + fwd * h.T, h.Zone); }
        }
        DebugSeenZone = best?.Zone ?? -1;
        return best;
    }

    public int DebugSeenZone = -1;

    Vector3 AimTarget(Vector3 worldHit)
    {
        var cam = _me!.Camera.GlobalPosition;
        var fwd = (worldHit - cam).Normalized();
        var best = cam.DistanceTo(worldHit);
        void Test(Vector3 feet, float height)
        {
            // Closest approach between the ray and the body's axis; inside the radius counts as a hit.
            for (var y = 0.2f; y <= height; y += 0.2f)
            {
                var c = feet + Vector3.Up * y;
                var t = (c - cam).Dot(fwd);
                if (t <= 0.5f || t >= best) continue;
                if ((cam + fwd * t).DistanceTo(c) < 0.32f) best = t;
            }
        }
        foreach (var z in _zombies.Values) Test(z.Body.GlobalPosition, 1.8f);
        foreach (var o in _others.Values) Test(o.Body.GlobalPosition, 1.8f);
        return cam + fwd * best;
    }

    void Flash(Vector3 at)
    {
        var l = new OmniLight3D { LightColor = new Color(1f, 0.7f, 0.35f), LightEnergy = 4, OmniRange = 7 };
        AddChild(l);
        l.GlobalPosition = at;
        GetTree().CreateTimer(0.05).Timeout += l.QueueFree;
    }

    void Burst(Vector3 at, Color color, int amount)
    {
        var p = new CpuParticles3D
        {
            Emitting = true, OneShot = true, Amount = amount, Lifetime = 0.5f, Explosiveness = 1, Spread = 60, Direction = Vector3.Up,
            InitialVelocityMin = 1.5f, InitialVelocityMax = 3.5f, Gravity = new Vector3(0, -9.8f, 0), ScaleAmountMin = 0.6f, ScaleAmountMax = 1.2f,
            Mesh = new SphereMesh { Radius = 0.025f, Height = 0.05f, RadialSegments = 4, Rings = 2 },
        };
        p.Mesh.SurfaceSetMaterial(0, new StandardMaterial3D { AlbedoColor = color, Roughness = 1 });
        AddChild(p);
        p.GlobalPosition = at;
        GetTree().CreateTimer(1.2).Timeout += p.QueueFree;
    }

    // ------------------------------------------------------------------ life cycle events

    public void OnHurt(float amount, Vector3 from)
    {
        _hud.Hurt(amount);
        _me?.Shake(Mathf.Clamp(amount / 20f, 0.2f, 1.2f));
        Sfx.Play2D(this, "hurt", -4, (float)GD.RandRange(0.9, 1.1));
    }

    public void OnDied(string cause)
    {
        _alive = false;
        if (_me is not null) { _me.Alive = false; _me.Velocity = Vector3.Zero; }
        if (_map.IsOpen) _map.Close();
        _inv.Close();
        _pause.Visible = false;
        _death.Show(cause);
    }

    public void OnRespawned(Vector3 pos)
    {
        _alive = true;
        if (_me is not null) { _me.Alive = true; _me.Teleport(pos); }
        _death.Close();
        _hud.Notice("Você renasceu. Encontre suprimentos.", Ui.Olive);
    }

    public void OnNotice(string text) => _hud.Notice(text);

    public void OnAnnouncement(string from, string text) => _hud.Announce(from, text);

    public void OnConsumeStart(string def, float seconds)
    {
        if (def == "veh_fuelcan")
        {
            _hud.Notice($"Abastecendo… ({seconds:0} s)", Ui.Olive);
            Sfx.Play2D(this, "click", -6, 0.5f);
            return;
        }
        if (def == "exp_c4")
        {
            _hud.Notice($"Instalando C4… não se mexa ({seconds:0} s)", Ui.Olive);
            _me?.StartConsume(def, seconds);
            return;
        }
        if (def == "veh_repairkit")
        {
            _hud.Notice($"Reparando o motor… ({seconds:0} s)", Ui.Olive);
            Sfx.Play2D(this, "click", -6, 0.5f);
            return;
        }
        _me?.StartConsume(def, seconds);
        Sfx.Play2D(this, def.StartsWith("drink_") ? "click" : "eat", -10, def.StartsWith("drink_") ? 0.6f : 1f);
    }

    bool _nearTrader;
    readonly List<Humanoid> _traderNpcs = new();

    /// <summary>Black-market screen contents from the server (opens the screen).</summary>
    public void OnTraderData(string json)
    {
        DebugTraderJson = json;
        if (_alive) _trader.Show(json);
    }

    public string DebugTraderJson { get; private set; } = "";
    public bool TraderOpen => _trader.IsOpen;
    public void DebugCloseTrader() => _trader.Close();
    public void DebugTraderRequest() => ToServer(GameNet.MethodName.TraderOpen);
    public void DebugSell(string itemId, int qty) => ToServer(GameNet.MethodName.TraderSell, itemId, qty);
    public void DebugTraderBuy(string def) => ToServer(GameNet.MethodName.TraderBuy, def);

    /// <summary>The traders behind the black-market counter (client-side figures; the server owns the trade).</summary>
    void SpawnTraders()
    {
        if (_world is null || _traderNpcs.Count > 0) return;
        string[] faces = ["m_brian", "m_drake", "m_josh", "m_remy"];
        var n = 0;
        foreach (var t in _world.Traders)
        {
            var legal = t.Market == "legal";
            var npc = Humanoid.Create(HumanoidStyle.Survivor, legal ? faces[n++ % faces.Length] : "m_leonard");
            AddChild(npc);
            npc.GlobalPosition = t.Pos;
            npc.Rotation = new Vector3(0, t.Yaw, 0);
            npc.SetOutfit(legal ? "cloth_flannel,cloth_jeans,cloth_cap" : "cloth_jacket_leather,cloth_cargo,cloth_beanie");
            npc.AddChild(new Label3D { Text = legal ? "Comerciante" : "Mercador", Position = new Vector3(0, 2.1f, 0), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, FontSize = 30, Modulate = new Color(1f, 0.75f, 0.55f) });
            _traderNpcs.Add(npc);
        }
    }

    public void OnClock(float hour, string weather)
    {
        _hour = hour;
        _atmo.Hour = hour;
        _atmo.Weather = weather;
    }

    public void OnCorrect(Vector3 pos) => _me?.Teleport(pos);

    public void OnChat(string from, string text) => _hud.Chat(from, text);

    public override void _PhysicsProcess(double delta) => _atmo.Hour = _hour;
}
