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
        _args = OS.GetCmdlineUserArgs();
        _backendUrl = Arg("--backend") ?? System.Environment.GetEnvironmentVariable("ASHKARROW_BACKEND") ?? _backendUrl;
        _serverKey = System.Environment.GetEnvironmentVariable("ASHKARROW_SERVER_KEY");
        var keyFile = Path.Combine(RepoRoot, "local", "dev-server-key.txt");
        if (string.IsNullOrEmpty(_serverKey) && File.Exists(keyFile)) _serverKey = File.ReadAllText(keyFile).Trim();

        _net = new GameNet { Name = "Net" };
        AddChild(_net);
        GetTree().AutoAcceptQuit = false;

        if (_args.Contains("--server")) { StartDedicated(); return; }
        _menuLayer = new CanvasLayer { Layer = 20 };
        AddChild(_menuLayer);
        if (_args.Contains("--autotest")) { _ = AutoTest(); return; }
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
        Key("jump", Godot.Key.Space); Key("sprint", Godot.Key.Shift); Key("crouch", Godot.Key.C); Key("interact", Godot.Key.E);
        Key("inventory", Godot.Key.Tab); Key("reload", Godot.Key.R); Key("toggle_view", Godot.Key.V); Key("chat", Godot.Key.Enter);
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
        _menu.OnHost = () => { var err = Host(); if (err is not null) _menu.SetStatus(err); };
        _menu.OnJoin = ip => Join(ip);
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
        _net.RpcId(1, GameNet.MethodName.Hello, _auth!.Token);
        return null;
    }

    void Join(string ip)
    {
        var peer = new ENetMultiplayerPeer();
        var err = peer.CreateClient(string.IsNullOrEmpty(ip) ? "127.0.0.1" : ip, MatchPort);
        if (err != Error.Ok) { _menu?.SetStatus($"Falha ao conectar: {err}"); return; }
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
        _net.RpcId(1, GameNet.MethodName.Hello, _auth!.Token);
    }

    void OnConnectionFailed()
    {
        Multiplayer.ConnectionFailed -= OnConnectionFailed;
        Multiplayer.MultiplayerPeer = null;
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
        _client = new ClientGame(_net) { OnLeave = () => LeaveMatch(""), OnDisconnected = reason => LeaveMatch(reason) };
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

        var err = Host();
        if (err is not null) { Log("FAIL host: " + err); Quit(); return; }
        for (var i = 0; i < 100 && _client is { Welcomed: false }; i++) await Wait(0.1);
        if (_client is not { Welcomed: true }) { Log("FAIL: no welcome"); Quit(); return; }
        var c = _client;
        c.DebugServerTeleport = pos => _server?.DebugTeleport(1, pos);
        await Wait(4.0);
        Shot("01_spawn.png");

        if (_args.Contains("--perfprobe"))
        {
            // Look across the forest and measure FPS with each feature switched off in turn.
            c.DebugTeleport(new Vector3(-20, 0, -120), 0.6f);
            await Wait(5.0);
            Log($"probe baseline fps={Engine.GetFramesPerSecond()} cpu_process_ms={Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:0.0} physics_ms={Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000:0.0}");
            foreach (var f in new[] { "volumetric", "ssao", "glow", "shadows", "grass", "vegetation", "terrain" })
            {
                c.DebugToggle(f, false);
                await Wait(2.5);
                Log($"probe without {f,-11} fps={Engine.GetFramesPerSecond()} {c.DebugSummary().Split(" fps=")[1]}");
                c.DebugToggle(f, true);
            }
            foreach (var f in new[] { "volumetric", "ssao", "glow", "shadows", "grass", "vegetation", "terrain" }) c.DebugToggle(f, false);
            await Wait(2.5);
            Log($"probe everything off fps={Engine.GetFramesPerSecond()} physics_ms={Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000:0.0}");
            Quit();
            return;
        }
        Log($"debug: {c.DebugSummary()}");

        // Loot: teleport next to a crate with items, open it, take the first item.
        if (c.DebugGoToLoot())
        {
            await Wait(1.0);
            c.DebugOpenNearest();
            await Wait(1.5);
            Shot("02_container.png");
            c.DebugTakeFirst();
            await Wait(1.5);
            Shot("03_after_take.png");
            c.InventoryScreen.Close();
        }
        else Log("WARN: no crate with loot found");

        // Third person in town.
        c.DebugTeleport(new Vector3(-110, 0, 58), 0);
        c.Me!.ToggleView();
        await Wait(1.5);
        Shot("04_town_third_person.png");
        await Wait(3.0);
        Log("perf: " + c.DebugSummary());
        c.Me.ToggleView();

        // Military base and the infected.
        c.DebugTeleport(new Vector3(150, 0, -85), 0);
        await Wait(3.0);
        Shot("05_military_base.png");
        await Wait(3.0);
        Log("perf: " + c.DebugSummary());

        // Night.
        c.OnClock(22.5f, "Clear");
        await Wait(1.0);
        Shot("06_night.png");
        await Wait(3.0);
        Log("perf: " + c.DebugSummary());
        c.OnClock(10f, "Clear");

        // Combat: fight the nearest infected with bare hands (they fight back).
        Log("before combat: " + _server!.DebugState(1));
        for (var i = 0; i < 40; i++)
        {
            if (_server.DebugNearestZombie(c.Me.GlobalPosition) is not { } zp) break;
            var away = (c.Me.GlobalPosition - zp) with { Y = 0 };
            var stand = zp + (away.Length() > 0.1f ? away.Normalized() : Vector3.Back) * 1.4f;
            if (c.Me.GlobalPosition.DistanceTo(stand) > 3) c.DebugTeleport(stand, 0);
            c.DebugFaceAndAttack(zp);
            await Wait(0.55);
            if (i == 6) Shot("07_combat.png");
        }
        Log("after combat: " + _server.DebugState(1));

        // Death: items go to a corpse; respawn with a fresh kit.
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
