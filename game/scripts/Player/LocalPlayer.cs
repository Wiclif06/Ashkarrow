using System.Linq;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.Player;

/// <summary>
/// The player you control. Movement is simulated locally for responsiveness and validated by the server
/// (speed/teleport checks); everything with consequences (damage, items, loot) is decided by the server.
/// </summary>
public partial class LocalPlayer : CharacterBody3D
{
    public const uint Layer = 2;
    const float Gravity = 15.5f, JumpVelocity = 4.4f, WalkSpeed = 3.3f, SprintSpeed = 6.4f, CrouchSpeed = 1.7f, ProneSpeed = 0.75f, FracturedSpeed = 1.8f;
    const float EyeHeight = 1.6f, CrouchEye = 1.05f, ProneEye = 0.38f;
    /// <summary>Holding the crouch key this long lies down instead of crouching.</summary>
    const float ProneHold = 0.35f;

    public enum Stance { Stand, Crouch, Prone }

    public Camera3D Camera { get; private set; } = null!;
    Node3D _head = null!;
    SpringArm3D _arm = null!;
    Humanoid _body = null!;
    public Node3D BodyNode => _body;
    string _pendingOutfit = "";

    /// <summary>Worn clothing on the third-person body.</summary>
    public void SetOutfit(string look) { _pendingOutfit = look; _body?.SetOutfit(look); _arms?.SetOutfit(look); }
    public string Model { get; set; } = Survivors.Default;
    Node3D _viewModel = null!;
    OmniLight3D _muzzle = null!;
    float _pitch, _recoil, _sendTimer, _muzzleT, _shake;
    Vector3 _lastStepPos;

    public bool ThirdPerson { get; private set; }
    public string Perspective { get; set; } = "FirstAndThird";
    public bool InputEnabled { get; set; } = true;
    bool _noclip;
    /// <summary>Admin fly mode: no gravity or collision; WASD along the view, Space up, Ctrl down, Shift faster.</summary>
    public bool Noclip
    {
        get => _noclip;
        set
        {
            if (_noclip == value) return;
            _noclip = value;
            CollisionMask = value ? 0u : 1u | Ashkarrow.World.WorldGen.LayerBodyOnly;
            Velocity = Vector3.Zero;
            if (value) SetPose(Stance.Stand);
            // Flying: a free camera — no body, arms or gun in view (nor their shadow).
            ApplyView();
        }
    }
    public bool Sprinting { get; private set; }
    public Stance Pose { get; private set; }
    public bool Crouching => Pose == Stance.Crouch;
    public bool Prone => Pose == Stance.Prone;
    float _crouchHeld = -1;
    bool _holdUsed;
    CollisionShape3D _shape = null!;
    CapsuleShape3D _capsule = null!;
    public float Stamina { get; set; } = 100;
    public bool LegFracture { get; set; }
    /// <summary>Badly wounded (health under 25): the body limps too.</summary>
    public bool LowHealth { get; set; }
    /// <summary>Dead: the server's corpse is the body on the ground, so the player's own model and arms are hidden.</summary>
    public bool Alive
    {
        get => _alive;
        set { if (_alive == value) return; _alive = value; if (_body is not null) ApplyView(); }
    }
    bool _alive = true;
    public float MouseSensitivity { get; set; } = 0.0024f;
    public System.Action<Vector3, float, float, int>? SendMove;

    public Vector3 Eye => GlobalPosition + Vector3.Up * EyeHeight;
    public float Yaw => Rotation.Y;
    public float Pitch => _pitch;

    public override void _Ready()
    {
        CollisionLayer = Layer;
        CollisionMask = 1 | Ashkarrow.World.WorldGen.LayerBodyOnly;
        FloorMaxAngle = Mathf.DegToRad(50);
        FloorSnapLength = 0.4f;
        _capsule = new CapsuleShape3D { Radius = 0.33f, Height = 1.8f };
        _shape = new CollisionShape3D { Shape = _capsule, Position = new Vector3(0, 0.9f, 0) };
        AddChild(_shape);

        _head = new Node3D { Position = new Vector3(0, EyeHeight, 0) };
        AddChild(_head);
        _arm = new SpringArm3D { SpringLength = 0, CollisionMask = 1, Margin = 0.2f, Shape = new SphereShape3D { Radius = 0.2f } };
        _head.AddChild(_arm);
        Camera = new Camera3D { Fov = 75, Near = 0.05f, Far = 1800, Current = true };
        _arm.AddChild(Camera);

        _body = Humanoid.Create(HumanoidStyle.Survivor, Model);
        _body.Visible = false;
        AddChild(_body);
        _body.SetOutfit(_pendingOutfit);

        // First-person weapon (photo-scanned Poly Haven models; box fallback if the art is missing).
        _viewModel = new Node3D { Position = ViewBase };
        _viewMesh = new MeshInstance3D();
        _viewModel.AddChild(_viewMesh);
        Camera.AddChild(_viewModel);
        BuildArms();
        _muzzle = new OmniLight3D { LightColor = new Color(1f, 0.7f, 0.35f), LightEnergy = 0, OmniRange = 6, Position = new Vector3(0.18f, -0.12f, -0.75f) };
        Camera.AddChild(_muzzle);
        _lastStepPos = GlobalPosition;
    }

    static readonly Vector3 ViewBase = new(0.17f, -0.17f, -0.36f);
    Vector3 _hip = ViewBase, _adsPos = ViewBase;
    float _ads;   // 0 = hip, 1 = aiming down the sights
    MeshInstance3D _viewMesh = null!;

    /// <summary>How far the weapon is raised to the eye (0 = hip, 1 = fully aimed).</summary>
    public float AdsAmount => _ads;

    bool _scopeView;
    /// <summary>Looking through a magnified scope: the scope picture replaces the gun and arms on screen.</summary>
    public bool ScopeView
    {
        get => _scopeView;
        set
        {
            if (value == _scopeView) return;
            _scopeView = value;
            _viewMesh.Visible = !value;
            if (_arms is not null) _arms.Visible = !value && !ThirdPerson && _seat is null && !_noclip;
        }
    }

    /// <summary>Right mouse button held with a firearm (set by the client every frame).</summary>
    public bool Aiming
    {
        get => _aiming;
        set
        {
            if (value == _aiming) return;
            _aiming = value;
            // Aiming always looks down the sights in first person; letting go goes back to the shoulder camera.
            if (value && ThirdPerson && Perspective != "ThirdPersonOnly" && Seat is null) { _aimFromThird = true; ThirdPerson = false; ApplyView(); }
            else if (!value && _aimFromThird) { _aimFromThird = false; if (Perspective != "FirstPersonOnly") ThirdPerson = true; ApplyView(); }
        }
    }
    bool _aiming, _aimFromThird;
    /// <summary>True while the view is first person only because the player is aiming from third person.</summary>
    public bool AimingFromThird => _aimFromThird;
    bool _canAds;
    string _weaponId = "";
    public string DebugWeaponId => _weaponId;
    bool _melee;
    float _swing;

    /// <summary>Shows the held weapon: pistol model for firearms, knife model for blades, nothing for fists.</summary>
    public void SetWeapon(string weaponId, bool melee)
    {
        _melee = melee;
        if (weaponId == _weaponId) return;
        _weaponId = weaponId;
        var look = WeaponModels.For(weaponId);
        _viewMesh.Mesh = look?.Mesh;
        if (look is not null)
        {
            _viewMesh.RotationDegrees = look.FirstPersonRotation;
            _viewMesh.Scale = Vector3.One * look.FirstPersonScale;
            _hip = look.ViewOffset;
            _adsPos = look.AdsOffset;
            _canAds = !melee;
            _draw = 1f;   // raise the weapon into view
            _cycleT = 0; _inspectT = 0; _idleT = 0; _kickPos = _kickVel = Vector3.Zero;
            Sfx.Play2D(this, "click", -10, 0.8f);
        }
        _viewModel.Visible = !ThirdPerson && !_noclip && _viewMesh.Mesh is not null;
        if (look is null) _canAds = false;
        _body.SetHeld(weaponId);
        // Accessories: the angled grip brings the sights up faster; flashlight and laser on the side rail.
        _adsSpeed = WeaponModels.Has(weaponId, "agrip") ? 8.5f : 6f;
        _hasLaser = WeaponModels.Has(weaponId, "laser");
        var hasTorch = WeaponModels.Has(weaponId, "light");
        if (hasTorch && _torch is null)
        {
            _torch = new SpotLight3D { SpotRange = 48, SpotAngle = 20, SpotAngleAttenuation = 1.6f, LightEnergy = 7f, LightColor = new Color(1f, 0.96f, 0.88f), ShadowEnabled = true, Position = new Vector3(0.12f, -0.12f, -0.3f), Visible = false };
            Camera.AddChild(_torch);
        }
        else if (!hasTorch && _torch is not null) { _torch.QueueFree(); _torch = null; }
        if (_torch is not null) _torch.Visible = TorchOn;
    }

    float _adsSpeed = 6f;
    bool _hasLaser;
    SpotLight3D? _torch;
    MeshInstance3D? _laserDot;
    /// <summary>Tactical flashlight switched on (L).</summary>
    public bool TorchOn { get; private set; }
    public bool HasTorch => _torch is not null;
    public bool LaserVisible => _laserDot is { Visible: true };

    public void ToggleTorch()
    {
        if (_torch is null) return;
        TorchOn = !TorchOn;
        _torch.Visible = TorchOn;
        Sfx.Play2D(this, "click", -6, 1.6f);
    }

    /// <summary>The laser's red dot on whatever the gun points at (hip fire; at the sights the eye takes over).</summary>
    void RailFx()
    {
        if (!_hasLaser || !Alive || _melee) { if (_laserDot is not null) _laserDot.Visible = false; return; }
        if (_laserDot is null)
        {
            _laserDot = new MeshInstance3D
            {
                TopLevel = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Mesh = new SphereMesh { Radius = 0.02f, Height = 0.04f, RadialSegments = 8, Rings = 4 },
                MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(1f, 0.05f, 0.03f), EmissionEnabled = true, Emission = new Color(1, 0.1f, 0.05f), EmissionEnergyMultiplier = 6 },
            };
            AddChild(_laserDot);
        }
        var p = AimPoint(120);
        var far = p.DistanceTo(Camera.GlobalPosition);
        _laserDot.Visible = far < 119;
        _laserDot.GlobalPosition = p + (Camera.GlobalPosition - p).Normalized() * 0.02f;
        _laserDot.Scale = Vector3.One * Mathf.Clamp(far / 8f, 0.6f, 5f);
    }

    float _draw;

    /// <summary>
    /// First-person knife / machete strike over the swing (0 → 1): pull back and up to the right shoulder with the
    /// blade cocked, a fast diagonal cut down and across to the lower left, then recover to the ready position.
    /// </summary>
    static (Vector3 Pos, Vector3 Rot) SlashPose(float ph)
    {
        Vector3 wPos = new(0.07f, 0.1f, 0.08f), wRot = new(0.55f, -0.35f, -0.5f);     // wind-up
        Vector3 ePos = new(-0.3f, -0.16f, -0.22f), eRot = new(-0.9f, 0.95f, 1.25f);   // end of the cut
        if (ph < 0.3f) { var k = Mathf.SmoothStep(0, 1, ph / 0.3f); return (wPos * k, wRot * k); }
        if (ph < 0.5f) { var k = (ph - 0.3f) / 0.2f; k = k * k * (3 - 2 * k); return (wPos.Lerp(ePos, k), wRot.Lerp(eRot, k)); }
        var r = Mathf.SmoothStep(0, 1, (ph - 0.5f) / 0.5f);
        return (ePos.Lerp(Vector3.Zero, r), eRot.Lerp(Vector3.Zero, r));
    }

    /// <summary>Test hook: tilt the camera down (radians).</summary>
    public void LookDown(float amount) => _pitch = -amount;

    /// <summary>Melee swing animation (diagonal slash).</summary>
    public void Swing()
    {
        _swing = 1f;
        _body.TriggerSlash();
    }

    // ------------------------------------------------------------------ eating / drinking

    string _consumeDef = "";
    float _consumeT, _consumeDur;
    Node3D? _consumeProp;
    int _c4Tick;
    public bool Consuming => _consumeDur > 0;

    /// <summary>Plays the use animation: the item comes up in the right hand, to the mouth (or to the arm for
    /// treatments), with bites / sips, then goes away. The weapon is lowered meanwhile.</summary>
    public void StartConsume(string def, float seconds)
    {
        _consumeProp?.QueueFree();
        _consumeDef = def;
        _consumeT = 0;
        _consumeDur = seconds;
        _consumeProp = Props.Item(def) ?? new Node3D();
        foreach (var n in _consumeProp.FindChildren("*", "MeshInstance3D", true, false))
            if (n is MeshInstance3D m) { m.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off; m.Layers = 1; }
        Camera.AddChild(_consumeProp);
        _consumeProp.Visible = !ThirdPerson;
        _body.ShowConsumeProp(def);
    }

    void UpdateConsume(float dt)
    {
        if (_consumeDur <= 0) { _body.Consume = Mathf.MoveToward(_body.Consume, 0, dt * 4); return; }
        _consumeT += dt;
        var p = Mathf.Clamp(_consumeT / _consumeDur, 0, 1);
        // Raise (first 18%), hold at the mouth with bites / sips, lower (last 15%).
        var up = p < 0.18f ? Mathf.SmoothStep(0, 1, p / 0.18f) : p > 0.85f ? Mathf.SmoothStep(1, 0, (p - 0.85f) / 0.15f) : 1f;
        _body.Consume = up;
        if (_consumeProp is not null)
        {
            if (_consumeDef == "exp_c4")
            {
                // Planting: the charge goes out at arm's length onto the wall, is pressed on, taped and armed
                // (small presses on the keypad), then the hand comes back empty.
                var reach = new Vector3(0.03f, -0.2f, -0.62f);
                var press = up >= 1 ? Mathf.Abs(Mathf.Sin(_consumeT * 6f)) * 0.025f : 0;
                var at = new Vector3(0.16f, -0.42f, -0.32f).Lerp(reach, up) + new Vector3(0, 0, press);
                _consumeProp.Transform = new Transform3D(new Basis(Vector3.Right, 1.45f), at);
                _consumeProp.Visible = !ThirdPerson && p < 0.86f;
                var tick = (int)(_consumeT * 2);
                if (up >= 1 && tick != _c4Tick) { _c4Tick = tick; Sfx.Play2D(this, "click", -10, 1.8f + (tick % 3) * 0.2f); }
                goto done;
            }
            var drink = _consumeDef.StartsWith("drink_");
            var med = _consumeDef.StartsWith("med_");
            var low = new Vector3(0.16f, -0.42f, -0.32f);
            var mouth = med ? new Vector3(0.02f, -0.24f, -0.3f) : drink ? new Vector3(0.035f, -0.17f, -0.2f) : new Vector3(0.015f, -0.12f, -0.22f);
            var beat = up >= 1 ? Mathf.Sin(_consumeT * (drink ? 5f : 9f)) : 0;
            var pos = low.Lerp(mouth, up) + new Vector3(0, beat * (drink ? 0.004f : 0.012f), beat * (drink ? 0 : 0.012f));
            Basis basis;
            // Neck down to the mouth, the base rising up and away as it is drunk (the bottle lies along Z, neck at -Z).
            if (drink) basis = new Basis(Vector3.Up, Mathf.Pi) * new Basis(Vector3.Right, -0.4f - 0.75f * up - 0.08f * beat);
            else if (med) basis = new Basis(Vector3.Up, 0.4f + _consumeT * 1.5f * up) * new Basis(Vector3.Right, 0.5f);       // turning while it is applied
            else basis = new Basis(Vector3.Right, 0.9f) * new Basis(Vector3.Up, 0.3f);                                          // face the camera
            _consumeProp.Transform = new Transform3D(basis, pos);
            _consumeProp.Visible = !ThirdPerson;
        }
        done:
        if (p >= 1)
        {
            _consumeDur = 0;
            _consumeProp?.QueueFree();
            _consumeProp = null;
            _body.ShowConsumeProp(null);
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!InputEnabled || !Alive) return;
        if (e is InputEventMouseMotion mm && Input.MouseMode == Input.MouseModeEnum.Captured)
        {
            var sens = MouseSensitivity * Camera.Fov / 75f;   // slower while zoomed in
            RotateY(-mm.Relative.X * sens);
            _pitch = Mathf.Clamp(_pitch - mm.Relative.Y * sens, -1.45f, 1.45f);
        }
        if (e.IsActionPressed("toggle_view") && Seat is null) ToggleView();
    }

    public void ToggleView()
    {
        if (_aimFromThird) { _aimFromThird = false; return; }   // toggling while aiming keeps first person after release
        if (Perspective == "FirstPersonOnly") ThirdPerson = false;
        else if (Perspective == "ThirdPersonOnly") ThirdPerson = true;
        else ThirdPerson = !ThirdPerson;
        ApplyView();
    }

    /// <summary>
    /// The over-the-shoulder offset, pulled in when a wall is closer than that: otherwise, standing with a shoulder
    /// against a wall, the camera's arm started on the far side of it and the view showed the room behind.
    /// </summary>
    Vector3 ShoulderOffset(Vector3 want)
    {
        var from = _head.GlobalPosition;
        var to = _head.ToGlobal(want);
        var len = from.DistanceTo(to);
        if (len < 0.01f) return want;
        const float clearance = 0.3f;
        var q = PhysicsRayQueryParameters3D.Create(from, to + (to - from) / len * clearance, 1, [GetRid()]);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(q);
        if (hit.Count == 0) return want;
        var free = from.DistanceTo((Vector3)hit["position"]) - clearance;
        return want * Mathf.Clamp(free / len, 0, 1);
    }

    public void ApplyView()
    {
        if (Perspective == "FirstPersonOnly") ThirdPerson = false;
        if (Perspective == "ThirdPersonOnly") ThirdPerson = true;
        _arm.SpringLength = ThirdPerson ? 2.6f : 0f;
        _arm.Position = ThirdPerson ? new Vector3(0.55f, 0.2f, 0) : Vector3.Zero;
        var shown = _alive && !_noclip;
        _body.Visible = ThirdPerson && shown;
        // Swimming: both arms are busy in the water, the gun is not held up.
        _viewModel.Visible = !ThirdPerson && shown && !Swimming && _viewMesh.Mesh is not null;
        if (_arms is not null) _arms.Visible = !ThirdPerson && shown && !Swimming;
    }

    /// <summary>
    /// Firing recoil: a sharp camera punch that springs back, part of it left on the aim (the muzzle climbs and the
    /// player has to pull it down on long bursts), a random sideways twitch, and the gun kicking back into the hands.
    /// Aiming down the sights and going prone tame it.
    /// </summary>
    public void Kick(float recoil)
    {
        var steady = (1 - 0.35f * Mathf.SmoothStep(0, 1, _ads)) * (Prone ? 0.55f : Crouching ? 0.8f : 1f);
        _recoil += recoil * 0.022f * steady;
        _pitch = Mathf.Clamp(_pitch + recoil * 0.0075f * steady, -1.45f, 1.45f);
        RotateY((float)GD.RandRange(-1, 1) * recoil * 0.0045f * steady);
        _gunKick = Mathf.Min(1.4f, _gunKick + 0.6f + recoil * 0.12f);
        _muzzleT = 0.05f;
        if (_weaponId == "" || _melee) return;
        // The gun jumps on a spring: back into the shoulder, muzzle up, a twist to a random side, then settles.
        var punch = Mathf.Min(recoil, 6f) * steady;
        _kickVel += new Vector3((float)GD.RandRange(-0.35, 0.6) * punch, 1.5f * punch, (float)GD.RandRange(-1.0, 1.0) * punch);
        _body.TriggerRecoil();
        _inspectT = 0; _idleT = 0;
        var b = WeaponModels.Base(_weaponId);
        _cycle = CycleOf(b);
        if (_cycle != Cycle.None)
        {
            _cycleT = 1;
            _cycleDur = Mathf.Clamp((ItemRules.Weapons.TryGetValue(b, out var w) ? w.SecondsPerShot : 1f) * 0.82f, 0.45f, 1.1f);
            _cycleShell = true;
        }
        else if (b is not ("pistol_magnum" or "pistol_nagant" or "shotgun_double")) EjectShell(b);
    }

    // ------------------------------------------------------------------ working the action, brass, springs

    enum Cycle { None, Bolt, Pump, Lever }
    static Cycle CycleOf(string b) => b switch
    {
        "rifle_mosin" or "rifle_mosin_pu" or "rifle_enfield" or "sniper_harrow" or "sniper_longwatch" or "sniper_chassis" => Cycle.Bolt,
        "shotgun_brakk" or "shotgun_tactical" => Cycle.Pump,
        "rifle_lever" => Cycle.Lever,
        _ => Cycle.None,
    };
    Cycle _cycle;
    float _cycleT, _cycleDur = 0.8f;
    bool _cycleShell;
    /// <summary>Test hook: how far the bolt / pump / lever stroke is (0..1, 0 when idle) and the brass thrown so far.</summary>
    public float DebugCycle => _cycleT > 0 ? Mathf.Max(0.001f, 1 - _cycleT) : 0;
    public int DebugShells { get; private set; }
    Vector3 _kickPos, _kickVel;       // x = twist, y = climb, z = roll
    Vector2 _lag, _lagVel;            // the gun trails behind the view when it turns
    float _lastPitch, _lastYaw, _breath, _idleT, _inspectT, _air, _strafe;
    const float InspectTime = 3.6f;

    /// <summary>Look the gun over: tilts it to one side, then the other, checks the action (Y, or after standing still for long).</summary>
    public void Inspect()
    {
        if (_inspectT > 0 || _reloadT < 1 || Aiming || _melee || !_viewModel.Visible || _cycleT > 0) return;
        _inspectT = InspectTime;
    }
    public bool Inspecting => _inspectT > 0;

    static (Vector3 Pos, Vector3 Rot) InspectPose(float t)
    {
        // Keys: rest, left side shown, held, right side shown, held, rest.
        (float T, Vector3 P, Vector3 R)[] k =
        [
            (0f, Vector3.Zero, Vector3.Zero), (0.2f, new(-0.05f, 0.03f, 0.03f), new(0.28f, 0.5f, -0.5f)), (0.42f, new(-0.055f, 0.035f, 0.025f), new(0.32f, 0.56f, -0.58f)),
            (0.6f, new(-0.02f, 0.03f, 0.02f), new(0.18f, -0.3f, 0.75f)), (0.82f, new(-0.02f, 0.035f, 0.02f), new(0.22f, -0.34f, 0.82f)), (1f, Vector3.Zero, Vector3.Zero),
        ];
        for (var i = 1; i < k.Length; i++)
            if (t <= k[i].T)
            {
                var u = Mathf.SmoothStep(0, 1, (t - k[i - 1].T) / (k[i].T - k[i - 1].T));
                return (k[i - 1].P.Lerp(k[i].P, u), k[i - 1].R.Lerp(k[i].R, u));
            }
        return (Vector3.Zero, Vector3.Zero);
    }

    sealed class Shell { public MeshInstance3D Node = null!; public Vector3 Vel, Spin; public float Age; public int Bounces; }
    readonly System.Collections.Generic.List<Shell> _shells = new();
    static readonly System.Collections.Generic.Dictionary<string, Mesh> ShellMeshes = new();

    /// <summary>An empty case thrown out of the port: tumbles, tinkles on the floor and stays there a while.</summary>
    void EjectShell(string gun)
    {
        if (ThirdPerson && !_body.Visible) return;
        var ammo = ItemRules.Weapons.TryGetValue(gun, out var w) ? w.Ammo : "";
        if (!ShellMeshes.TryGetValue(ammo, out var mesh))
        {
            var brass = _brassMat ??= new StandardMaterial3D { AlbedoColor = new Color(0.78f, 0.6f, 0.28f), Roughness = 0.35f, Metallic = 0.85f };
            var red = _shellMat ??= new StandardMaterial3D { AlbedoColor = new Color(0.62f, 0.08f, 0.06f), Roughness = 0.5f };
            var (r, l) = ammo switch { "ammo_9mm" => (0.005f, 0.019f), "ammo_45" => (0.006f, 0.023f), "ammo_357" => (0.0048f, 0.033f), "ammo_556" => (0.0048f, 0.045f), "ammo_762" => (0.0057f, 0.039f), "ammo_12g" => (0.0105f, 0.07f), "ammo_50" => (0.0102f, 0.099f), _ => (0.006f, 0.051f) };
            ShellMeshes[ammo] = mesh = new CylinderMesh { TopRadius = ammo is "ammo_556" or "ammo_308" or "ammo_50" or "ammo_762" ? r * 0.72f : r, BottomRadius = r, Height = l, RadialSegments = 10, Rings = 1, Material = ammo == "ammo_12g" ? red : brass };
        }
        Shell s;
        if (_shells.Count >= 28) { s = _shells[0]; _shells.RemoveAt(0); }
        else
        {
            s = new Shell { Node = new MeshInstance3D { TopLevel = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, VisibilityRangeEnd = 25 } };
            AddChild(s.Node);
        }
        s.Node.Mesh = mesh;
        var cam = Camera.GlobalTransform.Basis.Orthonormalized();
        Vector3 at;
        if (ThirdPerson) at = GlobalPosition + Vector3.Up * (EyeHeight - 0.25f) + GlobalBasis * new Vector3(0.2f, 0, -0.35f);
        else
        {
            var gunT = Camera.GlobalTransform * _viewModel.Transform * _viewMesh.Transform;
            at = gunT * new Vector3(gun.StartsWith("pistol") ? 0.06f : gun == "rifle_bullpup" ? -0.12f : 0.09f, 0.055f, 0.03f);
        }
        var q = (float)GD.RandRange(0.8, 1.25);
        s.Vel = Velocity + cam * new Vector3(1.9f * q, 1.5f * (float)GD.RandRange(0.7, 1.3), (float)GD.RandRange(-0.1, 0.6));
        s.Spin = new Vector3((float)GD.RandRange(-25, 25), (float)GD.RandRange(-12, 12), (float)GD.RandRange(-25, 25));
        s.Age = 0; s.Bounces = 0;
        s.Node.GlobalTransform = new Transform3D(cam * new Basis(Vector3.Right, Mathf.Pi / 2), at);
        s.Node.Visible = true;
        _shells.Add(s);
        DebugShells++;
    }

    void ShellTick(float dt)
    {
        if (_shells.Count == 0) return;
        var space = GetWorld3D().DirectSpaceState;
        foreach (var s in _shells)
        {
            s.Age += dt;
            if (s.Age > 25) { s.Node.Visible = false; continue; }
            if (s.Vel == Vector3.Zero) continue;
            s.Vel += Vector3.Down * 9.8f * dt;
            var g = s.Node.GlobalTransform;
            var next = g.Origin + s.Vel * dt;
            var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(g.Origin, next + s.Vel.Normalized() * 0.008f, 1, [GetRid()]));
            if (hit.Count > 0)
            {
                var n = (Vector3)hit["normal"];
                next = (Vector3)hit["position"] + n * 0.006f;
                if (s.Bounces++ == 0) Sfx.PlayAt(this, "click", next, -20, (float)GD.RandRange(2.1, 2.7), 12);
                if (s.Bounces > 2 || s.Vel.Length() < 0.7f && n.Y > 0.6f)
                {
                    s.Vel = Vector3.Zero;   // lies on its side
                    g.Basis = new Basis(Vector3.Up, GD.Randf() * Mathf.Tau) * new Basis(Vector3.Right, Mathf.Pi / 2);
                }
                else { s.Vel = s.Vel.Bounce(n) * 0.35f; s.Spin *= 0.6f; }
            }
            else g.Basis = (new Basis(Quaternion.FromEuler(s.Spin * dt)) * g.Basis).Orthonormalized();
            g.Origin = next;
            s.Node.GlobalTransform = g;
        }
    }

    public float DebugPitch => _pitch;
    public float DebugReloadT => _reloadT;
    /// <summary>Test hook: freezes the reload animation at this point.</summary>
    public float? DebugReloadHold;
    float _gunKick;
    float _reloadT = 1, _reloadDur = 2;
    bool _reloading;
    /// <summary>Set from the server state: starts the reload animation on the rising edge.</summary>
    public bool Reloading
    {
        get => _reloading;
        set
        {
            if (value && !_reloading)
            {
                _reloadT = 0;
                _reloadDur = ItemRules.Weapons.TryGetValue(WeaponModels.Base(_weaponId), out var ws) ? ws.ReloadSeconds : 2f;
                _body.TriggerReload(_reloadDur);
                _inspectT = 0; _cycleT = 0;
            }
            _reloading = value;
        }
    }
    /// <summary>0 outside a reload; otherwise how far the gun is turned over for the magazine change.</summary>
    Transform3D _gunCam = Transform3D.Identity;
    Vector3 _gunDir = Vector3.Right, _gunUp = Vector3.Up, _reloadHand, _reloadWell;
    MeshInstance3D? _magHand, _magFall;
    Vector3 _magCentre;
    float _magHeight = 0.17f;
    static StandardMaterial3D? _hiddenMat;
    bool _gunMagHidden;
    Vector3 _fallVel;
    float _fallT = -1, _lastReloadT = 1;

    /// <summary>0 = box magazine, 1 = shells one by one (pump shotguns), 2 = stripper clip (bolt-action).</summary>
    static int ReloadStyleOf(string weapon)
    {
        var b = WeaponModels.Base(weapon);
        return b.StartsWith("shotgun") || b == "rifle_lever" ? 1 : b is "rifle_mosin" or "rifle_mosin_pu" or "rifle_sks" or "rifle_garand" ? 2 : 0;
    }

    static StandardMaterial3D? _magMat, _shellMat, _brassMat;
    Mesh ReloadPropMesh()
    {
        var b = WeaponModels.Base(_weaponId);
        _magMat ??= new StandardMaterial3D { AlbedoColor = new Color(0.07f, 0.07f, 0.075f), Roughness = 0.55f, Metallic = 0.6f };
        _shellMat ??= new StandardMaterial3D { AlbedoColor = new Color(0.62f, 0.08f, 0.06f), Roughness = 0.5f };
        _brassMat ??= new StandardMaterial3D { AlbedoColor = new Color(0.78f, 0.6f, 0.28f), Roughness = 0.35f, Metallic = 0.85f };
        return ReloadStyleOf(b) switch
        {
            1 when b == "rifle_lever" => new CylinderMesh { TopRadius = 0.004f, BottomRadius = 0.0052f, Height = 0.04f, RadialSegments = 10, Rings = 1, Material = _brassMat },
            1 => new CylinderMesh { TopRadius = 0.0105f, BottomRadius = 0.0105f, Height = 0.068f, RadialSegments = 10, Rings = 1, Material = _shellMat },
            2 => new BoxMesh { Size = new Vector3(0.012f, 0.055f, 0.06f), Material = _brassMat },
            _ => b.StartsWith("pistol") ? new BoxMesh { Size = new Vector3(0.03f, 0.11f, 0.022f), Material = _magMat }
                : b.StartsWith("smg") ? new BoxMesh { Size = new Vector3(0.035f, 0.19f, 0.024f), Material = _magMat }
                : b == "lmg_rpk" ? new BoxMesh { Size = new Vector3(0.06f, 0.24f, 0.028f), Material = _magMat }
                : new BoxMesh { Size = new Vector3(0.062f, 0.17f, 0.026f), Material = _magMat },
        };
    }

    /// <summary>The magazine in the support hand during a reload and the empty one falling away.</summary>
    void ReloadProps(float dt)
    {
        if (_magHand is null)
        {
            _magHand = new MeshInstance3D { Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            Camera.AddChild(_magHand);
            _magFall = new MeshInstance3D { Visible = false, TopLevel = true };
            AddChild(_magFall);
        }
        var t = _reloadT;
        var style = ReloadStyleOf(_weaponId);
        var fp = !ThirdPerson && _viewModel.Visible;
        // Which part of the reload has something in the hand.
        var look = WeaponModels.For(_weaponId);
        var realMag = style == 0 && look is not null ? WeaponModels.MagMesh(look) : null;
        bool held;
        if (style == 1) { var c = (t - 0.14f) / 0.17f; var f = c - Mathf.Floor(c); held = t > 0.1f && t < 0.83f && (f < 0.62f || f > 0.9f); }
        else if (style == 2) held = t > 0.28f && t < 0.64f;
        else held = realMag is not null ? t > 0.22f && t < 0.3f || t > 0.44f && t < 0.62f : t > 0.44f && t < 0.62f;
        // The gun's own magazine is hidden while it is out of the well.
        var hideGunMag = fp && t < 1 && realMag is not null && t > 0.22f && t < 0.62f;
        if (hideGunMag != _gunMagHidden && look is not null && _viewMesh.Mesh == look.Mesh)
        {
            _hiddenMat ??= new StandardMaterial3D { Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoColor = new Color(0, 0, 0, 0), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
            for (var i = look.Mag.From; i < look.Mag.From + look.Mag.Count && i < look.Mesh.GetSurfaceCount(); i++)
                _viewMesh.SetSurfaceOverrideMaterial(i, hideGunMag ? _hiddenMat : null);
            _gunMagHidden = hideGunMag;
        }
        _magHand.Visible = fp && t < 1 && held;
        var gunT = _viewModel.Transform * _viewMesh.Transform;
        if (_magHand.Visible)
        {
            var key = _weaponId + (realMag is not null ? "#real" : "");
            if (_magHand.Mesh is null || _magHand.GetMeta("w", "").AsString() != key) { _magHand.Mesh = (Mesh?)realMag ?? ReloadPropMesh(); _magHand.SetMeta("w", key); }
            if (realMag is not null)
            {
                // Same orientation as in the gun; its centre rides above the hand that grips its lower half.
                var gs = _gunUp.Cross(_gunDir).Normalized() * -1;
                var centre = _reloadHand + _gunUp * _magHeight * 0.45f + gs * 0.018f + _gunDir * 0.02f;
                _magHand.Transform = new Transform3D(gunT.Basis, centre - gunT.Basis * _magCentre);
            }
            else
            {
                var side = _gunUp.Cross(_gunDir).Normalized();
                // Held in the fingers ahead of the wrist; a magazine stands up along the gun's "up", a shell lies along it.
                var at = style == 2 ? _reloadHand - side * 0.105f - _gunUp * 0.035f + _gunDir * 0.035f : _reloadHand + _gunDir * 0.05f + _gunUp * 0.035f - side * 0.01f;
                var basis = style == 1 ? new Basis(side, _gunDir, -_gunUp) : new Basis(_gunDir, _gunUp, side);
                _magHand.Transform = new Transform3D(basis.Orthonormalized(), at);
            }
        }
        // The empty magazine falls away when the hand lets go of it.
        var dropAt = realMag is not null ? 0.3f : 0.27f;
        if (style == 0 && fp && _lastReloadT < dropAt && t >= dropAt && _magFall is not null)
        {
            _magFall.Mesh = (Mesh?)realMag ?? ReloadPropMesh();
            var localT = realMag is not null ? _magHand.Transform : new Transform3D(new Basis(_gunDir, _gunUp, _gunUp.Cross(_gunDir)).Orthonormalized(), _reloadWell - _gunUp * 0.06f);
            _magFall.GlobalTransform = Camera.GlobalTransform * localT;
            _fallVel = Velocity + Camera.GlobalTransform.Basis * (-_gunUp * 1.0f - _gunDir * 0.3f);
            _fallT = 0;
            _magFall.Visible = true;
            Sfx.Play2D(this, "click", -12, 0.6f);
        }
        if (_reloadT >= 0.6f && _lastReloadT < 0.6f && style == 0 && fp) Sfx.Play2D(this, "click", -8, 1.3f);   // seated
        _lastReloadT = t;
        if (_fallT >= 0 && _magFall is not null)
        {
            _fallT += dt;
            var g = _magFall.GlobalTransform;
            if (_fallVel != Vector3.Zero)
            {
                _fallVel += Vector3.Down * 9.8f * dt;
                var next = g.Origin + _fallVel * dt;
                var hit = GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(g.Origin, next + Vector3.Down * 0.02f, 1, [GetRid()]));
                if (hit.Count > 0)
                {
                    // Lands and lies on its side on the ground.
                    next = (Vector3)hit["position"] + Vector3.Up * 0.015f;
                    var flat = new Basis(Vector3.Forward, Mathf.Pi / 2) * new Basis(Vector3.Up, (float)GD.RandRange(0, Mathf.Tau));
                    g.Basis = flat.Scaled(g.Basis.Scale);
                    _fallVel = Vector3.Zero;
                    Sfx.PlayAt(this, "click", next, -10, 0.45f, 15);
                }
                else g.Basis = g.Basis.Rotated(Camera.GlobalTransform.Basis.X, dt * 3f);
                g.Origin = next;
                _magFall.GlobalTransform = g;
            }
            if (_fallT > 20f || _fallT > 2f && _fallVel != Vector3.Zero) { _magFall.Visible = false; _fallT = -1; }
        }
    }

    float ReloadPose => _reloadT >= 1 ? 0 : Mathf.SmoothStep(0, 1, Mathf.Clamp(_reloadT / 0.15f, 0, 1)) * (1 - Mathf.SmoothStep(0, 1, Mathf.Clamp((_reloadT - 0.84f) / 0.16f, 0, 1)));
    static float Pulse(float t, float at, float width) => Mathf.Max(0, 1 - Mathf.Abs(t - at) / width);

    public void Shake(float amount) => _shake = Mathf.Max(_shake, amount);

    public override void _PhysicsProcess(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("LocalPlayer.P");
        var dt = (float)delta;
        if (_noclip) { Fly(dt); return; }
        if (Seat is not null) { Ride(dt); return; }
        if (_mantleT >= 0) MantleStep(dt);
        else Walk(dt);
        Landing(dt);

        // Camera: pitch + recoil recovery + crouch height + shake.
        _recoil = Mathf.Lerp(_recoil, 0, 1 - Mathf.Exp(-dt * 7f));
        _gunKick = Mathf.Lerp(_gunKick, 0, 1 - Mathf.Exp(-dt * 14f));
        if (DebugReloadHold is { } hold) _reloadT = hold;
        else if (_reloadT < 1) _reloadT = Mathf.Min(1, _reloadT + dt / Mathf.Max(0.3f, _reloadDur));
        _shake = Mathf.MoveToward(_shake, 0, dt * 2f);
        var shake = new Vector3((float)GD.RandRange(-1, 1), (float)GD.RandRange(-1, 1), 0) * _shake * 0.02f;
        _head.Rotation = new Vector3(_pitch + _recoil - _mantleTilt, 0, 0) + shake;
        _landDip = Mathf.MoveToward(_landDip, 0, dt * 0.6f);
        var eye = (Pose switch { Stance.Prone => ProneEye, Stance.Crouch => CrouchEye, _ => EyeHeight }) - _landDip - (Mantling ? 0.08f + _mantleDrop : 0);
        _head.Position = _head.Position with { Y = -_bobY + Mathf.Lerp(_head.Position.Y + _bobY, eye, dt * (Pose == Stance.Prone || _head.Position.Y < CrouchEye - 0.05f ? 4.5f : 10f)) };
        var horizontal = new Vector2(Velocity.X, Velocity.Z).Length();
        _body.Speed = horizontal;
        _body.Limp = LegFracture || LowHealth;
        _body.Crouching = Crouching;
        _body.Prone = Prone;
        _body.Airborne = !IsOnFloor() && Velocity.Y > -12 || Mantling;
        _body.Vaulting = Mantling;
        _mantleHands = Mathf.MoveToward(_mantleHands, Mantling ? 1f : 0f, dt * (Mantling ? 10f : 4f));
        // One step is half a turn of the phase, and it advances with the ground covered: the bob, the sound of the
        // step and the feet all agree, at any speed.
        var stepLength = Prone ? 0.55f : Crouching ? 0.78f : Sprinting ? 1.95f : LegFracture ? 0.7f : 1.18f;
        var stepBefore = Mathf.FloorToInt(_stepPhase / Mathf.Pi);
        if (IsOnFloor() && horizontal > 0.2f) _stepPhase += horizontal * dt / stepLength * Mathf.Pi;
        var stepped = Mathf.FloorToInt(_stepPhase / Mathf.Pi) != stepBefore;
        _gait = Mathf.MoveToward(_gait, IsOnFloor() ? Mathf.Clamp(horizontal / (Sprinting ? 6f : 3.3f), 0, 1) : 0, dt * 5f);
        var moveK = _gait;
        // Figure of eight: side to side once per two steps, down at every footfall.
        var bob = (0.5f + 0.5f * Mathf.Cos(_stepPhase * 2)) * moveK * (Sprinting ? 0.026f : 0.013f);
        var sway = Mathf.Sin(_stepPhase) * moveK * (Sprinting ? 0.026f : 0.011f);
        // The eyes ride the same steps, a little (none of it when looking through the sights).
        var ride = (ThirdPerson ? 0.35f : 1f) * (1 - 0.85f * Mathf.SmoothStep(0, 1, _ads)) * moveK * (Sprinting ? 1.9f : Prone ? 0.5f : 1f);
        var bobY = (0.5f + 0.5f * Mathf.Cos(_stepPhase * 2)) * 0.014f * ride;
        _head.Position = new Vector3(Mathf.Sin(_stepPhase) * 0.008f * ride, _head.Position.Y + _bobY - bobY, 0);
        _bobY = bobY;
        var sideSpeed = GlobalBasis.X.Dot(Velocity);
        _strafe = Mathf.Lerp(_strafe, Mathf.Clamp(sideSpeed / 3.3f, -1, 1), 1 - Mathf.Exp(-dt * 7f));
        _head.Rotation += new Vector3(0, 0, Mathf.Sin(_stepPhase) * 0.0035f * ride - _strafe * 0.011f * (1 - _ads));
        // The gun has weight: it trails behind when the view turns and swings past before settling.
        var turn = new Vector2(Mathf.AngleDifference(_lastYaw, Rotation.Y), _pitch - _lastPitch) / Mathf.Max(dt, 0.001f);
        _lastYaw = Rotation.Y; _lastPitch = _pitch;
        var want = new Vector2(Mathf.Clamp(-turn.X * 0.016f, -0.085f, 0.085f), Mathf.Clamp(-turn.Y * 0.014f, -0.07f, 0.07f));
        _lagVel += ((want - _lag) * 130f - _lagVel * 15f) * dt;
        _lag += _lagVel * dt;
        _kickVel += (-_kickPos * 420f - _kickVel * 26f) * dt;
        _kickPos += _kickVel * dt;
        _breath += dt * (1.35f + (1 - Mathf.Clamp(Stamina / 60f, 0, 1)) * 2.6f);
        _air = Mathf.Lerp(_air, IsOnFloor() || Mantling ? -_landDip * 0.5f : Mathf.Clamp(-Velocity.Y * 0.008f, -0.05f, 0.06f), 1 - Mathf.Exp(-dt * 9f));
        // Bolt, pump or lever worked after the shot; the case flies out half way.
        if (_cycleT > 0)
        {
            var was = 1 - _cycleT;
            _cycleT = Mathf.MoveToward(_cycleT, 0, dt / _cycleDur);
            var now = 1 - _cycleT;
            if (_cycleShell && now > 0.42f) { _cycleShell = false; EjectShell(WeaponModels.Base(_weaponId)); }
            if (was < 0.34f && now >= 0.34f) Sfx.Play2D(this, "click", -9, 0.75f);
            if (was < 0.66f && now >= 0.66f) Sfx.Play2D(this, "click", -8, 1.05f);
        }
        ShellTick(dt);
        // Standing about with a gun: every so often the character looks it over.
        var still = horizontal < 0.1f && turn.Length() < 0.05f && !Aiming && _reloadT >= 1 && _viewModel.Visible && !Consuming && !_melee;
        _idleT = still ? _idleT + dt : 0;
        if (_idleT > 22f) { _idleT = -20f; Inspect(); }
        if (_inspectT > 0 && (Aiming || Sprinting || Consuming || !_viewModel.Visible)) _inspectT = Mathf.Min(_inspectT, InspectTime * 0.12f);
        _inspectT = Mathf.MoveToward(_inspectT, 0, dt);
        // Running with a weapon: it swings down and across the chest; back up when the run ends or to aim.
        _sprintPose = Mathf.MoveToward(_sprintPose, Sprinting && !Aiming && moveK > 0.5f ? 1f : 0f, dt * 5f);
        var sp = Mathf.SmoothStep(0, 1, _sprintPose);
        _swing = Mathf.MoveToward(_swing, 0, dt * (_melee ? 2.3f : 4.5f));
        UpdateConsume(dt);
        _draw = Mathf.MoveToward(_draw, 0, dt * 2.8f);
        var s = Mathf.Sin(_swing * Mathf.Pi);   // 0 → 1 → 0 over the swing
        var d = _draw * _draw;                   // draw: comes up from below the screen, tilted, and settles
        // Aim down the sights: the gun slides to the screen centre, sway and bob shrink.
        _ads = Mathf.MoveToward(_ads, Aiming && _canAds && Alive ? 1f : 0f, dt * _adsSpeed);
        RailFx();
        var a = Mathf.SmoothStep(0, 1, _ads);
        var basePos = _hip.Lerp(_adsPos, a);
        bob *= 1 - 0.85f * a;
        sway *= 1 - 0.85f * a;
        var (slashPos, slashRot) = _melee && _swing > 0 ? SlashPose(1 - _swing) : (new Vector3(-0.18f * s, 0.06f * s, -0.12f * s), new Vector3(-0.6f * s, 0.5f * s, 0.9f * s));
        var lowered = Mathf.Max(_body.Consume, _mantleHands);   // weapon dips out of view while eating / drinking
        // Reload: the gun rolls over and dips so the magazine well faces the support hand; it jolts as the old
        // magazine drops, again as the new one is slapped home, then the action is worked and it comes back up.
        var rl = ReloadPose;
        var jolt = -0.02f * Pulse(_reloadT, 0.3f, 0.05f) + 0.03f * Pulse(_reloadT, 0.64f, 0.04f) - 0.025f * Pulse(_reloadT, 0.8f, 0.05f);
        var kick = _gunKick;
        // Reload pose: the gun comes in towards the middle and cants clockwise, muzzle up a little, so the magazine
        // well swings towards the support hand and into view.
        var pistolRl = !(WeaponModels.For(_weaponId)?.TwoHanded ?? true);
        var rlPos = pistolRl ? new Vector3(-0.06f, 0.02f, 0.05f) : new Vector3(-0.08f, 0.035f, 0.02f);
        var rlRot = pistolRl ? new Vector3(0.35f, 0.25f, -0.35f) : new Vector3(0.16f, 0.22f, -0.6f);
        _viewModel.Position = basePos + slashPos + rlPos * rl + new Vector3(0.05f * d + sway - 0.07f * sp, -bob - 0.28f * d - 0.04f * sp - 0.45f * lowered + jolt + 0.006f * kick, _recoil * (0.6f - 0.35f * a) + 0.05f * d + 0.05f * sp + 0.04f * kick);
        _viewModel.Rotation = slashRot + rlRot * rl + new Vector3(_recoil * (2f - 1.2f * a) - 0.9f * d - 0.45f * sp - 0.6f * lowered + 0.07f * kick + jolt * 3f, 0.85f * sp + sway * 2f, 0.5f * d + 0.35f * sp);
        // On top of the pose: springs, breath, weight, air time, the action being worked and the inspection.
        var hipK = 1 - 0.88f * a;
        var br = Mathf.Sin(_breath);
        var br2 = Mathf.Sin(_breath * 0.53f + 1);
        var cyc = _cycleT > 0 ? Mathf.Sin(Mathf.Clamp((1 - _cycleT - 0.08f) / 0.84f, 0, 1) * Mathf.Pi) * (1 - 0.55f * a) : 0;
        var (cycPos, cycRot) = _cycle switch
        {
            Cycle.Bolt => (new Vector3(-0.02f, -0.012f, 0.02f), new Vector3(0.05f, 0.05f, 0.26f)),
            Cycle.Pump => (new Vector3(-0.012f, -0.01f, 0.03f), new Vector3(0.09f, 0.03f, 0.1f)),
            _ => (new Vector3(-0.01f, 0.012f, 0.02f), new Vector3(0.14f, 0.04f, 0.12f)),
        };
        var (inPos, inRot) = _inspectT > 0 ? InspectPose(1 - _inspectT / InspectTime) : (Vector3.Zero, Vector3.Zero);
        _viewModel.Position += new Vector3(_lag.X * 0.22f * hipK + br2 * 0.0016f * hipK - _strafe * 0.012f * hipK, _lag.Y * 0.16f * hipK + br * 0.0022f * hipK + _air * hipK, 0)
            + cycPos * cyc + inPos + new Vector3(0, 0.0012f * _kickPos.Y * hipK, 0.011f * _kickPos.Y * (1 - 0.5f * a));
        _viewModel.Rotation += new Vector3(_lag.Y * 0.9f * hipK + br * 0.0035f * hipK + _air * 1.2f * hipK + 0.02f * _kickPos.Y * (1 - 0.8f * a), _lag.X * 1.1f * hipK + br2 * 0.003f * hipK + 0.02f * _kickPos.X * hipK,
            _lag.X * 0.7f * hipK - _strafe * 0.045f * hipK + 0.045f * _kickPos.Z * hipK + Mathf.Sin(_stepPhase) * 0.018f * moveK * hipK) + cycRot * cyc + inRot;
        ReloadProps(dt);
        // Third person: over-the-shoulder close-up while aiming.
        if (ThirdPerson)
        {
            _arm.SpringLength = Mathf.Lerp(2.6f, 1.25f, a);
            _arm.Position = ShoulderOffset(new Vector3(Mathf.Lerp(0.55f, 0.62f, a), Mathf.Lerp(0.2f, 0.1f, a), 0));
        }
        _body.Aiming = a;
        _body.AimPitch = _pitch + _recoil;
        _muzzleT -= dt;
        _muzzle.LightEnergy = _muzzleT > 0 ? 3.5f : 0;

        // Footsteps.
        if (IsOnFloor())
        {
            if (stepped)
            {
                Sfx.PlayAt(GetParent(), StepSound(), GlobalPosition, Prone ? -30 : Crouching ? -27 : Sprinting ? -17 : -22, (float)GD.RandRange(0.85, 1.15), 25);
            }
        }
        _lastStepPos = GlobalPosition;

        // Report to server at 20 Hz.
        _sendTimer -= dt;
        if (_sendTimer <= 0 && Alive)
        {
            _sendTimer = 0.05f;
            SendMove?.Invoke(GlobalPosition, Rotation.Y, _pitch, (Sprinting ? 1 : 0) | (Crouching ? 2 : 0) | (_ads > 0.5f ? 4 : 0) | (Prone ? 8 : 0) | (IsOnFloor() && !Mantling ? 0 : 16) | (Mantling ? 32 : 0));
        }
    }

    /// <summary>In water too deep to stand in: floating with the head out, swimming slowly.</summary>
    public bool Swimming { get; private set; }

    void Swim(float dt)
    {
        var input = InputEnabled && Alive && Input.MouseMode == Input.MouseModeEnum.Captured
            ? Input.GetVector("move_left", "move_right", "move_forward", "move_back") : Vector2.Zero;
        var fast = Input.IsActionPressed("sprint") && Stamina > 5;
        Sprinting = false;
        var speed = fast ? 2.6f : 1.6f;
        var dir = (Transform.Basis * new Vector3(input.X, 0, input.Y)).Normalized();
        var v = Velocity;
        v.X = Mathf.MoveToward(v.X, dir.X * speed, 3f * dt);
        v.Z = Mathf.MoveToward(v.Z, dir.Z * speed, 3f * dt);
        // Float on the swell: the feet hang ~1.25 m under the moving surface (the head stays out), bobbing a little
        // with each stroke.
        var target = Ashkarrow.World.Waves.Surface(GlobalPosition) - 1.2f + Mathf.Sin(_stepPhase) * 0.05f;
        v.Y = Mathf.Clamp((target - GlobalPosition.Y) * 4f, -2.5f, 2.5f);
        _stepPhase += dt * (input == Vector2.Zero ? 1.2f : fast ? 4f : 2.6f);
        Velocity = v;
        MoveAndSlide();
    }

    void Walk(float dt)
    {
        // Deeper than the chest: swim instead of walking on the bottom.
        var depth = GlobalPosition.Y < Ashkarrow.World.WorldGen.WaterLevel ? Ashkarrow.World.Waves.Surface(GlobalPosition) - GlobalPosition.Y : 0;
        var swim = Swimming ? depth > 1.0f : depth > 1.4f;
        if (swim != Swimming) { Swimming = swim; ApplyView(); }
        if (Swimming && _seat is null) { Swim(dt); return; }
        var v = Velocity;
        if (!IsOnFloor()) v.Y -= Gravity * dt;

        var input = Vector2.Zero;
        var canMove = InputEnabled && Alive && Input.MouseMode == Input.MouseModeEnum.Captured;
        if (canMove)
        {
            input = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
            if (Input.IsActionJustPressed("jump") && IsOnFloor())
            {
                // Space gets up first; in front of a low wall it climbs/vaults; otherwise a short, heavy jump
                // (about 60 cm, no bunny-hopping: a moment to recover after every landing).
                if (Pose != Stance.Stand) SetPose(Stance.Stand);
                else if (!LegFracture && TryMantle()) { Velocity = Vector3.Zero; return; }
                else if (!LegFracture && _jumpCd <= 0 && Stamina > 6)
                {
                    v.Y = JumpVelocity;
                    _jumpCd = 0.45f;
                    Sfx.PlayAt(GetParent(), StepSound(), GlobalPosition, -20, 0.8f, 20);
                }
            }
            // Jump against a wall and keep Space held: grab the ledge on the way up.
            else if (Input.IsActionPressed("jump") && !IsOnFloor() && _airTime < 0.5f && Pose == Stance.Stand && !LegFracture && TryMantle())
            { Velocity = Vector3.Zero; return; }
            // Crouch key: tap = crouch / stand up, hold = lie down (or get up from prone).
            if (Input.IsActionJustPressed("crouch")) { _crouchHeld = 0; _holdUsed = false; }
            if (_crouchHeld >= 0 && Input.IsActionPressed("crouch"))
            {
                _crouchHeld += dt;
                if (!_holdUsed && _crouchHeld >= ProneHold)
                {
                    _holdUsed = true;
                    SetPose(Pose == Stance.Prone ? Stance.Crouch : Stance.Prone);
                }
            }
            if (_crouchHeld >= 0 && !Input.IsActionPressed("crouch"))
            {
                if (!_holdUsed) SetPose(Pose == Stance.Stand ? Stance.Crouch : Pose == Stance.Prone ? Stance.Crouch : Stance.Stand);
                _crouchHeld = -1;
            }
            if (Input.IsActionPressed("sprint") && input.Y < 0 && Pose == Stance.Crouch) SetPose(Stance.Stand);
        }
        Sprinting = canMove && Input.IsActionPressed("sprint") && input.Y < 0 && Stamina > 5 && !LegFracture && Pose == Stance.Stand;
        var speed = Pose == Stance.Prone ? ProneSpeed : LegFracture ? FracturedSpeed : Crouching ? CrouchSpeed : Sprinting ? SprintSpeed : WalkSpeed;
        var dir = (Transform.Basis * new Vector3(input.X, 0, input.Y)).Normalized();
        var accel = IsOnFloor() ? 12f : 1.2f;   // little air control: you commit to a jump
        v.X = Mathf.MoveToward(v.X, dir.X * speed, accel * speed * dt);
        v.Z = Mathf.MoveToward(v.Z, dir.Z * speed, accel * speed * dt);
        Velocity = v;
        var wasOnFloor = IsOnFloor();
        MoveAndSlide();
        if (wasOnFloor && dir != Vector3.Zero) StepUp(dir, dt);
    }

    /// <summary>
    /// Walks up curbs, door sills and gate thresholds (up to 45 cm) without jumping: when the body is stopped by
    /// something low, it tries the same move lifted by the step height and settles back down on top of it.
    /// </summary>
    void StepUp(Vector3 dir, float dt)
    {
        const float MaxStep = 0.45f;
        var blocked = false;
        for (var i = 0; i < GetSlideCollisionCount(); i++)
        {
            // Not walkable and facing against the move: a wall, or the capsule's round bottom on a step's edge.
            var n = GetSlideCollision(i).GetNormal();
            if (n.Y < 0.7f && n.Y > -0.3f && new Vector3(n.X, 0, n.Z).Dot(dir) < -0.1f) { blocked = true; break; }
        }
        if (!blocked) return;
        var flat = new Vector3(dir.X, 0, dir.Z).Normalized();
        var reach = flat * Mathf.Max(0.12f, new Vector2(Velocity.X, Velocity.Z).Length() * dt + 0.1f);
        var t = GlobalTransform;
        if (TestMove(t, Vector3.Up * MaxStep)) return;                       // no head room
        var up = t.Translated(Vector3.Up * MaxStep);
        if (TestMove(up, reach)) return;                                      // still blocked: it is a wall, not a step
        var over = up.Translated(reach);
        var hit = new KinematicCollision3D();
        if (!TestMove(over, Vector3.Down * (MaxStep + 0.05f), hit)) return;   // nothing to stand on
        if (hit.GetNormal().Y < 0.7f) return;
        var landed = over.Origin + hit.GetTravel();
        var rise = landed.Y - t.Origin.Y;
        if (rise < 0.04f || rise > MaxStep) return;
        GlobalPosition = landed;
        _head.Position -= Vector3.Up * rise;   // the camera follows smoothly instead of popping up
    }

    // ------------------------------------------------------------------ jumping, climbing and vaulting

    float _mantleHands;
    float _mantleT = -1, _mantleDur, _mantleSplit, _airTime, _jumpCd, _landDip, _fallSpeed, _mantleTilt;
    Vector3 _mA, _mB, _mTop, _mC, _mLedge;
    float _mantleDrop;
    bool _vault;
    public bool Mantling => _mantleT >= 0;
    /// <summary>Last climb attempt (tests): "climb 1.40", "vault 1.00", or why it was refused.</summary>
    public string DebugMantleInfo { get; private set; } = "";

    /// <summary>
    /// Looks for a ledge in front: a vertical face within arm's reach whose walkable top is 0.45–1.9 m above the feet,
    /// with room to stand on it (climb) or — for a thin wall up to ~1.35 m — free ground on the other side (vault).
    /// </summary>
    bool TryMantle()
    {
        var space = GetWorld3D().DirectSpaceState;
        var fwd = new Vector3(-GlobalBasis.Z.X, 0, -GlobalBasis.Z.Z).Normalized();
        var feet = GlobalPosition;
        var exclude = new Godot.Collections.Array<Rid> { GetRid() };
        Godot.Collections.Dictionary Ray(Vector3 from, Vector3 to) =>
            space.IntersectRay(new PhysicsRayQueryParameters3D { From = from, To = to, CollisionMask = 1, Exclude = exclude });
        Godot.Collections.Dictionary face = [];
        foreach (var y in new[] { 0.35f, 0.8f, 1.3f })
            if ((face = Ray(feet + Vector3.Up * y, feet + Vector3.Up * y + fwd * 0.9f)).Count > 0) break;
        if (face.Count == 0) { DebugMantleInfo = "no wall"; return false; }
        var n = (Vector3)face["normal"];
        if (Mathf.Abs(n.Y) > 0.5f) { DebugMantleInfo = "slope"; return false; }
        var hit = (Vector3)face["position"];
        var probe = hit + fwd * 0.06f;   // just inside the face: works for 12 cm garden walls too
        var top = Ray(new Vector3(probe.X, feet.Y + 2.4f, probe.Z), new Vector3(probe.X, feet.Y + 0.3f, probe.Z));
        if (top.Count == 0 || ((Vector3)top["normal"]).Y < 0.7f) { DebugMantleInfo = "no top"; return false; }
        var topY = ((Vector3)top["position"]).Y;
        var h = topY - feet.Y;
        if (h < 0.45f || h > 1.9f) { DebugMantleInfo = $"height {h:0.00}"; return false; }
        var faceAt = new Vector3(hit.X, topY, hit.Z);
        _mLedge = faceAt;

        bool Clear(Vector3 at, float height)
        {
            var q = new PhysicsShapeQueryParameters3D
            {
                Shape = new CapsuleShape3D { Radius = 0.3f, Height = height }, CollisionMask = 1, Exclude = exclude,
                Transform = new Transform3D(Basis.Identity, at + Vector3.Up * (height / 2 + 0.06f)),
            };
            return space.IntersectShape(q, 1).Count == 0;
        }

        // Thin wall: the top ends within ~60 cm and the far side drops away.
        var beyond = faceAt + fwd * 0.75f;
        var back = Ray(beyond + Vector3.Up * 0.3f, beyond + Vector3.Down * 3.5f);
        var thin = back.Count == 0 || ((Vector3)back["position"]).Y < topY - 0.35f;
        if (thin && h <= 1.35f)
        {
            var land = faceAt + fwd * 1.25f;
            var ground = Ray(land + Vector3.Up * 0.4f, new Vector3(land.X, feet.Y - 2.5f, land.Z));
            if (ground.Count > 0)
            {
                var c = (Vector3)ground["position"];
                if (Clear(c, 1.7f) && Clear(faceAt + fwd * 0.15f + Vector3.Up * 0.05f, 0.9f))
                {
                    // Hands on the top, the body passes low over it with the legs swung to the side: the feet
                    // (the capsule's origin) never rise much above the hips' height, so it reads as a vault, not a hop.
                    var low = Mathf.Max(feet.Y + 0.05f, topY - 0.55f);
                    var b = faceAt - fwd * 0.3f; b.Y = low;
                    var over = faceAt + fwd * 0.25f; over.Y = Mathf.Max(low, topY - 0.3f);
                    StartMantle(feet, b, over, c, vault: true, h);
                    return true;
                }
            }
        }
        // Climb up and stand on top.
        var stand = faceAt + fwd * 0.45f + Vector3.Up * 0.02f;
        if (!Clear(stand, 1.7f)) { DebugMantleInfo = "no room on top"; return false; }
        StartMantle(feet, faceAt - fwd * 0.34f + Vector3.Up * 0.06f, faceAt + fwd * 0.1f + Vector3.Up * 0.1f, stand, vault: false, h);
        return true;
    }

    void StartMantle(Vector3 a, Vector3 b, Vector3 top, Vector3 c, bool vault, float h)
    {
        _mA = a; _mB = b; _mTop = top; _mC = c; _vault = vault;
        _mantleT = 0;
        // Higher = slower: a waist-high wall takes about half a second, a 1.9 m wall a full second of pulling up.
        _mantleDur = vault ? 0.5f + h * 0.18f : 0.32f + h * 0.38f;
        _mantleSplit = vault ? 0.42f : 0.6f;
        DebugMantleInfo = (vault ? "vault " : "climb ") + h.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        _shape.Disabled = true;   // the body follows the scripted path; collision returns when it lands
        Sfx.PlayAt(GetParent(), StepSound(), GlobalPosition, -16, 0.7f, 20);
    }

    void MantleStep(float dt)
    {
        _mantleT += dt / _mantleDur;
        var t = Mathf.Min(_mantleT, 1f);
        Vector3 p;
        if (t < _mantleSplit)
        {
            // Pull up: mostly vertical, ease-out like hands pressing on the ledge.
            var k = t / _mantleSplit;
            var up = 1 - (1 - k) * (1 - k);
            p = new Vector3(Mathf.Lerp(_mA.X, _mB.X, k), Mathf.Lerp(_mA.Y, _mB.Y, up), Mathf.Lerp(_mA.Z, _mB.Z, k));
        }
        else
        {
            // Over the top: an arc across the ledge, down to the far side for a vault.
            var k = (t - _mantleSplit) / (1 - _mantleSplit);
            var e = k * k * (3 - 2 * k);
            p = _mB.Lerp(_mTop, e).Lerp(_mTop.Lerp(_mC, e), e);
        }
        GlobalPosition = p;
        Velocity = Vector3.Zero;
        _mantleTilt = Mathf.Sin(t * Mathf.Pi) * (_vault ? 0.2f : 0.2f);
        _mantleDrop = _vault ? Mathf.Sin(t * Mathf.Pi) * 0.25f : 0;
        if (_mantleT >= 1)
        {
            _mantleT = -1;
            _mantleTilt = 0;
            _mantleDrop = 0;
            _shape.Disabled = false;
            var fwd = new Vector3(_mC.X - _mA.X, 0, _mC.Z - _mA.Z).Normalized();
            Velocity = fwd * (_vault ? 2.2f : 0.4f);
            _jumpCd = 0.3f;
            if (_vault) _landDip = 0.07f;
            Sfx.PlayAt(GetParent(), StepSound(), GlobalPosition, -17, 0.9f, 20);
        }
    }

    /// <summary>Airtime, the knee-bend when landing (deeper after a long fall) and the short recovery before the next jump.</summary>
    void Landing(float dt)
    {
        _jumpCd = Mathf.Max(0, _jumpCd - (IsOnFloor() ? dt : 0));
        if (Mantling) { _airTime = 0; return; }
        if (!IsOnFloor())
        {
            _airTime += dt;
            _fallSpeed = Mathf.Max(_fallSpeed, -Velocity.Y);
            return;
        }
        if (_airTime > 0.2f)
        {
            _landDip = Mathf.Clamp(_fallSpeed * 0.018f, 0.04f, 0.22f);
            _jumpCd = Mathf.Max(_jumpCd, 0.25f);
            Sfx.PlayAt(GetParent(), StepSound(), GlobalPosition, Mathf.Clamp(-22 + _fallSpeed * 1.2f, -20, -6), 0.75f, 25);
        }
        _airTime = 0;
        _fallSpeed = 0;
    }

    float _stepPhase, _sprintPose, _gait, _bobY;

    /// <summary>Distance to the nearest road centre line (set by the client once the world exists).</summary>
    public System.Func<float, float, float>? RoadDistance;

    /// <summary>Footstep for what is underfoot: dirt and grass on open ground, gravelly stone on the roads,
    /// hard concrete on floors, pavements and anything built.</summary>
    public string DebugStepSound => StepSound();

    string StepSound()
    {
        for (var i = 0; i < GetSlideCollisionCount(); i++)
        {
            var c = GetSlideCollision(i);
            if (c.GetNormal().Y < 0.6f) continue;
            if (c.GetColliderShape() is Node { Name: var n } && n.ToString() == "TerrainShape")
                return RoadDistance?.Invoke(GlobalPosition.X, GlobalPosition.Z) < 4.2f ? "step_stone" : "step_dirt";
            return "step_concrete";
        }
        return RoadDistance?.Invoke(GlobalPosition.X, GlobalPosition.Z) < 4.2f ? "step_stone" : "step_dirt";
    }

    /// <summary>Changes stance: the capsule shrinks for crouching and lying down; getting up needs head room.</summary>
    /// <summary>Test hook: swing the third-person camera around the player (radians; 0 = behind).</summary>
    public void DebugCameraYaw(float yaw) => _arm.Rotation = _arm.Rotation with { Y = yaw };

    public void SetPose(Stance pose)
    {
        if (pose == Pose) return;
        var height = pose switch { Stance.Prone => 0.75f, Stance.Crouch => 1.3f, _ => 1.8f };
        if (height > _capsule.Height && !HeadRoom(height)) { Hint?.Invoke("Sem espaço para levantar."); return; }
        Pose = pose;
        _capsule.Height = height;
        _capsule.Radius = pose == Stance.Prone ? 0.36f : 0.33f;
        _shape.Position = new Vector3(0, height / 2, 0);
        Sfx.PlayAt(GetParent(), StepSound(), GlobalPosition, -24, 0.7f, 15);
    }

    /// <summary>Messages for the HUD.</summary>
    public System.Action<string>? Hint;

    bool HeadRoom(float height)
    {
        var space = GetWorld3D().DirectSpaceState;
        var from = GlobalPosition + Vector3.Up * 0.3f;
        var q = PhysicsRayQueryParameters3D.Create(from, GlobalPosition + Vector3.Up * (height + 0.05f), 1);
        q.Exclude = [GetRid()];
        return space.IntersectRay(q).Count == 0;
    }

    // ------------------------------------------------------------------ first-person arms

    Humanoid? _arms;
    float _armsFwd;
    float _armsEye = 1.62f;

    void BuildArms()
    {
        _arms = Humanoid.Create(HumanoidStyle.Survivor, Model);
        Camera.AddChild(_arms);
        _arms.MakeFirstPersonArms(ArmTargets);
        _arms.SetOutfit(_pendingOutfit);
        _arms.Visible = !ThirdPerson && !_noclip;
        Callable.From(() => { if (_arms is not null && IsInstanceValid(_arms)) _armsEye = _arms.EyeHeight(); }).CallDeferred();
    }

    /// <summary>
    /// Where the first-person hands go, in the arms' own space: on the view-model gun (right hand on the grip, left on
    /// the handguard or wrapped around the pistol grip), a raised guard for fists, one hand for blades.
    /// </summary>
    (Vector3 Right, Vector3 Left, Vector3 Dir, Vector3 RightX, Vector3 LeftX, bool LeftHand, Vector3 LeftDir)? ArmTargets()
    {
        if (_arms is null) return null;
        // The arms' origin (feet) sits under the eye, a little forward so the hands reach the gun.
        var look = WeaponModels.For(_weaponId);
        // Long guns: the shoulders come forward (the body leans into the gun), so the support arm reaches the handguard.
        _armsFwd = Mathf.MoveToward(_armsFwd, look is { TwoHanded: true } && _viewModel.Visible && _consumeProp is null ? 1 : 0, 0.05f);
        _arms.Position = new Vector3(0.02f * _armsFwd, -_armsEye, -0.1f - 0.09f * _armsFwd);
        var toArms = _arms.Transform.AffineInverse();
        if (_consumeProp is not null && _body.Consume > 0.01f)
        {
            // Right hand holds the item (wrist just below and behind it); the left hand drops out of view.
            Humanoid.HandTargets.FistAmount = 0.55f;
            var item = _consumeProp.Position;
            var hold = item + new Vector3(0.035f, -0.045f, 0.05f);
            var fwdC = new Vector3(-0.15f, 0.55f, -1).Normalized();
            var rxC = Vector3.Right.Rotated(fwdC, Mathf.DegToRad(GripRoll));
            var lxC = Vector3.Right.Rotated(fwdC, Mathf.DegToRad(SupportRoll));
            var lPos = new Vector3(-0.22f, -0.55f, -0.3f);
            return (toArms * hold, toArms * lPos, toArms.Basis * fwdC, toArms.Basis * rxC, toArms.Basis * lxC, true, toArms.Basis * fwdC);
        }
        if (Mantling)
        {
            // Climbing / vaulting: both palms flat on the top of the wall, fingers forward; the hands stay planted
            // in the world while the body moves over them, and drop out of view as it lands.
            Humanoid.HandTargets.FistAmount = 0.1f;
            var toCam = Camera.GlobalTransform.AffineInverse();
            var fwdW = new Vector3(_mC.X - _mA.X, 0, _mC.Z - _mA.Z).Normalized();
            var rightW = fwdW.Cross(Vector3.Up).Normalized();
            // Kept in the lower part of the view (the real ledge is under the chin, out of the camera's sight):
            // the palms land ahead, slide back under the body as it goes over, then drop away for the landing.
            var ph = Mathf.Clamp(_mantleT, 0, 1);
            var drop = Mathf.SmoothStep(0, 1, Mathf.Clamp((ph - 0.72f) / 0.28f, 0, 1));
            var land = Mathf.SmoothStep(0, 1, Mathf.Clamp(ph / 0.15f, 0, 1));
            var rW = new Vector3(0.2f, -0.3f - 0.14f * ph - 0.4f * drop + 0.08f * (1 - land), -0.52f + 0.2f * ph);
            var lW = rW with { X = -0.2f };
            var dirC = toCam.Basis * (fwdW + Vector3.Down * 0.35f).Normalized();
            var rxM = toCam.Basis * -rightW;
            return (toArms * rW, toArms * lW, toArms.Basis * dirC, toArms.Basis * rxM, toArms.Basis * rxM, true, toArms.Basis * dirC);
        }
        if (look is null || !_viewModel.Visible)
        {
            Humanoid.HandTargets.FistAmount = 1;
            // Fists up in a loose guard, swinging with the steps.
            var swingR = Mathf.Sin(_stepPhase) * 0.05f;
            var punch = Mathf.Sin(_swing * Mathf.Pi) * 0.22f;
            var r = toArms * new Vector3(0.2f, -0.24f + swingR * 0.4f, -0.36f - punch + swingR);
            var l = toArms * new Vector3(-0.21f, -0.25f - swingR * 0.4f, -0.34f - swingR);
            // Same hand roll as the pistol grip: knuckle row upright, palms facing each other.
            var fwd = new Vector3(0, 0.35f, -1).Normalized();
            var rxF = Vector3.Right.Rotated(fwd, Mathf.DegToRad(GripRoll));
            var lxF = Vector3.Right.Rotated(fwd, Mathf.DegToRad(SupportRoll));
            return (r, l, toArms.Basis * fwd, toArms.Basis * rxF, toArms.Basis * lxF, true, toArms.Basis * fwd);
        }
        Humanoid.HandTargets.FistAmount = 0;
        var gun = _viewModel.Transform * _viewMesh.Transform;
        var dir = (gun.Basis * Vector3.Right).Normalized();
        var up = (gun.Basis * Vector3.Up).Normalized();
        var side = up.Cross(dir).Normalized() * -1;   // to the gun's right
        var grip = gun.Origin + dir * look.GripShift.X + up * look.GripShift.Y + side * look.GripShift.Z;
        var twoHands = !_melee;
        // Reload: the support hand leaves the gun, pulls the empty magazine from the well, goes down to the vest
        // for a fresh one and seats it, then returns to its place.
        Vector3 ReloadHand(Vector3 rest, Vector3 well)
        {
            _gunCam = gun; _gunDir = dir; _gunUp = up;
            if (_reloadT >= 1) { _reloadHand = rest; return rest; }
            var pouch = new Vector3(-0.2f, -0.62f, -0.28f);
            var t = _reloadT;
            static float Seg(float t, float a, float b) => Mathf.SmoothStep(0, 1, Mathf.Clamp((t - a) / (b - a), 0, 1));
            Vector3 p;
            var style = ReloadStyleOf(_weaponId);
            if (style == 1)
            {
                // Pump shotgun: shell after shell from the belt into the loading port under the receiver.
                var port = grip + dir * 0.13f - up * 0.075f;
                p = rest.Lerp(pouch, Seg(t, 0.06f, 0.14f));
                const int n = 4;
                for (var k = 0; k < n; k++)
                {
                    var a0 = 0.14f + k * 0.17f;
                    p = p.Lerp(port - up * 0.03f, Seg(t, a0, a0 + 0.07f));
                    p = p.Lerp(port, Seg(t, a0 + 0.07f, a0 + 0.1f));
                    if (k < n - 1) p = p.Lerp(pouch, Seg(t, a0 + 0.11f, a0 + 0.17f));
                }
                p = p.Lerp(rest, Seg(t, 0.84f, 0.95f));
            }
            else if (style == 2)
            {
                // Bolt-action: bolt open, a stripper clip from the pouch pressed down into the top of the action.
                // The wrist stays to the left and above; the fingers reach over the receiver, palm down.
                var top = grip + dir * 0.03f + up * 0.085f - side * 0.105f;
                p = rest.Lerp(pouch, Seg(t, 0.12f, 0.3f));
                p = p.Lerp(top + up * 0.05f, Seg(t, 0.34f, 0.48f));
                p = p.Lerp(top, Seg(t, 0.52f, 0.66f));
                p = p.Lerp(rest, Seg(t, 0.72f, 0.88f));
            }
            else
            {
                // The real magazine: the hand closes on its lower half, pulls it down and lets it fall, fetches a
                // fresh one from the vest, lines it up under the well and seats it.
                var look = WeaponModels.For(_weaponId);
                if (look is not null && WeaponModels.MagMesh(look) is { } magMesh)
                {
                    var box = magMesh.GetAabb();
                    _magCentre = box.GetCenter();
                    _magHeight = box.Size.Y * gun.Basis.Scale.Y;
                    well = gun * _magCentre - up * _magHeight * 0.45f - side * 0.018f - dir * 0.02f;
                }
                p = rest.Lerp(well, Seg(t, 0.1f, 0.22f));
                p = p.Lerp(well - up * 0.14f, Seg(t, 0.22f, 0.3f));        // pull the empty one out (it drops)
                p = p.Lerp(pouch, Seg(t, 0.32f, 0.44f));
                p = p.Lerp(well - up * 0.14f, Seg(t, 0.46f, 0.56f));       // fresh magazine lined up under the well
                p = p.Lerp(well, Seg(t, 0.56f, 0.62f));                    // seated with a slap
                p = p.Lerp(rest, Seg(t, 0.7f, 0.86f));
            }
            _reloadHand = p;
            _reloadWell = well;
            return p;
        }
        if (look.TwoHanded)
        {
            // Rifles: wrist behind the pistol grip, the other hand under the handguard.
            var w = grip - dir * 0.075f - up * 0.035f + side * 0.01f;
            var stroke = 1 - _cycleT;
            var pull = _cycleT > 0 ? Mathf.SmoothStep(0.26f, 0.44f, stroke) * (1 - Mathf.SmoothStep(0.56f, 0.72f, stroke)) : 0;
            if (_cycleT > 0 && _cycle == Cycle.Bolt)
            {
                // Hand off the grip to the bolt handle, up, back, forward, down, and home.
                var on = Mathf.SmoothStep(0.04f, 0.2f, stroke) * (1 - Mathf.SmoothStep(0.8f, 0.97f, stroke));
                var knob = grip - dir * 0.035f - up * 0.012f + side * 0.05f;
                w = w.Lerp(knob + up * 0.02f * Mathf.SmoothStep(0.16f, 0.28f, stroke) * (1 - Mathf.SmoothStep(0.7f, 0.82f, stroke)) - dir * 0.085f * pull, on);
            }
            else if (_cycleT > 0 && _cycle == Cycle.Lever) w += dir * 0.05f * pull - up * 0.075f * pull;
            // Support hand: the wrist under the left edge of the handguard, fingers across under it towards the right
            // and slightly forward, palm up, so they curl up round its far side (thumb along the near side).
            var s = gun * new Vector3(look.Support.X, look.Support.Y, 0) - side * SupportSide - up * SupportDrop;
            if (_cycleT > 0 && _cycle == Cycle.Pump) s -= dir * 0.085f * pull;
            s = ReloadHand(s, grip + dir * 0.11f - up * 0.13f);
            var across = (side * SupportAcross + dir * (1 - SupportAcross) + up * 0.15f).Normalized();
            var lxR = up.Cross(across).Normalized() * SupportSign;
            if (_reloadT < 1)
            {
                // Holding a magazine: fingers up its front edge, palm against its left side.
                var k = Mathf.SmoothStep(0, 1, Mathf.Clamp(_reloadT / 0.1f, 0, 1)) * (1 - Mathf.SmoothStep(0, 1, Mathf.Clamp((_reloadT - 0.7f) / 0.15f, 0, 1)));
                if (ReloadStyleOf(_weaponId) == 2)
                {
                    // Pressing a clip down from above: fingers over the action, palm down.
                    var over = (side * 0.72f + dir * 0.45f - up * 0.42f).Normalized();
                    across = across.Lerp(over, k).Normalized();
                    var flat = -up.Cross(over).Normalized() * SupportSign;
                    lxR = (k < 0.5f ? lxR : flat).Normalized();
                }
                else
                {
                    across = across.Lerp((up * 0.85f + dir * 0.35f).Normalized(), k).Normalized();
                    lxR = lxR.Lerp(side * SupportSign, k).Normalized();
                }
            }
            return (toArms * w, toArms * s, toArms.Basis * dir, toArms.Basis * -up, toArms.Basis * lxR, twoHands, toArms.Basis * across);
        }
        // Pistols and blades: the hand stands up along the grip (wrist under and behind it, knuckles forward and up),
        // palm on the grip's right side, fingers closing round its front. The other hand cups it from below-left.
        var tilt = Mathf.DegToRad(GripTilt);
        var along = (dir * Mathf.Cos(tilt) + up * Mathf.Sin(tilt)).Normalized();

        // Measured on the service pistol: the grip runs about f -0.045..0, u -0.06..0.045 from the gun origin.
        var wrist = grip + dir * GripOffset.X + up * GripOffset.Y + side * GripOffset.Z;
        var support = grip + dir * SupportOffset.X + up * SupportOffset.Y + side * SupportOffset.Z;
        support = ReloadHand(support, grip - up * 0.13f - dir * 0.02f);
        var rx = side.Rotated(along, Mathf.DegToRad(GripRoll));
        var lx = side.Rotated(along, Mathf.DegToRad(SupportRoll));
        return (toArms * wrist, toArms * support, toArms.Basis * along, toArms.Basis * rx, toArms.Basis * lx, twoHands, toArms.Basis * along);
    }

    /// <summary>Test hook: where the gun's grip is (centre of the lower-back vertices), in the gun frame (forward, up, right) from its origin.</summary>
    public string DebugGripInfo()
    {
        if (_viewMesh.Mesh is not { } mesh) return "no mesh";
        var aabb = mesh.GetAabb();
        var pts = new System.Collections.Generic.List<Vector3>();
        for (var s = 0; s < mesh.GetSurfaceCount(); s++)
            foreach (var v in (Vector3[])mesh.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex]) pts.Add(v);
        var gun = _viewModel.Transform * _viewMesh.Transform;
        var dir = (gun.Basis * Vector3.Right).Normalized();
        var up = (gun.Basis * Vector3.Up).Normalized();
        var side = up.Cross(dir).Normalized() * -1;
        var local = pts.ConvertAll(p => gun * p - gun.Origin);
        float F(Vector3 p) => p.Dot(dir);
        float U(Vector3 p) => p.Dot(up);
        float S(Vector3 p) => p.Dot(side);
        float minU = float.MaxValue, maxU = float.MinValue, minF = float.MaxValue, maxF = float.MinValue;
        foreach (var p in local) { minU = Mathf.Min(minU, U(p)); maxU = Mathf.Max(maxU, U(p)); minF = Mathf.Min(minF, F(p)); maxF = Mathf.Max(maxF, F(p)); }
        var low = local.FindAll(p => U(p) < minU + (maxU - minU) * 0.45f);
        var c = Vector3.Zero; foreach (var p in low) c += new Vector3(F(p), U(p), S(p)); c /= Mathf.Max(1, low.Count);
        float gMinF = float.MaxValue, gMaxF = float.MinValue; foreach (var p in low) { gMinF = Mathf.Min(gMinF, F(p)); gMaxF = Mathf.Max(gMaxF, F(p)); }
        return $"aabb={aabb} fwd=[{minF:0.000},{maxF:0.000}] up=[{minU:0.000},{maxU:0.000}] gripCentre(f,u,s)={c} gripFwd=[{gMinF:0.000},{gMaxF:0.000}] n={low.Count}";
    }

    /// <summary>Test hook: how far the solved left hand ended from its target (m), and the left shoulder's distance to it.</summary>
    public string DebugSupportReach()
    {
        if (_arms is null || ArmTargets() is not { } t) return "no arms";
        var toCam = Camera.GlobalTransform.AffineInverse();
        var target = _arms.Transform * t.Left;
        var hand = Humanoid.HandTargets.Solved.TryGetValue("LeftHand", out var w) ? toCam * w : Vector3.Zero;
        var sh = Humanoid.HandTargets.Solved.TryGetValue("LeftArm", out var s) ? toCam * s : Vector3.Zero;
        var gun = _viewModel.Transform * _viewMesh.Transform;
        var aabb = _viewMesh.Mesh?.GetAabb() ?? default;
        var centre = gun * aabb.GetCenter();
        return $"miss={hand.DistanceTo(target):0.000} shoulderToTarget={sh.DistanceTo(target):0.000} target={target} hand={hand} gunOrigin={gun.Origin} meshCentre={centre} aabb={aabb} vm={_viewModel.Position} scale={_viewMesh.Scale}";
    }

    /// <summary>Test hook: hand bones relative to the gun origin, in the gun frame (forward, up, right).</summary>
    public string DebugHandInfo()
    {
        if (_arms is null) return "no arms";
        var gun = _viewModel.Transform * _viewMesh.Transform;
        var dir = (gun.Basis * Vector3.Right).Normalized();
        var up = (gun.Basis * Vector3.Up).Normalized();
        var side = up.Cross(dir).Normalized() * -1;
        var toCam = Camera.GlobalTransform.AffineInverse();
        string P(string bone)
        {
            if (!Humanoid.HandTargets.Solved.TryGetValue(bone, out var w)) return bone + "=?";
            var p = toCam * w - gun.Origin;
            return $"{bone}=({p.Dot(dir):0.000},{p.Dot(up):0.000},{p.Dot(side):0.000})";
        }
        return string.Join(" ", new[] { "RightForeArm", "RightHand", "RightHandIndex1", "RightHandMiddle1", "RightHandPinky1", "RightHandMiddle3", "RightHandThumb2", "LeftHand", "LeftHandMiddle1", "LeftHandMiddle3", "LeftHandIndex1", "LeftHandPinky1", "LeftHandThumb2" }.Select(P));
    }

    /// <summary>One-handed grip: how far the hand leans up from the barrel line (degrees) and where the grip's middle is
    /// relative to the gun origin (forward, up, right).</summary>
    public static float GripTilt = 10f, GripRoll = 270f, SupportRoll = 90f;
    /// <summary>Long-gun support hand: sign of its palm axis, how far the fingers turn across the gun (0 = along it,
    /// 1 = straight across), and the wrist's offset left of and below the measured point.</summary>
    public static float SupportSign = 1f, SupportAcross = 0.85f, SupportSide = -0.03f, SupportDrop = 0.045f;
    public static Vector3 GripOffset = new(-0.085f, -0.015f, 0.03f), SupportOffset = new(-0.085f, -0.055f, -0.045f);

    /// <summary>Where shots leave from: the camera in first person (so they go exactly down the crosshair whether
    /// standing, crouched or prone), the head in third person.</summary>
    public Vector3 ShotOrigin => ThirdPerson ? _head.GlobalPosition : Camera.GlobalPosition;

    /// <summary>Where the crosshair points: ray from the camera into the world.</summary>
    public Vector3 AimPoint(float range)
    {
        var from = Camera.GlobalPosition;
        var forward = -Camera.GlobalTransform.Basis.Z;
        var q = PhysicsRayQueryParameters3D.Create(from, from + forward * range, 1);
        q.Exclude = [GetRid()];
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(q);
        return hit.Count > 0 ? (Vector3)hit["position"] : from + forward * range;
    }

    void Fly(float dt)
    {
        var canMove = InputEnabled && Alive && Input.MouseMode == Input.MouseModeEnum.Captured;
        var dir = Vector3.Zero;
        if (canMove)
        {
            var input = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
            var look = _head.GlobalTransform.Basis;
            dir = look * new Vector3(input.X, 0, input.Y);
            if (Input.IsActionPressed("jump")) dir += Vector3.Up;
            if (Input.IsActionPressed("crouch")) dir += Vector3.Down;
        }
        var speed = canMove && Input.IsActionPressed("sprint") ? 60f : 18f;
        Velocity = Velocity.Lerp(dir.LimitLength(1) * speed, Mathf.Min(1, dt * 8));
        GlobalPosition += Velocity * dt;
        _head.Rotation = new Vector3(_pitch, 0, 0);
        _head.Position = _head.Position with { Y = Mathf.Lerp(_head.Position.Y, EyeHeight, dt * 10) };
        _body.Speed = 0;
        _body.Airborne = true;
        _sendTimer -= dt;
        if (_sendTimer <= 0)
        {
            _sendTimer = 0.05f;
            SendMove?.Invoke(GlobalPosition, Rotation.Y, _pitch, 16);
        }
    }

    Node3D? _seat;
    /// <summary>Driver's seat of the car being driven (null on foot): the player rides along, hidden, and cannot act.</summary>
    public Node3D? Seat
    {
        get => _seat;
        set
        {
            _seat = value;
            _shape.Disabled = value is not null;
            if (value is not null) { _body.Visible = false; _viewModel.Visible = false; if (_arms is not null) _arms.Visible = false; }
            else { ApplyView(); Camera.MakeCurrent(); }
        }
    }

    void Ride(float dt)
    {
        if (_seat is null || !IsInstanceValid(_seat)) { Seat = null; return; }
        GlobalPosition = _seat.GlobalPosition;
        Velocity = Vector3.Zero;
        _body.Speed = 0;
        _sendTimer -= dt;
        if (_sendTimer <= 0)
        {
            _sendTimer = 0.05f;
            SendMove?.Invoke(GlobalPosition, _seat.GlobalRotation.Y, 0, 2);
        }
    }

    public void Teleport(Vector3 pos)
    {
        if (Mantling) { _mantleT = -1; _mantleTilt = 0; _shape.Disabled = false; }
        GlobalPosition = pos;
        Velocity = Vector3.Zero;
        _lastStepPos = pos;
    }

    /// <summary>Test hook: face the given yaw and try to climb what is in front.</summary>
    public bool DebugMantle() => TryMantle();
}
