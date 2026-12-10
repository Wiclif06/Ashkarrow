using System.Collections.Generic;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// Procedural garden and meadow plants: wildflower clumps, flowering shrubs (hibiscus, bougainvillea, ixora,
/// allamanda) and banana plants. Every plant is a cloud of small cards whose outline (leaf, five-petal flower,
/// torn banana leaf) is cut in the shader, so a whole bush is one cheap mesh that sways in the wind and lets light
/// through its leaves.
/// </summary>
public static class Plants
{
    // UV2.x selects the outline the shader cuts; UV2.y is how much the vertex moves with the wind.
    const float Solid = 0, Leaf = 1, Flower = 2, Banana = 3;
    static readonly Dictionary<string, Mesh> Cache = new();
    static ShaderMaterial? _mat;

    static ShaderMaterial Mat => _mat ??= new ShaderMaterial { Shader = new Shader { Code = FoliageShader } };

    const string FoliageShader = """
        shader_type spatial;
        render_mode cull_disabled;
        varying float kind;
        varying vec3 wp;
        float hash(vec2 p) { return fract(sin(dot(p, vec2(12.9898, 78.233))) * 43758.5453); }
        void vertex() {
            kind = UV2.x;
            wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
            vec3 o = MODEL_MATRIX[3].xyz;
            float gust = sin(TIME * 0.9 + o.x * 0.13 + o.z * 0.11) * 0.6 + 0.4;
            float flutter = sin(TIME * 4.3 + wp.x * 3.1 + wp.y * 2.3 + wp.z * 2.7);
            float flex = UV2.y;
            VERTEX.x += (gust * 0.05 + flutter * 0.012) * flex;
            VERTEX.z += (gust * 0.03 + flutter * 0.009) * flex;
            VERTEX.y += flutter * 0.006 * flex;
        }
        void fragment() {
            vec3 col = pow(COLOR.rgb, vec3(2.2));   // vertex colours are authored in sRGB
            float a = 1.0;
            float x = UV.x * 2.0 - 1.0;
            float y = UV.y;
            if (kind > 0.5 && kind < 1.5) {
                // Leaf: pointed ellipse with a pale midrib and darker edges.
                float half_w = pow(sin(clamp(y, 0.0, 1.0) * 3.14159), 0.8) * (1.0 - 0.35 * y);
                a = step(abs(x), half_w);
                col *= mix(1.18, 1.0, smoothstep(0.0, 0.12, abs(x))) * (0.82 + 0.18 * (1.0 - abs(x) / max(half_w, 0.01)));
            } else if (kind > 1.5 && kind < 2.5) {
                // Flower seen from the front: five rounded petals, a darker throat and a yellow heart.
                vec2 p = vec2(x, y * 2.0 - 1.0);
                float r = length(p);
                float ang = atan(p.y, p.x);
                float petal = 0.62 + 0.38 * pow(abs(cos(ang * 2.5)), 0.6);
                a = step(r, petal);
                col *= 0.7 + 0.45 * smoothstep(0.1, 0.8, r);
                col = mix(vec3(0.89, 0.58, 0.02), col, smoothstep(0.08, 0.16, r));
            } else if (kind > 2.5) {
                // Banana leaf: long blade on a petiole, thick pale midrib, fine parallel veins and wind tears.
                float half_w = smoothstep(0.03, 0.16, y) * (1.0 - smoothstep(0.8, 1.0, y) * 0.9);
                float side = step(0.0, x);
                float band = floor(y * 34.0);
                float tear = step(0.74, hash(vec2(band, side))) * step(0.2, abs(x)) * step(0.2, y) * step(fract(y * 34.0), 0.22);
                a = step(abs(x), half_w) * (1.0 - tear);
                float rib = 1.0 - smoothstep(0.035, 0.07, abs(x));
                float veins = 0.94 + 0.06 * sin((y * 3.0 - abs(x) * 0.6) * 260.0);
                float dry = smoothstep(0.7, 1.0, abs(x) / max(half_w, 0.01)) * step(0.5, hash(vec2(band * 0.37, side + 3.0)));
                col = mix(col * veins, vec3(0.42, 0.5, 0.17), rib * 0.5);
                col = mix(col, vec3(0.17, 0.12, 0.03), dry * 0.55);
            }
            if (a < 0.5) discard;
            ALBEDO = col;
            ROUGHNESS = 0.72;
            SPECULAR = 0.3;
            BACKLIGHT = col * 0.6;
        }
        """;

    sealed class Builder
    {
        readonly SurfaceTool _st = new();
        public Builder() => _st.Begin(Mesh.PrimitiveType.Triangles);

        void V(Vector3 p, Vector3 n, Color c, Vector2 uv, float kind, float flex)
        {
            _st.SetColor(c);
            _st.SetNormal(n);
            _st.SetUV(uv);
            _st.SetUV2(new Vector2(kind, flex));
            _st.AddVertex(p);
        }

        /// <summary>A card from <paramref name="root"/> along <paramref name="along"/> (its length), <paramref name="across"/> half-width.</summary>
        public void Card(Vector3 root, Vector3 along, Vector3 across, Vector3 normal, Color c, float kind, float flexRoot, float flexTip)
        {
            var a = root - across; var b = root + across; var d = root + along + across; var e = root + along - across;
            V(a, normal, c, new Vector2(0, 0), kind, flexRoot); V(b, normal, c, new Vector2(1, 0), kind, flexRoot); V(d, normal, c, new Vector2(1, 1), kind, flexTip);
            V(a, normal, c, new Vector2(0, 0), kind, flexRoot); V(d, normal, c, new Vector2(1, 1), kind, flexTip); V(e, normal, c, new Vector2(0, 1), kind, flexTip);
        }

        /// <summary>A strip following a polyline (leaf blades), widths per point, V-folded along the middle.</summary>
        public void Strip(IReadOnlyList<Vector3> spine, IReadOnlyList<Vector3> side, float fold, Color c, float kind, float flexScale)
        {
            for (var i = 0; i < spine.Count - 1; i++)
            {
                float v0 = (float)i / (spine.Count - 1), v1 = (float)(i + 1) / (spine.Count - 1);
                for (var half = -1; half <= 1; half += 2)
                {
                    // Midrib and the edge of one half; the edge sits a little lower (the fold).
                    var m0 = spine[i]; var m1 = spine[i + 1];
                    var e0 = spine[i] + side[i] * half + Vector3.Down * fold * side[i].Length();
                    var e1 = spine[i + 1] + side[i + 1] * half + Vector3.Down * fold * side[i + 1].Length();
                    var n = (m1 - m0).Cross(e0 - m0).Normalized();
                    if (n.Y < 0) n = -n;
                    float u = half < 0 ? 0 : 1;
                    V(m0, n, c, new Vector2(0.5f, v0), kind, v0 * flexScale); V(e0, n, c, new Vector2(u, v0), kind, v0 * flexScale); V(e1, n, c, new Vector2(u, v1), kind, v1 * flexScale);
                    V(m0, n, c, new Vector2(0.5f, v0), kind, v0 * flexScale); V(e1, n, c, new Vector2(u, v1), kind, v1 * flexScale); V(m1, n, c, new Vector2(0.5f, v1), kind, v1 * flexScale);
                }
            }
        }

        /// <summary>A tapered round stem (banana pseudo-stem).</summary>
        public void Stem(Vector3 from, Vector3 to, float r0, float r1, Color c0, Color c1, int seg = 8)
        {
            var axis = (to - from).Normalized();
            var u = axis.Cross(Mathf.Abs(axis.Y) > 0.9f ? Vector3.Right : Vector3.Up).Normalized();
            var w = axis.Cross(u);
            for (var i = 0; i < seg; i++)
            {
                float a0 = i * Mathf.Tau / seg, a1 = (i + 1) * Mathf.Tau / seg;
                var d0 = u * Mathf.Cos(a0) + w * Mathf.Sin(a0);
                var d1 = u * Mathf.Cos(a1) + w * Mathf.Sin(a1);
                V(from + d0 * r0, d0, c0, new Vector2(0, 0), Solid, 0); V(from + d1 * r0, d1, c0, new Vector2(1, 0), Solid, 0); V(to + d1 * r1, d1, c1, new Vector2(1, 1), Solid, 0.3f);
                V(from + d0 * r0, d0, c0, new Vector2(0, 0), Solid, 0); V(to + d1 * r1, d1, c1, new Vector2(1, 1), Solid, 0.3f); V(to + d0 * r1, d0, c1, new Vector2(0, 1), Solid, 0.3f);
            }
        }

        public Mesh Commit()
        {
            var mesh = _st.Commit();
            mesh.SurfaceSetMaterial(0, Mat);
            return mesh;
        }
    }

    static Mesh Get(string key, System.Action<Builder, RandomNumberGenerator> make, ulong seed)
    {
        if (Cache.TryGetValue(key, out var m)) return m;
        var b = new Builder();
        make(b, new RandomNumberGenerator { Seed = seed });
        return Cache[key] = b.Commit();
    }

    /// <summary>
    /// Far-away fir (beyond ~300 m): trunk and three stacked cones fitted to the real tree's bounds, ~60 triangles
    /// instead of ~15 000, so a whole forest on the horizon costs almost nothing.
    /// </summary>
    public static Mesh FarFir(Aabb box, int variant) => Get($"farfir{variant}", (b, r) =>
    {
        var h = box.Size.Y;
        var rad = Mathf.Max(box.Size.X, box.Size.Z) / 2 * 0.8f;
        var c = box.GetCenter() with { Y = box.Position.Y };
        var bark = new Color(0.2f, 0.15f, 0.1f);
        var low = new Color(0.08f, 0.15f, 0.07f);
        var high = new Color(0.13f, 0.22f, 0.1f);
        b.Stem(c, c + Vector3.Up * h * 0.3f, h * 0.018f, h * 0.012f, bark, bark, 6);
        b.Stem(c + Vector3.Up * h * 0.1f, c + Vector3.Up * h * 0.58f, rad, rad * 0.08f, low, high, 8);
        b.Stem(c + Vector3.Up * h * 0.36f, c + Vector3.Up * h * 0.82f, rad * 0.74f, rad * 0.06f, low, high, 8);
        b.Stem(c + Vector3.Up * h * 0.6f, c + Vector3.Up * h, rad * 0.46f, 0.02f, low, high, 7);
    }, 1);

    /// <summary>Far-away broadleaf tree: trunk and a rounded crown (two cones) fitted to the real tree's bounds.</summary>
    public static Mesh FarBroad(Aabb box) => Get("farbroad", (b, r) =>
    {
        var h = box.Size.Y;
        var rad = Mathf.Max(box.Size.X, box.Size.Z) / 2 * 0.78f;
        var c = box.GetCenter() with { Y = box.Position.Y };
        var bark = new Color(0.22f, 0.17f, 0.12f);
        var low = new Color(0.1f, 0.17f, 0.07f);
        var high = new Color(0.17f, 0.26f, 0.1f);
        b.Stem(c, c + Vector3.Up * h * 0.5f, h * 0.035f, h * 0.025f, bark, bark, 6);
        b.Stem(c + Vector3.Up * h * 0.32f, c + Vector3.Up * h * 0.62f, rad * 0.35f, rad, low, high, 9);
        b.Stem(c + Vector3.Up * h * 0.62f, c + Vector3.Up * h, rad, rad * 0.2f, high, high, 9);
    }, 1);

    static Vector3 RandDir(RandomNumberGenerator r) => new Vector3(r.RandfRange(-1, 1), r.RandfRange(-1, 1), r.RandfRange(-1, 1)).Normalized();

    // ---- Wildflowers -------------------------------------------------------------------------------------------

    static readonly Color[][] Wild =
    [
        [new(0.95f, 0.95f, 0.92f), new(0.98f, 0.97f, 0.9f)],     // daisies
        [new(0.98f, 0.82f, 0.15f), new(0.95f, 0.7f, 0.1f)],      // yellow
        [new(0.55f, 0.35f, 0.8f), new(0.45f, 0.3f, 0.75f)],      // purple
        [new(0.88f, 0.22f, 0.12f), new(0.95f, 0.45f, 0.1f)],     // red / orange
        [new(0.92f, 0.55f, 0.75f), new(0.85f, 0.4f, 0.65f)],     // pink
    ];

    public static int WildKinds => Wild.Length;

    /// <summary>A clump of wildflowers ~0.5 m across: stems with two leaves each and a flower head facing the sky.</summary>
    public static Mesh Wildflowers(int variant) => Get($"wild{variant}", (b, r) =>
    {
        var cols = Wild[variant % Wild.Length];
        var stemCol = new Color(0.22f, 0.36f, 0.12f);
        var count = r.RandiRange(9, 14);
        for (var i = 0; i < count; i++)
        {
            var a = r.Randf() * Mathf.Tau;
            var root = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * Mathf.Sqrt(r.Randf()) * 0.25f;
            var h = r.RandfRange(0.22f, 0.5f);
            var lean = new Vector3(r.RandfRange(-0.08f, 0.08f), 0, r.RandfRange(-0.08f, 0.08f));
            var top = root + Vector3.Up * h + lean;
            var side = new Vector3(Mathf.Cos(a + 1.3f), 0, Mathf.Sin(a + 1.3f)) * 0.004f;
            b.Card(root, top - root, side, Vector3.Up, stemCol, Solid, 0, 1);
            // Two leaves low on the stem.
            for (var l = 0; l < 2; l++)
            {
                var la = a + l * Mathf.Pi + r.RandfRange(-0.5f, 0.5f);
                var out1 = new Vector3(Mathf.Cos(la), 0.5f, Mathf.Sin(la)).Normalized() * r.RandfRange(0.08f, 0.13f);
                var at = root + Vector3.Up * h * r.RandfRange(0.1f, 0.35f);
                var acr = out1.Cross(Vector3.Up).Normalized() * 0.018f;
                b.Card(at, out1, acr, Vector3.Up, stemCol.Lightened(0.1f), Leaf, 0.3f, 0.6f);
            }
            // Head: a flower card tilted towards the sky.
            var s = r.RandfRange(0.035f, 0.06f) * (variant == 0 ? 1.2f : 1f);
            var tilt = new Basis(Vector3.Up, r.Randf() * Mathf.Tau) * new Basis(Vector3.Right, -Mathf.Pi / 2 + r.RandfRange(-0.5f, 0.5f));
            var fy = tilt * Vector3.Up;
            var fx = tilt * Vector3.Right;
            var c = cols[r.RandiRange(0, cols.Length - 1)] * r.RandfRange(0.88f, 1.05f);
            c.A = 1;
            b.Card(top - fy * s, fy * 2 * s, fx * s, tilt * Vector3.Back, c, Flower, 1, 1);
        }
    }, (ulong)(1000 + variant));

    // ---- Weeds ------------------------------------------------------------------------------------------------

    /// <summary>
    /// A weed tuft pushing up through a crack or along a kerb after a year of nobody weeding: thin grass blades,
    /// a rosette of broad leaves (dandelion / plantain) and, on some, a seed stalk. 0.2–0.6 m.
    /// </summary>
    public static Mesh Weed(int variant) => Get($"weed{variant % 4}", (b, r) =>
    {
        var v = variant % 4;
        var grass = new Color(0.33f, 0.42f, 0.16f);
        var dry = new Color(0.55f, 0.5f, 0.28f);
        var leafCol = new Color(0.2f, 0.36f, 0.12f);
        var blades = v == 3 ? 4 : r.RandiRange(10, 18);
        for (var i = 0; i < blades; i++)
        {
            var a = r.Randf() * Mathf.Tau;
            var root = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * Mathf.Sqrt(r.Randf()) * 0.09f;
            var h = r.RandfRange(0.15f, v == 1 ? 0.6f : 0.4f);
            var lean = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * r.RandfRange(0.03f, 0.14f);
            var across = new Vector3(Mathf.Cos(a + 1.5f), 0, Mathf.Sin(a + 1.5f)) * r.RandfRange(0.005f, 0.009f);
            b.Card(root, Vector3.Up * h + lean, across, Vector3.Up, r.Randf() < 0.3f ? dry : grass * r.RandfRange(0.85f, 1.1f), Leaf, 0, 0.8f);
        }
        if (v != 1)
        {
            // Rosette of broad leaves lying almost flat.
            var leaves = r.RandiRange(5, 8);
            for (var l = 0; l < leaves; l++)
            {
                var la = l * Mathf.Tau / leaves + r.RandfRange(-0.3f, 0.3f);
                var out1 = new Vector3(Mathf.Cos(la), r.RandfRange(0.15f, 0.45f), Mathf.Sin(la)).Normalized() * r.RandfRange(0.1f, 0.18f);
                var acr = out1.Cross(Vector3.Up).Normalized() * r.RandfRange(0.025f, 0.04f);
                b.Card(Vector3.Up * 0.01f, out1, acr, Vector3.Up, leafCol * r.RandfRange(0.85f, 1.15f), Leaf, 0, 0.3f);
            }
        }
        if (v == 2 || v == 3)
        {
            // Seed stalks with a pale head.
            for (var s = 0; s < (v == 3 ? 3 : 1); s++)
            {
                var top = new Vector3(r.RandfRange(-0.06f, 0.06f), r.RandfRange(0.35f, 0.6f), r.RandfRange(-0.06f, 0.06f));
                b.Card(Vector3.Zero, top, new Vector3(0.003f, 0, 0.003f), Vector3.Up, dry, Solid, 0, 1);
                b.Card(top - Vector3.Up * 0.03f, Vector3.Up * 0.06f, new Vector3(0.03f, 0, 0), Vector3.Back, new Color(0.9f, 0.88f, 0.8f), Flower, 1, 1);
            }
        }
    }, (ulong)(3000 + variant % 4));

    // ---- Flowering shrubs -------------------------------------------------------------------------------------

    static readonly (Color Leaf, Color[] Flowers, float Density)[] Shrubs =
    [
        (new(0.13f, 0.3f, 0.09f), [new(0.86f, 0.08f, 0.1f), new(0.78f, 0.05f, 0.12f)], 0.22f),                 // hibiscus
        (new(0.17f, 0.33f, 0.1f), [new(0.86f, 0.16f, 0.55f), new(0.78f, 0.1f, 0.5f), new(0.9f, 0.3f, 0.62f)], 0.5f), // bougainvillea
        (new(0.12f, 0.26f, 0.08f), [new(0.95f, 0.36f, 0.1f), new(0.92f, 0.25f, 0.12f)], 0.35f),                 // ixora
        (new(0.16f, 0.32f, 0.1f), [new(0.98f, 0.82f, 0.16f)], 0.2f),                                          // allamanda
        (new(0.14f, 0.29f, 0.1f), [new(0.96f, 0.95f, 0.92f)], 0.18f),                                         // gardenia
        (new(0.15f, 0.31f, 0.09f), [], 0f),                                                                    // plain hedge shrub
    ];

    public static int ShrubKinds => Shrubs.Length;

    /// <summary>A rounded flowering shrub about <paramref name="size"/> m across (origin at the ground).</summary>
    public static Mesh Shrub(int variant, float size = 1.2f) => Get($"shrub{variant}_{size:0.0}", (b, r) =>
    {
        var (leafCol, flowers, density) = Shrubs[variant % Shrubs.Length];
        var rad = size / 2;
        var hgt = size * 0.85f;
        var centre = new Vector3(0, hgt * 0.55f, 0);
        // Woody stems at the base.
        for (var i = 0; i < 5; i++)
        {
            var a = r.Randf() * Mathf.Tau;
            var tip = centre + new Vector3(Mathf.Cos(a) * rad * 0.5f, r.RandfRange(-0.1f, 0.1f), Mathf.Sin(a) * rad * 0.5f);
            b.Stem(new Vector3(Mathf.Cos(a) * 0.04f, 0, Mathf.Sin(a) * 0.04f), tip, 0.02f, 0.008f, new Color(0.3f, 0.22f, 0.14f), new Color(0.25f, 0.28f, 0.12f), 5);
        }
        var leaves = (int)(560 * size);
        for (var i = 0; i < leaves; i++)
        {
            var d = RandDir(r);
            d.Y = d.Y * 0.8f + 0.05f;
            var depth = Mathf.Pow(r.Randf(), 0.35f);   // most leaves on the outer shell
            var p = centre + new Vector3(d.X * rad, d.Y * hgt * 0.5f, d.Z * rad) * depth;
            if (p.Y < 0.06f) p.Y = 0.06f + r.Randf() * 0.1f;
            var outward = (p - centre).Normalized();
            var along = (outward + RandDir(r) * 0.9f + Vector3.Down * 0.2f).Normalized() * r.RandfRange(0.08f, 0.14f) * Mathf.Max(size, 0.8f);
            var across = along.Cross(outward).Normalized() * along.Length() * 0.28f;
            if (across.LengthSquared() < 1e-6f) across = along.Cross(Vector3.Up).Normalized() * along.Length() * 0.28f;
            // Inner leaves darker (self-shadowed), a few yellowing ones.
            var shade = Mathf.Lerp(0.55f, 1.1f, depth) * r.RandfRange(0.85f, 1.15f);
            var c = leafCol * shade;
            if (r.Randf() < 0.04f) c = c.Lerp(new Color(0.5f, 0.45f, 0.15f), 0.6f);
            c.A = 1;
            var n = (outward + Vector3.Up * 0.5f).Normalized();
            b.Card(p - along * 0.15f, along, across, n, c, Leaf, depth * 0.8f, depth);
        }
        var nf = (int)(leaves * density * 0.3f);
        for (var i = 0; i < nf && flowers.Length > 0; i++)
        {
            var d = RandDir(r);
            d.Y = Mathf.Abs(d.Y) * 0.9f + 0.1f;
            var p = centre + new Vector3(d.X * rad, d.Y * hgt * 0.5f, d.Z * rad) * r.RandfRange(0.9f, 1.04f);
            var outward = (p - centre).Normalized();
            var up = Mathf.Abs(outward.Y) > 0.9f ? Vector3.Forward : Vector3.Up;
            var fx = outward.Cross(up).Normalized();
            var fy = fx.Cross(outward).Normalized();
            var s = r.RandfRange(0.035f, 0.06f) * (variant == 0 ? 1.6f : 1f) * Mathf.Max(size, 0.8f);
            var c = flowers[r.RandiRange(0, flowers.Length - 1)] * r.RandfRange(0.85f, 1.05f);
            c.A = 1;
            b.Card(p - fy * s, fy * 2 * s, fx * s, outward, c, Flower, 1, 1);
        }
    }, (ulong)(2000 + variant * 31 + (int)(size * 10)));

    // ---- Banana plant ------------------------------------------------------------------------------------------

    /// <summary>A banana plant (bananeira) 2.5–3.5 m tall: a fibrous pseudo-stem and big arching torn leaves.</summary>
    public static Mesh BananaPlant(int seed) => Get($"banana{seed % 4}", (b, r) =>
    {
        var h = r.RandfRange(1.6f, 2.2f);
        var lean = new Vector3(r.RandfRange(-0.12f, 0.12f), 0, r.RandfRange(-0.12f, 0.12f));
        var top = Vector3.Up * h + lean;
        b.Stem(Vector3.Zero, top, 0.13f, 0.08f, new Color(0.36f, 0.33f, 0.2f), new Color(0.38f, 0.48f, 0.2f), 10);
        // Dry leaf sheaths hanging off the stem.
        for (var i = 0; i < 3; i++)
        {
            var a = r.Randf() * Mathf.Tau;
            var at = top * r.RandfRange(0.25f, 0.7f);
            var o = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            b.Card(at + o * 0.1f, Vector3.Down * r.RandfRange(0.4f, 0.8f) + o * 0.08f, o.Cross(Vector3.Up) * 0.07f, o, new Color(0.42f, 0.33f, 0.2f), Leaf, 0, 0.2f);
        }
        var n = r.RandiRange(7, 10);
        for (var i = 0; i < n; i++)
        {
            var a = i * 2.4f + r.RandfRange(-0.3f, 0.3f);
            var age = (float)i / (n - 1);               // 0 = young, upright; 1 = old, drooping
            var dry = age > 0.85f && r.Randf() < 0.7f;
            var len = r.RandfRange(1.6f, 2.3f) * (dry ? 0.9f : 1f);
            var width = r.RandfRange(0.24f, 0.3f);
            var outDir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            var pitch = Mathf.Lerp(1.25f, 0.25f, age) + r.RandfRange(-0.12f, 0.12f);
            var dir = (outDir * Mathf.Cos(pitch) + Vector3.Up * Mathf.Sin(pitch)).Normalized();
            var droop = Mathf.Lerp(0.6f, 2.4f, age) * (dry ? 1.6f : 1f);
            var spine = new List<Vector3>();
            var side = new List<Vector3>();
            var p = top + Vector3.Up * r.RandfRange(-0.1f, 0.15f);
            const int seg = 12;
            for (var s = 0; s <= seg; s++)
            {
                spine.Add(p);
                var t = (float)s / seg;
                var across = dir.Cross(Vector3.Up).Normalized();
                if (across.LengthSquared() < 1e-4f) across = outDir.Cross(Vector3.Up).Normalized();
                // Twist the blade slightly along its length.
                across = across.Rotated(dir, Mathf.Sin(t * 2.2f + a) * 0.25f);
                side.Add(across * width);
                dir = (dir + Vector3.Down * droop * (1f / seg) * (0.4f + t)).Normalized();
                p += dir * len / seg;
            }
            var col = dry ? new Color(0.48f, 0.4f, 0.22f) : new Color(0.26f, 0.5f, 0.14f) * r.RandfRange(0.88f, 1.12f) + new Color(0.05f, 0.05f, 0) * (1 - age);
            col.A = 1;
            b.Strip(spine, side, dry ? 0.5f : 0.22f, col, Banana, dry ? 0.4f : 1.2f);
        }
    }, (ulong)(3000 + seed % 4));
}
