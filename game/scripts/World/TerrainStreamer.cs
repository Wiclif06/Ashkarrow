using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// Streams the detailed (1 m) terrain around the camera. The map is covered by 128 m far tiles on a 4 m grid;
/// each far tile within <see cref="LoadRadius"/> gets four 64 m near tiles (built on worker threads, added a few per
/// frame), and the far tile is hidden once they are all in. Tiles past <see cref="UnloadRadius"/> are freed again.
/// </summary>
public partial class TerrainStreamer : Node3D
{
    const float LoadRadius = 340, UnloadRadius = 460;
    const int MaxInFlight = 4;

    readonly WorldGen _world;
    readonly Material _material;
    public readonly Dictionary<(int, int), MeshInstance3D> Far = new();
    readonly Dictionary<(int, int), MeshInstance3D[]> _near = new();
    readonly Dictionary<(int, int), Task<Godot.Collections.Array[]>> _building = new();
    double _scan;

    public TerrainStreamer(WorldGen world, Material material)
    {
        _world = world;
        _material = material;
    }

    public TerrainStreamer() : this(null!, null!) { }

    /// <summary>Distance from a point to a far tile's square, in the horizontal plane.</summary>
    static float TileDistance(Vector3 p, (int X, int Z) tile)
    {
        var c = WorldGen.TileCenter(tile.X * WorldGen.FarTile, tile.Z * WorldGen.FarTile, WorldGen.FarTile);
        var dx = Mathf.Max(Mathf.Abs(p.X - c.X) - WorldGen.FarTile / 2f, 0);
        var dz = Mathf.Max(Mathf.Abs(p.Z - c.Z) - WorldGen.FarTile / 2f, 0);
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("TerrainStreamer.I");
        if (GetViewport().GetCamera3D() is not { } cam) return;
        var p = cam.GlobalPosition;

        // Finished builds: create the meshes (main thread) and swap the far tile out.
        foreach (var (tile, task) in new List<KeyValuePair<(int, int), Task<Godot.Collections.Array[]>>>(_building))
        {
            if (!task.IsCompleted) continue;
            _building.Remove(tile);
            if (task.IsFaulted || TileDistance(p, tile) > UnloadRadius) continue;
            var parts = new MeshInstance3D[4];
            for (var i = 0; i < 4; i++)
            {
                var (ox, oz) = (i % 2, i / 2);
                var mesh = new ArrayMesh();
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, task.Result[i]);
                var cx = tile.Item1 * WorldGen.FarTile + ox * WorldGen.NearTileSize;
                var cz = tile.Item2 * WorldGen.FarTile + oz * WorldGen.NearTileSize;
                parts[i] = new MeshInstance3D { Mesh = mesh, MaterialOverride = _material, Position = WorldGen.TileCenter(cx, cz, WorldGen.NearTileSize), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
                AddChild(parts[i]);
            }
            _near[tile] = parts;
            if (Far.TryGetValue(tile, out var far)) far.Visible = false;
        }

        _scan -= delta;
        if (_scan > 0) return;
        _scan = 0.2;

        // Unload far-away tiles.
        foreach (var (tile, parts) in new List<KeyValuePair<(int, int), MeshInstance3D[]>>(_near))
        {
            if (TileDistance(p, tile) <= UnloadRadius) continue;
            foreach (var m in parts) m.QueueFree();
            _near.Remove(tile);
            if (Far.TryGetValue(tile, out var far)) far.Visible = true;
        }

        // Queue the nearest missing tiles.
        var want = new List<((int, int) Tile, float D)>();
        foreach (var tile in Far.Keys)
        {
            if (_near.ContainsKey(tile) || _building.ContainsKey(tile)) continue;
            var d = TileDistance(p, tile);
            if (d <= LoadRadius) want.Add((tile, d));
        }
        want.Sort((a, b) => a.D.CompareTo(b.D));
        foreach (var (tile, _) in want)
        {
            if (_building.Count >= MaxInFlight) break;
            var (tx, tz) = tile;
            _building[tile] = Task.Run(() =>
            {
                var result = new Godot.Collections.Array[4];
                for (var i = 0; i < 4; i++)
                    result[i] = _world.NearTile(tx * WorldGen.FarTile + (i % 2) * WorldGen.NearTileSize, tz * WorldGen.FarTile + (i / 2) * WorldGen.NearTileSize);
                return result;
            });
        }
    }

    /// <summary>True when every tile around the point is detailed (used by the automated test before screenshots).</summary>
    public bool Settled(Vector3 p)
    {
        foreach (var tile in Far.Keys)
            if (TileDistance(p, tile) <= LoadRadius * 0.6f && !_near.ContainsKey(tile)) return false;
        return true;
    }
}
