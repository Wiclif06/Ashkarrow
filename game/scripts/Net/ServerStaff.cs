using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.Net;

/// <summary>A drivable vehicle as the server knows it: where it is and who drives it (0 = nobody).</summary>
public class ServerVehicle
{
    public int Id;
    public string Type = "Sedan";
    public Color Paint;
    public Vector3 Pos;
    public Quaternion Rot = Quaternion.Identity;
    public Vector3 Vel;
    public int Driver;
    /// <summary>Engine damage 0–1: smoke from 0.5, dead at 1. Only a repair kit brings it back to 0.</summary>
    public float Damage;
    /// <summary>Blew up: a charred wreck that cannot be driven.</summary>
    public bool Burnt;
    /// <summary>Litres in the tank, burnt as it moves (see VehicleSpecs.Fuel); the last value sent to the clients.</summary>
    public float Fuel, FuelSent = -1;
    public double LastMove;
}

/// <summary>
/// The Owner's in-game staff panel (/painelstaff) and the drivable vehicles it spawns.
/// Every request is checked here (Owner role from the backend login) and again by the backend for the actions it stores.
/// </summary>
public partial class ServerGame
{
    readonly Dictionary<int, ServerVehicle> _vehicles = new();
    int _nextVehicleId = 1;
    HashSet<string>? _ipBans;
    List<ItemDefinitionDto>? _itemDefsCache;

    static string IpBanFile => ProjectSettings.GlobalizePath("res://").TrimEnd('/') + "/../local/ip-bans.txt";

    HashSet<string> IpBans
    {
        get
        {
            if (_ipBans is not null) return _ipBans;
            _ipBans = new HashSet<string>();
            try { if (File.Exists(IpBanFile)) foreach (var l in File.ReadAllLines(IpBanFile)) if (l.Trim() is { Length: > 0 } ip && !ip.StartsWith('#')) _ipBans.Add(ip.Split(' ')[0]); }
            catch (Exception e) { GD.PushWarning("[staff] ip-bans: " + e.Message); }
            return _ipBans;
        }
    }

    void SaveIpBans()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IpBanFile)!);
            File.WriteAllLines(IpBanFile, IpBans.Order());
        }
        catch (Exception e) { GD.PushWarning("[staff] ip-bans: " + e.Message); }
    }

    /// <summary>Remote address of a peer ("local" for the host's own player).</summary>
    string PeerIp(int peer) =>
        peer == _net.Multiplayer.GetUniqueId() ? "local"
        : (_net.Multiplayer.MultiplayerPeer as ENetMultiplayerPeer)?.GetPeer(peer)?.GetRemoteAddress() ?? "?";

    /// <summary>Checked on every connection before the login is validated.</summary>
    public bool IpBanned(int peer) => PeerIp(peer) is var ip && ip != "local" && IpBans.Contains(ip);

    public static bool IsOwner(ServerPlayer p) => p.Role == "Owner";

    readonly Dictionary<int, double> _lastStaffVehicle = new();

    public async void OnStaff(int peer, string json)
    {
        if (!_players.TryGetValue(peer, out var me)) return;
        if (!IsOwner(me)) { Notice(me, "Você não tem permissão para o painel staff."); return; }
        JsonElement r;
        try { r = JsonDocument.Parse(json).RootElement; } catch { return; }
        string S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        int I(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
        double D(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        var action = S("a");
        GD.Print($"[staff] {me.Name}: {action}");
        var target = _players.GetValueOrDefault(I("peer"));
        string Reason(string fallback) => S("reason") is { Length: > 0 } t ? t : fallback;
        try
        {
            switch (action)
            {
                case "open": break;
                case "kick":
                    if (target is null || target == me) break;
                    KickPeer(target, "Expulso pela staff: " + Reason("sem motivo"));
                    Notice(me, $"{target.Name} foi expulso.");
                    break;
                case "ban":
                case "ipban":
                    if (target is null || target == me) break;
                    var hours = D("hours");
                    await _api.StaffBan(me.AccountId, target.AccountId, Reason("banido pela staff"), hours > 0 ? hours : null);
                    if (action == "ipban" && PeerIp(target.Peer) is var ip && ip is not ("local" or "?"))
                    {
                        IpBans.Add(ip);
                        SaveIpBans();
                    }
                    KickPeer(target, "Banido: " + Reason("banido pela staff"));
                    Notice(me, action == "ipban" ? $"{target.Name} banido (conta e IP)." : $"{target.Name} banido{(hours > 0 ? $" por {hours:0} h" : " permanentemente")}.");
                    break;
                case "unban":
                    await _api.StaffUnban(me.AccountId, S("name"));
                    Notice(me, $"{S("name")} desbanido.");
                    break;
                case "unbanip":
                    if (IpBans.Remove(S("ip"))) SaveIpBans();
                    Notice(me, $"IP {S("ip")} liberado.");
                    break;
                case "warn":
                    if (target is null) break;
                    _net.RpcId(target.Peer, GameNet.MethodName.Announcement, "STAFF", "AVISO: " + Reason("respeite as regras do servidor"));
                    Notice(me, $"Aviso enviado para {target.Name}.");
                    break;
                case "kill":
                    if (target is null || !target.Alive) break;
                    target.Invincible = false;
                    await Die(target, "Morto pela staff.", null);
                    Notice(me, $"{target.Name} foi morto.");
                    break;
                case "god":
                    if (target is null) break;
                    target.Invincible = !target.Invincible;
                    SendPrivate(target);
                    Notice(me, $"God {(target.Invincible ? "ligado" : "desligado")} em {target.Name}.");
                    break;
                case "heal":
                    if (target is null || !target.Alive) break;
                    target.Health = target.Hunger = target.Thirst = target.Energy = target.Stamina = 100;
                    target.Bleeding = 0; target.Infection = 0; target.LegFracture = target.ArmFracture = false;
                    SendPrivate(target);
                    Notice(me, $"{target.Name} curado.");
                    break;
                case "tpto":
                    if (target is null || target == me) break;
                    StaffTeleport(me, target.Pos + new Vector3(1.5f, 0.2f, 0));
                    break;
                case "bring":
                    if (target is null || target == me) break;
                    StaffTeleport(target, me.Pos + new Vector3(1.5f, 0.2f, 0));
                    break;
                case "restart":
                    StaffRestart(me, Math.Clamp(I("seconds"), 5, 600));
                    break;
                case "give":
                    var qty = Math.Clamp(I("qty"), 1, 1000);
                    await _api.StaffGive(me.AccountId, S("def"), qty);
                    await RefreshInventory(me);
                    SendInventory(me);
                    SendPrivate(me);
                    Notice(me, $"Recebido: {qty}× {S("def")}.");
                    break;
                case "baseclaim":
                    await _api.StaffClaimBase(me.AccountId, S("name") is { Length: > 0 } bn ? bn : $"Base de {me.Name}", BaseVec(me.Pos));
                    Notice(me, "Base criada aqui.");
                    break;
                case "basedelete":
                    var here = (await _api.StaffBases()).Where(b => BaseDist(b, me.Pos) <= b.Radius).OrderBy(b => BaseDist(b, me.Pos)).FirstOrDefault();
                    if (here is null) { Notice(me, "Você não está dentro de nenhuma base."); break; }
                    await _api.StaffDeleteBase(me.AccountId, here.Id);
                    Notice(me, $"Base \"{here.Name}\" excluída.");
                    break;
                case "vehicle":
                    // A double click (or a repeated request) must not stack two cars on the same spot.
                    if (_lastStaffVehicle.TryGetValue(peer, out var lastAt) && _now - lastAt < 1.0) break;
                    _lastStaffVehicle[peer] = _now;
                    var type = VehicleSpecs.All.ContainsKey(S("type")) ? S("type") : "Sedan";
                    var fwd = -new Basis(Vector3.Up, me.Yaw).Z;
                    var at = me.Pos + fwd * 4.2f;
                    at = SafeGround(at.X, at.Z) + Vector3.Up * 0.05f;
                    await _api.StaffVehicle(me.AccountId, type, new Vec3(at.X, at.Y, at.Z), me.Yaw);
                    SpawnVehicle(type, at, me.Yaw + Mathf.Pi);   // facing the way you look
                    Notice(me, $"{VehicleSpecs.All[type].Name} criado. Chegue perto e aperte F para dirigir.");
                    break;
                case "baseprefab":
                    if (I("owner") <= 0) { Notice(me, "Informe o ID do dono da base."); break; }
                    PlaceBase(me, S("prefab"), I("owner"));
                    break;
                case "baseprefabremove":
                    RemoveNearestBase(me);
                    break;
                case "weather":
                    _wxForced = S("mode") is { Length: > 0 } wm && wm != "auto" ? wm : null;
                    _nextClock = 0;
                    Notice(me, _wxForced is null ? "Clima automático." : $"Clima: {S("label")}.");
                    break;
                case "time":
                    _staffClock = true;
                    _hour = (float)Math.Clamp(D("hour"), 0, 23.99);
                    _nextClock = 0;
                    Notice(me, $"Hora: {(int)_hour:00}:{(int)(_hour % 1 * 60):00}.");
                    break;
                case "timefreeze":
                    _staffClock = true;
                    _timeFrozen = !_timeFrozen;
                    Notice(me, _timeFrozen ? "Relógio parado." : "Relógio andando.");
                    break;
                case "vehicleremove":
                    var nearest = _vehicles.Values.Where(v => v.Driver == 0).OrderBy(v => v.Pos.DistanceTo(me.Pos)).FirstOrDefault();
                    if (nearest is null || nearest.Pos.DistanceTo(me.Pos) > 15) { Notice(me, "Nenhum veículo livre a 15 m."); break; }
                    _vehicles.Remove(nearest.Id);
                    _net.Rpc(GameNet.MethodName.VehicleRemoved, nearest.Id);
                    Notice(me, "Veículo removido.");
                    break;
                default: return;
            }
        }
        catch (BackendException e) { Notice(me, "Falhou: " + e.Message); }
        await SendStaffData(me);
    }

    // The backend measures bases on its X/Y plane: the world's X/Z go there, height in Z.
    static Vec3 BaseVec(Vector3 p) => new(p.X, p.Z, p.Y);
    static double BaseDist(StaffBaseDto b, Vector3 p) => Math.Sqrt(Math.Pow(b.Position.X - p.X, 2) + Math.Pow(b.Position.Y - p.Z, 2));

    async Task SendStaffData(ServerPlayer me)
    {
        _itemDefsCache ??= await _api.ItemDefinitions();
        List<StaffBanDto> bans = [];
        List<StaffBaseDto> bases = [];
        try { bans = await _api.StaffBans(); bases = await _api.StaffBases(); }
        catch (BackendException e) { GD.PushWarning("[staff] " + e.Message); }
        var data = new
        {
            players = _players.Values.OrderBy(p => p.Name).Select(p => new
            {
                peer = p.Peer, id = p.GameId, name = p.Name, role = p.Role, hp = Math.Round(p.Health), alive = p.Alive, god = p.Invincible, ip = PeerIp(p.Peer),
                dist = Math.Round(p.Pos.DistanceTo(me.Pos)),
            }),
            bans = bans.Select(b => new { name = b.Username, reason = b.Reason, until = b.ExpiresAt?.ToLocalTime().ToString("dd/MM HH:mm") ?? "permanente" }),
            ipbans = IpBans.Order(),
            items = _itemDefsCache.OrderBy(d => d.Category).ThenBy(d => d.Name).Select(d => new { id = d.Id, name = d.Name, cat = d.Category, rarity = d.Rarity }),
            bases = bases.OrderBy(b => BaseDist(b, me.Pos)).Take(30).Select(b => new
            {
                name = b.Name, owner = b.Owner ?? "—", dist = Math.Round(BaseDist(b, me.Pos)), inside = BaseDist(b, me.Pos) <= b.Radius,
            }),
            vehicles = VehicleSpecs.All.Select(v => new { type = v.Key, name = v.Value.Name }),
            prefabs = Ashkarrow.World.BasePrefabs.All.Values.Select(b => new { id = b.Id, name = b.Name, size = b.Size, w = b.W, d = b.D }),
            placed = Bases.OrderBy(b => b.Pos.DistanceTo(me.Pos)).Take(30).Select(b => new { id = b.Id, name = Ashkarrow.World.BasePrefabs.All.GetValueOrDefault(b.Prefab)?.Name ?? b.Prefab, owner = b.Owner, ownerName = NameById(b.Owner), dist = Math.Round(b.Pos.DistanceTo(me.Pos)), code = b.CodeHash is not null }),
            weather = CurrentWeather, hour = Math.Round(_hour, 2), frozen = _timeFrozen, night = IsNight, nightZombies = _nightZombies.Count,
            nearVehicles = _vehicles.Values.Count(v => v.Pos.DistanceTo(me.Pos) < 15),
        };
        _net.RpcId(me.Peer, GameNet.MethodName.StaffData, JsonSerializer.Serialize(data, Json));
    }

    void KickPeer(ServerPlayer p, string reason)
    {
        _net.RpcId(p.Peer, GameNet.MethodName.Kicked, reason);
        var peer = p.Peer;
        if (peer != _net.Multiplayer.GetUniqueId())
            GetTree().CreateTimer(0.5).Timeout += () => (_net.Multiplayer.MultiplayerPeer as ENetMultiplayerPeer)?.DisconnectPeer(peer);
    }

    void StaffTeleport(ServerPlayer p, Vector3 d)
    {
        p.Pos = d;
        p.TeleportGraceUntil = _now + 5;
        p.PendingTeleport = d; p.PendingTeleportUntil = _now + 20;
        p.JumpedSinceSave = true;
        p.Hitbox.GlobalPosition = d;
        _net.RpcId(p.Peer, GameNet.MethodName.Correct, d);
    }

    bool _restarting;

    /// <summary>
    /// Server restart: a countdown for everybody, then every player is saved and the server starts again with the same
    /// command line. On a listen server (the host plays on the same process) it only saves, since closing it would close the game.
    /// </summary>
    async void StaffRestart(ServerPlayer me, int seconds)
    {
        if (_restarting) { Notice(me, "Um reinício já está em andamento."); return; }
        _restarting = true;
        var dedicated = OS.GetCmdlineUserArgs().Contains("--server");
        for (var left = seconds; left > 0; left--)
        {
            if (left == seconds || left % 60 == 0 || left is 30 or 10 or 5 or 3 or 2 or 1)
                _net.Rpc(GameNet.MethodName.Announcement, "SERVIDOR", $"Reinício em {left} s — procure um lugar seguro.");
            await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
        }
        foreach (var p in _players.Values.ToList())
            try { await SaveState(p, force: true); } catch (BackendException) { }
        if (!dedicated)
        {
            _restarting = false;
            _net.Rpc(GameNet.MethodName.Announcement, "SERVIDOR", "Todos foram salvos. (Reinício completo só no servidor dedicado.)");
            return;
        }
        foreach (var p in _players.Values.ToList()) KickPeer(p, "Servidor reiniciando — entre de novo em alguns segundos.");
        await ToSignal(GetTree().CreateTimer(1.5), SceneTreeTimer.SignalName.Timeout);
        var args = OS.GetCmdlineArgs().ToList();
        args.Add("--");
        args.AddRange(OS.GetCmdlineUserArgs());
        OS.CreateProcess(OS.GetExecutablePath(), args.ToArray());
        GetTree().Quit();
    }

    // ------------------------------------------------------------------ vehicles

    static readonly Color[] CarPaints =
    [
        new(0.75f, 0.76f, 0.78f), new(0.1f, 0.1f, 0.11f), new(0.92f, 0.92f, 0.9f), new(0.55f, 0.06f, 0.06f),
        new(0.1f, 0.2f, 0.45f), new(0.25f, 0.3f, 0.22f), new(0.45f, 0.42f, 0.38f),
    ];

    ServerVehicle SpawnVehicle(string type, Vector3 pos, float yaw)
    {
        var v = new ServerVehicle
        {
            Id = _nextVehicleId++, Type = type, Pos = pos, Rot = new Quaternion(Vector3.Up, yaw),
            Paint = VehicleSpecs.Get(type).Kind == "car" && type != "ArmoredCarrier" ? CarPaints[_rng.RandiRange(0, CarPaints.Length - 1)] : VehicleSpecs.Get(type).Paint,
        };
        _vehicles[v.Id] = v;
        // Found with a third to three quarters of a tank.
        v.Fuel = VehicleSpecs.Fuel(type).TankL * _rng.RandfRange(0.35f, 0.75f);
        _net.Rpc(GameNet.MethodName.VehicleSpawned, v.Id, v.Type, v.Pos, v.Rot, v.Paint);
        SendFuel(v);
        return v;
    }

    /// <summary>Newcomers get every vehicle (and who drives it) right after the welcome.</summary>
    void SendVehiclesTo(int peer)
    {
        foreach (var v in _vehicles.Values)
        {
            _net.RpcId(peer, GameNet.MethodName.VehicleSpawned, v.Id, v.Type, v.Pos, v.Rot, v.Paint);
            if (v.Driver != 0) _net.RpcId(peer, GameNet.MethodName.VehicleDriver, v.Id, v.Driver);
            if (v.Damage > 0) _net.RpcId(peer, GameNet.MethodName.VehicleDamage, v.Id, v.Damage);
            if (v.Burnt) _net.RpcId(peer, GameNet.MethodName.VehicleBurnt, v.Id);
            _net.RpcId(peer, GameNet.MethodName.VehicleFuel, v.Id, v.Fuel);
        }
    }

    void SendFuel(ServerVehicle v)
    {
        v.FuelSent = v.Fuel;
        _net.Rpc(GameNet.MethodName.VehicleFuel, v.Id, v.Fuel);
    }

    /// <summary>
    /// Burns fuel for a driver's position update: litres per 100 km for the distance covered, plus idling while it
    /// moves at all. Tells everyone every quarter litre, and the driver when it is low or runs dry.
    /// </summary>
    void BurnFuel(ServerVehicle v, ServerPlayer driver, float dist)
    {
        var (tank, per100, idle) = VehicleSpecs.Fuel(v.Type);
        var dt = (float)Math.Clamp(_now - v.LastMove, 0, 1);
        v.LastMove = _now;
        if (v.Fuel <= 0 || dist < 0.02f) return;
        var before = v.Fuel;
        v.Fuel = Mathf.Max(0, v.Fuel - dist / 1000f * per100 / 100f - idle * dt / 3600f);
        if (before >= tank * 0.12f && v.Fuel < tank * 0.12f) Notice(driver, "Combustível na reserva.");
        if (v.Fuel == 0) Notice(driver, "O combustível acabou!");
        if (v.Fuel == 0 || Mathf.Abs(v.FuelSent - v.Fuel) >= 0.25f) SendFuel(v);
    }

    /// <summary>Fuel can: 20 litres into the nearest vehicle (up to 6 m away, stopped), takes a few seconds.</summary>
    async Task RefuelVehicle(ServerPlayer p, ItemDto can)
    {
        var v = _vehicles.Values.Where(x => !x.Burnt && x.Pos.DistanceTo(p.Pos) < 6f && x.Vel.Length() < 1f).OrderBy(x => x.Pos.DistanceTo(p.Pos)).FirstOrDefault();
        if (v is null) { Notice(p, "Nenhum veículo parado por perto (chegue a até 6 m)."); return; }
        var tank = VehicleSpecs.Fuel(v.Type).TankL;
        if (v.Fuel >= tank - 0.5f) { Notice(p, "O tanque já está cheio."); return; }
        p.Busy = true;
        try
        {
            const double seconds = 6;
            _net.RpcId(p.Peer, GameNet.MethodName.ConsumeStart, can.DefinitionId, seconds);
            await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
            if (!_players.ContainsKey(p.Peer) || !p.Alive || p.Items.All(i => i.Id != can.Id) || !_vehicles.ContainsKey(v.Id)) return;
            await _api.Consume(BackendClient.NewOp(), can.Id, 1, p.CharacterId);
            v.Fuel = Mathf.Min(tank, v.Fuel + 20);
            SendFuel(v);
            Notice(p, $"{VehicleSpecs.Get(v.Type).Name}: {v.Fuel:0} de {tank:0} litros.");
        }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
        await RefreshInventory(p);
        SendInventory(p);
    }

    /// <summary>Adds engine damage, tells everyone (smoke) and warns the driver when it starts smoking or dies.</summary>
    void DamageVehicle(ServerVehicle v, float amount)
    {
        if (amount <= 0 || v.Burnt) return;
        var before = v.Damage;
        v.Damage = Mathf.Min(ExplodeAt, v.Damage + amount);
        if (v.Damage >= ExplodeAt) { ExplodeVehicle(v); return; }
        _net.Rpc(GameNet.MethodName.VehicleDamage, v.Id, v.Damage);
        if (v.Driver != 0 && _players.TryGetValue(v.Driver, out var d))
        {
            if (before < BurnAt && v.Damage >= BurnAt) Notice(d, "FOGO NO MOTOR! Saia do veículo antes que exploda!");
            else if (before < 1 && v.Damage >= 1) Notice(d, "O motor morreu! Só um kit de reparo resolve.");
            else if (before < 0.5f && v.Damage >= 0.5f) Notice(d, "O motor está fumaçando — use um kit de reparo.");
        }
    }

    /// <summary>The driver's machine felt a hard hit: the change of speed (m/s) becomes engine damage.</summary>
    public void OnVehicleCrash(int peer, int id, float dv)
    {
        if (!_players.TryGetValue(peer, out var p) || p.Vehicle != id || !_vehicles.TryGetValue(id, out var v) || v.Driver != peer) return;
        dv = Mathf.Clamp(dv, 0, 60);
        var spec = VehicleSpecs.Get(v.Type);
        var k = spec.Type == "ArmoredCarrier" ? 0.3f : spec.Kind == "bike" ? 1.2f : 1f;
        DamageVehicle(v, Mathf.Max(0, dv - 9f) / 14f * k);
    }

    /// <summary>
    /// Bullet against the vehicles' boxes (oriented by their rotation). Returns the nearest hit closer than maxT and
    /// whether it struck the front, where the engine is.
    /// </summary>
    (ServerVehicle V, float T, bool Front)? RayVehicle(Vector3 origin, Vector3 dir, float maxT)
    {
        (ServerVehicle, float, bool)? best = null;
        foreach (var v in _vehicles.Values)
        {
            if (v.Pos.DistanceTo(origin) > maxT + 12) continue;
            var spec = VehicleSpecs.Get(v.Type);
            var l = spec.L;
            var (min, max) = spec.Kind switch
            {
                "bike" => (new Vector3(-0.32f, 0.3f, -l.Length / 2), new Vector3(0.32f, 1.15f, l.Length / 2)),
                "heli" => (new Vector3(-0.9f, 0.5f, -1.9f), new Vector3(0.9f, 2.6f, 2.2f)),
                _ => (new Vector3(-l.Width / 2, l.WheelRadius * 0.6f, -l.Length / 2), new Vector3(l.Width / 2, l.Height, l.Length / 2)),
            };
            var inv = v.Rot.Inverse();
            var o = inv * (origin - v.Pos);
            var d = inv * dir;
            float t0 = 0, t1 = maxT;
            var miss = false;
            for (var a = 0; a < 3 && !miss; a++)
            {
                if (Mathf.Abs(d[a]) < 1e-6f) { if (o[a] < min[a] || o[a] > max[a]) miss = true; continue; }
                var ta = (min[a] - o[a]) / d[a];
                var tb = (max[a] - o[a]) / d[a];
                if (ta > tb) (ta, tb) = (tb, ta);
                t0 = Mathf.Max(t0, ta);
                t1 = Mathf.Min(t1, tb);
                if (t0 > t1) miss = true;
            }
            if (miss || (best is { } b && b.Item2 <= t0)) continue;
            var hz = (o + d * t0).Z;
            var front = spec.Kind switch { "bike" => hz > -0.35f, "heli" => hz > 0.3f, _ => hz > l.Length / 2 - (spec.Type == "ArmoredCarrier" ? 1.7f : 1.4f) };
            best = (v, t0, front);
        }
        return best;
    }

    /// <summary>Repair kit: fixes the engine of the nearest damaged vehicle nobody is driving.</summary>
    async Task RepairVehicle(ServerPlayer p, ItemDto kit)
    {
        var v = _vehicles.Values.Where(x => x.Damage > 0 && x.Driver == 0 && x.Pos.DistanceTo(p.Pos) < 6f).OrderBy(x => x.Pos.DistanceTo(p.Pos)).FirstOrDefault();
        if (v is null) { Notice(p, "Nenhum veículo danificado por perto (chegue a até 6 m, com ele parado)."); return; }
        p.Busy = true;
        try
        {
            const double seconds = 8;
            _net.RpcId(p.Peer, GameNet.MethodName.ConsumeStart, kit.DefinitionId, seconds);
            await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
            if (!_players.ContainsKey(p.Peer) || !p.Alive || p.Items.All(i => i.Id != kit.Id) || !_vehicles.ContainsKey(v.Id)) return;
            await _api.Consume(BackendClient.NewOp(), kit.Id, 1, p.CharacterId);
            v.Damage = 0;
            _net.Rpc(GameNet.MethodName.VehicleDamage, v.Id, 0f);
            Notice(p, $"{VehicleSpecs.Get(v.Type).Name} reparado. O motor está como novo.");
        }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
        await RefreshInventory(p);
        SendInventory(p);
    }

    public int DebugSpawnVehicle(string type, Vector3 pos, float yaw) => SpawnVehicle(type, pos, yaw).Id;

    public bool DebugDamageVehicle(int id, float amount)
    {
        if (!_vehicles.TryGetValue(id, out var v)) return false;
        DamageVehicle(v, amount);
        return true;
    }

    public float DebugVehicleFuel(int id) => _vehicles.TryGetValue(id, out var v) ? v.Fuel : -1;
    public void DebugSetFuel(int id, float litres) { if (_vehicles.TryGetValue(id, out var v)) { v.Fuel = litres; SendFuel(v); } }
    public float DebugVehicleDamage(int id) => _vehicles.TryGetValue(id, out var v) ? v.Damage : -1;

    public void OnEnterVehicle(int peer, int id)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || p.Vehicle != 0) return;
        if (!_vehicles.TryGetValue(id, out var v) || v.Driver != 0 || v.Burnt || v.Pos.DistanceTo(p.Pos) > 7.5f) return;
        v.Driver = peer;
        p.Vehicle = id;
        GD.Print($"[server] {p.Name} drives vehicle {id}");
        _net.Rpc(GameNet.MethodName.VehicleDriver, id, peer);
    }

    public void OnExitVehicle(int peer)
    {
        if (!_players.TryGetValue(peer, out var p) || p.Vehicle == 0) return;
        ReleaseVehicle(p);
    }

    void ReleaseVehicle(ServerPlayer p)
    {
        if (_vehicles.TryGetValue(p.Vehicle, out var v) && v.Driver == p.Peer)
        {
            v.Driver = 0;
            v.Vel = Vector3.Zero;
            _net.Rpc(GameNet.MethodName.VehicleDriver, v.Id, 0);
        }
        p.Vehicle = 0;
        p.TeleportGraceUntil = Math.Max(p.TeleportGraceUntil, _now + 2);
    }

    public void OnVehicleMove(int peer, int id, Vector3 pos, Quaternion rot, Vector3 vel)
    {
        if (!_players.TryGetValue(peer, out var p) || p.Vehicle != id || !_vehicles.TryGetValue(id, out var v) || v.Driver != peer) return;
        // Cars are fast but not teleports: past 70 m/s the update is ignored.
        if (pos.DistanceTo(v.Pos) > 70 * 0.5f + 5) return;
        BurnFuel(v, p, pos.DistanceTo(v.Pos));
        v.Pos = pos; v.Rot = rot.Normalized(); v.Vel = vel;
        p.JumpedSinceSave = true;   // the backend's walking-speed check does not apply in a car
    }

    void BroadcastVehicles()
    {
        if (_vehicles.Count == 0) return;
        var vs = _vehicles.Values.ToList();
        var ids = new int[vs.Count];
        var data = new float[vs.Count * 10];
        for (var i = 0; i < vs.Count; i++)
        {
            var v = vs[i];
            ids[i] = v.Id;
            data[i * 10] = v.Pos.X; data[i * 10 + 1] = v.Pos.Y; data[i * 10 + 2] = v.Pos.Z;
            data[i * 10 + 3] = v.Rot.X; data[i * 10 + 4] = v.Rot.Y; data[i * 10 + 5] = v.Rot.Z; data[i * 10 + 6] = v.Rot.W;
            data[i * 10 + 7] = v.Vel.X; data[i * 10 + 8] = v.Vel.Y; data[i * 10 + 9] = v.Vel.Z;
        }
        _net.Rpc(GameNet.MethodName.VehicleStates, ids, data);
    }
}
