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
        Graphics.Load();
        Graphics.ApplyViewport(GetViewport());
        Graphics.Changed += () => Graphics.ApplyViewport(GetViewport());
        _menuLayer = new CanvasLayer { Layer = 20 };
        AddChild(_menuLayer);
        var overlay = new CanvasLayer { Layer = 30 };
        AddChild(overlay);
        overlay.AddChild(new FpsCounter());
        if (_args.Contains("--autotest")) { _ = AutoTestSafe(); return; }
        if (_args.Contains("--autojoin")) { _ = AutoJoin(); return; }
        ShowMenu();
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
        Key("weapon_1", Godot.Key.Key1); Key("weapon_2", Godot.Key.Key2); Key("weapon_3", Godot.Key.Key3); Key("holster", Godot.Key.X); Key("map", Godot.Key.M);
        Mouse("fire", MouseButton.Left); Mouse("aim", MouseButton.Right);
    }

    // ------------------------------------------------------------------ menu

    void ShowMenu(string status = "")
    {
        Input.MouseMode = Input.MouseModeEnum.Visible;
        _menu = new MainMenu { Theme = Ui.CreateTheme(), BackendUrl = _backendUrl, LastUser = LoadLastUser() };
        _menuLayer.AddChild(_menu);
        _menu.SetStatus(status);
        if (_auth is not null) _menu.ShowPlay(_auth.Username, !string.IsNullOrEmpty(_serverKey));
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
        _net.RpcId(1, GameNet.MethodName.Hello, _auth!.Token, CharacterChoice.Saved ?? "");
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
        _net.RpcId(1, GameNet.MethodName.Hello, _auth!.Token, CharacterChoice.Saved ?? "");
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
        _menu!.ShowPlay(_auth.Username, true);
        _menu.SelectCharacter("m_leonard");
        await Wait(2.0);
        Shot("00b_character_male.png");
        _menu.SelectCharacter("f_kate");
        await Wait(2.0);
        Shot("00c_character_female.png");

        var err = Host();
        CharacterChoice.Saved = previousChoice;   // the test must not change the player's own pick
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
                foreach (var (file, pos, yaw, look) in new[]
                         {
                             ("fv_a_encosta.png", new Vector3(fq.X, 0, fq.Z + fq.R + 30), 0f, -0.15f),
                             ("fv_b_beco.png", new Vector3(fq.X - 24, 0, fq.Z + 30), 0f, 0f),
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
                // Walk the busiest places and sample frame rate and memory: memory must not keep climbing.
                var spots = new[] { new Vector3(fq.X, 0, fq.Z), new Vector3(950, 0, 1100), new Vector3(-300, 0, 900), new Vector3(-350, 0, -540), new Vector3(1850, 0, -640) };
                for (var round = 0; round < 3; round++)
                    foreach (var s in spots)
                    {
                        cq.DebugTeleport(s, round * 1.3f);
                        await Wait(5.0);
                        Log($"perf r{round} {s}: fps={Engine.GetFramesPerSecond()} frame={Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:0.0}ms {cq.DebugSummary()} {Mem()}");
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
            Log($"probe baseline fps={Engine.GetFramesPerSecond()} vsync={DisplayServer.WindowGetVsyncMode()} mode={DisplayServer.WindowGetMode()} gpu={RenderingServer.GetVideoAdapterName()} size={GetViewport().GetVisibleRect().Size} cpu_process_ms={Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:0.0} physics_ms={Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000:0.0} active={Performance.GetMonitor(Performance.Monitor.Physics3DActiveObjects)} pairs={Performance.GetMonitor(Performance.Monitor.Physics3DCollisionPairs)} islands={Performance.GetMonitor(Performance.Monitor.Physics3DIslandCount)} static={OS.GetStaticMemoryUsage() / 1048576}MB");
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
        c.DebugTeleport(new Vector3(sz.X - 16, 0, sz.Z + 2.5f), 0);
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
        foreach (var (sign, idx, file) in new[] { ("POLÍCIA", 1, "05e_delegacia.png"), ("HOSPITAL", 1, "05f_hospital.png"), ("MERCADO", 0, "05g_mercado.png"), ("PREFEITURA", 0, "05h_prefeitura.png") })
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
