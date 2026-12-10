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
    static Mesh? _blades;
    (int, int) _center = (int.MinValue, 0);

    public GrassField(WorldGen world) => _world = world;

    public override void _Ready()
    {
        _meshes.AddRange(AssetLib.Meshes("res://assets/ph/models/grass_medium_01/grass_medium_01.gltf"));
        _meshes.AddRange(AssetLib.Meshes("res://assets/ph/models/grass_medium_02/grass_medium_02.gltf"));
        _blades ??= BladeClump();
        SetFade();
    }

    /// <summary>
    /// A clump of thin tapered grass blades (procedural), drawn with a wind-animated shader that shades them dark
    /// green at the root and sunlit yellow-green at the tip. Dense carpet under the scanned tufts.
    /// </summary>
    static Mesh BladeClump()
    {
        var rng = new RandomNumberGenerator { Seed = 4242 };
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        for (var b = 0; b < 26; b++)
        {
            var a = rng.Randf() * Mathf.Tau;
            var r = Mathf.Sqrt(rng.Randf()) * 0.22f;
            var root = new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r);
            var h = rng.RandfRange(0.16f, 0.42f);
            var w = rng.RandfRange(0.008f, 0.015f);
            var face = rng.Randf() * Mathf.Tau;
            var side = new Vector3(Mathf.Cos(face), 0, Mathf.Sin(face)) * w;
            var lean = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * rng.RandfRange(0.02f, 0.09f);
            var tint = new Color(rng.Randf(), 0, 0);   // per-blade colour variation, read by the shader
            var mid = root + Vector3.Up * h * 0.55f + lean * 0.35f;
            var tip = root + Vector3.Up * h + lean;
            void V(Vector3 p, float u, float v) { st.SetColor(tint); st.SetUV(new Vector2(u, v)); st.SetNormal(Vector3.Up); st.AddVertex(p); }
            // Two quads and a tip triangle, tapering.
            V(root - side, 0, 0); V(root + side, 1, 0); V(mid + side * 0.7f, 1, 0.55f);
            V(root - side, 0, 0); V(mid + side * 0.7f, 1, 0.55f); V(mid - side * 0.7f, 0, 0.55f);
            V(mid - side * 0.7f, 0, 0.55f); V(mid + side * 0.7f, 1, 0.55f); V(tip, 0.5f, 1);
        }
        var mesh = st.Commit();
        mesh.SurfaceSetMaterial(0, new ShaderMaterial { Shader = new Shader { Code = BladeShader } });
        return mesh;
    }

    const string BladeShader = """
        shader_type spatial;
        render_mode cull_disabled, specular_disabled;
        uniform vec3 root_col : source_color = vec3(0.07, 0.11, 0.035);
        uniform vec3 tip_col : source_color = vec3(0.40, 0.48, 0.17);
        uniform vec3 dry_col : source_color = vec3(0.56, 0.50, 0.27);
        uniform float fade_end = 36.0;
        varying float hgt;
        varying float tint;
        varying vec3 wp;
        float hash(vec2 p) { return fract(sin(dot(p, vec2(12.9898, 78.233))) * 43758.5453); }
        float vnoise(vec2 p) {
            vec2 i = floor(p); vec2 f = fract(p); f = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), f.x), f.y);
        }
        void vertex() {
            hgt = UV.y;
            tint = COLOR.r;
            wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
            // Blades shrink into the ground towards the edge of the grass area: no visible border.
            float cam = length(wp - INV_VIEW_MATRIX[3].xyz);
            VERTEX.y *= 1.0 - smoothstep(fade_end * 0.55, fade_end, cam);
            float gust = vnoise(wp.xz * 0.06 + vec2(TIME * 0.35, TIME * 0.2));
            float flutter = sin(TIME * 2.3 + wp.x * 0.9 + wp.z * 0.7);
            vec3 bend = vec3(0.16 * gust + 0.03 * flutter, 0.0, 0.07 * gust);
            // Wind in the clump's own frame (instances are rotated about Y and scaled uniformly).
            VERTEX += bend * hgt * hgt;
        }
        void fragment() {
            float patchy = vnoise(wp.xz * 0.09);
            vec3 tip = mix(tip_col, dry_col, smoothstep(0.45, 0.85, patchy) * 0.8 + tint * 0.35);
            tip *= 0.82 + tint * 0.3;
            float h = clamp(hgt, 0.0, 1.0);
            ALBEDO = clamp(mix(root_col, tip, h * (1.6 - 0.6 * h)), vec3(0.0), vec3(1.0));
            ROUGHNESS = 0.9;
        }
        """;

    public override void _EnterTree() => Graphics.Changed += Rebuild;
    public override void _ExitTree() => Graphics.Changed -= Rebuild;

    static void SetFade() => (_blades?.SurfaceGetMaterial(0) as ShaderMaterial)?.SetShaderParameter("fade_end", Radius * Cell - 2);

    void Rebuild()
    {
        SetFade();
        foreach (var c in _cells.Values) c.QueueFree();
        _cells.Clear();
        _pending.Clear();
        _center = (int.MinValue, 0);
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("GrassField.I");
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
        var transformsHolder = new List<MultiMeshInstance3D>();
        for (var i = 0; i < ClumpsPerCell; i++)
        {
            var x = origin.X + rng.Randf() * Cell;
            var z = origin.Z + rng.Randf() * Cell;
            if (Mathf.Abs(x) > WorldGen.Size / 2f - 2 || Mathf.Abs(z) > WorldGen.Size / 2f - 2) continue;
            // Thinner under dense forest canopy.
            if (rng.Randf() < _world.ForestDensity(x, z) * 0.75f) continue;
            if (!_world.GroundFree(x, z, weeds: true)) continue;
            var s = rng.RandfRange(1.3f, 2.3f);
            transforms.Add(new Transform3D(new Basis(Vector3.Up, rng.Randf() * Mathf.Tau).Scaled(new Vector3(s, s * rng.RandfRange(0.8f, 1.3f), s)),
                new Vector3(x, _world.Height(x, z) - 0.03f, z) - origin));
        }
        // Blade carpet: twice as many clumps, thinner in the woods.
        if (_blades is not null)
        {
            var blades = new List<Transform3D>();
            for (var i = 0; i < ClumpsPerCell * 2; i++)
            {
                var x = origin.X + rng.Randf() * Cell;
                var z = origin.Z + rng.Randf() * Cell;
                if (Mathf.Abs(x) > WorldGen.Size / 2f - 2 || Mathf.Abs(z) > WorldGen.Size / 2f - 2) continue;
                if (rng.Randf() < _world.ForestDensity(x, z) * 0.6f) continue;
                if (!_world.GroundFree(x, z, weeds: true)) continue;
                var s = rng.RandfRange(0.8f, 1.3f);
                blades.Add(new Transform3D(new Basis(Vector3.Up, rng.Randf() * Mathf.Tau).Scaled(new Vector3(s, s * rng.RandfRange(0.8f, 1.25f), s)),
                    new Vector3(x, _world.Height(x, z) - 0.02f, z) - origin));
            }
            var bm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = _blades, InstanceCount = blades.Count };
            for (var i = 0; i < blades.Count; i++) bm.SetInstanceTransform(i, blades[i]);
            var carpet = new MultiMeshInstance3D
            {
                Multimesh = bm, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                VisibilityRangeEnd = Radius * Cell, VisibilityRangeEndMargin = 8,
                VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self, Name = "Blades",
            };
            transformsHolder.Add(carpet);
        }
        // Wildflowers grow in patches: a cell has none, one or two, each of a single kind, thinning out at the edge.
        var patches = rng.Randf() < 0.45f ? 0 : rng.Randf() < 0.6f ? 1 : 2;
        for (var pi = 0; pi < patches; pi++)
        {
            var kind = rng.RandiRange(0, Plants.WildKinds - 1);
            var pc = origin + new Vector3(rng.Randf() * Cell, 0, rng.Randf() * Cell);
            var pr = rng.RandfRange(1.5f, 3.5f);
            var flowers = new List<Transform3D>();
            var n = rng.RandiRange(8, 22);
            for (var i = 0; i < n; i++)
            {
                var a = rng.Randf() * Mathf.Tau;
                var d = Mathf.Sqrt(rng.Randf()) * pr;
                var x = pc.X + Mathf.Cos(a) * d;
                var z = pc.Z + Mathf.Sin(a) * d;
                if (Mathf.Abs(x) > WorldGen.Size / 2f - 2 || Mathf.Abs(z) > WorldGen.Size / 2f - 2) continue;
                if (_world.ForestDensity(x, z) > 0.55f || !_world.GroundFree(x, z)) continue;
                var s = rng.RandfRange(0.8f, 1.25f) * (1.1f - 0.4f * d / pr);
                flowers.Add(new Transform3D(new Basis(Vector3.Up, rng.Randf() * Mathf.Tau).Scaled(Vector3.One * s), new Vector3(x, _world.Height(x, z) - 0.02f, z) - origin));
            }
            if (flowers.Count == 0) continue;
            var fm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = Plants.Wildflowers(kind), InstanceCount = flowers.Count };
            for (var i = 0; i < flowers.Count; i++) fm.SetInstanceTransform(i, flowers[i]);
            transformsHolder.Add(new MultiMeshInstance3D
            {
                Multimesh = fm, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                VisibilityRangeEnd = Radius * Cell, VisibilityRangeEndMargin = 8,
                VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self, Name = "Flowers",
            });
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
        foreach (var extra in transformsHolder) mmi.AddChild(extra);   // freed together with the cell
        return mmi;
    }
}
