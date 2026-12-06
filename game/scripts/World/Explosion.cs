using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.World;

/// <summary>
/// Explosion visuals: a white-hot flash that lights the street, a rolling fireball that turns into black smoke,
/// a ground-hugging dust ring, flying debris and sparks, a scorch mark left on the ground, a lingering fire for big
/// fuel loads, and the boom (crack up close, a low rumble far away). Also the charred material of what burnt.
/// </summary>
public static class Explosion
{
    static Texture2D? _soft, _puff;
    /// <summary>Plain soft round spot (scorch decal).</summary>
    static Texture2D Soft => _soft ??= new GradientTexture2D
    {
        Gradient = new Gradient { Offsets = [0f, 0.55f, 1f], Colors = [Colors.White, new Color(1, 1, 1, 0.55f), new Color(1, 1, 1, 0)] },
        Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1f, 0.5f), Width = 64, Height = 64,
    };

    /// <summary>
    /// Billowy puff for fire, smoke and dust: a smooth falloff broken up by fractal noise, so overlapping particles read
    /// as a rolling cloud instead of a stack of discs; it fades to nothing well inside the quad.
    /// </summary>
    static Texture2D PuffTex => _puff ??= MakePuff();
    static Texture2D MakePuff()
    {
        const int n = 128;
        var noise = new FastNoiseLite { NoiseType = FastNoiseLite.NoiseTypeEnum.Simplex, Frequency = 0.045f, FractalType = FastNoiseLite.FractalTypeEnum.Fbm, FractalOctaves = 4, Seed = 7 };
        var img = Image.CreateEmpty(n, n, false, Image.Format.Rgba8);
        for (var y = 0; y < n; y++)
        for (var x = 0; x < n; x++)
        {
            var dx = (x + 0.5f) / n - 0.5f; var dy = (y + 0.5f) / n - 0.5f;
            var r = Mathf.Sqrt(dx * dx + dy * dy) / 0.5f;
            var fall = Mathf.Pow(Mathf.Clamp(1f - r, 0f, 1f), 1.6f);
            var nz = noise.GetNoise2D(x, y) * 0.5f + 0.5f;
            var a = Mathf.Clamp(fall * (0.35f + 1.3f * nz) * 1.25f - 0.05f, 0f, 1f);
            var shade = 0.78f + 0.22f * nz; // a little relief inside the cloud
            img.SetPixel(x, y, new Color(shade, shade, shade, a));
        }
        img.GenerateMipmaps();
        return ImageTexture.CreateFromImage(img);
    }

    static StandardMaterial3D Puff(bool additive, bool vertexColor = true) => new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = additive ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
        BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles, AlbedoTexture = PuffTex, VertexColorUseAsAlbedo = vertexColor,
        DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        // Soft where the cloud meets the ground or a wall, instead of a hard cut line.
        ProximityFadeEnabled = true, ProximityFadeDistance = 1.2f,
    };

    static NoiseTexture2D? _noise;
    /// <summary>Tileable fractal noise the fire and smoke shaders scroll through.</summary>
    static NoiseTexture2D Noise => _noise ??= new NoiseTexture2D
    {
        Width = 256, Height = 256, Seamless = true, GenerateMipmaps = true,
        Noise = new FastNoiseLite { NoiseType = FastNoiseLite.NoiseTypeEnum.Perlin, Frequency = 0.012f, FractalType = FastNoiseLite.FractalTypeEnum.Fbm, FractalOctaves = 5, FractalGain = 0.55f, Seed = 11 },
    };
    static Shader? _fireShader, _smokeShader;

    /// <summary>Additive flame material (shaders/fx_fire.gdshader).</summary>
    public static ShaderMaterial FireMat(float intensity = 2.2f, float rise = 0.6f)
    {
        var m = new ShaderMaterial { Shader = _fireShader ??= GD.Load<Shader>("res://shaders/fx_fire.gdshader") };
        m.SetShaderParameter("noise_tex", Noise);
        m.SetShaderParameter("intensity", intensity);
        m.SetShaderParameter("rise", rise);
        return m;
    }

    /// <summary>Lit, eroding smoke/dust material (shaders/fx_smoke.gdshader).</summary>
    public static ShaderMaterial SmokeMat(float erosion = 0.55f, float soft = 1.2f)
    {
        var m = new ShaderMaterial { Shader = _smokeShader ??= GD.Load<Shader>("res://shaders/fx_smoke.gdshader") };
        m.SetShaderParameter("noise_tex", Noise);
        m.SetShaderParameter("erosion", erosion);
        m.SetShaderParameter("soft_distance", soft);
        return m;
    }

    static Gradient Ramp(params (float At, Color C)[] stops)
    {
        var g = new Gradient();
        g.Offsets = System.Array.ConvertAll(stops, s => s.At);
        g.Colors = System.Array.ConvertAll(stops, s => s.C);
        return g;
    }

    static CpuParticles3D Burst(int amount, float life, float size, Material mat, Gradient color, float speedMin, float speedMax, Vector3 gravity, float spread = 180, float damping = 2f)
    {
        var p = new CpuParticles3D
        {
            Amount = amount, Lifetime = life, OneShot = true, Explosiveness = 0.92f, Emitting = true, LocalCoords = false,
            Mesh = new QuadMesh { Size = new Vector2(size, size), Material = mat },
            Direction = Vector3.Up, Spread = spread, InitialVelocityMin = speedMin, InitialVelocityMax = speedMax, Gravity = gravity,
            DampingMin = damping, DampingMax = damping * 1.5f, ColorRamp = color,
            ScaleAmountMin = 0.6f, ScaleAmountMax = 1.4f, AngleMin = 0, AngleMax = 360,
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Sphere, EmissionSphereRadius = size * 0.25f,
            AnimOffsetMin = 0, AnimOffsetMax = 1,   // per-particle seed for the shaders
        };
        p.ScaleAmountCurve = new Curve();
        p.ScaleAmountCurve.AddPoint(new Vector2(0, 0.35f));
        p.ScaleAmountCurve.AddPoint(new Vector2(0.25f, 1f));
        p.ScaleAmountCurve.AddPoint(new Vector2(1, 1.6f));
        return p;
    }

    /// <summary>Blows up at <paramref name="pos"/>. Size 1 = an LPG bottle, 1.6 = a fuel pump or a car.</summary>
    public static void Spawn(Node parent, Vector3 pos, float size, float fireSeconds)
    {
        var root = new Node3D { Name = "Explosion" };
        parent.AddChild(root);
        root.GlobalPosition = pos;

        // Flash: lights the surroundings for a split second, then an orange glow that fades with the fireball.
        var flash = new OmniLight3D { LightColor = new Color(1f, 0.72f, 0.38f), LightEnergy = 22f * size, OmniRange = 28f * size, ShadowEnabled = true, Position = Vector3.Up * 1.5f };
        root.AddChild(flash);
        var tw = root.CreateTween();
        tw.TweenProperty(flash, "light_energy", 6f * size, 0.12);
        tw.TweenProperty(flash, "light_energy", 0f, 1.4);

        // Initial flash: a white-hot ball for a tenth of a second.
        var flashFx = Burst(3, 0.22f, 4.5f * size, FireMat(4f, 0f), Ramp((0, new Color(1, 1, 1, 1)), (1, new Color(1, 1, 1, 0))), 0, 0.5f, Vector3.Zero, 180, 0);
        flashFx.Position = Vector3.Up * 0.9f;
        root.AddChild(flashFx);
        // Fireball: rolling flames that cool and shrink into the smoke.
        var fire = Burst((int)(30 * size), 1.35f, 2.4f * size, FireMat(2.6f, 0.9f), Ramp((0, new Color(1, 1, 1, 0.2f)), (0.06f, new Color(1, 1, 1, 1)), (0.7f, new Color(1, 0.85f, 0.7f, 0.7f)), (1f, new Color(1, 0.7f, 0.5f, 0))),
            2.5f * size, 8.5f * size, new Vector3(0, 4f, 0), 180, 4.5f);
        fire.Position = Vector3.Up * 0.8f;
        root.AddChild(fire);
        // Tongues of flame thrown upwards.
        var tongues = Burst((int)(10 * size), 0.9f, 1.3f * size, FireMat(3f, 1.4f), Ramp((0, new Color(1, 1, 1, 1)), (1f, new Color(1, 1, 1, 0))), 7f * size, 13f * size, new Vector3(0, -2f, 0), 40, 2f);
        tongues.Position = Vector3.Up * 1f;
        root.AddChild(tongues);
        // Thick black smoke boiling out of the fireball and rising, slowly turning grey.
        var smoke = Burst((int)(46 * size), 9f, 3.6f * size, SmokeMat(0.6f, 1.5f), Ramp((0, new Color(0.08f, 0.07f, 0.065f, 0)), (0.07f, new Color(0.09f, 0.08f, 0.075f, 0.95f)),
            (0.5f, new Color(0.2f, 0.19f, 0.18f, 0.8f)), (1f, new Color(0.38f, 0.37f, 0.36f, 0))), 1.5f * size, 5f * size, new Vector3(0.7f, 2.0f, 0.25f), 60, 0.9f);
        smoke.Explosiveness = 0.6f;
        smoke.Position = Vector3.Up * 1.6f;
        root.AddChild(smoke);
        // Dust and grit kicked out along the ground by the shock wave.
        var dust = Burst((int)(36 * size), 3f, 2.2f * size, SmokeMat(0.7f, 0.8f), Ramp((0, new Color(0.5f, 0.45f, 0.38f, 0.85f)), (1f, new Color(0.55f, 0.5f, 0.44f, 0))),
            10f * size, 16f * size, new Vector3(0, 0.25f, 0), 90, 5f);
        dust.Direction = Vector3.Right;
        dust.Flatness = 1f;
        dust.Position = Vector3.Up * 0.3f;
        root.AddChild(dust);
        // Sparks and burning bits arcing out.
        var sparkMat = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(1f, 0.7f, 0.3f), VertexColorUseAsAlbedo = true, BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles };
        var sparks = Burst((int)(60 * size), 1.6f, 0.06f, sparkMat, Ramp((0, new Color(1, 0.9f, 0.6f)), (1, new Color(1, 0.3f, 0.05f))), 8f, 22f * size, new Vector3(0, -9.8f, 0), 75, 0.3f);
        sparks.ScaleAmountCurve = null;
        root.AddChild(sparks);
        // Debris: dark chunks with gravity.
        var debrisMat = new StandardMaterial3D { AlbedoColor = new Color(0.08f, 0.07f, 0.06f), Roughness = 0.9f };
        var debris = new CpuParticles3D
        {
            Amount = (int)(24 * size), Lifetime = 2.2f, OneShot = true, Explosiveness = 1, Emitting = true, LocalCoords = false,
            Mesh = new BoxMesh { Size = new Vector3(0.12f, 0.06f, 0.09f), Material = debrisMat },
            Direction = Vector3.Up, Spread = 70, InitialVelocityMin = 6, InitialVelocityMax = 15 * size, Gravity = new Vector3(0, -9.8f, 0),
            AngularVelocityMin = -720, AngularVelocityMax = 720, ScaleAmountMin = 0.5f, ScaleAmountMax = 2.2f,
        };
        debris.ParticleFlagAlignY = false;
        root.AddChild(debris);

        // Scorch mark on the ground.
        var scorch = new Decal
        {
            // Thin vertical extent so it marks the ground only, not a nearby wall.
            Size = new Vector3(5f * size, 0.9f, 5f * size), Modulate = new Color(0.05f, 0.04f, 0.035f, 0.9f),
            TextureAlbedo = PuffTex, UpperFade = 0.3f, LowerFade = 0.3f, Position = Vector3.Zero, NormalFade = 0.6f,
        };
        root.AddChild(scorch);
        // Sit it on the ground below the blast (pumps and cars blow up a metre or so above it).
        var down = root.GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(pos, pos + Vector3.Down * 4f, WorldGen.LayerWorld));
        if (down.Count > 0) scorch.GlobalPosition = (Vector3)down["position"];

        if (fireSeconds > 0) Burning(root, Vector3.Up * 0.3f, fireSeconds, size * 0.8f);

        // Sound: the crack and the boom, heard far away; the rumble rolls on for a few seconds.
        Sfx.PlayAt(root, "boom", pos, 10f, (float)GD.RandRange(0.85, 1.05), 1600);
        Sfx.PlayAt(root, "boom_crack", pos, 6f, (float)GD.RandRange(0.9, 1.1), 500);

        var life = Mathf.Max(fireSeconds, 9f) + 1f;
        root.GetTree().CreateTimer(life).Timeout += () =>
        {
            if (!GodotObject.IsInstanceValid(root)) return;
            // Keep the scorch a while after everything else is gone.
            foreach (var c in root.GetChildren()) if (c != scorch) c.QueueFree();
            root.GetTree().CreateTimer(240).Timeout += () => { if (GodotObject.IsInstanceValid(root)) root.QueueFree(); };
        };
    }

    /// <summary>Flames licking out of a wreck for a while, with a flickering light and rising smoke.</summary>
    public static Node3D Burning(Node3D parent, Vector3 local, float seconds, float size)
    {
        var root = new Node3D { Position = local };
        parent.AddChild(root);
        var flames = new CpuParticles3D
        {
            Amount = (int)(40 * size), Lifetime = 0.9f, Emitting = true, LocalCoords = false,
            Mesh = new QuadMesh { Size = new Vector2(1.0f * size, 1.35f * size), Material = FireMat(2.4f, 1.1f) },
            AnimOffsetMin = 0, AnimOffsetMax = 1,
            Direction = Vector3.Up, Spread = 12, InitialVelocityMin = 1.5f, InitialVelocityMax = 3.2f, Gravity = new Vector3(0, 1.5f, 0),
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(0.6f, 0.1f, 0.6f) * size,
            ColorRamp = Ramp((0, new Color(1f, 1f, 1f, 0.0f)), (0.12f, new Color(1f, 1f, 1f, 1f)), (0.6f, new Color(1f, 0.9f, 0.8f, 0.8f)), (1, new Color(1f, 0.8f, 0.7f, 0))),
            ScaleAmountMin = 0.6f, ScaleAmountMax = 1.3f,
        };
        root.AddChild(flames);
        var smoke = new CpuParticles3D
        {
            Amount = (int)(30 * size), Lifetime = 6f, Emitting = true, LocalCoords = false,
            Mesh = new QuadMesh { Size = new Vector2(2.4f * size, 2.4f * size), Material = SmokeMat(0.6f, 1.2f) },
            AnimOffsetMin = 0, AnimOffsetMax = 1,
            Direction = Vector3.Up, Spread = 15, InitialVelocityMin = 1.2f, InitialVelocityMax = 2.4f, Gravity = new Vector3(0.5f, 0.6f, 0.2f),
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(0.5f, 0.2f, 0.5f) * size, Position = Vector3.Up * 1.2f,
            ColorRamp = Ramp((0, new Color(0.08f, 0.075f, 0.07f, 0)), (0.12f, new Color(0.1f, 0.09f, 0.085f, 0.85f)), (1, new Color(0.35f, 0.35f, 0.35f, 0))),
            ScaleAmountMin = 0.8f, ScaleAmountMax = 1.8f,
        };
        root.AddChild(smoke);
        var light = new OmniLight3D { LightColor = new Color(1f, 0.55f, 0.2f), LightEnergy = 3.5f * size, OmniRange = 9f * size, Position = Vector3.Up * 1f };
        root.AddChild(light);
        var t = 0.0;
        var timer = new Timer { WaitTime = 0.07, Autostart = true };
        root.AddChild(timer);
        timer.Timeout += () =>
        {
            t += 0.07;
            var fade = Mathf.Clamp((float)((seconds - t) / 6.0), 0, 1);
            light.LightEnergy = (2.6f + (float)GD.RandRange(0, 1.8)) * size * fade;
            flames.ScaleAmountMax = 0.3f + fade;
            if (t > seconds) { flames.Emitting = false; timer.Stop(); }
            if (t > seconds + 7) root.QueueFree();
        };
        return root;
    }

    static ShaderMaterial? _muzzleSmokeMat, _impactDustMat;
    /// <summary>
    /// The smoke a gun breathes out with each shot: a quick puff thrown forward out of the muzzle, then a thin wisp
    /// that hangs in the air and drifts up (bigger for rifles and shotguns).
    /// </summary>
    public static void MuzzleSmoke(Node parent, Vector3 at, Vector3 dir, float size)
    {
        _muzzleSmokeMat ??= SmokeMat(0.7f, 0.25f);
        var puff = Burst(Mathf.Max(4, (int)(8 * size)), 1.1f + 0.7f * size, 0.3f * size, _muzzleSmokeMat,
            Ramp((0, new Color(0.72f, 0.71f, 0.69f, 0.0f)), (0.06f, new Color(0.74f, 0.73f, 0.71f, 0.42f)), (0.5f, new Color(0.78f, 0.78f, 0.77f, 0.2f)), (1, new Color(0.82f, 0.82f, 0.82f, 0))),
            0.6f, 3.2f * size, new Vector3(0.05f, 0.35f, 0), 12, 4.5f);
        puff.Direction = dir;
        puff.Explosiveness = 0.9f;
        puff.EmissionSphereRadius = 0.025f;
        parent.AddChild(puff);
        puff.GlobalPosition = at;
        var wisp = Burst(Mathf.Max(3, (int)(5 * size)), 2.4f + size, 0.2f * size, _muzzleSmokeMat,
            Ramp((0, new Color(0.7f, 0.7f, 0.69f, 0.0f)), (0.15f, new Color(0.75f, 0.75f, 0.74f, 0.22f)), (1, new Color(0.8f, 0.8f, 0.8f, 0))),
            0.05f, 0.3f, new Vector3(0.08f, 0.22f, 0.03f), 40, 1.5f);
        wisp.Explosiveness = 0.3f;
        wisp.EmissionSphereRadius = 0.02f;
        parent.AddChild(wisp);
        wisp.GlobalPosition = at;
        parent.GetTree().CreateTimer(4.5 + size).Timeout += () =>
        {
            if (GodotObject.IsInstanceValid(puff)) puff.QueueFree();
            if (GodotObject.IsInstanceValid(wisp)) wisp.QueueFree();
        };
    }

    static StandardMaterial3D? _chipMat;
    /// <summary>
    /// Where a bullet strikes: a few chips kicked out off the surface and a small, short-lived dust spit — no smoke
    /// cloud (the smoke comes from the gun).
    /// </summary>
    public static void Impact(Node parent, Vector3 at, Vector3 normal)
    {
        if (normal.LengthSquared() < 0.01f) normal = Vector3.Up;
        normal = normal.Normalized();
        var dust = Burst(3, 0.45f, 0.16f, _impactDustMat ??= SmokeMat(0.8f, 0.2f),
            Ramp((0, new Color(0.5f, 0.47f, 0.42f, 0.0f)), (0.1f, new Color(0.52f, 0.49f, 0.44f, 0.35f)), (1, new Color(0.55f, 0.52f, 0.48f, 0))),
            0.8f, 2.2f, new Vector3(0, -1.5f, 0), 25, 5f);
        dust.Direction = normal;
        dust.EmissionSphereRadius = 0.02f;
        parent.AddChild(dust);
        dust.GlobalPosition = at + normal * 0.03f;
        var chips = new CpuParticles3D
        {
            Emitting = true, OneShot = true, Amount = 6, Lifetime = 0.55f, Explosiveness = 1, Spread = 35, Direction = normal,
            InitialVelocityMin = 2.5f, InitialVelocityMax = 5.5f, Gravity = new Vector3(0, -9.8f, 0), ScaleAmountMin = 0.5f, ScaleAmountMax = 1.1f, LocalCoords = false,
            Mesh = new BoxMesh { Size = new Vector3(0.012f, 0.008f, 0.01f), Material = _chipMat ??= new StandardMaterial3D { AlbedoColor = new Color(0.36f, 0.34f, 0.31f), Roughness = 1 } },
            AngularVelocityMin = -600, AngularVelocityMax = 600,
        };
        parent.AddChild(chips);
        chips.GlobalPosition = at + normal * 0.02f;
        parent.GetTree().CreateTimer(1.2).Timeout += () =>
        {
            if (GodotObject.IsInstanceValid(dust)) dust.QueueFree();
            if (GodotObject.IsInstanceValid(chips)) chips.QueueFree();
        };
    }

    static StandardMaterial3D? _tracerMat;
    /// <summary>
    /// A tracer: a glowing streak a few metres long flying from the muzzle to where the bullet stops at a visible
    /// speed (bullets are faster, but a true-speed streak would be a single frame). Over-bright so it blooms and reads
    /// in daylight too.
    /// </summary>
    public static void Tracer(Node parent, Vector3 from, Vector3 to, bool dim)
    {
        var len = from.DistanceTo(to);
        if (len < 1.5f) return;
        var dir = (to - from) / len;
        var seg = Mathf.Min(len * 0.45f, 7f);
        _tracerMat ??= new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, BlendMode = BaseMaterial3D.BlendModeEnum.Add, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(3.2f, 2.0f, 0.9f), VertexColorUseAsAlbedo = true, CullMode = BaseMaterial3D.CullModeEnum.Disabled, NoDepthTest = false,
        };
        // Two crossed ribbons, bright head fading to the tail; a thin hot core inside a wider glow.
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        foreach (var (w, a) in new[] { (0.035f, 0.45f), (0.012f, 1f) })
            foreach (var side in new[] { Vector3.Right, Vector3.Up })
            {
                var a0 = -side * w; var a1 = side * w;
                var head = new Color(1, 1, 1, (dim ? 0.4f : 1f) * a); var tail = new Color(1, 0.55f, 0.25f, 0);
                st.SetColor(tail); st.AddVertex(a0); st.SetColor(tail); st.AddVertex(a1); st.SetColor(head); st.AddVertex(a1 + Vector3.Forward * seg);
                st.SetColor(tail); st.AddVertex(a0); st.SetColor(head); st.AddVertex(a1 + Vector3.Forward * seg); st.SetColor(head); st.AddVertex(a0 + Vector3.Forward * seg);
            }
        var mi = new MeshInstance3D { Mesh = st.Commit(), MaterialOverride = _tracerMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        parent.AddChild(mi);
        var up = Mathf.Abs(dir.Y) > 0.99f ? Vector3.Right : Vector3.Up;
        mi.LookAtFromPosition(from, from + dir, up);
        const float speed = 300f;
        var travel = Mathf.Max(len - seg * 0.5f, 0.1f);
        var tw = mi.CreateTween();
        tw.TweenMethod(Callable.From<float>(t => mi.GlobalPosition = from + dir * t), 0f, travel, Mathf.Max(travel / speed, 0.1f));
        tw.TweenCallback(Callable.From(mi.QueueFree));
    }

    static StandardMaterial3D? _charred;
    /// <summary>Burnt paint and soot: what a car or pump looks like after the fire.</summary>
    public static StandardMaterial3D Charred => _charred ??= new StandardMaterial3D
    {
        AlbedoColor = new Color(0.075f, 0.068f, 0.062f), Roughness = 0.95f, Metallic = 0.25f,
        AlbedoTexture = AssetLib.Texture("res://assets/ph/textures/rusty_metal_02/rusty_metal_02_diff.jpg"), Uv1Triplanar = true, Uv1Scale = Vector3.One * 0.6f,
    };

    /// <summary>Every mesh under <paramref name="n"/> turns to charred metal.</summary>
    public static void Char(Node n)
    {
        if (n is MeshInstance3D mi) mi.MaterialOverride = Charred;
        foreach (var c in n.GetChildren()) Char(c);
    }
}
