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
    const float Gravity = 18f, JumpVelocity = 5.4f, WalkSpeed = 3.3f, SprintSpeed = 6.4f, CrouchSpeed = 1.7f, FracturedSpeed = 1.8f;
    const float EyeHeight = 1.6f, CrouchEye = 1.05f;

    public Camera3D Camera { get; private set; } = null!;
    Node3D _head = null!;
    SpringArm3D _arm = null!;
    Humanoid _body = null!;
    string _pendingOutfit = "";

    /// <summary>Worn clothing on the third-person body.</summary>
    public void SetOutfit(string look) { _pendingOutfit = look; _body?.SetOutfit(look); }
    public string Model { get; set; } = Survivors.Default;
    Node3D _viewModel = null!;
    OmniLight3D _muzzle = null!;
    float _pitch, _recoil, _sendTimer, _stepDist, _muzzleT, _shake;
    Vector3 _lastStepPos;

    public bool ThirdPerson { get; private set; }
    public string Perspective { get; set; } = "FirstAndThird";
    public bool InputEnabled { get; set; } = true;
    public bool Sprinting { get; private set; }
    public bool Crouching { get; private set; }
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
        AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = 0.33f, Height = 1.8f }, Position = new Vector3(0, 0.9f, 0) });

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

    /// <summary>Test hook: tilt the camera down (radians).</summary>
    public void LookDown(float amount) => _pitch = -amount;

    /// <summary>Melee swing animation (diagonal slash).</summary>
    public void Swing() => _swing = 1f;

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
        var v = Velocity;
        if (!IsOnFloor()) v.Y -= Gravity * dt;

        var input = Vector2.Zero;
        var canMove = InputEnabled && Alive && Input.MouseMode == Input.MouseModeEnum.Captured;
        if (canMove)
        {
            input = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
            if (Input.IsActionJustPressed("jump") && IsOnFloor() && !LegFracture) v.Y = JumpVelocity;
            if (Input.IsActionJustPressed("crouch")) Crouching = !Crouching;
        }
        Sprinting = canMove && Input.IsActionPressed("sprint") && input.Y < 0 && Stamina > 5 && !LegFracture && !Crouching;
        var speed = LegFracture ? FracturedSpeed : Crouching ? CrouchSpeed : Sprinting ? SprintSpeed : WalkSpeed;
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
        _head.Position = _head.Position with { Y = Mathf.Lerp(_head.Position.Y, Crouching ? CrouchEye : EyeHeight, dt * 10) };
        var horizontal = new Vector2(Velocity.X, Velocity.Z).Length();
        _body.Speed = horizontal;
        _body.Crouching = Crouching;
        var bob = IsOnFloor() ? Mathf.Sin(Time.GetTicksMsec() * 0.011f * (Sprinting ? 1.4f : 1f)) * Mathf.Clamp(horizontal / 6f, 0, 1) * 0.02f : 0;
        _swing = Mathf.MoveToward(_swing, 0, dt * 4.5f);
        _draw = Mathf.MoveToward(_draw, 0, dt * 2.8f);
        var s = Mathf.Sin(_swing * Mathf.Pi);   // 0 → 1 → 0 over the swing
        var d = _draw * _draw;                   // draw: comes up from below the screen, tilted, and settles
        // Aim down the sights: the gun slides to the screen centre, sway and bob shrink.
        _ads = Mathf.MoveToward(_ads, Aiming && _canAds && Alive ? 1f : 0f, dt * 6f);
        var a = Mathf.SmoothStep(0, 1, _ads);
        var basePos = _hip.Lerp(_adsPos, a);
        bob *= 1 - 0.85f * a;
        _viewModel.Position = basePos + new Vector3(-0.18f * s + 0.05f * d, 0.06f * s + bob - 0.28f * d, _recoil * (0.6f - 0.35f * a) - 0.12f * s + 0.05f * d);
        _viewModel.Rotation = new Vector3(-0.6f * s + _recoil * (2f - 1.2f * a) - 0.9f * d, 0.5f * s, 0.9f * s + 0.5f * d);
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
                Sfx.PlayAt(GetParent(), "step", GlobalPosition, Crouching ? -16 : Sprinting ? -4 : -9, (float)GD.RandRange(0.85, 1.15), 25);
            }
        }
        _lastStepPos = GlobalPosition;

        // Report to server at 20 Hz.
        _sendTimer -= dt;
        if (_sendTimer <= 0 && Alive)
        {
            _sendTimer = 0.05f;
            SendMove?.Invoke(GlobalPosition, Rotation.Y, _pitch, (Sprinting ? 1 : 0) | (Crouching ? 2 : 0) | (_ads > 0.5f ? 4 : 0));
        }
    }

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

    public void Teleport(Vector3 pos)
    {
        GlobalPosition = pos;
        Velocity = Vector3.Zero;
        _lastStepPos = pos;
    }
}
