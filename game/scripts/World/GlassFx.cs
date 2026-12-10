using Godot;

namespace Ashkarrow.World;

/// <summary>Bullet marks in window glass and the pane shattering into falling shards.</summary>
public static class GlassFx
{
    static StandardMaterial3D? _crackMat, _shardMat;

    static StandardMaterial3D CrackMat => _crackMat ??= new StandardMaterial3D
    {
        AlbedoColor = new Color(0.92f, 0.96f, 1f, 0.8f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        Roughness = 0.15f, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
    };

    static StandardMaterial3D ShardMat => _shardMat ??= new StandardMaterial3D
    {
        AlbedoColor = new Color(0.78f, 0.88f, 0.9f, 0.55f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        Roughness = 0.05f, Metallic = 0.3f, MetallicSpecular = 0.9f, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
    };

    /// <summary>Pane axes: the two in its plane (with their half sizes) and its normal.</summary>
    static (Vector3 U, float Hu, Vector3 V, float Hv, Vector3 N) Axes(WindowDef w)
    {
        var b = w.Xf.Basis.Orthonormalized();
        var s = w.Size;
        if (s.X <= s.Y && s.X <= s.Z) return (b.Z, s.Z / 2, b.Y, s.Y / 2, b.X);
        if (s.Z <= s.Y) return (b.X, s.X / 2, b.Y, s.Y / 2, b.Z);
        return (b.X, s.X / 2, b.Z, s.Z / 2, b.Y);
    }

    /// <summary>A star of radial cracks round the bullet hole, lying in the glass.</summary>
    public static Node3D Crack(WindowDef w, Vector3 at, Vector3 dir)
    {
        var (u, hu, v, hv, n) = Axes(w);
        // On the pane plane (the hit can be on either face of the thickened collider).
        var local = at - w.Xf.Origin;
        var cu = Mathf.Clamp(local.Dot(u), -hu + 0.02f, hu - 0.02f);
        var cv = Mathf.Clamp(local.Dot(v), -hv + 0.02f, hv - 0.02f);
        var side = dir.Dot(n) > 0 ? -1f : 1f;
        var center = w.Xf.Origin + u * cu + v * cv + n * side * 0.013f;
        var root = new Node3D { Name = "GlassCrack" };
        var basis = new Basis(u, v, n);
        root.Transform = new Transform3D(basis, center);
        var rng = new RandomNumberGenerator();
        rng.Randomize();
        var rays = rng.RandiRange(7, 11);
        for (var i = 0; i < rays; i++)
        {
            var ang = i * Mathf.Tau / rays + rng.RandfRange(-0.25f, 0.25f);
            var len = rng.RandfRange(0.07f, 0.32f);
            var d = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
            // Keep each crack inside the pane.
            var room = Mathf.Min(d.X > 0 ? (hu - cu) / Mathf.Max(d.X, 0.01f) : d.X < 0 ? (cu + hu) / Mathf.Max(-d.X, 0.01f) : 9f,
                                 d.Y > 0 ? (hv - cv) / Mathf.Max(d.Y, 0.01f) : d.Y < 0 ? (cv + hv) / Mathf.Max(-d.Y, 0.01f) : 9f);
            len = Mathf.Min(len, room * 0.95f);
            if (len < 0.02f) continue;
            // Two kinked segments per ray.
            var mid = d * len * rng.RandfRange(0.4f, 0.6f);
            var d2 = d.Rotated(rng.RandfRange(-0.35f, 0.35f));
            var end = mid + d2 * len * 0.5f;
            Segment(root, Vector2.Zero, mid, 0.0035f);
            Segment(root, mid, end, 0.0025f);
        }
        // The hole itself: a small frosted disc.
        root.AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.018f, BottomRadius = 0.018f, Height = 0.002f, RadialSegments = 10, Rings = 1, Material = CrackMat },
            Rotation = new Vector3(Mathf.Pi / 2, 0, 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
        return root;
    }

    static void Segment(Node3D root, Vector2 a, Vector2 b, float width)
    {
        var len = a.DistanceTo(b);
        if (len < 0.005f) return;
        var mid = (a + b) / 2;
        var ang = Mathf.Atan2(b.Y - a.Y, b.X - a.X);
        root.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(len, width, 0.0015f), Material = CrackMat },
            Position = new Vector3(mid.X, mid.Y, 0), Rotation = new Vector3(0, 0, ang),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
    }

    /// <summary>The pane bursts: shards fly out along the shot and fall, glinting, then are gone.</summary>
    public static Node3D Shatter(WindowDef w, Vector3 at, Vector3 dir)
    {
        var (u, hu, v, hv, n) = Axes(w);
        var push = dir.Dot(n) >= 0 ? n : -n;
        var p = new CpuParticles3D
        {
            Name = "GlassShards", OneShot = true, Emitting = true, Amount = (int)Mathf.Clamp(hu * hv * 4 * 160, 40, 140),
            Lifetime = 1.6, Explosiveness = 0.92f, Randomness = 0.5f, LocalCoords = false,
            Mesh = new QuadMesh { Size = new Vector2(0.06f, 0.045f), Material = ShardMat },
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(hu, hv, 0.01f),
            Direction = new Vector3(0, -0.2f, 1), Spread = 40, InitialVelocityMin = 0.6f, InitialVelocityMax = 3.2f,
            Gravity = new Vector3(0, -9.8f, 0), AngularVelocityMin = -540, AngularVelocityMax = 540,
            ParticleFlagRotateY = false, ScaleAmountMin = 0.35f, ScaleAmountMax = 1.4f,
            DampingMin = 0.5f, DampingMax = 1.5f,
        };
        p.Transform = new Transform3D(new Basis(u, v, push), w.Xf.Origin);
        var root = new Node3D { Name = "GlassBreak" };
        root.AddChild(p);
        // A few jagged pieces left stuck in the frame corners.
        var rng = new RandomNumberGenerator();
        rng.Randomize();
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        foreach (var (su, sv) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
        {
            if (rng.Randf() < 0.35f) continue;
            var corner = u * hu * su + v * hv * sv;
            var a = corner - u * su * rng.RandfRange(0.08f, Mathf.Min(0.3f, hu)) ;
            var b = corner - v * sv * rng.RandfRange(0.08f, Mathf.Min(0.35f, hv));
            st.SetNormal(n); st.AddVertex(corner); st.AddVertex(a); st.AddVertex(b);
        }
        var shards = st.Commit();
        if (shards.GetSurfaceCount() > 0)
        {
            shards.SurfaceSetMaterial(0, ShardMat);
            root.AddChild(new MeshInstance3D { Name = "FrameShards", Mesh = shards, Position = w.Xf.Origin, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        }
        p.Finished += () => p.QueueFree();
        return root;
    }
}
