using System;
using System.Collections.Generic;
using Ashkarrow.Core;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.Net;

/// <summary>
/// Handling of each drivable type (names match the backend's vehicle types). Kind: car, bike or heli.
/// TopSpeed in m/s; FrontShots: hits on the front (engine) that kill the engine; Sound: engine loop and its base pitch.
/// </summary>
public record VehicleSpec(string Type, string Name, string Kind, float Mass, float Engine, float TopSpeed, int FrontShots, string Sound, float Pitch, Color Paint)
{
    public VehicleModels.Layout L => VehicleModels.Layouts[Type];
    public float Length => L.Length;
    public float Width => L.Width;
    public float Height => L.Height;
    public bool FourByFour => Type is "Pickup4x4" or "ArmoredCarrier";

    /// <summary>Where the engine sits (smoke comes out there; shots near it count as engine hits).</summary>
    public Vector3 EngineAt => Type switch
    {
        "Pickup4x4" => new(0, 1.2f, 1.9f),
        "Motorcycle" => new(0, 0.6f, 0.15f),
        "DirtBike" => new(0, 0.6f, 0.08f),
        "ArmoredCarrier" => new(0, 1.65f, 2.1f),
        "Helicopter" => new(0, 2.6f, -1.2f),
        _ => new(0, 0.95f, 1.55f),
    };
}

public static class VehicleSpecs
{
    public static readonly Dictionary<string, VehicleSpec> All = new()
    {
        ["Sedan"] = new("Sedan", "Sedã", "car", 1350, 5200, 52, 10, "engine_loop_2", 1.0f, new Color(0.08f, 0.12f, 0.22f)),
        ["Pickup4x4"] = new("Pickup4x4", "Caminhonete 4x4", "car", 2100, 7600, 46, 12, "engine_loop_1", 0.82f, new Color(0.55f, 0.55f, 0.56f)),
        ["Motorcycle"] = new("Motorcycle", "Moto esportiva", "bike", 230, 3000, 70, 5, "engine_loop_4", 1.15f, new Color(0.7f, 0.05f, 0.04f)),
        ["DirtBike"] = new("DirtBike", "Moto de trilha", "bike", 130, 1700, 38, 4, "engine_loop_5", 1.25f, new Color(0.95f, 0.45f, 0.05f)),
        ["ArmoredCarrier"] = new("ArmoredCarrier", "Blindado 4x4", "car", 9500, 36000, 30, 32, "engine_loop_0", 0.62f, new Color(0.3f, 0.33f, 0.22f)),
        ["Helicopter"] = new("Helicopter", "Helicóptero", "heli", 1450, 0, 60, 14, "helicopter", 1.0f, new Color(0.1f, 0.16f, 0.28f)),
    };

    public static VehicleSpec Get(string type) => All.GetValueOrDefault(type) ?? All["Sedan"];

    /// <summary>Tank size (litres), consumption on the move (litres per 100 km) and idling (litres per hour).</summary>
    public static (float TankL, float Per100Km, float IdleLph) Fuel(string type) => type switch
    {
        "Pickup4x4" => (80, 13, 1.0f),
        "Motorcycle" => (15, 5, 0.4f),
        "DirtBike" => (8, 4, 0.3f),
        "ArmoredCarrier" => (160, 35, 2.5f),
        "Helicopter" => (300, 90, 25f),
        _ => (55, 9, 0.8f),
    };
}

/// <summary>
/// A drivable vehicle on a client. The driver's machine simulates it (VehicleBody3D with raycast wheels; a flight model
/// for the helicopter) and reports where it is; on every other machine it is a frozen body that glides to the reported
/// position. Engine sound follows speed (or rotor speed); damage shows as smoke from the engine and saps power.
/// </summary>
public partial class Vehicle : VehicleBody3D
{
    public int Id;
    public string Type = "Sedan";
    public VehicleSpec Spec = VehicleSpecs.All["Sedan"];
    int _driver;
    public Node3D Seat = null!;
    public Camera3D ChaseCam = null!;
    /// <summary>Driver's-eye camera (V while driving): inside the cabin, looking out of the windscreen.</summary>
    public Camera3D CockpitCam = null!;
    readonly List<VehicleWheel3D> _wheels = new();
    Vector3 _netPos;
    Quaternion _netRot = Quaternion.Identity;
    Vector3 _netVel;
    bool _local;
    float _camYaw, _camPitch = -0.18f;
    float _steer, _throttle;

    // Bikes: everything visible leans into turns; the front turns on the steering axis; wheels spin by speed.
    Node3D? _lean, _steerNode;
    MeshInstance3D? _frontWheel, _rearWheel;
    float _leanAngle, _spin;
    // Helicopter.
    Node3D? _rotor, _tailRotor;
    float _rotorSpeed, _rotorAngle;
    // Engine sound and smoke.
    AudioStreamPlayer3D _engLow = null!, _engHigh = null!;
    GpuParticles3D _smoke = null!;
    ParticleProcessMaterial _smokeMat = null!;
    float _engineOn;
    Vector3 _prevVel;
    double _lastCrash;

    /// <summary>Engine damage 0–1 from the server: smoke from 0.5, dead engine at 1 (repair kit fixes it).</summary>
    public float Damage { get; private set; }

    /// <summary>Fuel in the tank (litres, from the server; the server burns it as the vehicle moves).</summary>
    public float Fuel { get; set; } = -1;
    public float FuelFraction => Fuel < 0 ? 1 : Fuel / VehicleSpecs.Fuel(Type).TankL;
    bool Dry => Fuel == 0;

    /// <summary>Raised on the driver's machine when the vehicle stops or swerves hard (change of speed in m/s).</summary>
    public Action<float>? Crashed;

    public int Driver
    {
        get => _driver;
        set
        {
            _driver = value;
        }
    }

    public static Vehicle Create(int id, string type, Color paint)
    {
        var spec = VehicleSpecs.Get(type);
        type = spec.Type;
        var l = spec.L;
        var v = new Vehicle { Id = id, Type = type, Spec = spec, Name = $"Vehicle_{id}", Mass = spec.Mass };
        v.CollisionLayer = WorldGen.LayerWorld;
        v.CollisionMask = WorldGen.LayerWorld;
        v.CenterOfMassMode = CenterOfMassModeEnum.Custom;
        v.ContinuousCd = true;
        Node3D visual = v;
        switch (spec.Kind)
        {
            case "heli":
                v.CenterOfMass = new Vector3(0, 1.3f, 0.1f);
                v.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(2.25f, 2.5f, 3.8f) }, Position = new Vector3(0, 1.28f, 0.15f) });
                v.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(0.5f, 0.6f, 4.6f) }, Position = new Vector3(0, 1.9f, -4.2f) });
                v.AngularDamp = 2.5f;
                break;
            case "bike":
                v.CenterOfMass = new Vector3(0, 0.45f, 0);
                v.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(0.42f, 0.6f, l.Length - 0.2f) }, Position = new Vector3(0, 0.75f, 0) });
                break;
            default:
                var bottom = l.WheelRadius * (spec.Type == "ArmoredCarrier" ? 1.25f : 1.05f);
                v.CenterOfMass = new Vector3(0, l.WheelRadius * (spec.Type == "ArmoredCarrier" ? 0.9f : 0.55f), 0.1f);   // low: cars slide before they roll
                v.AddChild(new CollisionShape3D
                {
                    Shape = new BoxShape3D { Size = new Vector3(l.Width - 0.05f, l.Height - bottom - 0.05f, l.Length - 0.1f) },
                    Position = new Vector3(0, (bottom + l.Height) / 2, 0),
                });
                break;
        }
        if (spec.Kind == "bike")
        {
            v._lean = new Node3D { Name = "Lean" };
            v.AddChild(v._lean);
            visual = v._lean;
        }
        visual.AddChild(new MeshInstance3D { Name = "Body", Mesh = VehicleModels.Body(type, paint), CastShadow = GeometryInstance3D.ShadowCastingSetting.On });

        if (spec.Kind != "heli")
        {
            // Raycast wheels. Bikes get four close together under the two real ones (the lean is visual).
            var track = spec.Kind == "bike" ? 0.14f : l.Track;
            foreach (var (x, z) in new[] { (track, l.FrontAxleZ), (-track, l.FrontAxleZ), (track, l.RearAxleZ), (-track, l.RearAxleZ) })
            {
                var front = z > 0;
                var w = new VehicleWheel3D
                {
                    Position = new Vector3(x, l.WheelRadius + 0.16f, z),
                    WheelRadius = l.WheelRadius, WheelRestLength = 0.22f, SuspensionTravel = spec.Type == "ArmoredCarrier" ? 0.25f : 0.18f,
                    SuspensionStiffness = spec.Kind == "bike" ? 60 : spec.Type == "ArmoredCarrier" ? 70 : 48, SuspensionMaxForce = spec.Mass * 9.8f * 1.8f,
                    DampingCompression = 0.6f, DampingRelaxation = 0.9f, WheelFrictionSlip = spec.Kind == "bike" ? 3.6f : 3.2f,
                    WheelRollInfluence = spec.Kind == "bike" ? 0.02f : 0.03f,
                    UseAsSteering = front, UseAsTraction = !front || spec.FourByFour,
                };
                if (spec.Kind != "bike")
                    w.AddChild(new MeshInstance3D { Mesh = VehicleModels.Wheel(type, right: x < 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.On });
                v._wheels.Add(w);
                v.AddChild(w);
            }
        }
        if (spec.Kind == "bike")
        {
            var (head, rake) = VehicleModels.BikeHead(type);
            v._steerNode = new Node3D { Name = "Steer", Position = head, Basis = new Basis(Vector3.Right, -rake) };
            v._lean!.AddChild(v._steerNode);
            v._steerNode.AddChild(new MeshInstance3D { Mesh = VehicleModels.BikeFront(type, paint) });
            var toAxle = v._steerNode.Basis.Inverse() * (new Vector3(0, l.WheelRadius, l.FrontAxleZ) - head);
            v._frontWheel = new MeshInstance3D { Mesh = VehicleModels.Wheel(type, false), Position = toAxle };
            v._steerNode.AddChild(v._frontWheel);
            v._rearWheel = new MeshInstance3D { Mesh = VehicleModels.Wheel(type, true), Position = new Vector3(0, l.WheelRadius, l.RearAxleZ) };
            v._lean.AddChild(v._rearWheel);
        }
        if (spec.Kind == "heli")
        {
            v._rotor = new Node3D { Position = VehicleModels.MainRotorAt };
            v._rotor.AddChild(new MeshInstance3D { Mesh = VehicleModels.Rotor(false) });
            v.AddChild(v._rotor);
            v._tailRotor = new Node3D { Position = VehicleModels.TailRotorAt };
            v._tailRotor.AddChild(new MeshInstance3D { Mesh = VehicleModels.Rotor(true) });
            v.AddChild(v._tailRotor);
        }

        var seat = spec.Kind switch
        {
            "bike" => new Vector3(0, 0.25f, -0.25f),
            "heli" => new Vector3(-0.4f, 0.35f, 0.8f),
            _ when type == "ArmoredCarrier" => new Vector3(0.5f, 0.9f, 0.9f),
            _ => new Vector3(0.38f, l.WheelRadius - 0.1f, type == "Pickup4x4" ? 0.25f : -0.1f),
        };
        if (spec.Kind == "car") v.AddInterior();
        v.Seat = new Node3D { Name = "Seat", Position = seat };
        v.AddChild(v.Seat);
        v.ChaseCam = new Camera3D { Fov = 72, Far = 4000, Current = false };
        v.AddChild(v.ChaseCam);
        v.ChaseCam.TopLevel = true;
        v.CockpitCam = new Camera3D { Fov = 74, Near = 0.04f, Far = 4000, Current = false, Name = "Cockpit" };
        v.AddChild(v.CockpitCam);

        // Engine: two layers of the recorded loop (idle/low and high revs) cross-faded by the revs.
        v._engLow = new AudioStreamPlayer3D { Stream = Loop(spec.Sound), UnitSize = spec.Kind == "heli" ? 14 : 6, MaxDistance = spec.Kind == "heli" ? 600 : 160, VolumeDb = -80, Bus = Sfx.WorldBus };
        v._engHigh = new AudioStreamPlayer3D { Stream = Loop(spec.Kind == "heli" ? spec.Sound : spec.Type == "ArmoredCarrier" ? "engine_loop_1" : "engine_loop_3"), UnitSize = 6, MaxDistance = 160, VolumeDb = -80, Bus = Sfx.WorldBus };
        v.AddChild(v._engLow);
        v.AddChild(v._engHigh);
        v._engLow.Position = v._engHigh.Position = spec.EngineAt;

        // Smoke from a damaged engine: soft puffs that rise, grow and drift.
        v._smokeMat = new ParticleProcessMaterial
        {
            Direction = Vector3.Up, Spread = 18, InitialVelocityMin = 0.8f, InitialVelocityMax = 1.8f, Gravity = new Vector3(0.3f, 0.9f, 0),
            ScaleMin = 0.6f, ScaleMax = 1.2f, DampingMin = 0.6f, DampingMax = 1.2f,
            ScaleCurve = new CurveTexture { Curve = SmokeCurve() },
            Color = new Color(0.55f, 0.55f, 0.55f, 0.55f),
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere, EmissionSphereRadius = 0.25f,
        };
        var puff = new QuadMesh { Size = new Vector2(1.2f, 1.2f) };
        puff.Material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, VertexColorUseAsAlbedo = true,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles, AlbedoTexture = SmokeTexture(), DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
        };
        v._smoke = new GpuParticles3D
        {
            Amount = 48, Lifetime = 3.5f, Emitting = false, ProcessMaterial = v._smokeMat, DrawPass1 = puff, Position = spec.EngineAt,
            VisibilityAabb = new Aabb(new Vector3(-8, -2, -8), new Vector3(16, 20, 16)), FixedFps = 30, LocalCoords = false,
        };
        v.AddChild(v._smoke);

        v.Freeze = true;
        v.FreezeMode = FreezeModeEnum.Kinematic;
        return v;
    }

    static Curve SmokeCurve()
    {
        var c = new Curve { MaxValue = 3 };
        c.AddPoint(new Vector2(0, 0.4f));
        c.AddPoint(new Vector2(1, 2.4f));
        return c;
    }

    static AudioStream? _starter;
    static AudioStream? Starter => _starter ??= ResourceLoader.Exists("res://assets/audio/vehicles/engine_start.wav") ? GD.Load<AudioStream>("res://assets/audio/vehicles/engine_start.wav") : null;

    static Texture2D? _smokeTex;
    static Texture2D SmokeTexture() => _smokeTex ??= new GradientTexture2D
    {
        Gradient = new Gradient { Offsets = [0f, 0.5f, 1f], Colors = [new Color(1, 1, 1, 1), new Color(1, 1, 1, 0.45f), new Color(1, 1, 1, 0)] },
        Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1f, 0.5f), Width = 64, Height = 64,
    };

    static readonly Dictionary<string, AudioStream?> Loops = new();
    static AudioStream? Loop(string name)
    {
        if (Loops.TryGetValue(name, out var s)) return s;
        var path = $"res://assets/audio/vehicles/{name}." + (name == "helicopter" ? "mp3" : "wav");
        if (!ResourceLoader.Exists(path)) return Loops[name] = null;
        var src = GD.Load<AudioStream>(path);
        switch (src)
        {
            case AudioStreamWav wav:
                var w = (AudioStreamWav)wav.Duplicate();
                w.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
                w.LoopBegin = 0;
                w.LoopEnd = (int)(w.GetLength() * w.MixRate) - 1;
                return Loops[name] = w;
            case AudioStreamMP3 mp3:
                var m = (AudioStreamMP3)mp3.Duplicate();
                m.Loop = true;
                return Loops[name] = m;
        }
        return Loops[name] = src;
    }

    /// <summary>The look of a vehicle type alone (staff panel pictures): body and wheels, no physics.</summary>
    public static Node3D Preview(string type)
    {
        var spec = VehicleSpecs.Get(type);
        var l = spec.L;
        var root = new Node3D();
        root.AddChild(new MeshInstance3D { Mesh = VehicleModels.Body(spec.Type, spec.Paint) });
        if (spec.Kind == "car")
            foreach (var (x, z) in new[] { (l.Track, l.FrontAxleZ), (-l.Track, l.FrontAxleZ), (l.Track, l.RearAxleZ), (-l.Track, l.RearAxleZ) })
                root.AddChild(new MeshInstance3D { Mesh = VehicleModels.Wheel(spec.Type, x < 0), Position = new Vector3(x, l.WheelRadius, z) });
        else if (spec.Kind == "bike")
        {
            var (head, rake) = VehicleModels.BikeHead(spec.Type);
            var steer = new Node3D { Position = head, Basis = new Basis(Vector3.Right, -rake) };
            steer.AddChild(new MeshInstance3D { Mesh = VehicleModels.BikeFront(spec.Type, spec.Paint) });
            steer.AddChild(new MeshInstance3D { Mesh = VehicleModels.Wheel(spec.Type, false), Position = steer.Basis.Inverse() * (new Vector3(0, l.WheelRadius, l.FrontAxleZ) - head) });
            root.AddChild(steer);
            root.AddChild(new MeshInstance3D { Mesh = VehicleModels.Wheel(spec.Type, true), Position = new Vector3(0, l.WheelRadius, l.RearAxleZ) });
        }
        else
        {
            root.AddChild(new MeshInstance3D { Mesh = VehicleModels.Rotor(false), Position = VehicleModels.MainRotorAt, Rotation = new Vector3(0, 0.6f, 0) });
            root.AddChild(new MeshInstance3D { Mesh = VehicleModels.Rotor(true), Position = VehicleModels.TailRotorAt });
        }
        return root;
    }

    Humanoid? _rider;
    Node3D? _wheelPivot, _key;

    /// <summary>
    /// The cabin seen from the driver's seat (and through the windows): dashboard with the instrument hood, a
    /// steering wheel on its column that turns with the steering, the rear-view mirror.
    /// </summary>
    void AddInterior()
    {
        var hips = RiderHips;
        var l = Spec.L;
        // Top of the doors (the body is solid up to here): the cabin trim sits on it.
        var belt = Type switch { "Sedan" => 0.96f, "Pickup4x4" => 1.2f, _ => hips.Y + 0.46f };
        var inner = l.Width - 0.34f;
        // Grained dark-grey plastics, a lighter cloth on the doors and seats, a leather wheel that catches the light.
        var grain = new NoiseTexture2D { Width = 256, Height = 256, Seamless = true, Noise = new FastNoiseLite { Frequency = 0.35f } };
        var dashMat = new StandardMaterial3D { AlbedoColor = new Color(0.16f, 0.16f, 0.165f), Roughness = 0.72f, RoughnessTexture = grain, Uv1Scale = new Vector3(6, 6, 6) };
        var trimMat = new StandardMaterial3D { AlbedoColor = new Color(0.33f, 0.31f, 0.29f), Roughness = 0.95f, AlbedoTexture = grain, Uv1Scale = new Vector3(3, 3, 3) };
        var leatherMat = new StandardMaterial3D { AlbedoColor = new Color(0.07f, 0.065f, 0.06f), Roughness = 0.42f, ClearcoatEnabled = true, Clearcoat = 0.25f, ClearcoatRoughness = 0.5f };
        var glassMat = new StandardMaterial3D { AlbedoColor = new Color(0.05f, 0.055f, 0.06f), Roughness = 0.25f, Metallic = 0.6f };
        var mirrorMat = new StandardMaterial3D { AlbedoColor = new Color(0.7f, 0.72f, 0.74f), Roughness = 0.04f, Metallic = 1f };
        var gaugeMat = new StandardMaterial3D { AlbedoColor = new Color(0.03f, 0.03f, 0.035f), EmissionEnabled = true, Emission = new Color(0.08f, 0.07f, 0.05f), Roughness = 0.2f };
        var ringMat = new StandardMaterial3D { AlbedoColor = new Color(0.9f, 0.9f, 0.88f), EmissionEnabled = true, Emission = new Color(1f, 0.62f, 0.25f), EmissionEnergyMultiplier = 0.9f };
        var root = new Node3D { Name = "Interior" };
        AddChild(root);
        void Box(Material m, Vector3 size, Vector3 at, float pitch = 0) =>
            root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size, Material = m }, Position = at, Rotation = new Vector3(pitch, 0, 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        var z0 = hips.Z + 0.62f;   // driver's side face of the dashboard
        // Foot of the windscreen, kept behind the glass at the dashboard's height (it slopes back from the cowl):
        // further forward the dashboard would stick out through the bonnet.
        var (cowl, glassSlope) = Type switch { "Sedan" => (0.85f, 1.875f), "Pickup4x4" => (1.0f, 1.16f), _ => (hips.Z + 1.06f, 1f) };
        var z1 = Mathf.Min(hips.Z + 1.06f, cowl - 0.13f * glassSlope - 0.02f);
        // Dashboard: a padded top under the windscreen and a face towards the cabin.
        Box(dashMat, new Vector3(inner, 0.1f, z1 - z0), new Vector3(0, belt + 0.05f, (z0 + z1) / 2));
        Box(trimMat, new Vector3(inner, 0.2f, 0.06f), new Vector3(0, belt - 0.02f, z0 - 0.02f), 0.25f);
        // Instrument binnacle in front of the driver with the dials, and the air vents.
        // The binnacle: a low hood over the two dials (dark faces, lit rings and needles).
        Box(dashMat, new Vector3(0.34f, 0.03f, 0.16f), new Vector3(hips.X, belt + 0.205f, z0 + 0.06f), -0.12f);
        Box(dashMat, new Vector3(0.34f, 0.12f, 0.03f), new Vector3(hips.X, belt + 0.14f, z0 + 0.13f));
        foreach (var dx in new[] { -0.08f, 0.08f })
        {
            var at = new Vector3(hips.X + dx, belt + 0.15f, z0 + 0.1f);
            var tilt = new Vector3(Mathf.Pi / 2 - 0.3f, 0, 0);
            root.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.055f, BottomRadius = 0.055f, Height = 0.006f, Material = gaugeMat }, Position = at, Rotation = tilt });
            root.AddChild(new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = 0.05f, OuterRadius = 0.056f, Rings = 24, RingSegments = 4, Material = ringMat }, Position = at + new Vector3(0, 0.001f, -0.004f), Rotation = tilt });
            root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.004f, 0.045f, 0.003f), Material = ringMat }, Position = at + new Vector3(0, 0.008f, -0.006f), Rotation = new Vector3(-0.3f, 0, dx < 0 ? 0.9f : -0.5f) });
        }
        // Centre stack: vents, a radio and the climate knobs; round vents at the dashboard's ends.
        Box(dashMat, new Vector3(0.24f, 0.26f, 0.08f), new Vector3(0, belt - 0.1f, z0 + 0.02f));
        foreach (var vx in new[] { -0.06f, 0.06f })
            Box(glassMat, new Vector3(0.09f, 0.04f, 0.01f), new Vector3(vx, belt + 0.0f, z0 - 0.025f));
        Box(glassMat, new Vector3(0.18f, 0.05f, 0.01f), new Vector3(0, belt - 0.07f, z0 - 0.025f));
        foreach (var kx in new[] { -0.07f, 0f, 0.07f })
            root.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.016f, BottomRadius = 0.018f, Height = 0.02f, Material = glassMat }, Position = new Vector3(kx, belt - 0.16f, z0 - 0.03f), Rotation = new Vector3(Mathf.Pi / 2, 0, 0) });
        foreach (var vx in new[] { inner / 2 - 0.1f, -inner / 2 + 0.1f })
        {
            root.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.045f, BottomRadius = 0.045f, Height = 0.03f, Material = dashMat }, Position = new Vector3(vx, belt + 0.0f, z0 - 0.01f), Rotation = new Vector3(Mathf.Pi / 2, 0, 0) });
            root.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.034f, BottomRadius = 0.034f, Height = 0.032f, Material = glassMat }, Position = new Vector3(vx, belt + 0.0f, z0 - 0.012f), Rotation = new Vector3(Mathf.Pi / 2, 0, 0) });
        }
        // Seen from the seat the solid body is hollow (its faces point outwards): close the cabin below the belt
        // with the lower dashboard, the footwell floor and the door cards.
        var floorY = hips.Y - 0.28f;
        var back = hips.Z - 1.1f;
        Box(dashMat, new Vector3(inner, belt - floorY, 0.05f), new Vector3(0, (belt + floorY) / 2, z0 + 0.09f));
        var carpet = new StandardMaterial3D { AlbedoColor = new Color(0.07f, 0.066f, 0.062f), Roughness = 1f };
        Box(carpet, new Vector3(inner, 0.03f, z0 + 0.1f - back), new Vector3(0, floorY, (z0 + 0.1f + back) / 2));
        foreach (var px in new[] { hips.X + 0.15f, hips.X + 0.02f, hips.X - 0.12f })   // clutch, brake and accelerator (+X is the left)
            Box(dashMat, new Vector3(0.07f, 0.1f, 0.02f), new Vector3(px, floorY + 0.12f, z0 + 0.0f), -0.5f);
        foreach (var sx in new[] { inner / 2, -inner / 2 })
            Box(trimMat, new Vector3(0.04f, belt - floorY, z0 + 0.1f - back), new Vector3(sx, (belt + floorY) / 2, (z0 + 0.1f + back) / 2));
        // Glovebox lid on the passenger side.
        Box(dashMat, new Vector3(0.38f, 0.14f, 0.02f), new Vector3(-hips.X, belt - 0.12f, z0 - 0.03f), 0.1f);
        // Door cards and the floor between the seats in dark trim instead of the paint of the solid body.
        Box(trimMat, new Vector3(inner, 0.015f, z0 - (hips.Z - 1.1f)), new Vector3(0, belt + 0.008f, (z0 + hips.Z - 1.1f) / 2));
        Box(dashMat, new Vector3(0.22f, 0.12f, 0.7f), new Vector3(0, belt + 0.06f, hips.Z + 0.2f));   // console
        // Seats: backrests behind the front pair.
        foreach (var sx in new[] { hips.X, -hips.X })
            Box(trimMat, new Vector3(0.5f, 0.62f, 0.12f), new Vector3(sx, belt + 0.22f, hips.Z - 0.3f), -0.2f);
        // Steering column and wheel, leaning back towards the driver.
        _wheelPivot = new Node3D { Name = "SteeringWheel", Position = new Vector3(hips.X, belt + 0.09f, hips.Z + 0.5f) };
        root.AddChild(_wheelPivot);
        // A leather rim, a padded hub and three spokes (left, right, down).
        _wheelPivot.AddChild(new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = 0.16f, OuterRadius = 0.19f, Rings = 40, RingSegments = 12, Material = leatherMat }, Rotation = new Vector3(Mathf.Pi / 2, 0, 0) });
        _wheelPivot.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.05f, BottomRadius = 0.06f, Height = 0.05f, Material = dashMat }, Rotation = new Vector3(Mathf.Pi / 2, 0, 0), Position = new Vector3(0, -0.01f, 0.005f) });
        foreach (var a in new[] { 0f, Mathf.Pi, -Mathf.Pi / 2 })
        {
            var dir = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0);
            _wheelPivot.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.11f, a < 0 ? 0.03f : 0.045f, 0.018f), Material = dashMat }, Position = dir * 0.115f + new Vector3(0, a < 0 ? 0 : -0.012f, 0), Rotation = new Vector3(0, 0, a) });
        }
        _wheelPivot.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.03f, BottomRadius = 0.04f, Height = 0.36f, Material = trimMat }, Rotation = new Vector3(Mathf.Pi / 2, 0, 0), Position = new Vector3(0, 0, -0.2f) });
        // Ignition barrel on the column shroud with the key in it (it turns when the starter cranks).
        var column = new Node3D { Name = "Column", Position = _wheelPivot.Position, Rotation = new Vector3(-0.45f, Mathf.Pi, 0) };
        root.AddChild(column);
        column.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.12f, 0.1f, 0.2f), Material = trimMat }, Position = new Vector3(0, -0.05f, -0.16f) });
        var chrome = new StandardMaterial3D { AlbedoColor = new Color(0.75f, 0.75f, 0.72f), Metallic = 0.9f, Roughness = 0.25f };
        column.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.022f, BottomRadius = 0.022f, Height = 0.03f, Material = chrome }, Position = new Vector3(0.07f, -0.05f, -0.14f), Rotation = new Vector3(0, 0, Mathf.Pi / 2) });
        _key = new Node3D { Position = new Vector3(0.09f, -0.05f, -0.14f) };
        column.AddChild(_key);
        _key.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.045f, 0.022f, 0.004f), Material = chrome }, Position = new Vector3(0.025f, 0, 0) });
        _key.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.017f, BottomRadius = 0.017f, Height = 0.008f, Material = dashMat }, Position = new Vector3(0.055f, 0, 0), Rotation = new Vector3(Mathf.Pi / 2, 0, 0) });
        // Rear-view mirror at the top of the windscreen.
        var mirrorAt = new Vector3(0, belt + 0.43f, z1 - 0.2f);
        Box(dashMat, new Vector3(0.2f, 0.06f, 0.025f), mirrorAt, -0.08f);
        Box(mirrorMat, new Vector3(0.185f, 0.048f, 0.004f), mirrorAt + new Vector3(0, 0, -0.014f), -0.08f);
        Box(dashMat, new Vector3(0.015f, 0.08f, 0.015f), mirrorAt + new Vector3(0, 0.06f, 0.02f));
    }

    /// <summary>Where the driver's hips sit (vehicle space): left-hand drive cars, astride the bikes.</summary>
    Vector3 RiderHips => Type switch
    {
        "Sedan" => new Vector3(0.37f, 0.5f, -0.2f),
        "Pickup4x4" => new Vector3(0.4f, 0.85f, 0.15f),
        "ArmoredCarrier" => new Vector3(0.5f, 1.32f, 0.85f),
        "Helicopter" => new Vector3(-0.4f, 0.95f, 0.75f),
        "Motorcycle" => new Vector3(0, 0.9f, -0.28f),
        "DirtBike" => new Vector3(0, 0.98f, -0.2f),
        _ => new Vector3(0.37f, 0.6f, 0),
    };

    /// <summary>The person at the controls, seen by everyone (the local driver too, from the chase camera).
    /// Null model removes it.</summary>
    public void SetRider(string? model, string look)
    {
        _rider?.QueueFree();
        _rider = null;
        if (model is null) return;
        var r = Humanoid.Create(HumanoidStyle.Survivor, model);
        r.Name = "Rider";
        r.SetOutfit(look);
        r.SetHeld("");
        r.Seated = true;
        r.SeatedBike = Spec.Kind == "bike";
        r.Rotation = new Vector3(0, Mathf.Pi, 0);   // the body faces -Z; the vehicle's front is +Z
        r.Position = RiderHips - Vector3.Up * 0.95f;
        (_lean ?? (Node3D)this).AddChild(r);
        _rider = r;
        // Put the hips exactly on the seat once the skeleton has posed.
        GetTree().CreateTimer(0.3).Timeout += () =>
        {
            if (!IsInstanceValid(r) || r.DebugBone("Hips") is not { } hips) return;
            var local = ((Node3D)r.GetParent()).GlobalTransform.AffineInverse() * hips;
            r.Position += RiderHips - local;
        };
    }

    public void SetNetState(Vector3 pos, Quaternion rot, Vector3 vel, bool snap = false)
    {
        _netPos = pos; _netRot = rot; _netVel = vel;
        if (snap || !IsInsideTree()) { Position = pos; Quaternion = rot; }
    }

    Node3D? _fire;
    public bool Burnt { get; private set; }

    /// <summary>Blown up: charred all over, a fire in the engine bay for two minutes, then smoke.</summary>
    public void SetBurnt()
    {
        if (Burnt) return;
        Burnt = true;
        Damage = 1;
        World.Explosion.Char(this);
        _fire?.QueueFree();
        _fire = World.Explosion.Burning(this, Spec.EngineAt with { Y = Mathf.Max(Spec.EngineAt.Y, 0.6f) }, 120f, Spec.Kind == "bike" ? 0.6f : 1.1f);
        _smoke.Emitting = true;
        _smoke.AmountRatio = 1;
        _smokeMat.Color = new Color(0.05f, 0.05f, 0.05f, 0.85f);
        foreach (var w in _wheels) w.Visible = Spec.Kind == "heli";
    }

    public void SetDamage(float d)
    {
        if (Burnt) return;
        // Past the dead engine (1) the engine bay catches fire; at the explosion the server sends VehicleBurnt.
        if (d >= Net.ServerGame.BurnAt && _fire is null) _fire = World.Explosion.Burning(this, Spec.EngineAt, 9999f, Spec.Kind == "bike" ? 0.35f : 0.55f);
        else if (d < Net.ServerGame.BurnAt && _fire is not null) { _fire.QueueFree(); _fire = null; }
        Damage = Mathf.Clamp(d, 0, 1);
        _smoke.Emitting = Damage >= 0.5f;
        var heavy = Mathf.Clamp((Damage - 0.5f) * 2, 0, 1);
        _smoke.AmountRatio = Mathf.Lerp(0.35f, 1f, heavy);
        _smokeMat.Color = new Color(0.62f, 0.62f, 0.62f, 0.45f).Lerp(new Color(0.06f, 0.06f, 0.06f, 0.8f), heavy);
    }

    /// <summary>The local player takes (or gives up) the controls: the body starts (or stops) simulating here.</summary>
    public void SetLocalDriver(bool local)
    {
        _local = local;
        Freeze = !local;
        if (local) { LinearVelocity = _netVel; _camYaw = 0; _prevVel = _netVel; }
        else { EngineForce = 0; Brake = 40; Steering = 0; }
        // You climb in with the engine off and the gearbox in neutral: the key (G) starts it.
        EngineRunning = false;
        Gear = 0; Rpm = 0; Clutch = 0; Crank = 0; _crankTime = 0;
        StopStarter();
        if (_rider is not null) { _rider.KeyReach = 0; _rider.HideHead = false; }
        Cockpit = false;
        ChaseCam.Current = local;
        CockpitCam.Current = false;
    }

    public bool LocalDriving => _local;

    bool IsOnFloorish()
    {
        foreach (var w in _wheels) if (w.IsInContact()) return true;
        return false;
    }

    /// <summary>Height of the lowest point over the ground (helicopter: may the pilot get out?).</summary>
    public float AboveGround()
    {
        var space = GetWorld3D().DirectSpaceState;
        var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(GlobalPosition + Vector3.Up, GlobalPosition + Vector3.Down * 60, WorldGen.LayerWorld, new Godot.Collections.Array<Rid> { GetRid() }));
        return hit.Count > 0 ? GlobalPosition.Y - ((Vector3)hit["position"]).Y : 60;
    }

    public override void _PhysicsProcess(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("Vehicle.P");
        var dt = (float)delta;
        if (!_local)
        {
            // Everyone else's vehicle: follow the reports, a little ahead by the velocity to hide the lag.
            var k = 1 - Mathf.Exp(-dt * 12);
            GlobalPosition = GlobalPosition.Lerp(_netPos + _netVel * 0.05f, k);
            Quaternion = Quaternion.Slerp(_netRot, k);
            return;
        }
        // A sudden change of velocity is a crash; the server turns it into engine damage.
        var dv = (LinearVelocity - _prevVel).Length();
        _prevVel = LinearVelocity;
        var now = Time.GetTicksMsec() / 1000.0;
        if (dv > 8f && now - _lastCrash > 0.6) { _lastCrash = now; Crashed?.Invoke(dv); }

        Ignition(dt);
        if (Spec.Kind == "heli") { Fly(dt); return; }
        Drive(dt);
        var up = GlobalBasis.Y;
        if (Spec.Kind == "bike")
        {
            // A bike balances itself: the roll rate is replaced by one that levels it (stable at any mass/inertia);
            // the lean is drawn, not simulated. Spinning about +Z raises the left side (+X), so the rate is -roll.
            var fwd = GlobalBasis.Z;
            var roll = GlobalBasis.X.Dot(Vector3.Up);
            var rate = AngularVelocity.Dot(fwd);
            AngularVelocity += fwd * (-roll * 8f - rate);
            // Wheelie / stoppie limit: pitch is damped too.
            var pitchRate = AngularVelocity.Dot(GlobalBasis.X);
            ApplyTorque(GlobalBasis.X * -pitchRate * Spec.Mass * 2f);
        }
        else
        {
            // Anti-roll bars: the body leans in a hard turn but the roll rate is damped, so it slides instead of tipping.
            var fwd = GlobalBasis.Z;
            var roll = GlobalBasis.X.Dot(Vector3.Up);
            var rate = AngularVelocity.Dot(fwd);
            if (Mathf.Abs(roll) > 0.12f || Mathf.Abs(rate) > 0.6f) AngularVelocity += fwd * ((-roll * 3f - rate) * Mathf.Min(1, dt * 12));
        }
        // Keep it upright-ish: a righting torque when it rolls past ~50°, so a bad landing does not end the drive.
        if (up.Y < 0.65f) ApplyTorque(up.Cross(Vector3.Up) * Spec.Mass * 6);
    }

    /// <summary>
    /// Helicopter flight: the rotor spools up with a pilot aboard; Space climbs, Ctrl/C descends, nothing holds the
    /// height. W/S tilt the nose down/up (the tilted lift drives it forward), A/D turn. A dead engine autorotates down.
    /// </summary>
    bool _airborne;
    void Fly(float dt)
    {
        _airborne = AboveGround() > 2.5f;
        var dead = Damage >= 1f;
        // Turbine on: the rotor spools up to flight speed. Off (or dead) in the air: it windmills (autorotation).
        var running = EngineRunning && !dead;
        _rotorSpeed = Mathf.MoveToward(_rotorSpeed, running ? 1f : _airborne ? 0.55f : 0f, dt / (running ? 6f : 9f));
        dead = !running;
        var spool = Mathf.Clamp((_rotorSpeed - 0.5f) * 2, 0, 1);
        var climb = Input.GetActionStrength("jump") - Input.GetActionStrength("crouch");
        var pitchIn = Input.GetActionStrength("move_forward") - Input.GetActionStrength("move_back");
        var yawIn = Input.GetActionStrength("move_left") - Input.GetActionStrength("move_right");
        var b = GlobalBasis;
        var up = b.Y;
        var g = 9.8f;
        // Lift along the rotor axis: enough to hover (compensating the tilt) plus the collective, minus vertical drift.
        var vy = LinearVelocity.Y;
        var want = dead ? -0.25f * g : climb * 5.5f * (Damage >= 0.5f ? 0.6f : 1f) - vy * 1.2f;
        var lift = Mass * (g + want) / Mathf.Max(up.Y, 0.5f) * spool;
        ApplyCentralForce(up * Mathf.Max(lift, 0));
        // Drag.
        var v = LinearVelocity;
        ApplyCentralForce(-new Vector3(v.X, 0, v.Z) * Mass * 0.075f * spool);
        // Attitude: tilt towards the commanded pitch, roll level (with a little bank in turns), yaw at the commanded rate.
        var fwd = b.Z;
        var pitch = Mathf.Asin(Mathf.Clamp(-fwd.Y, -1, 1));            // + = nose down
        var roll = Mathf.Asin(Mathf.Clamp(b.X.Y, -1, 1));
        var wantPitch = pitchIn * 0.32f * spool;
        var wantRoll = -yawIn * 0.12f * Mathf.Clamp(v.Length() / 20f, 0, 1);
        // Torque about +X noses down (raises pitch); about +Z lifts the left side (raises roll).
        var pitchRate = AngularVelocity.Dot(b.X);
        var rollRate = AngularVelocity.Dot(fwd);
        var torque = b.X * ((wantPitch - pitch) * 9f - pitchRate * 3f) + fwd * ((wantRoll - roll) * 9f - rollRate * 3f);
        var yawRate = AngularVelocity.Dot(Vector3.Up);
        torque += Vector3.Up * ((yawIn * 1.1f * spool - yawRate) * 4f);
        ApplyTorque(torque * Mass * 1.6f);
        EngineForce = 0;
        Brake = 0;
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("Vehicle.I");
        var dt = (float)delta;
        var vel = _local ? LinearVelocity : _netVel;
        var speed = vel.Dot(GlobalBasis.Z);
        // Engine and sound: on with a driver (or a rotor still turning).
        var running = _local ? EngineRunning : _driver != 0 && Damage < 1f;
        _engineOn = Mathf.MoveToward(_engineOn, running ? 1 : 0, dt * (running ? 3f : 1.5f));
        if (_rider is not null) { _rider.KeyReach = Crank; _rider.SeatSteer = _local ? _steer / 0.55f : 0; }
        // The wheel faces the driver (-Z), its column tilted back; it turns with the steering.
        if (_wheelPivot is not null)
        {
            _wheelPivot.Rotation = new Vector3(-0.45f, Mathf.Pi, (_local ? _steer : 0) / 0.55f * 1.25f);
            if (_rider is not null)
            {
                // Hands at a quarter to three on the rim (turning with it); the key right of the column.
                var t = _wheelPivot.GlobalTransform;
                _rider.GripLeft = t * new Vector3(-0.161f, 0.03f, 0.02f);
                _rider.GripRight = t * new Vector3(0.161f, 0.03f, 0.02f);
                _rider.KeyAt = t * new Vector3(0.13f, -0.05f, -0.15f);
                // The key turns to "start" while cranking and rests at "on" with the engine running.
                if (_key is not null) _key.Rotation = new Vector3(-(EngineRunning ? 0.7f : 0) - Mathf.Clamp((Crank - 0.6f) / 0.4f, 0, 1) * 0.6f, 0, 0);
            }
        }
        if (Spec.Kind == "heli")
        {
            if (!_local) _rotorSpeed = Mathf.MoveToward(_rotorSpeed, _driver != 0 ? 1 : 0, dt / 6f);
            _rotorAngle += _rotorSpeed * 40f * dt;
            _rotor!.Rotation = new Vector3(0, _rotorAngle, 0);
            _tailRotor!.Rotation = new Vector3(_rotorAngle * 5.3f, 0, 0);
            SetLoop(_engLow, _rotorSpeed > 0.02f, Mathf.Lerp(-30, 2, Mathf.Clamp(_rotorSpeed * 1.4f, 0, 1)), 0.55f + 0.45f * _rotorSpeed);
            SetLoop(_engHigh, false, -80, 1);
        }
        else
        {
            // Revs through five gears from the speed; throttle adds a little; idle when standing.
            var r = Mathf.Clamp(Mathf.Abs(speed) / Spec.TopSpeed, 0, 1);
            var gear = Mathf.Min(Mathf.FloorToInt(r * 5), 4);
            var within = r * 5 - gear;
            var rpm = Mathf.Abs(speed) < 0.5f ? 0.1f + 0.15f * _throttle : 0.25f + 0.6f * within + 0.15f * _throttle;
            if (_local) rpm = Mathf.Clamp((Rpm - Idle * 0.8f) / (Redline - Idle * 0.8f), 0, 1.05f);
            var on = _engineOn > 0.01f;
            var vol = Mathf.LinearToDb(Mathf.Max(_engineOn, 0.001f));
            SetLoop(_engLow, on, vol + Mathf.Lerp(-2, -16, rpm), Spec.Pitch * (0.75f + rpm * 0.6f));
            SetLoop(_engHigh, on, vol + Mathf.Lerp(-22, -2, rpm), Spec.Pitch * (0.7f + rpm * 0.55f));
            if (Spec.Kind == "bike")
            {
                // Lean into the turn (v²/r), the bars turn with the steering, the wheels roll.
                var turn = _local ? Steering : _steer;
                if (!_local) _steer = Mathf.Lerp(_steer, Mathf.Clamp(-AngularVelocityFromNet() * 0.15f, -0.4f, 0.4f), dt * 4);
                var leanWant = -Mathf.Atan(speed * speed * Mathf.Tan(turn) / (Spec.L.Axle * 2 * 9.8f));
                _leanAngle = Mathf.Lerp(_leanAngle, Mathf.Clamp(leanWant, -0.55f, 0.55f), 1 - Mathf.Exp(-dt * 5));
                _lean!.Rotation = new Vector3(0, 0, _leanAngle);
                _steerNode!.Basis = new Basis(Vector3.Right, -VehicleModels.BikeHead(Type).Rake) * new Basis(Vector3.Up, turn);
                _spin += speed / Spec.L.WheelRadius * dt;
                _frontWheel!.Rotation = new Vector3(_spin, 0, 0);
                _rearWheel!.Rotation = new Vector3(_spin, 0, 0);
            }
        }
        if (!_local) return;
        if (Cockpit) { CockpitView(dt); return; }
        // Chase camera: behind and above, following the heading with a lag; the mouse turns it around.
        var flatFwd = new Vector3(GlobalBasis.Z.X, 0, GlobalBasis.Z.Z).Normalized();
        var heading = Mathf.Atan2(flatFwd.X, flatFwd.Z) + _camYaw;
        var dist = Spec.Kind == "heli" ? 15f : Spec.Kind == "bike" ? 5.2f : Spec.Length * 1.25f + 3.2f;
        var dir = new Vector3(Mathf.Sin(heading), 0, Mathf.Cos(heading));
        var target = GlobalPosition + Vector3.Up * (Spec.Kind == "heli" ? 2.4f : Spec.Height + 0.6f);
        var want = target - dir * dist * Mathf.Cos(_camPitch) + Vector3.Up * -Mathf.Sin(_camPitch) * dist;
        // Do not let the camera sink into a wall or the ground.
        var space = GetWorld3D().DirectSpaceState;
        var q = PhysicsRayQueryParameters3D.Create(target, want, WorldGen.LayerWorld, new Godot.Collections.Array<Rid> { GetRid() });
        var hit = space.IntersectRay(q);
        if (hit.Count > 0) want = (Vector3)hit["position"] + (target - want).Normalized() * 0.3f;
        ChaseCam.GlobalPosition = ChaseCam.GlobalPosition.DistanceTo(want) > 30 ? want : ChaseCam.GlobalPosition.Lerp(want, 1 - Mathf.Exp(-dt * 8));
        ChaseCam.LookAt(target, Vector3.Up);
        _camYaw = Mathf.Lerp(_camYaw, 0, 1 - Mathf.Exp(-dt * 0.8f));
    }

    float _lastYaw;
    float AngularVelocityFromNet()
    {
        var yaw = GlobalRotation.Y;
        var d = Mathf.Wrap(yaw - _lastYaw, -Mathf.Pi, Mathf.Pi);
        _lastYaw = yaw;
        return d * 60;
    }

    static void SetLoop(AudioStreamPlayer3D p, bool on, float db, float pitch)
    {
        if (p.Stream is null) return;
        if (on && !p.Playing) p.Play();
        else if (!on && p.Playing) p.Stop();
        p.VolumeDb = db;
        p.PitchScale = Mathf.Clamp(pitch, 0.3f, 3f);
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!_local) return;
        if (e.IsActionPressed("toggle_view"))
        {
            SetCockpit(!Cockpit);
            GetViewport().SetInputAsHandled();
            return;
        }
        if (e is InputEventMouseMotion mm && Input.MouseMode == Input.MouseModeEnum.Captured)
        {
            if (Cockpit)
            {
                _lookYaw = Mathf.Clamp(_lookYaw - mm.Relative.X * 0.003f, -2.0f, 2.0f);
                _lookPitch = Mathf.Clamp(_lookPitch - mm.Relative.Y * 0.003f, -0.9f, 0.6f);
                return;
            }
            _camYaw -= mm.Relative.X * 0.004f;
            _camPitch = Mathf.Clamp(_camPitch - mm.Relative.Y * 0.003f, -0.8f, 0.15f);
        }
    }

    public float Kmh => LinearVelocity.Length() * 3.6f;

    // ------------------------------------------------------------------ drivetrain (driver's machine)
    //
    // Cars: key ignition (hold G: starter cranks, then it catches), manual five-speed box with a clutch pedal
    // (hold Shift), Q/E shift down/up through R-N-1..5 only with the clutch down, engine braking, stalls when the
    // revs fall too low in gear with the clutch up. W is the throttle, S the brake pedal, Space the handbrake.
    // Bikes: key too, automatic box. Helicopter: G switches the turbine on and off.

    public const float Idle = 850f, Redline = 6500f;
    static readonly float[] CarRatios = [3.45f, 2.05f, 1.42f, 1.08f, 0.86f];
    static readonly float[] BikeRatios = [2.7f, 1.95f, 1.55f, 1.3f, 1.13f, 1.0f];
    const float ReverseRatio = 3.3f;

    public bool EngineRunning { get; private set; }
    /// <summary>-1 reverse, 0 neutral, 1.. forward gears.</summary>
    public int Gear { get; private set; }
    public float Rpm { get; private set; }
    /// <summary>Clutch pedal: 0 up (engaged) .. 1 down.</summary>
    public float Clutch { get; private set; }
    /// <summary>The driver's hand on the key: 0 on the wheel .. 1 key turned.</summary>
    public float Crank { get; private set; }
    public bool Handbrake { get; private set; }
    public bool Manual => Spec.Kind == "car";
    public string GearLabel => Gear < 0 ? "R" : Gear == 0 ? "N" : Gear.ToString();
    /// <summary>Messages for the driver (stall, missed shift).</summary>
    public Action<string>? Hint;
    public bool Cockpit { get; private set; }
    /// <summary>Helicopter rotor speed 0..1.</summary>
    public float RotorSpeed => _rotorSpeed;

    float[] Ratios => Spec.Kind == "bike" ? BikeRatios : CarRatios;
    float Ratio(int g) => g < 0 ? ReverseRatio : g == 0 ? 0 : Ratios[Mathf.Min(g, Ratios.Length) - 1];
    /// <summary>Final drive chosen so top gear at the redline is the vehicle's top speed.</summary>
    float FinalDrive => Redline * Mathf.Tau / 60f * Spec.L.WheelRadius / (Spec.TopSpeed * Ratios[^1]);
    float RpmAt(float speed, int g) => Mathf.Abs(speed) / Spec.L.WheelRadius * 60f / Mathf.Tau * Ratio(g) * FinalDrive;
    float DragCoef => Type switch { "ArmoredCarrier" => 1.4f, "Pickup4x4" => 0.62f, "Motorcycle" or "DirtBike" => 0.3f, _ => 0.46f };

    float _crankTime, _stall, _lookYaw, _lookPitch;
    bool _ignPrev;
    AudioStreamPlayer3D? _starterP;

    void StartStarter()
    {
        StopStarter();
        if (Starter is not { } st) return;
        _starterP = new AudioStreamPlayer3D { Stream = st, VolumeDb = -2, PitchScale = Spec.Pitch, UnitSize = 6, MaxDistance = 60, Bus = Sfx.WorldBus, Position = Spec.EngineAt };
        AddChild(_starterP);
        _starterP.Finished += () => { if (IsInstanceValid(_starterP)) _starterP?.QueueFree(); _starterP = null; };
        _starterP.Play();
    }

    void StopStarter()
    {
        if (_starterP is not null && IsInstanceValid(_starterP)) _starterP.QueueFree();
        _starterP = null;
    }

    static void Click(Node3D at, string sound, float db) => Sfx.PlayAt(at, sound, at.GlobalPosition, db, 1f, 12);

    void Ignition(float dt)
    {
        var held = Input.IsActionPressed("ignition");
        var pressed = held && !_ignPrev;
        _ignPrev = held;
        if (Damage >= 1f && EngineRunning) { EngineRunning = false; Hint?.Invoke("O motor morreu."); }
        if (Dry && EngineRunning) { EngineRunning = false; Hint?.Invoke("O combustível acabou. Use um galão de combustível."); }
        if (Spec.Kind == "heli")
        {
            // The turbine has a switch, not a key.
            if (!pressed) return;
            if (!EngineRunning && Damage >= 1f) { Hint?.Invoke("A turbina não liga: está destruída. Use um kit de reparo."); return; }
            if (!EngineRunning && Dry) { Hint?.Invoke("A turbina não liga: tanque vazio."); return; }
            EngineRunning = !EngineRunning;
            Click(this, "ui_click", -6);
            Hint?.Invoke(EngineRunning ? "Turbina ligada: espere o rotor ganhar giro." : "Turbina desligada.");
            return;
        }
        if (EngineRunning)
        {
            Crank = Mathf.MoveToward(Crank, 0, dt * 3f);
            if (pressed) { EngineRunning = false; Hint?.Invoke("Motor desligado."); }
            return;
        }
        if (held)
        {
            if (Crank <= 0.001f) _crankTime = 0;
            Crank = Mathf.MoveToward(Crank, 1, dt * 3.2f);
            if (Crank < 1) return;
            if (_crankTime == 0) StartStarter();
            _crankTime += dt;
            if (Damage >= 1f || Dry)
            {
                if (_crankTime > 2.2f && _crankTime - dt <= 2.2f)
                    Hint?.Invoke(Dry ? "O motor não pega: tanque vazio. Use um galão de combustível." : "O motor não pega: está destruído. Use um kit de reparo.");
                return;
            }
            // A smoking engine takes longer to catch.
            if (_crankTime < (Spec.Kind == "bike" ? 0.55f : 0.85f) + Damage * 1.6f) return;
            StopStarter();
            if (Manual && Gear != 0 && Clutch < 0.5f)
            {
                // Started in gear with the clutch up: it lurches and dies.
                LinearVelocity += GlobalBasis.Z * (Gear > 0 ? 0.6f : -0.6f);
                Hint?.Invoke("Pise na embreagem (Shift) ou ponha em ponto morto para dar a partida.");
                _crankTime = -10;
                return;
            }
            EngineRunning = true;
            Rpm = Idle * 1.7f;
            if (!Manual) Gear = 1;
        }
        else
        {
            if (_starterP is not null) StopStarter();
            Crank = Mathf.MoveToward(Crank, 0, dt * 3f);
        }
    }

    void ShiftGear(int dir, float speed)
    {
        var target = Math.Clamp(Gear + dir, -1, Ratios.Length);
        if (target == Gear) return;
        if (Clutch < 0.6f)
        {
            Click(this, "gear_grind", -4);
            Hint?.Invoke("Pise na embreagem (Shift) para trocar de marcha.");
            return;
        }
        if (target < 0 && speed > 1.5f || target > 0 && Gear < 0 && speed < -1.5f)
        {
            Click(this, "gear_grind", -4);
            Hint?.Invoke("Pare o carro antes de engatar a ré.");
            return;
        }
        Gear = target;
        Click(this, "gear_shift", -10);
    }

    void Stall(string why)
    {
        EngineRunning = false;
        _stall = 0;
        Click(this, "gear_grind", -12);
        Hint?.Invoke(why);
    }

    void Drive(float dt)
    {
        var power = Damage >= 0.5f ? 0.65f : 1f;
        var throttleIn = Input.GetActionStrength("move_forward");
        var brakeIn = Input.GetActionStrength("move_back");
        Handbrake = Input.IsActionPressed("jump");
        var speed = LinearVelocity.Dot(GlobalBasis.Z);   // forward is +Z
        _throttle = Mathf.MoveToward(_throttle, EngineRunning ? throttleIn : 0, dt * 3);

        // Heavy steering: it winds on slowly, comes back a little faster, and tightens with speed.
        var maxSteer = Spec.Kind == "bike" ? 0.42f : 0.55f;
        var steerIn = Input.GetActionStrength("move_left") - Input.GetActionStrength("move_right");
        var steerWant = steerIn * Mathf.Lerp(maxSteer, 0.1f, Mathf.Clamp(Mathf.Abs(speed) / Spec.TopSpeed * 1.3f, 0, 1));
        var rate = Mathf.Abs(steerWant) < Mathf.Abs(_steer) ? 2.4f : 1.5f;
        _steer = Mathf.MoveToward(_steer, steerWant, dt * rate * (Type == "ArmoredCarrier" ? 0.7f : 1f));
        Steering = Spec.Kind == "bike" ? 0 : _steer;
        if (Spec.Kind == "bike" && IsOnFloorish())
        {
            // A bike's raycast wheels sit side by side and cannot steer it reliably: the yaw follows the steering
            // geometry instead (rate = v·tan(δ)/wheelbase), the wheels' side grip then carries the velocity round.
            var wantYaw = speed * Mathf.Tan(_steer) / Mathf.Max(Spec.L.FrontAxleZ - Spec.L.RearAxleZ, 0.8f);
            var yawNow = AngularVelocity.Dot(GlobalBasis.Y);
            AngularVelocity += GlobalBasis.Y * ((wantYaw - yawNow) * Mathf.Min(1, dt * 10));
        }

        // Clutch and gears.
        if (Manual)
        {
            var pedal = Input.IsActionPressed("sprint");
            Clutch = Mathf.MoveToward(Clutch, pedal ? 1 : 0, dt * (pedal ? 7f : 2.4f));   // let it out gently
            if (Input.IsActionJustPressed("gear_up")) ShiftGear(1, speed);
            if (Input.IsActionJustPressed("gear_down")) ShiftGear(-1, speed);
        }
        else
        {
            Clutch = 0;
            if (!EngineRunning) Gear = 0;
            else
            {
                if (Gear < 1) Gear = 1;
                if (RpmAt(speed, Gear) > Redline * 0.9f && Gear < Ratios.Length) Gear++;
                else if (Gear > 1 && RpmAt(speed, Gear - 1) < Redline * 0.62f) Gear--;
            }
        }

        // Engine revs: free when declutched or in neutral, tied to the wheels when the clutch bites; first, second
        // and reverse slip the clutch to pull away; a higher gear at walking pace stalls it.
        var engaged = EngineRunning && Gear != 0 ? 1 - Clutch : 0;
        var wheelRpm = RpmAt(speed, Gear);
        var free = Idle + throttleIn * (Redline - Idle) * 0.92f;
        var canSlip = Gear is 1 or -1 || Gear == 2 && throttleIn > 0.35f;
        var slipping = canSlip && wheelRpm < Idle + 1500 * throttleIn;
        if (!EngineRunning) Rpm = Mathf.MoveToward(Rpm, 0, dt * 2600);
        else
        {
            var coupled = slipping ? Mathf.Max(wheelRpm, Idle + 1500 * throttleIn) : wheelRpm;
            var want = Mathf.Lerp(free, coupled, engaged);
            Rpm = Mathf.MoveToward(Rpm, Mathf.Clamp(want, 0, Redline * 1.03f), dt * (engaged > 0.5f ? 16000 : 7000));
            // A bike's centrifugal clutch opens by itself at idle: only the manual box can stall.
            var lugging = Manual && engaged > 0.85f && wheelRpm < 520 && !(slipping && throttleIn > 0.08f);
            _stall = lugging ? _stall + dt : 0;
            if (_stall > (Gear is 1 or -1 ? 0.6f : 0.3f))
                Stall(Gear is 1 or -1 ? "O motor morreu: pise na embreagem (Shift) ao parar." : "O motor morreu: marcha alta demais para essa velocidade.");
        }

        // Drive force from the torque curve through the gearbox.
        var force = 0f;
        if (EngineRunning && Gear != 0)
        {
            var rpmN = Mathf.Clamp((Rpm - 1000f) / (Redline - 1000f), 0, 1);
            var curve = 0.7f + 0.3f * Mathf.Sin(rpmN * Mathf.Pi * 0.95f + 0.2f);
            var limiter = Rpm >= Redline ? 0.05f : 1f;
            var scale = Spec.Kind == "bike" ? Ratio(Gear) / Ratios[0] * 0.55f : Ratio(Gear) / 2.8f;
            force = throttleIn * Spec.Engine * curve * scale * power * engaged * limiter * (Gear < 0 ? -1 : 1);
        }
        // Bikes have no reverse: walk it back at a crawl with S when stopped.
        if (!Manual && speed < 0.4f && brakeIn > 0 && throttleIn == 0)
        {
            force = -brakeIn * Spec.Engine * 0.22f * Mathf.Clamp(1 + speed / 1.8f, 0, 1);
            brakeIn = 0;
        }
        EngineForce = force;

        // Brakes: the pedal, engine braking off the throttle, rolling resistance; the handbrake locks the rear.
        var brake = brakeIn * Spec.Mass / 26f + Spec.Mass / 9000f;
        if (EngineRunning && Gear != 0 && throttleIn < 0.05f)
            brake += engaged * Spec.Mass / 1400f * Mathf.Clamp(Ratio(Gear) / 2.8f, 0.3f, 1.3f) * Mathf.Clamp(Rpm / Redline, 0, 1);
        Brake = brake;
        foreach (var w in _wheels)
        {
            var rear = w.Position.Z < 0;
            w.Brake = brake + (rear && Handbrake ? Spec.Mass / 12f : 0);
            w.WheelFrictionSlip = (Spec.Kind == "bike" ? 3.6f : 3.0f) * (rear && Handbrake ? 0.55f : 1f);
        }

        // Air drag (quadratic): what limits the top speed in each gear along with the redline.
        var v = LinearVelocity;
        var sp = v.Length();
        if (sp > 0.5f) ApplyCentralForce(-v * sp * DragCoef);
    }

    void SetCockpit(bool on)
    {
        Cockpit = on && Spec.Kind != "heli" || on && Spec.Kind == "heli";
        _lookYaw = 0; _lookPitch = -0.05f;
        CockpitCam.Current = Cockpit;
        ChaseCam.Current = !Cockpit;
        if (_rider is not null) _rider.HideHead = Cockpit;
    }

    /// <summary>The driver's eyes: from the rider's head bone (or the seat), looking ahead with the mouse.</summary>
    void CockpitView(float dt)
    {
        // Eyes about 0.68 m above the hips of a seated adult, a hand's width ahead of the head's centre.
        var eye = ToGlobal(RiderHips + new Vector3(0, Spec.Kind == "bike" ? 0.62f : 0.75f, -0.06f));
        var b = GlobalBasis.Orthonormalized() * new Basis(Vector3.Up, Mathf.Pi + _lookYaw) * new Basis(Vector3.Right, _lookPitch);
        CockpitCam.GlobalTransform = new Transform3D(b, eye);
    }

    /// <summary>Test hooks: start the engine and put it in first (or drive for a bike) without the key and clutch.</summary>
    public void DebugStartEngine(bool first = true)
    {
        EngineRunning = true;
        Rpm = Idle;
        if (Spec.Kind == "heli") return;
        Gear = first ? 1 : 0;
    }
    public void DebugShift(int gear) => Gear = Math.Clamp(gear, -1, Ratios.Length);
    public void DebugSetCockpit(bool on) => SetCockpit(on);


    /// <summary>Test hook: the engine sound is playing.</summary>
    public bool DebugEngineSound => _engLow.Playing;
    public bool DebugSmoking => _smoke.Emitting;
}
