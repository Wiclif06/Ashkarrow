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
    const float Gravity = 18f, JumpVelocity = 5.4f, WalkSpeed = 3.3f, SprintSpeed = 6.4f, CrouchSpeed = 1.7f, ProneSpeed = 0.75f, FracturedSpeed = 1.8f;
    const float EyeHeight = 1.6f, CrouchEye = 1.05f, ProneEye = 0.38f;
    /// <summary>Holding the crouch key this long lies down instead of crouching.</summary>
    const float ProneHold = 0.35f;

    public enum Stance { Stand, Crouch, Prone }

    public Camera3D Camera { get; private set; } = null!;
    Node3D _head = null!;
    SpringArm3D _arm = null!;
    Humanoid _body = null!;
    string _pendingOutfit = "";

    /// <summary>Worn clothing on the third-person body.</summary>
    public void SetOutfit(string look) { _pendingOutfit = look; _body?.SetOutfit(look); _arms?.SetOutfit(look); }
    public string Model { get; set; } = Survivors.Default;
    Node3D _viewModel = null!;
    OmniLight3D _muzzle = null!;
    float _pitch, _recoil, _sendTimer, _stepDist, _muzzleT, _shake;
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
            CollisionMask = value ? 0u : 1u;
            Velocity = Vector3.Zero;
            if (value) SetPose(Stance.Stand);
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
    public bool Alive { get; set; } = true;
    public float MouseSensitivity { get; set; } = 0.0024f;
    public System.Action<Vector3, float, float, int>? SendMove;

    public Vector3 Eye => GlobalPosition + Vector3.Up * EyeHeight;
    public float Yaw => Rotation.Y;
    public float Pitch => _pitch;

    public override void _Ready()
    {
        CollisionLayer = Layer;
        CollisionMask = 1;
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

    /// <summary>Right mouse button held with a firearm (set by the client every frame).</summary>
    public bool Aiming { get; set; }
    bool _canAds;
    string _weaponId = "";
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
            Sfx.Play2D(this, "click", -10, 0.8f);
        }
        _viewModel.Visible = !ThirdPerson && _viewMesh.Mesh is not null;
        if (look is null) _canAds = false;
        _body.SetHeld(weaponId);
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
        if (e.IsActionPressed("toggle_view")) ToggleView();
    }

    public void ToggleView()
    {
        if (Perspective == "FirstPersonOnly") ThirdPerson = false;
        else if (Perspective == "ThirdPersonOnly") ThirdPerson = true;
        else ThirdPerson = !ThirdPerson;
        ApplyView();
    }

    public void ApplyView()
    {
        if (Perspective == "FirstPersonOnly") ThirdPerson = false;
        if (Perspective == "ThirdPersonOnly") ThirdPerson = true;
        _arm.SpringLength = ThirdPerson ? 2.6f : 0f;
        _arm.Position = ThirdPerson ? new Vector3(0.55f, 0.2f, 0) : Vector3.Zero;
        _body.Visible = ThirdPerson;
        _viewModel.Visible = !ThirdPerson && _viewMesh.Mesh is not null;
        if (_arms is not null) _arms.Visible = !ThirdPerson;
    }

    public void Kick(float recoil)
    {
        _recoil += recoil * 0.012f;
        _muzzleT = 0.05f;
    }

    public void Shake(float amount) => _shake = Mathf.Max(_shake, amount);

    public override void _PhysicsProcess(double delta)
    {
        var dt = (float)delta;
        if (_noclip) { Fly(dt); return; }
        var v = Velocity;
        if (!IsOnFloor()) v.Y -= Gravity * dt;

        var input = Vector2.Zero;
        var canMove = InputEnabled && Alive && Input.MouseMode == Input.MouseModeEnum.Captured;
        if (canMove)
        {
            input = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
            if (Input.IsActionJustPressed("jump") && IsOnFloor())
            {
                // Space gets up first; jumping only from standing.
                if (Pose != Stance.Stand) SetPose(Stance.Stand);
                else if (!LegFracture) v.Y = JumpVelocity;
            }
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
        var accel = IsOnFloor() ? 12f : 3f;
        v.X = Mathf.MoveToward(v.X, dir.X * speed, accel * speed * dt);
        v.Z = Mathf.MoveToward(v.Z, dir.Z * speed, accel * speed * dt);
        Velocity = v;
        MoveAndSlide();

        // Camera: pitch + recoil recovery + crouch height + shake.
        _recoil = Mathf.MoveToward(_recoil, 0, dt * 0.35f);
        _shake = Mathf.MoveToward(_shake, 0, dt * 2f);
        var shake = new Vector3((float)GD.RandRange(-1, 1), (float)GD.RandRange(-1, 1), 0) * _shake * 0.02f;
        _head.Rotation = new Vector3(_pitch + _recoil, 0, 0) + shake;
        var eye = Pose switch { Stance.Prone => ProneEye, Stance.Crouch => CrouchEye, _ => EyeHeight };
        _head.Position = _head.Position with { Y = Mathf.Lerp(_head.Position.Y, eye, dt * (Pose == Stance.Prone || _head.Position.Y < CrouchEye - 0.05f ? 4.5f : 10f)) };
        var horizontal = new Vector2(Velocity.X, Velocity.Z).Length();
        _body.Speed = horizontal;
        _body.Crouching = Crouching;
        _body.Prone = Prone;
        _body.Airborne = !IsOnFloor() && Velocity.Y > -12;
        _stepPhase += dt * (horizontal < 0.2f ? 0 : Sprinting ? 13.5f : Prone ? 5f : 9.5f);
        var moveK = Mathf.Clamp(horizontal / (Sprinting ? 6f : 3.3f), 0, 1);
        var bob = IsOnFloor() ? Mathf.Abs(Mathf.Sin(_stepPhase)) * moveK * (Sprinting ? 0.03f : 0.016f) : 0;
        var sway = IsOnFloor() ? Mathf.Sin(_stepPhase) * moveK * (Sprinting ? 0.028f : 0.012f) : 0;
        // Running with a weapon: it swings down and across the chest; back up when the run ends or to aim.
        _sprintPose = Mathf.MoveToward(_sprintPose, Sprinting && !Aiming && moveK > 0.5f ? 1f : 0f, dt * 5f);
        var sp = Mathf.SmoothStep(0, 1, _sprintPose);
        _swing = Mathf.MoveToward(_swing, 0, dt * (_melee ? 2.3f : 4.5f));
        UpdateConsume(dt);
        _draw = Mathf.MoveToward(_draw, 0, dt * 2.8f);
        var s = Mathf.Sin(_swing * Mathf.Pi);   // 0 → 1 → 0 over the swing
        var d = _draw * _draw;                   // draw: comes up from below the screen, tilted, and settles
        // Aim down the sights: the gun slides to the screen centre, sway and bob shrink.
        _ads = Mathf.MoveToward(_ads, Aiming && _canAds && Alive ? 1f : 0f, dt * 6f);
        var a = Mathf.SmoothStep(0, 1, _ads);
        var basePos = _hip.Lerp(_adsPos, a);
        bob *= 1 - 0.85f * a;
        sway *= 1 - 0.85f * a;
        var (slashPos, slashRot) = _melee && _swing > 0 ? SlashPose(1 - _swing) : (new Vector3(-0.18f * s, 0.06f * s, -0.12f * s), new Vector3(-0.6f * s, 0.5f * s, 0.9f * s));
        var lowered = _body.Consume;   // weapon dips out of view while eating / drinking
        _viewModel.Position = basePos + slashPos + new Vector3(0.05f * d + sway - 0.07f * sp, -bob - 0.28f * d - 0.04f * sp - 0.45f * lowered, _recoil * (0.6f - 0.35f * a) + 0.05f * d + 0.05f * sp);
        _viewModel.Rotation = slashRot + new Vector3(_recoil * (2f - 1.2f * a) - 0.9f * d - 0.45f * sp - 0.6f * lowered, 0.85f * sp + sway * 2f, 0.5f * d + 0.35f * sp);
        // Third person: over-the-shoulder close-up while aiming.
        if (ThirdPerson)
        {
            _arm.SpringLength = Mathf.Lerp(2.6f, 1.25f, a);
            _arm.Position = new Vector3(Mathf.Lerp(0.55f, 0.62f, a), Mathf.Lerp(0.2f, 0.1f, a), 0);
        }
        _body.Aiming = a;
        _body.AimPitch = _pitch + _recoil;
        _muzzleT -= dt;
        _muzzle.LightEnergy = _muzzleT > 0 ? 3.5f : 0;

        // Footsteps.
        if (IsOnFloor())
        {
            _stepDist += GlobalPosition.DistanceTo(_lastStepPos);
            if (_stepDist > (Sprinting ? 2.4f : 1.7f))
            {
                _stepDist = 0;
                Sfx.PlayAt(GetParent(), "step", GlobalPosition, Prone ? -20 : Crouching ? -16 : Sprinting ? -4 : -9, (float)GD.RandRange(0.85, 1.15), 25);
            }
        }
        _lastStepPos = GlobalPosition;

        // Report to server at 20 Hz.
        _sendTimer -= dt;
        if (_sendTimer <= 0 && Alive)
        {
            _sendTimer = 0.05f;
            SendMove?.Invoke(GlobalPosition, Rotation.Y, _pitch, (Sprinting ? 1 : 0) | (Crouching ? 2 : 0) | (_ads > 0.5f ? 4 : 0) | (Prone ? 8 : 0) | (IsOnFloor() ? 0 : 16));
        }
    }

    float _stepPhase, _sprintPose;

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
        Sfx.PlayAt(GetParent(), "step", GlobalPosition, -14, 0.7f, 15);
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
    float _armsEye = 1.62f;

    void BuildArms()
    {
        _arms = Humanoid.Create(HumanoidStyle.Survivor, Model);
        Camera.AddChild(_arms);
        _arms.MakeFirstPersonArms(ArmTargets);
        _arms.SetOutfit(_pendingOutfit);
        _arms.Visible = !ThirdPerson;
        Callable.From(() => { if (_arms is not null && IsInstanceValid(_arms)) _armsEye = _arms.EyeHeight(); }).CallDeferred();
    }

    /// <summary>
    /// Where the first-person hands go, in the arms' own space: on the view-model gun (right hand on the grip, left on
    /// the handguard or wrapped around the pistol grip), a raised guard for fists, one hand for blades.
    /// </summary>
    (Vector3 Right, Vector3 Left, Vector3 Dir, Vector3 RightX, Vector3 LeftX, bool LeftHand)? ArmTargets()
    {
        if (_arms is null) return null;
        // The arms' origin (feet) sits under the eye, a little forward so the hands reach the gun.
        _arms.Position = new Vector3(0, -_armsEye, -0.1f);
        var toArms = _arms.Transform.AffineInverse();
        var look = WeaponModels.For(_weaponId);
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
            return (toArms * hold, toArms * lPos, toArms.Basis * fwdC, toArms.Basis * rxC, toArms.Basis * lxC, true);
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
            return (r, l, toArms.Basis * fwd, toArms.Basis * rxF, toArms.Basis * lxF, true);
        }
        Humanoid.HandTargets.FistAmount = 0;
        var gun = _viewModel.Transform * _viewMesh.Transform;
        var dir = (gun.Basis * Vector3.Right).Normalized();
        var up = (gun.Basis * Vector3.Up).Normalized();
        var side = up.Cross(dir).Normalized() * -1;   // to the gun's right
        var grip = gun.Origin + dir * look.GripShift.X + up * look.GripShift.Y + side * look.GripShift.Z;
        var twoHands = !_melee;
        if (look.TwoHanded)
        {
            // Rifles: wrist behind the pistol grip, the other hand under the handguard.
            var w = grip - dir * 0.075f - up * 0.035f + side * 0.01f;
            var s = grip + dir * Mathf.Min(0.32f, look.Length * 0.36f) - up * 0.06f - side * 0.02f;
            return (toArms * w, toArms * s, toArms.Basis * dir, toArms.Basis * -up, toArms.Basis * up, twoHands);
        }
        // Pistols and blades: the hand stands up along the grip (wrist under and behind it, knuckles forward and up),
        // palm on the grip's right side, fingers closing round its front. The other hand cups it from below-left.
        var tilt = Mathf.DegToRad(GripTilt);
        var along = (dir * Mathf.Cos(tilt) + up * Mathf.Sin(tilt)).Normalized();

        // Measured on the service pistol: the grip runs about f -0.045..0, u -0.06..0.045 from the gun origin.
        var wrist = grip + dir * GripOffset.X + up * GripOffset.Y + side * GripOffset.Z;
        var support = grip + dir * SupportOffset.X + up * SupportOffset.Y + side * SupportOffset.Z;
        var rx = side.Rotated(along, Mathf.DegToRad(GripRoll));
        var lx = side.Rotated(along, Mathf.DegToRad(SupportRoll));
        return (toArms * wrist, toArms * support, toArms.Basis * along, toArms.Basis * rx, toArms.Basis * lx, twoHands);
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
    public static Vector3 GripOffset = new(-0.085f, -0.015f, 0.03f), SupportOffset = new(-0.085f, -0.055f, -0.045f);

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

    public void Teleport(Vector3 pos)
    {
        GlobalPosition = pos;
        Velocity = Vector3.Zero;
        _lastStepPos = pos;
    }
}
