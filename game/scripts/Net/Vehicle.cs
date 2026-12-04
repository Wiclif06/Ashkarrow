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

    /// <summary>Raised on the driver's machine when the vehicle stops or swerves hard (change of speed in m/s).</summary>
    public Action<float>? Crashed;

    public int Driver
    {
        get => _driver;
        set
        {
            if (value != 0 && _driver == 0 && Spec.Kind != "heli" && IsInsideTree() && Starter is { } st)
            {
                var p = new AudioStreamPlayer3D { Stream = st, VolumeDb = -2, PitchScale = Spec.Pitch, UnitSize = 6, MaxDistance = 60, Bus = Sfx.WorldBus, Position = Spec.EngineAt };
                AddChild(p);
                p.Finished += p.QueueFree;
                p.Play();
            }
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
        v.Seat = new Node3D { Name = "Seat", Position = seat };
        v.AddChild(v.Seat);
        v.ChaseCam = new Camera3D { Fov = 72, Far = 4000, Current = false };
        v.AddChild(v.ChaseCam);
        v.ChaseCam.TopLevel = true;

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

    public void SetDamage(float d)
    {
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
        ChaseCam.Current = local;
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

        if (Spec.Kind == "heli") { Fly(dt); return; }
        var dead = Damage >= 1f;
        var power = dead ? 0f : Damage >= 0.5f ? 0.65f : 1f;
        var throttle = Input.GetActionStrength("move_forward") - Input.GetActionStrength("move_back");
        _throttle = Mathf.MoveToward(_throttle, Mathf.Abs(throttle), dt * 3);
        var speed = LinearVelocity.Dot(GlobalBasis.Z);   // forward is +Z
        var maxSteer = Spec.Kind == "bike" ? 0.42f : 0.55f;
        var steerWant = (Input.GetActionStrength("move_left") - Input.GetActionStrength("move_right")) * Mathf.Lerp(maxSteer, 0.12f, Mathf.Clamp(Mathf.Abs(speed) / Spec.TopSpeed, 0, 1));
        _steer = Mathf.MoveToward(_steer, steerWant, dt * 2.2f);
        Steering = Spec.Kind == "bike" ? 0 : _steer;
        if (Spec.Kind == "bike" && IsOnFloorish())
        {
            // A bike's raycast wheels sit side by side and cannot steer it reliably: the yaw follows the steering
            // geometry instead (rate = v·tan(δ)/wheelbase), the wheels' side grip then carries the velocity round.
            var wantYaw = speed * Mathf.Tan(_steer) / Mathf.Max(Spec.L.FrontAxleZ - Spec.L.RearAxleZ, 0.8f);
            var yawNow = AngularVelocity.Dot(GlobalBasis.Y);
            AngularVelocity += GlobalBasis.Y * ((wantYaw - yawNow) * Mathf.Min(1, dt * 10));
        }
        // Throttle against the direction of travel brakes first, then reverses.
        if (throttle > 0 && speed < -0.5f || throttle < 0 && speed > 0.5f) { EngineForce = 0; Brake = Spec.Mass / 30f; }
        else
        {
            Brake = Input.IsActionPressed("jump") ? Spec.Mass / 18f : Spec.Mass / 9000f;
            var top = throttle < 0 ? 9f : Spec.TopSpeed;
            var fade = Mathf.Clamp(1 - Mathf.Abs(speed) / top, 0, 1);
            EngineForce = throttle * Spec.Engine * fade * power;
        }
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
    void Fly(float dt)
    {
        var dead = Damage >= 1f;
        _rotorSpeed = Mathf.MoveToward(_rotorSpeed, dead ? 0.55f : 1f, dt / 6f);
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
        var dt = (float)delta;
        var vel = _local ? LinearVelocity : _netVel;
        var speed = vel.Dot(GlobalBasis.Z);
        // Engine and sound: on with a driver (or a rotor still turning).
        _engineOn = Mathf.MoveToward(_engineOn, _driver != 0 && Damage < 1f ? 1 : 0, dt * 1.5f);
        if (Spec.Kind == "heli")
        {
            if (!_local) _rotorSpeed = Mathf.MoveToward(_rotorSpeed, _driver != 0 ? 1 : 0, dt / 6f);
            else if (_driver == 0) _rotorSpeed = Mathf.MoveToward(_rotorSpeed, 0, dt / 8f);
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
        if (e is InputEventMouseMotion mm && Input.MouseMode == Input.MouseModeEnum.Captured)
        {
            _camYaw -= mm.Relative.X * 0.004f;
            _camPitch = Mathf.Clamp(_camPitch - mm.Relative.Y * 0.003f, -0.8f, 0.15f);
        }
    }

    public float Kmh => LinearVelocity.Length() * 3.6f;

    /// <summary>Test hook: the engine sound is playing.</summary>
    public bool DebugEngineSound => _engLow.Playing;
    public bool DebugSmoking => _smoke.Emitting;
}
