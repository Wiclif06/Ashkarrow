using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Ashkarrow.Core;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.Net;

/// <summary>
/// Player bases and storage chests.
/// Bases: the staff place one of the five buildings (<see cref="BasePrefabs"/>) for a player ID (staff panel or
/// /darbase ID tipo). Only that ID owns it. Its front door is locked: the owner opens it with E and sets or changes
/// the 4–8 digit code with "/base senha 1234"; anybody else must type the code (3 wrong codes lock the keypad for
/// a minute). Kept in local/bases-placed.json (the code only as a salted hash).
/// Chests: using a "Baú de madeira" puts it on the floor in front of you (a backend storage container). E opens or
/// closes the lid — only from in front of it, within reach and with nothing in between (no opening through walls).
/// While it is open anybody standing in front can press Tab to see and move its items; closed, nobody can.
/// </summary>
public partial class ServerGame
{
    sealed class PlacedBase
    {
        public int Id { get; set; }
        public string Prefab { get; set; } = "";
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
        public int Owner { get; set; }
        public string? CodeHash { get; set; }
        public string Salt { get; set; } = "";
        /// <summary>Blown-out wall sections ("face:index") and the C4 hits taken by the others.</summary>
        public List<string> Breaches { get; set; } = new();
        public Dictionary<string, int> Hits { get; set; } = new();
        [System.Text.Json.Serialization.JsonIgnore] public Vector3 Pos => new(X, Y, Z);
    }

    sealed class PlacedChest
    {
        public Guid Id { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
        public int PlacedBy { get; set; }
        /// <summary>Item id of the container (<see cref="StorageKinds"/>); old saves have none: the wooden chest.</summary>
        public string Kind { get; set; } = "base_chest";
        /// <summary>Safes: C4 blasts taken, and cracked open for good.</summary>
        public int Blasts { get; set; }
        public bool Broken { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] public Vector3 Pos => new(X, Y, Z);
        [System.Text.Json.Serialization.JsonIgnore] public StorageKind Spec => StorageKinds.Get(Kind);
    }

    List<PlacedBase>? _bases;
    List<PlacedChest>? _chests;
    readonly HashSet<int> _baseDoorOpen = new();
    readonly HashSet<Guid> _chestOpen = new();
    readonly HashSet<(int Base, int Peer)> _baseUnlocked = new();
    readonly Dictionary<(int Base, int Peer), (int Fails, double Until)> _codeFails = new();

    /// <summary>A file in local/; automated tests use their own copies so they never touch the real server's data.</summary>
    static string LocalFile(string name)
    {
        if (OS.GetCmdlineArgs().Contains("--autotest") || OS.GetCmdlineUserArgs().Contains("--autotest")) name = Path.GetFileNameWithoutExtension(name) + "-autotest" + Path.GetExtension(name);
        return ProjectSettings.GlobalizePath("res://").TrimEnd('/') + "/../local/" + name;
    }

    List<PlacedBase> Bases => _bases ??= Load<List<PlacedBase>>("bases-placed.json") ?? new();
    List<PlacedChest> Chests => _chests ??= Load<List<PlacedChest>>("chests.json") ?? new();

    static T? Load<T>(string file) where T : class
    {
        try { return File.Exists(LocalFile(file)) ? JsonSerializer.Deserialize<T>(File.ReadAllText(LocalFile(file))) : null; }
        catch (Exception e) { GD.PushWarning($"[bases] {file}: {e.Message}"); return null; }
    }

    static void Save<T>(string file, T data)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LocalFile(file))!);
            File.WriteAllText(LocalFile(file), JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) { GD.PushWarning($"[bases] {file}: {e.Message}"); }
    }

    static string Hash(string salt, string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(salt + ":" + code)));

    string StructuresJson() => JsonSerializer.Serialize(new
    {
        bases = Bases.Select(b => new { id = b.Id, prefab = b.Prefab, x = b.X, y = b.Y, z = b.Z, yaw = b.Yaw, owner = b.Owner, ownerName = NameById(b.Owner), open = _baseDoorOpen.Contains(b.Id), breaches = b.Breaches }),
        chests = Chests.Select(c => new { id = c.Id, kind = c.Kind, x = c.X, y = c.Y, z = c.Z, yaw = c.Yaw, open = _chestOpen.Contains(c.Id), owner = c.PlacedBy, broken = c.Broken }),
    }, Json);

    void SendStructuresTo(int peer) => _net.RpcId(peer, GameNet.MethodName.Structures, StructuresJson());
    void BroadcastStructures() => _net.Rpc(GameNet.MethodName.Structures, StructuresJson());

    // ------------------------------------------------------------------ bases

    /// <summary>Staff: put a base of the given type in front of them for the player ID.</summary>
    void PlaceBase(ServerPlayer staff, string prefab, int ownerId)
    {
        if (!BasePrefabs.All.TryGetValue(prefab, out var spec)) { Notice(staff, $"Tipo de base desconhecido. Tipos: {string.Join(", ", BasePrefabs.All.Keys)}"); return; }
        if (AccountById(ownerId) is null) { Notice(staff, $"Nenhum jogador com ID {ownerId} (o jogador precisa ter entrado no servidor uma vez)."); return; }
        var fwd = -new Basis(Vector3.Up, staff.Yaw).Z;
        fwd = (fwd with { Y = 0 }).Normalized();
        var centre = staff.Pos + fwd * (spec.D / 2 + 2.5f);
        // Floor at the highest ground under the footprint so nothing pokes through; the footing hides the gap below.
        var yaw = staff.Yaw;
        var frame = BasePrefabs.Frame(centre, yaw);
        var top = float.MinValue;
        foreach (var sx in new[] { -1f, 0f, 1f })
            foreach (var sz in new[] { -1f, 0f, 1f })
            {
                var w = frame * new Vector3(sx * spec.W / 2, 0, sz * spec.D / 2);
                top = Mathf.Max(top, _world.Height(w.X, w.Z));
            }
        if (top < WorldGen.WaterLevel + 0.2f) { Notice(staff, "Não dá para construir na água."); return; }
        if (Bases.Any(b => BasePrefabs.All.TryGetValue(b.Prefab, out var other) && new Vector2(b.X - centre.X, b.Z - centre.Z).Length() < BasePrefabs.Radius(other) + BasePrefabs.Radius(spec) + 3)) { Notice(staff, "Já existe uma base muito perto daqui."); return; }
        var b = new PlacedBase { Id = Bases.Count == 0 ? 1 : Bases.Max(x => x.Id) + 1, Prefab = prefab, X = centre.X, Y = top + 0.02f, Z = centre.Z, Yaw = yaw, Owner = ownerId, Salt = Guid.NewGuid().ToString("N") };
        Bases.Add(b);
        Save("bases-placed.json", Bases);
        BroadcastStructures();
        Notice(staff, $"{spec.Name} (base #{b.Id}) criada para {NameById(ownerId)} (ID {ownerId}).");
        if (OnlineById(ownerId) is { } owner)
            Notice(owner, $"Você ganhou uma base: {spec.Name}. Defina a senha da porta com /base senha 1234 (4 a 8 números).");
        GD.Print($"[server] base #{b.Id} {prefab} for ID {ownerId} at ({centre.X:0},{centre.Z:0})");
    }

    void RemoveNearestBase(ServerPlayer staff)
    {
        var b = Bases.OrderBy(x => x.Pos.DistanceTo(staff.Pos)).FirstOrDefault();
        if (b is null || b.Pos.DistanceTo(staff.Pos) > 25) { Notice(staff, "Nenhuma base a 25 m."); return; }
        Bases.Remove(b);
        _baseDoorOpen.Remove(b.Id);
        Save("bases-placed.json", Bases);
        BroadcastStructures();
        Notice(staff, $"Base #{b.Id} removida.");
    }

    /// <summary>/base — the owner's info; /base senha 1234 — set or change the door code.</summary>
    void BaseCommand(ServerPlayer p, string arg)
    {
        var a = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var mine = Bases.Where(b => b.Owner == p.GameId).OrderBy(b => b.Pos.DistanceTo(p.Pos)).ToList();
        if (a.Length == 0)
        {
            if (mine.Count == 0) { Notice(p, $"Você não tem base. Seu ID é {p.GameId} — a staff dá bases por ID."); return; }
            Notice(p, string.Join("  ·  ", mine.Select(b => $"Base #{b.Id} {BasePrefabs.All[b.Prefab].Name} a {b.Pos.DistanceTo(p.Pos):0} m — senha {(b.CodeHash is null ? "NÃO definida" : "definida")}")) + "   (/base senha 1234 para trocar)");
            return;
        }
        if (a[0] is "senha" or "codigo" or "código")
        {
            if (mine.Count == 0) { Notice(p, "Só o dono da base pode definir a senha."); return; }
            if (a.Length < 2 || a[1].Length is < 4 or > 8 || !a[1].All(char.IsDigit)) { Notice(p, "Use: /base senha 1234  (4 a 8 números)"); return; }
            var b = mine[0];
            b.Salt = Guid.NewGuid().ToString("N");
            b.CodeHash = Hash(b.Salt, a[1]);
            _baseUnlocked.RemoveWhere(u => u.Base == b.Id);   // the old code no longer works for anybody
            Save("bases-placed.json", Bases);
            Notice(p, $"Senha da base #{b.Id} definida. Quem souber a senha pode abrir a porta.");
            return;
        }
        if (a[0] is "reparar" or "consertar") { _ = RepairBase(p); return; }
        Notice(p, "Use: /base  ·  /base senha 1234  ·  /base reparar");
    }

    bool OwnsOrStaff(ServerPlayer p, PlacedBase b) => p.GameId == b.Owner || IsOwner(p);

    void UseBaseDoor(ServerPlayer p, int id)
    {
        var b = Bases.FirstOrDefault(x => x.Id == id);
        if (DebugLastDoorUse.Length > 1500) DebugLastDoorUse = "";   // test trace only: keep it short
        DebugLastDoorUse += b is null ? $" | no base {id}" : $" | base {id} owner {b.Owner} me#{p.GameId} {p.Role} open={_baseDoorOpen.Contains(id)} code={b.CodeHash is not null}";
        if (b is null || !BasePrefabs.All.TryGetValue(b.Prefab, out var spec)) return;
        if (BasePrefabs.DoorCenter(spec, b.Pos, b.Yaw).DistanceTo(p.Pos + Vector3.Up) > 2.6f) { DebugLastDoorUse += $" too far from {BasePrefabs.DoorCenter(spec, b.Pos, b.Yaw)}"; return; }
        if (b.Breaches.Contains(BasePrefabs.DoorCellKey(spec))) { Notice(p, "A porta foi arrancada por uma explosão. /base reparar para refazer."); return; }
        if (_baseDoorOpen.Contains(id)) { SetBaseDoor(b, false); return; }   // anybody can pull a door shut
        if (OwnsOrStaff(p, b) || _baseUnlocked.Contains((id, p.Peer))) { SetBaseDoor(b, true); return; }
        if (b.CodeHash is null) { Notice(p, "Porta trancada. O dono ainda não definiu uma senha."); return; }
        _net.RpcId(p.Peer, GameNet.MethodName.CodePrompt, id, $"{BasePrefabs.All[b.Prefab].Name} de {NameById(b.Owner)}");
    }

    void EnterBaseCode(ServerPlayer p, int id, string code)
    {
        var b = Bases.FirstOrDefault(x => x.Id == id);
        if (b is null || b.CodeHash is null || !BasePrefabs.All.TryGetValue(b.Prefab, out var spec)) return;
        if (BasePrefabs.DoorCenter(spec, b.Pos, b.Yaw).DistanceTo(p.Pos + Vector3.Up) > 2.6f) { Notice(p, "Chegue perto da porta."); return; }
        var key = (id, p.Peer);
        if (_codeFails.TryGetValue(key, out var f) && f.Until > _now) { Notice(p, $"Teclado bloqueado por {f.Until - _now:0} s."); return; }
        if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(b.Salt, code.Trim())), Encoding.ASCII.GetBytes(b.CodeHash)))
        {
            _codeFails.Remove(key);
            _baseUnlocked.Add(key);
            SetBaseDoor(b, true);
            Notice(p, "Senha correta.");
            return;
        }
        var fails = (f.Fails) + 1;
        _codeFails[key] = (fails >= 3 ? 0 : fails, fails >= 3 ? _now + 60 : 0);
        Notice(p, fails >= 3 ? "Senha errada 3 vezes: teclado bloqueado por 1 minuto." : "Senha errada.");
    }

    /// <summary>When each base door was opened (it has a door closer: see <see cref="TickBaseDoors"/>).</summary>
    readonly Dictionary<int, double> _baseDoorOpenedAt = new();
    /// <summary>Seconds a base door stays open before its closer pulls it shut (while nobody stands in the doorway).</summary>
    public const double DoorCloseAfter = 12;

    /// <summary>
    /// Base doors have a closer, as real security doors do: left open, they swing shut by themselves after a while,
    /// unless someone is standing in the doorway. A forgotten door no longer leaves the base open all night.
    /// </summary>
    void TickBaseDoors()
    {
        if (_baseDoorOpen.Count == 0) return;
        foreach (var id in _baseDoorOpen.ToList())
        {
            var b = Bases.FirstOrDefault(x => x.Id == id);
            if (b is null || !BasePrefabs.All.TryGetValue(b.Prefab, out var spec)) continue;
            if (_now - _baseDoorOpenedAt.GetValueOrDefault(id, _now) < DoorCloseAfter) continue;
            var door = BasePrefabs.DoorCenter(spec, b.Pos, b.Yaw);
            if (_players.Values.Any(p => p.Alive && (p.Pos + Vector3.Up).DistanceTo(door) < 1.6f)) { _baseDoorOpenedAt[id] = _now - DoorCloseAfter + 2; continue; }
            SetBaseDoor(b, false);
        }
    }

    void SetBaseDoor(PlacedBase b, bool open)
    {
        if (open) { _baseDoorOpen.Add(b.Id); _baseDoorOpenedAt[b.Id] = _now; } else _baseDoorOpen.Remove(b.Id);
        if (_baseBodies.TryGetValue(b.Id, out var body)) body.Door?.SetOpen(open, instant: true);
        _net.Rpc(GameNet.MethodName.BaseDoor, b.Id, open);
    }

    // ------------------------------------------------------------------ chests

    async Task PlaceChest(ServerPlayer p, ItemDto item)
    {
        var kind = StorageKinds.Get(item.DefinitionId);
        var fwd = (-new Basis(Vector3.Up, p.Yaw).Z with { Y = 0 }).Normalized();
        var at = p.Pos + fwd * (0.75f + kind.D / 2);
        // Rest on whatever floor is there (terrain or a base slab).
        var space = GetWorld3D().DirectSpaceState;
        var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(at + Vector3.Up * 1.4f, at + Vector3.Down * 3f, WorldGen.LayerWorld));
        var y = hit.Count > 0 ? ((Vector3)hit["position"]).Y : _world.Height(at.X, at.Z);
        at = at with { Y = y };
        if (Mathf.Abs(y - p.Pos.Y) > 1.2f) { Notice(p, $"Não dá para colocar {kind.Name.ToLowerInvariant()} aí."); return; }
        // Room for it: nothing solid where the body would stand, and no other container overlapping.
        // (from 20 cm up, so the slope of the ground or a kerb does not count as "in the way").
        var box = new BoxShape3D { Size = new Vector3(kind.W - 0.04f, Mathf.Max(0.1f, kind.TotalH - 0.22f), kind.D - 0.04f) };
        var shapeQ = new PhysicsShapeQueryParameters3D { Shape = box, Transform = new Transform3D(new Basis(Vector3.Up, p.Yaw), at + Vector3.Up * (0.2f + box.Size.Y / 2)), CollisionMask = WorldGen.LayerWorld };
        if (space.IntersectShape(shapeQ, 1).Count > 0) { Notice(p, "Sem espaço aqui. Procure um lugar livre."); return; }
        if (Chests.Any(c => new Vector2(c.X - at.X, c.Z - at.Z).Length() < (c.Spec.W + kind.W) * 0.4f && Mathf.Abs(c.Y - at.Y) < 1f)) { Notice(p, "Já tem um baú aqui."); return; }
        p.Busy = true;
        try
        {
            var created = await _api.CreateStorage(new Vec3(at.X, at.Y, at.Z), kind.MaxKg, kind.Slots);
            await _api.Consume(BackendClient.NewOp(), item.Id, 1, p.CharacterId);
            Chests.Add(new PlacedChest { Id = created.Id, X = at.X, Y = at.Y, Z = at.Z, Yaw = p.Yaw, PlacedBy = p.GameId, Kind = kind.Id });
            Save("chests.json", Chests);
            BroadcastStructures();
            Notice(p, kind.Safe
                ? $"{kind.Name} instalado ({kind.Slots} espaços, {kind.MaxKg:0} kg). Só você (e o dono da base onde ele está) abre. [E] abre e fecha a porta; aberto, Tab mostra o que tem dentro."
                : $"{kind.Name} colocado ({kind.Slots} espaços, {kind.MaxKg:0} kg). [E] na frente abre e fecha; aberto, Tab mostra o que tem dentro.");
        }
        catch (BackendException e) { Notice(p, "Falhou: " + e.Message); }
        finally { p.Busy = false; }
        await RefreshInventory(p);
        SendInventory(p);
    }

    /// <summary>In front of the chest, within reach, with a clear line from the eyes to the lid.</summary>
    bool ChestReachable(ServerPlayer p, PlacedChest c)
    {
        if (!Chest.InFront(c.Pos, c.Yaw, p.Pos, 1.6f + c.Spec.D / 2)) return false;
        var eye = p.Pos + Vector3.Up * (p.Crouch ? 1.0f : 1.55f);
        var target = c.Pos + Vector3.Up * Mathf.Min(c.Spec.TotalH * 0.8f, 1.3f) + new Basis(Vector3.Up, c.Yaw) * new Vector3(0, 0, c.Spec.D / 2 + 0.03f);
        var space = GetWorld3D().DirectSpaceState;
        var q = PhysicsRayQueryParameters3D.Create(eye, target, WorldGen.LayerWorld);
        var hit = space.IntersectRay(q);
        return hit.Count == 0 || ((Vector3)hit["position"]).DistanceTo(target) < 0.35f;   // the container's own front is not "in the way"
    }

    void UseChest(ServerPlayer p, Guid id)
    {
        var c = Chests.FirstOrDefault(x => x.Id == id);
        if (c is null) return;
        if (!ChestReachable(p, c)) { Notice(p, $"Fique de frente para {Article(c.Spec)}, perto."); return; }
        if (c.Spec.Safe && !_chestOpen.Contains(id) && !MaySafe(p, c)) { Notice(p, $"{c.Spec.Name} trancado. Só o dono abre."); LockedRattle(p, c); return; }
        var open = !_chestOpen.Contains(id);
        if (open) _chestOpen.Add(id); else _chestOpen.Remove(id);
        _net.Rpc(GameNet.MethodName.ChestState, id.ToString(), open);
        if (!open)
            foreach (var o in _players.Values.Where(o => o.OpenContainer == id)) o.OpenContainer = null;
    }

    /// <summary>Hook for <see cref="CanReach"/>: an open chest the player stands in front of.</summary>
    bool CanReachChest(ServerPlayer p, Guid id, out string title)
    {
        title = "";
        var c = Chests.FirstOrDefault(x => x.Id == id);
        if (c is null || !_chestOpen.Contains(id) || !ChestReachable(p, c)) return false;
        title = c.Spec.Name;
        return true;
    }

    static string Article(StorageKind k) => (k.Name.StartsWith("Caixa") ? "a " : "o ") + k.Name.ToLowerInvariant();

    /// <summary>Safes open only for whoever installed them, the owner of the base they stand in, and the staff.</summary>
    bool MaySafe(ServerPlayer p, PlacedChest c)
    {
        if (c.Broken || p.GameId == c.PlacedBy || p.IsAdmin) return true;
        foreach (var b in Bases)
            if (b.Owner == p.GameId && BasePrefabs.All.TryGetValue(b.Prefab, out var spec) && BasePrefabs.Inside(spec, b.Pos, b.Yaw, c.Pos)) return true;
        return false;
    }

    /// <summary>A locked safe rattles: the denied click for whoever tried it.</summary>
    void LockedRattle(ServerPlayer p, PlacedChest c) => _net.RpcId(p.Peer, GameNet.MethodName.Effect, 9, c.Pos + Vector3.Up * 0.6f, c.Pos + Vector3.Up * 0.6f);

    public void OnUseStructure(int peer, string kind, string id, string arg)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive) return;
        switch (kind)
        {
            case "door" when int.TryParse(id, out var bid): UseBaseDoor(p, bid); break;
            case "code" when int.TryParse(id, out var bid2): EnterBaseCode(p, bid2, arg); break;
            case "chest" when Guid.TryParse(id, out var cid): UseChest(p, cid); break;
        }
    }

    // ------------------------------------------------------------------ test hooks

    public string DebugLastDoorUse = "";
    /// <summary>Test hook: remove every base and chest (left over from an earlier, interrupted test).</summary>
    public void DebugClearStructures()
    {
        Bases.Clear();
        Chests.Clear();
        _baseDoorOpen.Clear();
        _chestOpen.Clear();
        Save("bases-placed.json", Bases);
        Save("chests.json", Chests);
        BroadcastStructures();
    }
    public int DebugBaseCount => Bases.Count;
    public void DebugPlaceBase(int peer, string prefab, int ownerId) { if (_players.TryGetValue(peer, out var p)) PlaceBase(p, prefab, ownerId); }
    public int DebugLastBaseId => Bases.Count == 0 ? 0 : Bases.Max(b => b.Id);
    public bool DebugBaseDoorOpen(int id) => _baseDoorOpen.Contains(id);
    public void DebugRemoveBase(int id)
    {
        Bases.RemoveAll(b => b.Id == id);
        _baseDoorOpen.Remove(id);
        Save("bases-placed.json", Bases);
        BroadcastStructures();
    }
    public int DebugGameId(int peer) => _players.TryGetValue(peer, out var p) ? p.GameId : 0;
    public void DebugCommand(int peer, string text) { if (_players.TryGetValue(peer, out var p)) TryCommand(p, text); }
    public bool DebugChestOpen(Guid id) => _chestOpen.Contains(id);
    public Guid? DebugLastChest => Chests.Count == 0 ? null : Chests[^1].Id;
    public string DebugChestKind(Guid id) => Chests.FirstOrDefault(c => c.Id == id)?.Kind ?? "";
    public void DebugSetChestOwner(Guid id, int gameId) { if (Chests.FirstOrDefault(c => c.Id == id) is { } c) c.PlacedBy = gameId; }
    public void DebugRemoveChest(Guid id)
    {
        Chests.RemoveAll(c => c.Id == id);
        _chestOpen.Remove(id);
        Save("chests.json", Chests);
        BroadcastStructures();
    }
}
