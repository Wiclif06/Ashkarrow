using System;
using System.Collections.Generic;
using Godot;

namespace Ashkarrow.Core;

/// <summary>
/// Drivable vehicle models, built in code from lofted cross-sections (curved body panels with real wheel arches, a
/// glass greenhouse with pillars, lights, trim) and PBR materials (clear-coated car paint, tinted glass, chrome,
/// rubber, matte armour). Ground at y = 0, front towards +Z, left side towards +X.
///   Sedan, Pickup4x4 — cars; Motorcycle (sport), DirtBike — bikes; ArmoredCarrier — 4x4 MRAP; Helicopter — light utility.
/// </summary>
public static class VehicleModels
{
    // ------------------------------------------------------------------ materials

    static readonly Dictionary<string, Material> Mats = new();

    static Material Mat(string key, Func<Material> make) => Mats.TryGetValue(key, out var m) ? m : Mats[key] = make();

    /// <summary>Automotive paint: metallic base under a glossy clear coat.</summary>
    public static Material Paint(Color c, bool matte = false) => Mat($"paint{c.ToHtml()}{matte}", () => new StandardMaterial3D
    {
        AlbedoColor = c, Metallic = matte ? 0.05f : 0.55f, Roughness = matte ? 0.78f : 0.32f,
        ClearcoatEnabled = !matte, Clearcoat = 1f, ClearcoatRoughness = 0.08f,
    });

    static Material Glass => Mat("glass", () => new StandardMaterial3D
    {
        AlbedoColor = new Color(0.06f, 0.08f, 0.09f, 0.82f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        Metallic = 0.85f, Roughness = 0.04f, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
    });
    static Material Chrome => Mat("chrome", () => new StandardMaterial3D { AlbedoColor = new Color(0.82f, 0.83f, 0.85f), Metallic = 1f, Roughness = 0.12f });
    static Material Alloy => Mat("alloy", () => new StandardMaterial3D { AlbedoColor = new Color(0.62f, 0.63f, 0.65f), Metallic = 0.9f, Roughness = 0.28f });
    static Material DarkAlloy => Mat("darkalloy", () => new StandardMaterial3D { AlbedoColor = new Color(0.16f, 0.16f, 0.17f), Metallic = 0.85f, Roughness = 0.35f });
    static Material Rubber => Mat("rubber", () => new StandardMaterial3D { AlbedoColor = new Color(0.035f, 0.035f, 0.038f), Roughness = 0.92f });
    static Material Plastic => Mat("plastic", () => new StandardMaterial3D { AlbedoColor = new Color(0.06f, 0.062f, 0.065f), Roughness = 0.7f });
    static Material Steel => Mat("steel", () => new StandardMaterial3D { AlbedoColor = new Color(0.3f, 0.31f, 0.32f), Metallic = 0.8f, Roughness = 0.45f });
    static Material Leather => Mat("leather", () => new StandardMaterial3D { AlbedoColor = new Color(0.05f, 0.045f, 0.045f), Roughness = 0.6f });
    static Material Disc => Mat("disc", () => new StandardMaterial3D { AlbedoColor = new Color(0.42f, 0.42f, 0.42f), Metallic = 0.9f, Roughness = 0.5f });
    static Material Caliper => Mat("caliper", () => new StandardMaterial3D { AlbedoColor = new Color(0.7f, 0.08f, 0.06f), Roughness = 0.4f });
    static Material Headlight => Mat("headlight", () => new StandardMaterial3D
    {
        AlbedoColor = new Color(0.95f, 0.96f, 1f), Metallic = 0.6f, Roughness = 0.05f, EmissionEnabled = true, Emission = new Color(0.9f, 0.92f, 1f), EmissionEnergyMultiplier = 0.6f,
    });
    static Material Taillight => Mat("taillight", () => new StandardMaterial3D
    {
        AlbedoColor = new Color(0.55f, 0.02f, 0.02f), Metallic = 0.3f, Roughness = 0.1f, EmissionEnabled = true, Emission = new Color(0.8f, 0.03f, 0.02f), EmissionEnergyMultiplier = 0.8f,
    });
    static Material Amber => Mat("amber", () => new StandardMaterial3D { AlbedoColor = new Color(0.95f, 0.5f, 0.05f), Roughness = 0.15f, EmissionEnabled = true, Emission = new Color(0.6f, 0.3f, 0f) });
    static Material Plate => Mat("plate", () => new StandardMaterial3D { AlbedoColor = new Color(0.9f, 0.9f, 0.88f), Roughness = 0.5f });
    static Material PlateBand => Mat("plateband", () => new StandardMaterial3D { AlbedoColor = new Color(0.05f, 0.2f, 0.55f), Roughness = 0.5f });
    static Material Seam => Mat("seam", () => new StandardMaterial3D { AlbedoColor = new Color(0.015f, 0.015f, 0.016f), Roughness = 0.9f });
    static Material Exhaust => Mat("exhaust", () => new StandardMaterial3D { AlbedoColor = new Color(0.5f, 0.45f, 0.42f), Metallic = 0.9f, Roughness = 0.35f });

    // ------------------------------------------------------------------ mesh builder

    sealed class Kit
    {
        // Primitives (indexed) and lofts (plain triangles) of one material go to separate surfaces: mixing them in one
        // SurfaceTool keeps only the indexed vertices.
        readonly Dictionary<(Material, bool), SurfaceTool> _parts = new();

        SurfaceTool St(Material m, bool loft = false)
        {
            if (_parts.TryGetValue((m, loft), out var st)) return st;
            st = new SurfaceTool();
            st.Begin(Mesh.PrimitiveType.Triangles);
            return _parts[(m, loft)] = st;
        }

        public Kit Prim(Material m, PrimitiveMesh mesh, Transform3D t)
        {
            St(m).AppendFrom(mesh, 0, t);
            return this;
        }

        public Kit Box(Material m, Vector3 c, Vector3 size, Basis? b = null) => Prim(m, new BoxMesh { Size = size }, new Transform3D(b ?? Basis.Identity, c));

        /// <summary>Cylinder along the given axis (default X).</summary>
        public Kit Cyl(Material m, Vector3 c, float r, float len, Basis? b = null, int seg = 20, float r2 = -1) =>
            Prim(m, new CylinderMesh { TopRadius = r2 < 0 ? r : r2, BottomRadius = r, Height = len, RadialSegments = seg, Rings = 1 },
                new Transform3D((b ?? Basis.Identity) * new Basis(Vector3.Back, Mathf.Pi / 2), c));

        public Kit Ball(Material m, Vector3 c, Vector3 size, Basis? b = null) =>
            Prim(m, new SphereMesh { Radius = 0.5f, Height = 1, RadialSegments = 20, Rings = 10 }, new Transform3D((b ?? Basis.Identity) * Basis.FromScale(size), c));

        /// <summary>A bar from a to b (square section).</summary>
        public Kit Beam(Material m, Vector3 a, Vector3 b, float thick, float depth = -1)
        {
            var d = b - a;
            var len = d.Length();
            if (len < 1e-4f) return this;
            var z = d / len;
            var up = Mathf.Abs(z.Dot(Vector3.Up)) > 0.95f ? Vector3.Right : Vector3.Up;
            var x = up.Cross(z).Normalized();
            var y = z.Cross(x);
            return Box(m, (a + b) / 2, new Vector3(thick, depth < 0 ? thick : depth, len), new Basis(x, y, z));
        }

        /// <summary>A round tube from a to b.</summary>
        public Kit Tube(Material m, Vector3 a, Vector3 b, float r, int seg = 12, float r2 = -1)
        {
            var d = b - a;
            var len = d.Length();
            if (len < 1e-4f) return this;
            var y = d / len;
            var side = Mathf.Abs(y.Dot(Vector3.Right)) > 0.95f ? Vector3.Forward : Vector3.Right;
            var z = side.Cross(y).Normalized();
            var x = y.Cross(z);
            return Prim(m, new CylinderMesh { TopRadius = r2 < 0 ? r : r2, BottomRadius = r, Height = len, RadialSegments = seg, Rings = 1 }, new Transform3D(new Basis(x, y, z), (a + b) / 2));
        }

        /// <summary>
        /// A surface through rings of points (each ring the same count). closed: rings are loops. Normals are smooth
        /// (from the grid) unless flat. Caps close the first/last ring with a fan around its centre.
        /// </summary>
        public Kit Loft(Material m, IReadOnlyList<Vector3[]> rings, bool closed = true, bool capStart = true, bool capEnd = true, bool flat = false)
        {
            var st = St(m, loft: true);
            int nr = rings.Count, np = rings[0].Length;
            var segs = closed ? np : np - 1;
            Vector3 P(int i, int j) => rings[Math.Clamp(i, 0, nr - 1)][((j % np) + np) % np];
            Vector3 N(int i, int j)
            {
                var jm = closed ? j - 1 : Math.Max(j - 1, 0);
                var jp = closed ? j + 1 : Math.Min(j + 1, np - 1);
                var t1 = P(i, jp) - P(i, jm);
                var t2 = P(i + 1, j) - P(i - 1, j);
                var n = t2.Cross(t1);
                if (n.LengthSquared() < 1e-12f) n = t1.Cross(Vector3.Forward);
                n = n.Normalized();
                // Outward: away from the ring's centre.
                var c = Vector3.Zero;
                foreach (var q in rings[Math.Clamp(i, 0, nr - 1)]) c += q;
                c /= np;
                return n.Dot(P(i, j) - c) < 0 ? -n : n;
            }
            void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 na, Vector3 nb, Vector3 nc)
            {
                if (flat)
                {
                    var f = (b - a).Cross(c - a);
                    if (f.LengthSquared() < 1e-14f) return;
                    f = f.Normalized();
                    if (f.Dot(na + nb + nc) < 0) f = -f;
                    na = nb = nc = f;
                }
                // Wind counter-clockwise seen from outside (Godot front faces are clockwise from the camera, so flip).
                var face = (b - a).Cross(c - a);
                if (face.Dot(na + nb + nc) > 0) { (b, c) = (c, b); (nb, nc) = (nc, nb); }
                st.SetNormal(na); st.AddVertex(a);
                st.SetNormal(nb); st.AddVertex(b);
                st.SetNormal(nc); st.AddVertex(c);
            }
            for (var i = 0; i < nr - 1; i++)
                for (var j = 0; j < segs; j++)
                {
                    var j2 = (j + 1) % np;
                    Vector3 a = P(i, j), b = P(i, j2), c = P(i + 1, j2), d = P(i + 1, j);
                    Vector3 na = N(i, j), nb = N(i, j2), nc = N(i + 1, j2), nd = N(i + 1, j);
                    Tri(a, b, c, na, nb, nc);
                    Tri(a, c, d, na, nc, nd);
                }
            void Cap(int i, bool start)
            {
                var c = Vector3.Zero;
                foreach (var q in rings[i]) c += q;
                c /= np;
                var other = Vector3.Zero;
                foreach (var q in rings[start ? Math.Min(1, nr - 1) : Math.Max(nr - 2, 0)]) other += q;
                other /= np;
                var n = (c - other).Normalized();
                if (n == Vector3.Zero) return;
                for (var j = 0; j < segs; j++)
                {
                    var a = rings[i][j];
                    var b = rings[i][(j + 1) % np];
                    var f = (b - a).Cross(c - a);
                    if (f.Dot(n) > 0) (a, b) = (b, a);
                    st.SetNormal(n); st.AddVertex(a);
                    st.SetNormal(n); st.AddVertex(b);
                    st.SetNormal(n); st.AddVertex(c);
                }
            }
            if (capStart) Cap(0, true);
            if (capEnd) Cap(nr - 1, false);
            return this;
        }

        public ArrayMesh Done()
        {
            var mesh = new ArrayMesh();
            foreach (var ((mat, _), st) in _parts)
            {
                st.Commit(mesh);
                mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, mat);
            }
            return mesh;
        }
    }

    /// <summary>
    /// One cross-section at depth z: a super-ellipse from yb (bottom) to yt (top) whose half width goes from hb at the
    /// bottom to ht at the top (tumblehome). Higher n = squarer.
    /// </summary>
    static Vector3[] Section(float z, float yb, float yt, float hb, float ht, float n = 5, int count = 28, float cx = 0)
    {
        var pts = new Vector3[count];
        for (var k = 0; k < count; k++)
        {
            var t = Mathf.Tau * k / count;
            float c = Mathf.Cos(t), s = Mathf.Sin(t);
            var x = Mathf.Sign(c) * Mathf.Pow(Mathf.Abs(c), 2f / n);
            var y = Mathf.Sign(s) * Mathf.Pow(Mathf.Abs(s), 2f / n);
            var f = (y + 1) / 2;
            var hw = Mathf.Lerp(hb, ht, f);
            pts[k] = new Vector3(cx + x * hw, Mathf.Lerp(yb, yt, f), z);
        }
        return pts;
    }

    /// <summary>A polygon section (x, y) at depth z, for angular armour.</summary>
    static Vector3[] Poly(float z, params Vector2[] pts)
    {
        var r = new Vector3[pts.Length];
        for (var i = 0; i < pts.Length; i++) r[i] = new Vector3(pts[i].X, pts[i].Y, z);
        return r;
    }

    static float Smooth(float a, float b, float t) => Mathf.Lerp(a, b, Mathf.SmoothStep(0, 1, Mathf.Clamp(t, 0, 1)));

    /// <summary>Piecewise-linear profile through (z, value) pairs sorted by z, smoothed between keys.</summary>
    static float Profile(float z, params (float Z, float V)[] keys)
    {
        if (z <= keys[0].Z) return keys[0].V;
        for (var i = 1; i < keys.Length; i++)
            if (z <= keys[i].Z) return Smooth(keys[i - 1].V, keys[i].V, (z - keys[i - 1].Z) / (keys[i].Z - keys[i - 1].Z));
        return keys[^1].V;
    }

    static readonly Basis Flip = new(Vector3.Up, Mathf.Pi);

    // ------------------------------------------------------------------ cars

    /// <summary>Dimensions shared by the body and the physics (wheel placement).</summary>
    public record Layout(float Length, float Width, float Height, float WheelRadius, float TyreWidth, float Axle, float Track, float FrontAxleZ, float RearAxleZ);

    public static readonly Dictionary<string, Layout> Layouts = new()
    {
        ["Sedan"] = new(4.62f, 1.82f, 1.46f, 0.335f, 0.235f, 1.38f, 0.775f, 1.42f, -1.34f),
        ["Pickup4x4"] = new(5.32f, 1.9f, 1.84f, 0.4f, 0.27f, 1.6f, 0.8f, 1.75f, -1.48f),
        ["Motorcycle"] = new(2.06f, 0.74f, 1.14f, 0.305f, 0.17f, 0.7f, 0f, 0.7f, -0.7f),
        ["DirtBike"] = new(2.18f, 0.84f, 1.26f, 0.35f, 0.13f, 0.74f, 0f, 0.76f, -0.72f),
        ["ArmoredCarrier"] = new(5.8f, 2.5f, 2.62f, 0.56f, 0.4f, 1.8f, 1.0f, 1.85f, -1.75f),
        ["Helicopter"] = new(10.2f, 1.6f, 3.1f, 0f, 0f, 0f, 0f, 0f, 0f),
    };

    static readonly Dictionary<string, ArrayMesh> Cache = new();

    public static ArrayMesh Body(string type, Color paint)
    {
        var key = $"{type}|{paint.ToHtml()}";
        if (Cache.TryGetValue(key, out var m)) return m;
        var k = new Kit();
        switch (type)
        {
            case "Pickup4x4": Pickup(k, paint); break;
            case "Motorcycle": SportBike(k, paint); break;
            case "DirtBike": DirtBike(k, paint); break;
            case "ArmoredCarrier": Armored(k, paint); break;
            case "Helicopter": Helicopter(k, paint); break;
            default: Sedan(k, paint); break;
        }
        return Cache[key] = k.Done();
    }

    /// <summary>Lower body of a car: one loft from nose to tail with wheel arches cut in the bottom line.</summary>
    static void LowerBody(Kit k, Material paint, Layout l, float zFrom, float zTo, Func<float, float> top, float noseRound, float tailRound, float sill = 0.2f, int steps = 64)
    {
        var rings = new List<Vector3[]>();
        var arch = l.WheelRadius + 0.06f;
        for (var i = 0; i <= steps; i++)
        {
            var z = Mathf.Lerp(zTo, zFrom, i / (float)steps);   // tail → nose
            var yb = sill;
            foreach (var az in new[] { l.FrontAxleZ, l.RearAxleZ })
            {
                var dz = z - az;
                if (Mathf.Abs(dz) < arch) yb = Mathf.Max(yb, l.WheelRadius + Mathf.Sqrt(arch * arch - dz * dz) * 0.92f);
            }
            var yt = top(z);
            var hw = l.Width / 2;
            // Plan view: rounded corners at the nose and tail; side view: the ends roll under and over.
            var un = Mathf.Clamp((z - (zFrom - noseRound)) / noseRound, 0, 1);
            var ut = Mathf.Clamp(((zTo + tailRound) - z) / tailRound, 0, 1);
            var u = Mathf.Max(un, ut);
            var round = 1 - Mathf.Sqrt(1 - u * u);
            hw *= 1 - 0.2f * round;
            var bulge = (yt - yb) * 0.2f * round;
            yb = Mathf.Min(yb + bulge * (un > 0 ? 1.2f : 0.8f), yt - 0.05f);
            yt -= bulge * 0.5f;
            rings.Add(Section(z, yb, yt, hw * 0.97f, hw * 0.93f, 6f, 36));
        }
        k.Loft(paint, rings);
        // Dark wheel wells inside the arches.
        foreach (var az in new[] { l.FrontAxleZ, l.RearAxleZ })
            k.Cyl(Seam, new Vector3(0, l.WheelRadius, az), arch - 0.01f, l.Width - 0.12f, seg: 24);
    }

    /// <summary>Glass greenhouse between the beltline and the roof, with a painted roof panel and A/B/C pillars.</summary>
    static void Greenhouse(Kit k, Material paint, Layout l, float belt, float roof, float zW0, float zW1, float zR1, float zR0, float hwBelt, float hwRoof, float bPillarZ)
    {
        float RoofAt(float z) => z > zW1 ? Mathf.Lerp(roof, belt, (z - zW1) / (zW0 - zW1)) : z < zR1 ? Mathf.Lerp(roof, belt, (zR1 - z) / (zR1 - zR0)) : roof + 0.02f * Mathf.Sin((z - zR1) / (zW1 - zR1) * Mathf.Pi);
        var rings = new List<Vector3[]>();
        const int steps = 40;
        for (var i = 0; i <= steps; i++)
        {
            var z = Mathf.Lerp(zR0, zW0, i / (float)steps);
            var yt = Mathf.Max(RoofAt(z), belt + 0.01f);
            rings.Add(Section(z, belt - 0.03f, yt, hwBelt, hwRoof, 7f, 32));
        }
        k.Loft(Glass, rings);
        // Roof skin, slightly proud of the glass.
        var roofRings = new List<Vector3[]>();
        for (var i = 0; i <= 20; i++)
        {
            var z = Mathf.Lerp(zR1 - 0.06f, zW1 + 0.05f, i / 20f);
            var y = RoofAt(z);
            roofRings.Add(Section(z, y - 0.05f, y + 0.012f, hwRoof + 0.012f, hwRoof - 0.06f, 8f, 28));
        }
        k.Loft(paint, roofRings);
        foreach (var s in new[] { -1f, 1f })
        {
            // A pillar along the windscreen edge, C pillar along the back glass, B pillar between the doors.
            k.Beam(paint, new Vector3(s * (hwBelt - 0.015f), belt, zW0 - 0.04f), new Vector3(s * (hwRoof + 0.004f), roof - 0.01f, zW1), 0.065f, 0.05f);
            k.Beam(paint, new Vector3(s * (hwBelt - 0.015f), belt, zR0 + 0.04f), new Vector3(s * (hwRoof + 0.004f), roof - 0.01f, zR1), 0.11f, 0.05f);
            k.Beam(Plastic, new Vector3(s * (hwBelt + 0.006f), belt, bPillarZ), new Vector3(s * (hwRoof + 0.01f), roof - 0.01f, bPillarZ), 0.09f, 0.03f);
            // Window frame line along the roof edge.
            k.Beam(Plastic, new Vector3(s * (hwRoof + 0.012f), roof - 0.035f, zW1 - 0.02f), new Vector3(s * (hwRoof + 0.012f), roof - 0.035f, zR1 + 0.02f), 0.012f, 0.025f);
            // Chrome belt trim under the side glass.
            k.Beam(Chrome, new Vector3(s * (hwBelt + 0.006f), belt + 0.005f, zW0 - 0.1f), new Vector3(s * (hwBelt + 0.006f), belt + 0.005f, zR0 + 0.1f), 0.008f, 0.012f);
        }
    }

    static void Mirrors(Kit k, Material paint, float x, float y, float z)
    {
        foreach (var s in new[] { -1f, 1f })
        {
            k.Beam(Plastic, new Vector3(s * (x - 0.06f), y, z), new Vector3(s * (x + 0.06f), y + 0.02f, z - 0.03f), 0.03f);
            k.Ball(paint, new Vector3(s * (x + 0.1f), y + 0.06f, z - 0.03f), new Vector3(0.1f, 0.12f, 0.07f));
            k.Box(Glass, new Vector3(s * (x + 0.1f), y + 0.06f, z - 0.068f), new Vector3(0.08f, 0.09f, 0.006f));
        }
    }

    static void Plates(Kit k, float frontZ, float frontY, float rearZ, float rearY)
    {
        foreach (var (z, y, d) in new[] { (frontZ, frontY, 1f), (rearZ, rearY, -1f) })
        {
            k.Box(Plate, new Vector3(0, y, z), new Vector3(0.4f, 0.13f, 0.01f));
            k.Box(PlateBand, new Vector3(0, y + 0.05f, z + d * 0.002f), new Vector3(0.4f, 0.03f, 0.01f));
        }
    }

    static void Sedan(Kit k, Color c)
    {
        var l = Layouts["Sedan"];
        var paint = Paint(c);
        var L = l.Length; var hw = l.Width / 2;
        float nose = L / 2, tail = -L / 2;
        const float belt = 0.96f, roof = 1.44f;
        float Top(float z) => Profile(z, (tail, 0.86f), (tail + 0.25f, 0.98f), (-1.25f, 1.0f), (-1.05f, belt), (0.8f, belt), (1.25f, 0.9f), (nose - 0.25f, 0.8f), (nose, 0.7f));
        LowerBody(k, paint, l, nose, tail, Top, 0.42f, 0.32f);
        Greenhouse(k, paint, l, belt, roof, 0.85f, -0.05f, -0.95f, -1.42f, hw - 0.08f, hw - 0.27f, -0.42f);
        // Bonnet crease lines and the shut line of the boot.
        foreach (var s in new[] { -1f, 1f }) k.Beam(Seam, new Vector3(s * 0.45f, 0.92f, 0.85f), new Vector3(s * 0.42f, 0.81f, nose - 0.2f), 0.006f, 0.004f);
        k.Beam(Seam, new Vector3(-0.6f, 1.002f, -1.45f), new Vector3(0.6f, 1.002f, -1.45f), 0.006f, 0.004f);
        // Front: grille, bumper lip, fog lights, headlights.
        k.Box(Plastic, new Vector3(0, 0.6f, nose - 0.06f), new Vector3(0.78f, 0.17f, 0.08f));
        for (var i = 0; i < 4; i++) k.Box(Chrome, new Vector3(0, 0.54f + i * 0.04f, nose - 0.015f), new Vector3(0.74f, 0.008f, 0.012f));
        k.Box(Plastic, new Vector3(0, 0.28f, nose - 0.14f), new Vector3(l.Width - 0.2f, 0.09f, 0.18f));
        k.Box(Plastic, new Vector3(0, 0.37f, nose - 0.04f), new Vector3(0.9f, 0.09f, 0.04f));
        foreach (var s in new[] { -1f, 1f })
        {
            k.Ball(Headlight, new Vector3(s * 0.6f, 0.72f, nose - 0.17f), new Vector3(0.42f, 0.12f, 0.24f), new Basis(Vector3.Up, s * 0.35f));
            k.Ball(Chrome, new Vector3(s * 0.6f, 0.715f, nose - 0.18f), new Vector3(0.44f, 0.135f, 0.22f), new Basis(Vector3.Up, s * 0.35f));
            k.Cyl(Headlight, new Vector3(s * 0.62f, 0.36f, nose - 0.08f), 0.045f, 0.03f, new Basis(Vector3.Up, Mathf.Pi / 2));
            // Rear lights wrapping round the corner.
            k.Ball(Taillight, new Vector3(s * 0.66f, 0.88f, tail + 0.12f), new Vector3(0.42f, 0.13f, 0.18f), new Basis(Vector3.Up, -s * 0.4f));
            k.Box(Amber, new Vector3(s * (hw - 0.02f), 0.74f, nose - 0.45f), new Vector3(0.02f, 0.03f, 0.08f));
            // Door shut lines, handles, sill.
            foreach (var z in new[] { 0.78f, -0.42f, -1.28f })
                k.Beam(Seam, new Vector3(s * (hw - 0.005f), 0.32f, z), new Vector3(s * (hw - 0.01f), belt - 0.01f, z + (z > 0 ? 0.04f : -0.02f)), 0.008f, 0.005f);
            foreach (var z in new[] { 0.05f, -1.0f })
                k.Box(Chrome, new Vector3(s * (hw - 0.002f), 0.86f, z), new Vector3(0.018f, 0.025f, 0.13f));
            k.Box(Plastic, new Vector3(s * (hw - 0.04f), 0.23f, -0.03f), new Vector3(0.07f, 0.07f, 2.2f));
        }
        k.Box(Plastic, new Vector3(0, 0.3f, tail + 0.12f), new Vector3(l.Width - 0.16f, 0.12f, 0.2f));
        k.Cyl(Exhaust, new Vector3(-0.55f, 0.24f, tail + 0.06f), 0.035f, 0.14f, new Basis(Vector3.Up, Mathf.Pi / 2));
        Mirrors(k, paint, hw - 0.05f, belt + 0.02f, 0.74f);
        Plates(k, nose - 0.005f, 0.42f, tail + 0.005f, 0.63f);
        k.Box(Plastic, new Vector3(0, 0.17f, 0), new Vector3(l.Width - 0.3f, 0.04f, L - 0.9f));   // floor pan
        k.Beam(Plastic, new Vector3(0, roof + 0.02f, -0.85f), new Vector3(0, roof + 0.06f, -0.95f), 0.02f);   // antenna
    }

    static void Pickup(Kit k, Color c)
    {
        var l = Layouts["Pickup4x4"];
        var paint = Paint(c);
        var L = l.Length; var hw = l.Width / 2;
        float nose = L / 2, tail = -L / 2;
        const float belt = 1.2f, roof = 1.82f;
        var cabBack = -0.62f;
        float Top(float z) => Profile(z, (cabBack, belt), (0.95f, belt), (1.45f, 1.16f), (nose - 0.2f, 1.1f), (nose, 0.98f));
        LowerBody(k, paint, l, nose, cabBack, Top, 0.3f, 0.06f, 0.36f, 48);
        Greenhouse(k, paint, l, belt, roof, 1.0f, 0.28f, -0.5f, -0.6f, hw - 0.07f, hw - 0.2f, -0.12f);
        // Load bed: floor, sides with arches, tailgate.
        var bedFront = cabBack - 0.04f;
        var bedLen = bedFront - (tail + 0.02f);
        var bz = (bedFront + tail + 0.02f) / 2;
        var bedRings = new List<Vector3[]>();
        foreach (var s in new[] { -1f, 1f })
        {
            var rings = new List<Vector3[]>();
            for (var i = 0; i <= 24; i++)
            {
                var z = Mathf.Lerp(tail + 0.02f, bedFront, i / 24f);
                var yb = 0.42f;
                var dz = z - l.RearAxleZ;
                var arch = l.WheelRadius + 0.08f;
                if (Mathf.Abs(dz) < arch) yb = Mathf.Max(yb, l.WheelRadius + Mathf.Sqrt(arch * arch - dz * dz) * 0.92f);
                rings.Add(Section(z, yb, belt + 0.02f, 0.09f, 0.07f, 6, 16, s * (hw - 0.08f)));
            }
            k.Loft(paint, rings);
            k.Box(Plastic, new Vector3(s * (hw - 0.08f), belt + 0.03f, bz), new Vector3(0.15f, 0.02f, bedLen));   // bed rail cap
        }
        k.Box(paint, new Vector3(0, 0.55f, bz), new Vector3(l.Width - 0.3f, 0.06f, bedLen));
        k.Box(Plastic, new Vector3(0, 0.585f, bz), new Vector3(l.Width - 0.32f, 0.01f, bedLen - 0.05f));
        k.Box(paint, new Vector3(0, (0.55f + belt) / 2, bedFront + 0.02f), new Vector3(l.Width - 0.25f, belt - 0.5f, 0.05f));
        k.Box(paint, new Vector3(0, (0.48f + belt) / 2, tail + 0.05f), new Vector3(l.Width - 0.18f, belt - 0.46f, 0.07f));
        k.Box(Chrome, new Vector3(0, belt - 0.12f, tail + 0.012f), new Vector3(0.2f, 0.04f, 0.01f));
        // Front: tall grille with chrome bars, bumper, lights.
        k.Box(Plastic, new Vector3(0, 0.86f, nose - 0.05f), new Vector3(1.1f, 0.34f, 0.08f));
        for (var i = 0; i < 3; i++) k.Box(Chrome, new Vector3(0, 0.76f + i * 0.1f, nose - 0.005f), new Vector3(1.06f, 0.025f, 0.014f));
        k.Box(Steel, new Vector3(0, 0.5f, nose + 0.02f), new Vector3(l.Width - 0.08f, 0.2f, 0.16f));
        k.Box(Steel, new Vector3(0, 0.45f, tail - 0.02f), new Vector3(l.Width - 0.1f, 0.16f, 0.14f));
        foreach (var s in new[] { -1f, 1f })
        {
            k.Box(Headlight, new Vector3(s * 0.74f, 0.9f, nose - 0.07f), new Vector3(0.3f, 0.18f, 0.06f));
            k.Box(Chrome, new Vector3(s * 0.74f, 0.9f, nose - 0.075f), new Vector3(0.33f, 0.21f, 0.05f));
            k.Box(Taillight, new Vector3(s * (hw - 0.05f), 0.98f, tail + 0.03f), new Vector3(0.1f, 0.36f, 0.04f));
            foreach (var z in new[] { 0.98f, 0.18f, -0.58f })
                k.Beam(Seam, new Vector3(s * (hw - 0.005f), 0.5f, z), new Vector3(s * (hw - 0.01f), belt - 0.01f, z), 0.008f, 0.005f);
            foreach (var z in new[] { 0.3f, -0.48f }) k.Box(Chrome, new Vector3(s * (hw - 0.002f), 1.1f, z), new Vector3(0.018f, 0.028f, 0.14f));
            // Running board and fender flares.
            k.Box(Plastic, new Vector3(s * (hw - 0.02f), 0.4f, 0.2f), new Vector3(0.18f, 0.04f, 1.4f));
            foreach (var az in new[] { l.FrontAxleZ, l.RearAxleZ })
            {
                var r = l.WheelRadius + 0.1f;
                var prev = Vector3.Zero;
                for (var a = 0; a <= 10; a++)
                {
                    var t = Mathf.Pi * a / 10;
                    var p = new Vector3(s * (hw + 0.02f), l.WheelRadius + Mathf.Sin(t) * r, az + Mathf.Cos(t) * r);
                    if (a > 0) k.Beam(Plastic, prev, p, 0.08f, 0.05f);
                    prev = p;
                }
            }
        }
        Mirrors(k, paint, hw - 0.04f, belt + 0.04f, 0.92f);
        Plates(k, nose + 0.1f, 0.5f, tail + 0.01f, 0.72f);
        k.Box(Steel, new Vector3(0, 0.36f, 0), new Vector3(1.0f, 0.12f, L - 1.0f));   // ladder frame
        k.Cyl(Exhaust, new Vector3(-0.6f, 0.34f, tail + 0.1f), 0.04f, 0.2f, new Basis(Vector3.Up, Mathf.Pi / 2));
    }

    // ------------------------------------------------------------------ wheels

    /// <summary>
    /// A road wheel centred on its axle (axis X): a lofted tyre with rounded shoulders and tread blocks, an alloy (or
    /// steel) rim with spokes, hub and lug nuts, and the brake disc behind. right: the outer face looks towards −X.
    /// </summary>
    public static ArrayMesh Wheel(string type, bool right)
    {
        var key = $"wheel|{type}|{right}";
        if (Cache.TryGetValue(key, out var m)) return m;
        var l = Layouts.GetValueOrDefault(type) ?? Layouts["Sedan"];
        float R = l.WheelRadius, w = l.TyreWidth;
        var bike = type is "Motorcycle" or "DirtBike";
        var knobby = type is "DirtBike" or "ArmoredCarrier" or "Pickup4x4";
        var rim = bike ? R * 0.6f : type == "ArmoredCarrier" ? R * 0.56f : R * 0.66f;
        var k = new Kit();
        var o = right ? -1f : 1f;   // outer side
        // Tyre cross-section (x, radius): inner sidewall up to the tread, across, and down the outer sidewall.
        var prof = new List<Vector2>();
        const int sh = 6;
        var corner = bike ? w * 0.48f : w * 0.22f;
        for (var i = 0; i <= sh; i++)
        {
            var a = Mathf.Pi / 2 * i / sh;
            prof.Add(new Vector2(-w / 2 + corner - Mathf.Cos(a) * corner, R - corner + Mathf.Sin(a) * corner));
        }
        for (var i = 0; i <= sh; i++)
        {
            var a = Mathf.Pi / 2 * i / sh;
            prof.Add(new Vector2(w / 2 - corner + Mathf.Sin(a) * corner, R - corner + Mathf.Cos(a) * corner));
        }
        prof.Insert(0, new Vector2(-w / 2 + 0.01f, rim));
        prof.Add(new Vector2(w / 2 - 0.01f, rim));
        var rings = new List<Vector3[]>();
        var seg = knobby ? 64 : 56;
        for (var i = 0; i <= seg; i++)
        {
            var t = Mathf.Tau * i / seg;
            var groove = (i % 2 == 0 ? 1f : 0f) * (knobby ? 0.022f : 0.006f);
            var ring = new Vector3[prof.Count];
            for (var j = 0; j < prof.Count; j++)
            {
                var r = prof[j].Y;
                if (r > R - corner * 0.6f) r -= groove;
                ring[j] = new Vector3(prof[j].X, Mathf.Cos(t) * r, Mathf.Sin(t) * r);
            }
            rings.Add(ring);
        }
        // Rings here go around the axle; loft them as an open profile swept round (first == last).
        k.Loft(Rubber, rings, closed: false, capStart: false, capEnd: false);
        // Rim barrel and face.
        var face = o * w * 0.3f;
        var rimMat = type == "ArmoredCarrier" ? Paint(new Color(0.24f, 0.27f, 0.18f), true) : type == "Pickup4x4" ? DarkAlloy : Alloy;
        k.Cyl(rimMat, new Vector3(0, 0, 0), rim, w * 0.9f, seg: 32);
        k.Cyl(Seam, new Vector3(face + o * 0.004f, 0, 0), rim * 0.93f, 0.01f, seg: 32);
        if (!bike)
        {
            k.Cyl(Disc, new Vector3(-o * w * 0.1f, 0, 0), rim * 0.82f, 0.025f, seg: 28);
            k.Box(Caliper, new Vector3(-o * w * 0.05f, rim * 0.62f, -rim * 0.2f), new Vector3(0.05f, rim * 0.25f, rim * 0.35f));
        }
        var spokes = type switch { "ArmoredCarrier" => 0, "Pickup4x4" => 6, "Motorcycle" => 3, "DirtBike" => 0, _ => 5 };
        if (spokes == 0)
        {
            if (type == "DirtBike")
            {
                // Wire-spoked rim: thin spokes from the hub to the rim.
                k.Cyl(Alloy, Vector3.Zero, rim, 0.03f, seg: 32);
                for (var i = 0; i < 24; i++)
                {
                    var a = Mathf.Tau * i / 24;
                    var side = i % 2 == 0 ? 0.03f : -0.03f;
                    k.Tube(Chrome, new Vector3(side, Mathf.Cos(a + 0.3f) * 0.05f, Mathf.Sin(a + 0.3f) * 0.05f), new Vector3(0, Mathf.Cos(a) * rim, Mathf.Sin(a) * rim), 0.0025f, 4);
                }
                k.Cyl(Alloy, Vector3.Zero, 0.055f, 0.1f, seg: 16);
            }
            else
            {
                // Steel military rim: dished disc with bolt ring and a central-tyre-inflation hub.
                k.Cyl(rimMat, new Vector3(face, 0, 0), rim * 0.95f, 0.03f, seg: 32);
                k.Cyl(rimMat, new Vector3(face + o * 0.05f, 0, 0), rim * 0.45f, 0.08f, seg: 24);
                for (var i = 0; i < 10; i++)
                {
                    var a = Mathf.Tau * i / 10;
                    k.Cyl(Steel, new Vector3(face + o * 0.03f, Mathf.Cos(a) * rim * 0.72f, Mathf.Sin(a) * rim * 0.72f), 0.018f, 0.03f, seg: 6);
                }
                k.Cyl(Steel, new Vector3(face + o * 0.1f, 0, 0), 0.05f, 0.04f, seg: 12);
            }
        }
        else
        {
            for (var i = 0; i < spokes; i++)
            {
                var a = Mathf.Tau * i / spokes;
                foreach (var tw in bike ? new[] { 0f } : new[] { -0.09f, 0.09f })
                {
                    var dir = new Vector3(0, Mathf.Cos(a + tw), Mathf.Sin(a + tw));
                    k.Beam(rimMat, new Vector3(face, 0, 0) + dir * rim * 0.22f, new Vector3(face - o * 0.01f, 0, 0) + dir * rim * 0.96f, bike ? 0.035f : 0.022f, 0.03f);
                }
            }
            k.Cyl(rimMat, new Vector3(face + o * 0.01f, 0, 0), rim * 0.26f, 0.04f, seg: 20);
            if (!bike)
                for (var i = 0; i < 5; i++)
                {
                    var a = Mathf.Tau * i / 5 + 0.3f;
                    k.Cyl(Chrome, new Vector3(face + o * 0.03f, Mathf.Cos(a) * rim * 0.16f, Mathf.Sin(a) * rim * 0.16f), 0.012f, 0.02f, seg: 6);
                }
            k.Cyl(Chrome, new Vector3(face + o * 0.035f, 0, 0), rim * 0.08f, 0.02f, seg: 12);
        }
        return Cache[key] = k.Done();
    }

    // ------------------------------------------------------------------ motorcycles

    /// <summary>Steering head of a bike: where the fork turns (z, y) and its rake from vertical (radians).</summary>
    public static (Vector3 Head, float Rake) BikeHead(string type) => type == "DirtBike"
        ? (new Vector3(0, 1.02f, 0.44f), 0.47f)
        : (new Vector3(0, 0.98f, 0.42f), 0.42f);

    /// <summary>
    /// The turning front of a bike (fork legs, triple clamps, bars, front fender, headlight on the sport bike),
    /// built in the steering frame: origin at the steering head, −Y down the fork, +Z forward.
    /// </summary>
    public static ArrayMesh BikeFront(string type, Color c)
    {
        var key = $"front|{type}|{c.ToHtml()}";
        if (Cache.TryGetValue(key, out var m)) return m;
        var k = new Kit();
        var l = Layouts[type];
        var (head, rake) = BikeHead(type);
        // Front axle in the steering frame: down the fork, a little ahead (offset).
        var toAxle = new Basis(Vector3.Right, -rake).Inverse() * (new Vector3(0, l.WheelRadius, l.FrontAxleZ) - head);
        var legTop = new Vector3(0, 0.08f, 0.03f);
        var dirt = type == "DirtBike";
        var paint = Paint(c);
        foreach (var s in new[] { -1f, 1f })
        {
            var x = s * (dirt ? 0.1f : 0.09f);
            k.Tube(dirt ? Chrome : Paint(new Color(0.75f, 0.6f, 0.15f)), new Vector3(x, legTop.Y, toAxle.Z), new Vector3(x, toAxle.Y + 0.45f, toAxle.Z), 0.022f, 12);
            k.Tube(dirt ? DarkAlloy : Alloy, new Vector3(x, toAxle.Y + 0.5f, toAxle.Z), new Vector3(x, toAxle.Y - 0.02f, toAxle.Z), 0.032f, 12);
            if (!dirt)
            {
                k.Cyl(Disc, new Vector3(s * 0.06f, toAxle.Y, toAxle.Z), l.WheelRadius * 0.62f, 0.008f, seg: 28);
                k.Box(Caliper, new Vector3(s * 0.075f, toAxle.Y + 0.1f, toAxle.Z - 0.12f), new Vector3(0.03f, 0.1f, 0.06f));
            }
        }
        k.Box(DarkAlloy, new Vector3(0, 0.1f, toAxle.Z), new Vector3(0.26f, 0.04f, 0.08f));   // top clamp
        k.Box(DarkAlloy, new Vector3(0, -0.06f, toAxle.Z), new Vector3(0.26f, 0.05f, 0.09f));
        if (dirt)
        {
            // Wide braced bars, number plate, tall fender.
            k.Tube(DarkAlloy, new Vector3(-0.42f, 0.24f, toAxle.Z - 0.08f), new Vector3(0.42f, 0.24f, toAxle.Z - 0.08f), 0.014f);
            k.Tube(DarkAlloy, new Vector3(-0.15f, 0.27f, toAxle.Z - 0.08f), new Vector3(0.15f, 0.27f, toAxle.Z - 0.08f), 0.01f);
            foreach (var s in new[] { -1f, 1f })
            {
                k.Tube(Rubber, new Vector3(s * 0.32f, 0.24f, toAxle.Z - 0.08f), new Vector3(s * 0.44f, 0.24f, toAxle.Z - 0.08f), 0.02f);
                k.Tube(DarkAlloy, new Vector3(s * 0.04f, 0.12f, toAxle.Z), new Vector3(s * 0.05f, 0.24f, toAxle.Z - 0.08f), 0.012f);
            }
            k.Box(Paint(new Color(0.95f, 0.95f, 0.93f)), new Vector3(0, 0.02f, toAxle.Z + 0.11f), new Vector3(0.24f, 0.26f, 0.02f), new Basis(Vector3.Right, -0.25f));
            k.Box(Headlight, new Vector3(0, 0.0f, toAxle.Z + 0.125f), new Vector3(0.08f, 0.06f, 0.01f), new Basis(Vector3.Right, -0.25f));
            var fr = new List<Vector3[]>();
            for (var i = 0; i <= 12; i++)
            {
                var z = Mathf.Lerp(toAxle.Z - 0.22f, toAxle.Z + 0.38f, i / 12f);
                var y = toAxle.Y + l.WheelRadius + 0.2f + 0.08f * Mathf.Sin(i / 12f * Mathf.Pi) - (i > 8 ? (i - 8) * 0.015f : 0);
                fr.Add(Section(z, y - 0.012f, y + 0.012f, 0.075f, 0.065f, 4, 12));
            }
            k.Loft(paint, fr);
        }
        else
        {
            // Clip-on bars below the top clamp, low front fender.
            foreach (var s in new[] { -1f, 1f })
            {
                k.Tube(DarkAlloy, new Vector3(s * 0.09f, 0.02f, toAxle.Z), new Vector3(s * 0.32f, 0.0f, toAxle.Z - 0.12f), 0.013f);
                k.Tube(Rubber, new Vector3(s * 0.24f, 0.005f, toAxle.Z - 0.08f), new Vector3(s * 0.34f, -0.003f, toAxle.Z - 0.13f), 0.019f);
                k.Box(Steel, new Vector3(s * 0.25f, 0.03f, toAxle.Z - 0.05f), new Vector3(0.12f, 0.008f, 0.02f));   // levers
            }
            var fr = new List<Vector3[]>();
            for (var i = 0; i <= 12; i++)
            {
                var a = Mathf.Lerp(-0.4f, 1.6f, i / 12f);
                var r = l.WheelRadius + 0.05f;
                var z = toAxle.Z + Mathf.Sin(a) * r;
                var y = toAxle.Y + Mathf.Cos(a) * r;
                fr.Add(Section(z, y - 0.01f, y + 0.01f, 0.075f, 0.075f, 4, 10));
            }
            k.Loft(paint, fr);
        }
        return Cache[key] = k.Done();
    }

    static void SportBike(Kit k, Color c)
    {
        var l = Layouts["Motorcycle"];
        var paint = Paint(c);
        var black = Paint(new Color(0.03f, 0.03f, 0.035f));
        var (head, _) = BikeHead("Motorcycle");
        var pivot = new Vector3(0, 0.5f, -0.16f);
        // Twin-spar aluminium frame from the steering head to the swing-arm pivot.
        foreach (var s in new[] { -1f, 1f })
        {
            k.Beam(Alloy, head + new Vector3(s * 0.05f, -0.02f, -0.04f), new Vector3(s * 0.15f, 0.82f, 0.08f), 0.04f, 0.1f);
            k.Beam(Alloy, new Vector3(s * 0.15f, 0.82f, 0.08f), pivot + new Vector3(s * 0.13f, 0.08f, 0), 0.04f, 0.12f);
            // Swing arm to the rear axle, chain on the left.
            k.Beam(Alloy, pivot + new Vector3(s * 0.12f, 0, 0), new Vector3(s * 0.1f, l.WheelRadius, l.RearAxleZ), 0.04f, 0.08f);
        }
        k.Beam(Steel, pivot + new Vector3(0.16f, 0.04f, 0.1f), new Vector3(0.14f, l.WheelRadius + 0.03f, l.RearAxleZ), 0.012f, 0.03f);
        k.Cyl(Steel, new Vector3(0.14f, l.WheelRadius, l.RearAxleZ), 0.11f, 0.01f, seg: 24);
        // Engine: inline four, cylinders tilted forward, crankcase, headers, under-seat exhaust.
        k.Box(DarkAlloy, new Vector3(0, 0.42f, 0.08f), new Vector3(0.36f, 0.24f, 0.4f));
        k.Box(DarkAlloy, new Vector3(0, 0.6f, 0.2f), new Vector3(0.32f, 0.26f, 0.2f), new Basis(Vector3.Right, -0.45f));
        k.Box(Steel, new Vector3(0, 0.72f, 0.26f), new Vector3(0.3f, 0.06f, 0.16f), new Basis(Vector3.Right, -0.45f));
        for (var i = 0; i < 4; i++)
        {
            var x = -0.105f + i * 0.07f;
            k.Tube(Exhaust, new Vector3(x, 0.55f, 0.34f), new Vector3(x * 0.5f, 0.26f, 0.22f), 0.017f, 8);
        }
        k.Tube(Exhaust, new Vector3(0, 0.25f, 0.18f), new Vector3(-0.12f, 0.3f, -0.4f), 0.03f, 10);
        k.Tube(Exhaust, new Vector3(-0.13f, 0.32f, -0.38f), new Vector3(-0.16f, 0.48f, -0.78f), 0.06f, 16, 0.05f);
        k.Cyl(Seam, new Vector3(-0.16f, 0.48f, -0.79f), 0.035f, 0.02f, new Basis(Vector3.Up, Mathf.Pi / 2));
        // Fuel tank.
        var tank = new List<Vector3[]>();
        for (var i = 0; i <= 16; i++)
        {
            var z = Mathf.Lerp(-0.2f, 0.32f, i / 16f);
            var t = i / 16f;
            var top = 0.98f + 0.06f * Mathf.Sin(t * Mathf.Pi) - 0.08f * t * t;
            var hw = 0.13f + 0.04f * Mathf.Sin(t * Mathf.Pi);
            tank.Add(Section(z, 0.78f, top, hw * 0.9f, hw * 0.75f, 3.5f, 24));
        }
        k.Loft(paint, tank);
        // Fairing: nose with twin headlights, side panels, tinted screen.
        var fair = new List<Vector3[]>();
        for (var i = 0; i <= 20; i++)
        {
            var t = i / 20f;
            var z = Mathf.Lerp(0.2f, 0.86f, t);
            var yt = Mathf.Lerp(0.98f, 0.9f, t * t);
            var yb = Mathf.Lerp(0.36f, 0.72f, t * t);
            var hw = Mathf.Lerp(0.2f, 0.05f, t * t * t);
            fair.Add(Section(z, yb, yt, hw * 0.75f, hw, 3f, 28));
        }
        k.Loft(paint, fair);
        foreach (var s in new[] { -1f, 1f })
        {
            k.Ball(Headlight, new Vector3(s * 0.06f, 0.82f, 0.83f), new Vector3(0.09f, 0.045f, 0.06f), new Basis(Vector3.Up, s * 0.5f));
            k.Box(black, new Vector3(s * 0.2f, 0.52f, 0.15f), new Vector3(0.02f, 0.18f, 0.3f), new Basis(Vector3.Up, -s * 0.12f));   // vents
            k.Box(Amber, new Vector3(s * 0.12f, 0.88f, 0.7f), new Vector3(0.025f, 0.015f, 0.05f));
            // Rider pegs and rear-set controls.
            k.Tube(Steel, new Vector3(s * 0.13f, 0.38f, -0.18f), new Vector3(s * 0.21f, 0.38f, -0.2f), 0.012f);
        }
        k.Box(Glass, new Vector3(0, 1.02f, 0.62f), new Vector3(0.28f, 0.2f, 0.006f), new Basis(Vector3.Right, -1.0f));
        k.Box(Plastic, new Vector3(0, 0.95f, 0.5f), new Vector3(0.2f, 0.1f, 0.06f), new Basis(Vector3.Right, -0.6f));   // dash
        // Seat and tail unit with the tail light.
        k.Ball(Leather, new Vector3(0, 0.84f, -0.32f), new Vector3(0.24f, 0.08f, 0.42f));
        var tail = new List<Vector3[]>();
        for (var i = 0; i <= 14; i++)
        {
            var t = i / 14f;
            var z = Mathf.Lerp(-0.86f, -0.2f, t);
            var yt = Mathf.Lerp(0.98f, 0.84f, t);
            var yb = Mathf.Lerp(0.88f, 0.62f, t);
            tail.Add(Section(z, yb, yt, Mathf.Lerp(0.05f, 0.14f, t), Mathf.Lerp(0.04f, 0.12f, t), 4, 20));
        }
        k.Loft(paint, tail);
        k.Box(Taillight, new Vector3(0, 0.93f, -0.865f), new Vector3(0.09f, 0.03f, 0.01f));
        k.Beam(black, new Vector3(0, 0.78f, -0.8f), new Vector3(0, 0.58f, -0.98f), 0.03f, 0.08f);   // plate hanger
        k.Box(Plate, new Vector3(0, 0.52f, -1.0f), new Vector3(0.18f, 0.12f, 0.006f), new Basis(Vector3.Right, 0.3f));
        // Rear shock and rear fender hugger.
        k.Tube(Paint(new Color(0.8f, 0.6f, 0.1f)), pivot + new Vector3(0, 0.02f, -0.02f), new Vector3(0, 0.78f, -0.24f), 0.028f);
    }

    static void DirtBike(Kit k, Color c)
    {
        var l = Layouts["DirtBike"];
        var paint = Paint(c);
        var white = Paint(new Color(0.94f, 0.94f, 0.92f));
        var (head, _) = BikeHead("DirtBike");
        var pivot = new Vector3(0, 0.56f, -0.14f);
        // Steel cradle frame.
        foreach (var s in new[] { -1f, 1f })
        {
            k.Tube(Paint(new Color(0.15f, 0.15f, 0.16f)), head + new Vector3(s * 0.03f, -0.04f, -0.02f), new Vector3(s * 0.1f, 0.86f, -0.1f), 0.018f);
            k.Tube(Paint(new Color(0.15f, 0.15f, 0.16f)), new Vector3(s * 0.1f, 0.86f, -0.1f), pivot + new Vector3(s * 0.1f, 0.06f, 0), 0.018f);
            k.Tube(Paint(new Color(0.15f, 0.15f, 0.16f)), head + new Vector3(s * 0.03f, -0.12f, -0.04f), new Vector3(s * 0.06f, 0.3f, 0.18f), 0.016f);
            k.Tube(Paint(new Color(0.15f, 0.15f, 0.16f)), new Vector3(s * 0.06f, 0.3f, 0.18f), pivot + new Vector3(s * 0.08f, -0.1f, 0.02f), 0.016f);
            k.Beam(Alloy, pivot + new Vector3(s * 0.1f, 0, 0), new Vector3(s * 0.09f, l.WheelRadius, l.RearAxleZ), 0.03f, 0.07f);
            k.Tube(Steel, new Vector3(s * 0.1f, 0.86f, -0.1f), new Vector3(s * 0.07f, 0.92f, -0.72f), 0.012f);   // subframe
            k.Tube(Steel, new Vector3(s * 0.15f, 0.42f, -0.16f), new Vector3(s * 0.22f, 0.42f, -0.17f), 0.014f);   // pegs
            // Radiator shrouds in the team colour.
            k.Box(paint, new Vector3(s * 0.15f, 0.82f, 0.18f), new Vector3(0.02f, 0.2f, 0.3f), new Basis(Vector3.Up, s * 0.25f) * new Basis(Vector3.Right, -0.2f));
            k.Box(white, new Vector3(s * 0.13f, 0.78f, -0.62f), new Vector3(0.02f, 0.14f, 0.32f), new Basis(Vector3.Right, -0.15f));   // number boards
        }
        // Single-cylinder engine with a high pipe on the right.
        k.Box(DarkAlloy, new Vector3(0, 0.42f, 0.04f), new Vector3(0.26f, 0.24f, 0.32f));
        k.Box(DarkAlloy, new Vector3(0, 0.62f, 0.12f), new Vector3(0.16f, 0.2f, 0.16f), new Basis(Vector3.Right, -0.25f));
        k.Tube(Exhaust, new Vector3(0, 0.6f, 0.22f), new Vector3(-0.08f, 0.45f, 0.34f), 0.022f);
        k.Tube(Exhaust, new Vector3(-0.08f, 0.45f, 0.34f), new Vector3(-0.14f, 0.55f, -0.2f), 0.026f);
        k.Tube(DarkAlloy, new Vector3(-0.15f, 0.6f, -0.25f), new Vector3(-0.15f, 0.82f, -0.75f), 0.055f, 16);
        // Slim tank, long flat seat, high rear fender.
        k.Ball(paint, new Vector3(0, 0.95f, 0.12f), new Vector3(0.24f, 0.18f, 0.36f));
        k.Box(Leather, new Vector3(0, 0.99f, -0.34f), new Vector3(0.2f, 0.07f, 0.74f), new Basis(Vector3.Right, -0.04f));
        var rear = new List<Vector3[]>();
        for (var i = 0; i <= 12; i++)
        {
            var t = i / 12f;
            var z = Mathf.Lerp(-1.08f, -0.5f, t);
            var y = Mathf.Lerp(1.0f, 0.95f, t);
            rear.Add(Section(z, y - 0.012f, y + 0.012f, Mathf.Lerp(0.07f, 0.12f, t), Mathf.Lerp(0.06f, 0.11f, t), 4, 12));
        }
        k.Loft(white, rear);
        k.Box(Taillight, new Vector3(0, 0.96f, -1.06f), new Vector3(0.05f, 0.025f, 0.01f));
        // Long rear shock with the spring.
        k.Tube(Paint(new Color(0.85f, 0.35f, 0.05f)), pivot + new Vector3(0, 0.04f, 0), new Vector3(0, 0.86f, -0.26f), 0.03f);
    }

    // ------------------------------------------------------------------ armoured carrier

    static void Armored(Kit k, Color c)
    {
        var l = Layouts["ArmoredCarrier"];
        var paint = Paint(c, matte: true);
        var dark = Paint(c.Darkened(0.35f), matte: true);
        var L = l.Length; var hw = l.Width / 2;
        float nose = L / 2, tail = -L / 2;
        // Hull: V-shaped belly (blast deflection), slab sides angled in, flat-faced crew cab.
        var hull = new List<Vector3[]>();
        for (var i = 0; i <= 30; i++)
        {
            var z = Mathf.Lerp(tail, nose, i / 30f);
            var yTop = Profile(z, (tail, 2.36f), (1.1f, 2.36f), (1.45f, 1.66f), (nose - 0.25f, 1.5f), (nose, 1.32f));
            var yMid = Mathf.Min(yTop - 0.05f, 1.15f);
            var yKeel = Profile(z, (tail, 0.72f), (tail + 0.3f, 0.6f), (nose - 0.5f, 0.6f), (nose, 0.86f));
            var side = hw - 0.02f;
            var cab = yTop > 1.9f;
            hull.Add(Poly(z,
                new Vector2(0, yKeel),
                new Vector2(side * 0.55f, yKeel + 0.18f),
                new Vector2(side, yMid),
                new Vector2(cab ? side * 0.9f : side * 0.96f, yTop - 0.06f),
                new Vector2(cab ? side * 0.86f : side * 0.9f, yTop),
                new Vector2(-(cab ? side * 0.86f : side * 0.9f), yTop),
                new Vector2(-(cab ? side * 0.9f : side * 0.96f), yTop - 0.06f),
                new Vector2(-side, yMid),
                new Vector2(-side * 0.55f, yKeel + 0.18f)));
        }
        k.Loft(paint, hull, flat: true);
        // Wheel arches: big boxed fenders over each wheel with dark wells.
        foreach (var s in new[] { -1f, 1f })
            foreach (var az in new[] { l.FrontAxleZ, l.RearAxleZ })
            {
                k.Box(dark, new Vector3(s * (hw - 0.18f), l.WheelRadius + 0.18f, az), new Vector3(0.5f, 0.75f, l.WheelRadius * 2 + 0.25f));
                k.Box(paint, new Vector3(s * (hw + 0.02f), l.WheelRadius + 0.64f, az), new Vector3(0.18f, 0.06f, l.WheelRadius * 2 + 0.35f));
            }
        // Armoured glass: small thick panes in heavy frames.
        foreach (var s in new[] { -1f, 1f })
        {
            k.Box(Glass, new Vector3(s * 0.48f, 2.0f, 1.2f), new Vector3(0.72f, 0.48f, 0.06f), new Basis(Vector3.Right, -0.22f));
            k.Box(dark, new Vector3(s * 0.48f, 2.0f, 1.185f), new Vector3(0.8f, 0.56f, 0.05f), new Basis(Vector3.Right, -0.22f));
            foreach (var z in new[] { 0.55f, -0.45f, -1.45f })
            {
                k.Box(Glass, new Vector3(s * (hw * 0.89f + 0.02f), 1.98f, z), new Vector3(0.05f, 0.32f, 0.5f), new Basis(Vector3.Forward, s * 0.1f));
                k.Box(dark, new Vector3(s * (hw * 0.89f + 0.005f), 1.98f, z), new Vector3(0.05f, 0.4f, 0.58f), new Basis(Vector3.Forward, s * 0.1f));
            }
            // Door outlines, hinges and grab handles on the side doors.
            foreach (var z in new[] { 0.95f, -0.05f, -1.05f })
                k.Beam(Seam, new Vector3(s * (hw + 0.002f), 0.95f, z), new Vector3(s * (hw * 0.88f + 0.01f), 2.3f, z), 0.01f, 0.01f);
            foreach (var z in new[] { 0.45f, -0.55f })
            {
                k.Beam(Steel, new Vector3(s * (hw + 0.04f), 1.45f, z - 0.15f), new Vector3(s * (hw + 0.04f), 1.45f, z + 0.15f), 0.025f);
                k.Box(dark, new Vector3(s * (hw + 0.01f), 1.75f, z + 0.42f), new Vector3(0.04f, 0.1f, 0.06f));
            }
            // Steps, side stowage boxes, mirrors, headlights in cages, tail lights.
            k.Box(Steel, new Vector3(s * (hw + 0.05f), 0.68f, 0.0f), new Vector3(0.2f, 0.04f, 0.5f));
            k.Box(dark, new Vector3(s * (hw + 0.04f), 1.05f, -0.0f), new Vector3(0.16f, 0.32f, 1.0f));
            k.Beam(Steel, new Vector3(s * (hw - 0.05f), 2.1f, 1.38f), new Vector3(s * (hw + 0.3f), 2.15f, 1.45f), 0.03f);
            k.Box(Plastic, new Vector3(s * (hw + 0.32f), 2.0f, 1.45f), new Vector3(0.05f, 0.32f, 0.2f));
            k.Box(Glass, new Vector3(s * (hw + 0.32f), 2.0f, 1.42f), new Vector3(0.04f, 0.28f, 0.01f));
            k.Box(Headlight, new Vector3(s * 0.85f, 1.32f, nose + 0.02f), new Vector3(0.22f, 0.14f, 0.04f));
            for (var i = 0; i < 3; i++) k.Box(Steel, new Vector3(s * 0.85f, 1.27f + i * 0.05f, nose + 0.06f), new Vector3(0.24f, 0.012f, 0.012f));
            k.Box(Taillight, new Vector3(s * 0.95f, 1.1f, tail - 0.01f), new Vector3(0.14f, 0.1f, 0.03f));
            k.Box(Amber, new Vector3(s * 0.95f, 0.98f, tail - 0.01f), new Vector3(0.14f, 0.06f, 0.03f));
            // Grab rails on the roof edge.
            k.Tube(Steel, new Vector3(s * (hw * 0.75f), 2.42f, 0.9f), new Vector3(s * (hw * 0.75f), 2.42f, -2.4f), 0.018f);
        }
        // Front: brush guard / winch bumper, grille slats, tow hooks.
        k.Box(dark, new Vector3(0, 0.9f, nose + 0.1f), new Vector3(l.Width - 0.2f, 0.28f, 0.22f));
        k.Box(Steel, new Vector3(0, 0.92f, nose + 0.2f), new Vector3(0.5f, 0.2f, 0.12f));
        for (var i = 0; i < 6; i++) k.Box(dark, new Vector3(-0.5f + i * 0.2f, 1.36f, nose - 0.08f), new Vector3(0.06f, 0.22f, 0.18f), new Basis(Vector3.Right, 0.5f));
        foreach (var s in new[] { -1f, 1f })
        {
            k.Tube(Steel, new Vector3(s * 1.05f, 0.85f, nose + 0.2f), new Vector3(s * 1.0f, 1.55f, nose + 0.05f), 0.04f);
            k.Cyl(Paint(new Color(0.75f, 0.1f, 0.05f), true), new Vector3(s * 0.6f, 0.8f, nose + 0.23f), 0.04f, 0.1f, new Basis(Vector3.Up, Mathf.Pi / 2));
        }
        k.Tube(Steel, new Vector3(-1.05f, 1.55f, nose + 0.05f), new Vector3(1.05f, 1.55f, nose + 0.05f), 0.04f);
        // Rear: big door with a window, spare wheel mounted on it, ladder.
        k.Box(dark, new Vector3(0.2f, 1.5f, tail - 0.02f), new Vector3(0.9f, 1.4f, 0.05f));
        k.Box(Glass, new Vector3(0.2f, 1.95f, tail - 0.05f), new Vector3(0.35f, 0.25f, 0.03f));
        k.Prim(Rubber, new TorusMesh { InnerRadius = l.WheelRadius * 0.55f, OuterRadius = l.WheelRadius, Rings = 24, RingSegments = 10 },
            new Transform3D(new Basis(Vector3.Right, Mathf.Pi / 2) * Basis.FromScale(new Vector3(1, 1.4f, 1)), new Vector3(-0.65f, 1.45f, tail - 0.3f)));
        k.Cyl(paint, new Vector3(-0.65f, 1.45f, tail - 0.3f), l.WheelRadius * 0.56f, 0.3f, new Basis(Vector3.Up, Mathf.Pi / 2), 24);
        for (var i = 0; i < 6; i++) k.Box(Steel, new Vector3(0.85f, 0.85f + i * 0.25f, tail - 0.06f), new Vector3(0.36f, 0.03f, 0.03f));
        // Roof: turret ring with a hatch and gun shield, antennas.
        k.Cyl(dark, new Vector3(0, 2.42f, -0.3f), 0.55f, 0.12f, new Basis(Vector3.Forward, Mathf.Pi / 2), 32);
        k.Cyl(paint, new Vector3(0, 2.5f, -0.3f), 0.42f, 0.05f, new Basis(Vector3.Forward, Mathf.Pi / 2), 28);
        k.Box(paint, new Vector3(0, 2.75f, 0.15f), new Vector3(0.9f, 0.45f, 0.05f), new Basis(Vector3.Right, -0.15f));
        foreach (var s in new[] { -1f, 1f }) k.Box(paint, new Vector3(s * 0.48f, 2.72f, -0.05f), new Vector3(0.05f, 0.38f, 0.42f), new Basis(Vector3.Up, s * 0.4f));
        k.Tube(Plastic, new Vector3(0.95f, 2.4f, -2.5f), new Vector3(0.95f, 3.6f, -2.55f), 0.008f, 6);
        k.Tube(Plastic, new Vector3(-0.95f, 2.4f, -2.5f), new Vector3(-0.95f, 3.3f, -2.52f), 0.008f, 6);
        k.Box(Steel, new Vector3(0, 0.55f, 0), new Vector3(1.2f, 0.25f, L - 1.4f));   // chassis
    }

    // ------------------------------------------------------------------ helicopter

    /// <summary>Main rotor hub and the two blades (spun by the vehicle), centred on the mast at the origin.</summary>
    public static ArrayMesh Rotor(bool tail)
    {
        var key = $"rotor{tail}";
        if (Cache.TryGetValue(key, out var m)) return m;
        var k = new Kit();
        var blade = Paint(new Color(0.08f, 0.08f, 0.085f));
        if (tail)
        {
            k.Cyl(DarkAlloy, Vector3.Zero, 0.06f, 0.1f, seg: 12);
            foreach (var s in new[] { -1f, 1f })
                k.Box(blade, new Vector3(0, s * 0.42f, 0), new Vector3(0.015f, 0.8f, 0.1f), new Basis(Vector3.Up, 0.15f * s));
            k.Box(Paint(new Color(0.9f, 0.1f, 0.05f)), new Vector3(0, 0.79f, 0), new Vector3(0.017f, 0.06f, 0.1f));
            k.Box(Paint(new Color(0.9f, 0.1f, 0.05f)), new Vector3(0, -0.79f, 0), new Vector3(0.017f, 0.06f, 0.1f));
        }
        else
        {
            k.Cyl(DarkAlloy, Vector3.Zero, 0.16f, 0.2f, new Basis(Vector3.Forward, Mathf.Pi / 2), 16);
            k.Box(DarkAlloy, new Vector3(0, 0.05f, 0), new Vector3(0.7f, 0.08f, 0.16f));
            foreach (var s in new[] { -1f, 1f })
            {
                // Blade with a slight droop and a tapered tip.
                k.Box(blade, new Vector3(s * 2.75f, 0.03f, 0), new Vector3(5.0f, 0.035f, 0.3f), new Basis(Vector3.Forward, -s * 0.01f));
                k.Box(Paint(new Color(0.95f, 0.85f, 0.1f)), new Vector3(s * 5.15f, 0.0f, 0), new Vector3(0.2f, 0.037f, 0.3f));
            }
        }
        return Cache[key] = k.Done();
    }

    /// <summary>Where the rotors turn on the airframe.</summary>
    public static readonly Vector3 MainRotorAt = new(0, 3.02f, -0.1f), TailRotorAt = new(0.2f, 2.35f, -6.35f);

    static void Helicopter(Kit k, Color c)
    {
        var paint = Paint(c);
        var white = Paint(new Color(0.92f, 0.92f, 0.9f));
        const float nose = 2.15f, cabBack = -1.35f;
        // Lower fuselage: rounded nose, flat floor, sides curving in.
        var low = new List<Vector3[]>();
        for (var i = 0; i <= 36; i++)
        {
            var z = Mathf.Lerp(cabBack - 0.6f, nose, i / 36f);
            var yb = Profile(z, (cabBack - 0.6f, 1.0f), (cabBack, 0.62f), (1.2f, 0.58f), (nose - 0.2f, 0.78f), (nose, 1.05f));
            var yt = Profile(z, (cabBack - 0.6f, 1.95f), (cabBack, 1.62f), (0.7f, 1.4f), (nose - 0.3f, 1.25f), (nose, 1.12f));
            var hw = Profile(z, (cabBack - 0.6f, 0.42f), (cabBack, 0.78f), (1.3f, 0.78f), (nose - 0.15f, 0.46f), (nose, 0.18f));
            low.Add(Section(z, yb, yt, hw * 0.85f, hw, 4f, 32));
        }
        k.Loft(paint, low);
        // Glass canopy over the cockpit, bubble shaped, with the roof and door frames.
        var glass = new List<Vector3[]>();
        for (var i = 0; i <= 30; i++)
        {
            var z = Mathf.Lerp(-0.15f, nose - 0.12f, i / 30f);
            var yb = Profile(z, (-0.15f, 1.6f), (0.7f, 1.38f), (nose - 0.3f, 1.22f), (nose - 0.12f, 1.12f));
            var yt = Profile(z, (-0.15f, 2.22f), (0.6f, 2.18f), (1.4f, 1.85f), (nose - 0.12f, 1.14f));
            var hw = Profile(z, (-0.15f, 0.76f), (1.2f, 0.74f), (nose - 0.25f, 0.45f), (nose - 0.12f, 0.2f));
            glass.Add(Section(z, yb - 0.02f, yt, hw, hw * 0.78f, 3.2f, 32));
        }
        k.Loft(Glass, glass);
        // Cabin roof, engine and transmission cowling behind the mast, exhausts.
        var cowl = new List<Vector3[]>();
        for (var i = 0; i <= 24; i++)
        {
            var z = Mathf.Lerp(cabBack - 0.65f, 0.35f, i / 24f);
            var yt = Profile(z, (cabBack - 0.65f, 2.0f), (cabBack, 2.5f), (-0.2f, 2.62f), (0.35f, 2.2f));
            var yb = Profile(z, (cabBack - 0.65f, 1.6f), (0.35f, 1.6f));
            var hw = Profile(z, (cabBack - 0.65f, 0.35f), (cabBack, 0.62f), (0.35f, 0.7f));
            cowl.Add(Section(z, yb, yt, hw, hw * 0.55f, 3.5f, 28));
        }
        k.Loft(paint, cowl);
        foreach (var s in new[] { -1f, 1f })
        {
            k.Tube(Exhaust, new Vector3(s * 0.22f, 2.42f, -1.5f), new Vector3(s * 0.34f, 2.5f, -1.95f), 0.07f, 14);
            k.Box(Seam, new Vector3(s * 0.45f, 2.3f, -0.9f), new Vector3(0.02f, 0.12f, 0.4f), new Basis(Vector3.Forward, s * 0.6f));   // intake grille
            // Door frames and the door seams.
            k.Beam(white, new Vector3(s * 0.77f, 1.38f, 0.66f), new Vector3(s * 0.6f, 2.18f, 0.6f), 0.05f, 0.05f);
            k.Beam(white, new Vector3(s * 0.78f, 1.56f, -0.14f), new Vector3(s * 0.62f, 2.2f, -0.14f), 0.06f, 0.06f);
            k.Beam(Seam, new Vector3(s * 0.79f, 0.7f, -0.16f), new Vector3(s * 0.79f, 1.55f, -0.16f), 0.01f, 0.01f);
            k.Beam(Seam, new Vector3(s * 0.79f, 0.68f, -1.25f), new Vector3(s * 0.79f, 1.6f, -1.25f), 0.01f, 0.01f);
            k.Box(Glass, new Vector3(s * 0.79f, 1.4f, -0.7f), new Vector3(0.02f, 0.4f, 0.65f));   // rear cabin window
            k.Box(Chrome, new Vector3(s * 0.8f, 1.05f, -0.3f), new Vector3(0.02f, 0.03f, 0.12f));
            // Skids: two tubes on bent cross tubes, toes turned up.
            var sx = s * 1.05f;
            k.Tube(DarkAlloy, new Vector3(sx, 0.06f, -1.55f), new Vector3(sx, 0.06f, 1.55f), 0.04f, 12);
            k.Tube(DarkAlloy, new Vector3(sx, 0.06f, 1.55f), new Vector3(sx, 0.3f, 1.95f), 0.04f, 12);
            foreach (var z in new[] { 0.95f, -0.95f })
            {
                k.Tube(DarkAlloy, new Vector3(sx, 0.06f, z), new Vector3(s * 0.9f, 0.5f, z), 0.045f, 12);
                k.Tube(DarkAlloy, new Vector3(s * 0.9f, 0.5f, z), new Vector3(s * 0.5f, 0.62f, z), 0.045f, 12);
            }
            k.Box(Steel, new Vector3(s * 0.88f, 0.62f, 0.3f), new Vector3(0.18f, 0.03f, 0.5f));   // step
            // Navigation lights.
            k.Ball(s > 0 ? Taillight : Mat("navgreen", () => new StandardMaterial3D { AlbedoColor = new Color(0.05f, 0.7f, 0.15f), EmissionEnabled = true, Emission = new Color(0.05f, 0.8f, 0.2f) }),
                new Vector3(s * 0.4f, 1.72f, -6.0f), new Vector3(0.06f, 0.06f, 0.06f));
        }
        k.Tube(DarkAlloy, new Vector3(-0.5f, 0.62f, 0.95f), new Vector3(0.5f, 0.62f, 0.95f), 0.045f);
        k.Tube(DarkAlloy, new Vector3(-0.5f, 0.62f, -0.95f), new Vector3(0.5f, 0.62f, -0.95f), 0.045f);
        // White livery stripe along the lower fuselage.
        foreach (var s in new[] { -1f, 1f })
            k.Beam(white, new Vector3(s * 0.795f, 1.02f, 1.35f), new Vector3(s * 0.795f, 1.18f, -1.3f), 0.012f, 0.1f);
        // Tail boom: tapered tube, vertical fin, horizontal stabiliser, tail-rotor gearbox and guard skid.
        var boom = new List<Vector3[]>();
        for (var i = 0; i <= 16; i++)
        {
            var t = i / 16f;
            var z = Mathf.Lerp(-1.9f, -6.45f, t);
            var r = Mathf.Lerp(0.34f, 0.12f, t);
            var y = Mathf.Lerp(1.8f, 2.0f, t);
            boom.Add(Section(z, y - r, y + r, r, r, 2.2f, 20));
        }
        k.Loft(paint, boom);
        k.Box(paint, new Vector3(0, 2.4f, -6.25f), new Vector3(0.05f, 1.0f, 0.55f), new Basis(Vector3.Right, -0.35f));
        k.Box(paint, new Vector3(0, 1.62f, -6.2f), new Vector3(0.04f, 0.45f, 0.4f), new Basis(Vector3.Right, 0.4f));
        k.Box(paint, new Vector3(0, 1.95f, -5.2f), new Vector3(1.4f, 0.04f, 0.32f));
        foreach (var s in new[] { -1f, 1f }) k.Box(paint, new Vector3(s * 0.7f, 2.05f, -5.2f), new Vector3(0.03f, 0.28f, 0.3f));
        k.Box(DarkAlloy, TailRotorAt + new Vector3(-0.08f, 0, 0), new Vector3(0.18f, 0.16f, 0.2f));
        k.Tube(DarkAlloy, new Vector3(0, 1.2f, -6.0f), new Vector3(0, 1.62f, -5.9f), 0.015f, 6);
        // Mast and swashplate below the rotor hub.
        k.Cyl(DarkAlloy, MainRotorAt - new Vector3(0, 0.22f, 0), 0.08f, 0.4f, new Basis(Vector3.Forward, Mathf.Pi / 2), 14);
        k.Cyl(Steel, MainRotorAt - new Vector3(0, 0.35f, 0), 0.2f, 0.06f, new Basis(Vector3.Forward, Mathf.Pi / 2), 18);
        // Nose: landing light, pitot tube, registration panel.
        k.Ball(Headlight, new Vector3(0, 0.82f, nose - 0.18f), new Vector3(0.14f, 0.1f, 0.1f));
        k.Tube(Chrome, new Vector3(0.2f, 1.25f, nose - 0.25f), new Vector3(0.2f, 1.25f, nose + 0.15f), 0.008f, 6);
        k.Box(Leather, new Vector3(0, 0.95f, 0.75f), new Vector3(1.2f, 0.4f, 0.5f));   // seats seen through the glass
        k.Box(Plastic, new Vector3(0, 1.32f, 1.45f), new Vector3(1.1f, 0.12f, 0.35f), new Basis(Vector3.Right, -0.3f));   // instrument panel
    }
}
