using System;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.UI;

/// <summary>Remembers the survivor picked in the menu on this computer (sent to the server when joining).</summary>
public static class CharacterChoice
{
    const string File = "user://character.cfg";

    /// <summary>The id picked on this computer, or null if the player never picked one here (the server then keeps the saved one).</summary>
    public static string? Saved
    {
        get
        {
            var cfg = new ConfigFile();
            if (cfg.Load(File) != Error.Ok) return null;
            var id = (string)cfg.GetValue("character", "model", "");
            return Survivors.IsValid(id) ? id : null;
        }
        set
        {
            var cfg = new ConfigFile();
            cfg.Load(File);
            if (value is null)
            {
                if (cfg.HasSectionKey("character", "model")) cfg.EraseSectionKey("character", "model");
                cfg.Save(File);
                return;
            }
            cfg.SetValue("character", "model", Survivors.Normalize(value));
            cfg.Save(File);
        }
    }

    /// <summary>The first and last name typed in the character creator for this login (sent when joining; the
    /// backend gives it to the account's character the first time).</summary>
    public static string? NameFor(string username)
    {
        var cfg = new ConfigFile();
        if (cfg.Load(File) != Error.Ok) return null;
        var n = (string)cfg.GetValue("names", username.ToLowerInvariant(), "");
        return n == "" ? null : n;
    }

    /// <summary>The survivor picked in the creator for this login, or null.</summary>
    public static string? ModelFor(string username)
    {
        var cfg = new ConfigFile();
        if (cfg.Load(File) != Error.Ok) return null;
        var m = (string)cfg.GetValue("models", username.ToLowerInvariant(), "");
        return Survivors.IsValid(m) ? m : null;
    }

    public static void SetModel(string username, string model)
    {
        var cfg = new ConfigFile();
        cfg.Load(File);
        cfg.SetValue("models", username.ToLowerInvariant(), Survivors.Normalize(model));
        cfg.Save(File);
    }

    public static void SetName(string username, string fullName)
    {
        var cfg = new ConfigFile();
        cfg.Load(File);
        cfg.SetValue("names", username.ToLowerInvariant(), fullName);
        cfg.Save(File);
    }
}

/// <summary>
/// Full-screen menu backdrop: the selected survivor stands under a soft key light on the right of the screen, in a
/// dark, foggy space with drifting ash. After login a small picker (arrows, name, description, dots) sits under the
/// character to browse the 8 survivors.
/// </summary>
public partial class CharacterSelect : Control
{
    public Action<string>? OnChosen;

    SubViewport _viewport = null!;
    Node3D _turntable = null!;
    Humanoid? _preview;
    Label _name = null!, _desc = null!;
    HBoxContainer _dots = null!;
    Control _picker = null!;
    string _selected = Survivors.Default;
    double _t;

    public string Selected => _selected;

    /// <summary>Shows the survivor browser (only after login).</summary>
    public bool PickerVisible { get => _picker.Visible; set => _picker.Visible = value; }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        MouseFilter = MouseFilterEnum.Ignore;

        var frame = new SubViewportContainer { Stretch = true, MouseFilter = MouseFilterEnum.Ignore };
        frame.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(frame);
        _viewport = new SubViewport { OwnWorld3D = true, TransparentBg = true, Msaa3D = Viewport.Msaa.Msaa4X, Size = new Vector2I(1600, 900) };
        frame.AddChild(_viewport);
        BuildStage();

        // Picker under the character (right part of the screen).
        _picker = new VBoxContainer { Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        _picker.SetAnchorsPreset(LayoutPreset.BottomRight, true);
        _picker.AnchorLeft = 0.56f; _picker.AnchorRight = 0.92f;
        _picker.OffsetLeft = 0; _picker.OffsetRight = 0; _picker.OffsetTop = -120; _picker.OffsetBottom = -34;
        ((VBoxContainer)_picker).AddThemeConstantOverride("separation", 4);
        AddChild(_picker);
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 26);
        _picker.AddChild(row);
        row.AddChild(Arrow("‹", -1));
        _name = Ui.Label("", 30, Ui.Text, HorizontalAlignment.Center);
        _name.CustomMinimumSize = new Vector2(260, 0);
        _name.AddThemeConstantOverride("outline_size", 0);
        row.AddChild(_name);
        row.AddChild(Arrow("›", 1));
        _desc = Ui.Label("", 13, Ui.Muted, HorizontalAlignment.Center);
        _picker.AddChild(_desc);
        _dots = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        _dots.AddThemeConstantOverride("separation", 8);
        _picker.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6), MouseFilter = MouseFilterEnum.Ignore });
        _picker.AddChild(_dots);
        for (var i = 0; i < Survivors.All.Length; i++)
        {
            var id = Survivors.All[i].Id;
            var dot = new Button { CustomMinimumSize = new Vector2(i == 0 ? 10 : 10, 10), FocusMode = FocusModeEnum.None, TooltipText = Survivors.All[i].Name, Flat = true };
            dot.Pressed += () => Select(id, notify: true);
            _dots.AddChild(dot);
        }

        Select(CharacterChoice.Saved ?? Survivors.Default, notify: false);
    }

    Button Arrow(string glyph, int step)
    {
        var b = new Button { Text = glyph, Flat = true, FocusMode = FocusModeEnum.None, CustomMinimumSize = new Vector2(44, 44) };
        b.AddThemeFontSizeOverride("font_size", 34);
        b.AddThemeColorOverride("font_color", Ui.Muted);
        b.AddThemeColorOverride("font_hover_color", Ui.Accent);
        b.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        b.AddThemeStyleboxOverride("hover", new StyleBoxEmpty());
        b.AddThemeStyleboxOverride("pressed", new StyleBoxEmpty());
        b.Pressed += () =>
        {
            var all = Survivors.All;
            var i = Array.FindIndex(all, e => e.Id == _selected);
            Select(all[(i + step + all.Length) % all.Length].Id, notify: true);
        };
        return b;
    }

    void BuildStage()
    {
        var sky = new Gradient { Offsets = [0f, 1f], Colors = [new Color(0.10f, 0.11f, 0.11f), new Color(0.02f, 0.022f, 0.022f)] };
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.035f, 0.038f, 0.04f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color(0.45f, 0.50f, 0.55f), AmbientLightEnergy = 0.35f,
            TonemapMode = Godot.Environment.ToneMapper.Agx, TonemapExposure = 1.05f,
            FogEnabled = false, FogLightColor = new Color(0.07f, 0.075f, 0.08f), FogDensity = 0.16f, FogSkyAffect = 0,
            GlowEnabled = true, GlowIntensity = 0.4f, GlowBloom = 0.05f,
            SsaoEnabled = true,
        };
        _ = sky;
        _viewport.AddChild(new WorldEnvironment { Environment = env });

        // Key light: warm, from the front-left and above, with soft shadows; cold rim from behind.
        var key = new SpotLight3D { LightEnergy = 9f, SpotRange = 9, SpotAngle = 26, SpotAngleAttenuation = 1.4f, ShadowEnabled = true, LightColor = new Color(1f, 0.88f, 0.74f) };
        key.Position = new Vector3(-1.6f, 4.2f, 3.0f);
        _viewport.AddChild(key);
        key.LookAtFromPosition(key.Position, new Vector3(0, 0.9f, 0));
        var rim = new SpotLight3D { LightEnergy = 6f, SpotRange = 8, SpotAngle = 30, LightColor = new Color(0.55f, 0.68f, 0.95f) };
        rim.Position = new Vector3(1.8f, 3.0f, -2.6f);
        _viewport.AddChild(rim);
        rim.LookAtFromPosition(rim.Position, new Vector3(0, 1.2f, 0));
        var fill = new OmniLight3D { LightEnergy = 0.5f, OmniRange = 6, LightColor = new Color(0.8f, 0.6f, 0.45f), Position = new Vector3(-2.5f, 1.0f, 2.0f) };
        _viewport.AddChild(fill);

        // The world photo shows through the transparent viewport: the survivor stands on a soft pool of shadow.
        var floorMat = new StandardMaterial3D
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoColor = new Color(0.02f, 0.02f, 0.02f, 0.85f), Roughness = 1,
            AlbedoTexture = new GradientTexture2D { Gradient = new Gradient { Offsets = [0f, 0.6f, 1f], Colors = [Colors.White, new Color(1, 1, 1, 0.5f), new Color(1, 1, 1, 0)] }, Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1f, 0.5f), Width = 128, Height = 128 },
        };
        var floor = new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(4.5f, 4.5f) }, MaterialOverride = floorMat, Position = new Vector3(0, 0.002f, 0) };
        _viewport.AddChild(floor);

        // Drifting ash.
        var ashMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(0.85f, 0.82f, 0.78f, 0.35f), BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled,
            AlbedoTexture = new GradientTexture2D { Gradient = new Gradient { Offsets = [0f, 1f], Colors = [Colors.White, new Color(1, 1, 1, 0)] }, Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1f, 0.5f), Width = 32, Height = 32 },
        };
        var ash = new CpuParticles3D
        {
            Amount = 220, Lifetime = 9, Preprocess = 9, Mesh = new QuadMesh { Size = new Vector2(0.008f, 0.008f), Material = ashMat },
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(4, 2.2f, 1.6f),
            Direction = new Vector3(0.3f, -1, 0), Spread = 25, InitialVelocityMin = 0.05f, InitialVelocityMax = 0.18f, Gravity = new Vector3(0.04f, -0.02f, 0),
            ScaleAmountMin = 0.5f, ScaleAmountMax = 1.4f, Position = new Vector3(-0.6f, 1.6f, -0.4f),
        };
        _viewport.AddChild(ash);

        _turntable = new Node3D { RotationDegrees = new Vector3(0, 180, 0) };   // characters face -Z; turn them towards the camera
        _viewport.AddChild(_turntable);
        // Character on the right third of the screen.
        var cam = new Camera3D { Fov = 30, Current = true, Position = new Vector3(-0.95f, 1.25f, 5.3f) };
        _viewport.AddChild(cam);
        cam.LookAtFromPosition(cam.Position, new Vector3(-0.95f, 0.78f, 0));
    }

    public void Select(string id, bool notify)
    {
        _selected = Survivors.Normalize(id);
        var entry = Array.Find(Survivors.All, e => e.Id == _selected)!;
        _name.Text = entry.Name.ToUpperInvariant();
        _desc.Text = (entry.Female ? "Mulher" : "Homem") + "  ·  " + entry.Description;
        for (var i = 0; i < _dots.GetChildCount(); i++)
        {
            var on = Survivors.All[i].Id == _selected;
            var style = new StyleBoxFlat { BgColor = on ? Ui.Accent : new Color(1, 1, 1, 0.25f), CornerRadiusTopLeft = 5, CornerRadiusTopRight = 5, CornerRadiusBottomLeft = 5, CornerRadiusBottomRight = 5 };
            var dot = _dots.GetChild<Button>(i);
            dot.CustomMinimumSize = new Vector2(on ? 22 : 10, 10);
            foreach (var s in new[] { "normal", "hover", "pressed" }) dot.AddThemeStyleboxOverride(s, style);
        }
        _preview?.QueueFree();
        _preview = Humanoid.Create(HumanoidStyle.Survivor, _selected);
        _turntable.AddChild(_preview);
        if (notify)
        {
            CharacterChoice.Saved = _selected;
            OnChosen?.Invoke(_selected);
        }
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("CharacterSelect.I");
        // Gentle sway around a three-quarter view instead of a full spin.
        _t += delta;
        if (_turntable is not null) _turntable.Rotation = new Vector3(0, Mathf.Pi - 0.25f + Mathf.Sin((float)_t * 0.5f) * 0.35f, 0);
    }
}
