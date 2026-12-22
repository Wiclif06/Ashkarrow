using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Ashkarrow.Core;
using Ashkarrow.Net;
using Ashkarrow.UI;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow;

/// <summary>
/// Entry point. Modes:
///   (default)            menu → login → host a local match or join one
///   -- --server          headless dedicated server (authoritative)
///   -- --autotest        registers a test account, hosts, plays a scripted tour and saves screenshots to local/screens
/// Options: --backend URL (or env ASHKARROW_BACKEND). Hosting needs the server key (env ASHKARROW_SERVER_KEY
/// or local/dev-server-key.txt, created by run-local.ps1).
/// </summary>
public partial class Main : Node
{
    public const int WorldSeed = 20261201;

    GameNet _net = null!;
    ServerGame? _server;
    ClientGame? _client;
    MainMenu? _menu;
    LoadingScreen? _loading;
    CanvasLayer _menuLayer = null!;
    string _backendUrl = "http://localhost:5032";
    string? _serverKey;
    AuthResult? _auth;
    string[] _args = [];

    /// <summary>Automated tests use their own port so they never clash with a match you are playing.</summary>
    int MatchPort => _args.Contains("--autotest") || _args.Contains("--autojoin") ? 7799 : int.TryParse(Arg("--port"), out var p) ? p : GameNet.Port;

    static string RepoRoot => Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), ".."));

    public override void _Ready()
    {
        SetupInput();
        Sfx.SetupBuses();
        _args = OS.GetCmdlineUserArgs();
        _backendUrl = Arg("--backend") ?? System.Environment.GetEnvironmentVariable("ASHKARROW_BACKEND") ?? _backendUrl;
        _serverKey = System.Environment.GetEnvironmentVariable("ASHKARROW_SERVER_KEY");
        var keyFile = Path.Combine(RepoRoot, "local", "dev-server-key.txt");
        if (string.IsNullOrEmpty(_serverKey) && File.Exists(keyFile)) _serverKey = File.ReadAllText(keyFile).Trim();

        _net = new GameNet { Name = "Net" };
        AddChild(_net);
        GetTree().AutoAcceptQuit = false;

        if (_args.Contains("--server")) { StartDedicated(); return; }
        // Borderless full screen like F11 (the autotest keeps a 1600x900 window for comparable screenshots).
        if (!_args.Contains("--autotest") && !_args.Contains("--windowed-game"))
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
        Graphics.Load();
        Graphics.ApplyViewport(GetViewport());
        Graphics.Changed += () => Graphics.ApplyViewport(GetViewport());
        _menuLayer = new CanvasLayer { Layer = 20 };
        AddChild(_menuLayer);
        var overlay = new CanvasLayer { Layer = 30 };
        AddChild(overlay);
        // (No FPS readout on screen: removed at the player's request.)
        if (_args.Contains("--autotest")) { _ = AutoTestSafe(); return; }
        if (_args.Contains("--autojoin")) { _ = AutoJoin(); return; }
        ShowMenu();
    }

    public override void _UnhandledKeyInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Godot.Key.F11 })
        {
            var full = DisplayServer.WindowGetMode() is DisplayServer.WindowMode.Fullscreen or DisplayServer.WindowMode.ExclusiveFullscreen;
            DisplayServer.WindowSetMode(full ? DisplayServer.WindowMode.Maximized : DisplayServer.WindowMode.Fullscreen);
            GetViewport().SetInputAsHandled();
        }
    }

    string? Arg(string name)
    {
        var i = Array.IndexOf(_args, name);
        return i >= 0 && i + 1 < _args.Length ? _args[i + 1] : null;
    }

    static void SetupInput()
    {
        void Key(string action, Godot.Key key)
        {
            if (!InputMap.HasAction(action)) InputMap.AddAction(action);
            InputMap.ActionAddEvent(action, new InputEventKey { PhysicalKeycode = key });
        }
        void Mouse(string action, MouseButton b)
        {
            if (!InputMap.HasAction(action)) InputMap.AddAction(action);
            InputMap.ActionAddEvent(action, new InputEventMouseButton { ButtonIndex = b });
        }
        Key("move_forward", Godot.Key.W); Key("move_back", Godot.Key.S); Key("move_left", Godot.Key.A); Key("move_right", Godot.Key.D);
        Key("jump", Godot.Key.Space); Key("sprint", Godot.Key.Shift); Key("crouch", Godot.Key.Ctrl); Key("crouch", Godot.Key.C); Key("interact", Godot.Key.E);
        Key("inventory", Godot.Key.Tab); Key("reload", Godot.Key.R); Key("toggle_view", Godot.Key.V); Key("chat", Godot.Key.Enter);
        Key("weapon_1", Godot.Key.Key1); Key("weapon_2", Godot.Key.Key2); Key("weapon_3", Godot.Key.Key3); Key("holster", Godot.Key.X); Key("map", Godot.Key.M); Key("vehicle", Godot.Key.F); Key("light", Godot.Key.L); Key("nvg", Godot.Key.N);
        Key("inspect", Godot.Key.Y); Key("ignition", Godot.Key.G); Key("gear_up", Godot.Key.E); Key("gear_down", Godot.Key.Q);
        Mouse("fire", MouseButton.Left); Mouse("aim", MouseButton.Right);
    }

    // ------------------------------------------------------------------ menu

    void ShowMenu(string status = "")
    {
        Input.MouseMode = Input.MouseModeEnum.Visible;
        var server = OS.GetEnvironment("ASHKARROW_SERVER");
        _menu = new MainMenu { Theme = Ui.CreateTheme(), BackendUrl = _backendUrl, LastUser = LoadLastUser(), ServerAddress = server == "" ? "127.0.0.1" : server };
        _menuLayer.AddChild(_menu);
        _menu.SetStatus(status);
        if (_auth is not null) { _menu.AutoConnect = false; _menu.ShowPlay(_auth.Username, !string.IsNullOrEmpty(_serverKey)); }
        _menu.OnQuit = Quit;
        _menu.OnAuth = async (url, user, pass, register) =>
        {
            _backendUrl = url;
            try
            {
                var api = new BackendClient(url);
                _auth = register ? await api.Register(user, pass) : await api.Login(user, pass);
                SaveLastUser(user);
                _menu.ShowPlay(_auth.Username, !string.IsNullOrEmpty(_serverKey));
            }
            catch (BackendException e) { _menu.SetStatus(e.Message); }
        };
        _menu.OnHost = async () =>
        {
            // Paint the loading screen before the (synchronous) world generation blocks the main thread.
            ShowLoading("Gerando o mundo…", 0.05f);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var err = Host();
            if (err is not null) { CloseLoading(); _menu?.SetStatus(err); }
        };
        _menu.OnJoin = ip => { ShowLoading("Conectando ao servidor…", 0.05f); Join(ip); };
    }

    static string LoadLastUser()
    {
        var cfg = new ConfigFile();
        return cfg.Load("user://settings.cfg") == Error.Ok ? (string)cfg.GetValue("account", "last_user", "") : "";
    }

    static void SaveLastUser(string user)
    {
        var cfg = new ConfigFile();
        cfg.Load("user://settings.cfg");
        cfg.SetValue("account", "last_user", user);
        cfg.Save("user://settings.cfg");
    }

    void ShowLoading(string step, float progress)
    {
        if (_loading is null || !IsInstanceValid(_loading))
        {
            _loading = new LoadingScreen { Theme = Ui.CreateTheme() };
            _menuLayer.AddChild(_loading);
        }
        _loading.SetStep(step, progress);
    }

    void CloseLoading()
    {
        if (_loading is not null && IsInstanceValid(_loading)) _loading.QueueFree();
        _loading = null;
    }

    void HideMenu()
    {
        _menu?.QueueFree();
        _menu = null;
    }

    // ------------------------------------------------------------------ sessions

    string? Host()
    {
        if (string.IsNullOrEmpty(_serverKey)) return "Chave de servidor ausente. Inicie pelo run-local.ps1.";
        var peer = new ENetMultiplayerPeer();
        var err = peer.CreateServer(MatchPort, 32);
        if (err != Error.Ok) return $"Não foi possível abrir a porta {MatchPort}: {err}";
        Multiplayer.MultiplayerPeer = peer;
        StartServerSimulation();
        StartClient();
        _net.RpcId(1, GameNet.MethodName.Hello, _auth!.Token, CharacterChoice.ModelFor(_auth.Username) ?? CharacterChoice.Saved ?? "", CharacterChoice.NameFor(_auth.Username) ?? "");
        return null;
    }

    void Join(string ip)
    {
        var peer = new ENetMultiplayerPeer();
        var err = peer.CreateClient(string.IsNullOrEmpty(ip) ? "127.0.0.1" : ip, MatchPort);
        if (err != Error.Ok) { CloseLoading(); _menu?.SetStatus($"Falha ao conectar: {err}"); return; }
        Multiplayer.MultiplayerPeer = peer;
        _menu?.SetStatus("Conectando…");
        Multiplayer.ConnectedToServer += OnConnected;
        Multiplayer.ConnectionFailed += OnConnectionFailed;
        Multiplayer.ServerDisconnected += OnServerGone;
    }

    void OnConnected()
    {
        Multiplayer.ConnectedToServer -= OnConnected;
        StartClient();
        _net.RpcId(1, GameNet.MethodName.Hello, _auth!.Token, CharacterChoice.ModelFor(_auth.Username) ?? CharacterChoice.Saved ?? "", CharacterChoice.NameFor(_auth.Username) ?? "");
    }

    void OnConnectionFailed()
    {
        Multiplayer.ConnectionFailed -= OnConnectionFailed;
        Multiplayer.MultiplayerPeer = null;
        CloseLoading();
        _menu?.SetStatus("Não foi possível conectar ao servidor.");
    }

    void OnServerGone() => LeaveMatch("Conexão com o servidor perdida.");

    void StartServerSimulation()
    {
        var api = new BackendClient(_backendUrl, _serverKey);
        var world = new WorldGen(WorldSeed);
        _server = new ServerGame(_net, api, world);
        var worldRoot = new Node3D { Name = "ServerWorld" };
        _server.AddChild(worldRoot);
        world.Build(worldRoot, visuals: false);
        AddChild(_server);
        _net.Server = _server;
    }

    void StartClient()
    {
        HideMenu();
        _client = new ClientGame(_net)
        {
            OnLeave = () => LeaveMatch(""), OnDisconnected = reason => LeaveMatch(reason),
            OnLoadStep = (step, p) => { if (_loading is not null && IsInstanceValid(_loading)) _loading.SetStep(step, p); },
            OnLoaded = () => { if (_loading is not null && IsInstanceValid(_loading)) _loading.Finish(); _loading = null; },
        };
        AddChild(_client);
        _net.Client = _client;
    }

    async void LeaveMatch(string reason)
    {
        Multiplayer.ServerDisconnected -= OnServerGone;
        if (_server is not null) await _server.ShutdownAsync();
        Multiplayer.MultiplayerPeer?.Close();
        Multiplayer.MultiplayerPeer = null;
        _net.Client = null;
        _net.Server = null;
        _client?.QueueFree();
        _server?.QueueFree();
        _client = null;
        _server = null;
        CloseLoading();
        ShowMenu(reason);
    }

    void StartDedicated()
    {
        if (string.IsNullOrEmpty(_serverKey)) { GD.PushError("ASHKARROW_SERVER_KEY missing"); Quit(); return; }
        var peer = new ENetMultiplayerPeer();
        var port = int.TryParse(Arg("--port"), out var p) ? p : GameNet.Port;
        if (peer.CreateServer(port, 128) != Error.Ok) { GD.PushError($"cannot listen on {port}"); Quit(); return; }
        Multiplayer.MultiplayerPeer = peer;
        StartServerSimulation();
        GD.Print($"[server] dedicated server listening on UDP {port}, backend {_backendUrl}");
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) Quit();
    }

    async void Quit()
    {
        if (_server is not null) await _server.ShutdownAsync();
        Multiplayer.MultiplayerPeer?.Close();
        Multiplayer.MultiplayerPeer = null;
        _client?.QueueFree();
        _server?.QueueFree();
        GetTree().Quit();
    }

    // ------------------------------------------------------------------ automated visual test

    /// <summary>Second instance for the multiplayer test: joins the host on 127.0.0.1 as another player.</summary>
    async Task AutoJoin()
    {
        void Log(string s) => GD.Print("[autojoin] " + s);
        async Task Wait(double s) => await ToSignal(GetTree().CreateTimer(s), SceneTreeTimer.SignalName.Timeout);
        ShowMenu();
        try { _auth = await new BackendClient(_backendUrl).Register("joiner" + GD.Randi() % 100000, "autotest-password-123"); }
        catch (BackendException e) { Log("FAIL backend: " + e.Message); Quit(); return; }
        Join("127.0.0.1");
        for (var i = 0; i < 150 && _client is not { Welcomed: true }; i++) await Wait(0.1);
        if (_client is not { Welcomed: true }) { Log("FAIL: not welcomed"); Quit(); return; }
        await Wait(8);
        Log("debug: " + _client.DebugSummary());
        var dir = Path.Combine(RepoRoot, "local", "screens");
        GetViewport().GetTexture().GetImage().SavePng(Path.Combine(dir, "09_second_player.png"));
        Log("DONE");
        Quit();
    }

    async Task AutoTestSafe()
    {
        try { await AutoTest(); }
        catch (Exception e) { GD.Print("[autotest] FAIL exception: " + e); Quit(); }
    }

    async Task AutoTest()
    {
        var dir = Path.Combine(RepoRoot, "local", "screens");
        Directory.CreateDirectory(dir);
        void Log(string s) => GD.Print("[autotest] " + s);
        async Task Wait(double s) => await ToSignal(GetTree().CreateTimer(s), SceneTreeTimer.SignalName.Timeout);
        void Shot(string name)
        {
            GetViewport().GetTexture().GetImage().SavePng(Path.Combine(dir, name));
            Log("screenshot " + name);
        }

        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "galeria")
        {
            // Raw pack models (as authored) and the finished in-game weapons, photographed on a grid.
            var raw = new System.Collections.Generic.List<(string, Mesh)>();
            foreach (var key in DirAccess.GetDirectoriesAt(WeaponModels.ExtDir))
                if (WeaponModels.ExtRaw(key) is { } m)
                {
                    raw.Add((key, WeaponModels.Fit(m, Vector3.Zero, 1.1f, new Vector3(0.5f, 0.5f, 0.5f))));
                }
            foreach (var ph in new[] { "bolt_action_rifle_7_62", "hatchet", "service_pistol" })
                if (AssetLib.Model($"res://assets/ph/models/{ph}/{ph}.gltf") is { } m)
                    raw.Add((ph, WeaponModels.Fit(m, Vector3.Zero, 1.1f, new Vector3(0.5f, 0.5f, 0.5f))));
            if (OS.GetEnvironment("ASH_GALLERY_ONLY") is { Length: > 0 } onlyIds)
            {
                // Close-ups of a few weapons, one per picture (side, top, front).
                foreach (var gid in onlyIds.Split(','))
                    if (WeaponModels.For(gid) is { } gl) await WeaponGallery.Run(this, dir, new[] { (gid, gl.Mesh) }, $"gal_{gid.Replace('+', '_')}", Log, cols: 1, views: 3);
                Log("DONE");
                Quit();
                return;
            }
            if (OS.GetEnvironment("ASH_GALLERY") != "final") await WeaponGallery.Run(this, dir, raw, "gal_cru", Log);
            var done = new System.Collections.Generic.List<(string, Mesh)>();
            foreach (var id in ItemRules.Weapons.Keys)
                if (WeaponModels.For(id) is { } look) done.Add((id, look.Mesh));
            for (var p = 0; p * 8 < done.Count; p++)
                await WeaponGallery.Run(this, dir, done.GetRange(p * 8, Math.Min(8, done.Count - p * 8)), $"gal_armas{p}", Log, cols: 4, views: 1);
            Log("DONE");
            Quit();
            return;
        }
        ShowMenu();
        await Wait(1.0);
        Shot("00_menu.png");
        try
        {
            var api = new BackendClient(_backendUrl);
            var user = "tester" + GD.Randi() % 100000;
            _auth = await api.Register(user, "autotest-password-123");
            Log($"registered {user}");
        }
        catch (BackendException e) { Log("FAIL backend: " + e.Message); Quit(); return; }

        // Character picker: show a man and a woman, keep the woman for the match.
        var previousChoice = CharacterChoice.Saved;
        _menu!.AutoConnect = false;
        _menu.DebugShowCreator("Felipe", "Andrade", _auth.Username);
        _menu.SelectCharacter("m_leonard");
        await Wait(2.0);
        Shot("00b_character_male.png");
        _menu.SelectCharacter("f_kate");
        await Wait(2.0);
        Shot("00c_character_female.png");

        ShowLoading("Gerando o mundo…", 0.05f);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var err = Host();
        CharacterChoice.Saved = previousChoice;
        await Wait(0.4);
        Shot("00d_loading.png");   // the test must not change the player's own pick
        if (err is not null) { Log("FAIL host: " + err); Quit(); return; }
        for (var i = 0; i < 100 && _client is { Welcomed: false }; i++) await Wait(0.1);
        if (_client is not { Welcomed: true }) { Log("FAIL: no welcome"); Quit(); return; }
        var c = _client;
        c.DebugServerTeleport = pos => _server?.DebugTeleport(1, pos);
        _server!.DebugInvincible(1, true);   // the scripted tour measures things; it must not die on the way
        await Wait(4.0);
        Shot("01_spawn.png");
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") is "favela" or "perf")
        {
            var cq = _client!;
            var fq = WorldGen.FavelaSpec;
            if (cq.Me!.ThirdPerson) cq.Me.ToggleView();
            string Mem() => $"static={OS.GetStaticMemoryUsage() / 1048576}MB video={Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576:0}MB objects={Performance.GetMonitor(Performance.Monitor.ObjectCount)} nodes={Performance.GetMonitor(Performance.Monitor.ObjectNodeCount)}";
            if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "favela")
            {
                // Stand in a real alley (the point nearest a spot on the hill), looking along it.
                var alleys = cq.World!.FavelaAlleys;
                Log($"favela alleys: {alleys.Count}");
                if (alleys.Count < 40) Log("FAIL: favela has too few alley cells");
                var near = new Vector3(fq.X - 24, 0, fq.Z + 30);
                var a0 = alleys.OrderBy(p => (p with { Y = 0 }).DistanceTo(near)).First();
                var a1 = alleys.Where(p => (p with { Y = 0 }).DistanceTo(a0 with { Y = 0 }) is > 5f and < 7f).DefaultIfEmpty(a0 + Vector3.Forward).First();
                var alongYaw = Mathf.Atan2(-(a1.X - a0.X), -(a1.Z - a0.Z));
                foreach (var (file, pos, yaw, look) in new[]
                         {
                             ("fv_a_encosta.png", new Vector3(fq.X, 0, fq.Z + fq.R + 30), 0f, -0.15f),
                             ("fv_b_beco.png", a0 with { Y = 0 }, alongYaw, 0f),
                             ("fv_c_espinha.png", new Vector3(fq.X - 40, 0, fq.Z + 4 + 7 * Mathf.Sin(-40 / 21f)), -Mathf.Pi / 2, 0.05f),
                             ("fv_d_alto.png", new Vector3(fq.X + 60, 0, fq.Z - fq.R - 40), Mathf.Pi * 0.8f, -0.3f),
                         })
                {
                    cq.DebugTeleport(pos, yaw);
                    cq.Me.LookDown(look);
                    await Wait(3.5);
                    Shot(file);
                }
                Log("perf favela: " + cq.DebugSummary() + " " + Mem());
            }
            else
            {
                // Where the scene's nodes are: descendants under each node two levels down (the biggest first).
                var counts = new System.Collections.Generic.Dictionary<string, int>();
                int CountAll(Node n) { var c = 1; foreach (var ch in n.GetChildren()) c += CountAll(ch); return c; }
                foreach (var top in GetTree().Root.GetChildren())
                    foreach (var ch in top.GetChildren())
                        foreach (var g in ch.GetChildren())
                        {
                            var key = $"{ch.Name}/{System.Text.RegularExpressions.Regex.Replace(g.Name.ToString(), @"[0-9@]+", "#")}:{g.GetClass()}";
                            counts[key] = (counts.TryGetValue(key, out var had) ? had : 0) + CountAll(g);
                        }
                Log("perf nodes: " + string.Join(", ", counts.OrderByDescending(k => k.Value).Take(14).Select(k => $"{k.Key}={k.Value}")));
                foreach (var worldName in new[] { "ServerWorld", "WorldVisual" })
                {
                    var byClass = new System.Collections.Generic.Dictionary<string, int>();
                    int visMeshes = 0;
                    void Walk(Node n)
                    {
                        var k = n.GetClass();
                        byClass[k] = (byClass.TryGetValue(k, out var c) ? c : 0) + 1;
                        if (n is GeometryInstance3D gi && gi.IsVisibleInTree()) visMeshes++;
                        foreach (var ch in n.GetChildren()) Walk(ch);
                    }
                    var w = GetTree().Root.FindChild(worldName, true, false);
                    if (w is null) continue;
                    Walk(w);
                    Log($"perf {worldName} visibleGeometry={visMeshes} classes: " + string.Join(", ", byClass.OrderByDescending(k => k.Value).Take(10).Select(k => $"{k.Key}={k.Value}")));
                }
                // Walk the busiest places and sample frame rate and memory: memory must not keep climbing.
                var spots = new[] { new Vector3(fq.X, 0, fq.Z), new Vector3(950, 0, 1100), new Vector3(-300, 0, 900), new Vector3(-350, 0, -540), new Vector3(1850, 0, -640) };
                for (var round = 0; round < 3; round++)
                    foreach (var s in spots)
                    {
                        cq.DebugTeleport(s, round * 1.3f);
                        await Wait(5.0);
                        Log($"perf r{round} {s}: fps={Engine.GetFramesPerSecond()} frame={Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:0.0}ms {cq.DebugSummary()} {Mem()} streamed={(GetTree().Root.FindChild("RangeStreamer", true, false) is Ashkarrow.World.RangeStreamer rs ? $"{rs.Shown}/{rs.Total}" : "-")}");
                    }
            }
            Log("DONE");
            Quit();
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "stance")
        {
            // Third-person side views of each stance, unarmed and with the pistol, at rest and aiming.
            var cq = _client!;
            cq.DebugTeleport(new Vector3(-300, 0, 900), 0.3f);
            await Wait(2.5);
            if (!cq.Me!.ThirdPerson) cq.Me.ToggleView();
            await Wait(0.8);
            Input.ParseInputEvent(new InputEventAction { Action = "holster", Pressed = true });
            await Wait(1.2);
            foreach (var weapon in new[] { "maos", "pistola" })
            {
                if (weapon == "pistola") { cq.DebugEquip("pistol_vk9"); await Wait(1.5); }
                foreach (var pose in new[] { Ashkarrow.Player.LocalPlayer.Stance.Crouch, Ashkarrow.Player.LocalPlayer.Stance.Prone })
                {
                    cq.Me.SetPose(pose);
                    await Wait(1.6);
                    foreach (var (cam, tag) in new[] { (1.25f, "lado"), (0.35f, "tras") })
                    {
                        cq.Me.DebugCameraYaw(cam);
                        foreach (var aim in weapon == "maos" ? new[] { false } : new[] { false, true })
                        {
                            cq.DebugForceAim = aim;
                            await Wait(0.8);
                            Shot($"st_{weapon}_{pose}_{tag}{(aim ? "_mira" : "")}.png".ToLowerInvariant());
                        }
                    }
                    cq.DebugForceAim = false;
                    cq.Me.DebugCameraYaw(0);
                }
                cq.Me.SetPose(Ashkarrow.Player.LocalPlayer.Stance.Stand);
                await Wait(1.0);
            }
            Log("DONE");
            Quit();
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "predios")
        {
            // Buildings close up: police station, barber shop, houses (street, porch, rooms), favela alleys and rooms.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            _server!.DebugWeather("Clear");
            void Put(Vector3 at, float yaw)
            {
                var p = new Vector3(at.X, w.Height(at.X, at.Z) + 1.2f, at.Z);
                cq.DebugServerTeleport?.Invoke(p);
                me.Teleport(p);
                me.Rotation = new Vector3(0, yaw, 0);
            }
            if (me.ThirdPerson) me.ToggleView();
            foreach (var shopName in new[] { "DELEGACIA DE POLÍCIA", "BARBEARIA" })
            {
                var hit = w.Landmarks.FindIndex(l => l.Text == shopName);
                if (hit < 0) { Log($"FAIL: {shopName} not found"); continue; }
                var (_, pos, facing) = w.Landmarks[hit];
                var flat = new Vector3(facing.X, 0, facing.Z).Normalized();
                var yaw = Mathf.Atan2(flat.X, flat.Z);
                var tag = shopName.Split(' ')[0].ToLowerInvariant();
                Put(pos + flat * (tag == "barbearia" ? 8 : 17) + flat.Cross(Vector3.Up) * (tag == "barbearia" ? 3 : 5), yaw - 0.3f);
                me.LookDown(-0.1f);
                await Wait(3.0);
                Shot($"pr_{tag}_fora.png");
                var door = w.Doors.OrderBy(dd => dd.Center.DistanceSquaredTo(pos)).First();
                cq.DebugEnterDoor(door.Id, 2.2f);
                me.LookDown(0.12f);
                await Wait(2.0);
                Shot($"pr_{tag}_dentro.png");
                cq.DebugEnterDoor(door.Id, 9f);
                me.Rotation = me.Rotation with { Y = me.Rotation.Y + Mathf.Pi + 0.5f };
                me.LookDown(0.05f);
                await Wait(2.0);
                Shot($"pr_{tag}_dentro_b.png");
            }
            for (var i = 1; i <= 4; i++)
            {
                if (!cq.DebugGoToDoor(-i * 11)) break;
                me.Teleport(me.GlobalPosition + me.GlobalBasis.Z * 9);
                cq.DebugServerTeleport?.Invoke(me.GlobalPosition);
                me.Rotation = me.Rotation with { Y = me.Rotation.Y + Mathf.Pi };
                me.LookDown(-0.05f);
                await Wait(2.5);
                Shot($"pr_casa_{i}_rua.png");
                var houses = w.Doors.FindAll(x => x.Width > 1.0f);
                cq.DebugEnterDoor(houses[i * 11 - 1].Id, 2.4f);
                me.LookDown(0.1f);
                await Wait(2.0);
                Shot($"pr_casa_{i}_dentro.png");
            }
            var fq = WorldGen.FavelaSpec;
            cq.DebugTeleport(new Vector3(fq.X - 10, 0, fq.Z + 12), 0.4f);
            await Wait(3.0);
            Shot("pr_favela_beco.png");
            Put(new Vector3(fq.X + 20, 0, fq.Z + fq.R + 45), Mathf.Pi);
            me.LookDown(-0.12f);
            await Wait(3.0);
            Shot("pr_favela_morro.png");
            cq.DebugTeleport(new Vector3(fq.X - 24, 0, fq.Z + 30), 0f);
            await Wait(2.5);
            Shot("pr_favela_comodo.png");
            _server!.DebugWeather(null);
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "propsgal")
        {
            // Every procedural prop (Fixtures and Plants), one at a time on a concrete pad high above the map, from a
            // three-quarter front view. ASH_PROPS=name1,name2 limits it.
            var cq = _client!;
            var me = cq.Me!;
            if (me.ThirdPerson) me.ToggleView();
            await Wait(2.0);
            var baseP = new Vector3(0, 420, 0);
            var pad = new StaticBody3D { CollisionLayer = WorldGen.LayerWorld };
            pad.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(80, 1, 80) } });
            pad.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(80, 1, 80) }, MaterialOverride = AssetLib.Surface("brushed_concrete", 4f, new Color(0.7f, 0.7f, 0.68f)) });
            AddChild(pad);
            pad.GlobalPosition = baseP + Vector3.Down * 0.5f;
            object? Arg(System.Reflection.ParameterInfo pi) => pi.HasDefaultValue ? pi.DefaultValue
                : pi.ParameterType == typeof(int) ? 1 : pi.ParameterType == typeof(float) ? (pi.Name is "h" ? 2f : pi.Name is "len" ? 4f : 2f)
                : pi.ParameterType == typeof(bool) ? false : pi.ParameterType == typeof(Color) ? new Color(0.6f, 0.25f, 0.2f) : null;
            var only = (OS.GetEnvironment("ASH_PROPS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            var list = new System.Collections.Generic.List<(string Name, Func<Mesh> Make)>();
            foreach (var t in new[] { typeof(Fixtures), typeof(Plants) })
            {
                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                    if (m.ReturnType == typeof(Mesh) && m.Name != "Get" && m.GetParameters().All(pi => Arg(pi) is not null || pi.HasDefaultValue))
                    {
                        var mm = m;
                        list.Add((t.Name + "_" + m.Name, () => (Mesh)mm.Invoke(null, mm.GetParameters().Select(Arg).ToArray())!));
                    }
                foreach (var pr in t.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                    if (pr.PropertyType == typeof(Mesh)) { var pp = pr; list.Add((t.Name + "_" + pr.Name, () => (Mesh)pp.GetValue(null)!)); }
            }
            Log($"props={list.Count}");
            foreach (var (name, make) in list.OrderBy(x => x.Name))
            {
                if (only.Count > 0 && !only.Contains(name.Split('_', 2)[1])) continue;
                Mesh mesh;
                try { mesh = make(); } catch (Exception e) { Log($"FAIL: {name} {e.InnerException?.Message ?? e.Message}"); continue; }
                var mi = new MeshInstance3D { Mesh = mesh };
                AddChild(mi);
                mi.GlobalPosition = baseP;
                var bb = mesh.GetAabb();
                var size = Mathf.Max(bb.Size.X, Mathf.Max(bb.Size.Y, bb.Size.Z));
                var centre = baseP + bb.GetCenter();
                var dist = Mathf.Max(1.6f, size * 1.25f + 0.6f);
                var eye = centre + new Vector3(0.55f, 0, 1f).Normalized() * dist;
                var feet = new Vector3(eye.X, baseP.Y + 0.05f, eye.Z);
                cq.DebugServerTeleport?.Invoke(feet);
                me.Teleport(feet);
                var vd = centre - (feet + Vector3.Up * 1.6f);
                me.Rotation = new Vector3(0, Mathf.Atan2(-vd.X, -vd.Z), 0);
                me.LookDown(Mathf.Atan2(-vd.Y, new Vector2(vd.X, vd.Z).Length()));
                await Wait(0.9);
                Shot($"pg_{name}.png");
                mi.QueueFree();
            }
            pad.QueueFree();
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "plantas")
        {
            // Gardens and meadows: a town house's front and back yard, a farmhouse, the praça and a flowery field.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            if (me.ThirdPerson) me.ToggleView();
            await Wait(2.0);
            async Task Look(Vector3 eye, Vector3 at, float down, string file, double wait = 2.0)
            {
                var p = new Vector3(eye.X, w.Height(eye.X, eye.Z) + 0.1f, eye.Z);
                if (eye.Y > p.Y) p.Y = eye.Y;
                cq.DebugServerTeleport?.Invoke(p);
                me.Teleport(p);
                var dir = at - p;
                me.Rotation = new Vector3(0, Mathf.Atan2(-dir.X, -dir.Z), 0);
                me.LookDown(down);
                await Wait(wait);
                Shot(file);
            }
            Log($"gardens={w.Gardens.Count} rural={w.RuralHomes.Count}");
            if (w.Gardens.Count < 50) Log("FAIL: too few gardens");
            for (var i = 0; i < 3; i++)
            {
                var (lot, side, fz, hf) = w.Gardens[(i * 53 + 11) % w.Gardens.Count];
                Vector3 L(float x, float z) => lot + new Vector3(x, 0, z);
                // From the gate looking along the front wall's bed, then from the back door to the back yard.
                await Look(L(-0.5f, (fz + hf) / 2 + side * 1.0f), L(-6f, fz - side * 0.5f), 0.15f, $"planta_{i}_frente.png", 3.0);
                await Look(L(0, hf - side * 9.6f), L(0, 0), 0.05f, $"planta_{i}_fundo.png");
            }
            var (rp, ry) = w.RuralHomes[5 % w.RuralHomes.Count];
            var rf = new Vector3(Mathf.Sin(ry), 0, Mathf.Cos(ry));
            await Look(rp + rf * 12f, rp, 0.1f, "planta_sitio.png", 3.0);
            await Look(rp - rf * 14f + new Vector3(Mathf.Cos(ry), 0, -Mathf.Sin(ry)) * -3f, rp, 0.05f, "planta_sitio_fundo.png");
            var praca = w.Sights.FirstOrDefault(s => s.Kind == "praca");
            if (praca.Kind is not null) await Look(praca.Pos + new Vector3(15, 0, 4), praca.Pos + new Vector3(8, 0, 9), 0.2f, "planta_praca.png", 3.0);
            // A flowery field: open ground away from towns and forest.
            var rng = new RandomNumberGenerator { Seed = 7 };
            var found = 0;
            for (var tries = 0; tries < 4000 && found < 2; tries++)
            {
                var x = rng.RandfRange(-WorldGen.Size / 2.5f, WorldGen.Size / 2.5f);
                var z = rng.RandfRange(-WorldGen.Size / 2.5f, WorldGen.Size / 2.5f);
                if (w.ForestDensity(x, z) > 0.1f || !w.GroundFree(x, z) || w.Height(x, z) < WorldGen.WaterLevel + 2) continue;
                var ok = true;
                for (var a = 0; a < 8 && ok; a++) ok = w.GroundFree(x + Mathf.Cos(a) * 12, z + Mathf.Sin(a) * 12);
                if (!ok) continue;
                await Look(new Vector3(x, 0, z), new Vector3(x + 5, 0, z + 3), 0.35f, $"planta_campo_{found}.png", 3.0);
                found++;
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "comodos")
        {
            // Inside a few houses: living room (sofa, TV, fan), kitchen (stove, counter), bedroom (bed, wardrobe), bathroom.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            if (me.ThirdPerson) me.ToggleView();
            await Wait(2.0);
            var homes = w.HouseRooms.Where(h => !h.Ruined && h.W >= 8f && !w.InSafeZone(h.Pos)).ToList();
            Log($"houses={w.HouseRooms.Count} furnished wide={homes.Count}");
            for (var i = 0; i < 3 && i < homes.Count; i++)
            {
                var h = homes[i * 37 % homes.Count];
                var basis = new Basis(Vector3.Up, h.Yaw);
                Vector3 L(float x, float z) => h.Pos + basis * new Vector3(x, 0, z);
                async Task View(float x, float z, float lookX, float lookZ, float down, string file)
                {
                    var at = L(x, z);
                    var p = new Vector3(at.X, h.Pos.Y + h.Floor + 0.1f, at.Z);
                    cq.DebugServerTeleport?.Invoke(p);
                    me.Teleport(p);
                    var dir = basis * new Vector3(lookX - x, 0, lookZ - z);
                    me.Rotation = new Vector3(0, Mathf.Atan2(-dir.X, -dir.Z), 0);
                    me.LookDown(down);
                    await Wait(1.6);
                    Shot(file);
                }
                var t = 0.3f;
                var zf = h.D / 2 - t; var zb = -h.D / 2 + t; var xl = -h.W / 2 + t; var xr = h.W / 2 - t;
                await View(-0.6f, zf - 0.5f, xr, (h.Zp + zf) / 2 - 0.3f, 0.25f, $"comodo_{i}_sala.png");
                await View(xr - 1.0f, zf - 0.6f, xl, (h.Zp + zf) / 2, 0.2f, $"comodo_{i}_sala2.png");
                await View(h.W / 4 + 1.2f, h.Zp + 1.9f, h.W / 4 + 1.2f, h.Zp, 0.35f, $"comodo_{i}_cozinha.png");
                await View(h.W / 4 - 0.2f, h.Zp - 0.5f, -h.W / 4, zb, 0.3f, $"comodo_{i}_quarto.png");
                await View(xr - 0.65f, zb + 2.3f, xr - 0.9f, zb, 0.4f, $"comodo_{i}_banheiro.png");
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "interior")
        {
            // The countryside between the towns: a roadside home, the power lines along a highway, and the woods.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            if (me.ThirdPerson) me.ToggleView();
            Log($"rural homes: {w.RuralHomes.Count}");
            if (w.RuralHomes.Count < 25) Log("FAIL: too few countryside homes");
            void Put(Vector3 at, float yaw)
            {
                var p = new Vector3(at.X, w.Height(at.X, at.Z) + 0.1f, at.Z);
                cq.DebugServerTeleport?.Invoke(p);
                me.Teleport(p);
                me.Rotation = new Vector3(0, yaw, 0);
            }
            for (var i = 0; i < 3; i++)
            {
                var (hp, hy) = w.RuralHomes[i * 7 % w.RuralHomes.Count];
                var front = new Vector3(Mathf.Sin(hy), 0, Mathf.Cos(hy));
                var side = new Vector3(Mathf.Cos(hy), 0, -Mathf.Sin(hy));
                var eye = hp + front * 17 + side * 7;
                var to = hp - eye;
                Put(eye, Mathf.Atan2(-to.X, -to.Z));
                me.LookDown(0.05f);
                await Wait(3.0);
                Shot($"interior_sitio_{i}.png");
            }
            // Along a highway (Posto Rota 9 → Porto Velho), looking down the road.
            var ra = new Vector3(-100, 0, 150);
            var rb = new Vector3(950, 0, 950);
            var mid = ra.Lerp(rb, 0.45f);
            var along = (rb - ra).Normalized();
            Put(mid + new Vector3(-along.Z, 0, along.X) * 3, Mathf.Atan2(-along.X, -along.Z));
            await Wait(3.0);
            Shot("interior_estrada.png");
            Log($"fps {Engine.GetFramesPerSecond()}");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "praia")
        {
            // The coast: beach and open sea past Porto das Pedras, a view along the shore, and the barrier in the water.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            if (me.ThirdPerson) me.ToggleView();
            const float z0 = 250;
            var shore = 2600f;
            while (shore < WorldGen.Size / 2f && w.Height(shore, z0) > WorldGen.WaterLevel) shore += 2;
            Log($"shore at x={shore:0} (coast mean {WorldGen.CoastR:0}), sea depth at the edge {WorldGen.WaterLevel - w.Height(WorldGen.Size / 2f - 5, z0):0.0} m, town ground {w.Height(2600, z0):0.0}");
            if (shore < WorldGen.CoastR - 120 || shore > WorldGen.CoastR + 120) Log("FAIL: shoreline not where expected");
            void Put(Vector3 at, float yaw)
            {
                var p = new Vector3(at.X, w.Height(at.X, at.Z) + 0.1f, at.Z);
                cq.DebugServerTeleport?.Invoke(p);
                me.Teleport(p);
                me.Rotation = new Vector3(0, yaw, 0);
            }
            Put(new Vector3(shore - 45, 0, z0), -Mathf.Pi / 2);
            me.LookDown(0.05f);
            await Wait(3.0);
            Shot("praia_mar.png");
            Put(new Vector3(shore - 30, 0, z0 + 6), -Mathf.Pi / 2 + 1.25f);
            await Wait(2.0);
            Shot("praia_costa.png");
            Put(new Vector3(shore - 140, 0, z0), -Mathf.Pi / 2);
            await Wait(2.0);
            Shot("praia_chegando.png");
            // Walk out to sea: stopped by the barrier ~75 m past the mean shoreline.
            Put(new Vector3(shore + 5, 0, z0), -Mathf.Pi / 2);
            await Wait(1.0);
            Log($"at sea: {me.GlobalPosition}");
            Input.ActionPress("move_forward");
            for (var i = 0; i < 6; i++) { await Wait(2); Log($"walking: {me.GlobalPosition}"); }
            Shot("praia_barreira.png");
            Input.ActionRelease("move_forward");
            var x = me.GlobalPosition.X;
            Log($"walked into the sea: stopped at x={x:0.0}, water depth {WorldGen.WaterLevel - w.Height(x, z0):0.0} m");
            if (w.Height(x + 3, z0) < WorldGen.WaterLevel - 1.6f) Log("FAIL: walked past waist-deep water");
            Log($"fps {Engine.GetFramesPerSecond()}");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "casa")
        {
            // Houses seen from inside their lots: the facade and a three-quarter view of the side.
            var cq = _client!;
            var me = cq.Me!;
            if (me.ThirdPerson) me.ToggleView();
            for (var i = 1; i <= 5; i++)
            {
                if (!cq.DebugGoToDoor(-i * 7)) break;
                var facing = me.GlobalBasis.Z;
                me.Teleport(me.GlobalPosition + facing * 4.5f);
                cq.DebugServerTeleport?.Invoke(me.GlobalPosition);
                me.LookDown(-0.3f);
                await Wait(2.5);
                Shot($"casa_{i}_frente.png");
                me.Teleport(me.GlobalPosition + me.GlobalBasis.X * 3.2f);
                me.Rotation = me.Rotation with { Y = me.Rotation.Y + 0.6f };
                await Wait(1.5);
                Shot($"casa_{i}_lado.png");
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "cidade")
        {
            // Places in town and around it, each from a raised three-quarter view and from eye level.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            _server!.DebugWeather("Clear");
            if (me.ThirdPerson) me.ToggleView();
            var only = OS.GetEnvironment("ASH_SIGHTS");
            var seen = new System.Collections.Generic.Dictionary<string, int>();
            var list = w.Sights.Select(s => (s.Kind, s.Pos, s.Facing)).ToList();
            var market = w.Landmarks.Find(l => l.Text == "MERCADO");
            if (market.Text is not null) list.Add(("mercado", market.Pos, market.Facing));
            foreach (var (kind, pos, facing) in list)
            {
                if (!string.IsNullOrEmpty(only) && !only.Split(',').Contains(kind)) continue;
                seen[kind] = (seen.TryGetValue(kind, out var sc) ? sc : 0) + 1;
                if (seen[kind] > 2) continue;
                var flat = new Vector3(facing.X, 0, facing.Z).Normalized();
                var side = flat.Cross(Vector3.Up);
                var far = kind is "industrial" ? 95f : kind is "praca" ? 40f : 26f;
                foreach (var (tag, dist, lift, sideOff) in new[] { ("alto", far, kind is "industrial" ? 40f : 14f, far * 0.5f), ("rua", far * 0.55f, 0f, 3f) })
                {
                    me.Noclip = lift > 0;   // hover for the raised view
                    var at = pos + flat * dist + side * sideOff;
                    var p = new Vector3(at.X, w.Height(at.X, at.Z) + 0.3f + lift, at.Z);
                    me.Teleport(p);
                    cq.DebugServerTeleport?.Invoke(p);
                    var to = pos - p;
                    me.Rotation = new Vector3(0, Mathf.Atan2(-to.X, -to.Z), 0);
                    me.LookDown(-Mathf.Atan2(to.Y + 2, new Vector2(to.X, to.Z).Length()) );
                    await Wait(lift > 0 ? 1.2 : 3.5);
                    Shot($"cid_{kind}{seen[kind]}_{tag}.png");
                }
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "props")
        {
            // Abandoned cars from the roadside, and inside abandoned houses and shops (eye level, looking in).
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            _server!.DebugWeather("Clear");
            _server.DebugSetHour(11);
            if (me.ThirdPerson) me.ToggleView();
            var only = OS.GetEnvironment("ASH_SIGHTS");
            var seen = new System.Collections.Generic.Dictionary<string, int>();
            foreach (var (kind, pos, facing) in w.Sights)
            {
                if (kind != "carro" && kind != "ruina" && !kind.StartsWith("loja_") && !kind.StartsWith("fachada_")) continue;
                if (!string.IsNullOrEmpty(only) && !only.Split(',').Contains(kind)) continue;
                seen[kind] = (seen.TryGetValue(kind, out var sc) ? sc : 0) + 1;
                if (seen[kind] > (kind == "carro" ? 3 : 1)) continue;
                Vector3 p, look;
                if (kind.StartsWith("fachada_"))
                {
                    var fwd = new Vector3(facing.X, 0, facing.Z).Normalized();
                    var at = pos + fwd * (kind == "fachada_policia" ? 21f : 30f) + fwd.Cross(Vector3.Up) * (kind == "fachada_policia" ? 5f : 12f);
                    p = new Vector3(at.X, w.Height(at.X, at.Z) + 0.1f, at.Z);
                    look = pos + Vector3.Up * 9f - (p + Vector3.Up * 1.6f);
                }
                else if (kind == "carro")
                {
                    var side = new Vector3(facing.X, 0, facing.Z).Normalized();
                    var at = pos + side * 4.5f + side.Cross(Vector3.Up) * 2.5f;
                    p = new Vector3(at.X, w.Height(at.X, at.Z) + 0.1f, at.Z);
                    look = pos + Vector3.Up * 0.6f - (p + Vector3.Up * 1.6f);
                }
                else { p = pos + Vector3.Up * 0.1f; look = facing; }
                me.Teleport(p);
                cq.DebugServerTeleport?.Invoke(p);
                me.Rotation = new Vector3(0, Mathf.Atan2(-look.X, -look.Z), 0);
                me.LookDown(-Mathf.Atan2(look.Y, new Vector2(look.X, look.Z).Length()) * 0.7f - 0.12f);
                await Wait(3.0);
                Shot($"prop_{kind}{seen[kind]}.png");
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "parede")
        {
            // Third person with a shoulder against a house's outside wall: the camera must stay outside.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            if (!me.ThirdPerson) me.ToggleView();
            var space = me.GetWorld3D().DirectSpaceState;
            var bad = 0;
            for (var i = 0; i < 6; i++)
            {
                var (hp, hy) = w.RuralHomes[i * 5 % w.RuralHomes.Count];
                var hdir = new Vector3(Mathf.Sin(hy), 0, Mathf.Cos(hy));
                var side = i % 2 == 0 ? hdir : new Vector3(hdir.Z, 0, -hdir.X);
                var probeFrom = hp + side * 14 + Vector3.Up * 2.2f;
                me.Teleport(hp + side * 14 + Vector3.Up * 0.5f);
                cq.DebugServerTeleport?.Invoke(me.GlobalPosition);
                await Wait(1.5);
                var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(probeFrom, hp + Vector3.Up * 2.2f, 1, [me.GetRid()]));
                if (hit.Count == 0) { Log($"wall {i}: no wall found"); continue; }
                var wp = (Vector3)hit["position"];
                var n = ((Vector3)hit["normal"] with { Y = 0 }).Normalized();
                var at = new Vector3(wp.X, w.Height(wp.X, wp.Z), wp.Z) + n * 0.36f;
                me.Teleport(at);
                cq.DebugServerTeleport?.Invoke(at);
                me.Rotation = new Vector3(0, Mathf.Atan2(n.Z, -n.X), 0);   // the wall on the right
                me.LookDown(0.1f);
                await Wait(1.5);
                var cam = me.Camera.GlobalPosition;
                var outside = (cam - wp).Dot(n);
                Log($"wall {i}: camera {outside:0.00} m in front of the wall");
                if (outside < 0.05f) bad++;
                Shot($"parede_{i}.png");
            }
            if (bad > 0) Log($"FAIL: camera went through {bad} wall(s)");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "mochila")
        {
            // Each rucksack worn, seen from the front, the side and the back.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var safe = WorldGen.SafeZoneSpec;   // no zombies walking into the pictures
            var at = new Vector3(safe.X + 14, 0, safe.Z + 9);
            var p0 = new Vector3(at.X, w.Height(at.X, at.Z) + 0.3f, at.Z);
            cq.DebugServerTeleport?.Invoke(p0);
            me.Teleport(p0);
            me.Rotation = Vector3.Zero;
            if (!me.ThirdPerson) me.ToggleView();
            void Close(string name)
            {
                var img = GetViewport().GetTexture().GetImage();
                var sz2 = img.GetSize();
                var crop = img.GetRegion(new Rect2I(sz2.X / 2 - 260, sz2.Y / 2 - 140, 520, 520));
                crop.Resize(1040, 1040, Image.Interpolation.Lanczos);
                crop.SavePng(Path.Combine(dir, name));
            }
            foreach (var bag in new[] { "mil_backpack", "bag_hiking", "bag_school" })
            {
                if (!await _server!.DebugGive(1, bag)) { Log("FAIL: give " + bag); continue; }
                await Wait(1.0);
                cq.DebugWear(bag, true);
                await Wait(1.5);
                Log($"{bag} worn: " + _server.DebugWorn(1));
                foreach (var (yaw, tag) in new[] { (Mathf.Pi, "frente"), (Mathf.Pi / 2, "lado"), (0.35f, "costas") })
                {
                    me.DebugCameraYaw(yaw);
                    me.LookDown(0.12f);
                    await Wait(0.8);
                    Close($"mochila_{bag}_{tag}.png");
                }
            }
            me.DebugCameraYaw(0);
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "andar")
        {
            // Gait seen from the side: sprint lean, jump and landing, and the limp with a broken leg.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var basePos = new Vector3(600, 0, 600);
            for (var i = 0; i < 60 && w.Height(basePos.X, basePos.Z) > 40; i++) basePos += new Vector3(37, 0, 23);
            var p0 = new Vector3(basePos.X, w.Height(basePos.X, basePos.Z) + 0.1f, basePos.Z);
            cq.DebugServerTeleport?.Invoke(p0);
            me.Teleport(p0);
            me.Rotation = Vector3.Zero;   // facing -Z
            _server!.DebugInvincible(1, true);
            if (!me.ThirdPerson) me.ToggleView();
            await Wait(1.5);
            var cam = new Camera3D { Fov = 45 };
            AddChild(cam);
            var follow = true;
            async void Track()
            {
                while (follow && IsInstanceValid(cam))
                {
                    var at = me.GlobalPosition + Vector3.Up * 0.95f;
                    cam.GlobalPosition = at + new Vector3(4.2f, 0.4f, -0.6f);
                    cam.LookAt(at, Vector3.Up);
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                }
            }
            cam.MakeCurrent();
            Track();
            _server.DebugClearZombies(me.GlobalPosition, 80);
            // The everyday gait with a rifle, all four ways; the legs must follow the travel, the trunk the aim.
            cq.DebugDrop("pistol_vk9");
            await Wait(0.5);
            if (await _server.DebugGive(1, "rifle_fal")) { await Wait(0.6); cq.DebugEquip("rifle_fal"); await Wait(1.2); }
            var body = me.GetChildren().OfType<Humanoid>().First();
            Shot("anda_parado.png");
            foreach (var (tag, keys) in new[] { ("frente", new[] { "move_forward" }), ("direita", ["move_right"]), ("re", ["move_back"]), ("diagonal", ["move_forward", "move_left"]) })
            {
                cq.DebugServerTeleport?.Invoke(p0);
                me.Teleport(p0);
                await Wait(0.6);
                foreach (var k in keys) Input.ActionPress(k);
                await Wait(0.9);
                for (var k = 1; k <= 3; k++) { Shot($"anda_{tag}_{k}.png"); await Wait(0.13); }
                Log($"gait {tag}: legs turned {Mathf.RadToDeg(body.DebugTravel.Yaw):0}° backwards={body.DebugTravel.Backwards}");
                if (tag == "direita" && Mathf.Abs(body.DebugTravel.Yaw) < 0.7f) Log("FAIL: legs do not follow the strafe");
                if (tag == "re" && !body.DebugTravel.Backwards) Log("FAIL: walks backwards with forward steps");
                // Slide of the planted foot: its slowest ground speed over a stride should be near zero.
                // Over windows of a tenth of a second: the body moves in physics steps, single frames are only noise.
                var path = new System.Collections.Generic.List<(double T, Vector3 P)>();
                for (var i = 0; i < 110; i++)
                {
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    if (body.DebugFoot is { } f) path.Add((Time.GetTicksUsec() / 1e6, f));
                }
                var speeds = new System.Collections.Generic.List<float>();
                for (int i = 0, j = 0; i < path.Count; i++)
                {
                    while (j < path.Count && path[j].T - path[i].T < 0.1) j++;
                    if (j >= path.Count) break;
                    var step = path[j].P - path[i].P;
                    speeds.Add(new Vector2(step.X, step.Z).Length() / (float)(path[j].T - path[i].T));
                }
                speeds.Sort();
                Log(speeds.Count < 10 ? "FAIL: foot not measured" : $"gait {tag}: planted foot {speeds[speeds.Count / 10]:0.00} m/s, swinging {speeds[^(speeds.Count / 10)]:0.0}, body {body.Speed:0.0} m/s");
                foreach (var k in keys) Input.ActionRelease(k);
                await Wait(0.5);
            }
            Input.ActionPress("move_forward");
            Input.ActionPress("sprint");
            await Wait(1.2);
            for (var k = 1; k <= 3; k++) { Shot($"anda_corrida_{k}.png"); await Wait(0.17); }
            Input.ActionPress("jump");
            await Wait(0.05);
            Input.ActionRelease("jump");
            await Wait(0.2);
            Shot("anda_pulo_ar.png");
            for (var i = 0; i < 90 && !me.IsOnFloor(); i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await Wait(0.06);
            Shot("anda_pulo_pouso.png");
            Input.ActionRelease("sprint");
            Input.ActionRelease("move_forward");
            await Wait(1.0);
            // Broken leg: a limp.
            _server.Players[1].LegFracture = true;
            await Wait(1.5);
            Log($"leg fracture on client: {me.LegFracture}");
            Input.ActionPress("move_forward");
            await Wait(1.5);
            for (var k = 1; k <= 4; k++) { Shot($"anda_manca_{k}.png"); await Wait(0.22); }
            Input.ActionRelease("move_forward");
            follow = false;
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "pulo")
        {
            // Jump height, climbing a chest-high block, vaulting a waist-high wall, refusing a 2.4 m wall, and a real lot wall.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            if (me.ThirdPerson) me.ToggleView();
            var basePos = new Vector3(600, 0, 600);
            for (var i = 0; i < 60 && w.Height(basePos.X, basePos.Z) > 40; i++) basePos += new Vector3(37, 0, 23);
            float Gy(Vector3 p) => w.Height(p.X, p.Z);
            void Put(Vector3 at)
            {
                var p = new Vector3(at.X, Gy(at) + 0.05f, at.Z);
                cq.DebugServerTeleport?.Invoke(p);
                me.Teleport(p);
                me.Rotation = Vector3.Zero;   // facing -Z
            }
            StaticBody3D Block(Vector3 at, Vector3 size)
            {
                var body = new StaticBody3D { CollisionLayer = 1 };
                body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
                body.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.6f, 0.58f, 0.55f) } });
                GetTree().CurrentScene.AddChild(body);
                body.GlobalPosition = new Vector3(at.X, Gy(at) + size.Y / 2 - 0.15f, at.Z);
                return body;
            }
            // 1) plain jump: peak height
            Put(basePos);
            await Wait(1.0);
            var y0 = me.GlobalPosition.Y;
            Input.ActionPress("jump");
            await Wait(0.05);
            Input.ActionRelease("jump");
            var peak = y0;
            for (var i = 0; i < 60; i++) { await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame); peak = Mathf.Max(peak, me.GlobalPosition.Y); }
            Log($"jump peak {peak - y0:0.00} m");
            if (peak - y0 < 0.4f || peak - y0 > 0.9f) Log("FAIL: jump height not realistic");
            await Wait(0.8);
            // 2) waist-high wall 1.0 m, 20 cm thick → vault to the other side
            var a = basePos + new Vector3(8, 0, 0);
            var wall = Block(a + new Vector3(0, 0, -0.7f), new Vector3(3, 1.15f, 0.2f));
            Put(a);
            await Wait(0.8);
            var feetY0 = me.GlobalPosition.Y;
            var ok = me.DebugMantle();
            var peakV = feetY0;
            for (var i = 0; i < 12; i++) { await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame); peakV = Mathf.Max(peakV, me.GlobalPosition.Y); }
            Shot("pulo_vault_meio.png");
            for (var i = 0; i < 60; i++) { await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame); peakV = Mathf.Max(peakV, me.GlobalPosition.Y); }
            Log($"vault feet rise {peakV - feetY0:0.00} m (wall 1.0 m)");
            if (peakV - feetY0 > 0.75f) Log("FAIL: vault is a big hop");
            // Same vault seen from outside (third person).
            Put(a);
            await Wait(0.8);
            me.ToggleView();
            await Wait(0.6);
            me.DebugMantle();
            await Wait(0.12);
            Shot("pulo_vault_3p_a.png");
            await Wait(0.13);
            Shot("pulo_vault_3p.png");
            await Wait(0.15);
            Shot("pulo_vault_3p_c.png");
            await Wait(1.0);
            me.ToggleView();
            await Wait(0.3);
            Log($"vault: started={ok} info={me.DebugMantleInfo} z {a.Z:0.0} -> {me.GlobalPosition.Z:0.0}");
            if (!ok || !me.DebugMantleInfo.StartsWith("vault") || me.GlobalPosition.Z > a.Z - 1.2f) Log("FAIL: did not vault the low wall");
            // 3) chest-high block 1.6 m, 2 m deep → climb on top
            var b = basePos + new Vector3(16, 0, 0);
            Block(b + new Vector3(0, 0, -1.6f), new Vector3(3, 1.75f, 2f));
            Put(b);
            await Wait(0.8);
            ok = me.DebugMantle();
            await Wait(0.45);
            Shot("pulo_escalar_meio.png");
            await Wait(1.3);
            var onTop = me.GlobalPosition.Y - Gy(b);
            Log($"climb: started={ok} info={me.DebugMantleInfo} standing {onTop:0.00} m above ground");
            if (!ok || onTop < 1.3f) Log("FAIL: did not climb the 1.6 m block");
            Shot("pulo_escalar_topo.png");
            // 4) 2.4 m wall → refused
            var tall = basePos + new Vector3(24, 0, 0);
            Block(tall + new Vector3(0, 0, -0.7f), new Vector3(3, 2.55f, 0.2f));
            Put(tall);
            await Wait(0.8);
            ok = me.DebugMantle();
            Log($"tall wall: started={ok} info={me.DebugMantleInfo}");
            if (ok) Log("FAIL: climbed a 2.4 m wall");
            // 5) 30 cm step (gate threshold / kerb): walking forward goes over it without jumping
            var st = basePos + new Vector3(32, 0, 0);
            var step = Block(st + new Vector3(0, 0, -2.5f), new Vector3(3, 1.2f, 3f));
            Put(st);
            await Wait(0.8);
            var stepTop = me.GlobalPosition.Y + 0.3f;
            step.GlobalPosition = step.GlobalPosition with { Y = stepTop - 0.6f };
            await Wait(0.1);
            Input.ActionPress("move_forward");
            await Wait(1.6);
            Input.ActionRelease("move_forward");
            await Wait(0.3);
            Log($"step: feet {me.GlobalPosition.Y:0.00} top {stepTop:0.00} z {st.Z:0.0} -> {me.GlobalPosition.Z:0.0}");
            if (me.GlobalPosition.Y < stepTop - 0.08f || me.GlobalPosition.Z > st.Z - 1.5f) Log("FAIL: did not walk up the 30 cm step");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "meiofio")
        {
            // Infected chasing a player who stands on a raised kerb / step: it has to walk up onto it.
            var cq = _client!;
            var sv = _server!;
            await Wait(3.0);
            var w = cq.World!;
            var road = w.Roads.OrderByDescending(r => r.A.DistanceTo(r.B)).First();
            var a2 = road.A.Lerp(road.B, 0.55f);
            var along = new Vector3((road.B - road.A).Normalized().X, 0, (road.B - road.A).Normalized().Y);
            var centre = w.Ground(a2.X, a2.Y);
            foreach (var h in new[] { 0.15f, 0.25f, 0.4f })
            {
                sv.DebugClearZombies(centre, 40);
                var zid = sv.DebugStepTest(centre, along, h, centre - along * 5f + Vector3.Up * 0.3f);
                cq.DebugTeleport(centre + along * 4f + Vector3.Up * (h + 0.2f), Mathf.Atan2(along.X, along.Z) + Mathf.Pi);
                var reached = -1.0;
                for (var t = 0; t < 30; t++)
                {
                    await Wait(0.5);
                    if (sv.DebugZombiePos(zid) is { } zp && (zp - centre).Dot(along) > 0.5f && zp.Y > centre.Y + h - 0.1f) { reached = t * 0.5; break; }
                }
                Log($"degrau de {h * 100:0} cm: subiu após {reached:0.0} s");
                if (reached < 0) Log($"FAIL: the infected did not step up {h * 100:0} cm");
                Shot($"zumbi_degrau_{h * 100:0}.png");
                sv.DebugRemoveGapTest(zid);
                await Wait(0.5);
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "vao")
        {
            // Infected squeezing through a narrow gap: a wall between it and the player with a 0.75 m opening 3 m to
            // the side of the straight line. It has to find the gap and come through.
            var cq = _client!;
            var me = cq.Me!;
            var sv = _server!;
            await Wait(3.0);
            var w = cq.World!;
            // An open, flat spot: a road.
            var road = w.Roads.OrderByDescending(r => r.A.DistanceTo(r.B)).First();
            var a2 = road.A.Lerp(road.B, 0.55f);
            var along = new Vector3((road.B - road.A).Normalized().X, 0, (road.B - road.A).Normalized().Y);
            var centre = w.Ground(a2.X, a2.Y);
            foreach (var (gap, label) in new[] { (0.75f, "vao de 75 cm"), (0.65f, "vao de 65 cm"), (0.9f, "porta estreita") })
            {
                var playerAt = centre + along * 5f;
                cq.DebugTeleport(playerAt, Mathf.Atan2(along.X, along.Z));
                sv.DebugClearZombies(centre, 40);
                await Wait(1.0);
                var zid = sv.DebugGapTest(1, centre, along, gap, 3f, centre - along * 6f + Vector3.Up * 0.3f);
                var reached = -1.0;
                for (var t = 0; t < 40; t++)
                {
                    await Wait(0.5);
                    if (sv.DebugZombiePos(zid) is { } zp)
                    {
                        if ((zp - centre).Dot(along) > 0.6f) { reached = t * 0.5; break; }
                        if (t % 4 == 3) Log($"  t={t * 0.5:0.0} along={(zp - centre).Dot(along):0.00} side={(zp - centre).Dot(along.Cross(Vector3.Up).Normalized()):0.00} y={zp.Y - centre.Y:0.00}");
                    }
                }
                var zEnd = sv.DebugZombiePos(zid) ?? centre;
                var sideEnd = (zEnd - centre).Dot(along.Cross(Vector3.Up).Normalized());
                Log($"{label} ({gap:0.00} m): came through after {reached:0.0} s, side {sideEnd:0.0} (gap at 3)");
                if (reached >= 0 && Mathf.Abs(sideEnd) > 12) Log("FAIL: it went round the wall instead of through the gap");
                if (reached < 0) Log($"FAIL: the infected did not come through the {label}");
                Shot($"zumbi_vao_{gap * 100:0}.png");
                sv.DebugRemoveGapTest(zid);
                await Wait(0.5);
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "auditoria")
        {
            // Map audit: ground props hanging in the air and utility poles standing on a road or street.
            var w = _client!.World!;
            var space = _client!.GetWorld3D().DirectSpaceState;
            int floating = 0, checkedProps = 0;
            var samples = new System.Collections.Generic.List<string>();
            foreach (var (pos, half, yaw) in w.GroundProps)
            {
                checkedProps++;
                var basis = new Basis(Vector3.Up, yaw);
                var worst = 0f;
                var hits = 0;
                foreach (var (ax, az) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f), (0f, 0f) })
                {
                    var cpt = pos + basis * new Vector3(ax * half.X * 0.8f, 0, az * half.Y * 0.8f);
                    var q = PhysicsRayQueryParameters3D.Create(cpt + Vector3.Up * 0.25f, cpt + Vector3.Down * 2f, WorldGen.LayerWorld);
                    var r = space.IntersectRay(q);
                    var gap = r.Count == 0 ? 2f : cpt.Y - ((Vector3)r["position"]).Y;
                    if (gap < 0.2f) hits++;
                    worst = Mathf.Max(worst, gap);
                }
                if (hits == 0)
                {
                    floating++;
                    if (samples.Count < 12) samples.Add($"{pos} gap={worst:0.00}");
                }
            }
            Log($"ground props={checkedProps} floating={floating}");
            foreach (var s2 in samples) Log("  floating " + s2);
            Log($"loot spots reported above the floor (now snapped down): {_client!.DebugFloatingLoot} e.g. {_client!.DebugFloatingAt}");
            var onRoad = w.PoleSpots.Where(p => w.PavedClearance(p.X, p.Z) < 0).ToList();
            Log($"poles={w.PoleSpots.Count} on the asphalt={onRoad.Count}");
            foreach (var p in onRoad.Take(10)) Log($"  pole on road {p} clearance={w.PavedClearance(p.X, p.Z):0.0} road={w.RoadDistance(p.X, p.Z):0.0}");
            if (floating > checkedProps / 50) Log("FAIL: too many floating props");
            if (onRoad.Count > 0) Log("FAIL: poles on the road");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "bases")
        {
            // IDs (owner = 1), the five bases, the door code, the chest, the night horde and running over.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var sv = _server!;
            Log("PROMOTE " + sv.Players[1].Name);
            await Wait(4.0);
            sv.DebugSetRole(1, "Owner");
            sv.DebugClearStructures();
            var gid = sv.DebugReassignId(1);
            Log($"owner id={gid}");
            if (gid != 1) Log("FAIL: the owner is not ID 1");
            cq.DebugChat("/id");
            await Wait(1.0);
            Log("after /id: " + cq.DebugHudText());
            var road = w.Roads.Where(r => r.Width > 6).OrderByDescending(r => r.A.DistanceTo(r.B)).First();
            var along2 = (road.B - road.A).Normalized();
            var along = new Vector3(along2.X, 0, along2.Y);
            var side = along.Cross(Vector3.Up).Normalized();
            var yawSide = Mathf.Atan2(side.X, side.Z);   // facing off the road to the side
            var ids = new System.Collections.Generic.List<int>();
            var prefabs = new[] { "pequena_1", "pequena_2", "pequena_3", "media_1", "media_2" };
            for (var i = 0; i < prefabs.Length; i++)
            {
                var a = road.A.Lerp(road.B, 0.3f);
                var at = new Vector3(a.X, 0, a.Y) + along * (i * 20f);
                cq.DebugTeleport(at, yawSide + Mathf.Pi);   // face away from the road: the base goes on the verge
                await Wait(1.2);
                sv.DebugPlaceBase(1, prefabs[i], 1);
                await Wait(1.5);
                ids.Add(sv.DebugLastBaseId);
            }
            Log($"bases placed={sv.DebugBaseCount} on client={cq.DebugBaseNodes}");
            if (cq.DebugBaseNodes < 5) Log("FAIL: bases missing on the client");
            // Photos: from the road, looking at each base.
            for (var i = 0; i < ids.Count; i++)
            {
                if (cq.DebugBaseDoorSpot(ids[i]) is not { } spot) continue;
                var outward = new Vector3(Mathf.Sin(spot.Yaw), 0, Mathf.Cos(spot.Yaw));
                var cam = spot.Pos + outward * (i < 3 ? 6f : 8.5f) + side * 2.5f;
                var lookB = spot.Pos - cam;
                cq.DebugTeleport(cam, Mathf.Atan2(-lookB.X, -lookB.Z));
                await Wait(1.5);
                Shot($"base_{prefabs[i]}.png");
            }
            // The owner sets the code and opens the door of the medium house.
            var house = ids[3];
            var door = cq.DebugBaseDoorSpot(house)!.Value;
            cq.DebugTeleport(door.Pos, door.Yaw);
            await Wait(1.2);
            Log($"door spot={door.Pos} me={me.GlobalPosition}");
            cq.DebugChat("/base senha 4321");
            await Wait(1.0);
            Log("after /base senha: " + cq.DebugHudText());
            Log($"near base door={cq.DebugNearBaseDoor} (want {house})");
            cq.DebugUseStructure();
            await Wait(1.2);
            Log($"owner opened: {sv.DebugBaseDoorOpen(house)} use={sv.DebugLastDoorUse}");
            if (!sv.DebugBaseDoorOpen(house)) Log("FAIL: the owner could not open the door");
            Shot("base_porta_aberta.png");
            cq.DebugUseStructure();
            await Wait(1.0);
            // A visitor (not the owner): keypad, a wrong code, then the right one.
            sv.DebugSetRole(1, "Player");
            Log($"visitor id={sv.DebugReassignId(1)}");
            cq.DebugUseStructure();
            await Wait(1.0);
            Log($"keypad open={cq.DebugKeypadOpen}");
            if (!cq.DebugKeypadOpen) Log("FAIL: no keypad for a visitor");
            Shot("base_teclado.png");
            cq.DebugSubmitCode("0000");
            await Wait(1.0);
            Log("door uses: " + sv.DebugLastDoorUse);
            Log($"wrong code: door open={sv.DebugBaseDoorOpen(house)} hud={cq.DebugHudText()}");
            if (sv.DebugBaseDoorOpen(house)) Log("FAIL: a wrong code opened the door");
            cq.DebugUseStructure();
            await Wait(0.8);
            cq.DebugSubmitCode("4321");
            await Wait(1.2);
            Log($"right code: door open={sv.DebugBaseDoorOpen(house)}");
            if (!sv.DebugBaseDoorOpen(house)) Log("FAIL: the right code did not open the door");
            // The door closer: walk away and it swings shut on its own.
            var away = road.A.Lerp(road.B, 0.3f);
            cq.DebugTeleport(new Vector3(away.X, 0, away.Y), 0);
            await Wait(ServerGame.DoorCloseAfter + 1.5);
            Log($"door after {ServerGame.DoorCloseAfter:0} s alone: open={sv.DebugBaseDoorOpen(house)}");
            if (sv.DebugBaseDoorOpen(house)) Log("FAIL: the door closer did not shut the door");
            sv.DebugSetRole(1, "Owner");
            sv.DebugReassignId(1);
            // Chest: placed on the road, opened from the front, items with Tab, refused from behind.
            var ra = road.A.Lerp(road.B, 0.25f);
            cq.DebugTeleport(new Vector3(ra.X, 0, ra.Y), Mathf.Atan2(along.X, along.Z));
            await Wait(1.2);
            Log("giving chest");
            try { Log($"give chest ok={await sv.DebugGive(1, "base_chest")}"); }
            catch (System.Exception e) { Log("give chest threw: " + e.Message); }
            await Wait(1.0);
            cq.DebugUse("base_chest");
            await Wait(2.5);
            var chest = sv.DebugLastChest;
            Log($"chest placed={chest is not null} nodes={cq.DebugChestNodes}");
            if (chest is null || cq.DebugChestSpot(chest.Value.ToString()) is not { } cs) { Log("FAIL: chest not placed"); Log("DONE"); return; }
            var cf = new Vector3(Mathf.Sin(cs.Yaw), 0, Mathf.Cos(cs.Yaw));
            cq.DebugTeleport(cs.Pos + cf * 1.3f, cs.Yaw);
            me.Teleport(cs.Pos + cf * 1.3f + Vector3.Up * 0.1f);
            await Wait(1.2);
            Log($"near chest={cq.DebugNearChest}");
            cq.DebugUseStructure();
            await Wait(1.2);
            Log($"chest open={sv.DebugChestOpen(chest.Value)}");
            if (!sv.DebugChestOpen(chest.Value)) Log("FAIL: chest did not open from the front");
            Shot("bau_aberto.png");
            cq.DebugOpenChestInventory();
            await Wait(2.0);
            Log($"inventory with chest={cq.DebugInventoryHasContainer}");
            if (!cq.DebugInventoryHasContainer) Log("FAIL: Tab did not show the chest");
            Shot("bau_inventario.png");
            cq.InventoryScreen.Close();
            cq.DebugUseStructure();
            await Wait(1.0);
            cq.DebugTeleport(cs.Pos - cf * 1.3f, cs.Yaw);
            await Wait(1.0);
            cq.DebugUseChestId(chest.Value.ToString());
            await Wait(1.0);
            Log($"from behind: open={sv.DebugChestOpen(chest.Value)} hud={cq.DebugHudText()}");
            if (sv.DebugChestOpen(chest.Value)) Log("FAIL: chest opened from behind");
            // Night: more infected around the player.
            cq.StaffScreen.DebugAct("time", ("hour", 22.0));
            await Wait(1.5);
            cq.StaffScreen.Close();
            sv.DebugTickNight();
            await Wait(2.0);
            Log($"night={sv.IsNight} extra infected={sv.DebugNightZombies}");
            if (sv.DebugNightZombies == 0) Log("FAIL: no night horde");
            Shot("noite.png");
            cq.StaffScreen.DebugAct("time", ("hour", 12.0));
            // Running over an infected.
            Log("run over: " + sv.DebugRunOverTest(1));
            // Clean up the test's own bases and chest.
            foreach (var id in ids) sv.DebugRemoveBase(id);
            sv.DebugRemoveChest(chest.Value);
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "painel")
        {
            // /painelstaff: only the Owner opens it; items, god, bases and a car you can drive.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var name = _server!.Players[1].Name;
            cq.DebugChat("/painelstaff");
            await Wait(1.5);
            Log($"as player: panel open={cq.StaffScreen.IsOpen}");
            if (cq.StaffScreen.IsOpen) Log("FAIL: a normal player opened the staff panel");
            Log("PROMOTE " + name);   // the test runner makes this throwaway account Owner in the dev database
            await Wait(4.0);
            _server.DebugSetRole(1, "Owner");
            // A long open road between towns, looking along it.
            var road = w.Roads.Where(r => r.Width > 6).OrderByDescending(r => r.A.DistanceTo(r.B)).First();
            var a2 = road.A.Lerp(road.B, 0.45f);
            var along = (road.B - road.A).Normalized();
            var p0 = new Vector3(a2.X, w.Height(a2.X, a2.Y) + 1.2f, a2.Y);
            cq.DebugServerTeleport?.Invoke(p0);
            me.Teleport(p0);
            me.Rotation = new Vector3(0, Mathf.Atan2(-along.X, -along.Y), 0);
            await Wait(2.5);
            cq.DebugChat("/painelstaff");
            await Wait(2.5);
            Log($"as owner: panel open={cq.StaffScreen.IsOpen} players={cq.StaffScreen.DebugPlayerRows} items={cq.StaffScreen.DebugItemRows}");
            if (!cq.StaffScreen.IsOpen || cq.StaffScreen.DebugItemRows < 10) Log("FAIL: staff panel did not open with data");
            Shot("painel_staff.png");
            cq.StaffScreen.ShowTab(1);
            var before = cq.DebugInventoryList();
            cq.StaffScreen.DebugGive("ammo_556", 60);
            await Wait(3.0);
            Log("inventory after give: " + cq.DebugInventoryList());
            if (cq.DebugInventoryList() == before) Log("FAIL: item give did nothing");
            Shot("painel_itens.png");
            cq.StaffScreen.DebugCategory("Weapon");
            await Wait(4.0);
            Shot("painel_armas.png");
            var god0 = _server.Players[1].Invincible;   // the test harness already keeps the tester invincible
            cq.StaffScreen.DebugAct("god", ("peer", 1));
            await Wait(1.5);
            Log($"god toggled on self: {god0} -> {_server.Players[1].Invincible}");
            if (_server.Players[1].Invincible == god0) Log("FAIL: god did not toggle");
            cq.StaffScreen.DebugAct("god", ("peer", 1));
            cq.StaffScreen.ShowTab(2);
            cq.StaffScreen.DebugAct("baseclaim", ("name", "QG Teste"));
            await Wait(2.5);
            Shot("painel_bases.png");
            cq.StaffScreen.DebugAct("basedelete");
            await Wait(2.5);
            Log("hud after base delete: " + cq.DebugHudText());
            cq.StaffScreen.ShowTab(3);
            cq.StaffScreen.DebugAct("weather", ("mode", "Rain"), ("label", "Chuva"));
            await Wait(2.0);
            Log($"weather after panel: {_server.CurrentWeather}");
            if (_server.CurrentWeather != "Rain") Log("FAIL: panel weather did not change");
            Shot("painel_mundo.png");
            cq.StaffScreen.DebugAct("weather", ("mode", "auto"), ("label", "auto"));
            cq.StaffScreen.ShowTab(4);
            cq.StaffScreen.DebugAct("vehicle", ("type", "Sedan"));
            await Wait(2.5);
            Shot("painel_veiculos.png");
            Log($"vehicles on client: {cq.Vehicles.Count}");
            if (cq.Vehicles.Count == 0) { Log("FAIL: vehicle not spawned"); Log("DONE"); return; }
            cq.StaffScreen.Close();
            await Wait(2.0);
            var car = cq.Vehicles.Values.First();
            Log($"car at {car.GlobalPosition}, me at {me.GlobalPosition}, ground {w.Height(car.GlobalPosition.X, car.GlobalPosition.Z):0.00}");
            Shot("carro_parado.png");
            cq.DebugToggleVehicle();
            await Wait(1.5);
            Log($"driving={cq.Driving is not null}");
            if (cq.Driving is null) { Log("FAIL: could not enter the car"); Log("DONE"); return; }
            var c0 = car.GlobalPosition;
            car.DebugStartEngine();
            Input.ActionPress("move_forward");
            await Wait(4.0);
            Log($"after 4 s of throttle: {car.Kmh:0} km/h, moved {car.GlobalPosition.DistanceTo(c0):0.0} m, up={car.GlobalBasis.Y.Y:0.00}");
            if (car.GlobalPosition.DistanceTo(c0) < 8) Log("FAIL: the car did not drive");
            Shot("carro_dirigindo.png");
            Input.ActionPress("move_left");
            await Wait(1.5);
            Input.ActionRelease("move_left");
            Input.ActionRelease("move_forward");
            Input.ActionPress("jump");
            await Wait(2.5);
            Input.ActionRelease("jump");
            Log($"braked: {car.Kmh:0} km/h; server sees player at {_server.Players[1].Pos}");
            cq.DebugToggleVehicle();
            await Wait(1.5);
            Log($"after exit: driving={cq.Driving is not null} seat={me.Seat is not null} me={me.GlobalPosition} car={car.GlobalPosition}");
            if (cq.Driving is not null || me.GlobalPosition.DistanceTo(car.GlobalPosition) > 6) Log("FAIL: exit did not put the player beside the car");
            me.Rotation = new Vector3(0, Mathf.Atan2(-(car.GlobalPosition - me.GlobalPosition).X, -(car.GlobalPosition - me.GlobalPosition).Z), 0);
            await Wait(1.0);
            Shot("carro_saindo.png");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "tp")
        {
            // /tp through the chat, then stay there past a state save: the player must not be pulled back.
            var cq = _client!;
            var me = cq.Me!;
            var from = me.GlobalPosition;
            _server!.DebugSetRole(1, "Owner");
            await Wait(1.0);
            var tx = from.X + 900; var tz = from.Z - 700;
            tx = Mathf.Clamp(tx, -2300, 2300); tz = Mathf.Clamp(tz, -2300, 2300);
            cq.DebugChat($"/tp {tx.ToString(System.Globalization.CultureInfo.InvariantCulture)} {tz.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            await Wait(2.0);
            Log($"after /tp: {me.GlobalPosition} (asked {tx:0}, {tz:0})");
            for (var i = 0; i < 6; i++) { await Wait(5.0); Log($"t+{(i + 1) * 5}s: {me.GlobalPosition}"); }
            var off = new Vector2(me.GlobalPosition.X - tx, me.GlobalPosition.Z - tz).Length();
            Log($"distance from target after 30 s: {off:0.0} m");
            if (off > 30) Log("FAIL: teleport was undone");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "armas")
        {
            // Every weapon in the catalog: drawn in first person at the hip and aimed, a few also in third person,
            // and one shot each so every recorded gunshot is played.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var mk = w.Landmarks.FindIndex(l => l.Text == "MERCADO");
            var (_, spos, sface) = w.Landmarks[mk];
            var flat = new Vector3(sface.X, 0, sface.Z).Normalized();
            var at = spos + flat * 18;
            var p0 = new Vector3(at.X, w.Height(at.X, at.Z) + 1.2f, at.Z);
            cq.DebugServerTeleport?.Invoke(p0);
            me.Teleport(p0);
            me.Rotation = new Vector3(0, Mathf.Atan2(flat.X, flat.Z), 0);
            if (me.ThirdPerson) me.ToggleView();
            var only = OS.GetEnvironment("ASH_WEAPONS");
            var thirdPerson = new[] { "rifle_fal", "rifle_lever", "pistol_luger", "smg_suomi", "rifle_kestrel", "sniper_harrow", "melee_axe", "melee_katana", "pistol_magnum", "rifle_enfield", "shotgun_double" };
            var failures = 0;
            // The starting pistol sits in the holster; drop it so every pistol in the list can take that slot.
            cq.DebugDrop("pistol_vk9");
            await Wait(0.6);
            foreach (var (id, spec) in ItemRules.Weapons)
            {
                if (!string.IsNullOrEmpty(only) && !only.Split(',').Contains(id)) continue;
                if (!await _server!.DebugGive(1, id)) { Log($"FAIL: could not give {id}"); failures++; continue; }
                if (spec.Ammo != "") await _server!.DebugGive(1, spec.Ammo);
                await Wait(0.5);
                if (me.DebugWeaponId != id && !cq.DebugEquip(id)) { Log($"FAIL: could not equip {id}"); failures++; continue; }
                for (var i = 0; i < 30 && me.DebugWeaponId != id; i++) await Wait(0.1);
                await Wait(1.2);
                me.LookDown(0);
                Shot($"arma_{id}.png");
                if (spec.Mode != FireMode.Melee)
                {
                    cq.DebugForceAim = true;
                    await Wait(0.9);
                    Shot($"arma_{id}_mira.png");
                    cq.DebugForceAim = false;
                    _server!.DebugFire(1, -me.GlobalBasis.Z);
                    await Wait(0.05);
                    Shot($"arma_{id}_tiro.png");
                    await Wait(0.5);
                    Shot($"arma_{id}_fumaca.png");
                    // The action worked by hand (half way through the stroke) and the brass thrown.
                    var brass = me.DebugShells;
                    me.Kick(spec.Recoil);
                    for (var i = 0; i < 90 && me.DebugCycle is > 0 and < 0.5f; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
                    Shot($"arma_{id}_ciclo.png");
                    await Wait(0.3);
                    if (me.DebugShells == brass && id is not ("pistol_magnum" or "pistol_nagant" or "shotgun_double")) Log($"FAIL: {id} threw no case");
                    await Wait(0.5);
                }
                if (thirdPerson.Contains(id))
                {
                    me.ToggleView();
                    await Wait(1.0);
                    Shot($"arma_{id}_3p.png");
                    me.ToggleView();
                    await Wait(0.5);
                }
                Log($"{id}: model {(WeaponModels.For(id) is { } lk ? $"{lk.Mesh.GetAabb().Size.X:0.00} m" : "MISSING")} held={me.DebugWeaponId}");
                cq.DebugDrop(id); await Wait(0.6);
            }
            Log(failures == 0 ? "all weapons drawn" : $"FAIL: {failures} weapons");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "cabine")
        {
            // Driver's view of a sedan: the hand on the key, the cabin, steering, and the outside with the rider.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var road = w.Roads.Where(r => r.Width > 6).OrderByDescending(r => r.A.DistanceTo(r.B)).First();
            var a2 = road.A.Lerp(road.B, 0.3f);
            var along = new Vector3(road.B.X - road.A.X, 0, road.B.Y - road.A.Y).Normalized();
            var at = new Vector3(a2.X, w.Height(a2.X, a2.Y) + 0.15f, a2.Y);
            var id = _server!.DebugSpawnVehicle(Godot.OS.GetEnvironment("ASH_CAR") is { Length: > 0 } ct ? ct : "Sedan", at, Mathf.Atan2(along.X, along.Z));
            await Wait(1.5);
            var v = cq.Vehicles[id];
            var near = v.GlobalPosition + v.GlobalBasis.X * 2f + Vector3.Up * 0.5f;
            cq.DebugServerTeleport?.Invoke(near);
            me.Teleport(near);
            await Wait(1.0);
            cq.DebugToggleVehicle();
            await Wait(1.5);
            if (cq.Driving != v) { Log("FAIL: could not get in"); Log("DONE"); return; }
            v.DebugSetCockpit(true);
            await Wait(0.8);
            Shot("cab_1_parado.png");
            Input.ParseInputEvent(new InputEventAction { Action = "ignition", Pressed = true, Strength = 1 });
            await Wait(0.5);
            Shot("cab_2_chave.png");
            for (var k = 0; k < 30 && !v.EngineRunning; k++) await Wait(0.1);
            Input.ParseInputEvent(new InputEventAction { Action = "ignition", Pressed = false });
            Log($"running={v.EngineRunning}");
            Input.ActionPress("move_left");
            await Wait(1.2);
            Shot("cab_3_volante.png");
            Input.ActionRelease("move_left");
            v.DebugSetCockpit(false);
            var cam = new Camera3D { Fov = 50 };
            AddChild(cam);
            var cc = v.GlobalPosition + Vector3.Up * 1.0f;
            cam.GlobalPosition = cc + v.GlobalBasis * new Vector3(3.0f, 0.5f, 0.6f);
            cam.LookAt(cc, Vector3.Up);
            cam.MakeCurrent();
            await Wait(0.6);
            Shot("cab_4_fora.png");
            cam.GlobalPosition = cc + v.GlobalBasis * new Vector3(0.9f, 1.2f, 2.6f);
            cam.LookAt(cc + v.GlobalBasis * new Vector3(0.3f, -0.1f, 0.3f), Vector3.Up);
            await Wait(0.5);
            Shot("cab_5_parabrisa.png");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "veiculos")
        {
            // The six vehicles: photographed on a road, then driven (car and bike), flown (helicopter), shot and
            // crashed until they smoke, and repaired with a repair kit.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var road = w.Roads.Where(r => r.Width > 6).OrderByDescending(r => r.A.DistanceTo(r.B)).First();
            var along2 = (road.B - road.A).Normalized();
            var along = new Vector3(along2.X, 0, along2.Y);
            var side = along.Cross(Vector3.Up);
            var mid = road.A.Lerp(road.B, 0.4f);
            Vector3 Ground(Vector3 p) => new(p.X, w.Height(p.X, p.Z), p.Z);
            var basePos = Ground(new Vector3(mid.X, 0, mid.Y));
            var yaw = Mathf.Atan2(along.X, along.Z);
            var p0 = basePos - along * 8 + Vector3.Up * 1.2f;
            cq.DebugServerTeleport?.Invoke(p0);
            me.Teleport(p0);
            await Wait(2.0);
            var types = new[] { "Sedan", "Pickup4x4", "Motorcycle", "DirtBike", "ArmoredCarrier", "Helicopter" };
            var ids = new System.Collections.Generic.Dictionary<string, int>();
            for (var i = 0; i < types.Length; i++)
            {
                // In a row down the middle of the road (the verges are forest), 15 m apart.
                var at = Ground(basePos + along * (i * 15f)) + Vector3.Up * 0.15f;
                ids[types[i]] = _server!.DebugSpawnVehicle(types[i], at, yaw);
            }
            await Wait(2.5);
            Log($"vehicles on client: {cq.Vehicles.Count}");
            if (cq.Vehicles.Count < types.Length) Log("FAIL: vehicles missing");
            var cam = new Camera3D { Fov = 50, Far = 2000 };
            AddChild(cam);
            async Task Photo(string type, string name, Vector3 offset)
            {
                var v = cq.Vehicles[ids[type]];
                var c = v.GlobalPosition + Vector3.Up * (v.Spec.Height * 0.45f);
                cam.GlobalPosition = c + v.GlobalBasis * offset;
                cam.LookAt(c, Vector3.Up);
                cam.MakeCurrent();
                await Wait(0.6);
                Shot($"veic_{type}_{name}.png");
            }
            foreach (var t in types)
            {
                var size = cq.Vehicles[ids[t]].Spec.Length;
                var d = t == "Helicopter" ? 11f : Mathf.Max(size * 1.15f, 3.2f);
                await Photo(t, "frente", new Vector3(d * 0.55f, d * 0.22f, d * 0.85f));
                await Photo(t, "tras", new Vector3(-d * 0.6f, d * 0.25f, -d * 0.8f));
                await Photo(t, "lado", new Vector3(d, d * 0.08f, 0));
            }
            // Smoke: front shots on the sedan; the armoured car needs 32.
            var sedan = ids["Sedan"];
            for (var i = 0; i < 6; i++) _server!.DebugDamageVehicle(sedan, 1f / 10);
            await Wait(2.5);
            await Photo("Sedan", "fumaca", new Vector3(3.5f, 1.6f, 4.5f));
            Log($"sedan damage {_server!.DebugVehicleDamage(sedan):0.00} smoking={cq.Vehicles[sedan].DebugSmoking}");
            if (!cq.Vehicles[sedan].DebugSmoking) Log("FAIL: damaged car does not smoke");
            var armored = ids["ArmoredCarrier"];
            for (var i = 0; i < 31; i++) _server.DebugDamageVehicle(armored, 1f / 32);
            Log($"armored after 31 front hits: {_server.DebugVehicleDamage(armored):0.00}");
            _server.DebugDamageVehicle(armored, 1f / 32 + 0.001f);
            await Wait(2.5);
            Log($"armored after 32 front hits: {_server.DebugVehicleDamage(armored):0.00}");
            if (_server.DebugVehicleDamage(armored) < 1) Log("FAIL: armored not disabled after 32 hits");
            await Photo("ArmoredCarrier", "fumaca", new Vector3(5f, 2.5f, 7f));
            // Repair kit on the sedan.
            var sv = cq.Vehicles[sedan];
            var near = sv.GlobalPosition - sv.GlobalBasis.X * 2.2f + Vector3.Up * 0.5f;
            cq.DebugServerTeleport?.Invoke(near);
            me.Teleport(near);
            await _server.DebugGive(1, "veh_repairkit");
            await Wait(1.5);
            cq.DebugUse("veh_repairkit");
            await Wait(10.0);
            Log($"sedan after repair kit: {_server.DebugVehicleDamage(sedan):0.00} smoking={sv.DebugSmoking} inv={cq.DebugInventoryList()}");
            if (_server.DebugVehicleDamage(sedan) > 0) Log("FAIL: repair kit did not fix the engine");
            // Fuel: an empty tank, then a 20-litre can poured in.
            _server.DebugSetFuel(sedan, 0);
            await Wait(0.8);
            Log($"sedan fuel emptied: server={_server.DebugVehicleFuel(sedan):0.0} client={sv.Fuel:0.0}");
            if (sv.Fuel != 0) Log("FAIL: client did not get the empty tank");
            await _server.DebugGive(1, "veh_fuelcan");
            await Wait(1.5);
            cq.DebugUse("veh_fuelcan");
            await Wait(8.0);
            Log($"sedan after fuel can: server={_server.DebugVehicleFuel(sedan):0.0} client={sv.Fuel:0.0}");
            if (Mathf.Abs(_server.DebugVehicleFuel(sedan) - 20) > 0.01f || Mathf.Abs(sv.Fuel - 20) > 0.01f) Log("FAIL: fuel can did not put 20 L in");
            // Drive the sedan and the sport bike down the road.
            // Fresh ones on empty stretches of the same road, so nothing stands in the way.
            var driveIds = new System.Collections.Generic.Dictionary<string, int>
            {
                ["Sedan"] = _server.DebugSpawnVehicle("Sedan", Ground(road.A.Lerp(road.B, 0.12f) is var a1 ? new Vector3(a1.X, 0, a1.Y) : default) + Vector3.Up * 0.15f, yaw),
                ["Motorcycle"] = _server.DebugSpawnVehicle("Motorcycle", Ground(road.A.Lerp(road.B, 0.62f) is var a2 ? new Vector3(a2.X, 0, a2.Y) : default) + Vector3.Up * 0.15f, yaw),
            };
            await Wait(2.0);
            foreach (var t in new[] { "Sedan", "Motorcycle" })
            {
                var v = cq.Vehicles[driveIds[t]];
                var nearV = v.GlobalPosition - v.GlobalBasis.X * 1.8f + Vector3.Up * 0.5f;
                cq.DebugServerTeleport?.Invoke(nearV);
                me.Teleport(nearV);
                await Wait(1.0);
                cq.DebugToggleVehicle();
                await Wait(1.5);
                if (cq.Driving != v) { Log($"FAIL: could not get on the {t}"); continue; }
                Log($"{t}: engine sound={v.DebugEngineSound}");
                // The rider on board, from the side and from behind.
                await Wait(0.8);
                foreach (var (tag, off) in new[] { ("piloto_lado", new Vector3(3.2f, 1.0f, 0.4f)), ("piloto_tras", new Vector3(1.4f, 1.6f, -3.6f)) })
                {
                    var cc = v.GlobalPosition + Vector3.Up * 0.8f;
                    cam.GlobalPosition = cc + v.GlobalBasis * off;
                    cam.LookAt(cc, Vector3.Up);
                    cam.MakeCurrent();
                    await Wait(0.5);
                    Shot($"veic_{t}_{tag}.png");
                }
                v.ChaseCam.MakeCurrent();
                // The real controls: hold G to turn the key (seen from the driver's eyes), then for the manual car
                // clutch in, first gear, and let the clutch out with the throttle.
                void Tap(string action, bool down) => Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = down, Strength = down ? 1 : 0 });
                if (t == "Sedan") { v.DebugSetCockpit(true); await Wait(0.6); }
                Log($"{t}: before the key running={v.EngineRunning} gear={v.GearLabel}");
                Tap("ignition", true);
                await Wait(0.45);
                if (t == "Sedan") Shot("veic_Sedan_chave.png");
                for (var k = 0; k < 30 && !v.EngineRunning; k++) await Wait(0.1);
                Tap("ignition", false);
                Log($"{t}: after the key running={v.EngineRunning} rpm={v.Rpm:0}");
                if (!v.EngineRunning) Log($"FAIL: the {t} did not start with the key");
                if (v.Manual)
                {
                    Tap("gear_up", true); await Wait(0.15); Tap("gear_up", false);
                    Log($"{t}: shift without clutch -> gear {v.GearLabel}");
                    if (v.GearLabel != "N") Log("FAIL: shifted without the clutch");
                    Tap("sprint", true); await Wait(0.4);
                    Tap("gear_up", true); await Wait(0.15); Tap("gear_up", false);
                    Log($"{t}: with clutch -> gear {v.GearLabel}");
                    if (v.GearLabel != "1") Log("FAIL: could not engage first gear");
                }
                await Wait(0.5);
                if (t == "Sedan") { Shot("veic_Sedan_cabine.png"); v.DebugSetCockpit(false); }
                var c0 = v.GlobalPosition;
                Input.ActionPress("move_forward");
                if (v.Manual) { await Wait(0.3); Tap("sprint", false); }
                await Wait(2.7);
                Log($"{t}: 3 s after pulling away {v.Kmh:0} km/h gear {v.GearLabel} rpm {v.Rpm:0} running={v.EngineRunning}");
                if (v.Manual)
                {
                    // Second gear on the move.
                    Tap("sprint", true); await Wait(0.3);
                    Tap("gear_up", true); await Wait(0.15); Tap("gear_up", false);
                    await Wait(0.2); Tap("sprint", false);
                    Log($"{t}: shifted to {v.GearLabel}, rpm {v.Rpm:0}");
                    if (v.GearLabel != "2") Log("FAIL: could not shift to second");
                }
                Shot($"veic_{t}_painel.png");
                var yawA = Mathf.Atan2(v.GlobalBasis.Z.X, v.GlobalBasis.Z.Z);
                Input.ActionPress("move_left");
                var minUp = 1f;
                for (var k = 0; k < 6; k++) { await Wait(0.2); minUp = Mathf.Min(minUp, v.GlobalBasis.Y.Y); }
                Shot($"veic_{t}_dirigindo.png");
                Input.ActionRelease("move_left");
                var turned = Mathf.RadToDeg(Mathf.Wrap(Mathf.Atan2(v.GlobalBasis.Z.X, v.GlobalBasis.Z.Z) - yawA, -Mathf.Pi, Mathf.Pi));
                Log($"{t}: turned {turned:0} degrees in 1.2 s at {v.Kmh:0} km/h");
                if (Mathf.Abs(turned) < 20) Log($"FAIL: the {t} barely turns");
                for (var k = 0; k < 7; k++) { await Wait(0.2); minUp = Mathf.Min(minUp, v.GlobalBasis.Y.Y); }
                Input.ActionRelease("move_forward");
                Log($"{t}: {v.Kmh:0} km/h, moved {v.GlobalPosition.DistanceTo(c0):0.0} m, upright {v.GlobalBasis.Y.Y:0.00} (min {minUp:0.00})");
                Log($"{t}: fuel {_server.DebugVehicleFuel(driveIds[t]):0.000} L on the server, {v.Fuel:0.00} L shown");
                if (minUp < 0.8f) Log($"FAIL: the {t} tipped over in the turn");
                if (v.GlobalPosition.DistanceTo(c0) < 10) Log($"FAIL: the {t} did not drive");
                if (v.GlobalBasis.Y.Y < 0.8f) Log($"FAIL: the {t} fell over");
                Input.ActionPress("jump");
                await Wait(3.0);
                Input.ActionRelease("jump");
                // Stopped in gear without the clutch: a manual stalls (a bike's automatic box does not).
                Log($"{t}: stopped with the handbrake, running={v.EngineRunning}");
                if (v.Manual && v.EngineRunning) Log("FAIL: the manual car did not stall when stopped in gear");
                if (!v.Manual && !v.EngineRunning) Log("FAIL: the bike stalled");
                cq.DebugToggleVehicle();
                await Wait(1.5);
                if (cq.Driving is not null) Log($"FAIL: could not leave the {t}");
            }
            // The rider aboard the others (parked in the row).
            foreach (var t in new[] { "Pickup4x4", "DirtBike", "ArmoredCarrier" })
            {
                var v = cq.Vehicles[ids[t]];
                var nearV = v.GlobalPosition - v.GlobalBasis.X * (v.Spec.Width / 2 + 1.2f) + Vector3.Up * 0.5f;
                cq.DebugServerTeleport?.Invoke(nearV);
                me.Teleport(nearV);
                await Wait(1.0);
                cq.DebugToggleVehicle();
                await Wait(1.5);
                if (cq.Driving != v)
                {
                    // Something parked on that side (a car, a wall): try from the other side.
                    nearV = v.GlobalPosition + v.GlobalBasis.X * (v.Spec.Width / 2 + 1.2f) + Vector3.Up * 0.5f;
                    cq.DebugServerTeleport?.Invoke(nearV);
                    me.Teleport(nearV);
                    await Wait(1.0);
                    cq.DebugToggleVehicle();
                    await Wait(1.5);
                }
                if (cq.Driving != v) { Log($"FAIL: could not get on the {t}"); continue; }
                var cc = v.GlobalPosition + Vector3.Up * (v.Spec.Height * 0.55f);
                cam.GlobalPosition = cc + v.GlobalBasis * new Vector3(v.Spec.Length * 0.9f + 1.5f, 0.6f, 0.8f);
                cam.LookAt(cc, Vector3.Up);
                cam.MakeCurrent();
                await Wait(0.6);
                Shot($"veic_{t}_piloto_lado.png");
                cq.DebugToggleVehicle();
                await Wait(1.2);
            }
            // Helicopter: spool up, climb, fly forward, come down and land.
            {
                var v = cq.Vehicles[ids["Helicopter"]];
                var nearV = v.GlobalPosition - v.GlobalBasis.X * 2.5f + Vector3.Up * 0.5f;
                cq.DebugServerTeleport?.Invoke(nearV);
                me.Teleport(nearV);
                await Wait(1.0);
                cq.DebugToggleVehicle();
                await Wait(1.0);
                if (cq.Driving != v) Log("FAIL: could not board the helicopter");
                else
                {
                    var y0 = v.GlobalPosition.Y;
                    Input.ParseInputEvent(new InputEventAction { Action = "ignition", Pressed = true, Strength = 1 });
                    await Wait(0.2);
                    Input.ParseInputEvent(new InputEventAction { Action = "ignition", Pressed = false });
                    Log($"heli turbine on={v.EngineRunning}");
                    if (!v.EngineRunning) Log("FAIL: helicopter turbine did not switch on");
                    await Wait(6.0);
                    Input.ActionPress("jump");
                    await Wait(5.0);
                    Input.ActionRelease("jump");
                    Log($"heli climbed {v.GlobalPosition.Y - y0:0.0} m, sound={v.DebugEngineSound}");
                    if (v.GlobalPosition.Y - y0 < 8) Log("FAIL: helicopter did not take off");
                    Shot("veic_Helicopter_voando.png");
                    cq.DebugToggleVehicle();
                    await Wait(0.5);
                    if (cq.Driving is null) Log("FAIL: left the helicopter in the air");
                    var c0 = v.GlobalPosition;
                    Input.ActionPress("move_forward");
                    await Wait(5.0);
                    Input.ActionRelease("move_forward");
                    Log($"heli flew {new Vector2(v.GlobalPosition.X - c0.X, v.GlobalPosition.Z - c0.Z).Length():0.0} m at {v.Kmh:0} km/h, height {v.AboveGround():0.0} m");
                    Shot("veic_Helicopter_frente.png");
                    Input.ActionPress("crouch");
                    for (var i = 0; i < 30 && v.AboveGround() > 0.6f; i++) await Wait(0.5);
                    Input.ActionRelease("crouch");
                    await Wait(2.0);
                    Log($"heli landed: height {v.AboveGround():0.0} m, upright {v.GlobalBasis.Y.Y:0.00}");
                    if (v.GlobalBasis.Y.Y < 0.9f) Log("FAIL: helicopter crashed");
                    cq.DebugToggleVehicle();
                    await Wait(1.0);
                    if (cq.Driving is not null) Log("FAIL: could not leave the landed helicopter");
                }
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "costas")
        {
            // Weapons that are not in the hands hang on the body: rifle slung on the back, pistol in the thigh
            // holster, blade on the belt; then with a backpack, and a long tool crossed over the rifle.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var mk = w.Landmarks.FindIndex(l => l.Text == "MERCADO");
            var (_, spos, sface) = w.Landmarks[mk];
            var flat = new Vector3(sface.X, 0, sface.Z).Normalized();
            var at = spos + flat * 18;
            var p0 = new Vector3(at.X, w.Height(at.X, at.Z) + 1.2f, at.Z);
            cq.DebugServerTeleport?.Invoke(p0);
            me.Teleport(p0);
            me.Rotation = new Vector3(0, Mathf.Atan2(flat.X, flat.Z), 0);
            if (!me.ThirdPerson) me.ToggleView();
            foreach (var def in new[] { "rifle_kestrel", "melee_machete" })
                if (!await _server!.DebugGive(1, def)) Log($"FAIL: could not give {def}");
            await Wait(1.0);
            if (me.DebugWeaponId != "") { cq.DebugEquip(me.DebugWeaponId); await Wait(0.8); }
            async Task Around(string tag)
            {
                foreach (var (name, yaw) in new[] { ("costas", 0f), ("lado", Mathf.Pi / 2), ("frente", Mathf.Pi), ("esq", -Mathf.Pi / 2) })
                {
                    me.DebugCameraYaw(yaw);
                    await Wait(0.8);
                    Shot($"costas_{tag}_{name}.png");
                }
                me.DebugCameraYaw(0);
            }
            Log("look: " + _server!.DebugLook(1));
            await Around("sem");
            if (await _server.DebugGive(1, "mil_backpack")) { await Wait(0.6); cq.DebugWear("mil_backpack", true); await Wait(1.0); }
            Log("look: " + _server.DebugLook(1));
            await Around("mochila");
            cq.DebugDrop("melee_machete");
            await Wait(0.6);
            await _server.DebugGive(1, "melee_bigaxe");
            await Wait(1.2);
            Log("look: " + _server.DebugLook(1));
            await Around("machado");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "recarga")
        {
            // Recoil climbs the aim and twitches sideways; the reload animation turns the gun and moves the support hand.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var mk = w.Landmarks.FindIndex(l => l.Text == "MERCADO");
            var (_, spos, sface) = w.Landmarks[mk];
            var flat = new Vector3(sface.X, 0, sface.Z).Normalized();
            var at = spos + flat * 18;
            var p0 = new Vector3(at.X, w.Height(at.X, at.Z) + 1.2f, at.Z);
            cq.DebugServerTeleport?.Invoke(p0);
            me.Teleport(p0);
            me.Rotation = new Vector3(0, Mathf.Atan2(flat.X, flat.Z), 0);
            if (me.ThirdPerson) me.ToggleView();
            foreach (var (gun, ammo) in new[] { ("rifle_ranger", "ammo_556"), ("pistol_vk9", "ammo_9mm"), ("shotgun_brakk", "ammo_12g"), ("rifle_mosin", "ammo_308") })
            {
                if (OS.GetEnvironment("ASH_GUNS") is { Length: > 0 } only && !only.Split(',').Contains(gun)) continue;
                await _server!.DebugGive(1, gun);
                for (var i = 0; i < 2; i++) await _server.DebugGive(1, ammo);
                await Wait(1.0);
                if (!cq.DebugEquip(gun)) Log($"FAIL: could not equip {gun}");
                await Wait(1.5);
                var pitch0 = me.DebugPitch;
                var yaw0 = me.Rotation.Y;
                var spec = ItemRules.Weapons[gun];
                for (var i = 0; i < 5; i++) { me.Kick(spec.Recoil); await Wait(0.1); }
                Log($"{gun}: recoil pitch climb {Mathf.RadToDeg(me.DebugPitch - pitch0):0.00}° yaw {Mathf.RadToDeg(me.Rotation.Y - yaw0):0.00}°");
                if (me.DebugPitch - pitch0 < 0.01f) Log("FAIL: recoil did not climb the aim");
                Shot($"rec_{gun}_kick.png");
                await Wait(1.0);
                _server.DebugFire(1, -me.GlobalBasis.Z);
                await Wait(0.6);
                cq.DebugReload();
                await Wait(0.15);
                var started = false;
                started = me.DebugReloadT < 1;
                foreach (var f in new[] { 0.2f, 0.29f, 0.38f, 0.52f, 0.6f, 0.8f })
                {
                    me.DebugReloadHold = f;
                    await Wait(0.3);
                    Shot($"rec_{gun}_{(int)(f * 100)}.png");
                }
                me.DebugReloadHold = null;
                Log($"{gun}: reload animation started={started}");
                if (!started) Log("FAIL: reload animation did not run");
                await Wait(spec.ReloadSeconds + 0.5);
                cq.DebugDrop(gun);
                await Wait(0.6);
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "inventario")
        {
            // DayZ-style compartments: each worn piece has its own room counted in slots; weapons hang on shoulder/holster/belt.
            var cq = _client!;
            var s = _server!;
            await Wait(1.0);
            Log("start: " + s.DebugCargo(1));
            foreach (var def in new[] { "bag_hiking", "cloth_cargo", "cloth_jacket_leather", "rifle_ranger", "pistol_vk9", "melee_knife",
                         "ammo_556", "ammo_9mm", "food_beans", "food_mre", "drink_water", "med_bandage", "med_bloodbag" })
                await s.DebugGive(1, def);
            await Wait(0.8);
            foreach (var def in new[] { "bag_hiking", "cloth_cargo", "cloth_jacket_leather" }) { s.DebugWear(1, def, true); await Wait(0.4); }
            await Wait(0.8);
            Log("dressed: " + s.DebugCargo(1));
            foreach (var def in new[] { "rifle_ranger", "pistol_vk9", "melee_knife" }) Log($"{def} → {s.DebugPlaceOf(1, def)}");
            if (s.DebugPlaceOf(1, "rifle_ranger") != Ashkarrow.Core.Cargo.Shoulder) Log("FAIL: rifle not on the shoulder");
            if (s.DebugPlaceOf(1, "pistol_vk9") is not (Ashkarrow.Core.Cargo.Holster or "hands")) Log("FAIL: pistol not in the holster");
            cq.DebugDrop("ammo_9mm");
            cq.DebugDrop("med_bandage");
            await Wait(1.0);
            cq.InventoryScreen.Open();
            await Wait(1.0);
            Shot("inv_compartimentos.png");
            // Fold the trousers' compartment and hover an item (DayZ-style tooltip).
            cq.InventoryScreen.DebugFold(s.DebugIdOf(1, "cloth_cargo"));
            await Wait(0.4);
            cq.InventoryScreen.DebugTip("food_mre");
            await Wait(0.4);
            Shot("inv_dica.png");
            cq.InventoryScreen.DebugTip("");
            cq.InventoryScreen.DebugFold(s.DebugIdOf(1, "cloth_cargo"));

            // Move the beans into the jacket, then the water into the pockets.
            var jacket = s.DebugIdOf(1, "cloth_jacket_leather");
            s.DebugMove(1, "food_beans", jacket);
            s.DebugMove(1, "drink_water", Ashkarrow.Core.Cargo.Pockets);
            await Wait(0.8);
            Log($"beans → {(s.DebugPlaceOf(1, "food_beans") == jacket ? "jaqueta" : s.DebugPlaceOf(1, "food_beans"))}, water → {s.DebugPlaceOf(1, "drink_water")}");
            if (s.DebugPlaceOf(1, "food_beans") != jacket) Log("FAIL: move into the jacket was not kept");
            if (s.DebugPlaceOf(1, "drink_water") != Ashkarrow.Core.Cargo.Pockets) Log("FAIL: move into the pockets was not kept");
            // A rifle does not fit in the pockets (8 slots vs 2).
            var before = s.DebugPlaceOf(1, "rifle_ranger");
            s.DebugMove(1, "rifle_ranger", Ashkarrow.Core.Cargo.Pockets);
            await Wait(0.5);
            Log($"rifle into pockets: {before} → {s.DebugPlaceOf(1, "rifle_ranger")}");
            if (s.DebugPlaceOf(1, "rifle_ranger") == Ashkarrow.Core.Cargo.Pockets) Log("FAIL: a rifle went into the pockets");
            Shot("inv_movido.png");

            // Fill the backpack with rifles until there is no room; the next one must be refused.
            var given = 0;
            while (s.DebugHasRoom(1, "rifle_ranger") && given < 12) { await s.DebugGive(1, "rifle_ranger"); given++; await Wait(0.3); }
            Log($"rifles until full: {given} · room for another: {s.DebugHasRoom(1, "rifle_ranger")} · {s.DebugCargo(1)}");
            if (given == 12) Log("FAIL: never ran out of room");
            // Taking the full backpack off would leave everything without a place: refused.
            s.DebugWear(1, "bag_hiking", false);
            await Wait(0.6);
            Log($"backpack after trying to take it off: {s.DebugPlaceOf(1, "bag_hiking")}");
            if (s.DebugPlaceOf(1, "bag_hiking") != "worn") Log("FAIL: a full backpack came off");
            await Wait(0.5);
            Shot("inv_cheio.png");
            cq.InventoryScreen.Close();
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "fundo")
        {
            // Backdrop photos for the menu and loading screen: golden hour in a few towns, no HUD, no hands.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            cq.Hud.Visible = false;
            if (me.ThirdPerson) me.ToggleView();
            _server!.DebugWeather("Clear");
            var cam = new Camera3D { Fov = 55, Far = 3000 };
            me.GetParent().AddChild(cam);
            var n = 0;
            foreach (var t in WorldGen.Towns)
            {
                if (n >= 8) break;
                var ang = 0.6f + n * 1.3f;
                var look = new Vector3(Mathf.Cos(ang), 0, Mathf.Sin(ang));
                var at = new Vector3(t.X, 0, t.Z) - look * t.R * 1.15f;
                var p0 = new Vector3(at.X, w.Height(at.X, at.Z) + 1.2f, at.Z);
                cq.DebugServerTeleport?.Invoke(p0);
                me.Teleport(p0);
                var eye = new Vector3(at.X, w.Height(at.X, at.Z) + 16f, at.Z);
                var aim0 = new Vector3(t.X, w.Height(t.X, t.Z) + 4f, t.Z);
                cam.LookAtFromPosition(eye, aim0);
                cam.Current = true;
                foreach (var hour in new[] { 17.6f, 7.0f })
                {
                    for (var k = 0; k < 40; k++) { cq.OnClock(hour, "Clear"); cq.DebugAtmo.DebugSnap(); await Wait(0.1); }
                    Shot($"fundo_{n}_{(hour > 12 ? "tarde" : "manha")}.png");
                }
                n++;
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "acessorios")
        {
            // Mount a full kit on a rifle (suppressor, 4x, grip, flashlight), look through it, swap the optic, laser on a pistol.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var mk = w.Landmarks.FindIndex(l => l.Text == "MERCADO");
            var (_, spos, sface) = w.Landmarks[mk];
            var flat = new Vector3(sface.X, 0, sface.Z).Normalized();
            var at = spos + flat * 14;
            var p0 = new Vector3(at.X, w.Height(at.X, at.Z) + 1.2f, at.Z);
            cq.DebugServerTeleport?.Invoke(p0);
            me.Teleport(p0);
            me.Rotation = new Vector3(0, Mathf.Atan2(flat.X, flat.Z), 0);
            if (me.ThirdPerson) me.ToggleView();
            foreach (var d in new[] { "rifle_ranger", "ammo_556", "att_suppressor_556", "att_acog", "att_vgrip", "att_flashlight", "att_holo", "att_laser", "att_scope8" })
                if (!await _server!.DebugGive(1, d)) Log("FAIL: could not give " + d);
            await Wait(1.0);
            cq.DebugEquip("rifle_ranger");
            await Wait(1.5);
            foreach (var d in new[] { "att_suppressor_556", "att_acog", "att_vgrip", "att_flashlight" }) { cq.DebugUse(d); await Wait(2.4); }
            await Wait(1.0);
            Log("rifle meta: " + _server!.DebugItemMeta(1, "rifle_ranger") + " view=" + cq.DebugView);
            if (cq.DebugView != "rifle_ranger+sup+acog+vgrip+light") Log("FAIL: view id " + cq.DebugView);
            Shot("acc_quadril.png");
            cq.DebugForceAim = true;
            await Wait(1.5);
            Shot("acc_luneta4x.png");
            Log($"scoped fov={me.Camera.Fov:0.0}");
            if (me.Camera.Fov > 20) Log("FAIL: 4x scope did not zoom");
            cq.DebugForceAim = false;
            // Second optic on the same rail must be refused; swap: take the 4x off, put the holographic on.
            cq.DebugUse("att_scope8");
            await Wait(2.5);
            if (_server.DebugItemMeta(1, "rifle_ranger").Contains("scope8")) Log("FAIL: two optics on one rail");
            cq.DebugDetach("rifle_ranger", "acog");
            await Wait(2.5);
            cq.DebugUse("att_holo");
            await Wait(2.5);
            Log("after swap: " + _server.DebugItemMeta(1, "rifle_ranger") + " acogs=" + _server.DebugItemMeta(1, "att_acog"));
            if (!_server.DebugItemMeta(1, "rifle_ranger").Contains("holo") || _server.DebugItemMeta(1, "att_acog") == "") Log("FAIL: optic swap");
            cq.DebugForceAim = true;
            await Wait(1.5);
            Shot("acc_holografica.png");
            cq.DebugForceAim = false;
            // Night: the flashlight.
            for (var k = 0; k < 20; k++) { cq.OnClock(23f, "Clear"); await Wait(0.05); }
            me.ToggleTorch();
            await Wait(1.0);
            Log("torch on=" + me.TorchOn);
            if (!me.TorchOn) Log("FAIL: flashlight");
            Shot("acc_lanterna.png");
            me.ToggleView();
            await Wait(1.2);
            Shot("acc_3p.png");
            me.ToggleView();
            for (var k = 0; k < 20; k++) { cq.OnClock(12f, "Clear"); await Wait(0.05); }
            // Pistol with laser.
            cq.DebugEquip("pistol_vk9");
            await Wait(1.5);
            cq.DebugUse("att_laser");
            await Wait(3.0);
            Log("pistol view=" + cq.DebugView + " laser=" + me.LaserVisible);
            if (!cq.DebugView.Contains("+laser") || !me.LaserVisible) Log("FAIL: laser");
            Shot("acc_laser.png");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "explosao")
        {
            // Shoot a fuel pump until it blows (chain with its neighbour), a gas bottle behind a house, then a car.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            Log($"server explosives: {_server!.DebugExplosiveCount}");
            Log($"explosives: {w.Explosives.Count} (gas {w.Explosives.Count(e => e.Kind == "gas")}, pumps {w.Explosives.Count(e => e.Kind == "pump")})");
            if (w.Explosives.Count(e => e.Kind == "pump") < 4) Log("FAIL: pumps not registered");
            await _server!.DebugGive(1, "rifle_ranger");
            for (var k = 0; k < 4; k++) await _server.DebugGive(1, "ammo_556");
            await Wait(1.5);
            cq.DebugEquip("rifle_ranger");
            await Wait(1.2);
            cq.DebugReload();
            await Wait(3.0);
            async Task ShootAt(Vector3 target, Vector3 src, string shotName, int maxShots, System.Func<bool> done)
            {
                // Find a spot with a clear line of fire (canopy pillars, walls and fences are in the way src some sides).
                for (var k = 0; k < 24; k++)
                {
                    var ang = k * Mathf.Tau / 24f;
                    var dist = src.DistanceTo(target with { Y = src.Y });
                    var cand = target + new Vector3(Mathf.Sin(ang), 0, Mathf.Cos(ang)) * dist;
                    cand = cand with { Y = w.Height(cand.X, cand.Z) + 0.1f };
                    if (k == 0) cand = src with { Y = w.Height(src.X, src.Z) + 0.1f };
                    if (_server!.DebugClearLine(cand + Vector3.Up * 1.6f, target, 0.7f)) { src = cand; break; }
                }
                _server!.DebugClearZombies(target, 60);
                cq.DebugReload();
                await Wait(3.0);
                var p0 = new Vector3(src.X, w.Height(src.X, src.Z) + 0.1f, src.Z);
                cq.DebugServerTeleport?.Invoke(p0);
                me.Teleport(p0);
                await Wait(1.5);
                var eye = p0 + Vector3.Up * 1.6f;
                var dir = (target - eye).Normalized();
                me.Rotation = new Vector3(0, Mathf.Atan2(-dir.X, -dir.Z), 0);
                me.LookDown(-Mathf.Asin(dir.Y));
                await Wait(0.5);
                Shot(shotName + "_antes.png");
                for (var i = 0; i < maxShots && !done(); i++) { _server!.DebugFire(1, (target - (p0 + Vector3.Up * 1.6f)).Normalized()); await Wait(0.25); }
                await Wait(0.15);
                Shot(shotName + "_boom.png");
                await Wait(1.2);
                Shot(shotName + "_fogo.png");
                await Wait(6.0);
                Shot(shotName + "_depois.png");
            }
            var pumpIdx = w.Explosives.FindIndex(e => e.Kind == "pump");
            var pump = w.Explosives[pumpIdx];
            var pc = pump.T.Origin + Vector3.Up * 1.0f;
            var before = _server.DebugExplosions;
            await ShootAt(pc, pc + new Vector3(12, 0, 4), "exp_bomba", 14, () => _server.DebugExplosiveGone(pumpIdx));
            Log($"pump gone={_server.DebugExplosiveGone(pumpIdx)} explosions={_server.DebugExplosions - before} blastsSeen={cq.DebugBlastsSeen}");
            if (!_server.DebugExplosiveGone(pumpIdx)) Log("FAIL: pump did not explode");
            if (_server.DebugExplosions - before < 2) Log("FAIL: no chain reaction at the pumps");
            // A gas bottle behind a house (pick one away from the station).
            var gasIdx = w.Explosives.FindIndex(e => e.Kind == "gas" && e.T.Origin.DistanceTo(pc) > 300);
            var gas = w.Explosives[gasIdx];
            var gc = gas.T.Origin + Vector3.Up * 0.3f;
            var back = (gas.T.Basis * Vector3.Back) with { Y = 0 };
            await ShootAt(gc, gc + back.Normalized() * 7, "exp_botijao", 10, () => _server.DebugExplosiveGone(gasIdx));
            Log($"gas gone={_server.DebugExplosiveGone(gasIdx)}");
            if (!_server.DebugExplosiveGone(gasIdx)) Log("FAIL: gas bottle did not explode");
            // A car: damage it to the fire stage, then shoot it until it blows.
            var road = w.Landmarks[w.Landmarks.FindIndex(l => l.Text == "MERCADO")];
            var cpos = road.Pos + new Vector3(road.Facing.X, 0, road.Facing.Z).Normalized() * 16;
            cpos = new Vector3(cpos.X, w.Height(cpos.X, cpos.Z) + 0.4f, cpos.Z);
            var carId = _server.DebugSpawnVehicle("Sedan", cpos, 0.3f);
            await Wait(1.0);
            _server.DebugDamageVehicle(carId, 1.35f);
            var cam0 = cpos + new Vector3(10, 0, 4);
            var pc0 = new Vector3(cam0.X, w.Height(cam0.X, cam0.Z) + 0.1f, cam0.Z);
            cq.DebugServerTeleport?.Invoke(pc0);
            me.Teleport(pc0);
            await Wait(1.2);
            var cdir = (cpos + Vector3.Up * 0.6f - (pc0 + Vector3.Up * 1.6f)).Normalized();
            me.Rotation = new Vector3(0, Mathf.Atan2(-cdir.X, -cdir.Z), 0);
            me.LookDown(-Mathf.Asin(cdir.Y));
            await Wait(2.0);
            Shot("exp_carro_fogo_motor.png");
            await ShootAt(cpos + Vector3.Up * 0.7f, cam0, "exp_carro", 30, () => _server.DebugVehicleBurnt(carId));
            Log($"car burnt={_server.DebugVehicleBurnt(carId)}");
            if (!_server.DebugVehicleBurnt(carId)) Log("FAIL: car did not explode");
            me.ToggleView();
            await Wait(1.0);
            Shot("exp_carro_3p.png");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "silenciador")
        {
            // Loud shot, screw the suppressor on (from the inventory), muffled shot, model with the can, unscrew it.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var mk = w.Landmarks.FindIndex(l => l.Text == "MERCADO");
            var (_, spos, sface) = w.Landmarks[mk];
            var flat = new Vector3(sface.X, 0, sface.Z).Normalized();
            var at = spos + flat * 18;
            var p0 = new Vector3(at.X, w.Height(at.X, at.Z) + 1.2f, at.Z);
            cq.DebugServerTeleport?.Invoke(p0);
            me.Teleport(p0);
            me.Rotation = new Vector3(0, Mathf.Atan2(flat.X, flat.Z), 0);
            if (me.ThirdPerson) me.ToggleView();
            // The starter kit already has the pistol; a second one would fill the holster and block swapping to the rifle.
            var gave = (_server!.DebugItemMeta(1, "pistol_vk9") != "" || await _server.DebugGive(1, "pistol_vk9")) & await _server.DebugGive(1, "att_suppressor") & await _server.DebugGive(1, "rifle_ranger") & await _server.DebugGive(1, "ammo_556");
            Log("gave pistol+suppressor+rifle: " + gave);
            if (!gave) Log("FAIL: could not give test items");
            await Wait(1.0);
            if (!cq.DebugWeapon.StartsWith("pistol")) cq.DebugEquip("pistol_vk9");
            await Wait(1.5);
            Log("holding: " + cq.DebugWeapon);
            void FireOnce() => _server!.DebugFire(1, -me.GlobalBasis.Z);
            FireOnce();
            await Wait(1.2);
            var loud = _server.DebugLastShotKind;
            Log($"loud shot kind={loud}");
            if (loud < 20 || loud >= 40) Log("FAIL: unsuppressed shot not loud kind");
            Shot("sil_pistola_sem.png");
            cq.DebugUse("att_suppressor");
            await Wait(3.0);
            Log("pistol metadata: " + _server.DebugItemMeta(1, "pistol_vk9") + " · inventory: " + cq.DebugInventoryList());
            if (!_server.DebugItemMeta(1, "pistol_vk9").Contains("suppressor")) Log("FAIL: suppressor not attached");
            await Wait(2.0);
            FireOnce();
            await Wait(1.2);
            var quiet = _server.DebugLastShotKind;
            Log($"suppressed shot kind={quiet} weapon={cq.DebugWeapon} view={me.DebugWeaponId}");
            if (quiet < 40) Log("FAIL: suppressed shot not muffled kind");
            if (!me.DebugWeaponId.EndsWith(WeaponModels.SuppressedSuffix)) Log("FAIL: first-person model without suppressor");
            Shot("sil_pistola_com.png");
            me.ToggleView();
            await Wait(1.5);
            Shot("sil_pistola_3p.png");
            me.ToggleView();
            // Unscrew it, then screw it on the rifle.
            cq.DebugUnscrew("pistol_vk9");
            await Wait(3.0);
            Log("after detach: pistol=" + _server.DebugItemMeta(1, "pistol_vk9") + " suppressors=" + _server.DebugItemMeta(1, "att_suppressor"));
            if (_server.DebugItemMeta(1, "pistol_vk9").Contains("suppressor") || _server.DebugItemMeta(1, "att_suppressor") == "") Log("FAIL: detach did not return the suppressor");
            cq.DebugEquip("rifle_ranger");
            await Wait(1.5);
            Log("holding: " + cq.DebugWeapon);
            // The 9 mm can does not fit a 5.56 rifle: it needs its own suppressor.
            await _server.DebugGive(1, "att_suppressor_556");
            await Wait(1.0);
            cq.DebugUse("att_suppressor_556");
            await Wait(4.0);
            cq.DebugReload();
            await Wait(3.5);
            FireOnce();
            await Wait(1.0);
            Log($"rifle suppressed kind={_server.DebugLastShotKind} view={me.DebugWeaponId}");
            if (_server.DebugLastShotKind < 40) Log("FAIL: rifle not suppressed");
            Shot("sil_fuzil_com.png");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "sons")
        {
            // Recorded sounds installed, footstep surface on grass / road / shop floor, day and night ambience.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var atmo = cq.DebugAtmo;
            var fails = 0;
            foreach (var n in new[] { "step_dirt", "step_stone", "step_concrete", "door_open", "door_close", "impact_meat", "impact_stone", "impact_wood",
                         "impact_metal", "reload_pistol", "reload_rifle", "reload_smg", "reload_shotgun", "reload_bolt", "ambient_birds", "ambient_crickets", "ambient_wind" })
                if (!Sfx.HasRecording(n)) { Log("FAIL: missing recording " + n); fails++; }
            async Task<string> StepAt(Vector3 at)
            {
                var p = new Vector3(at.X, w.Height(at.X, at.Z) + 0.6f, at.Z);
                cq.DebugServerTeleport?.Invoke(p);
                me.Teleport(p);
                await Wait(1.5);
                return me.DebugStepSound;
            }
            var mk = w.Landmarks.FindIndex(l => l.Text == "MERCADO");
            var (_, spos, sface) = w.Landmarks[mk];
            var flat = new Vector3(sface.X, 0, sface.Z).Normalized();
            var road = w.Roads.Where(r => r.Width > 6).OrderByDescending(r => r.A.DistanceTo(r.B)).First();
            var mid = road.A.Lerp(road.B, 0.5f);
            var sideways = new Vector2(road.B.Y - road.A.Y, road.A.X - road.B.X).Normalized();
            var onRoad = await StepAt(new Vector3(mid.X, 0, mid.Y));
            var field = mid + sideways * 40;
            var onGrass = await StepAt(new Vector3(field.X, 0, field.Y));
            var inShop = await StepAt(spos - flat * 2.5f);
            Log($"steps: road={onRoad} grass={onGrass} shop={inShop}");
            if (onRoad != "step_stone") { Log("FAIL: road step"); fails++; }
            if (onGrass != "step_dirt") { Log("FAIL: grass step"); fails++; }
            if (inShop != "step_concrete") { Log("FAIL: shop floor step"); fails++; }
            await StepAt(new Vector3(field.X, 0, field.Y));
            _server!.DebugSetHour(11);
            await Wait(4);
            Log("day ambience: " + atmo.DebugAmbient);
            if (!atmo.DebugAmbient.Contains("crickets=off") || atmo.DebugAmbient.Contains("birds=off")) { Log("FAIL: day ambience"); fails++; }
            _server!.DebugSetHour(23);
            await Wait(4);
            Log("night ambience: " + atmo.DebugAmbient);
            if (!atmo.DebugAmbient.Contains("birds=off") || atmo.DebugAmbient.Contains("crickets=off")) { Log("FAIL: night ambience"); fails++; }
            _server!.DebugSetHour(11);
            Log(fails == 0 ? "sounds ok" : $"FAIL: {fails}");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "noite")
        {
            // The same places by day, at dusk and at night (moon, stars, lamps, torch), in clear weather.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            _server!.DebugInvincible(1, true);
            _server.DebugWeather("Clear");
            if (me.ThirdPerson) me.ToggleView();
            var lamp = cq.DebugAtmo.DebugLitLamp(w.Landmarks.Find(l => l.Text == "MERCADO").Item2);
            var wood = new Vector3(600, 0, 600);
            var places = new (string Tag, Vector3 At, float Yaw, float Pitch)[]
            {
                ("rua", lamp + new Vector3(1.5f, 0, 13), 0.1f, 0f), ("rua2", lamp + new Vector3(-13, 0, 1.5f), -1.45f, 0f), ("mata", wood, 0.6f, 0.05f), ("ceu", wood + new Vector3(30, 0, 0), -0.3f, 0.65f),
            };
            me.LookDown(0);
            foreach (var hour in new[] { 10f, 18.1f, 23f })
            {
                _server.DebugSetHour(hour);
                foreach (var (tag, at, yaw, pitch) in places)
                {
                    var p = new Vector3(at.X, w.Height(at.X, at.Z) + 0.3f, at.Z);
                    cq.DebugServerTeleport?.Invoke(p);
                    me.Teleport(p);
                    me.Rotation = new Vector3(0, yaw, 0);
                    me.LookDown(-pitch);
                    await Wait(2.2);
                    cq.DebugAtmo.DebugSnap();
                    await Wait(0.6);
                    Shot($"noite_{hour:0}_{tag}.png");
                    Log($"noite {hour:0} {tag}: {Engine.GetFramesPerSecond()} fps");
                    if (hour == 23f && tag is "rua2" or "mata")
                    {
                        me.ToggleTorch();
                        await Wait(0.6);
                        Shot($"noite_{hour:0}_{tag}_lanterna.png");
                        me.ToggleTorch();
                    }
                }
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "clima")
        {
            // Weather spells, lightning + thunder, rain muffled under a roof, recorded gunshots near and far.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var atmo = cq.DebugAtmo;
            void Put(Vector3 at, float yaw)
            {
                var p = new Vector3(at.X, w.Height(at.X, at.Z) + 1.2f, at.Z);
                cq.DebugServerTeleport?.Invoke(p);
                me.Teleport(p);
                me.Rotation = new Vector3(0, yaw, 0);
            }
            if (me.ThirdPerson) me.ToggleView();
            var mk = w.Landmarks.FindIndex(l => l.Text == "MERCADO");
            var (_, spos, sface) = w.Landmarks[mk];
            var flat = new Vector3(sface.X, 0, sface.Z).Normalized();
            var yaw = Mathf.Atan2(flat.X, flat.Z);
            Put(spos + flat * 18, yaw);
            me.LookDown(-0.1f);
            foreach (var mode in new[] { "Rain", "Fog", "Storm" })
            {
                _server!.DebugWeather(mode);
                await Wait(2.5);
                atmo.DebugSnap();
                await Wait(1.5);
                Log($"weather {mode}: client={atmo.Weather} {atmo.DebugState()}");
                Shot($"clima_{mode.ToLowerInvariant()}.png");
            }
            var before = atmo.Strikes;
            atmo.Strike();
            await Wait(0.06);
            Shot("clima_relampago.png");
            await Wait(1.0);
            Log($"lightning strikes {before} -> {atmo.Strikes}");
            if (atmo.Strikes <= before) Log("FAIL: no lightning");
            Log("outside: " + atmo.DebugState());
            if (atmo.Sheltered) Log("FAIL: sheltered in the open street");
            Put(spos - flat * 2.5f, yaw);
            me.LookDown(0.05f);
            await Wait(2.5);
            Log("inside MERCADO: " + atmo.DebugState());
            Shot("clima_dentro.png");
            if (!atmo.Sheltered) Log("FAIL: roof not detected inside the shop");
            var fq = WorldGen.FavelaSpec;
            cq.DebugTeleport(new Vector3(fq.X - 24, 0, fq.Z + 30), 0f);
            me.LookDown(0f);
            await Wait(3.5);
            Log("inside favela: " + atmo.DebugState());
            Shot("clima_favela_dentro.png");
            Put(spos + flat * 18, yaw);
            await Wait(1.0);
            for (var i = 0; i < ItemRules.GunSounds.Length; i++)
            {
                var name = ItemRules.GunSounds[i];
                var ok = Sfx.GunLoaded(name);
                Log($"gun {name}: recorded={ok}");
                if (!ok) Log("FAIL: missing gun recording " + name);
                var near = me.GlobalPosition + flat * 8 + Vector3.Up;
                cq.OnEffect(20 + i, near, near + flat * 40);
                await Wait(0.5);
                var far = me.GlobalPosition + flat * 300 + Vector3.Up * 2;
                cq.OnEffect(20 + i, far, far + flat * 40);
                await Wait(0.3);
            }
            Log($"distant recordings: pistol={Sfx.GunLoaded("distant_pistol")} rifle={Sfx.GunLoaded("distant_rifle")}");
            await Wait(1.5);
            _server!.DebugWeather(null);
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "safezone")
        {
            // Safe zone with licensed merchants, the black market in the industrial district, backpack capacity, noclip ghost.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            void Put(Vector3 at, float yaw)
            {
                var p = new Vector3(at.X, w.Height(at.X, at.Z) + 1.2f, at.Z);
                cq.DebugServerTeleport?.Invoke(p);
                me.Teleport(p);
                me.Rotation = new Vector3(0, yaw, 0);
            }
            string TraderSummary()
            {
                try
                {
                    using var d = System.Text.Json.JsonDocument.Parse(cq.DebugTraderJson);
                    var r = d.RootElement;
                    var buy = r.GetProperty("buy");
                    var names = string.Join(", ", buy.EnumerateArray().Take(4).Select(b => $"{b.GetProperty("name")} {b.GetProperty("price")}"));
                    return $"{r.GetProperty("title")} market={r.GetProperty("market")} wallet={r.GetProperty("wallet")} buy={buy.GetArrayLength()} sell={r.GetProperty("sell").GetArrayLength()} [{names}]";
                }
                catch (System.Exception e) { return "bad json: " + e.Message; }
            }
            if (me.ThirdPerson) me.ToggleView();
            var zs = WorldGen.SafeZoneSpec;
            var zc = new Vector3(zs.X, 0, zs.Z);
            Put(zc + new Vector3(0, 0, zs.R + 12), 0);
            me.LookDown(-0.05f);
            await Wait(3.0);
            Shot("sz_a_portao.png");
            Put(zc + new Vector3(2, 0, 6), Mathf.Pi / 2 - 0.2f);
            await Wait(2.0);
            Shot("sz_b_bancas.png");
            Put(zc + new Vector3(-2, 0, -2), -Mathf.Pi / 2 - 0.5f);
            await Wait(2.0);
            Shot("sz_c_barracas.png");
            Put(zc + new Vector3(6, 0, 30), -Mathf.Pi / 2 - 0.2f);
            await Wait(2.0);
            Shot("sz_d_hospital.png");
            var legal = w.Traders.Where(t => t.Market == "legal").ToList();
            Log($"traders: legal={legal.Count} black={w.Traders.Count(t => t.Market == "black")}");
            for (var i = 0; i < legal.Count; i++)
            {
                var t = legal[i];
                Put(new Vector3(zc.X - 9.5f, 0, t.Pos.Z), Mathf.Pi / 2);
                me.LookDown(0.05f);
                await Wait(2.0);
                Shot($"sz_e_banca{i}.png");
                cq.DebugTraderRequest();
                await Wait(2.0);
                Shot($"sz_f_banca{i}_ui.png");
                Log($"stall {i}: open={cq.TraderOpen} {TraderSummary()}");
                if (t.Categories.Contains("Clothing"))
                {
                    Log("capacity before: " + await _server!.DebugCapacity(1));
                    cq.DebugTraderBuy("bag_waist");
                    await Wait(2.5);
                    Log($"after buy: {TraderSummary()} inv={cq.DebugInventoryList()}");
                    cq.DebugCloseTrader();
                    await Wait(0.3);
                    cq.DebugWear("bag_waist", true);
                    await Wait(2.0);
                    Log("capacity with pochete: " + await _server.DebugCapacity(1));
                    cq.DebugWear("bag_waist", false);
                    await Wait(2.0);
                    Log("capacity without: " + await _server.DebugCapacity(1));
                }
                cq.DebugCloseTrader();
                await Wait(0.3);
            }
            // Black market, now in the industrial district.
            var bm = w.Traders.Find(t => t.Market == "black");
            Log($"black market at ({bm.Pos.X:0},{bm.Pos.Z:0}) region={w.RegionAt(bm.Pos)?.Name} safe={w.InSafeZone(bm.Pos)}");
            Log($"map open before black market: {cq.MapScreen.IsOpen} trader open: {cq.TraderOpen}");
            if (cq.MapScreen.IsOpen) cq.MapScreen.Close();
            Put(bm.Pos + new Vector3(0, 0, 9), 0);
            await Wait(3.0);
            me.Rotation = new Vector3(0, 0, 0);
            await Wait(0.3);
            Shot("sz_g_mercado_negro.png");
            Put(bm.Pos + new Vector3(0, 0, 2.6f), 0);
            await Wait(1.0);
            cq.DebugTraderRequest();
            await Wait(2.0);
            Shot("sz_h_mercado_negro_ui.png");
            Log($"black market: open={cq.TraderOpen} {TraderSummary()}");
            cq.DebugCloseTrader();
            // Noclip: the admin turns into a ghost (see-through) and others stop seeing them.
            _server!.DebugSetRole(1, "Owner");
            Put(zc + new Vector3(0, 0, 10), 0);
            await Wait(1.0);
            me.ToggleView();
            cq.DebugChat("/nc");
            await Wait(1.0);
            Log($"map open before ghost shot: {cq.MapScreen.IsOpen}");
            if (cq.MapScreen.IsOpen) cq.MapScreen.Close();
            await Wait(0.5);
            Shot("sz_i_noclip_fantasma.png");
            Log("noclip: " + _server.DebugAdminState(1) + " hud=" + cq.DebugHudText());
            cq.DebugChat("/nc");
            await Wait(0.8);
            Shot("sz_j_noclip_off.png");
            Log("DONE");
            Quit();
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "novidades")
        {
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            void Put(Vector3 at, float yaw)
            {
                var p = new Vector3(at.X, w.Height(at.X, at.Z) + 1.2f, at.Z);
                cq.DebugServerTeleport?.Invoke(p);
                me.Teleport(p);
                me.Rotation = new Vector3(0, yaw, 0);
            }
            if (me.ThirdPerson) me.ToggleView();
            var only = OS.GetEnvironment("ASH_SKIP");
            // 1. Themed shops: outside and just inside the door.
            if (!only.Contains("lojas"))
                foreach (var shopName in new[] { "BARBEARIA", "FARMÁCIA", "MERCADO", "DELEGACIA DE POLÍCIA", "BAR", "PADARIA", "AÇOUGUE", "OFICINA", "HOSPITAL", "MERCEARIA" })
                {
                    var hit = w.Landmarks.FindIndex(l => l.Text == shopName);
                    if (hit < 0) { Log($"shop {shopName}: not found"); continue; }
                    var (_, pos, facing) = w.Landmarks[hit];
                    var flat = new Vector3(facing.X, 0, facing.Z).Normalized();
                    var yaw = Mathf.Atan2(flat.X, flat.Z);
                    var tag = shopName.Split(' ')[0].ToLowerInvariant();
                    Put(pos + flat * 16, yaw);
                    me.LookDown(-0.08f);
                    await Wait(3.0);
                    Shot($"nv_loja_{tag}_fora.png");
                    Put(pos - flat * 1.2f, yaw);
                    me.LookDown(0.12f);
                    await Wait(2.0);
                    Shot($"nv_loja_{tag}_dentro.png");
                }
            // 2. Ground items from the starter kit and the worn backpack, in third person.
            var start = me.GlobalPosition;
            Put(new Vector3(start.X + 3, 0, start.Z + 3), 0);
            await Wait(2.0);
            Log("inventory: " + cq.DebugInventoryList());
            foreach (var d in new[] { "ammo_9mm", "food_beans", "drink_water" }) { cq.DebugDrop(d); await Wait(0.4); }
            await Wait(1.0);
            me.LookDown(0.75f);
            await Wait(0.8);
            Shot("nv_itens_chao.png");
            Log("nearby: " + cq.DebugNearby());
            for (var i = 0; i < 3; i++) { cq.DebugPickUpNearest(false); await Wait(0.6); }
            Log("after pickup: " + cq.DebugInventoryList());
            // Loot in a house: whatever lies nearest.
            if (cq.DebugGoToLoot())
            {
                await Wait(2.0);
                me.LookDown(0.55f);
                await Wait(0.6);
                Shot("nv_loot_casa.png");
            }
            // 3. Eating and drinking: mid-animation shots in first person.
            Put(new Vector3(start.X + 3, 0, start.Z + 3), 0);
            await Wait(1.5);
            me.LookDown(0);
            Log("use water: " + cq.DebugUse("drink_water"));
            await Wait(0.9);
            Shot("nv_beber_a.png");
            await Wait(0.8);
            Shot("nv_beber_b.png");
            await Wait(2.5);
            Log("use beans: " + cq.DebugUse("food_beans"));
            me.ToggleView();
            await Wait(1.4);
            Shot("nv_comer_3p.png");
            await Wait(3.0);
            Log("after eating: " + cq.DebugInventoryList());
            // 4. Knife swings in third and first person.
            Log("knife: " + cq.DebugEquip("melee_knife"));
            await Wait(1.5);
            me.Swing();
            await Wait(0.05);
            await Wait(0.17);
            Shot("nv_faca_3p_a.png");
            await Wait(0.15);
            Shot("nv_faca_3p_b.png");
            me.ToggleView();
            await Wait(1.2);
            me.Swing();
            await Wait(0.05);
            await Wait(0.12);
            Shot("nv_faca_fp_a.png");
            await Wait(0.15);
            Shot("nv_faca_fp_b.png");
            // 5. Backpack on the back: wear one from a loot spot if the server can find it.
            var bag = await _server!.DebugFindLoot("mil_backpack", 6000);
            if (bag is { } b)
            {
                cq.DebugGoToLoot(b.Pos);
                await Wait(2.0);
                me.LookDown(0.6f);
                await Wait(0.5);
                Shot("nv_mochila_chao.png");
                for (var i = 0; i < 4; i++) { cq.DebugPickUpNearest(false); await Wait(0.7); }
                cq.DebugWear("mil_backpack", true);
                await Wait(1.5);
                Log("worn: " + _server.DebugWorn(1));
                me.ToggleView();
                me.Rotation = new Vector3(0, me.Rotation.Y + Mathf.Pi, 0);
                me.DebugCameraYaw(Mathf.Pi);
                me.LookDown(0.1f);
                await Wait(1.2);
                Shot("nv_mochila_costas.png");
                me.DebugCameraYaw(0);
                me.ToggleView();
            }
            else Log("no backpack loot found");
            // 6. Town edge and the forest.
            var town = w.Landmarks.Find(l => l.Text == "MERCADO");
            Put(town.Pos + new Vector3(90, 0, 70), Mathf.Atan2(90, 70));
            me.LookDown(-0.02f);
            await Wait(3.0);
            Shot("nv_borda_cidade.png");
            Log("perf city edge: " + cq.DebugSummary());
            Put(new Vector3(-1200, 0, -1500), 0.7f);
            me.LookDown(-0.05f);
            await Wait(4.0);
            Shot("nv_floresta.png");
            Log("perf forest: " + cq.DebugSummary());
            // 7. Chat: a normal player is refused, the owner can announce, fly and teleport.
            cq.DebugChat("/nc");
            await Wait(0.6);
            Log("as player: " + _server.DebugAdminState(1) + " " + cq.DebugHudText());
            _server.DebugSetRole(1, "Owner");
            cq.DebugChat("/aviso Servidor reinicia em 10 minutos, guardem o loot!");
            await Wait(0.8);
            Shot("nv_aviso.png");
            cq.DebugChat("nc");
            await Wait(0.8);
            Log("noclip on: " + _server.DebugAdminState(1) + " local=" + me.Noclip);
            var before = me.GlobalPosition;
            Input.ActionPress("move_forward");
            Input.ActionPress("sprint");
            await Wait(1.5);
            Input.ActionRelease("move_forward");
            Input.ActionRelease("sprint");
            Log($"flew {before.DistanceTo(me.GlobalPosition):0.0} m in 1.5 s, server {_server.DebugAdminState(1)}");
            cq.MapScreen.DebugRightClick(new Vector2(300, -200), false);
            cq.DebugChat("tp");
            await Wait(1.5);
            Log($"tp to marker: me=({me.GlobalPosition.X:0},{me.GlobalPosition.Z:0}) server {_server.DebugAdminState(1)}");
            cq.DebugChat("/nc");
            await Wait(0.8);
            Log("noclip off: " + _server.DebugAdminState(1) + " local=" + me.Noclip);
            Log("chat: " + cq.DebugHudText());
            Shot("nv_chat.png");
            Log("DONE");
            Quit();
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "map")
        {
            // Map style, waypoints (temporary, pinned, deleted, persisted) and the light beams in the world.
            var cq = _client!;
            var map = cq.MapScreen;
            if (cq.Me!.ThirdPerson) cq.Me.ToggleView();
            foreach (var old in map.Pinned.ToArray()) { map.DebugRightClick(old, false); map.DebugMenu(2); }
            for (var i = 0; i < 60 && !map.Ready; i++) await Wait(0.25);
            Input.ParseInputEvent(new InputEventAction { Action = "map", Pressed = true });
            await Wait(0.5);
            map.DebugView(1);
            await Wait(0.4);
            Shot("mp_a_inteiro.png");
            var me = cq.Me.GlobalPosition;
            map.DebugView(5);
            await Wait(0.3);
            var temp = new Vector2(me.X + 60, me.Z - 90);
            var pinAt = new Vector2(me.X - 120, me.Z - 60);
            map.DebugRightClick(pinAt, false);
            map.DebugRightClick(pinAt, true);
            var del = new Vector2(me.X + 140, me.Z + 40);
            map.DebugRightClick(del, false);
            map.DebugRightClick(del, true);
            map.DebugRightClick(temp, false);
            Log($"map markers: temp={map.Marker} pinned={map.Pinned.Count}");
            await Wait(0.4);
            Shot("mp_b_zoom_marcadores.png");
            map.DebugRightClick(del, false);
            var menuOpen = map.DebugMenu(2);
            var saved = new ConfigFile();
            saved.Load("user://map_markers.cfg");
            var savedCount = ((Godot.Collections.Array)saved.GetValue("markers", "pinned", new Godot.Collections.Array())).Count;
            Log($"map delete: menuOpen={menuOpen} pinned={map.Pinned.Count} saved={savedCount}");
            if (map.Pinned.Count != 1 || savedCount != 1 || map.Marker is null) { Log("FAIL markers"); }
            map.DebugView(2.2f);
            await Wait(0.3);
            Shot("mp_c_cidade.png");
            Input.ParseInputEvent(new InputEventAction { Action = "map", Pressed = true });
            await Wait(0.6);
            // Face the pinned waypoint, then the temporary one, from where we stand.
            foreach (var (name, wp) in new[] { ("mp_d_feixe_fixo.png", pinAt), ("mp_e_feixe_temp.png", temp) })
            {
                var d = wp - new Vector2(me.X, me.Z);
                cq.DebugTeleport(new Vector3(me.X, 0, me.Z), Mathf.Atan2(-d.X, -d.Y));
                await Wait(1.5);
                cq.Me.LookDown(0.05f);
                await Wait(0.5);
                Shot(name);
            }
            cq.DebugTeleport(new Vector3(me.X + 500, 0, me.Z + 500), Mathf.Atan2(500, 500) + Mathf.Pi);
            await Wait(2.0);
            cq.Me.LookDown(0.02f);
            await Wait(0.5);
            Shot("mp_f_feixe_longe.png");
            Log("DONE");
            Quit();
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "febre")
        {
            // Fever: the character coughs (heard, the view jerks), the HUD shows it, dipyrone cures it.
            var cq = _client!;
            var me = cq.Me!;
            cq.DebugTeleport(new Vector3(-300, 0, 900), 0.3f);
            await Wait(3.0);
            _server!.DebugFever(1, 60);
            await Wait(2.5);
            Shot("febre_hud.png");
            Log($"fever={_server.DebugFeverOf(1):0} coughs={_server.DebugCoughs} heard={cq.DebugCoughsHeard}");
            if (_server.DebugCoughs < 1 || cq.DebugCoughsHeard < 1) Log("FAIL: a feverish character does not cough");
            if (!await _server.DebugGive(1, "med_dipirona")) Log("FAIL: no dipyrone item in the catalog");
            await Wait(1.5);
            cq.DebugUse("med_dipirona");
            await Wait(4.0);
            Log($"after dipyrone: fever={_server.DebugFeverOf(1):0} inv={cq.DebugInventoryList()}");
            if (_server.DebugFeverOf(1) > 0) Log("FAIL: dipyrone did not cure the fever");
            Shot("febre_curada.png");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "salto")
        {
            // Third-person jump seen from the side: standing jump and running jump, a few frames through the air.
            var cq = _client!;
            var me = cq.Me!;
            cq.DebugTeleport(new Vector3(-300, 0, 900), 0.3f);
            await Wait(3.0);
            if (!me.ThirdPerson) me.ToggleView();
            me.DebugCameraYaw(Mathf.Pi / 2);
            await Wait(1.0);
            foreach (var run in new[] { false, true })
            {
                if (run) { Input.ActionPress("move_forward"); Input.ActionPress("sprint"); await Wait(1.5); }
                Input.ActionPress("jump");
                await Wait(0.1);
                Input.ActionRelease("jump");
                for (var i = 0; i < 4; i++) { await Wait(0.12); Shot($"salto_{(run ? "correndo" : "parado")}_{i}.png"); }
                if (run) { Input.ActionRelease("move_forward"); Input.ActionRelease("sprint"); }
                await Wait(1.5);
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "rbinfo")
        {
            foreach (var f in new[] { "Male_Adult_01", "Police_Male_02" })
            {
                var sc = GD.Load<PackedScene>($"res://assets/ext/rocketbox/{f}/{f}.fbx").Instantiate<Node3D>();
                AddChild(sc);
                foreach (var n in sc.FindChildren("*", "", true, false))
                {
                    if (n is MeshInstance3D mi)
                    {
                        var mats = string.Join(",", Enumerable.Range(0, mi.Mesh.GetSurfaceCount()).Select(i => mi.Mesh.SurfaceGetMaterial(i)?.ResourceName ?? "-"));
                        Log($"{f} mesh {mi.Name} aabb={mi.GetAabb()} mats={mats} xf={mi.GlobalTransform.Basis.Scale}");
                    }
                    else if (n is Skeleton3D sk)
                    {
                        Log($"{f} skeleton {sk.Name} bones={sk.GetBoneCount()} scale={sk.GlobalTransform.Basis.Scale}");
                        foreach (var bn in new[] { "Bip01", "Bip01 Pelvis", "Bip01 Spine", "Bip01 Head", "Bip01 L UpperArm", "Bip01 L Forearm", "Bip01 L Hand", "Bip01 L Thigh", "Bip01 L Foot" })
                        {
                            var i = sk.FindBone(bn);
                            if (i < 0) { Log($"  missing {bn}"); continue; }
                            Log($"  {bn} parent={sk.GetBoneName(sk.GetBoneParent(i))} global={sk.GlobalTransform * sk.GetBoneGlobalRest(i).Origin}");
                        }
                    }
                    else if (n is AnimationPlayer ap) Log($"{f} anim {string.Join(",", ap.GetAnimationList())}");
                }
                sc.QueueFree();
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "skins")
        {
            // Close-ups of the four zombie kinds and a few survivors, in daylight; logs every material they use.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            await Wait(2.0);
            if (me.ThirdPerson) me.ToggleView();
            var zc = w.SafeZoneCenter + new Vector3(0, 0, 20);
            var pp = zc with { Y = w.Height(zc.X, zc.Z) + 0.1f };
            cq.DebugServerTeleport?.Invoke(pp);
            me.Teleport(pp);
            me.Rotation = Vector3.Zero;
            me.LookDown(0.05f);
            var sets = new (string File, (HumanoidStyle S, string? M)[] Who)[]
            {
                ("skins_zumbis.png", [(HumanoidStyle.Infected, null), (HumanoidStyle.InfectedRunner, null), (HumanoidStyle.InfectedMilitary, null), (HumanoidStyle.InfectedBrute, null)]),
                ("skins_sobreviventes.png", Survivors.All.Take(4).Select(x => (HumanoidStyle.Survivor, (string?)x.Id)).ToArray()),
            };
            foreach (var (file, who) in sets)
            {
                var made = new System.Collections.Generic.List<Node3D>();
                for (var i = 0; i < who.Length; i++)
                {
                    var h = Humanoid.Create(who[i].S, who[i].M);
                    AddChild(h);
                    var at = pp + new Vector3((i - (who.Length - 1) / 2f) * 0.95f, -0.1f, -3.2f);
                    h.GlobalPosition = at with { Y = w.Height(at.X, at.Z) };
                    h.RotationDegrees = new Vector3(0, 180, 0);   // facing the camera
                    made.Add(h);
                    foreach (var n in h.FindChildren("*", "MeshInstance3D", true, false))
                        if (n is MeshInstance3D mi && mi.Mesh is not null)
                            for (var sfc = 0; sfc < mi.Mesh.GetSurfaceCount(); sfc++)
                            {
                                var m = mi.GetActiveMaterial(sfc);
                                var info = m is StandardMaterial3D sm ? $"std alb={sm.AlbedoTexture?.ResourcePath.GetFile()} nrm={sm.NormalEnabled} rough={sm.Roughness:0.00} roughTex={sm.RoughnessTexture is not null} sss={sm.SubsurfScatterEnabled}" : m?.GetType().Name ?? "null";
                                Log($"mat {who[i].S}/{who[i].M} {mi.Name}[{sfc}] '{m?.ResourceName}' {info}");
                            }
                }
                await Wait(2.5);
                for (var i = 0; i < made.Count; i++)
                    if (made[i] is Humanoid hh)
                        Log($"bones {who[i].S}/{who[i].M} base={hh.GlobalPosition.Y:0.00} hips={hh.DebugBone("Hips")?.Y - hh.GlobalPosition.Y:0.00} head={hh.DebugBone("Head")?.Y - hh.GlobalPosition.Y:0.00} foot={hh.DebugBone("LeftFoot")?.Y - hh.GlobalPosition.Y:0.00} hand={hh.DebugBone("LeftHand") - hh.GlobalPosition:0.00}");
                Shot(file);
                foreach (var h in made) h.QueueFree();
            }
            // In motion, seen from the side: zombie walk, run and attack; survivor walk and run.
            var moving = new (HumanoidStyle S, string? M, float Speed, bool Attack)[]
            {
                (HumanoidStyle.Infected, null, 1.1f, false), (HumanoidStyle.InfectedRunner, null, 4.2f, false), (HumanoidStyle.InfectedMilitary, null, 0, true),
                (HumanoidStyle.Survivor, "m_josh", 1.45f, false), (HumanoidStyle.Survivor, "f_kate", 5.2f, false),
            };
            var mv = new System.Collections.Generic.List<Humanoid>();
            for (var i = 0; i < moving.Length; i++)
            {
                var h = Humanoid.Create(moving[i].S, moving[i].M);
                AddChild(h);
                var at = pp + new Vector3((i - 2) * 1.1f, 0, -4.2f);
                h.GlobalPosition = at with { Y = w.Height(at.X, at.Z) };
                h.RotationDegrees = new Vector3(0, 90, 0);
                h.Speed = moving[i].Speed;
                h.Attacking = moving[i].Attack;
                mv.Add(h);
            }
            for (var f = 0; f < 3; f++) { await Wait(f == 0 ? 2.0 : 0.23); Shot($"skins_movimento_{f}.png"); }
            foreach (var h in mv) h.QueueFree();
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "pedidos")
        {
            // Minimap, reload lock and the death screen (only the corpse, no second body standing).
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            _server!.DebugWeather("Clear");
            _server.DebugSetHour(11);
            await Wait(2.0);
            // Minimap in a town and on the road.
            var town = w.Regions.First(r => r.Radius > 150);
            foreach (var (tag, at) in new[] { ("cidade", town.Center + new Vector3(30, 0, 20)), ("estrada", w.Regions.First(r => r.Name.StartsWith("Posto")).Center + new Vector3(25, 0, 0)) })
            {
                cq.DebugTeleport(at, 0.6f);
                await Wait(tag == "cidade" ? 8.0 : 3.0);   // the clean map renders in the background
                Shot($"mini_{tag}.png");
            }
            // Reload: no shots while the magazine is out.
            var range = w.Regions.First(r => r.Name.StartsWith("Fazenda")).Center + new Vector3(40, 0, 40);
            cq.DebugTeleport(range, 0);
            await Wait(1.0);
            await _server.DebugGive(1, "pistol_vk9");
            for (var i = 0; i < 3; i++) await _server.DebugGive(1, "ammo_9mm");
            await Wait(1.0);
            cq.DebugEquip("pistol_vk9");
            await Wait(1.5);
            async Task Pull()
            {
                Input.MouseMode = Input.MouseModeEnum.Captured;
                Input.ParseInputEvent(new InputEventAction { Action = "fire", Pressed = true });
                await Wait(0.08);
                Input.ParseInputEvent(new InputEventAction { Action = "fire", Pressed = false });
                await Wait(0.3);
            }
            var m0 = cq.DebugMagCount;
            Input.MouseMode = Input.MouseModeEnum.Captured;
            await Wait(0.2);
            Log("fire state: " + cq.DebugFireState);
            var s0 = cq.DebugShotsSent;
            for (var i = 0; i < 3; i++) await Pull();
            var m1 = cq.DebugMagCount;
            var s1 = cq.DebugShotsSent;
            cq.DebugReload();
            await Wait(0.1);
            var during = cq.DebugReloading;
            for (var i = 0; i < 3; i++) await Pull();
            var m2 = cq.DebugMagCount;
            var s2 = cq.DebugShotsSent;
            await Wait(3.0);
            var m3 = cq.DebugMagCount;
            Log($"recarga: shots sent {s1 - s0} of 3 before reload (mag {m0}->{m1}); reloading={during}; shots sent during reload {s2 - s1} (mag {m2}); after reload mag {m3}");
            if (s1 - s0 != 3) Log("FAIL: the test could not fire");
            if (!during || s2 != s1) Log("FAIL: fired while reloading");
            // Death: third person, killed; only the corpse may be visible.
            if (!me.ThirdPerson) me.ToggleView();
            await Wait(1.0);
            _server.DebugInvincible(1, false);
            _server.DebugKill(1);
            await Wait(3.5);
            Log($"morte: own body visible={me.BodyNode.Visible}");
            Shot("morte.png");
            Log("DONE");
            Quit();
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "portas")
        {
            // Stand 1 m in front of (and behind) a sample of every kind of door, press E, check that it opens.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            await Wait(2.0);
            var doors = w.Doors;
            var step = Math.Max(1, doors.Count / 140);
            int tried = 0, notNear = 0, notOpened = 0;
            for (var i = 0; i < doors.Count; i += step)
            {
                var def = doors[i];
                var outward = (def.Hinge.Basis.Z with { Y = 0 }).Normalized();
                foreach (var side in new[] { 1f, -1f })
                {
                    var stand = def.Center + outward * side * 1.0f;
                    stand.Y = def.Hinge.Origin.Y + 0.05f;
                    cq.DebugServerTeleport?.Invoke(stand);
                    me.Teleport(stand);
                    me.Rotation = new Vector3(0, Mathf.Atan2(outward.X * side, outward.Z * side), 0);   // facing the door
                    await Wait(0.15);
                    tried++;
                    if (cq.DebugNearDoor != def.Id)
                    {
                        notNear++;
                        if (notNear <= 25) Log($"door {def.Id} w={def.Width:0.00} side={side}: near={cq.DebugNearDoor} prompt='{cq.DebugPrompt}' at {def.Center:0.0} me={me.GlobalPosition:0.0}");
                        continue;
                    }
                    var was = cq.DebugDoorOpen(def.Id);
                    cq.DebugToggleDoor();
                    await Wait(0.35);
                    if (cq.DebugDoorOpen(def.Id) == was) { notOpened++; if (notOpened <= 25) Log($"door {def.Id} side={side}: E did not toggle it"); }
                    else { cq.DebugToggleDoor(); await Wait(0.25); }
                }
            }
            Log($"portas: tried={tried} notNear={notNear} notToggled={notOpened}");
            // Loot behind walls: stand around loot spots that sit in buildings; whenever a wall is between the eye and
            // the item, it must not be offered.
            int probes = 0, blocked = 0, leaks = 0;
            var spots = cq.DebugLootSpots();
            var rngT = new RandomNumberGenerator { Seed = 7 };
            for (var n = 0; n < 60 && spots.Count > 0; n++)
            {
                var (lid, lpos) = spots[rngT.RandiRange(0, spots.Count - 1)];
                for (var a = 0; a < 8; a++)
                {
                    var ang = a * Mathf.Tau / 8;
                    var stand = lpos + new Vector3(Mathf.Cos(ang), 0, Mathf.Sin(ang)) * 1.3f;
                    stand = Ashkarrow.World.FloorSnap.Snap(this, stand, 0.5f, 1.5f);
                    if (Mathf.Abs(stand.Y - lpos.Y) > 0.6f) continue;
                    cq.DebugServerTeleport?.Invoke(stand);
                    me.Teleport(stand);
                    me.Rotation = new Vector3(0, Mathf.Atan2(-(lpos.X - stand.X), -(lpos.Z - stand.Z)), 0);
                    await Wait(0.1);
                    probes++;
                    var clear = Ashkarrow.World.FloorSnap.Clear(this, me.Eye, lpos + Vector3.Up * 0.12f);
                    if (!clear) { blocked++; if (cq.DebugNearContainer == lid) { leaks++; if (leaks <= 10) Log($"LEAK: item {lid} offered through a wall at {lpos:0.0}"); } }
                }
            }
            Log($"parede: probes={probes} blockedByWall={blocked} offeredThroughWall={leaks}");
            Log("DONE");
            Quit();
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "modelos")
        {
            // Every survivor model side by side, bare and dressed like a trader.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            await Wait(2.0);
            if (me.ThirdPerson) me.ToggleView();
            var zc = w.SafeZoneCenter + new Vector3(0, 0, 20);
            var pp = zc with { Y = w.Height(zc.X, zc.Z) + 0.1f };
            cq.DebugServerTeleport?.Invoke(pp);
            me.Teleport(pp);
            me.Rotation = Vector3.Zero;   // looking -Z
            var ids = Survivors.All.Select(x => x.Id).ToArray();
            for (var dressed = 0; dressed < 2; dressed++)
            {
                var made = new System.Collections.Generic.List<Node3D>();
                for (var i = 0; i < ids.Length; i++)
                {
                    var h = Humanoid.Create(HumanoidStyle.Survivor, ids[i]);
                    AddChild(h);
                    var at = pp + new Vector3((i - (ids.Length - 1) / 2f) * 1.1f, -0.1f, -6.5f);
                    h.GlobalPosition = at with { Y = w.Height(at.X, at.Z) };
                    if (dressed == 1) h.SetOutfit("cloth_flannel,cloth_jeans,cloth_cap");
                    made.Add(h);
                    Log($"model {ids[i]}: meshes={h.FindChildren("*", "MeshInstance3D", true, false).Count} head={h.HeadRestHeight:0.00} eye={h.EyeHeight():0.00}");
                    if (h.EyeHeight() is < 1.45f or > 1.8f) Log($"FAIL: {ids[i]} is out of scale (eye {h.EyeHeight():0.00} m)");
                }
                await Wait(2.5);
                Shot(dressed == 0 ? "modelos_nus.png" : "modelos_roupa.png");
                foreach (var h in made) h.QueueFree();
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "raid")
        {
            // C4 raid: planting animation, armed charges, hits that add up per wall section, the breach, the door blown,
            // the C4-proof vault, a safe cracked, /base reparar, and a gallery of all twelve bases.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var sv = _server!;
            await Wait(3.0);
            sv.DebugSetRole(1, "Owner");
            sv.DebugInvincible(1, true);
            sv.DebugClearStructures();
            var gid = sv.DebugReassignId(1);
            sv.C4Fuse = 90;   // long enough to plant four in a row; each test blast is set off on cue
            if (me.ThirdPerson) me.ToggleView();
            var roads = w.Roads.Where(r => r.Width > 6 && r.A.DistanceTo(r.B) > 90 && !w.InSafeZone(new Vector3(r.A.X, 0, r.A.Y)) && !w.InSafeZone(new Vector3(r.B.X, 0, r.B.Y)))
                .OrderByDescending(r => r.A.DistanceTo(r.B)).ToList();
            Log($"roads={roads.Count}");
            var road = roads[0];
            var along2 = (road.B - road.A).Normalized();
            var along = new Vector3(along2.X, 0, along2.Y);
            var side = along.Cross(Vector3.Up).Normalized();
            var yawSide = Mathf.Atan2(side.X, side.Z);
            Vector3 RoadAt(float t) { var a = road.A.Lerp(road.B, t); return new Vector3(a.X, 0, a.Y); }
            async Task<int> PlaceAt(Vector3 at, string prefab)
            {
                var before = sv.DebugLastBaseId;
                cq.DebugTeleport(at, yawSide + Mathf.Pi);
                await Wait(1.2);
                sv.DebugPlaceBase(1, prefab, gid);
                await Wait(1.5);
                return sv.DebugLastBaseId == before ? -1 : sv.DebugLastBaseId;
            }
            for (var i = 0; i < 14; i++) await sv.DebugGive(1, "exp_c4");
            await Wait(1.0);
            // Where to stand to plant on a wall section: 0.85 m out from it, facing it.
            (Vector3 Stand, float Yaw, Vector3 Center, Vector3 Out) SpotFor(int baseId, BasePrefabs.Cell c)
            {
                var (spec, pos, yaw) = sv.DebugBaseInfo(baseId)!.Value;
                var center = BasePrefabs.CellCenter(spec, pos, yaw, c);
                var outward = (BasePrefabs.Frame(pos, yaw).Basis * BasePrefabs.FaceFrame(spec, c.Face).Out) with { Y = 0 };
                outward = outward.Normalized();
                return (center + outward * 0.85f, Mathf.Atan2(outward.X, outward.Z), center, outward);
            }
            async Task<bool> Plant((Vector3 Stand, float Yaw, Vector3 Center, Vector3 Out) s, string? shotMid = null, float look = 0.1f)
            {
                var n = sv.DebugChargeCount;
                cq.DebugTeleport(s.Stand, s.Yaw);
                me.LookDown(look);
                await Wait(0.8);
                cq.DebugUse("exp_c4");
                await Wait(2.6);
                if (shotMid is not null) Shot(shotMid);
                await Wait(3.4);
                Log($"planted: charges {n}->{sv.DebugChargeCount} target {sv.DebugLastChargeTarget} hud={cq.DebugHudText()}");
                return sv.DebugChargeCount > n;
            }
            async Task Detonate(Vector3 watchFrom, Vector3 at, string? shotBoom = null, string? shotAfter = null)
            {
                var look = at - watchFrom;
                cq.DebugTeleport(watchFrom, Mathf.Atan2(-look.X, -look.Z));
                me.LookDown(0.05f);
                await Wait(0.5);
                var blasts = cq.DebugBlastsSeen;
                sv.DebugDetonateAll();
                for (var t = 0; t < 400 && sv.DebugChargeCount > 0; t++)
                {
                    await Wait(0.05);
                    if (shotBoom is not null && cq.DebugBlastsSeen > blasts) { await Wait(0.12); Shot(shotBoom); shotBoom = null; }
                }
                await Wait(0.35);
                if (shotAfter is not null) Shot(shotAfter);
                await Wait(1.5);
            }

            // 1) The wood cabin (4 charges per section): three leave hits, the fourth opens a hole.
            var cabin = await PlaceAt(RoadAt(0.3f), "pequena_2");
            Log($"cabin id={cabin}");
            if (cabin < 0) { Log("FAIL: cabin not placed"); Log("DONE"); return; }
            var (cabSpec, _, _) = sv.DebugBaseInfo(cabin)!.Value;
            var cells = BasePrefabs.Cells(cabSpec, 0);
            var doorIdx = cells.FindIndex(c => c.Type == BasePrefabs.CellType.Door);
            var wallCell = cells.Where(c => c.Type == BasePrefabs.CellType.Solid).OrderBy(c => System.Math.Abs(c.Index - doorIdx)).First();
            var spot = SpotFor(cabin, wallCell);
            Log($"cabin cells face0={string.Join(" ", cells.Select(c => $"{c.Key}:{c.Type}"))} target={wallCell.Key} C4={cabSpec.C4}");
            var lineFrom = spot.Center + spot.Out * 1.6f - Vector3.Up * 0.3f;
            var lineTo = spot.Center - spot.Out * 1.6f - Vector3.Up * 0.3f;
            Log($"wall blocks before: {!sv.DebugClearLine(lineFrom, lineTo, 0.1f)}");
            var watch = spot.Center + spot.Out * 11f + side * 3f;
            for (var k = 0; k < 3; k++)
            {
                if (k == 1 && !me.ThirdPerson) me.ToggleView();
                var sk = spot;
                sk.Stand += Vector3.Up.Cross(spot.Out).Normalized() * (k - 1) * 0.3f;   // side by side on the section
                if (!await Plant(sk, k == 0 ? "raid_instalando_1p.png" : k == 1 ? "raid_instalando_3p.png" : null)) Log($"FAIL: charge {k + 1} not planted");
                if (k == 1 && me.ThirdPerson) me.ToggleView();
            }
            Log($"client charge views={cq.DebugChargeViews}");
            if (cq.DebugChargeViews != 3) Log("FAIL: the client does not show the armed charges");
            // Close-up of the armed charges, countdown on.
            cq.DebugTeleport(spot.Center + spot.Out * 1.25f, spot.Yaw);
            me.LookDown(0.35f);
            await Wait(1.0);
            Log("near charge hud: " + cq.DebugHudText());
            Shot("raid_c4_armada.png");
            await Detonate(watch, spot.Center, "raid_explosao.png");
            var dmg = sv.DebugBaseDamage(cabin);
            Log("after 3: " + dmg);
            if (!dmg.Contains($"{wallCell.Key}=3") || !dmg.Contains("breaches=[]")) Log("FAIL: three charges did not leave three hits and no hole");
            if (!await Plant(spot)) Log("FAIL: charge 4 not planted");
            await Detonate(watch, spot.Center, null, "raid_desmoronando.png");
            dmg = sv.DebugBaseDamage(cabin);
            Log("after 4: " + dmg + $" breach anims={cq.DebugBreachAnims}");
            if (!dmg.Contains(wallCell.Key + "]") && !dmg.Contains(wallCell.Key + ",")) Log("FAIL: the fourth charge did not open the wall");
            if (cq.DebugBreachAnims < 1) Log("FAIL: no breach animation on the client");
            await Wait(1.5);
            var through = sv.DebugClearLine(lineFrom, lineTo, 0.1f);
            Log($"walk-through after breach: {through}");
            if (!through) Log("FAIL: the hole cannot be walked through");
            cq.DebugTeleport(spot.Center + spot.Out * 5f + side * 1.5f, spot.Yaw);
            me.LookDown(0.05f);
            await Wait(1.2);
            Shot("raid_brecha.png");
            cq.DebugTeleport(spot.Center - spot.Out * 2.2f, spot.Yaw + Mathf.Pi);
            await Wait(1.0);
            Shot("raid_brecha_dentro.png");
            // The door section: blown off its hinges after the same four charges.
            var doorCell = cells[doorIdx];
            var dspot = SpotFor(cabin, doorCell);
            dspot.Stand = dspot.Center + dspot.Out * 0.85f + Vector3.Right.Rotated(Vector3.Up, dspot.Yaw) * 0.0f;
            for (var k = 0; k < 4; k++) if (!await Plant(dspot)) Log($"FAIL: door charge {k + 1} not planted");
            await Detonate(watch, dspot.Center);
            dmg = sv.DebugBaseDamage(cabin);
            Log("after door: " + dmg);
            if (!dmg.Contains(doorCell.Key)) Log("FAIL: the door section was not blown");
            await Wait(1.0);
            Shot("raid_porta_explodida.png");
            // /base reparar puts both sections back.
            await sv.DebugGive(1, "mat_concrete");
            cq.DebugTeleport(spot.Center + spot.Out * 4f, spot.Yaw);
            await Wait(1.0);
            await sv.DebugRepair(1);
            await Wait(2.0);
            dmg = sv.DebugBaseDamage(cabin);
            Log("after repair: " + dmg + " hud=" + cq.DebugHudText());
            if (!dmg.Contains("breaches=[]")) Log("FAIL: /base reparar did not close the holes");
            if (sv.DebugClearLine(lineFrom, lineTo, 0.1f)) Log("FAIL: the repaired wall lets you through");
            Shot("raid_reparada.png");

            // 2) The C4-proof vault: a charge does nothing.
            var vault = await PlaceAt(RoadAt(0.55f), "cofre_1");
            Log($"vault id={vault}");
            if (vault > 0)
            {
                var (vSpec, _, _) = sv.DebugBaseInfo(vault)!.Value;
                var vCell = BasePrefabs.Cells(vSpec, 0).First(c => c.Type == BasePrefabs.CellType.Solid);
                var vs = SpotFor(vault, vCell);
                if (!await Plant(vs)) Log("FAIL: could not plant on the vault");
                await Detonate(vs.Center + vs.Out * 11f, vs.Center, "raid_cofre_bunker_explosao.png");
                dmg = sv.DebugBaseDamage(vault);
                Log("vault after C4: " + dmg + " hud=" + cq.DebugHudText());
                if (!dmg.Contains("hits=[]") || !dmg.Contains("breaches=[]")) Log("FAIL: the vault took C4 damage");
            }
            else Log("FAIL: vault not placed");

            // 3) A small safe on the road: one charge cracks it open.
            var sp = RoadAt(0.75f);
            cq.DebugTeleport(sp, Mathf.Atan2(along.X, along.Z));
            await Wait(1.0);
            await sv.DebugGive(1, "stor_cofre_pequeno");
            await Wait(0.8);
            cq.DebugUse("stor_cofre_pequeno");
            await Wait(2.5);
            var safe = sv.DebugLastChest;
            if (safe is not null && cq.DebugChestSpot(safe.Value.ToString()) is { } cs)
            {
                var cf = new Vector3(Mathf.Sin(cs.Yaw), 0, Mathf.Cos(cs.Yaw));
                var kind = StorageKinds.Get(sv.DebugChestKind(safe.Value));
                var stand = cs.Pos + cf * (kind.D / 2 + 0.75f);
                var drop = 1.55f - kind.TotalH / 2;
                if (!await Plant((stand, cs.Yaw, cs.Pos, cf), null, Mathf.Atan2(drop, kind.D / 2 + 0.75f))) Log("FAIL: could not plant on the safe");
                await Detonate(cs.Pos + cf * 9f + side * 2f, cs.Pos, "raid_cofre_explosao.png");
                Log($"safe broken={sv.DebugChestBroken(safe.Value)} open={sv.DebugChestOpen(safe.Value)}");
                if (!sv.DebugChestBroken(safe.Value)) Log("FAIL: the safe was not cracked");
                cq.DebugTeleport(cs.Pos + cf * 1.6f, cs.Yaw);
                me.LookDown(0.45f);
                await Wait(1.0);
                Shot("raid_cofre_arrombado.png");
            }
            else Log("FAIL: safe not placed");

            // 4) Gallery: all twelve bases along the long roads.
            sv.DebugClearStructures();
            await Wait(1.0);
            var placed = new System.Collections.Generic.List<(int Id, string Prefab)>();
            var ri = 0;
            var t0 = 0.08f;
            foreach (var prefab in BasePrefabs.All.Keys)
            {
                var id = -1;
                while (id < 0 && ri < roads.Count)
                {
                    road = roads[ri];
                    along2 = (road.B - road.A).Normalized();
                    along = new Vector3(along2.X, 0, along2.Y);
                    side = along.Cross(Vector3.Up).Normalized();
                    yawSide = Mathf.Atan2(side.X, side.Z);
                    var len = road.A.DistanceTo(road.B);
                    if (t0 > 0.92f) { ri++; t0 = 0.08f; continue; }
                    id = await PlaceAt(RoadAt(t0), prefab);
                    t0 += 32f / len;
                }
                if (id < 0) { Log($"FAIL: {prefab} could not be placed"); continue; }
                placed.Add((id, prefab));
                var (spec, pos, yaw) = sv.DebugBaseInfo(id)!.Value;
                var fwd = BasePrefabs.Frame(pos, yaw).Basis.Z with { Y = 0 };
                fwd = fwd.Normalized();
                var right = Vector3.Up.Cross(fwd).Normalized();
                var cam = pos + fwd * (spec.D / 2 + spec.W * 0.55f + 4f) + right * spec.W * 0.35f;
                var lk = pos - cam;
                cq.DebugTeleport(cam, Mathf.Atan2(-lk.X, -lk.Z));
                me.LookDown(-0.06f);
                await Wait(1.6);
                Shot($"raidbase_{prefab}.png");
                Log($"gallery {prefab}: {spec.Name} C4={spec.C4} {spec.W}x{spec.D}");
            }
            Log($"gallery placed {placed.Count}/{BasePrefabs.All.Count}");
            sv.C4Fuse = 180;
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "baus")
        {
            // The fifteen storage containers: placed in a row, opened, a safe that stays shut for others, shop prices.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            var sv = _server!;
            await Wait(2.0);
            sv.DebugSetRole(1, "Player");
            if (me.ThirdPerson) me.ToggleView();
            // A clear, flat 30 m strip, 3 m wide.
            var mk = w.Landmarks.FindIndex(l => l.Text == "MERCADO");
            var (_, spos, _) = w.Landmarks[mk];
            Vector3 p0 = Vector3.Zero, fwd = Vector3.Forward;
            var found = false;
            for (var r = 25; r <= 200 && !found; r += 15)
                for (var k = 0; k < 24 && !found; k++)
                {
                    var a0 = k * Mathf.Tau / 24f;
                    var cc = spos + new Vector3(Mathf.Sin(a0), 0, Mathf.Cos(a0)) * r;
                    cc = cc with { Y = w.Height(cc.X, cc.Z) };
                    for (var j = 0; j < 8 && !found; j++)
                    {
                        var f = new Vector3(Mathf.Sin(j * Mathf.Tau / 8f), 0, Mathf.Cos(j * Mathf.Tau / 8f));
                        var sd = f.Cross(Vector3.Up);
                        var ok = true;
                        for (var t = 0; t <= 6 && ok; t++)
                            foreach (var o in new[] { -2.5f, 0f, 2.5f, -6f })
                            {
                                var q = cc + f * (t * 5) + sd * o;
                                if (Mathf.Abs(w.Height(q.X, q.Z) - cc.Y) > 0.6f) { ok = false; break; }
                            }
                        foreach (var o in new[] { -2.5f, 0f, 2.5f })
                            ok = ok && sv.DebugClearLine(cc + sd * o + Vector3.Up * 0.4f, cc + sd * o + f * 30 + Vector3.Up * 0.4f, 0.1f)
                                    && sv.DebugClearLine(cc + sd * o + Vector3.Up * 1.7f, cc + sd * o + f * 30 + Vector3.Up * 1.7f, 0.1f);
                        if (ok && !w.InSafeZone(cc)) { p0 = cc; fwd = f; found = true; }
                    }
                }
            Log($"strip found={found} at ({p0.X:0},{p0.Z:0})");
            if (!found) { Log("FAIL: no open strip for the chests"); Log("DONE"); return; }
            var side = fwd.Cross(Vector3.Up);
            void Stand(Vector3 at, Vector3 face)
            {
                var pp = at with { Y = w.Height(at.X, at.Z) + 0.1f };
                cq.DebugServerTeleport?.Invoke(pp);
                me.Teleport(pp);
                me.Rotation = new Vector3(0, Mathf.Atan2(-face.X, -face.Z), 0);
            }
            var placed = new System.Collections.Generic.List<(Guid Id, StorageKind Kind, Vector3 At)>();
            for (var i = 0; i < StorageKinds.All.Length; i++)
            {
                var kind = StorageKinds.All[i];
                var spot = p0 + fwd * (2 + i * 1.8f);
                Stand(spot - side * (1.0f + kind.D / 2), side);
                await Wait(0.6);
                var gave = await sv.DebugGive(1, kind.Id);
                await Wait(0.8);
                var before = sv.DebugLastChest;
                cq.DebugUse(kind.Id);
                await Wait(2.0);
                var id = sv.DebugLastChest;
                var ok = id is not null && id != before && sv.DebugChestKind(id.Value) == kind.Id;
                Log($"place {kind.Id}: gave={gave} placed={ok} hud={cq.DebugHudText()}");
                if (!ok) { Log($"FAIL: {kind.Name} was not placed"); continue; }
                placed.Add((id!.Value, kind, spot));
            }
            Log($"placed {placed.Count}/15 nodes={cq.DebugChestNodes}");
            if (placed.Count != 15) Log("FAIL: not all fifteen containers were placed");
            async Task Gallery(string tag)
            {
                for (var g = 0; g < 3; g++)
                {
                    var mid = p0 + fwd * (2 + (g * 5 + 2) * 1.8f);
                    Stand(mid - side * 5.2f, side);
                    me.LookDown(0.22f);
                    await Wait(1.6);
                    Shot($"baus_{tag}_{g + 1}.png");
                }
            }
            await Gallery("fechados");
            // Open each from the front, as its owner.
            var opened = 0;
            foreach (var (id, kind, at) in placed)
            {
                Stand(at - side * (1.0f + kind.D / 2), side);
                await Wait(0.5);
                cq.DebugUseChestId(id.ToString());
                await Wait(0.8);
                if (sv.DebugChestOpen(id)) opened++;
                else Log($"FAIL: {kind.Name} did not open for its owner (hud={cq.DebugHudText()})");
            }
            Log($"opened {opened}/{placed.Count}");
            await Wait(2.0);
            await Gallery("abertos");
            // Close-ups of the safes open.
            foreach (var kid in new[] { "stor_cofre_forte", "stor_cofre_armas", "stor_cofre_medio", "stor_armario_armas" })
            {
                var e = placed.FirstOrDefault(x => x.Kind.Id == kid);
                if (e.Kind is null) continue;
                Stand(e.At - side * 2.2f + fwd * 0.6f, (e.At - (e.At - side * 2.2f + fwd * 0.6f)).Normalized());
                me.LookDown(e.Kind.H > 1.2f ? 0.12f : 0.3f);
                await Wait(1.4);
                Shot($"baus_close_{kid}.png");
            }
            // Inventory: Tab in front of the open vault shows its room.
            {
                var e = placed.FirstOrDefault(x => x.Kind.Id == "stor_cofre_forte");
                if (e.Kind is not null)
                {
                    Stand(e.At - side * 1.3f, side);
                    await Wait(1.0);
                    cq.DebugOpenChestInventory();
                    await Wait(2.0);
                    Log($"vault inventory shown={cq.DebugInventoryHasContainer}");
                    if (!cq.DebugInventoryHasContainer) Log("FAIL: Tab did not show the vault");
                    Shot("baus_inventario_cofre.png");
                    cq.InventoryScreen.Close();
                }
            }
            // A safe someone else installed stays shut; a plain chest of someone else opens.
            {
                var safe = placed.FirstOrDefault(x => x.Kind.Id == "stor_cofre_pequeno");
                var box = placed.FirstOrDefault(x => x.Kind.Id == "stor_caixa_metalica");
                if (safe.Kind is not null && box.Kind is not null)
                {
                    foreach (var e in new[] { safe, box })
                    {
                        Stand(e.At - side * (1.0f + e.Kind.D / 2), side);
                        await Wait(0.5);
                        if (sv.DebugChestOpen(e.Id)) { cq.DebugUseChestId(e.Id.ToString()); await Wait(0.8); }
                        sv.DebugSetChestOwner(e.Id, 9999);
                        cq.DebugUseChestId(e.Id.ToString());
                        await Wait(0.8);
                        Log($"stranger's {e.Kind.Id}: open={sv.DebugChestOpen(e.Id)} hud={cq.DebugHudText()}");
                    }
                    if (sv.DebugChestOpen(safe.Id)) Log("FAIL: a stranger's safe opened");
                    if (!sv.DebugChestOpen(box.Id)) Log("FAIL: a stranger's metal box did not open (only safes lock)");
                }
            }
            // Prices: every container at the black market, and 50 % more at the safe-zone storage merchant only.
            var offers = await sv.DebugStorageOffers();
            Log("storage offers:\n" + offers);
            var lines = offers.Split('\n');
            var black = lines.FirstOrDefault(l => l.Contains("|black:")) ?? "";
            var storeLine = lines.FirstOrDefault(l => l.StartsWith("BAÚS E COFRES|legal:")) ?? "";
            foreach (var k in StorageKinds.All)
            {
                if (!black.Contains($"{k.Id}={k.Price},") && !black.EndsWith($"{k.Id}={k.Price}")) Log($"FAIL: black market price of {k.Id} should be {k.Price}");
                var legalPrice = (long)Mathf.Ceil(k.Price * 1.5f);
                if (!storeLine.Contains($"{k.Id}={legalPrice}")) Log($"FAIL: safe-zone price of {k.Id} should be {legalPrice}");
            }
            if (lines.Any(l => l.Contains("|legal:") && !l.StartsWith("BAÚS E COFRES") && l.Contains("stor_"))) Log("FAIL: another legal stall sells containers");
            // The stall itself.
            var stall = w.Traders.FirstOrDefault(t => t.Title == "BAÚS E COFRES");
            if (stall is null) Log("FAIL: no storage stall in the safe zone");
            else
            {
                var front = new Basis(Vector3.Up, stall.Yaw) * Vector3.Back;   // the trader faces the customers
                Stand(stall.Pos - front * -0.1f + new Vector3(Mathf.Sign(stall.Pos.X - w.SafeZoneCenter.X) * -6.5f, 0, 0), new Vector3(Mathf.Sign(stall.Pos.X - w.SafeZoneCenter.X), 0, 0));
                me.LookDown(0.05f);
                await Wait(2.5);
                Shot("baus_banca.png");
                foreach (var n in GetTree().Root.FindChildren("Chest_display*", "", true, false))
                    if (n is Node3D n3) Log($"display {n3.Name} at {n3.GlobalPosition - stall.Pos} visible={n3.IsVisibleInTree()}");
            }
            foreach (var e in placed) sv.DebugRemoveChest(e.Id);
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "mira")
        {
            // Shots land under the crosshair: prone, crouched and standing, first and third person, 30 and 60 m.
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            await Wait(2.0);
            await _server!.DebugGive(1, "sniper_harrow");
            for (var k = 0; k < 14; k++) await _server.DebugGive(1, "ammo_308");
            await Wait(1.0);
            cq.DebugEquip("sniper_harrow");
            await Wait(1.5);
            // An open line of 70 m: try headings around the market until nothing is in the way.
            var mk = w.Landmarks.FindIndex(l => l.Text == "MERCADO");
            var (_, spos, sface) = w.Landmarks[mk];
            Vector3 p0 = Vector3.Zero, fwd = Vector3.Forward;
            var found = false;
            for (var r = 20; r <= 120 && !found; r += 25)
                for (var k = 0; k < 16 && !found; k++)
                {
                    var a0 = k * Mathf.Tau / 16f;
                    var cc = spos + new Vector3(Mathf.Sin(a0), 0, Mathf.Cos(a0)) * r;
                    cc = cc with { Y = w.Height(cc.X, cc.Z) };
                    for (var j = 0; j < 8 && !found; j++)
                    {
                        var f = new Vector3(Mathf.Sin(j * Mathf.Tau / 8f), 0, Mathf.Cos(j * Mathf.Tau / 8f));
                        var e = cc + f * 70; e = e with { Y = w.Height(e.X, e.Z) };
                        if (Mathf.Abs(e.Y - cc.Y) < 2f && _server.DebugClearLine(cc + Vector3.Up * 0.5f, e + Vector3.Up * 0.5f, 0.6f)
                            && _server.DebugClearLine(cc + Vector3.Up * 1.7f, e + Vector3.Up * 1.7f, 0.6f)) { p0 = cc; fwd = f; found = true; }
                    }
                }
            Log($"open line found={found} at ({p0.X:0},{p0.Z:0})");
            if (!found) Log("FAIL: no open 70 m line for the aim test");
            var hitsOk = 0; var total = 0;
            foreach (var third in new[] { false, true })
                foreach (var pose in new[] { Player.LocalPlayer.Stance.Prone, Player.LocalPlayer.Stance.Crouch, Player.LocalPlayer.Stance.Stand })
                    foreach (var dist in new[] { 30f, 60f })
                    {
                        _server.DebugClearZombies(p0, 150);
                        cq.DebugServerTeleport?.Invoke(p0 + Vector3.Up * 0.1f);
                        me.Teleport(p0 + Vector3.Up * 0.1f);
                        if (me.ThirdPerson != third) me.ToggleView();
                        me.SetPose(Player.LocalPlayer.Stance.Stand);
                        me.SetPose(pose);
                        me.Rotation = new Vector3(0, Mathf.Atan2(-fwd.X, -fwd.Z), 0);
                        cq.DebugReload();
                        await Wait(4.5);
                        var zp = p0 + fwd * dist;
                        zp = zp with { Y = w.Height(zp.X, zp.Z) };
                        _server.DebugZombieAt(zp);
                        await Wait(0.4);
                        var chest = (_server.DebugNearestZombie(zp) ?? zp) + Vector3.Up * 1.2f;
                        for (var it = 0; it < 4; it++)
                        {
                            chest = (_server.DebugNearestZombie(zp) ?? zp) + Vector3.Up * 1.2f;
                            var d = (chest - me.Camera.GlobalPosition).Normalized();
                            var camF = -me.Camera.GlobalTransform.Basis.Z;
                            var yawErr = Mathf.Atan2(-d.X, -d.Z) - Mathf.Atan2(-camF.X, -camF.Z);
                            me.Rotation = me.Rotation with { Y = me.Rotation.Y + Mathf.Wrap(yawErr, -Mathf.Pi, Mathf.Pi) };
                            me.LookDown(-Mathf.Asin(d.Y));
                            await Wait(0.05);
                        }
                        chest = (_server.DebugNearestZombie(zp) ?? zp) + Vector3.Up * 1.2f;
                        {
                            var d = (chest - me.Camera.GlobalPosition).Normalized();
                            var camF = -me.Camera.GlobalTransform.Basis.Z;
                            me.Rotation = me.Rotation with { Y = me.Rotation.Y + Mathf.Wrap(Mathf.Atan2(-d.X, -d.Z) - Mathf.Atan2(-camF.X, -camF.Z), -Mathf.Pi, Mathf.Pi) };
                            me.LookDown(-Mathf.Asin(d.Y));
                            await Wait(0.02);
                        }
                        _server.DebugLastShotHit = "-";
                        var before = _server.DebugZombieHits; var firesB4 = _server.DebugFires;
                        var (o, sdir) = cq.DebugShotRay();
                        _server.DebugFireFrom(1, o, sdir);
                        await Wait(0.3);
                        var hit = _server.DebugZombieHits > before;
                        total++; if (hit) hitsOk++;
                        float Miss(Vector3 ro, Vector3 rd) { var t = (chest - ro).Dot(rd); return (ro + rd * t).DistanceTo(chest); }
                        var camMiss = Miss(me.Camera.GlobalPosition, -me.Camera.GlobalTransform.Basis.Z);
                        var zNow = _server.DebugNearestZombie(zp) ?? zp;
                        Log($"aim {(third ? "3P" : "1P")} {pose} {dist}m: origin y={o.Y - p0.Y:0.00} hit={hit} camMiss={camMiss:0.00} shotMiss={Miss(o, sdir):0.00} clear={_server.DebugClearLine(o, chest, 0.4f)} zMoved={zNow.DistanceTo(chest - Vector3.Up * 1.2f):0.00} third={me.ThirdPerson} fired={_server.DebugFires > firesB4} hitWhat={_server.DebugLastShotHit} o=({o.X - p0.X:0.00},{o.Z - p0.Z:0.00})");
                        if (dist == 60 && pose == Player.LocalPlayer.Stance.Prone) Shot($"mira_{(third ? "3p" : "1p")}_deitado.png");
                    }
            Log($"aim hits {hitsOk}/{total}");
            if (hitsOk < total) Log("FAIL: a shot aimed at the chest missed");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "dano")
        {
            // Per-gun damage: shots to kill by body part, head shots with and without a helmet.
            await Wait(2.0);
            var table = _server!.DebugShotTest(1);
            Log("shots to kill: " + table);
            foreach (var (gun, body) in new[] { ("pistol_vk9", 4), ("rifle_ranger", 3), ("rifle_mosin", 2), ("sniper_longwatch", 1) })
                if (!table.Contains($"{gun}: body={body} ")) Log($"FAIL: {gun} should kill in {body} body shots");
            foreach (var gun in new[] { "pistol_vk9", "smg_rook", "rifle_ranger", "rifle_akm", "rifle_mosin", "sniper_longwatch", "shotgun_tactical" })
                if (!System.Text.RegularExpressions.Regex.IsMatch(table, $"{gun}: [^,]*head=1 ")) Log($"FAIL: a head shot with {gun} does not kill");
            if (!table.Contains("pistol_vk9: body=4 limb=7 head=1 headHelmet=3")) Log("FAIL: the helmet should stop a pistol head shot");
            if (!table.Contains("sniper_longwatch: body=1 limb=2 head=1 headHelmet=1")) Log("FAIL: a .50 goes through the helmet");
            if (!System.Text.RegularExpressions.Regex.IsMatch(table, "shotgun_tactical: [^,]*body3m=1")) Log("FAIL: a point-blank shotgun blast should kill");
            // Zombies: sniper rifles kill in 2 hits anywhere on the body, 1 in the head, at any range.
            foreach (var sn in new[] { "sniper_harrow", "sniper_longwatch" })
                foreach (var dist in new[] { 20f, 150f, 400f })
                {
                    var wd = ItemRules.Weapons[sn];
                    int Hits(ItemRules.HitZone zz) { float hp = 1f; int n = 0; while (hp > 0 && n < 20) { hp -= ItemRules.ZombieShare(wd, zz, 1, dist) + 0.0001f; n++; } return n; }
                    int hb = Hits(ItemRules.HitZone.Body), hl = Hits(ItemRules.HitZone.Limb), hh = Hits(ItemRules.HitZone.Head);
                    Log($"zombie {sn} @{dist}m: body={hb} limb={hl} head={hh}");
                    var want = sn == "sniper_longwatch" ? (1, 1, 1) : (2, 2, 1);
                    if ((hb, hl, hh) != want) Log($"FAIL: {sn} on a zombie at {dist} m should be {want.Item1} body / {want.Item2} limb / {want.Item3} head");
                }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "escada")
        {
            // Apartment lobby: walk up the stairs to the first floor (it used to end in the ceiling).
            var cq = _client!;
            var me = cq.Me!;
            var w = cq.World!;
            if (me.ThirdPerson) me.ToggleView();
            Log($"stairwells: {w.Stairwells.Count}");
            var tried = 0; var ok = 0;
            foreach (var (foot, up, floorY) in w.Stairwells.OrderBy(s => s.Foot.DistanceTo(me.GlobalPosition)).Take(2))
            {
                tried++;
                _server!.DebugClearZombies(foot, 60);
                cq.DebugServerTeleport?.Invoke(foot);
                me.Teleport(foot);
                me.Rotation = new Vector3(0, Mathf.Atan2(-up.X, -up.Z), 0);
                me.LookDown(-0.2f);
                await Wait(2.0);
                Shot($"escada_{tried}_baixo.png");
                Input.ActionPress("move_forward");
                await Wait(4.5);
                Input.ActionRelease("move_forward");
                // At the top: step off sideways onto the floor (the stairwell is open at the back).
                var right = up.Cross(Vector3.Up).Normalized();
                me.Rotation = new Vector3(0, Mathf.Atan2(-right.X, -right.Z), 0);
                Input.ActionPress("move_forward");
                await Wait(1.6);
                Input.ActionRelease("move_forward");
                await Wait(0.8);
                var y = me.GlobalPosition.Y;
                Log($"stairs {tried}: feet at {y:0.00}, first floor {floorY:0.00}");
                if (Mathf.Abs(y - floorY) < 0.25f) ok++;
                me.Rotation = new Vector3(0, Mathf.Atan2(up.X, up.Z), 0);
                me.LookDown(0.1f);
                await Wait(1.5);
                Shot($"escada_{tried}_andar.png");
            }
            if (tried == 0) Log("FAIL: no apartment stairs");
            else if (ok < tried) Log($"FAIL: only {ok}/{tried} climbs reached the first floor");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "mar")
        {
            // The open sea: swim (float with the head out); ~50 m out a shark circles; turn back and it leaves; stay and it kills.
            var cq = _client!;
            var world = cq.World!;
            if (cq.Me!.ThirdPerson) cq.Me.ToggleView();
            // Walk a line out to sea from the town side and find the shallows and the open water.
            Vector3 At(float off)
            {
                var dir = new Vector3(0.35f, 0, 1).Normalized();
                for (var r = 1500f; r < 3600; r += 1)
                {
                    var p = dir * r;
                    if (world.Offshore(p) >= off) return p;
                }
                return dir * 3600;
            }
            var near = At(28);
            var far = At(75);
            Log($"swim spots: 28 m out {near} (depth {Ashkarrow.World.WorldGen.WaterLevel - world.Height(near.X, near.Z):0.0} m), 75 m out {far}");
            var seaYaw = Mathf.Atan2(-(far - near).X, -(far - near).Z);
            cq.DebugTeleport(near, seaYaw);
            await Wait(5.0);
            Log($"near the shore: swimming={cq.Me.Swimming} y={cq.Me.GlobalPosition.Y:0.00} shark='{cq.DebugShark}'");
            if (!cq.Me.Swimming) Log("FAIL: deep water should make the player swim");
            cq.Me.LookDown(0.05f);
            Shot("mar_nadando.png");
            // Out past 50 m: the shark comes; back to the shallows: it leaves.
            cq.DebugTeleport(far, seaYaw + Mathf.Pi);
            await Wait(6.0);
            Log($"far out: swimming={cq.Me.Swimming} shark='{cq.DebugShark}'");
            if (cq.DebugShark != "Circling") Log("FAIL: no shark out at sea");
            cq.Me.LookDown(0.12f);
            Shot("mar_tubarao.png");
            cq.DebugTeleport(near, seaYaw + Mathf.Pi);
            await Wait(2.0);
            Log($"back near the shore: shark='{cq.DebugShark}' alive={cq.Me.Alive}");
            if (cq.DebugShark is not ("Leaving" or "")) Log("FAIL: the shark should give up near the shore");
            await Wait(7.0);
            // Out again and stay: taken.
            _server!.DebugInvincible(1, false);
            cq.DebugTeleport(far, seaYaw + Mathf.Pi);
            for (var i = 0; i < 12 && cq.Me.Alive; i++)
            {
                await Wait(1.0);
                Log($"  out {i + 1} s: {_server!.DebugSharkState(1)} shark='{cq.DebugShark}'");
                if (i == 4 && cq.DebugSharkAt is { } fin)
                {
                    var toFin = fin - cq.Me.GlobalPosition;
                    cq.Me.Rotation = cq.Me.Rotation with { Y = Mathf.Atan2(-toFin.X, -toFin.Z) };
                    cq.Me.LookDown(0.1f);
                    await Wait(0.3);
                    Shot("mar_tubarao2.png");
                }
            }
            Log($"stayed out: kills={_server!.DebugSharkKills} alive={cq.Me.Alive} shark='{cq.DebugShark}'");
            if (_server.DebugSharkKills != 1 || cq.Me.Alive) Log("FAIL: the shark should kill a swimmer who stays out");
            Shot("mar_morto.png");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "termica")
        {
            // Thermal goggles at night: without them N does nothing; with them the infected glow red/yellow, the rest green.
            var cq = _client!;
            cq.DebugTeleport(new Vector3(-300, 0, 900), 0.3f);
            if (cq.Me!.ThirdPerson) cq.Me.ToggleView();
            _server!.DebugSetHour(23.5f);
            await Wait(4.0);
            cq.ToggleThermal();
            Log($"without goggles: thermal={cq.ThermalOn}");
            if (cq.ThermalOn) Log("FAIL: thermal vision without the goggles");
            if (!await _server.DebugGive(1, "rare_nvg")) Log("FAIL: no goggles");
            await Wait(1.0);
            Ashkarrow.Ai.Zombie.DebugFrozen = true;
            var fwd = -cq.Me.GlobalBasis.Z with { Y = 0 };
            for (var i = 0; i < 3; i++)
                _server.DebugZombieAt(cq.Me.GlobalPosition + fwd.Normalized() * (7 + i * 5) + fwd.Cross(Vector3.Up).Normalized() * (i - 1) * 2.5f);
            await Wait(2.5);
            cq.Me.LookDown(0.05f);
            Shot("termica_antes.png");
            Log($"night fps={Engine.GetFramesPerSecond()}");
            cq.ToggleThermal();
            await Wait(1.5);
            Log($"with goggles: thermal={cq.ThermalOn} fps={Engine.GetFramesPerSecond()}");
            if (!cq.ThermalOn) Log("FAIL: the goggles did not switch on");
            Shot("termica_ligada.png");
            cq.DebugThermalPost(false);
            await Wait(0.3);
            Shot("termica_sempos.png");
            cq.DebugThermalPost(true);
            cq.DebugTeleport(new Vector3(950, 0, 1100), 1.2f);
            await Wait(3.0);
            Shot("termica_cidade.png");
            cq.ToggleThermal();
            await Wait(0.5);
            if (cq.ThermalOn) Log("FAIL: N should switch the goggles off");
            Ashkarrow.Ai.Zombie.DebugFrozen = false;
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "vidro")
        {
            // Window glass: two shots crack it (bullets stopped), the third shatters it, later shots go through.
            var cq = _client!;
            if (cq.Me!.ThirdPerson) cq.Me.ToggleView();
            if (!await _server!.DebugGive(1, "rifle_ranger")) Log("FAIL: no rifle");
            await Wait(0.8);
            cq.DebugEquip("rifle_ranger");
            await Wait(1.0);
            var world = cq.World!;
            Log($"windows: {world.Windows.Count}");
            var space = cq.GetWorld3D().DirectSpaceState;
            Ashkarrow.World.WindowDef? pick = null;
            Vector3 stand = default, eye = default;
            foreach (var win in world.Windows.OrderBy(x => x.Xf.Origin.DistanceTo(new Vector3(950, 0, 1100))))
            {
                if (win.Size.Y < 0.8f || win.Size.Y > 2.2f) continue;
                var nrm = win.Size.X < win.Size.Z ? win.Xf.Basis.Orthonormalized().X : win.Xf.Basis.Orthonormalized().Z;
                var ground = world.Ground(win.Xf.Origin.X, win.Xf.Origin.Z).Y;
                if (win.Xf.Origin.Y - ground > 2.2f || win.Xf.Origin.Y - ground < 0.8f) continue;
                foreach (var sgn in new[] { 1f, -1f })
                {
                    var at = win.Xf.Origin + nrm * sgn * 4f;
                    var g = world.Ground(at.X, at.Z);
                    var e = g + Vector3.Up * 1.65f;
                    if (Mathf.Abs(e.Y - win.Xf.Origin.Y) > 1.2f) continue;
                    var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(e, win.Xf.Origin + (win.Xf.Origin - e).Normalized() * 0.5f, Ashkarrow.World.WorldGen.LayerWorld));
                    if (Ashkarrow.World.WorldGen.WindowFromHit(hit) != win.Id) continue;
                    // Somewhere to stand: nothing solid round the feet.
                    var room = space.IntersectShape(new PhysicsShapeQueryParameters3D { Shape = new CapsuleShape3D { Radius = 0.35f, Height = 1.6f }, Transform = new Transform3D(Basis.Identity, g + Vector3.Up * 1.0f), CollisionMask = 1 }, 1);
                    if (room.Count > 0) continue;
                    pick = win; stand = at; eye = e;
                    break;
                }
                if (pick is not null) break;
            }
            if (pick is null) { Log("FAIL: no window to test"); Log("DONE"); return; }
            var to = pick.Xf.Origin - eye;
            cq.DebugTeleport(stand, Mathf.Atan2(-to.X, -to.Z));
            await Wait(3.0);
            eye = cq.Me.Eye;
            to = pick.Xf.Origin - eye;
            cq.Me.LookDown(-Mathf.Atan2(to.Y, new Vector2(to.X, to.Z).Length()));
            Log($"window {pick.Id} at {pick.Xf.Origin} size {pick.Size} from {eye}");
            var dist = eye.DistanceTo(pick.Xf.Origin);
            for (var i = 1; i <= 4; i++)
            {
                var aim = (pick.Xf.Origin + new Vector3(0.12f * (i - 2), 0.1f * (i % 2), 0) - eye).Normalized();
                _server.DebugFireFrom(1, eye, aim);
                await Wait(0.9);
                var gone = _server.DebugGlassBroken > 0;
                Log($"shot {i}: hit '{_server.DebugLastShotHit}' cracks={cq.DebugGlassCracks} shattered={cq.DebugGlassShattered} broken={gone} glassDist={dist:0.0}");
                if (i == 2) Shot("vidro_trincado.png");
                if (i == 3) { await Wait(0.15); Shot("vidro_quebrando.png"); }
            }
            if (cq.DebugGlassCracks < 2) Log("FAIL: the first two shots should crack the glass");
            if (_server.DebugGlassBroken != 1 || cq.DebugGlassShattered != 1) Log("FAIL: the third shot should shatter the pane");
            if (System.Text.RegularExpressions.Regex.Match(_server.DebugLastShotHit, @"at ([0-9.,]+) m") is { Success: true } hm
                && float.Parse(hm.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture) < dist + 0.3f)
                Log("FAIL: a shot after the glass broke should go through the frame");
            await Wait(1.5);
            Shot("vidro_quebrado.png");
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "zumbi")
        {
            // Shots judged on the body as drawn: head, leg (slows it), a near miss; the body stays, with loot, on the ground.
            var cq = _client!;
            cq.DebugTeleport(new Vector3(-300, 0, 900), 0.3f);
            if (cq.Me!.ThirdPerson) cq.Me.ToggleView();
            await Wait(3.0);
            if (!await _server!.DebugGive(1, "rifle_ranger")) Log("FAIL: no rifle");
            await Wait(0.8);
            cq.DebugEquip("rifle_ranger");
            await Wait(1.5);
            Ashkarrow.Ai.Zombie.DebugFrozen = true;
            var me = cq.Me;
            var fwd = -me.GlobalBasis.Z with { Y = 0 };
            // A few side by side: each must stand its own way; then let loose for a moment.
            _server.DebugInvincible(1, true);
            var row = fwd.Normalized().Cross(Vector3.Up);
            for (var k = 0; k < 5; k++)
            {
                var zp = me.GlobalPosition + fwd.Normalized() * 5.5f + row * (k - 2) * 1.3f;
                _server.DebugZombieAt(zp with { Y = cq.World!.Height(zp.X, zp.Z) });
            }
            me.LookDown(0.08f);
            await Wait(2.5);
            Shot("zumbi_grupo.png");
            Ashkarrow.Ai.Zombie.DebugFrozen = false;
            await Wait(0.8);
            Shot("zumbi_grupo_vindo1.png");
            await Wait(0.5);
            Shot("zumbi_grupo_vindo2.png");
            Ashkarrow.Ai.Zombie.DebugFrozen = true;
            _server.DebugClearZombies(me.GlobalPosition, 80);
            _server.DebugInvincible(1, false);
            await Wait(1.5);
            var spot = me.GlobalPosition + fwd.Normalized() * 9;
            _server.DebugZombieAt(spot);
            await Wait(2.5);
            var hits0 = _server.DebugZombieHits;
            // A shot 45 cm beside the chest: the old stand-in cylinder counted these.
            if (cq.DebugZombieBone("Spine2") is { } chest)
            {
                var side = fwd.Cross(Vector3.Up).Normalized();
                cq.DebugFireSeenAt(chest + side * 0.45f);
                await Wait(0.6);
                Log($"near miss: hits {_server.DebugZombieHits - hits0} (want 0) zone={cq.DebugSeenZone}");
                if (_server.DebugZombieHits != hits0) Log("FAIL: a shot beside the body hit it");
            }
            else Log("FAIL: no infected body drawn");
            // Leg: hit, slowed, alive.
            if (cq.DebugZombieBone("LeftLeg") is { } shin)
            {
                cq.DebugFireSeenAt(shin);
                await Wait(0.6);
                var st = _server.DebugZombieNear(spot);
                Log($"leg shot: seen={cq.DebugSeenZone} {st}");
                if (!st.Contains("lastZone=Leg") || !st.Contains("legHits=1")) Log("FAIL: a shot in the leg should count as the leg and slow it");
            }
            Shot("zumbi_vivo.png");
            // Head: one shot, dead.
            if (cq.DebugZombieBone("Head") is { } head)
            {
                cq.DebugFireSeenAt(head + Vector3.Up * 0.07f);
                await Wait(0.6);
                var st = _server.DebugZombieNear(spot);
                Log($"head shot: seen={cq.DebugSeenZone} {st}");
                if (!st.Contains("state=Dead") || !st.Contains("lastZone=Head")) Log("FAIL: a head shot should kill and count as the head");
            }
            await Wait(4.0);
            Log($"after 4 s: {_server.DebugZombieNear(spot)} bodies drawn={cq.DebugDeadBodies}");
            Shot("zumbi_corpo.png");
            await Wait(12.0);
            var end = _server.DebugZombieNear(spot);
            Log($"after 16 s: {end} bodies drawn={cq.DebugDeadBodies}");
            if (cq.DebugDeadBodies < 1) Log("FAIL: the body vanished");
            if (!end.Contains("loot=1")) Log("FAIL: no loot by the body");
            if (System.Text.RegularExpressions.Regex.Match(end, @"above=(-?[0-9.]+)") is { Success: true } m && Math.Abs(float.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)) > 0.15f)
                Log("FAIL: the body is not on the ground");
            me.LookDown(0.5f);
            await Wait(1.0);
            Shot("zumbi_loot.png");
            Log("prompt: " + cq.DebugPrompt);
            Ashkarrow.Ai.Zombie.DebugFrozen = false;
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "pegada")
        {
            // First-person grip on long guns: right hand on the pistol grip, left hand under the handguard.
            var cq = _client!;
            cq.DebugTeleport(new Vector3(-300, 0, 900), 0.3f);
            if (cq.Me!.ThirdPerson) cq.Me.ToggleView();
            await Wait(3.0);
            foreach (var gun in (OS.GetEnvironment("ASH_GUNS") is { Length: > 0 } gl ? gl.Split(",") : new[] { "rifle_ranger", "rifle_akm", "sniper_longwatch", "shotgun_tactical", "smg_rook", "lmg_rpk", "rifle_mosin" }))
            {
                if (!await _server!.DebugGive(1, gun)) { Log($"FAIL: could not give {gun}"); continue; }
                await Wait(0.8);
                cq.DebugEquip(gun);
                await Wait(1.6);
                cq.Me.LookDown(0);
                Log($"{gun} hand: " + cq.Me.DebugHandInfo());
                Log($"{gun} reach: " + cq.Me.DebugSupportReach());
                Shot($"pegada_{gun}.png");
                cq.DebugForceAim = true;
                await Wait(1.0);
                Shot($"pegada_{gun}_mira.png");
                cq.DebugForceAim = false;
                await Wait(0.5);
                cq.DebugDrop(gun);
                await Wait(0.5);
            }
            Log("DONE");
            return;
        }
        if (OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "fp")
        {
            // Quick check of the first-person hands only.
            var cq = _client!;
            cq.DebugTeleport(new Vector3(-300, 0, 900), 0.3f);
            if (cq.Me!.ThirdPerson) cq.Me.ToggleView();
            await Wait(3.0);
            Log("grip: " + cq.Me.DebugGripInfo());
            await Wait(1.0);
            Log("hand: " + cq.Me.DebugHandInfo());
            cq.Me.LookDown(0);
            foreach (var gy in new[] { 0f, 1f })
            {
                cq.DebugForceAim = gy > 0;
                await Wait(0.5);
                cq.Me.LookDown(0);
                await Wait(1.0);
                Shot($"fp_pistola_aim{gy}.png");
            }
            cq.DebugForceAim = false;
            Log("inventory: " + cq.DebugInventoryList());
            if (cq.DebugEquip("melee_knife") || cq.DebugEquip("melee_machete"))
            {
                await Wait(1.5);
                cq.Me.LookDown(0);
                await Wait(0.5);
                Shot("fp_faca.png");
                Input.ParseInputEvent(new InputEventAction { Action = "holster", Pressed = true });
                await Wait(1.5);
                cq.Me.LookDown(0);
                await Wait(0.5);
                Shot("fp_maos.png");
                cq.DebugEquip("pistol_vk9");
                await Wait(1.5);
            }
            else Log("no knife to test");
            Input.ActionPress("move_forward");
            Input.ActionPress("sprint");
            await Wait(1.2);
            Shot("fp_correndo.png");
            Input.ActionRelease("sprint");
            Input.ActionRelease("move_forward");
            await Wait(0.8);
            cq.Me!.ToggleView();
            await Wait(1.0);
            Shot("fp_terceira.png");
            cq.Me.ToggleView();
            Log("DONE");
            Quit();
            return;
        }

        if (_args.Contains("--perfprobe") || OS.GetEnvironment("ASH_AUTOTEST_ONLY") == "probe")
        {
            // Look across the forest and measure FPS with each feature switched off in turn.
            c.DebugTeleport(new Vector3(200, 0, -800), 0.6f);
            await Wait(5.0);
            Log($"probe forest fps={Engine.GetFramesPerSecond()} {c.DebugSummary().Split(" fps=")[1]}");
            Shot("probe_floresta.png");
            void TriReport(string where)
            {
                var eyeP = GetViewport().GetCamera3D().GlobalPosition;
                var tris = new System.Collections.Generic.Dictionary<string, long>();
                foreach (var n in GetTree().Root.FindChild("WorldVisual", true, false)!.GetChildren())
                {
                    if (n is not GeometryInstance3D g || !g.Visible) continue;
                    Mesh? mesh = g is MultiMeshInstance3D mm ? mm.Multimesh?.Mesh : (g as MeshInstance3D)?.Mesh;
                    if (mesh is null) continue;
                    var count = g is MultiMeshInstance3D m2 ? m2.Multimesh.InstanceCount : 1;
                    var box = g is MultiMeshInstance3D m3 ? m3.Multimesh.GetAabb() : mesh.GetAabb();
                    var d = (g.GlobalTransform * box).GetCenter().DistanceTo(eyeP);
                    if (g.VisibilityRangeEnd > 0 && (d > g.VisibilityRangeEnd || d < g.VisibilityRangeBegin)) continue;
                    long t = 0;
                    for (var s = 0; s < mesh.GetSurfaceCount(); s++)
                    {
                        var arr = mesh.SurfaceGetArrays(s);
                        var idx = arr[(int)Mesh.ArrayType.Index].AsInt32Array();
                        t += idx.Length > 0 ? idx.Length / 3 : arr[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length / 3;
                    }
                    var key = $"{(mesh.ResourcePath != "" ? System.IO.Path.GetFileName(mesh.ResourcePath) : mesh.ResourceName != "" ? mesh.ResourceName : "anon" + mesh.GetAabb().Size.ToString("0.0"))}/{g.CastShadow}";
                    tris[key] = (tris.TryGetValue(key, out var had) ? had : 0) + t * count;
                }
                Log($"probe tris {where}: " + string.Join(", ", tris.OrderByDescending(k => k.Value).Take(12).Select(k => $"{k.Key}={k.Value / 1000}k")));
            }
            TriReport("forest");
            c.DebugTeleport(new Vector3(1720, 0, -1080), 0.6f);
            await Wait(6.0);
            Shot("probe_cidade.png");
            TriReport("city");
            Log($"probe baseline fps={Engine.GetFramesPerSecond()} vsync={DisplayServer.WindowGetVsyncMode()} mode={DisplayServer.WindowGetMode()} gpu={RenderingServer.GetVideoAdapterName()} size={GetViewport().GetVisibleRect().Size} cpu_process_ms={Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:0.0} physics_ms={Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000:0.0} active={Performance.GetMonitor(Performance.Monitor.Physics3DActiveObjects)} pairs={Performance.GetMonitor(Performance.Monitor.Physics3DCollisionPairs)} islands={Performance.GetMonitor(Performance.Monitor.Physics3DIslandCount)} static={OS.GetStaticMemoryUsage() / 1048576}MB");
            Ashkarrow.Core.Prof.Reset(); Ashkarrow.Core.Prof.On = true;
            var f0 = Engine.GetProcessFrames();
            await Wait(4.0);
            Ashkarrow.Core.Prof.On = false;
            var frames = Math.Max(1, Engine.GetProcessFrames() - f0);
            int processing = 0, physicsing = 0;
            void CountProc(Node n) { if (n.IsProcessing()) processing++; if (n.IsPhysicsProcessing()) physicsing++; foreach (var ch in n.GetChildren()) CountProc(ch); }
            CountProc(GetTree().Root);
            Log($"probe scripts per frame ({frames} frames, processing={processing} physics={physicsing}): " + string.Join(", ", Ashkarrow.Core.Prof.All.OrderByDescending(k => k.Value).Take(14).Select(k => $"{k.Key}={k.Value / frames:0.00}ms")));
            foreach (var f in new[] { "volumetric", "ssao", "glow", "shadows", "grass", "vegetation", "terrain" })
            {
                c.DebugToggle(f, false);
                await Wait(2.5);
                Log($"probe without {f,-11} fps={Engine.GetFramesPerSecond()} {c.DebugSummary().Split(" fps=")[1]}");
                c.DebugToggle(f, true);
            }
            foreach (var f in new[] { "volumetric", "ssao", "glow", "shadows", "grass", "vegetation", "terrain" }) c.DebugToggle(f, false);
            await Wait(2.5);
            Log($"probe everything off fps={Engine.GetFramesPerSecond()} {c.DebugSummary().Split(" fps=")[1]} physics_ms={Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000:0.0} active={Performance.GetMonitor(Performance.Monitor.Physics3DActiveObjects)} pairs={Performance.GetMonitor(Performance.Monitor.Physics3DCollisionPairs)} islands={Performance.GetMonitor(Performance.Monitor.Physics3DIslandCount)} static={OS.GetStaticMemoryUsage() / 1048576}MB");
            Quit();
            return;
        }
        Log($"debug: {c.DebugSummary()}");

        // Ground loot: stand next to an item lying on the floor, look at it, press E.
        if (c.DebugGoToLoot())
        {
            await Wait(1.0);
            c.Me!.LookDown(0.6f);
            await Wait(0.6);
            Shot("02_ground_item.png");
            var before = c.DebugInventoryList();
            var picked = c.DebugPickNearest();
            await Wait(1.5);
            Log($"picked up '{picked}': before [{before}] after [{c.DebugInventoryList()}]");
            Shot("03_after_pickup.png");
            c.Me.LookDown(0);
        }
        else Log("WARN: no item on the ground found");

        // Clothing: find a spot with clothes on the floor, pick it up, it is worn automatically.
        Log($"clothing before: {_server.DebugWorn(1)}");
        if (await _server.DebugFindLoot("cloth_") is { } cloth && c.DebugGoToLoot(cloth.Pos))
        {
            Log($"clothing on the ground: {cloth.Item} at {cloth.Pos}");
            await Wait(1.0);
            c.Me!.LookDown(0.6f);
            await Wait(0.6);
            Shot("03b_clothing_ground.png");
            c.DebugPickNearest();
            await Wait(2.0);
            Log($"clothing after pickup: {_server.DebugWorn(1)}");
            c.Me.LookDown(0);
            c.InventoryScreen.Open();
            await Wait(1.5);
            Shot("03c_wearing.png");
            c.InventoryScreen.Close();
            // Drag and drop paths: take off (to backpack), drop (to ground), pick up straight onto the body.
            var slotItem = cloth.Item;
            c.DebugWear(slotItem, false);
            await Wait(1.0);
            Log($"inventory: after taking off {slotItem}: {_server.DebugWorn(1)}");
            c.DebugDrop(slotItem);
            await Wait(1.5);
            Log($"inventory: after dropping, nearby = [{c.DebugNearby()}] carried = [{c.DebugInventoryList()}]");
            c.InventoryScreen.Open();
            await Wait(1.5);
            Shot("03d_inventario_chao.png");
            c.DebugPickUpNearest(true);
            await Wait(1.5);
            Log($"inventory: after dragging from the ground onto the body: {_server.DebugWorn(1)} nearby = [{c.DebugNearby()}]");
            Shot("03e_inventario_vestido.png");
            c.InventoryScreen.Close();
        }
        else Log("WARN: no clothing on the ground found");

        // A full outfit found around the map, dragged straight onto the body: it must show on the character.
        foreach (var prefix in new[] { "cloth_parka", "cloth_jacket", "cloth_hoodie", "cloth_cargo", "cloth_jeans", "cloth_boots", "cloth_cap", "cloth_beanie", "mil_backpack", "mil_vest" })
        {
            if (await _server.DebugFindLoot(prefix) is not { } item || !c.DebugGoToLoot(item.Pos)) continue;
            await Wait(0.8);
            c.DebugPickUpNearest(true);
            await Wait(1.2);
        }
        Log($"outfit: {_server.DebugWorn(1)}");
        c.InventoryScreen.Open();
        await Wait(2.0);
        Shot("03f_roupas_no_boneco.png");
        c.InventoryScreen.Close();
        if (!c.Me!.ThirdPerson) c.Me.ToggleView();
        await Wait(1.5);
        Shot("03g_roupas_terceira_pessoa.png");
        c.Me.ToggleView();

        // Weapons lie on the ground too.
        foreach (var prefix in new[] { "rifle_", "shotgun_", "smg_", "sniper_", "pistol_" })
        {
            if (await _server.DebugFindLoot(prefix) is not { } gun || !c.DebugGoToLoot(gun.Pos)) continue;
            Log($"weapon on the ground: {gun.Item} at {gun.Pos}");
            await Wait(1.0);
            c.Me!.LookDown(0.7f);
            await Wait(0.6);
            Shot("02b_arma_no_chao.png");
            c.Me.LookDown(0);
            break;
        }

        // Third person in town.
        c.DebugTeleport(new Vector3(-950, 0, 700), 0);
        if (!c.Me!.ThirdPerson) c.Me.ToggleView();
        await Wait(1.5);
        Shot("04_town_third_person.png");
        await Wait(3.0);
        Log("perf: " + c.DebugSummary());
        c.Me.ToggleView();

        // Fixed shot counts by body part.
        Log("shots to kill: " + _server.DebugShotTest(1));

        // Military base and the infected.
        c.DebugTeleport(new Vector3(1250, 0, -1100), 0);
        await Wait(3.0);
        Shot("05_military_base.png");
        await Wait(3.0);
        Log("perf: " + c.DebugSummary());

        // The city and the airport.
        c.DebugTeleport(new Vector3(950, 0, 1100), 0);
        await Wait(4.0);
        Shot("05b_porto_velho.png");
        Log("perf: " + c.DebugSummary());
        c.DebugTeleport(new Vector3(-1010, 0, -1190), -1.2f);
        await Wait(4.0);
        Shot("05c_aeroporto.png");
        Log("perf: " + c.DebugSummary());
        c.DebugTeleport(new Vector3(-950, 0, 660), 0.5f);
        await Wait(3.0);
        Shot("05d_casas.png");

        // City streets: downtown rows of shops in Porto Velho, a fenced residential street, the new cities.
        foreach (var (file, pos, yaw) in new[]
                 {
                     ("05q_centro_porto_velho.png", new Vector3(950 + 120, 0, 950 + 64), Mathf.Pi / 2),
                     ("05r_rua_residencial.png", new Vector3(-950 + 40, 0, 650 + 128), Mathf.Pi / 2),
                     ("05s_rio_claro.png", new Vector3(1800 + 100, 0, 1750 + 64), Mathf.Pi / 2),
                     ("05t_pedra_branca.png", new Vector3(-1900 + 64, 0, -1700 + 110), 0f),
                 })
        {
            c.DebugTeleport(pos, yaw);
            await Wait(3.0);
            Shot(file);
        }
        Log("perf city: " + c.DebugSummary());

        // ---- New features: 12 towns, windows, balconies, favela, safe zone, black market, stances, FP arms.
        Log($"towns: {WorldGen.Towns.Length}");
        foreach (var (file, pos, yaw) in new[]
                 {
                     ("20a_morro_alto.png", new Vector3(1850, 0, -700 + 60), 0f),
                     ("20b_serra_verde.png", new Vector3(-1950, 0, 350 + 50), 0f),
                     ("20c_boa_vista.png", new Vector3(600, 0, -1900 + 50), 0f),
                 })
        {
            c.DebugTeleport(pos, yaw);
            await Wait(3.0);
            Shot(file);
        }
        // House windows close up: real openings with glass, no brick inside the frame.
        for (var i = 1; i <= 3; i++)
        {
            if (!c.DebugGoToDoor(-i * 7)) break;
            await Wait(2.0);
            c.Me!.LookDown(-0.05f);
            Shot($"20d_casa_janela_{i}.png");
            c.Me.ToggleView();
            await Wait(1.5);
            Shot($"20e_casa_terceira_{i}.png");
            c.Me.ToggleView();
        }
        // Favela: overview from the slope and an alley.
        var fav = WorldGen.FavelaSpec;
        c.DebugTeleport(new Vector3(fav.X, 0, fav.Z + fav.R + 25), 0);
        c.Me!.LookDown(-0.12f);
        await Wait(3.5);
        Shot("21a_favela.png");
        c.DebugTeleport(new Vector3(fav.X + 4.5f, 0, fav.Z + 4.5f), 0.6f);
        await Wait(3.0);
        Shot("21b_favela_beco.png");
        Log("perf favela: " + c.DebugSummary());
        // Trees and grass up close (no glow).
        c.DebugTeleport(new Vector3(-300, 0, 900), 0.3f);
        c.Me.LookDown(-0.1f);
        await Wait(3.0);
        Shot("22a_arvores.png");
        c.Me.LookDown(0.35f);
        await Wait(1.0);
        Shot("22b_grama.png");
        c.Me.LookDown(0);

        // Safe zone: gate, then the black market counter.
        var sz = WorldGen.SafeZoneSpec;
        c.DebugTeleport(new Vector3(sz.X, 0, sz.Z + sz.R + 14), 0);
        await Wait(3.0);
        Shot("23a_zona_segura.png");
        var blackMarket = c.World!.Traders.Find(t => t.Market == "black")!;
        c.DebugTeleport(new Vector3(blackMarket.Pos.X, 0, blackMarket.Pos.Z + 2.9f), 0);
        await Wait(3.0);
        Shot("23b_mercado_negro.png");
        var firesBefore = _server.DebugState(1);
        c.DebugTraderRequest();
        await Wait(2.0);
        Shot("23c_mercado_ui.png");
        Log($"trader open={c.TraderOpen} json={(c.DebugTraderJson.Length > 300 ? c.DebugTraderJson[..300] : c.DebugTraderJson)}");
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(c.DebugTraderJson);
            var wallet0 = doc.RootElement.GetProperty("wallet").ToString();
            var sell = doc.RootElement.GetProperty("sell");
            if (sell.GetArrayLength() > 0)
            {
                var item = sell[0];
                var id = item.GetProperty("id").GetString()!;
                Log($"selling {item.GetProperty("name")} for {item.GetProperty("price")} (wallet {wallet0})");
                c.DebugSell(id, 1);
                await Wait(2.5);
                using var doc2 = System.Text.Json.JsonDocument.Parse(c.DebugTraderJson);
                Log($"wallet after sale: {doc2.RootElement.GetProperty("wallet")} (was {wallet0})");
                Shot("23d_mercado_vendido.png");
            }
            else Log("WARN: nothing to sell");
        }
        catch (System.Exception e) { Log("WARN trader json: " + e.Message); }
        c.DebugCloseTrader();
        await Wait(0.5);
        Log("safe zone state: " + _server.DebugState(1) + " (before " + firesBefore + ")");

        // Stances in third person: crouch, prone, jump.
        c.DebugTeleport(new Vector3(sz.X + 10, 0, sz.Z + 20), 0.8f);
        await Wait(2.0);
        c.Me.ToggleView();
        await Wait(1.0);
        c.Me.SetPose(Ashkarrow.Player.LocalPlayer.Stance.Crouch);
        await Wait(1.2);
        Shot("24a_agachado.png");
        c.Me.SetPose(Ashkarrow.Player.LocalPlayer.Stance.Prone);
        await Wait(1.5);
        Shot("24b_deitado.png");
        Log($"prone pose={c.Me.Pose}");
        c.Me.SetPose(Ashkarrow.Player.LocalPlayer.Stance.Stand);
        await Wait(1.0);
        Input.ActionPress("jump");
        await Wait(0.05);
        Input.ActionRelease("jump");
        await Wait(0.25);
        Shot("24c_pulo.png");
        await Wait(1.0);
        c.Me.ToggleView();
        await Wait(0.5);
        c.Me.SetPose(Ashkarrow.Player.LocalPlayer.Stance.Prone);
        await Wait(1.5);
        Shot("24d_deitado_fp.png");
        c.Me.SetPose(Ashkarrow.Player.LocalPlayer.Stance.Stand);
        await Wait(0.8);

        // First-person arms: holding the pistol, then running with it.
        if (c.DebugWeapon.StartsWith("pistol") || c.DebugEquip("pistol_vk9"))
        {
            await Wait(1.5);
            Shot("25a_maos_pistola.png");
            Input.ActionPress("move_forward");
            Input.ActionPress("sprint");
            await Wait(1.2);
            Shot("25b_correndo_pistola.png");
            Log($"sprinting={c.Me.Sprinting}");
            Input.ActionRelease("sprint");
            Input.ActionRelease("move_forward");
            await Wait(0.8);
        }
        else Log("WARN: no pistol to equip; inventory " + c.DebugInventoryList());

        // Found weapons carry 5..30 rounds (capped by the magazine).
        var rounds = Enumerable.Range(0, 40).Select(i => _server.DebugFoundRounds(new ItemDto(System.Guid.NewGuid(), "rifle_ranger", "", "", "", 1, 1, 1, null, null, 0))).ToList();
        Log($"found rounds: min={rounds.Min()} max={rounds.Max()}");
        // Stance hit zones.
        var at0 = new Vector3(0, 0, 0);
        Log($"zones: proneHead={ServerGame.DebugPlayerZone(new Vector3(0, 0.3f, -0.8f), at0, 0, false, true, Vector3.Down)} proneFeet={ServerGame.DebugPlayerZone(new Vector3(0, 0.3f, 0.7f), at0, 0, false, true, Vector3.Down)} crouchHead={ServerGame.DebugPlayerZone(new Vector3(0, 1.05f, 0), at0, 0, true, false, Vector3.Forward)}");
        // A shop sign seen from across the sidewalk: the lettering must be whole and in front of the facade.
        if (c.World?.Landmarks.Find(l => l.Text is "PADARIA" or "FARMÁCIA" or "PAPELARIA" or "BARBEARIA" or "LANCHONETE") is { Text: not null } shop)
        {
            var stand = shop.Pos + shop.Facing * 9;
            c.DebugTeleport(stand with { Y = 0 }, Mathf.Atan2(shop.Facing.X, shop.Facing.Z));
            await Wait(2.5);
            Shot("05u_letreiro.png");
            Log($"sign: {shop.Text} at {shop.Pos}");
        }

        // Church (the roof must sit on the walls).
        c.DebugTeleport(new Vector3(-950, 0, 650 + 70), 0);
        await Wait(2.5);
        Shot("05p_igreja.png");

        // City landmarks: police station, hospital, market and a church square.
        foreach (var (sign, idx, file) in new[] { ("DELEGACIA DE POLÍCIA", 1, "05e_delegacia.png"), ("HOSPITAL", 1, "05f_hospital.png"), ("MERCADO", 0, "05g_mercado.png"), ("PREFEITURA", 0, "05h_prefeitura.png") })
        {
            if (!c.DebugGoToLandmark(sign, idx)) { Log($"WARN: no {sign} landmark"); continue; }
            await Wait(3.0);
            Shot(file);
        }
        Log("perf: " + c.DebugSummary());

        // Houses: walk up to a front door, open it with E, step inside.
        if (c.DebugGoToDoor(-4))
        {
            await Wait(2.5);
            var door = c.DebugNearDoor;
            Shot("05i_porta_fechada.png");
            c.DebugToggleDoor();
            await Wait(1.2);
            Log($"door {door}: open={(door >= 0 && c.DebugDoorOpen(door))}");
            Shot("05j_porta_aberta.png");
            if (door >= 0)
            {
                c.DebugEnterDoor(door, 0.9f);
                c.Me!.RotateY(1.0f);
                c.Me.LookDown(0.35f);
                await Wait(1.5);
                Shot("05k_interior_sala.png");
                c.Me.RotateY(-2.0f);
                await Wait(0.5);
                Shot("05k2_interior_sala.png");
                c.Me.LookDown(0);
                c.DebugEnterDoor(door, 4.6f);
                c.Me!.RotateY(0.5f);
                await Wait(1.0);
                Shot("05l_interior_quarto.png");
                // Third person indoors: the camera must stay under the ceiling, whichever way it turns.
                c.Me.ToggleView();
                c.Me.LookDown(0.5f);
                await Wait(1.0);
                Shot("05l2_quarto_terceira_pessoa.png");
                c.Me.RotateY(2.2f);
                await Wait(0.6);
                Shot("05l3_quarto_terceira_pessoa_virando.png");
                c.Me.LookDown(0);
                c.Me.ToggleView();
                c.DebugGoToDoor(-4);
                await Wait(0.5);
                c.DebugToggleDoor();
                await Wait(1.0);
                Log($"door {door} after second E: open={c.DebugDoorOpen(door)}");
            }
        }
        else Log("WARN: no house door found");

        // World map (M), opened through the real input action.
        for (var i = 0; i < 40 && !c.MapScreen.Ready; i++) await Wait(0.25);
        Log($"map ready={c.MapScreen.Ready}");
        Input.ParseInputEvent(new InputEventAction { Action = "map", Pressed = true });
        await Wait(0.5);
        Log($"map open after M: {c.MapScreen.IsOpen}");
        c.MapScreen.DebugView(1);
        await Wait(0.4);
        Shot("05m_mapa.png");
        c.MapScreen.DebugMarker(new Vector2(1800, 1750));
        c.MapScreen.DebugView(5);
        await Wait(0.4);
        Shot("05n_mapa_zoom.png");
        c.MapScreen.DebugView(2.2f, new Vector2(1200, 1300));
        await Wait(0.4);
        Shot("05o_mapa_marcador.png");
        Input.ParseInputEvent(new InputEventAction { Action = "map", Pressed = true });
        await Wait(0.3);
        Log($"map open after second M: {c.MapScreen.IsOpen}");
        await Wait(0.5);
        Shot("05o2_bussola_marcador.png");
        c.MapScreen.DebugMarker(null);

        // Night.
        c.OnClock(22.5f, "Clear");
        await Wait(1.0);
        Shot("06_night.png");
        await Wait(3.0);
        Log("perf: " + c.DebugSummary());
        c.OnClock(10f, "Clear");

        // Combat: starter kit, then the pistol at 6 m and the knife up close (the infected fight back).
        Log("starter: " + c.DebugInventoryList() + " | equipped " + c.DebugWeapon);
        // Weapon keys: 2 holsters the pistol already in hand, 2 again draws it; then it must show in the third-person hand.
        c.DrawSlot(2);
        await Wait(0.6);
        Log("key 2 (holster): equipped " + c.DebugWeapon);
        c.DrawSlot(2);
        await Wait(0.12);
        Shot("07a_drawing_pistol.png");
        await Wait(0.6);
        Log("key 2 (draw): equipped " + c.DebugWeapon);
        c.DebugTeleport(new Vector3(-950, 0, 700), 0);
        if (!c.Me!.ThirdPerson) c.Me.ToggleView();
        await Wait(1.5);
        Shot("07b_pistol_third_person.png");
        c.DebugForceAim = true;
        await Wait(0.8);
        Shot("07c_pistol_mirando_3p.png");
        c.Me.ToggleView();
        await Wait(0.8);
        Shot("07d_pistol_mirando_1p.png");
        c.DebugForceAim = false;
        await Wait(0.5);
        c.DrawSlot(3);
        await Wait(0.6);
        Log("key 3: equipped " + c.DebugWeapon);
        c.DrawSlot(2);
        await Wait(0.6);
        _server!.DebugHeal(1);
        async Task Fight(string label, float distance, int swings, double interval)
        {
            Log($"before {label}: " + _server.DebugState(1));
            for (var i = 0; i < swings; i++)
            {
                if (_server.DebugNearestZombie(c.Me!.GlobalPosition) is not { } zp) break;
                var away = (c.Me.GlobalPosition - zp) with { Y = 0 };
                var stand = zp + (away.Length() > 0.1f ? away.Normalized() : Vector3.Back) * distance;
                if (c.Me.GlobalPosition.DistanceTo(stand) > distance + 2) c.DebugTeleport(stand, 0);
                Log($"{label} swing {i} at {zp} me={c.Me.GlobalPosition}");
                c.DebugFaceAndAttack(zp);
                await Wait(interval);
                if (i == 4) Shot($"07_combat_{label}.png");
            }
            Log($"after {label}: " + _server.DebugState(1));
        }
        await Fight("pistol", 6f, 12, 0.35);
        c.DebugEquip("melee_knife");
        await Wait(0.5);
        Log("equipped " + c.DebugWeapon);
        _server.DebugHeal(1);
        // Controlled melee check: a fresh infected 1.3 m ahead, then knife swings at it.
        c.DebugTeleport(new Vector3(-100, 0, 230), 0);
        await Wait(1.0);
        if (_server.DebugZombieInFront(1, 1.3f) is { } target)
        {
            var before = _server.DebugZombieHits;
            for (var i = 0; i < 4; i++) { c.DebugFaceAndAttack(target); await Wait(0.5); }
            Log($"melee check: {_server.DebugZombieHits - before} hits out of 4 swings at 1.3 m");
            Shot("07_combat_knife_close.png");
        }
        // Close look at the infected models and the player character (third person).
        c.DebugTeleport(new Vector3(-130, 0, 240), 0);
        await Wait(1.0);
        _server.DebugZombieInFront(1, 4.5f);
        _server.DebugZombieInFront(1, 7f);
        c.Me!.ToggleView();
        await Wait(2.5);
        Shot("10_infected_close.png");
        c.Me.ToggleView();
        await Fight("knife", 1.3f, 20, 0.5);

        // Death: items go to a corpse; respawn with a fresh kit.
        _server.DebugInvincible(1, false);
        _server.DebugKill(1);
        await Wait(2.5);
        Shot("08_death.png");
        Log("after death: " + _server.DebugState(1) + " | " + c.DebugSummary());
        c.DebugRespawn();
        await Wait(2.0);
        Log("after respawn: " + _server.DebugState(1) + " | " + c.DebugSummary());

        // Multiplayer: give a second instance (--autojoin) time to connect.
        for (var i = 0; i < 40 && !c.DebugSummary().Contains("otherPlayers=1"); i++) await Wait(0.5);
        Log($"debug: {c.DebugSummary()}");
        Log("DONE");
        Quit();
    }
}
