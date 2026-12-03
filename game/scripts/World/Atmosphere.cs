using Godot;

namespace Ashkarrow.World;

/// <summary>Client-side sky, sun, fog and rain driven by the server's world clock and weather.</summary>
public partial class Atmosphere : Node3D
{
    DirectionalLight3D _sun = null!;
    DirectionalLight3D _moon = null!;
    Godot.Environment _env = null!;
    ProceduralSkyMaterial _sky = null!;
    PanoramaSkyMaterial? _pano;
    readonly System.Collections.Generic.List<OmniLight3D> _lamps = new();

    /// <summary>Street lamps that switch on at dusk.</summary>
    public void AddLamps(System.Collections.Generic.IEnumerable<Vector3> positions)
    {
        foreach (var p in positions)
        {
            var l = new OmniLight3D { LightColor = new Color(1f, 0.78f, 0.5f), LightEnergy = 0, OmniRange = 14, ShadowEnabled = false, DistanceFadeEnabled = true, DistanceFadeBegin = 120, DistanceFadeLength = 30 };
            AddChild(l);
            l.GlobalPosition = p;
            _lamps.Add(l);
        }
    }
    GpuParticles3D _rain = null!;
    float _rainTarget;
    float _rainAmount;

    /// <summary>0..24.</summary>
    public float Hour { get; set; } = 9f;
    public string Weather { get; set; } = "Dynamic";
    public Node3D? Follow { get; set; }

    public override void _Ready()
    {
        _sky = new ProceduralSkyMaterial
        {
            SkyTopColor = new Color(0.22f, 0.29f, 0.36f), SkyHorizonColor = new Color(0.56f, 0.57f, 0.55f),
            GroundBottomColor = new Color(0.08f, 0.08f, 0.07f), GroundHorizonColor = new Color(0.40f, 0.40f, 0.38f),
            SunAngleMax = 20, SunCurve = 0.12f,
        };
        // Real overcast sky (Poly Haven HDRI) when available; procedural sky as fallback.
        Material skyMat = _sky;
        if (Core.AssetLib.Texture("res://assets/ph/hdri/overcast_soil_puresky_2k.hdr") is { } hdr)
            skyMat = _pano = new PanoramaSkyMaterial { Panorama = hdr, EnergyMultiplier = 1f };
        _env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            // Incremental: the sky lighting is updated over several frames instead of every frame (it changes slowly).
            Sky = new Sky { SkyMaterial = skyMat, ProcessMode = Sky.ProcessModeEnum.Incremental, RadianceSize = Sky.RadianceSizeEnum.Size256 },
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            TonemapMode = Godot.Environment.ToneMapper.Agx,
            TonemapExposure = 1.0f, TonemapWhite = 8f,
            SsaoEnabled = true, SsaoRadius = 1.2f, SsaoIntensity = 1.6f,
            GlowEnabled = true, GlowIntensity = 0.3f, GlowBloom = 0.0f, GlowHdrThreshold = 1.6f, GlowHdrScale = 1.5f,
            FogEnabled = true, FogLightColor = new Color(0.55f, 0.56f, 0.55f), FogDensity = 0.0035f, FogAerialPerspective = 0.4f,
            VolumetricFogEnabled = true, VolumetricFogDensity = 0.012f, VolumetricFogAlbedo = new Color(0.8f, 0.8f, 0.78f),
            VolumetricFogLength = 120,
            AdjustmentEnabled = true, AdjustmentSaturation = 0.9f, AdjustmentContrast = 1.1f,
        };
        AddChild(new WorldEnvironment { Environment = _env });

        _sun = new DirectionalLight3D
        {
            ShadowEnabled = true, LightEnergy = 1.4f, LightColor = new Color(1f, 0.93f, 0.82f),
            DirectionalShadowMaxDistance = 110, DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel2Splits, ShadowBlur = 1.5f, DirectionalShadowBlendSplits = true,
        };
        _moon = new DirectionalLight3D { ShadowEnabled = false, LightEnergy = 0.08f, LightColor = new Color(0.55f, 0.62f, 0.85f) };
        AddChild(_sun);
        AddChild(_moon);

        _rain = new GpuParticles3D
        {
            Amount = 6000, Lifetime = 1.2f, Emitting = false, VisibilityAabb = new Aabb(new Vector3(-30, -25, -30), new Vector3(60, 50, 60)),
            ProcessMaterial = new ParticleProcessMaterial
            {
                EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(28, 1, 28),
                Direction = new Vector3(0.1f, -1, 0), Spread = 3, InitialVelocityMin = 22, InitialVelocityMax = 26, Gravity = new Vector3(0, -9.8f, 0),
            },
            DrawPass1 = new QuadMesh
            {
                Size = new Vector2(0.015f, 0.5f),
                Material = new StandardMaterial3D
                {
                    AlbedoColor = new Color(0.7f, 0.75f, 0.8f, 0.35f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, BillboardMode = BaseMaterial3D.BillboardModeEnum.FixedY,
                },
            },
        };
        AddChild(_rain);
        Core.Graphics.Changed += ApplyQuality;
        ApplyQuality();
    }

    public override void _ExitTree() => Core.Graphics.Changed -= ApplyQuality;

    /// <summary>Post-processing and shadows per graphics preset.</summary>
    void ApplyQuality()
    {
        var q = Core.Graphics.Preset;
        _env.SsaoEnabled = Core.Graphics.Ssao;
        _env.SsilEnabled = Core.Graphics.Ssil;
        _env.SsilRadius = 6; _env.SsilIntensity = 0.8f;
        _env.SsrEnabled = Core.Graphics.Ssr;
        _env.SsrMaxSteps = 48; _env.SsrFadeIn = 0.2f; _env.SsrFadeOut = 2f;
        _env.GlowEnabled = Core.Graphics.Glow;
        _env.VolumetricFogEnabled = Core.Graphics.Volumetric;
        _sun.DirectionalShadowMaxDistance = Core.Graphics.ShadowDistance;
        _sun.DirectionalShadowMode = q >= Core.Quality.High ? DirectionalLight3D.ShadowMode.Parallel4Splits : DirectionalLight3D.ShadowMode.Parallel2Splits;
        _sun.ShadowBlur = q == Core.Quality.Low ? 0.5f : 1.5f;
        _rain.Amount = q switch { Core.Quality.Low => 1500, Core.Quality.Medium => 3000, _ => 6000 };
    }

    public override void _Process(double delta)
    {
        // Sun path: rises at 6h in the east, sets at 18h.
        var t = (Hour - 6f) / 12f * Mathf.Pi;
        var elevation = Mathf.Sin(t);
        var sunDir = new Vector3(Mathf.Cos(t), Mathf.Sin(t), 0.35f).Normalized();
        _sun.LookAtFromPosition(Vector3.Zero, -sunDir, Vector3.Forward);
        _moon.LookAtFromPosition(Vector3.Zero, new Vector3(0.35f, -1f, 0.45f), Vector3.Forward);

        var day = Mathf.SmoothStep(-0.12f, 0.25f, elevation);
        var dusk = Mathf.Clamp(1f - Mathf.Abs(elevation) * 4f, 0f, 1f);
        _sun.LightEnergy = (_pano is null ? 1.5f : 1.25f) * day * (1f - _rainAmount * 0.55f);
        _sun.Visible = day > 0.01f;
        _sun.LightColor = new Color(1f, 0.93f, 0.82f).Lerp(new Color(1f, 0.55f, 0.3f), dusk);
        _moon.Visible = day < 0.6f;

        var nightTop = new Color(0.015f, 0.02f, 0.035f);
        var nightHorizon = new Color(0.04f, 0.05f, 0.07f);
        var dayTop = new Color(0.22f, 0.29f, 0.36f).Lerp(new Color(0.30f, 0.32f, 0.34f), _rainAmount);
        var dayHorizon = new Color(0.56f, 0.57f, 0.55f).Lerp(new Color(0.45f, 0.46f, 0.46f), _rainAmount);
        _sky.SkyTopColor = nightTop.Lerp(dayTop, day);
        _sky.SkyHorizonColor = nightHorizon.Lerp(dayHorizon, day).Lerp(new Color(0.75f, 0.45f, 0.28f), dusk * 0.5f * day);
        _sky.GroundHorizonColor = _sky.SkyHorizonColor * 0.7f;
        _env.AmbientLightEnergy = Mathf.Lerp(0.08f, _pano is null ? 0.75f : 0.45f, day);
        if (_pano is not null)
        {
            _pano.EnergyMultiplier = Mathf.Lerp(0.012f, 1.0f, day) * (1f - _rainAmount * 0.35f);
            _env.FogLightColor = new Color(0.62f, 0.64f, 0.66f) * Mathf.Lerp(0.05f, 1f, day);
        }
        var lampEnergy = day < 0.35f ? Mathf.Lerp(2.2f, 0f, day / 0.35f) : 0f;
        foreach (var l in _lamps) l.LightEnergy = lampEnergy;
        if (_pano is null) _env.FogLightColor = _sky.SkyHorizonColor;
        _env.FogDensity = Mathf.Lerp(0.0016f, 0.008f, _rainAmount) + (Weather == "Fog" ? 0.02f : 0f);
        _env.VolumetricFogDensity = Mathf.Lerp(0.004f, 0.02f, _rainAmount) + (Weather == "Fog" ? 0.04f : 0f);

        // Weather: Dynamic cycles rain using the world clock; fixed modes force it.
        _rainTarget = RainAt(Weather, Hour);
        _rainAmount = Mathf.MoveToward(_rainAmount, _rainTarget, (float)delta * 0.05f);
        _rain.Emitting = _rainAmount > 0.05f;
        _rain.AmountRatio = _rainAmount;
        if (Follow is not null) _rain.GlobalPosition = Follow.GlobalPosition + Vector3.Up * 18;
    }

    /// <summary>Rain intensity 0..1 for a weather mode and hour (shared by the client visuals and the server survival rules).</summary>
    public static float RainAt(string weather, float hour) => weather switch
    {
        "Rain" => 1f, "Storm" => 1f, "Clear" => 0f, "Fog" => 0f,
        // Short showers around ~02h and ~14h; mostly dry otherwise.
        _ => Mathf.Clamp(Mathf.Sin(hour * 0.5f + 0.6f) * 3f - 2.4f, 0f, 1f),
    };
}
