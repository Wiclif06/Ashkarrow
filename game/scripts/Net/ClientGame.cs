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
    LocalPlayer? _me;
    CanvasLayer _ui = null!;
    Hud _hud = null!;
    InventoryUi _inv = null!;
    DeathScreen _death = null!;
    PauseMenu _pause = null!;
    LineEdit _chat = null!;

    readonly Dictionary<int, (Humanoid Body, Label3D Tag, Vector3 Target, float Yaw)> _others = new();
    readonly Dictionary<int, string> _names = new();
    readonly Dictionary<int, (Humanoid Body, Vector3 Target, float Yaw, double NextGroan)> _zombies = new();
    readonly Dictionary<string, (Node3D Node, Vector3 Pos, bool Has, MeshInstance3D Lid)> _loot = new();
    readonly Dictionary<string, (Node3D Node, Vector3 Pos)> _corpses = new();

    string _weapon = "fists";
    int _mag;
    bool _alive = true;
    double _nextShot;
    string? _nearContainer;
    float _hour = 9;
    public Action? OnLeave;
    public Action<string>? OnDisconnected;
    public bool Welcomed { get; private set; }
    public LocalPlayer? Me => _me;
    public Hud Hud => _hud;
    public InventoryUi InventoryScreen => _inv;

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
        };
        root.AddChild(_inv);
        _death = new DeathScreen { OnRespawn = () => ToServer(GameNet.MethodName.RequestRespawn) };
        root.AddChild(_death);
        _pause = new PauseMenu
        {
            OnResume = () => { _pause.Visible = false; Input.MouseMode = Input.MouseModeEnum.Captured; },
            OnLeave = () => OnLeave?.Invoke(),
        };
        root.AddChild(_pause);
        _chat = new LineEdit { Visible = false, PlaceholderText = "Mensagem (proximidade)…", CustomMinimumSize = new Vector2(420, 34) };
        _chat.SetAnchorsPreset(Control.LayoutPreset.BottomLeft, true);
        _chat.OffsetLeft = 28; _chat.OffsetTop = -240; _chat.OffsetRight = 448; _chat.OffsetBottom = -206;
        _chat.TextSubmitted += text =>
        {
            if (text.Trim() != "") ToServer(GameNet.MethodName.Chat, text);
            _chat.Text = "";
            _chat.Visible = false;
            _chat.ReleaseFocus();
            Input.MouseMode = Input.MouseModeEnum.Captured;
        };
        root.AddChild(_chat);
        _hud.SetPrompt("Conectando…");
    }

    // ------------------------------------------------------------------ session

    public void OnWelcome(string json)
    {
        var w = JsonDocument.Parse(json).RootElement;
        _world = new WorldGen(w.GetProperty("seed").GetInt32());
        var worldRoot = new Node3D { Name = "WorldVisual" };
        AddChild(worldRoot);
        // On a host the server simulation already provides collision in this same physics space.
        _world.Build(worldRoot, visuals: true, collision: !Multiplayer.IsServer());

        foreach (var l in w.GetProperty("loot").EnumerateArray())
            AddLoot(l.GetProperty("c").GetString()!, Vec(l.GetProperty("p")), l.GetProperty("h").GetBoolean());
        foreach (var c in w.GetProperty("corpses").EnumerateArray())
            OnCorpseAdded(c.GetProperty("c").GetString()!, Vec(c.GetProperty("p")), c.GetProperty("n").GetString()!);
        foreach (var p in w.GetProperty("players").EnumerateArray())
            _names[p.GetProperty("peer").GetInt32()] = p.GetProperty("name").GetString()!;

        _me = new LocalPlayer { Name = "LocalPlayer", Perspective = w.GetProperty("perspective").GetString()! };
        _me.SendMove = (pos, yaw, pitch, flags) => ToServer(GameNet.MethodName.Move, pos, yaw, pitch, flags);
        AddChild(_me);
        _me.Teleport(Vec(w.GetProperty("pos")));
        _me.Rotation = new Vector3(0, w.GetProperty("yaw").GetSingle(), 0);
        _me.ApplyView();
        _atmo.Follow = _me;
        _atmo.AddLamps(_world.LampPositions);
        AddChild(new GrassField(_world) { Name = "Grass", Follow = _me });
        _hour = w.GetProperty("hour").GetSingle();
        _atmo.Hour = _hour;
        _atmo.Weather = w.GetProperty("weather").GetString()!;
        Input.MouseMode = Input.MouseModeEnum.Captured;
        Welcomed = true;
        _hud.SetPrompt("");
        _hud.Notice($"Bem-vindo, {w.GetProperty("name").GetString()}.");
        if (w.GetProperty("newPlayerProtected").GetBoolean())
            _hud.Notice("Proteção de novato ativa: sua base não pode ser invadida nas primeiras horas.", Ui.Olive);
    }

    public void OnRejected(string reason) => OnDisconnected?.Invoke(reason);

    public void OnPlayerInfo(int peer, string name)
    {
        _names[peer] = name;
        if (peer != Multiplayer.GetUniqueId() && Welcomed) _hud.Notice($"{name} entrou no servidor.", Ui.Muted);
    }

    public void OnPlayerLeft(int peer)
    {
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
            if (id == me) continue;
            seen.Add(id);
            var pos = new Vector3(data[i * 6], data[i * 6 + 1], data[i * 6 + 2]);
            var flags = (int)data[i * 6 + 5];
            if (!_others.TryGetValue(id, out var o))
            {
                var body = Humanoid.Create(HumanoidStyle.Survivor);
                AddChild(body);
                body.GlobalPosition = pos;
                var tag = new Label3D { Text = _names.GetValueOrDefault(id, "?"), Position = new Vector3(0, 2.15f, 0), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, FontSize = 28, Modulate = new Color(1, 1, 1, 0.8f), NoDepthTest = false };
                body.AddChild(tag);
                o = (body, tag, pos, 0);
            }
            o.Target = pos;
            o.Yaw = data[i * 6 + 3];
            o.Body.Dead = (flags & 1) == 0;
            o.Body.Crouching = (flags & 4) != 0;
            o.Tag.Text = _names.GetValueOrDefault(id, "?");
            _others[id] = o;
        }
        foreach (var gone in _others.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _others[gone].Body.QueueFree();
            _others.Remove(gone);
        }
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
            z.Body.Dead = state == ZombieState.Dead;
            z.Body.Attacking = state == ZombieState.Attack;
            z.Body.Speed = kindSpeed % 100;
            var now = Time.GetTicksMsec() / 1000.0;
            if (state is ZombieState.Chase or ZombieState.Attack && now > z.NextGroan && _me is not null && pos.DistanceTo(_me.GlobalPosition) < 35)
            {
                z.NextGroan = now + GD.RandRange(3, 7);
                Sfx.PlayAt(this, "groan", pos + Vector3.Up * 1.6f, -6, (float)GD.RandRange(0.8, 1.2), 40);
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
        var t = (float)Math.Min(delta * 12, 1);
        foreach (var (_, o) in _others)
        {
            o.Body.GlobalPosition = o.Body.GlobalPosition.Lerp(o.Target, t);
            o.Body.Rotation = o.Body.Rotation with { Y = Mathf.LerpAngle(o.Body.Rotation.Y, o.Yaw, t) };
            o.Body.Speed = o.Body.GlobalPosition.DistanceTo(o.Target) * 12;
        }
        foreach (var (_, z) in _zombies)
        {
            z.Body.GlobalPosition = z.Body.GlobalPosition.Lerp(z.Target, t);
            z.Body.Rotation = z.Body.Rotation with { Y = Mathf.LerpAngle(z.Body.Rotation.Y, z.Yaw, t) };
        }
        if (_me is null) return;

        // Region / clock.
        _hour = (_hour + (float)delta * 6f / 3600f) % 24f;
        var region = _world?.RegionAt(_me.GlobalPosition);
        _hud.SetRegion(region?.Name ?? "Floresta", region?.DangerTier ?? 1, _hour);
        _hud.SetCrosshair(!_inv.IsOpen && _alive);

        // Interaction prompt.
        _nearContainer = null;
        var best = 2.6f;
        foreach (var (id, l) in _loot)
        {
            var d = l.Pos.DistanceTo(_me.GlobalPosition);
            if (d < best) { best = d; _nearContainer = id; }
        }
        foreach (var (id, c) in _corpses)
        {
            var d = c.Pos.DistanceTo(_me.GlobalPosition);
            if (d < best) { best = d; _nearContainer = id; }
        }
        if (!_inv.IsOpen)
            _hud.SetPrompt(_nearContainer is null || !_alive ? "" : _corpses.ContainsKey(_nearContainer) ? "[E] Revistar corpo" : _loot[_nearContainer].Has ? "[E] Vasculhar" : "[E] Vasculhar (vazio)");

        // Firing (automatic weapons fire while held).
        var w = ItemRules.Weapons.GetValueOrDefault(_weapon, ItemRules.Fists);
        var wantsFire = w.Mode == FireMode.Auto ? Input.IsActionPressed("fire") : Input.IsActionJustPressed("fire");
        if (wantsFire && CanAct() && Time.GetTicksMsec() / 1000.0 >= _nextShot)
        {
            _nextShot = Time.GetTicksMsec() / 1000.0 + w.SecondsPerShot;
            var aim = _me.AimPoint(w.Range);
            var dir = (aim - _me.Eye).Normalized();
            ToServer(GameNet.MethodName.Fire, _me.Eye, dir);
            if (w.Mode != FireMode.Melee && _mag > 0) _me.Kick(w.Recoil);
        }
        _me.Camera.Fov = Mathf.Lerp(_me.Camera.Fov, Input.IsActionPressed("aim") && CanAct() ? 50 : 75, (float)delta * 10);
    }

    bool CanAct() => _me is not null && _alive && !_inv.IsOpen && !_pause.Visible && !_chat.Visible && Input.MouseMode == Input.MouseModeEnum.Captured;

    public override void _UnhandledInput(InputEvent e)
    {
        if (_me is null) return;
        if (e.IsActionPressed("ui_cancel"))
        {
            if (_chat.Visible) { _chat.Visible = false; Input.MouseMode = Input.MouseModeEnum.Captured; }
            else if (_inv.IsOpen) _inv.Close();
            else if (_alive)
            {
                _pause.Visible = !_pause.Visible;
                Input.MouseMode = _pause.Visible ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Captured;
            }
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_chat.Visible || _pause.Visible || !_alive) return;
        if (e.IsActionPressed("inventory"))
        {
            if (_inv.IsOpen) _inv.Close(); else _inv.Open();
        }
        else if (e.IsActionPressed("interact"))
        {
            if (_inv.IsOpen && _inv.ContainerId is not null) _inv.Close();
            else if (_nearContainer is not null) ToServer(GameNet.MethodName.OpenContainer, _nearContainer);
        }
        else if (e.IsActionPressed("reload")) ToServer(GameNet.MethodName.Reload);
        else if (e.IsActionPressed("chat"))
        {
            _chat.Visible = true;
            Input.MouseMode = Input.MouseModeEnum.Visible;
            _chat.GrabFocus();
            GetViewport().SetInputAsHandled();
        }
        else if (e is InputEventMouseButton { Pressed: true } && Input.MouseMode != Input.MouseModeEnum.Captured && !_inv.IsOpen)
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
            _me.SetWeaponVisible(s.GetProperty("magSize").GetInt32() > 0);
        }
    }

    public void OnInventory(string json)
    {
        _lastInventory = JsonDocument.Parse(json).RootElement;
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
        $"loot={_loot.Count} withItems={_loot.Values.Count(l => l.Has)} infected={_zombies.Count} otherPlayers={_others.Count} corpses={_corpses.Count} " +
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

    public bool DebugGoToLoot()
    {
        var target = _loot.Where(l => l.Value.Has).Select(l => l.Value.Pos).Cast<Vector3?>().FirstOrDefault();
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
                foreach (var m in GetNode("WorldVisual").GetChildren().OfType<MultiMeshInstance3D>()) m.Visible = on;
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

    public void DebugTakeFirst()
    {
        if (_lastContainer is not { } c || c.GetProperty("items").GetArrayLength() == 0) return;
        ToServer(GameNet.MethodName.TakeItem, c.GetProperty("id").GetString()!, c.GetProperty("items")[0].GetProperty("id").GetString()!);
    }

    // ------------------------------------------------------------------ loot & corpses

    void AddLoot(string id, Vector3 pos, bool has)
    {
        var wood = new StandardMaterial3D { AlbedoColor = new Color(0.27f, 0.21f, 0.14f), Roughness = 0.9f };
        var node = new Node3D();
        AddChild(node);
        node.GlobalPosition = pos;
        node.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.9f, 0.45f, 0.55f) }, MaterialOverride = wood, Position = new Vector3(0, 0.22f, 0) });
        var lid = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.92f, 0.06f, 0.57f) }, MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.22f, 0.24f, 0.17f), Roughness = 0.8f }, Position = new Vector3(0, 0.47f, 0) };
        node.AddChild(lid);
        _loot[id] = (node, pos, has, lid);
        OnLootState(id, has);
    }

    public void OnLootState(string id, bool has)
    {
        if (!_loot.TryGetValue(id, out var l)) return;
        _loot[id] = l with { Has = has };
        // Searched crates are left open.
        l.Lid.Position = has ? new Vector3(0, 0.47f, 0) : new Vector3(0, 0.5f, -0.3f);
        l.Lid.RotationDegrees = has ? Vector3.Zero : new Vector3(-70, 0, 0);
    }

    public void OnCorpseAdded(string id, Vector3 pos, string name)
    {
        if (_corpses.ContainsKey(id)) return;
        var body = Humanoid.Create(HumanoidStyle.Survivor);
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
        switch (kind)
        {
            case 1: case 4: case 5:
                Sfx.PlayAt(this, kind == 4 ? "shotgun" : kind == 5 ? "shot_heavy" : "shot", a, kind == 5 ? 4 : 0, (float)GD.RandRange(0.93, 1.07), 400);
                Tracer(a, b);
                Flash(a);
                break;
            case 6: Sfx.PlayAt(this, "swing", a, -4); break;
            case 2: Burst(a, new Color(0.35f, 0.02f, 0.02f), 14); Sfx.PlayAt(this, "hit", a, -8); break;
            case 3: Burst(a, new Color(0.45f, 0.42f, 0.38f), 8); break;
            case 7: Sfx.PlayAt(this, "reload", a, -6); break;
            case 8: Sfx.Play2D(this, "eat", -6); break;
            case 9: Sfx.Play2D(this, "click", -4); _hud.Notice("Sem munição — R para recarregar", Ui.Muted); break;
        }
    }

    void Tracer(Vector3 from, Vector3 to)
    {
        var len = from.DistanceTo(to);
        if (len < 1) return;
        var mat = new StandardMaterial3D { AlbedoColor = new Color(1f, 0.85f, 0.55f, 0.55f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha };
        var mi = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.012f, 0.012f, len) }, MaterialOverride = mat };
        AddChild(mi);
        mi.LookAtFromPosition((from + to) / 2, to, Mathf.Abs((to - from).Normalized().Y) > 0.99f ? Vector3.Right : Vector3.Up);
        var tw = mi.CreateTween();
        tw.TweenProperty(mat, "albedo_color:a", 0.0, 0.08);
        tw.TweenCallback(Callable.From(mi.QueueFree));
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
