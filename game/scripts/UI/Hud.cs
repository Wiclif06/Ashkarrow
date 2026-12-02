using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace Ashkarrow.UI;

/// <summary>Minimal HUD: vitals, status effects, weapon, region, clock, prompts and notices.</summary>
public partial class Hud : Control
{
    readonly Dictionary<string, (ProgressBar Bar, Label Value)> _bars = new();
    Label _status = null!, _weapon = null!, _ammo = null!, _region = null!, _clock = null!, _prompt = null!;
    VBoxContainer _notices = null!;
    ColorRect _hurt = null!;
    Control _crosshair = null!;
    VBoxContainer _chat = null!;
    float _hurtAlpha;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        MouseFilter = MouseFilterEnum.Ignore;

        _hurt = new ColorRect { Color = new Color(0.5f, 0.02f, 0.02f, 0), MouseFilter = MouseFilterEnum.Ignore };
        _hurt.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(_hurt);

        // Vitals (bottom-left).
        var vitals = new VBoxContainer { Position = new Vector2(28, 0), MouseFilter = MouseFilterEnum.Ignore };
        vitals.AddThemeConstantOverride("separation", 5);
        vitals.SetAnchorsPreset(LayoutPreset.BottomLeft, true);
        vitals.OffsetTop = -190; vitals.OffsetLeft = 28;
        AddChild(vitals);
        AddVital(vitals, "health", "VIDA", new Color(0.70f, 0.22f, 0.18f));
        AddVital(vitals, "hunger", "FOME", new Color(0.64f, 0.52f, 0.28f));
        AddVital(vitals, "thirst", "SEDE", new Color(0.30f, 0.50f, 0.62f));
        AddVital(vitals, "energy", "ENERGIA", new Color(0.50f, 0.55f, 0.35f));
        AddVital(vitals, "stamina", "FÔLEGO", new Color(0.62f, 0.62f, 0.58f));
        _status = Ui.Label("", 13, Ui.Accent);
        vitals.AddChild(_status);

        // Weapon (bottom-right).
        var weapon = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        weapon.SetAnchorsPreset(LayoutPreset.BottomRight, true);
        weapon.OffsetLeft = -320; weapon.OffsetTop = -96; weapon.OffsetRight = -28; weapon.OffsetBottom = -28;
        AddChild(weapon);
        _weapon = Ui.Label("Mãos", 15, Ui.Muted, HorizontalAlignment.Right);
        _ammo = Ui.Label("", 28, Ui.Text, HorizontalAlignment.Right);
        weapon.AddChild(_weapon);
        weapon.AddChild(_ammo);

        // Region + clock (top-left).
        var top = new VBoxContainer { Position = new Vector2(28, 22), MouseFilter = MouseFilterEnum.Ignore };
        _region = Ui.Label("", 15, Ui.Text);
        _clock = Ui.Label("", 13, Ui.Muted);
        top.AddChild(_region);
        top.AddChild(_clock);
        AddChild(top);

        // Crosshair.
        _crosshair = new ColorRect { Color = new Color(0.9f, 0.9f, 0.85f, 0.85f), Size = new Vector2(3, 3), MouseFilter = MouseFilterEnum.Ignore };
        _crosshair.SetAnchorsPreset(LayoutPreset.Center, true);
        _crosshair.OffsetLeft = -1.5f; _crosshair.OffsetTop = -1.5f; _crosshair.OffsetRight = 1.5f; _crosshair.OffsetBottom = 1.5f;
        AddChild(_crosshair);

        _prompt = Ui.Label("", 15, Ui.Text, HorizontalAlignment.Center);
        _prompt.SetAnchorsPreset(LayoutPreset.Center, true);
        _prompt.OffsetLeft = -200; _prompt.OffsetRight = 200; _prompt.OffsetTop = 40; _prompt.OffsetBottom = 70;
        AddChild(_prompt);

        _notices = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _notices.SetAnchorsPreset(LayoutPreset.CenterTop, true);
        _notices.OffsetLeft = -260; _notices.OffsetRight = 260; _notices.OffsetTop = 70;
        AddChild(_notices);

        _chat = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _chat.SetAnchorsPreset(LayoutPreset.CenterLeft, true);
        _chat.OffsetLeft = 28; _chat.OffsetRight = 520; _chat.OffsetTop = 40;
        AddChild(_chat);

        var help = Ui.Label("WASD mover · Shift correr · C agachar · E interagir · Tab inventário · R recarregar · V câmera · Enter chat · Esc menu", 12, new Color(1, 1, 1, 0.35f), HorizontalAlignment.Center);
        help.SetAnchorsPreset(LayoutPreset.CenterBottom, true);
        help.OffsetLeft = -500; help.OffsetRight = 500; help.OffsetTop = -26; help.OffsetBottom = -8;
        AddChild(help);
    }

    void AddVital(VBoxContainer parent, string key, string label, Color color)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 10);
        var name = Ui.Label(label, 11, Ui.Muted);
        name.CustomMinimumSize = new Vector2(62, 0);
        var bar = Ui.Bar(color);
        bar.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        var value = Ui.Label("100", 11, Ui.Muted);
        row.AddChild(name);
        row.AddChild(bar);
        row.AddChild(value);
        parent.AddChild(row);
        _bars[key] = (bar, value);
    }

    public void SetState(JsonElement s)
    {
        foreach (var (key, (bar, value)) in _bars)
        {
            var v = s.GetProperty(key).GetDouble();
            bar.Value = v;
            value.Text = ((int)v).ToString();
        }
        var flags = new List<string>();
        if (s.GetProperty("bleeding").GetDouble() > 0) flags.Add("SANGRANDO");
        var inf = s.GetProperty("infection").GetDouble();
        if (inf > 0) flags.Add($"INFECÇÃO {inf:0}%");
        if (s.GetProperty("legFracture").GetBoolean()) flags.Add("PERNA FRATURADA");
        if (s.GetProperty("armFracture").GetBoolean()) flags.Add("BRAÇO FRATURADO");
        var temp = s.GetProperty("temp").GetDouble();
        if (temp < 35.5) flags.Add($"FRIO {temp:0.0}°C");
        if (s.GetProperty("hunger").GetDouble() < 15) flags.Add("FAMINTO");
        if (s.GetProperty("thirst").GetDouble() < 15) flags.Add("DESIDRATADO");
        if (s.GetProperty("invincible").GetBoolean()) flags.Add("[ADMIN: INVENCÍVEL]");
        _status.Text = string.Join("  ·  ", flags);

        _weapon.Text = s.GetProperty("weaponName").GetString()!.ToUpperInvariant();
        var magSize = s.GetProperty("magSize").GetInt32();
        _ammo.Text = magSize == 0 ? "" : s.GetProperty("reloading").GetBoolean()
            ? "RECARREGANDO"
            : $"{s.GetProperty("mag").GetInt32()} / {s.GetProperty("reserve").GetInt32()}";
    }

    public void SetRegion(string name, int tier, float hour)
    {
        var danger = tier switch { 0 => "", 1 => "risco baixo", 2 => "risco moderado", 3 => "risco alto", 4 => "risco muito alto", _ => "risco extremo" };
        _region.Text = name.ToUpperInvariant() + (danger == "" ? "" : "   ·   " + danger);
        var h = (int)hour;
        var m = (int)((hour - h) * 60);
        _clock.Text = $"{h:00}:{m:00}";
    }

    public void SetPrompt(string text) => _prompt.Text = text;
    public void SetCrosshair(bool visible) => _crosshair.Visible = visible;

    public void Notice(string text, Color? color = null)
    {
        var l = Ui.Label(text, 15, color ?? Ui.Text, HorizontalAlignment.Center);
        _notices.AddChild(l);
        var tw = CreateTween();
        tw.TweenInterval(3.0);
        tw.TweenProperty(l, "modulate:a", 0.0, 0.8);
        tw.TweenCallback(Callable.From(l.QueueFree));
        while (_notices.GetChildCount() > 5) _notices.GetChild(0).QueueFree();
    }

    public void Chat(string from, string text)
    {
        var l = Ui.Label($"{from}: {text}", 14, Ui.Text);
        _chat.AddChild(l);
        var tw = CreateTween();
        tw.TweenInterval(12.0);
        tw.TweenProperty(l, "modulate:a", 0.0, 1.0);
        tw.TweenCallback(Callable.From(l.QueueFree));
        while (_chat.GetChildCount() > 8) _chat.GetChild(0).QueueFree();
    }

    public void Hurt(float amount) => _hurtAlpha = Mathf.Clamp(_hurtAlpha + amount / 40f, 0, 0.55f);

    public override void _Process(double delta)
    {
        _hurtAlpha = Mathf.MoveToward(_hurtAlpha, 0, (float)delta * 0.6f);
        _hurt.Color = _hurt.Color with { A = _hurtAlpha };
    }
}
