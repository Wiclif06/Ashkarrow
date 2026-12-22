using Godot;

namespace Ashkarrow.World;

/// <summary>Client-side sky, sun, fog and rain driven by the server's world clock and weather.</summary>
public partial class Atmosphere : Node3D
{
    /// <summary>Night-vision goggles on: the image intensifier amplifies the little light there is.</summary>
    public bool NightVision;
    bool _nvApplied;
    DirectionalLight3D _sun = null!;
    DirectionalLight3D _moon = null!;
    Godot.Environment _env = null!;
    ProceduralSkyMaterial _sky = null!;
    PanoramaSkyMaterial? _pano;
    ShaderMaterial? _skyShader;
    float _skyEnergy = 1f;
    float _clearSunAz, _duskSunAz;
    float _overcastSmooth;

    /// <summary>Azimuth (in the sky shader's convention) of the brightest spot of an HDRI: its photographed sun.</summary>
    static float SunAzimuth(Texture2D tex)
    {
        var img = tex.GetImage();
        if (img is null) return 0;
        img = (Image)img.Duplicate();
        if (img.IsCompressed()) img.Decompress();
        img.Resize(256, 128, Image.Interpolation.Bilinear);
        var best = -1f; var bu = 0.5f;
        for (var y = 0; y < 64; y++)
            for (var x = 0; x < 256; x++)
            {
                var c = img.GetPixel(x, y);
                var l = c.R + c.G + c.B;
                if (l > best) { best = l; bu = (x + 0.5f) / 256f; }
            }
        return (bu - 0.5f) * Mathf.Tau;
    }
    sealed class Lamp { public SpotLight3D Light = null!; public MeshInstance3D Bulb = null!; public StandardMaterial3D Glass = null!; public Vector3 At; public Color Tint; public int Fault; public float Phase, Level = -1; }
    readonly System.Collections.Generic.List<Lamp> _lamps = new();
    readonly System.Collections.Generic.List<Lamp> _nearLamps = new();
    float _lampCheck;

    /// <summary>Street lamps that switch on at dusk.</summary>
    public void AddLamps(System.Collections.Generic.IEnumerable<Vector3> positions)
    {
        foreach (var p in positions)
        {
            // After so long without maintenance half of them are dead, and some of the others buzz and flicker.
            // Decided by the position, so every player sees the same street.
            var h = Mathf.PosMod(Mathf.Sin(p.X * 12.9898f + p.Z * 78.233f) * 43758.5453f, 1f);
            if (h < 0.42f) continue;
            var tint = h < 0.86f ? new Color(1f, 0.56f, 0.2f) : new Color(0.8f, 0.9f, 1f);   // old sodium, a few newer white ones
            var l = new SpotLight3D
            {
                LightColor = tint, LightEnergy = 0, SpotRange = 17, SpotAngle = 66, SpotAngleAttenuation = 0.7f, SpotAttenuation = 1.1f, LightSize = 0.12f, LightVolumetricFogEnergy = 2.2f,
                ShadowEnabled = false, ShadowBlur = 1.5f, DistanceFadeEnabled = true, DistanceFadeBegin = 130, DistanceFadeLength = 40, Visible = false,
                RotationDegrees = new Vector3(-90, 0, 0),
            };
            AddChild(l);
            l.GlobalPosition = p - Vector3.Up * 0.22f;
            var glass = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = tint };
            var bulb = new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.1f, Height = 0.12f, RadialSegments = 10, Rings = 5 }, MaterialOverride = glass, Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, VisibilityRangeEnd = 420 };
            AddChild(bulb);
            bulb.GlobalPosition = p - Vector3.Up * 0.03f;
            _lamps.Add(new Lamp { Light = l, Bulb = bulb, Glass = glass, At = p, Tint = tint, Fault = h is > 0.42f and < 0.54f ? 1 : 0, Phase = h * 97f });
        }
    }

    /// <summary>Position of the working lamp nearest to a point (tests).</summary>
    public Vector3 DebugLitLamp(Vector3 near)
    {
        Lamp? best = null;
        foreach (var l in _lamps) if (l.Fault == 0 && (best is null || l.At.DistanceSquaredTo(near) < best.At.DistanceSquaredTo(near))) best = l;
        return best?.At ?? near;
    }

    float _clock;
    /// <summary>Lamps light at dusk one after another; the faulty ones stutter. The three nearest cast shadows.</summary>
    void LampTick(float day, float dt)
    {
        _clock += dt;
        _lampCheck -= dt;
        if (_lampCheck <= 0)
        {
            _lampCheck = 0.4f;
            foreach (var l in _nearLamps) l.Light.ShadowEnabled = false;
            _nearLamps.Clear();
            if (day < 0.35f && Follow is not null && Core.Graphics.Preset >= Core.Quality.Medium)
            {
                var eye = Follow.GlobalPosition;
                foreach (var l in _lamps)
                {
                    var d = l.At.DistanceSquaredTo(eye);
                    if (d > 45 * 45) continue;
                    var i = 0;
                    while (i < _nearLamps.Count && _nearLamps[i].At.DistanceSquaredTo(eye) < d) i++;
                    _nearLamps.Insert(i, l);
                    if (_nearLamps.Count > 3) _nearLamps.RemoveAt(3);
                }
                foreach (var l in _nearLamps) l.Light.ShadowEnabled = true;
            }
        }
        foreach (var l in _lamps)
        {
            var on = Mathf.Clamp((0.34f - l.Phase * 0.0013f - day) * 9f, 0f, 1f);
            if (l.Fault == 1 && on > 0)
            {
                // Mostly steady and dim, with bursts of stutter.
                var burst = Mathf.Sin(_clock * 0.7f + l.Phase) + Mathf.Sin(_clock * 0.31f + l.Phase * 2) > 0.9f;
                on *= burst ? (Mathf.Sin(_clock * 47f + l.Phase) * Mathf.Sin(_clock * 23f) > 0.05f ? 0.8f : 0.06f) : 0.62f + 0.03f * Mathf.Sin(_clock * 60f);
            }
            if (Mathf.Abs(on - l.Level) < 0.004f) continue;
            l.Level = on;
            l.Light.Visible = l.Bulb.Visible = on > 0.01f;
            l.Light.LightEnergy = on * 34f;
            l.Glass.AlbedoColor = l.Tint * (0.2f + on * 7f);
        }
    }
    GpuParticles3D _rain = null!;
    ParticleProcessMaterial _rainMat = null!;
    float _rainTarget;
    float _rainAmount;
    float _storm, _fog;
    // Lightning: a cold directional light that flickers for a fraction of a second; thunder follows at the speed of sound.
    DirectionalLight3D _bolt = null!;
    float _boltT = 99, _nextBolt = 8;
    float[] _boltPattern = [];
    // Weather audio: rain bed + storm bed on a bus whose low-pass closes when there is a roof over the listener.
    AudioStreamPlayer _rainSound = null!, _stormSound = null!, _birdsSound = null!, _cricketsSound = null!, _windSound = null!;
    AudioEffectLowPassFilter _muffle = null!;
    float _sheltered, _shelterCheck;
    const string WeatherBus = "Weather";

    /// <summary>Lightning strikes seen so far (debug / tests).</summary>
    public int Strikes { get; private set; }
    public bool Sheltered => _sheltered > 0.5f;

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
        {
            skyMat = _pano = new PanoramaSkyMaterial { Panorama = hdr, EnergyMultiplier = 1f };
            // Clear and sunset skies too: a shader blends the three photos by weather and hour.
            if (Core.AssetLib.Texture("res://assets/ph/hdri/kloofendal_48d_partly_cloudy_puresky_2k.hdr") is { } clear &&
                Core.AssetLib.Texture("res://assets/ph/hdri/belfast_sunset_puresky_2k.hdr") is { } dusk)
            {
                _skyShader = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/sky.gdshader") };
                _skyShader.SetShaderParameter("clear_sky", clear);
                _skyShader.SetShaderParameter("dusk_sky", dusk);
                _skyShader.SetShaderParameter("overcast_sky", hdr);
                _clearSunAz = SunAzimuth(clear);
                _duskSunAz = SunAzimuth(dusk);
                skyMat = _skyShader;
            }
        }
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
            AdjustmentEnabled = true, AdjustmentSaturation = 0.68f, AdjustmentContrast = 1.12f,   // bleak, washed-out colours
        };
        AddChild(new WorldEnvironment { Environment = _env });

        _sun = new DirectionalLight3D
        {
            ShadowEnabled = true, LightEnergy = 1.4f, LightColor = new Color(1f, 0.93f, 0.82f),
            DirectionalShadowMaxDistance = 110, DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel2Splits, ShadowBlur = 1.5f, DirectionalShadowBlendSplits = true,
        };
        _moon = new DirectionalLight3D
        {
            ShadowEnabled = true, LightEnergy = 0.3f, LightColor = new Color(0.6f, 0.7f, 0.95f), LightVolumetricFogEnergy = 0.35f, LightAngularDistance = 0, SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel2Splits, DirectionalShadowMaxDistance = 90, ShadowBlur = 1.8f, DirectionalShadowBlendSplits = true,
        };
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
        _rainMat = (ParticleProcessMaterial)_rain.ProcessMaterial;
        // Drops stop on roofs and awnings: a height field of the world around the camera hides particles on contact.
        _rainMat.CollisionMode = ParticleProcessMaterial.CollisionModeEnum.HideOnContact;
        AddChild(_rain);
        AddChild(new GpuParticlesCollisionHeightField3D
        {
            Size = new Vector3(64, 60, 64), Resolution = GpuParticlesCollisionHeightField3D.ResolutionEnum.Resolution256,
            UpdateMode = GpuParticlesCollisionHeightField3D.UpdateModeEnum.Always, FollowCameraEnabled = true,
        });

        _bolt = new DirectionalLight3D { ShadowEnabled = false, LightEnergy = 0, LightColor = new Color(0.78f, 0.84f, 1f), Visible = false };
        AddChild(_bolt);

        if (AudioServer.GetBusIndex(WeatherBus) < 0)
        {
            var idx = AudioServer.BusCount;
            AudioServer.AddBus();
            AudioServer.SetBusName(idx, WeatherBus);
            AudioServer.SetBusSend(idx, "Master");
            AudioServer.AddBusEffect(idx, new AudioEffectLowPassFilter { CutoffHz = 20000 });
        }
        _muffle = (AudioEffectLowPassFilter)AudioServer.GetBusEffect(AudioServer.GetBusIndex(WeatherBus), 0);
        _rainSound = Loop("res://assets/audio/weather/rain_loop.ogg");
        _stormSound = Loop("res://assets/audio/weather/storm_loop.ogg");
        // Background of the world: birds by day, crickets at night, wind always (stronger in a storm).
        _birdsSound = Loop("res://assets/audio/ambient/birds.ogg");
        _cricketsSound = Loop("res://assets/audio/ambient/crickets.mp3");
        _windSound = Loop("res://assets/audio/ambient/wind.wav");

        Core.Graphics.Changed += ApplyQuality;
        ApplyQuality();
    }

    public override void _ExitTree() => Core.Graphics.Changed -= ApplyQuality;

    AudioStreamPlayer Loop(string path)
    {
        var p = new AudioStreamPlayer { Bus = WeatherBus, VolumeDb = -80 };
        if (ResourceLoader.Exists(path) && GD.Load<AudioStream>(path) is { } s)
        {
            if (s is AudioStreamOggVorbis ogg) ogg.Loop = true;
            if (s is AudioStreamMP3 mp3) mp3.Loop = true;
            if (s is AudioStreamWav wav)
            {
                wav.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
                wav.LoopBegin = 0;
                wav.LoopEnd = (int)(wav.GetLength() * wav.MixRate);
            }
            p.Stream = s;
        }
        AddChild(p);
        return p;
    }

    static float Db(float linear) => linear < 0.001f ? -80f : Mathf.LinearToDb(linear);

    /// <summary>Jumps the slow weather fades to their targets (tests).</summary>
    public void DebugSnap()
    {
        _rainAmount = RainAt(Weather, Hour);
        _storm = Weather == "Storm" ? 1 : 0;
        _fog = Weather == "Fog" ? 1 : 0;
    }

    public string DebugState() =>
        $"rain={_rainAmount:0.00} storm={_storm:0.00} fog={_fog:0.00} sheltered={_sheltered:0.00} rainAudio={(_rainSound.Playing ? _rainSound.VolumeDb.ToString("0") + "dB" : "off")} stormAudio={(_stormSound.Playing ? _stormSound.VolumeDb.ToString("0") + "dB" : "off")} cutoff={_muffle.CutoffHz:0}";

    /// <summary>Forces a lightning strike now (tests).</summary>
    public void Strike() => _nextBolt = 0;

    void Lightning(float delta)
    {
        if (_storm > 0.6f)
        {
            _nextBolt -= delta;
            if (_nextBolt <= 0)
            {
                _nextBolt = (float)GD.RandRange(6.0, 20.0);
                _boltT = 0;
                Strikes++;
                // 2-4 flickers in ~0.4 s, like a real return stroke.
                var n = GD.RandRange(2, 4);
                _boltPattern = new float[n * 2];
                var t = 0f;
                for (var i = 0; i < n; i++) { _boltPattern[i * 2] = t; _boltPattern[i * 2 + 1] = (float)GD.RandRange(0.35, 1.0) * (i == 0 ? 1f : 0.8f); t += (float)GD.RandRange(0.05, 0.16); }
                _bolt.LookAtFromPosition(Vector3.Zero, new Vector3((float)GD.RandRange(-1.0, 1.0), -1f, (float)GD.RandRange(-1.0, 1.0)).Normalized(), Vector3.Forward);
                var distance = (float)GD.RandRange(250.0, 4500.0);
                var near = distance < 1100;
                var thunder = new AudioStreamPlayer
                {
                    Stream = Core.Sfx.Get(near ? (GD.Randf() < 0.5f ? "thunder_near" : "thunder_near2") : (GD.Randf() < 0.5f ? "thunder_far" : "thunder_far2")),
                    Bus = WeatherBus, VolumeDb = near ? Mathf.Lerp(4f, -4f, distance / 1100f) : Mathf.Lerp(-3f, -14f, (distance - 1100) / 3400f),
                    PitchScale = (float)GD.RandRange(0.85, 1.1),
                };
                AddChild(thunder);
                thunder.Finished += thunder.QueueFree;
                GetTree().CreateTimer(distance / 343f).Timeout += () => { if (IsInstanceValid(thunder)) thunder.Play(); };
            }
        }
        _boltT += delta;
        var flash = 0f;
        for (var i = 0; i + 1 < _boltPattern.Length; i += 2)
        {
            var dt = _boltT - _boltPattern[i];
            if (dt >= 0 && dt < 0.25f) flash = Mathf.Max(flash, _boltPattern[i + 1] * Mathf.Exp(-dt * 22f));
        }
        _bolt.Visible = flash > 0.01f;
        _bolt.LightEnergy = flash * 7f;
        _env.AdjustmentBrightness = 1f + flash * 1.1f;
        if (_pano is not null) _pano.EnergyMultiplier += flash * 2.5f;
        if (_skyShader is not null) _skyShader.SetShaderParameter("energy", _skyEnergy + flash * 2.5f);
        _env.AmbientLightEnergy += flash * 1.5f;
    }

    void WeatherAudio(float delta)
    {
        // Roof check a few times a second: rain on a roof is a muffled drumming, not a downpour.
        _shelterCheck -= delta;
        if (_shelterCheck <= 0 && Follow is not null && IsInsideTree())
        {
            _shelterCheck = 0.25f;
            var from = Follow.GlobalPosition + Vector3.Up * 1.7f;
            var hit = GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(from, from + Vector3.Up * 25, WorldGen.LayerWorld));
            _shelterTarget = hit.Count > 0 ? 1f : 0f;
        }
        _sheltered = Mathf.MoveToward(_sheltered, _shelterTarget, delta * 2.5f);
        _muffle.CutoffHz = Mathf.Lerp(20000f, 700f, _sheltered);
        var shelterDb = -7f * _sheltered;
        var rainLevel = _rainAmount * (1f - _storm * 0.35f);
        SetLoop(_rainSound, Db(rainLevel * 0.9f) + shelterDb);
        SetLoop(_stormSound, Db(_storm * _rainAmount * 0.9f) + shelterDb);
        var day = Mathf.SmoothStep(5.2f, 6.8f, Hour) * (1f - Mathf.SmoothStep(18.2f, 19.6f, Hour));
        var ambientDb = -9f * _sheltered;
        SetLoop(_birdsSound, Db(day * (1f - _rainAmount) * 0.32f) + ambientDb);
        SetLoop(_cricketsSound, Db((1f - day) * (1f - _rainAmount * 0.85f) * 0.26f) + ambientDb);
        SetLoop(_windSound, Db(0.13f + _storm * 0.3f + _fog * 0.04f) + ambientDb);
        DebugAmbient = $"birds={(_birdsSound.Playing ? _birdsSound.VolumeDb.ToString("0") : "off")} crickets={(_cricketsSound.Playing ? _cricketsSound.VolumeDb.ToString("0") : "off")} wind={(_windSound.Playing ? _windSound.VolumeDb.ToString("0") : "off")}";
    }

    /// <summary>Test hook: the ambience loops' levels (dB) or "off".</summary>
    public string DebugAmbient { get; private set; } = "";
    float _shelterTarget;

    static void SetLoop(AudioStreamPlayer p, float db)
    {
        if (p.Stream is null) return;
        p.VolumeDb = db;
        if (db > -60 && !p.Playing) p.Play((float)GD.RandRange(0.0, 20.0));
        else if (db <= -60 && p.Playing) p.Stop();
    }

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
        _moon.DirectionalShadowMaxDistance = Core.Graphics.ShadowDistance * 0.7f;
        _moon.ShadowEnabled = q >= Core.Quality.Medium;
        _sun.DirectionalShadowMode = q >= Core.Quality.High ? DirectionalLight3D.ShadowMode.Parallel4Splits : DirectionalLight3D.ShadowMode.Parallel2Splits;
        _sun.ShadowBlur = q == Core.Quality.Low ? 0.5f : 1.5f;
        // Ultra realista: a sun with a real angular size, so shadows are sharp at the contact and soften with
        // distance, and longer screen-space reflections. (SDFGI was tried: it leaves interiors pitch black.)
        if (q >= Core.Quality.Realistic) _env.SsrMaxSteps = 96;
        _sun.LightAngularDistance = q >= Core.Quality.Realistic ? 0.55f : 0f;
        _rain.Amount = q switch { Core.Quality.Low => 1500, Core.Quality.Medium => 3000, _ => 6000 };
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("Atmosphere.I");
        // Sun path: rises at 6h in the east, sets at 18h.
        var t = (Hour - 6f) / 12f * Mathf.Pi;
        var elevation = Mathf.Sin(t);
        var sunDir = new Vector3(Mathf.Cos(t), Mathf.Sin(t), 0.35f).Normalized();
        _sun.LookAtFromPosition(Vector3.Zero, -sunDir, Vector3.Forward);
        // The moon crosses the sky from dusk to dawn, never too low so its shadows stay readable.
        var mt = Mathf.Clamp((Mathf.PosMod(Hour - 17f, 24f)) / 14f, 0f, 1f) * Mathf.Pi;
        var moonDir = new Vector3(Mathf.Cos(mt) * 0.9f, 0.42f + 0.5f * Mathf.Sin(mt), -0.55f).Normalized();
        _moon.LookAtFromPosition(Vector3.Zero, -moonDir, Vector3.Up);

        var day = Mathf.SmoothStep(-0.12f, 0.25f, elevation);
        var dusk = Mathf.Clamp(1f - Mathf.Abs(elevation) * 4f, 0f, 1f);
        // How cloudy the sky is: clear weather has a bright sun and crisp shadows, rain/fog/storm a flat grey light.
        _overcastSmooth = Mathf.Max(Mathf.Max(_rainAmount, _storm), _fog);
        var sunny = 1f - _overcastSmooth;
        _sun.LightEnergy = (_pano is null ? 1.5f : Mathf.Lerp(0.55f, 2.1f, sunny)) * day * (1f - _rainAmount * 0.3f - _storm * 0.3f);
        _sun.ShadowOpacity = Mathf.Lerp(0.55f, 1f, sunny);
        _sun.Visible = day > 0.01f;
        _sun.LightColor = new Color(1f, 0.93f, 0.82f).Lerp(new Color(1f, 0.55f, 0.3f), dusk);
        var night = 1f - Mathf.SmoothStep(0f, 0.22f, day);
        _moon.Visible = night > 0.01f;
        _moon.LightEnergy = 1.15f * night * (1f - 0.8f * _overcastSmooth) * (NightVision ? 0.1f : 1f);

        var nightTop = new Color(0.015f, 0.02f, 0.035f);
        var nightHorizon = new Color(0.04f, 0.05f, 0.07f);
        var dayTop = new Color(0.22f, 0.29f, 0.36f).Lerp(new Color(0.30f, 0.32f, 0.34f), _rainAmount).Lerp(new Color(0.13f, 0.14f, 0.16f), _storm);
        var dayHorizon = new Color(0.56f, 0.57f, 0.55f).Lerp(new Color(0.45f, 0.46f, 0.46f), _rainAmount).Lerp(new Color(0.26f, 0.27f, 0.29f), _storm);
        _sky.SkyTopColor = nightTop.Lerp(dayTop, day);
        _sky.SkyHorizonColor = nightHorizon.Lerp(dayHorizon, day).Lerp(new Color(0.75f, 0.45f, 0.28f), dusk * 0.5f * day);
        _sky.GroundHorizonColor = _sky.SkyHorizonColor * 0.7f;
        // At night the sky photo is black: a faint cool light stands for the starlight and the glow of the air.
        _env.AmbientLightColor = new Color(0.34f, 0.46f, 0.72f);
        _env.AmbientLightSkyContribution = Mathf.Lerp(0.25f, 1f, day);
        _env.AmbientLightEnergy = Mathf.Lerp(NightVision ? 0.08f : 0.42f, _pano is null ? 0.75f : 0.5f, day) * (1f - _storm * 0.35f) * (NightVision ? 5f : 1f);
        // Through the goggles: a plain linear image (the post-process does the amplifying and keeps the warm
        // bodies' colour), no fog or glow smearing it.
        if (NightVision != _nvApplied)
        {
            _nvApplied = NightVision;
            _env.TonemapMode = NightVision ? Godot.Environment.ToneMapper.Linear : Godot.Environment.ToneMapper.Agx;
            _env.GlowEnabled = !NightVision && Core.Graphics.Glow;
            _env.VolumetricFogEnabled = !NightVision && Core.Graphics.Volumetric;
            _env.FogEnabled = !NightVision;
            _env.AdjustmentSaturation = NightVision ? 1f : 0.68f;   // the goggles need the bodies' full colour
        }
        if (_skyShader is not null)
        {
            _skyEnergy = Mathf.Lerp(0.01f, 1.0f, day) * (1f - _rainAmount * 0.35f - _storm * 0.35f);
            _skyShader.SetShaderParameter("energy", _skyEnergy);
            _skyShader.SetShaderParameter("w_overcast", _overcastSmooth);
            // Sunset photo around dawn and dusk.
            _skyShader.SetShaderParameter("w_dusk", Mathf.Clamp(1f - Mathf.Abs(elevation) * 3.2f, 0f, 1f));
            _skyShader.SetShaderParameter("moon_dir", moonDir);
            _skyShader.SetShaderParameter("stars", Mathf.Clamp(1f - day * 3f, 0f, 1f));
            var sunAz = Mathf.Atan2(sunDir.X, -sunDir.Z);
            _skyShader.SetShaderParameter("rot_clear", _clearSunAz - sunAz);
            _skyShader.SetShaderParameter("rot_dusk", _duskSunAz - sunAz);
            _env.FogLightColor = new Color(0.62f, 0.66f, 0.72f).Lerp(new Color(0.62f, 0.64f, 0.66f), _overcastSmooth).Lerp(new Color(0.85f, 0.6f, 0.42f), dusk * sunny * 0.6f) * Mathf.Lerp(0.045f, 1f, day) * (1f - _storm * 0.4f);
            // Cold haze under the moon.
            _env.FogLightColor = _env.FogLightColor.Lerp(new Color(0.014f, 0.02f, 0.034f), night);
        }
        else if (_pano is not null)
        {
            _pano.EnergyMultiplier = Mathf.Lerp(0.012f, 1.0f, day) * (1f - _rainAmount * 0.35f - _storm * 0.35f);
            _env.FogLightColor = new Color(0.62f, 0.64f, 0.66f) * Mathf.Lerp(0.05f, 1f, day) * (1f - _storm * 0.4f);
        }
        LampTick(day, (float)delta);
        if (_pano is null) _env.FogLightColor = _sky.SkyHorizonColor;
        _env.FogSkyAffect = Mathf.Lerp(1f, 0.25f, night * sunny);   // stars and moon through the haze
        _env.VolumetricFogSkyAffect = Mathf.Lerp(1f, 0.2f, night * sunny);
        _env.FogDensity = Mathf.Lerp(0.0008f, 0.008f, _rainAmount) + _storm * 0.004f + _fog * 0.02f;
        // Mist hangs in the air at night and burns off in the morning; it is what the lamps and the moon light up.
        var mist = Mathf.Max(night, dusk * 0.7f) * (1f - _rainAmount);
        _env.VolumetricFogDensity = Mathf.Lerp(0.0022f + 0.005f * mist, 0.02f, _rainAmount) + _fog * 0.04f;
        // Thick mist is lit by the whole sky, not only by the sun: without this, rain and fog painted the sky dark brown.
        var lit = new Color(0.5f, 0.525f, 0.55f) * (Mathf.Lerp(0.02f, 1f, day) * (1f - _storm * 0.62f) * _overcastSmooth);
        _env.VolumetricFogEmission = new Color(lit.R, lit.G, lit.B);

        // Weather comes from the server (it rolls clear / rain / storm / fog spells); changes fade in over ~20 s.
        var dt = (float)delta;
        _rainTarget = RainAt(Weather, Hour);
        _rainAmount = Mathf.MoveToward(_rainAmount, _rainTarget, dt * 0.05f);
        _storm = Mathf.MoveToward(_storm, Weather == "Storm" ? 1f : 0f, dt * 0.05f);
        _fog = Mathf.MoveToward(_fog, Weather == "Fog" ? 1f : 0f, dt * 0.04f);
        _rain.Emitting = _rainAmount > 0.05f;
        _rain.AmountRatio = _rainAmount;
        // Storm wind: drops slant and fall harder.
        _rainMat.Direction = new Vector3(0.1f + _storm * 0.45f, -1, 0.05f + _storm * 0.2f);
        _rainMat.InitialVelocityMin = 22 + _storm * 6;
        _rainMat.InitialVelocityMax = 26 + _storm * 8;
        Lightning(dt);
        WeatherAudio(dt);
        if (Follow is not null) _rain.GlobalPosition = Follow.GlobalPosition + Vector3.Up * 18;
    }

    /// <summary>Rain intensity 0..1 for a weather mode and hour (shared by the client visuals and the server survival rules).</summary>
    public static float RainAt(string weather, float hour) => weather switch
    {
        "Rain" => 1f, "Storm" => 1f, "Clear" => 0f, "Fog" => 0f,
        // The server resolves "Dynamic" into one of the above; an old server may still send it.
        _ => 0f,
    };
}
