using System.Collections.Generic;
using System.Text.Json;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// In-game HUD: compass, region card, vitals panel with status chips, weapon card with the 1/2/3 slots,
/// keycap interaction prompt, notices, chat, crosshair and a red edge vignette when hurt.
/// Everything sits on dark translucent panels so it stays readable against a bright sky.
/// </summary>
public partial class Hud : Control
{
    static readonly Color PanelBg = new(0.03f, 0.035f, 0.03f, 0.58f);
    static readonly Color Hair = new(1, 1, 1, 0.07f);
    static readonly Color Bright = new(0.93f, 0.93f, 0.89f);
    static readonly Color Soft = new(0.78f, 0.79f, 0.74f);
    static readonly Color Dim = new(0.60f, 0.61f, 0.57f);

    readonly Dictionary<string, (ProgressBar Bar, Label Value, Color Color)> _bars = new();
    Label _healthValue = null!, _climate = null!;
    HFlowContainer _chips = null!;
    Label _weapon = null!, _mag = null!, _reserve = null!, _mode = null!;
    readonly Label[] _slots = new Label[3];
    Label _region = null!, _clock = null!, _period = null!;
    readonly ColorRect[] _danger = new ColorRect[5];
    PanelContainer _promptBox = null!;
    Label _promptKey = null!, _promptText = null!;
    VBoxContainer _notices = null!, _chat = null!;
    TextureRect _hurt = null!;
    Control _crosshair = null!;
    Compass _compass = null!;
    Label _help = null!;
    float _hurtAlpha, _lowPulse;
    double _helpTimer = 25;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        MouseFilter = MouseFilterEnum.Ignore;

        // Red vignette at the screen edges when taking damage.
        var grad = new Gradient { Offsets = [0f, 0.55f, 1f], Colors = [new Color(0.55f, 0.02f, 0.02f, 0), new Color(0.55f, 0.02f, 0.02f, 0.15f), new Color(0.45f, 0f, 0f, 0.9f)] };
        _hurt = new TextureRect
        {
            Texture = new GradientTexture2D { Gradient = grad, Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1.05f, 1.05f), Width = 256, Height = 256 },
            StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = MouseFilterEnum.Ignore, Modulate = new Color(1, 1, 1, 0),
        };
        _hurt.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(_hurt);

        BuildCompass();
        BuildRegion();
        BuildVitals();
        BuildWeapon();
        BuildCrosshair();
        BuildPrompt();

        _notices = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Begin };
        _notices.AddThemeConstantOverride("separation", 6);
        _notices.SetAnchorsPreset(LayoutPreset.CenterTop, true);
        _notices.OffsetLeft = -300; _notices.OffsetRight = 300; _notices.OffsetTop = 74;
        AddChild(_notices);

        _chat = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _chat.SetAnchorsPreset(LayoutPreset.CenterLeft, true);
        _chat.OffsetLeft = 24; _chat.OffsetRight = 520; _chat.OffsetTop = -40;
        AddChild(_chat);

        _help = Text("WASD mover · Shift correr · Ctrl agachar (segure: deitar) · Espaço pular · E interagir · 1/2/3 armas · X guardar · Tab inventário · M mapa · R recarregar · V câmera · Enter chat · F1 ajuda", 12, new Color(1, 1, 1, 0.55f), HorizontalAlignment.Center);
        _help.SetAnchorsPreset(LayoutPreset.CenterBottom, true);
        _help.OffsetLeft = -560; _help.OffsetRight = 560; _help.OffsetTop = -26; _help.OffsetBottom = -8;
        AddChild(_help);
    }

    // ------------------------------------------------------------------ building blocks

    static Label Text(string text, int size, Color color, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var l = Ui.Label(text, size, color, align);
        l.MouseFilter = MouseFilterEnum.Ignore;
        l.AddThemeConstantOverride("outline_size", 3);
        l.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.45f));
        return l;
    }

    static PanelContainer Card(int padX = 14, int padY = 10, Color? bg = null, int radius = 6)
    {
        var box = new StyleBoxFlat
        {
            BgColor = bg ?? PanelBg, BorderColor = Hair,
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
            CornerRadiusTopLeft = radius, CornerRadiusTopRight = radius, CornerRadiusBottomLeft = radius, CornerRadiusBottomRight = radius,
            ContentMarginLeft = padX, ContentMarginRight = padX, ContentMarginTop = padY, ContentMarginBottom = padY,
        };
        var p = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        p.AddThemeStyleboxOverride("panel", box);
        return p;
    }

    static ProgressBar Meter(Color fill, float height)
    {
        var bar = new ProgressBar { ShowPercentage = false, MinValue = 0, MaxValue = 100, Value = 100, CustomMinimumSize = new Vector2(0, height), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
        bar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = new Color(1, 1, 1, 0.09f), CornerRadiusTopLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomLeft = 2, CornerRadiusBottomRight = 2 });
        bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = fill, CornerRadiusTopLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomLeft = 2, CornerRadiusBottomRight = 2 });
        return bar;
    }

    void BuildCompass()
    {
        var card = Card(0, 0, new Color(0.03f, 0.035f, 0.03f, 0.45f), 4);
        card.SetAnchorsPreset(LayoutPreset.CenterTop, true);
        card.OffsetLeft = -230; card.OffsetRight = 230; card.OffsetTop = 18; card.OffsetBottom = 50;
        AddChild(card);
        _compass = new Compass { CustomMinimumSize = new Vector2(460, 32), MouseFilter = MouseFilterEnum.Ignore, ClipContents = true };
        card.AddChild(_compass);
    }

    void BuildRegion()
    {
        var card = Card(14, 9);
        card.Position = new Vector2(24, 18);
        AddChild(card);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 18);
        card.AddChild(row);
        var left = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        left.AddThemeConstantOverride("separation", 4);
        row.AddChild(left);
        _region = Text("", 16, Bright);
        left.AddChild(_region);
        var pips = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        pips.AddThemeConstantOverride("separation", 3);
        pips.AddChild(Text("RISCO", 10, Dim));
        for (var i = 0; i < 5; i++)
        {
            _danger[i] = new ColorRect { CustomMinimumSize = new Vector2(14, 4), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
            pips.AddChild(_danger[i]);
        }
        left.AddChild(pips);
        left.Visible = false;   // region name and risk are shown on the map (M), not on screen
        var right = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        right.AddThemeConstantOverride("separation", 2);
        row.AddChild(right);
        _clock = Text("", 18, Bright, HorizontalAlignment.Right);
        _period = Text("", 10, Dim, HorizontalAlignment.Right);
        right.AddChild(_clock);
        right.AddChild(_period);
    }

    void BuildVitals()
    {
        var col = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End, GrowVertical = GrowDirection.Begin };
        col.AddThemeConstantOverride("separation", 8);
        col.SetAnchorsPreset(LayoutPreset.BottomLeft, true);
        col.OffsetLeft = 24; col.OffsetRight = 24 + 300; col.OffsetBottom = -36; col.OffsetTop = -36;
        AddChild(col);

        _chips = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore };
        _chips.AddThemeConstantOverride("h_separation", 6);
        _chips.AddThemeConstantOverride("v_separation", 6);
        col.AddChild(_chips);

        var card = Card(14, 12);
        col.AddChild(card);
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        v.AddThemeConstantOverride("separation", 7);
        card.AddChild(v);

        // Health: the headline number and a thicker bar.
        var top = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        top.AddChild(Text("VIDA", 11, Soft));
        top.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        _healthValue = Text("100", 20, Bright, HorizontalAlignment.Right);
        top.AddChild(_healthValue);
        v.AddChild(top);
        var hb = Meter(new Color(0.80f, 0.24f, 0.20f), 8);
        v.AddChild(hb);
        _bars["health"] = (hb, _healthValue, new Color(0.80f, 0.24f, 0.20f));
        v.AddChild(new Control { CustomMinimumSize = new Vector2(0, 2), MouseFilter = MouseFilterEnum.Ignore });

        var grid = new GridContainer { Columns = 3, MouseFilter = MouseFilterEnum.Ignore };
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 6);
        v.AddChild(grid);
        AddVital(grid, "hunger", "FOME", new Color(0.86f, 0.62f, 0.28f));
        AddVital(grid, "thirst", "SEDE", new Color(0.36f, 0.64f, 0.86f));
        AddVital(grid, "energy", "ENERGIA", new Color(0.62f, 0.74f, 0.38f));
        AddVital(grid, "stamina", "FÔLEGO", new Color(0.85f, 0.85f, 0.80f));

        v.AddChild(new ColorRect { Color = Hair, CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore });
        _climate = Text("", 11, Soft);
        v.AddChild(_climate);
    }

    void AddVital(GridContainer grid, string key, string label, Color color)
    {
        var name = Text(label, 10, Soft);
        name.CustomMinimumSize = new Vector2(58, 0);
        var bar = Meter(color, 5);
        bar.CustomMinimumSize = new Vector2(170, 5);
        var value = Text("100", 11, Soft, HorizontalAlignment.Right);
        value.CustomMinimumSize = new Vector2(28, 0);
        grid.AddChild(name);
        grid.AddChild(bar);
        grid.AddChild(value);
        _bars[key] = (bar, value, color);
    }

    void BuildWeapon()
    {
        var card = Card(16, 12);
        card.SetAnchorsPreset(LayoutPreset.BottomRight, true);
        card.GrowHorizontal = GrowDirection.Begin;
        card.GrowVertical = GrowDirection.Begin;
        card.OffsetRight = -24; card.OffsetBottom = -36; card.OffsetLeft = -24; card.OffsetTop = -36;
        card.CustomMinimumSize = new Vector2(270, 0);
        AddChild(card);
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        v.AddThemeConstantOverride("separation", 2);
        card.AddChild(v);
        var head = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _weapon = Text("MÃOS", 13, Soft);
        _mode = Text("", 10, Dim, HorizontalAlignment.Right);
        _mode.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        head.AddChild(_weapon);
        head.AddChild(_mode);
        v.AddChild(head);
        var ammo = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        ammo.AddThemeConstantOverride("separation", 6);
        _mag = Text("", 40, Bright, HorizontalAlignment.Right);
        _reserve = Text("", 17, Dim);
        _reserve.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        _reserve.CustomMinimumSize = new Vector2(0, 0);
        ammo.AddChild(_mag);
        ammo.AddChild(_reserve);
        v.AddChild(ammo);
        v.AddChild(new ColorRect { Color = Hair, CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore });
        var slots = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        slots.AddThemeConstantOverride("separation", 12);
        string[] names = ["1 LONGA", "2 PISTOLA", "3 BRANCA"];
        for (var i = 0; i < 3; i++)
        {
            _slots[i] = Text(names[i], 10, Dim);
            slots.AddChild(_slots[i]);
        }
        v.AddChild(slots);
    }

    void BuildCrosshair()
    {
        _crosshair = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _crosshair.SetAnchorsPreset(LayoutPreset.Center, true);
        AddChild(_crosshair);
        var c = new Color(0.95f, 0.95f, 0.9f, 0.9f);
        _crosshair.AddChild(new ColorRect { Color = c, Size = new Vector2(2, 2), Position = new Vector2(-1, -1), MouseFilter = MouseFilterEnum.Ignore });
        foreach (var (pos, size) in new[] { (new Vector2(-1, -13), new Vector2(2, 7)), (new Vector2(-1, 6), new Vector2(2, 7)), (new Vector2(-13, -1), new Vector2(7, 2)), (new Vector2(6, -1), new Vector2(7, 2)) })
            _crosshair.AddChild(new ColorRect { Color = c with { A = 0.7f }, Size = size, Position = pos, MouseFilter = MouseFilterEnum.Ignore });
    }

    void BuildPrompt()
    {
        _promptBox = Card(10, 6);
        _promptBox.SetAnchorsPreset(LayoutPreset.Center, true);
        _promptBox.GrowHorizontal = GrowDirection.Both;
        _promptBox.OffsetTop = 46; _promptBox.OffsetBottom = 46;
        _promptBox.Visible = false;
        AddChild(_promptBox);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 10);
        _promptBox.AddChild(row);
        var key = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        key.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.92f, 0.92f, 0.88f), CornerRadiusTopLeft = 4, CornerRadiusTopRight = 4, CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4,
            ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 1, ContentMarginBottom = 1,
        });
        _promptKey = Ui.Label("E", 14, new Color(0.08f, 0.08f, 0.07f), HorizontalAlignment.Center);
        key.AddChild(_promptKey);
        row.AddChild(key);
        _promptText = Text("", 15, Bright);
        row.AddChild(_promptText);
    }

    // ------------------------------------------------------------------ state

    public void SetState(JsonElement s)
    {
        foreach (var (key, (bar, value, color)) in _bars)
        {
            var v = s.GetProperty(key).GetDouble();
            bar.Value = v;
            value.Text = ((int)v).ToString();
            value.Modulate = v < 20 ? new Color(1f, 0.45f, 0.4f) : Colors.White;
        }
        _lowPulse = s.GetProperty("health").GetDouble() < 25 ? 1 : 0;

        _chips.QueueFreeChildren();
        if (s.GetProperty("bleeding").GetDouble() > 0) Chip("SANGRANDO", Ui.Danger);
        var inf = s.GetProperty("infection").GetDouble();
        if (inf > 0) Chip($"INFECÇÃO {inf:0}%", new Color(0.45f, 0.62f, 0.18f));
        if (s.GetProperty("legFracture").GetBoolean()) Chip("PERNA FRATURADA", new Color(0.75f, 0.45f, 0.15f));
        if (s.GetProperty("armFracture").GetBoolean()) Chip("BRAÇO FRATURADO", new Color(0.75f, 0.45f, 0.15f));
        var temp = s.GetProperty("temp").GetDouble();
        if (temp < 35.5) Chip($"FRIO {temp:0.0}°C", new Color(0.25f, 0.48f, 0.75f));
        if (s.GetProperty("hunger").GetDouble() < 15) Chip("FAMINTO", new Color(0.70f, 0.48f, 0.18f));
        if (s.GetProperty("thirst").GetDouble() < 15) Chip("DESIDRATADO", new Color(0.25f, 0.50f, 0.70f));
        if (s.GetProperty("invincible").GetBoolean()) Chip("ADMIN · INVENCÍVEL", new Color(0.45f, 0.30f, 0.65f));

        var warmth = s.TryGetProperty("warmth", out var w) ? w.GetDouble() : 0;
        var armor = s.TryGetProperty("armor", out var a) ? a.GetDouble() : 0;
        _climate.Text = $"{temp:0.0} °C" + (warmth > 0.01 ? $"   ·   agasalho +{warmth:0.0}" : "") + (armor > 0.01 ? $"   ·   proteção {armor * 100:0}%" : "");

        var weaponId = s.GetProperty("weapon").GetString() ?? "fists";
        _weapon.Text = s.GetProperty("weaponName").GetString()!.ToUpperInvariant();
        var magSize = s.GetProperty("magSize").GetInt32();
        var reloading = s.GetProperty("reloading").GetBoolean();
        if (magSize == 0) { _mag.Text = ""; _reserve.Text = weaponId == "fists" ? "desarmado" : "corpo a corpo"; }
        else if (reloading) { _mag.Text = "··"; _reserve.Text = "recarregando"; }
        else
        {
            var mag = s.GetProperty("mag").GetInt32();
            _mag.Text = mag.ToString();
            _mag.Modulate = mag == 0 ? new Color(1f, 0.4f, 0.35f) : mag <= magSize / 4 ? new Color(1f, 0.78f, 0.45f) : Colors.White;
            _reserve.Text = $"/ {s.GetProperty("reserve").GetInt32()}";
        }
        _mode.Text = ItemRules.Weapons.TryGetValue(weaponId, out var def) ? def.Mode switch { FireMode.Auto => "AUTOMÁTICA", FireMode.Melee => "", _ => "SEMI" } : "";
        for (var i = 0; i < 3; i++)
            _slots[i].Modulate = WeaponModels.InSlot(weaponId, i + 1) ? new Color(1.6f, 1.25f, 0.8f) : Colors.White;
    }

    void Chip(string text, Color color)
    {
        var p = Card(8, 3, color with { A = 0.82f }, 3);
        p.AddChild(Text(text, 11, Colors.White));
        _chips.AddChild(p);
    }

    public void SetRegion(string name, int tier, float hour)
    {
        _region.Text = name.ToUpperInvariant();
        for (var i = 0; i < 5; i++)
            _danger[i].Color = i < tier
                ? (tier <= 1 ? new Color(0.55f, 0.75f, 0.35f) : tier <= 2 ? new Color(0.9f, 0.75f, 0.3f) : tier <= 3 ? new Color(0.92f, 0.5f, 0.2f) : new Color(0.9f, 0.22f, 0.18f))
                : new Color(1, 1, 1, 0.12f);
        var h = (int)hour;
        var m = (int)((hour - h) * 60);
        _clock.Text = $"{h:00}:{m:00}";
        _period.Text = h < 5 ? "MADRUGADA" : h < 12 ? "MANHÃ" : h < 18 ? "TARDE" : "NOITE";
    }

    public void SetHeading(float yaw) => _compass.Heading = Mathf.PosMod(-Mathf.RadToDeg(yaw), 360f);

    /// <summary>Map waypoint on the compass: bearing in degrees (same convention as the heading) and distance.</summary>
    public void SetMarker(float? bearing, float distance)
    {
        if (_compass.Marker == bearing && Mathf.Abs(_compass.MarkerDistance - distance) < 1) return;
        _compass.Marker = bearing;
        _compass.MarkerDistance = distance;
        _compass.QueueRedraw();
    }

    /// <summary>Accepts "[E] Vasculhar" style text; the bracketed key becomes a keycap.</summary>
    public void SetPrompt(string text)
    {
        if (string.IsNullOrEmpty(text)) { _promptBox.Visible = false; return; }
        _promptBox.Visible = true;
        if (text.StartsWith('[') && text.IndexOf(']') is var close and > 0)
        {
            _promptKey.GetParent<Control>().Visible = true;
            _promptKey.Text = text[1..close];
            _promptText.Text = text[(close + 1)..].Trim();
        }
        else
        {
            _promptKey.GetParent<Control>().Visible = false;
            _promptText.Text = text;
        }
        // Keep it centred under the crosshair as its width changes.
        var width = _promptBox.GetCombinedMinimumSize().X;
        _promptBox.OffsetLeft = -width / 2;
        _promptBox.OffsetRight = width / 2;
    }

    public void SetCrosshair(bool visible) => _crosshair.Visible = visible;

    public void Notice(string text, Color? color = null)
    {
        var card = Card(14, 6);
        card.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        var l = Text(text, 14, color ?? Bright, HorizontalAlignment.Center);
        card.AddChild(l);
        _notices.AddChild(card);
        var tw = CreateTween();
        tw.TweenInterval(3.0);
        tw.TweenProperty(card, "modulate:a", 0.0, 0.8);
        tw.TweenCallback(Callable.From(card.QueueFree));
        while (_notices.GetChildCount() > 4) _notices.GetChild(0).Free();
    }

    public void Chat(string from, string text)
    {
        var l = Text($"{from}: {text}", 14, Bright);
        _chat.AddChild(l);
        var tw = CreateTween();
        tw.TweenInterval(12.0);
        tw.TweenProperty(l, "modulate:a", 0.0, 1.0);
        tw.TweenCallback(Callable.From(l.QueueFree));
        while (_chat.GetChildCount() > 8) _chat.GetChild(0).QueueFree();
    }

    public void Hurt(float amount) => _hurtAlpha = Mathf.Clamp(_hurtAlpha + amount / 30f, 0, 0.85f);

    Control? _marker;

    /// <summary>Hit confirmation around the crosshair: white for a hit, red for a kill.</summary>
    public void HitMarker(bool kill)
    {
        if (_marker is null)
        {
            _marker = new Control { MouseFilter = MouseFilterEnum.Ignore };
            _marker.SetAnchorsPreset(LayoutPreset.Center, true);
            AddChild(_marker);
            foreach (var (x, y, angle) in new[] { (-10f, -10f, 45f), (10f, -10f, -45f), (-10f, 10f, -45f), (10f, 10f, 45f) })
            {
                var line = new ColorRect { Size = new Vector2(9, 2), PivotOffset = new Vector2(4.5f, 1), Position = new Vector2(x - 4.5f, y - 1), RotationDegrees = angle, MouseFilter = MouseFilterEnum.Ignore };
                _marker.AddChild(line);
            }
        }
        _marker.Modulate = kill ? new Color(0.95f, 0.22f, 0.15f) : Colors.White;
        _marker.Scale = Vector2.One * (kill ? 1.4f : 1f);
        var tw = CreateTween();
        tw.TweenProperty(_marker, "modulate:a", 0.0, kill ? 0.5 : 0.25).SetDelay(0.08);
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.F1 })
        {
            _helpTimer = _help.Modulate.A > 0.5f ? 0 : 25;
        }
    }

    public override void _Process(double delta)
    {
        var dt = (float)delta;
        _hurtAlpha = Mathf.MoveToward(_hurtAlpha, 0, dt * 0.7f);
        // Low health: a slow heartbeat pulse at the edges.
        var pulse = _lowPulse * (0.18f + 0.12f * Mathf.Sin(Time.GetTicksMsec() * 0.006f));
        _hurt.Modulate = new Color(1, 1, 1, Mathf.Max(_hurtAlpha, pulse));
        _helpTimer -= delta;
        _help.Modulate = new Color(1, 1, 1, (float)Mathf.Clamp(_helpTimer, 0, 1));
    }

    /// <summary>Horizontal compass strip: ticks every 15°, cardinal and intercardinal letters, centre marker.</summary>
    partial class Compass : Control
    {
        float _heading;
        public float Heading { get => _heading; set { if (Mathf.Abs(Mathf.AngleDifference(Mathf.DegToRad(value), Mathf.DegToRad(_heading))) > 0.002f) { _heading = value; QueueRedraw(); } } }

        static readonly string[] Names = ["N", "NE", "L", "SE", "S", "SO", "O", "NO"];
        public float? Marker;
        public float MarkerDistance;

        public override void _Draw()
        {
            var font = ThemeDB.FallbackFont;
            var w = Size.X;
            var mid = w / 2;
            const float pxPerDeg = 3.2f;
            var start = Mathf.FloorToInt((_heading - mid / pxPerDeg) / 15f) * 15;
            for (var deg = start; deg <= _heading + mid / pxPerDeg + 15; deg += 15)
            {
                var x = mid + (deg - _heading) * pxPerDeg;
                var norm = ((deg % 360) + 360) % 360;
                var fade = 1f - Mathf.Clamp(Mathf.Abs(x - mid) / mid, 0, 1);
                if (norm % 45 == 0)
                {
                    var label = Names[norm / 45];
                    var size = label.Length == 1 ? 15 : 12;
                    var col = (norm == 0 ? new Color(1f, 0.55f, 0.25f) : new Color(0.93f, 0.93f, 0.89f)) with { A = 0.25f + 0.75f * fade };
                    var tw = font.GetStringSize(label, HorizontalAlignment.Left, -1, size).X;
                    DrawString(font, new Vector2(x - tw / 2, 21), label, HorizontalAlignment.Left, -1, size, col);
                }
                else
                {
                    DrawLine(new Vector2(x, 9), new Vector2(x, 17), new Color(1, 1, 1, 0.15f + 0.35f * fade), 1);
                    var num = norm.ToString();
                    var tw = font.GetStringSize(num, HorizontalAlignment.Left, -1, 9).X;
                    DrawString(font, new Vector2(x - tw / 2, 29), num, HorizontalAlignment.Left, -1, 9, new Color(1, 1, 1, 0.12f + 0.3f * fade));
                }
            }
            DrawColoredPolygon([new Vector2(mid - 5, 0), new Vector2(mid + 5, 0), new Vector2(mid, 6)], new Color(1f, 0.6f, 0.3f));
            if (Marker is { } m)
            {
                var off = Mathf.Clamp(Mathf.Wrap(m - _heading, -180f, 180f) * pxPerDeg, -mid + 8, mid - 8);
                var x = mid + off;
                var pin = new Color(0.95f, 0.22f, 0.18f);
                DrawColoredPolygon([new Vector2(x, 2), new Vector2(x + 6, 9), new Vector2(x, 16), new Vector2(x - 6, 9)], pin);
                var label = $"{MarkerDistance:0} m";
                var tw = font.GetStringSize(label, HorizontalAlignment.Left, -1, 9).X;
                DrawString(font, new Vector2(Mathf.Clamp(x - tw / 2, 0, w - tw), 28), label, HorizontalAlignment.Left, -1, 9, pin);
            }
        }
    }
}

static class ControlExtensions
{
    public static void QueueFreeChildren(this Node n)
    {
        foreach (var c in n.GetChildren()) { n.RemoveChild(c); c.QueueFree(); }
    }
}
