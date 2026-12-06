using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Ashkarrow.Core;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.Net;

/// <summary>
/// Raiding with C4. A charge is pressed against whatever is in front of the player (a wall, the door, a safe) — it
/// takes <see cref="PlantSeconds"/> to set — and goes off <see cref="C4Fuse"/> later (3 minutes), with a blinking
/// light and a countdown on its timer. Against a base wall each blast adds one hit to that wall section; at the
/// base's <see cref="BasePrefabs.Spec.C4"/> hits the section is blown out and stays open until the owner repairs it
/// (/base reparar, concrete mix). The vault bunker (C4 = 0) shrugs it off. Safes take 1–4 charges and are then
/// cracked open for good. The bases also stand on the server as colliders, so the infected and bullets stop at them.
/// </summary>
public partial class ServerGame
{
    sealed class Charge
    {
        public int Id;
        public Vector3 Pos, Normal;
        public double At;
        public int By;
        public int Base;
        public string Cell = "";
        public Guid? Safe;
    }

    readonly List<Charge> _charges = new();
    int _nextCharge = 1;
    /// <summary>Fuse in seconds (tests shorten it).</summary>
    public double C4Fuse = 180;
    public const double PlantSeconds = 5;
    public int DebugDetonations;

    /// <summary>Charges a safe takes before it is cracked open.</summary>
    static int SafeCharges(StorageKind k) => k.Id switch { "stor_cofre_pequeno" => 1, "stor_cofre_medio" => 2, "stor_cofre_armas" => 3, _ => 4 };

    async Task PlantC4(ServerPlayer p, ItemDto item)
    {
        if (_world.InSafeZone(p.Pos)) { Notice(p, "Explosivos não podem ser usados na Zona Segura."); return; }
        var eye = p.Pos + Vector3.Up * (p.Prone ? 0.45f : p.Crouch ? 1.0f : 1.55f);
        var look = new Basis(Vector3.Up, p.Yaw) * new Basis(Vector3.Right, Mathf.Clamp(p.Pitch, -1.2f, 1.2f)) * Vector3.Forward;
        var space = GetWorld3D().DirectSpaceState;
        var q = PhysicsRayQueryParameters3D.Create(eye, eye + look * 2.2f, WorldGen.LayerWorld);
        q.Exclude = new Godot.Collections.Array<Rid> { p.Hitbox.GetRid() };
        var hit = space.IntersectRay(q);
        if (hit.Count == 0) { Notice(p, "Mire numa parede, porta ou cofre a até 2 m para instalar a C4."); return; }
        var at = (Vector3)hit["position"];
        var normal = ((Vector3)hit["normal"]).Normalized();
        var start = p.Pos;
        p.Busy = true;
        try
        {
            _net.RpcId(p.Peer, GameNet.MethodName.ConsumeStart, item.DefinitionId, PlantSeconds);
            await ToSignal(GetTree().CreateTimer(PlantSeconds), SceneTreeTimer.SignalName.Timeout);
            if (!_players.ContainsKey(p.Peer) || !p.Alive || p.Items.All(i => i.Id != item.Id)) return;
            if (p.Pos.DistanceTo(start) > 1.0f) { Notice(p, "Instalação cancelada: você se mexeu."); return; }
            await _api.Consume(BackendClient.NewOp(), item.Id, 1, p.CharacterId);
            var c = new Charge { Id = _nextCharge++, Pos = at + normal * 0.03f, Normal = normal, At = _now + C4Fuse, By = p.Peer };
            // What it is stuck to: a section of a base wall, and / or a safe.
            foreach (var b in Bases)
            {
                if (!BasePrefabs.All.TryGetValue(b.Prefab, out var spec)) continue;
                var local = BasePrefabs.Frame(b.Pos, b.Yaw).AffineInverse() * at;
                if (BasePrefabs.CellAt(spec, local, 0.35f) is { } cell) { c.Base = b.Id; c.Cell = cell.Key; break; }
            }
            var safe = Chests.Where(x => x.Spec.Safe).OrderBy(x => (x.Pos + Vector3.Up * x.Spec.TotalH / 2).DistanceTo(at)).FirstOrDefault();
            if (safe is not null && (safe.Pos + Vector3.Up * safe.Spec.TotalH / 2).DistanceTo(at) < Mathf.Max(safe.Spec.W, safe.Spec.TotalH) * 0.75f + 0.2f) c.Safe = safe.Id;
            _charges.Add(c);
            BroadcastCharges();
            Notice(p, $"C4 armada: explode em {C4Fuse / 60:0}:{C4Fuse % 60:00}. Afaste-se pelo menos 10 metros!");
            GD.Print($"[server] C4 #{c.Id} by {p.Name} at ({at.X:0.0},{at.Y:0.0},{at.Z:0.0}) base={c.Base} cell={c.Cell} safe={c.Safe}");
        }
        catch (BackendException e) { Notice(p, e.Message); }
        finally { p.Busy = false; }
        await RefreshInventory(p);
        SendInventory(p);
    }

    string ChargesJson() => JsonSerializer.Serialize(_charges.Select(c => new
    {
        id = c.Id, x = c.Pos.X, y = c.Pos.Y, z = c.Pos.Z, nx = c.Normal.X, ny = c.Normal.Y, nz = c.Normal.Z, left = Math.Max(0, c.At - _now),
    }), Json);

    void BroadcastCharges() => _net.Rpc(GameNet.MethodName.Charges, ChargesJson());
    void SendChargesTo(int peer) => _net.RpcId(peer, GameNet.MethodName.Charges, ChargesJson());

    void TickCharges()
    {
        if (_charges.Count == 0) return;
        foreach (var c in _charges.Where(c => c.At <= _now).ToList()) Detonate(c);
    }

    void Detonate(Charge c)
    {
        _charges.Remove(c);
        DebugDetonations++;
        _net.Rpc(GameNet.MethodName.Explode, 4, c.Pos, c.Id);
        _players.TryGetValue(c.By, out var by);
        Blast(c.Pos + c.Normal * 0.2f, 7f, 260f, by, -1);
        var b = Bases.FirstOrDefault(x => x.Id == c.Base);
        if (b is not null && BasePrefabs.All.TryGetValue(b.Prefab, out var spec) && !b.Breaches.Contains(c.Cell))
        {
            if (spec.C4 <= 0) NoticeNear(c.Pos, 45, $"A C4 explodiu sem nem arranhar o {spec.Name.Split(' ')[0].ToLowerInvariant()}: é à prova de explosivos. Só entra quem achar a porta aberta.");
            else
            {
                var hits = b.Hits.GetValueOrDefault(c.Cell) + 1;
                if (hits >= spec.C4) Breach(b, spec, c.Cell);
                else
                {
                    b.Hits[c.Cell] = hits;
                    NoticeNear(c.Pos, 40, $"Parede danificada: {hits} de {spec.C4} cargas de C4 neste ponto.");
                }
            }
            Save("bases-placed.json", Bases);
        }
        if (c.Safe is { } sid && Chests.FirstOrDefault(x => x.Id == sid) is { } chest && !chest.Broken)
        {
            chest.Blasts++;
            var need = SafeCharges(chest.Spec);
            if (chest.Blasts >= need)
            {
                chest.Broken = true;
                _chestOpen.Add(chest.Id);
                _net.Rpc(GameNet.MethodName.ChestState, chest.Id.ToString(), true);
                NoticeNear(c.Pos, 40, $"{chest.Spec.Name} arrombado pela explosão!");
            }
            else NoticeNear(c.Pos, 40, $"{chest.Spec.Name}: {chest.Blasts} de {need} cargas de C4.");
            Save("chests.json", Chests);
            BroadcastStructures();
        }
        BroadcastCharges();
    }

    /// <summary>The section is blown out: a hole a person walks through (or the door torn off its hinges).</summary>
    void Breach(PlacedBase b, BasePrefabs.Spec spec, string cell)
    {
        b.Breaches.Add(cell);
        b.Hits.Remove(cell);
        var door = BasePrefabs.DoorCellKey(spec);
        if (cell == door) _baseDoorOpen.Remove(b.Id);
        _baseBodiesFor = -1;
        BroadcastStructures();
        _net.Rpc(GameNet.MethodName.BaseBreach, b.Id, cell);
        var c = BasePrefabs.Cells(spec, int.Parse(cell.Split(':')[0])).First(x => x.Key == cell);
        NoticeNear(BasePrefabs.CellCenter(spec, b.Pos, b.Yaw, c), 60, cell == door ? $"A porta da base de {NameById(b.Owner)} foi arrancada pela explosão!" : $"A parede da base de {NameById(b.Owner)} foi arrombada!");
        GD.Print($"[server] base #{b.Id} breached at {cell}");
    }

    void NoticeNear(Vector3 at, float radius, string text)
    {
        foreach (var p in _players.Values.Where(p => p.Alive && p.Pos.DistanceTo(at) < radius)) Notice(p, text);
    }

    /// <summary>/base reparar: the owner rebuilds every blown-out section (4 concrete mixes each) and patches the damage.</summary>
    async Task RepairBase(ServerPlayer p)
    {
        var b = Bases.Where(x => x.Owner == p.GameId || p.IsAdmin).OrderBy(x => x.Pos.DistanceTo(p.Pos)).FirstOrDefault();
        if (b is null || b.Pos.DistanceTo(p.Pos) > 25) { Notice(p, "Fique perto da sua base (até 25 m) para repará-la."); return; }
        if (_charges.Any(c => c.Pos.DistanceTo(b.Pos) < 30)) { Notice(p, "Tem C4 armada na base. Espere explodir."); return; }
        if (b.Breaches.Count == 0 && b.Hits.Count == 0) { Notice(p, "A base não tem danos."); return; }
        var need = b.Breaches.Count * 4;
        if (need > 0 && !p.IsAdmin)
        {
            await RefreshInventory(p);
            var have = p.Items.Where(i => i.DefinitionId == "mat_concrete").Sum(i => i.Quantity);
            if (have < need) { Notice(p, $"Para tapar {b.Breaches.Count} buraco(s) precisa de {need} Mistura de concreto (você tem {have})."); return; }
            var left = need;
            foreach (var i in p.Items.Where(i => i.DefinitionId == "mat_concrete").ToList())
            {
                if (left <= 0) break;
                var take = Math.Min(left, i.Quantity);
                try { await _api.Consume(BackendClient.NewOp(), i.Id, take, p.CharacterId); left -= take; }
                catch (BackendException e) { Notice(p, e.Message); return; }
            }
            await RefreshInventory(p);
            SendInventory(p);
        }
        var holes = b.Breaches.Count;
        b.Breaches.Clear();
        b.Hits.Clear();
        _baseBodiesFor = -1;
        Save("bases-placed.json", Bases);
        BroadcastStructures();
        Notice(p, holes > 0 ? $"Base #{b.Id} reparada: {holes} buraco(s) fechados." : $"Base #{b.Id}: rachaduras reparadas.");
    }

    // ------------------------------------------------------------------ server-side colliders

    readonly Dictionary<int, (Node3D Body, Door? Door)> _baseBodies = new();
    int _baseBodiesFor = -1;

    /// <summary>Keeps a collider of every base (walls, breaches and the door) in the server's world.</summary>
    void SyncBaseBodies()
    {
        var version = Bases.Sum(b => b.Id * 31 + b.Breaches.Count * 7 + b.Prefab.Length) + Bases.Count * 100_003;
        if (version == _baseBodiesFor) return;
        _baseBodiesFor = version;
        foreach (var (body, door) in _baseBodies.Values) { body.QueueFree(); door?.QueueFree(); }
        _baseBodies.Clear();
        foreach (var b in Bases)
        {
            if (!BasePrefabs.All.TryGetValue(b.Prefab, out var spec)) continue;
            var body = BasePrefabs.Build(spec, b.Pos, b.Yaw, collision: true, visuals: false, breaches: b.Breaches);
            body.Name = $"ServerBase_{b.Id}";
            AddChild(body);
            Door? door = null;
            var doorCell = BasePrefabs.DoorCellKey(spec);
            if (!b.Breaches.Contains(doorCell))
            {
                door = Door.Create(new DoorDef(-1000 - b.Id, BasePrefabs.DoorHinge(spec, b.Pos, b.Yaw), BasePrefabs.DoorW, BasePrefabs.DoorH), visuals: false, collision: true);
                AddChild(door);
                door.SetOpen(_baseDoorOpen.Contains(b.Id), instant: true);
            }
            _baseBodies[b.Id] = (body, door);
        }
    }

    // ------------------------------------------------------------------ test hooks

    public int DebugChargeCount => _charges.Count;
    public (BasePrefabs.Spec Spec, Vector3 Pos, float Yaw)? DebugBaseInfo(int id) =>
        Bases.FirstOrDefault(b => b.Id == id) is { } b && BasePrefabs.All.TryGetValue(b.Prefab, out var s) ? (s, b.Pos, b.Yaw) : null;
    public string DebugBaseDamage(int id) => Bases.FirstOrDefault(b => b.Id == id) is { } b
        ? $"hits=[{string.Join(",", b.Hits.Select(kv => $"{kv.Key}={kv.Value}"))}] breaches=[{string.Join(",", b.Breaches)}]" : "(none)";
    public string DebugLastChargeTarget => _charges.Count == 0 ? "" : $"base={_charges[^1].Base} cell={_charges[^1].Cell} safe={_charges[^1].Safe}";
    public void DebugDetonateAll() { foreach (var c in _charges.ToList()) c.At = _now; }
    public bool DebugChestBroken(Guid id) => Chests.FirstOrDefault(c => c.Id == id)?.Broken ?? false;
    public async Task DebugRepair(int peer) { if (_players.TryGetValue(peer, out var p)) await RepairBase(p); }
}
