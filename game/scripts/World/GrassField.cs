using System.Collections.Generic;
using System.Linq;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.World;

/// <summary>Dense photo-scanned grass around the camera only. Cells are generated deterministically from their
/// coordinates, so the same spot always has the same grass, and are recycled as the player moves.</summary>
public partial class GrassField : Node3D
{
    const float Cell = 12f;
    static int Radius => Graphics.GrassRadius;   // cells around the camera (High: 3 ≈ 36 m)
    public Node3D? Follow { get; set; }
    static int ClumpsPerCell => Graphics.GrassPerCell;
    readonly Queue<(int, int)> _pending = new();

    readonly WorldGen _world;
    readonly Dictionary<(int, int), MultiMeshInstance3D> _cells = new();
    readonly List<Mesh> _meshes = new();
    (int, int) _center = (int.MinValue, 0);

    public GrassField(WorldGen world) => _world = world;

    public override void _Ready()
    {
        _meshes.AddRange(AssetLib.Meshes("res://assets/ph/models/grass_medium_01/grass_medium_01.gltf"));
        _meshes.AddRange(AssetLib.Meshes("res://assets/ph/models/grass_medium_02/grass_medium_02.gltf"));
    }

    public override void _EnterTree() => Graphics.Changed += Rebuild;
    public override void _ExitTree() => Graphics.Changed -= Rebuild;

    void Rebuild()
    {
        foreach (var c in _cells.Values) c.QueueFree();
        _cells.Clear();
        _pending.Clear();
        _center = (int.MinValue, 0);
    }

    public override void _Process(double delta)
    {
        if (Follow is null || _meshes.Count == 0) return;
        // Build at most two new cells per frame so walking never causes a hitch.
        for (var n = 0; n < 2 && _pending.Count > 0; n++)
        {
            var key = _pending.Dequeue();
            if (!_cells.ContainsKey(key) && IsWanted(key)) _cells[key] = BuildCell(key);
        }
        var p = Follow.GlobalPosition;
        var c = ((int)Mathf.Floor(p.X / Cell), (int)Mathf.Floor(p.Z / Cell));
        if (c == _center) return;
        _center = c;
        var wanted = new HashSet<(int, int)>();
        for (var dz = -Radius; dz <= Radius; dz++)
        for (var dx = -Radius; dx <= Radius; dx++)
            if (dx * dx + dz * dz <= Radius * Radius + 1) wanted.Add((c.Item1 + dx, c.Item2 + dz));
        foreach (var key in new List<(int, int)>(_cells.Keys))
            if (!wanted.Contains(key)) { _cells[key].QueueFree(); _cells.Remove(key); }
        // Nearest cells first.
        _pending.Clear();
        foreach (var key in wanted.OrderBy(k => (k.Item1 - c.Item1) * (k.Item1 - c.Item1) + (k.Item2 - c.Item2) * (k.Item2 - c.Item2)))
            if (!_cells.ContainsKey(key) && !_pending.Contains(key)) _pending.Enqueue(key);
    }

    bool IsWanted((int, int) k)
    {
        var dx = k.Item1 - _center.Item1;
        var dz = k.Item2 - _center.Item2;
        return dx * dx + dz * dz <= Radius * Radius + 1;
    }

    MultiMeshInstance3D BuildCell((int X, int Z) cell)
    {
        var rng = new RandomNumberGenerator { Seed = (ulong)(cell.X * 73856093 ^ cell.Z * 19349663 ^ _world.Seed) };
        // One mesh per cell keeps it to a single draw call; neighbouring cells use different clumps.
        var mesh = _meshes[rng.RandiRange(0, _meshes.Count - 1)];
        var origin = new Vector3(cell.X * Cell, 0, cell.Z * Cell);
        var transforms = new List<Transform3D>();
        for (var i = 0; i < ClumpsPerCell; i++)
        {
            var x = origin.X + rng.Randf() * Cell;
            var z = origin.Z + rng.Randf() * Cell;
            if (Mathf.Abs(x) > WorldGen.Size / 2f - 2 || Mathf.Abs(z) > WorldGen.Size / 2f - 2) continue;
            // Thinner under dense forest canopy.
            if (rng.Randf() < _world.ForestDensity(x, z) * 0.75f) continue;
            if (!_world.GroundFree(x, z)) continue;
            var s = rng.RandfRange(1.3f, 2.3f);
            transforms.Add(new Transform3D(new Basis(Vector3.Up, rng.Randf() * Mathf.Tau).Scaled(new Vector3(s, s * rng.RandfRange(0.8f, 1.3f), s)),
                new Vector3(x, _world.Height(x, z) - 0.03f, z) - origin));
        }
        var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = transforms.Count };
        for (var i = 0; i < transforms.Count; i++) mm.SetInstanceTransform(i, transforms[i]);
        var mmi = new MultiMeshInstance3D
        {
            Multimesh = mm, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityRangeEnd = Radius * Cell, VisibilityRangeEndMargin = 8,
            VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self,
        };
        AddChild(mmi);
        mmi.GlobalPosition = origin;
        return mmi;
    }
}
