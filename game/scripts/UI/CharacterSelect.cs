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
            if (value is null) { DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(File)); return; }
            var cfg = new ConfigFile();
            cfg.SetValue("character", "model", Survivors.Normalize(value));
            cfg.Save(File);
        }
    }
}

/// <summary>
/// Character picker shown in the main menu: a list of the 8 survivors (5 men, 3 women) and a rotating 3D preview
/// of the rigged model rendered in its own viewport.
/// </summary>
public partial class CharacterSelect : PanelContainer
{
    public Action<string>? OnChosen;

    SubViewport _viewport = null!;
    Node3D _turntable = null!;
    Humanoid? _preview;
    Label _name = null!, _desc = null!;
    readonly System.Collections.Generic.Dictionary<string, Button> _buttons = new();
    string _selected = Survivors.Default;
    double _t;

    public string Selected => _selected;

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(620, 640);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 14);
        AddChild(row);

        // ---- list
        var list = new VBoxContainer { CustomMinimumSize = new Vector2(200, 0) };
        list.AddThemeConstantOverride("separation", 6);
        row.AddChild(list);
        list.AddChild(Ui.Label("PERSONAGEM", 17, Ui.Text));
        list.AddChild(new HSeparator());
        Section(list, "HOMENS", false);
        list.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
        Section(list, "MULHERES", true);

        // ---- preview
        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        right.AddThemeConstantOverride("separation", 6);
        row.AddChild(right);
        var frame = new SubViewportContainer { Stretch = true, CustomMinimumSize = new Vector2(380, 520), SizeFlagsVertical = SizeFlags.ExpandFill };
        right.AddChild(frame);
        _viewport = new SubViewport { OwnWorld3D = true, TransparentBg = false, Msaa3D = Viewport.Msaa.Msaa4X, Size = new Vector2I(380, 520) };
        frame.AddChild(_viewport);
        BuildStage();
        _name = Ui.Label("", 22, Ui.Text, HorizontalAlignment.Center);
        _desc = Ui.Label("", 13, Ui.Muted, HorizontalAlignment.Center);
        right.AddChild(_name);
        right.AddChild(_desc);

        Select(CharacterChoice.Saved ?? Survivors.Default, notify: false);
    }

    void Section(VBoxContainer list, string title, bool female)
    {
        list.AddChild(Ui.Label(title, 11, Ui.Muted));
        foreach (var e in Survivors.All)
        {
            if (e.Female != female) continue;
            var id = e.Id;
            var b = Ui.Button(e.Name, () => Select(id, notify: true), 190);
            b.ToggleMode = true;
            list.AddChild(b);
            _buttons[id] = b;
        }
    }

    void BuildStage()
    {
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.05f, 0.055f, 0.05f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color(0.55f, 0.56f, 0.52f), AmbientLightEnergy = 0.5f,
            TonemapMode = Godot.Environment.ToneMapper.Filmic,
        };
        _viewport.AddChild(new WorldEnvironment { Environment = env });
        var key = new DirectionalLight3D { LightEnergy = 1.6f, ShadowEnabled = true, LightColor = new Color(1f, 0.94f, 0.86f) };
        key.RotationDegrees = new Vector3(-35, 35, 0);
        _viewport.AddChild(key);
        var rim = new DirectionalLight3D { LightEnergy = 0.8f, LightColor = new Color(0.6f, 0.7f, 0.9f) };
        rim.RotationDegrees = new Vector3(-15, 200, 0);
        _viewport.AddChild(rim);
        var floor = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.9f, BottomRadius = 0.9f, Height = 0.04f },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.12f, 0.13f, 0.11f), Roughness = 0.9f },
            Position = new Vector3(0, -0.02f, 0),
        };
        _viewport.AddChild(floor);
        _turntable = new Node3D { RotationDegrees = new Vector3(0, 180, 0) };   // characters face -Z; turn them towards the camera
        _viewport.AddChild(_turntable);
        var cam = new Camera3D { Fov = 30, Current = true, Position = new Vector3(0, 1.05f, 4.1f) };
        _viewport.AddChild(cam);
        cam.LookAt(new Vector3(0, 0.95f, 0));
    }

    public void Select(string id, bool notify)
    {
        _selected = Survivors.Normalize(id);
        foreach (var (k, b) in _buttons) b.SetPressedNoSignal(k == _selected);
        var entry = Array.Find(Survivors.All, e => e.Id == _selected)!;
        _name.Text = entry.Name.ToUpperInvariant();
        _desc.Text = (entry.Female ? "Mulher" : "Homem") + " · " + entry.Description;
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
        // Gentle sway around the front view instead of a full spin.
        _t += delta;
        if (_turntable is not null) _turntable.Rotation = new Vector3(0, Mathf.Pi + Mathf.Sin((float)_t * 0.7f) * 0.55f, 0);
    }
}
