using System.Collections.Generic;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// Collects static building geometry (boxes, gables, trims) and merges it into one mesh per world block and material,
/// so a town of hundreds of walls, windows and roofs costs a handful of draw calls instead of thousands.
/// Geometry is in world space; materials are triplanar so no UVs are needed (simple box UVs are still provided).
/// </summary>
public class StaticBatch(int blockSize, float worldHalf)
{
    class Surface
    {
        public readonly List<Vector3> V = [];
        public readonly List<Vector3> N = [];
        public readonly List<float> T = [];
        public readonly List<Vector2> UV = [];
        public readonly List<int> I = [];
    }

    readonly Dictionary<(int, int), Dictionary<Material, Surface>> _blocks = new();

    Surface For(Material m, Vector3 at)
    {
        var key = ((int)Mathf.Floor((at.X + worldHalf) / blockSize), (int)Mathf.Floor((at.Z + worldHalf) / blockSize));
        if (!_blocks.TryGetValue(key, out var mats)) _blocks[key] = mats = new Dictionary<Material, Surface>();
        if (!mats.TryGetValue(m, out var s)) mats[m] = s = new Surface();
        return s;
    }

    void Quad(Surface s, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, Vector3 tangent)
    {
        var i0 = s.V.Count;
        s.V.Add(a); s.V.Add(b); s.V.Add(c); s.V.Add(d);
        for (var k = 0; k < 4; k++) { s.N.Add(n); s.T.Add(tangent.X); s.T.Add(tangent.Y); s.T.Add(tangent.Z); s.T.Add(1); }
        var w = (b - a).Length();
        var h = (d - a).Length();
        s.UV.Add(new Vector2(0, h)); s.UV.Add(new Vector2(w, h)); s.UV.Add(new Vector2(w, 0)); s.UV.Add(new Vector2(0, 0));
        // Godot front faces are clockwise.
        s.I.Add(i0); s.I.Add(i0 + 2); s.I.Add(i0 + 1);
        s.I.Add(i0); s.I.Add(i0 + 3); s.I.Add(i0 + 2);
    }

    /// <summary>Axis-aligned box in the frame <paramref name="xf"/> (centre at its origin).</summary>
    public void Box(Material m, Transform3D xf, Vector3 size)
    {
        var s = For(m, xf.Origin);
        var h = size / 2;
        Vector3 P(float x, float y, float z) => xf * new Vector3(x * h.X, y * h.Y, z * h.Z);
        Vector3 D(Vector3 v) => (xf.Basis * v).Normalized();
        // +X, -X, +Y, -Y, +Z, -Z (each quad: bottom-left, bottom-right, top-right, top-left seen from outside)
        Quad(s, P(1, -1, 1), P(1, -1, -1), P(1, 1, -1), P(1, 1, 1), D(Vector3.Right), D(Vector3.Forward));
        Quad(s, P(-1, -1, -1), P(-1, -1, 1), P(-1, 1, 1), P(-1, 1, -1), D(Vector3.Left), D(Vector3.Back));
        Quad(s, P(-1, 1, 1), P(1, 1, 1), P(1, 1, -1), P(-1, 1, -1), D(Vector3.Up), D(Vector3.Right));
        Quad(s, P(-1, -1, -1), P(1, -1, -1), P(1, -1, 1), P(-1, -1, 1), D(Vector3.Down), D(Vector3.Right));
        Quad(s, P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1), D(Vector3.Back), D(Vector3.Right));
        Quad(s, P(1, -1, -1), P(-1, -1, -1), P(-1, 1, -1), P(1, 1, -1), D(Vector3.Forward), D(Vector3.Left));
    }

    /// <summary>One flat quad facing +Z of <paramref name="xf"/> (centre at its origin): decals such as rain streaks.
    /// UV: u runs 0..1 across, v 0 at the top to 1 at the bottom.</summary>
    public void Panel(Material m, Transform3D xf, Vector2 size)
    {
        var s = For(m, xf.Origin);
        var h = size / 2;
        var i0 = s.V.Count;
        var n = (xf.Basis * Vector3.Back).Normalized();
        var t = (xf.Basis * Vector3.Right).Normalized();
        s.V.Add(xf * new Vector3(-h.X, -h.Y, 0)); s.V.Add(xf * new Vector3(h.X, -h.Y, 0)); s.V.Add(xf * new Vector3(h.X, h.Y, 0)); s.V.Add(xf * new Vector3(-h.X, h.Y, 0));
        for (var k = 0; k < 4; k++) { s.N.Add(n); s.T.Add(t.X); s.T.Add(t.Y); s.T.Add(t.Z); s.T.Add(1); }
        s.UV.Add(new Vector2(0, 1)); s.UV.Add(new Vector2(1, 1)); s.UV.Add(new Vector2(1, 0)); s.UV.Add(new Vector2(0, 0));
        s.I.Add(i0); s.I.Add(i0 + 2); s.I.Add(i0 + 1);
        s.I.Add(i0); s.I.Add(i0 + 3); s.I.Add(i0 + 2);
    }

    /// <summary>Double-sided triangle (gable end of a pitched roof).</summary>
    public void Triangle(Material m, Vector3 a, Vector3 b, Vector3 c)
    {
        var s = For(m, (a + b + c) / 3);
        var n = (b - a).Cross(c - a).Normalized();
        var t = (b - a).Normalized();
        foreach (var (p, q, r, nn) in new[] { (a, b, c, -n), (a, c, b, n) })
        {
            var i0 = s.V.Count;
            s.V.Add(p); s.V.Add(q); s.V.Add(r);
            for (var k = 0; k < 3; k++) { s.N.Add(nn); s.T.Add(t.X); s.T.Add(t.Y); s.T.Add(t.Z); s.T.Add(1); }
            s.UV.Add(Vector2.Zero); s.UV.Add(new Vector2(1, 0)); s.UV.Add(new Vector2(0.5f, 1));
            s.I.Add(i0); s.I.Add(i0 + 1); s.I.Add(i0 + 2);
        }
    }

    public void Flush(Node3D root, float visibleTo)
    {
        var done = 0;
        foreach (var ((bx, bz), mats) in _blocks)
        {
            if (++done % 40 == 0) Ashkarrow.Core.AssetLib.GpuSync();   // keep the GPU upload queue short (see AssetLib.GpuSync)
            var mesh = new ArrayMesh();
            var part = 0;
            void Emit()
            {
                root.AddChild(new MeshInstance3D
                {
                    Name = $"Buildings_{bx}_{bz}_{part++}", Mesh = mesh, VisibilityRangeEnd = visibleTo, VisibilityRangeEndMargin = 30,
                    VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self,
                });
                mesh = new ArrayMesh();
            }
            foreach (var (mat, s) in mats)
            {
                // A mesh holds at most 256 surfaces: very busy blocks get a second mesh.
                if (mesh.GetSurfaceCount() >= 250) Emit();
                var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = s.V.ToArray();
                arrays[(int)Mesh.ArrayType.Normal] = s.N.ToArray();
                arrays[(int)Mesh.ArrayType.Tangent] = s.T.ToArray();
                arrays[(int)Mesh.ArrayType.TexUV] = s.UV.ToArray();
                arrays[(int)Mesh.ArrayType.Index] = s.I.ToArray();
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, mat);
            }
            if (mesh.GetSurfaceCount() > 0) Emit();
        }
        _blocks.Clear();
    }
}
