using System.Collections.Generic;
using System.Text.Json;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// In-game HUD, kept deliberately quiet: a thin compass, the time in a corner, five small ring gauges with icons
/// (health, food, water, energy, breath) that only light up when something needs attention, a frameless ammo
/// counter, status tags, the interaction prompt, notices, chat, crosshair and a red edge vignette when hurt.
/// No boxes: text and rings carry a soft shadow so they read against a bright sky.
/// </summary>
public partial class Hud : Control
{
    static readonly Color Bright = new(0.95f, 0.95f, 0.92f);
    static readonly Color Soft = new(0.80f, 0.81f, 0.77f);
    static readonly Color Dim = new(0.62f, 0.63f, 0.59f);
    static readonly Color Shadow = new(0, 0, 0, 0.55f);

    readonly Dictionary<string, Gauge> _gauges = new();
    HBoxContainer _chips = null!;
    Label _weapon = null!, _mag = null!, _reserve = null!, _mode = null!;
    readonly Label[] _slots = new Label[3];
    Label _clock = null!, _period = null!;
    PanelContainer _promptBox = null!;
    Label _promptKey = null!, _promptText = null!;
    VBoxContainer _notices = null!, _chat = null!;
    TextureRect _hurt = null!;
    Control _crosshair = null!;
    Compass _compass = null!;
    Label _help = null!;
    Control _weaponBox = null!;
    /// <summary>Instrument cluster shown while driving (replaces the weapon block in the corner).</summary>
    public Dashboard Dash { get; private set; } = null!;
    /// <summary>Round minimap in the top-left corner.</summary>
    public Minimap Mini { get; } = new();
    float _hurtAlpha, _lowPulse;
    double _helpTimer;   // the controls line stays hidden; F1 shows it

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
        BuildClock();
        BuildVitals();
        BuildWeapon();
        BuildCrosshair();
        BuildScope();
        BuildPrompt();
        Dash = new Dashboard();
        AddChild(Dash);
        AddChild(Mini);

        _notices = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Begin };
        _notices.AddThemeConstantOverride("separation", 6);
        _notices.SetAnchorsPreset(LayoutPreset.CenterTop, true);
        _notices.OffsetLeft = -300; _notices.OffsetRight = 300; _notices.OffsetTop = 70;
        AddChild(_notices);

        _chat = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _chat.SetAnchorsPreset(LayoutPreset.CenterLeft, true);
        _chat.OffsetLeft = 28; _chat.OffsetRight = 520; _chat.OffsetTop = -40;
        AddChild(_chat);

        _help = Text("WASD mover · Shift correr · Ctrl agachar (segure: deitar) · Espaço pular · E interagir · 1/2/3 armas · X guardar · Tab inventário · M mapa · R recarregar · V câmera · Enter chat · F1 ajuda", 12, new Color(1, 1, 1, 0.6f), HorizontalAlignment.Center);
        _help.SetAnchorsPreset(LayoutPreset.CenterBottom, true);
        _help.OffsetLeft = -560; _help.OffsetRight = 560; _help.OffsetTop = -26; _help.OffsetBottom = -8;
        AddChild(_help);
    }

    // ------------------------------------------------------------------ building blocks

    static Label Text(string text, int size, Color color, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var l = Ui.Label(text, size, color, align);
        l.MouseFilter = MouseFilterEnum.Ignore;
        l.AddThemeConstantOverride("shadow_offset_x", 0);
        l.AddThemeConstantOverride("shadow_offset_y", 1);
        l.AddThemeConstantOverride("shadow_outline_size", 4);
        l.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.42f));
        return l;
    }

    static PanelContainer Pill(Color bg, int padX = 10, int padY = 4, int radius = 12)
    {
        var p = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        p.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = bg,
            CornerRadiusTopLeft = radius, CornerRadiusTopRight = radius, CornerRadiusBottomLeft = radius, CornerRadiusBottomRight = radius,
            ContentMarginLeft = padX, ContentMarginRight = padX, ContentMarginTop = padY, ContentMarginBottom = padY,
        });
        return p;
    }

    void BuildCompass()
    {
        _compass = new Compass { MouseFilter = MouseFilterEnum.Ignore, ClipContents = true };
        _compass.SetAnchorsPreset(LayoutPreset.CenterTop, true);
        _compass.OffsetLeft = -260; _compass.OffsetRight = 260; _compass.OffsetTop = 14; _compass.OffsetBottom = 58;
        AddChild(_compass);
    }

    void BuildClock()
    {
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        v.AddThemeConstantOverride("separation", -2);
        v.SetAnchorsPreset(LayoutPreset.TopRight, true);
        v.OffsetLeft = -160; v.OffsetRight = -30; v.OffsetTop = 18;
        AddChild(v);
        _clock = Text("", 20, Bright, HorizontalAlignment.Right);
        _period = Text("", 10, Dim, HorizontalAlignment.Right);
        v.AddChild(_clock);
        v.AddChild(_period);
    }

    void BuildVitals()
    {
        var col = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End, GrowVertical = GrowDirection.Begin };
        col.AddThemeConstantOverride("separation", 10);
        col.SetAnchorsPreset(LayoutPreset.BottomLeft, true);
        col.OffsetLeft = 30; col.OffsetRight = 30 + 420; col.OffsetBottom = -30; col.OffsetTop = -30;
        AddChild(col);

        _chips = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _chips.AddThemeConstantOverride("separation", 6);
        col.AddChild(_chips);

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 12);
        col.AddChild(row);
        foreach (var (key, icon, color) in new[]
                 {
                     ("health", Gauge.Icon.Heart, new Color(0.90f, 0.30f, 0.26f)),
                     ("hunger", Gauge.Icon.Food, new Color(0.93f, 0.68f, 0.32f)),
                     ("thirst", Gauge.Icon.Drop, new Color(0.42f, 0.70f, 0.95f)),
                     ("energy", Gauge.Icon.Bolt, new Color(0.70f, 0.84f, 0.42f)),
                     ("stamina", Gauge.Icon.Lungs, new Color(0.90f, 0.90f, 0.86f)),
                 })
        {
            var g = new Gauge { Kind = icon, Fill = color, Always = key == "health", CustomMinimumSize = new Vector2(44, 44), MouseFilter = MouseFilterEnum.Ignore };
            row.AddChild(g);
            _gauges[key] = g;
        }
    }

    void BuildWeapon()
    {
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End, GrowVertical = GrowDirection.Begin, GrowHorizontal = GrowDirection.Begin };
        v.AddThemeConstantOverride("separation", 0);
        v.SetAnchorsPreset(LayoutPreset.BottomRight, true);
        v.OffsetLeft = -360; v.OffsetRight = -32; v.OffsetTop = -30; v.OffsetBottom = -30;
        AddChild(v);
        _weaponBox = v;

        var ammo = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        ammo.AddThemeConstantOverride("separation", 6);
        _mag = Text("", 38, Bright, HorizontalAlignment.Right);
        _reserve = Text("", 16, Dim);
        _reserve.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        ammo.AddChild(_mag);
        ammo.AddChild(_reserve);
        v.AddChild(ammo);

        var head = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        head.AddThemeConstantOverride("separation", 8);
        _mode = Text("", 10, Dim, HorizontalAlignment.Right);
        _mode.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _weapon = Text("", 12, Soft, HorizontalAlignment.Right);
        head.AddChild(_mode);
        head.AddChild(_weapon);
        v.AddChild(head);

        var slots = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.End };
        slots.AddThemeConstantOverride("separation", 4);
        for (var i = 0; i < 3; i++)
        {
            var pill = Pill(new Color(1, 1, 1, 0.08f), 7, 1, 4);
            _slots[i] = Text((i + 1).ToString(), 10, Dim, HorizontalAlignment.Center);
            pill.AddChild(_slots[i]);
            slots.AddChild(pill);
        }
        v.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6), MouseFilter = MouseFilterEnum.Ignore });
        v.AddChild(slots);
    }

    void BuildCrosshair()
    {
        _crosshair = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _crosshair.SetAnchorsPreset(LayoutPreset.Center, true);
        AddChild(_crosshair);
        var c = new Color(1, 1, 1, 0.85f);
        _crosshair.AddChild(new ColorRect { Color = new Color(0, 0, 0, 0.35f), Size = new Vector2(4, 4), Position = new Vector2(-2, -2), MouseFilter = MouseFilterEnum.Ignore });
        _crosshair.AddChild(new ColorRect { Color = c, Size = new Vector2(2, 2), Position = new Vector2(-1, -1), MouseFilter = MouseFilterEnum.Ignore });
    }

    ScopeView _scope = null!;
    void BuildScope()
    {
        _scope = new ScopeView { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _scope.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(_scope);
        MoveChild(_scope, 1);   // above the world, below the HUD text
    }

    ColorRect? _flashRect;
    /// <summary>A full-screen flash that fades out (explosions close by).</summary>
    public void Flash(Color c, float alpha)
    {
        if (_flashRect is null)
        {
            _flashRect = new ColorRect { MouseFilter = MouseFilterEnum.Ignore };
            _flashRect.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            AddChild(_flashRect);
        }
        _flashRect.Color = new Color(c, alpha);
        var tw = CreateTween();
        tw.TweenProperty(_flashRect, "color:a", 0f, 0.9f).SetEase(Tween.EaseType.Out);
    }

    public void SetScope(bool on, float magnification = 0)
    {
        if (_scope.Visible != on) _scope.Visible = on;
        if (on && Mathf.Abs(_scope.Mag - magnification) > 0.05f) { _scope.Mag = magnification; _scope.QueueRedraw(); }
    }

    /// <summary>
    /// Looking through a rifle scope: black everywhere except a round eyepiece, a thin dark rim and a soft edge
    /// shadow, with a duplex reticle (thick outer posts, fine centre cross) and a small centre dot.
    /// </summary>
    sealed partial class ScopeView : Control
    {
        public float Mag;

        public override void _Draw()
        {
            var size = Size;
            var c = size / 2;
            var r = Mathf.Min(size.X, size.Y) * 0.46f;
            var black = new Color(0, 0, 0);
            // Outside the eyepiece: a thick ring polygon fills everything beyond the circle.
            const int n = 96;
            var ring = new Vector2[n * 2 + 2];
            var far = size.Length();
            for (var i = 0; i <= n; i++)
            {
                var a = Mathf.Tau * i / n;
                var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                ring[i] = c + d * r;
                ring[n * 2 + 1 - i] = c + d * far;
            }
            DrawColoredPolygon(ring, black);
            // Soft shadow inside the rim (eye relief).
            for (var k = 0; k < 14; k++)
                DrawArc(c, r - k * 2.2f, 0, Mathf.Tau, n, new Color(0, 0, 0, 0.5f * (1 - k / 14f)), 2.6f, true);
            DrawArc(c, r, 0, Mathf.Tau, n, new Color(0.05f, 0.05f, 0.05f), 3f, true);
            // Duplex reticle.
            var thin = new Color(0.02f, 0.02f, 0.02f, 0.95f);
            var gap = r * 0.42f;
            DrawLine(c - new Vector2(r, 0), c - new Vector2(gap, 0), thin, 5f);
            DrawLine(c + new Vector2(gap, 0), c + new Vector2(r, 0), thin, 5f);
            DrawLine(c + new Vector2(0, gap), c + new Vector2(0, r), thin, 5f);
            DrawLine(c - new Vector2(0, r), c - new Vector2(0, gap), thin, 3f);
            DrawLine(c - new Vector2(gap, 0), c + new Vector2(gap, 0), thin, 1.2f);
            DrawLine(c - new Vector2(0, gap), c + new Vector2(0, gap), thin, 1.2f);
            // Mil dots on the fine cross (range estimation).
            for (var i = 1; i <= 4; i++)
            {
                var o = gap * i / 5f;
                foreach (var p in new[] { new Vector2(o, 0), new Vector2(-o, 0), new Vector2(0, o) })
                    DrawCircle(c + p, 1.8f, thin);
            }
            DrawCircle(c, 1.6f, new Color(0.85f, 0.1f, 0.05f));
            // Magnification ring (the mouse wheel turns it).
            if (Mag > 0)
                DrawString(GetThemeDefaultFont(), c + new Vector2(-60, r + 34), $"{Mag:0.0}x  ·  roda do mouse: zoom", HorizontalAlignment.Center, 120, 13, new Color(1, 1, 1, 0.55f));
        }

        public override void _Notification(int what)
        {
            if (what == NotificationResized) QueueRedraw();
        }
    }

    void BuildPrompt()
    {
        _promptBox = Pill(new Color(0.02f, 0.02f, 0.02f, 0.45f), 8, 5, 6);
        _promptBox.SetAnchorsPreset(LayoutPreset.Center, true);
        _promptBox.GrowHorizontal = GrowDirection.Both;
        _promptBox.OffsetTop = 44; _promptBox.OffsetBottom = 44;
        _promptBox.Visible = false;
        AddChild(_promptBox);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 10);
        _promptBox.AddChild(row);
        var key = Pill(new Color(0.95f, 0.95f, 0.92f), 7, 0, 4);
        _promptKey = Ui.Label("E", 13, new Color(0.08f, 0.08f, 0.07f), HorizontalAlignment.Center);
        key.AddChild(_promptKey);
        row.AddChild(key);
        _promptText = Text("", 14, Bright);
        row.AddChild(_promptText);
    }

    // ------------------------------------------------------------------ state

    public void SetState(JsonElement s)
    {
        foreach (var (key, g) in _gauges) g.Set((float)s.GetProperty(key).GetDouble());
        _lowPulse = s.GetProperty("health").GetDouble() < 25 ? 1 : 0;

        _chips.QueueFreeChildren();
        if (s.GetProperty("bleeding").GetDouble() > 0) Chip("Sangrando", Ui.Danger);
        var inf = s.GetProperty("infection").GetDouble();
        if (inf > 0) Chip($"Infecção {inf:0}%", new Color(0.55f, 0.74f, 0.22f));
        if (s.GetProperty("legFracture").GetBoolean()) Chip("Perna fraturada", new Color(0.90f, 0.55f, 0.20f));
        if (s.GetProperty("armFracture").GetBoolean()) Chip("Braço fraturado", new Color(0.90f, 0.55f, 0.20f));
        var temp = s.GetProperty("temp").GetDouble();
        if (temp < 35.5) Chip($"Frio {temp:0.0}°C", new Color(0.40f, 0.62f, 0.92f));
        if (s.TryGetProperty("fever", out var fv) && fv.GetDouble() > 0) Chip($"Febre {Mathf.Max(temp, 37.8):0.0}°C — tome dipirona", new Color(0.95f, 0.42f, 0.30f));
        if (s.GetProperty("hunger").GetDouble() < 15) Chip("Faminto", new Color(0.93f, 0.68f, 0.32f));
        if (s.GetProperty("thirst").GetDouble() < 15) Chip("Desidratado", new Color(0.42f, 0.70f, 0.95f));
        if (s.TryGetProperty("invisible", out var inv) && inv.GetBoolean()) Chip(s.TryGetProperty("noclip", out var nc) && nc.GetBoolean() ? "Invisível · voo" : "Invisível", new Color(0.55f, 0.8f, 0.95f));
        else if (s.GetProperty("invincible").GetBoolean()) Chip("Admin", new Color(0.66f, 0.50f, 0.90f));

        var weaponId = s.GetProperty("weapon").GetString() ?? "fists";
        _weapon.Text = weaponId == "fists" ? "" : s.GetProperty("weaponName").GetString()!.ToUpperInvariant();
        var magSize = s.GetProperty("magSize").GetInt32();
        var reloading = s.GetProperty("reloading").GetBoolean();
        if (magSize == 0) { _mag.Text = ""; _reserve.Text = ""; }
        else if (reloading) { _mag.Text = "··"; _mag.Modulate = Colors.White; _reserve.Text = "recarregando"; }
        else
        {
            var mag = s.GetProperty("mag").GetInt32();
            _mag.Text = mag.ToString();
            _mag.Modulate = mag == 0 ? new Color(1f, 0.4f, 0.35f) : mag <= magSize / 4 ? new Color(1f, 0.78f, 0.45f) : Colors.White;
            _reserve.Text = $"/ {s.GetProperty("reserve").GetInt32()}";
        }
        _mode.Text = ItemRules.Weapons.TryGetValue(weaponId, out var def) ? def.Mode switch { FireMode.Auto => "AUTO", FireMode.Melee => "", _ => "SEMI" } : "";
        for (var i = 0; i < 3; i++)
        {
            var on = WeaponModels.InSlot(weaponId, i + 1);
            _slots[i].Modulate = on ? new Color(1.25f, 1.25f, 1.25f) : Colors.White;
            _slots[i].GetParent<PanelContainer>().SelfModulate = on ? new Color(Ui.Accent.R, Ui.Accent.G, Ui.Accent.B, 8f) : Colors.White;
        }
    }

    void Chip(string text, Color color)
    {
        var p = Pill(new Color(0.02f, 0.02f, 0.02f, 0.40f), 9, 3, 10);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 6);
        row.AddChild(new ColorRect { Color = color, CustomMinimumSize = new Vector2(6, 6), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore });
        row.AddChild(Text(text, 11, Bright));
        p.AddChild(row);
        _chips.AddChild(p);
    }

    public void SetRegion(string name, int tier, float hour)
    {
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
    public string LastPrompt { get; private set; } = "";
    public void SetPrompt(string text)
    {
        LastPrompt = text ?? "";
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

    /// <summary>Driving: the cluster takes the weapon corner.</summary>
    public void SetDash(DashState? s)
    {
        if (s is { } d) { Dash.Set(d); if (_weaponBox.Visible) _weaponBox.Visible = false; }
        else { Dash.Clear(); if (!_weaponBox.Visible) _weaponBox.Visible = true; }
    }

    public void SetCrosshair(bool visible) => _crosshair.Visible = visible;

    public void Notice(string text, Color? color = null)
    {
        var card = Pill(new Color(0.02f, 0.02f, 0.02f, 0.45f), 14, 5, 6);
        card.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        card.AddChild(Text(text, 14, color ?? Bright, HorizontalAlignment.Center));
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

    Control? _banner;

    /// <summary>Test hook: the announcement banner state and the chat lines on screen.</summary>
    public string DebugText()
    {
        var lines = new System.Collections.Generic.List<string>();
        void Walk(Node n) { if (n is Label l) lines.Add(l.Text); else if (n is RichTextLabel r) lines.Add(r.GetParsedText()); foreach (var ch in n.GetChildren()) Walk(ch); }
        Walk(_chat);
        var banner = _banner is not null && IsInstanceValid(_banner);
        return $"banner={banner} chat=[{string.Join(" | ", lines)}]";
    }

    /// <summary>Server-wide announcement from an administrator: a wide banner under the compass for a few seconds.</summary>
    public void Announce(string from, string text)
    {
        _banner?.QueueFree();
        var box = Pill(new Color(0.02f, 0.02f, 0.02f, 0.72f), 22, 12, 8);
        box.SetAnchorsPreset(LayoutPreset.CenterTop, true);
        box.GrowHorizontal = GrowDirection.Both;
        box.OffsetTop = 86;
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 4);
        box.AddChild(col);
        col.AddChild(Text($"AVISO DO ADMINISTRADOR · {from.ToUpperInvariant()}", 12, new Color(0.95f, 0.55f, 0.2f), HorizontalAlignment.Center));
        var body = Text(text, 20, Bright, HorizontalAlignment.Center);
        body.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        body.CustomMinimumSize = new Vector2(Mathf.Min(720, 60 + text.Length * 11), 0);
        col.AddChild(body);
        AddChild(box);
        _banner = box;
        box.Modulate = new Color(1, 1, 1, 0);
        var tw = CreateTween();
        tw.TweenProperty(box, "modulate:a", 1.0, 0.3);
        tw.TweenInterval(9.0);
        tw.TweenProperty(box, "modulate:a", 0.0, 1.0);
        tw.TweenCallback(Callable.From(box.QueueFree));
        Sfx.Play2D(this, "click", -4, 0.8f);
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
            _helpTimer = _help.Modulate.A > 0.5f ? 0 : 25;
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("Hud.I");
        var dt = (float)delta;
        _hurtAlpha = Mathf.MoveToward(_hurtAlpha, 0, dt * 0.7f);
        // Low health: a slow heartbeat pulse at the edges.
        var pulse = _lowPulse * (0.18f + 0.12f * Mathf.Sin(Time.GetTicksMsec() * 0.006f));
        _hurt.Modulate = new Color(1, 1, 1, Mathf.Max(_hurtAlpha, pulse));
        _helpTimer -= delta;
        _help.Modulate = new Color(1, 1, 1, (float)Mathf.Clamp(_helpTimer, 0, 1));
    }

    /// <summary>
    /// Ring gauge with a drawn icon. Full and healthy it stays faint; it brightens as the value drops and pulses
    /// red under 20. Health is always fully visible.
    /// </summary>
    partial class Gauge : Control
    {
        public enum Icon { Heart, Food, Drop, Bolt, Lungs }
        public Icon Kind;
        public Color Fill;
        public bool Always;
        float _value = 100, _shown = 100;

        public void Set(float v) { _value = Mathf.Clamp(v, 0, 100); SetProcess(true); }

        public override void _Process(double delta)
        {
            using var __prof = Ashkarrow.Core.Prof.S("Hud.I");
            _shown = Mathf.MoveToward(_shown, _value, (float)delta * 120f);
            var urgent = _value < 20;
            var target = Always || _value < 70 ? 1f : 0.45f;
            Modulate = new Color(1, 1, 1, Mathf.MoveToward(Modulate.A, target, (float)delta * 2f));
            QueueRedraw();
            if (!urgent && Mathf.IsEqualApprox(_shown, _value) && Mathf.IsEqualApprox(Modulate.A, target)) SetProcess(false);
        }

        public override void _Draw()
        {
            var c = Size / 2;
            var r = Mathf.Min(Size.X, Size.Y) / 2 - 3;
            var frac = _shown / 100f;
            var urgent = _value < 20;
            var pulse = urgent ? 0.55f + 0.45f * Mathf.Sin(Time.GetTicksMsec() * 0.008f) : 1f;
            var fill = urgent ? new Color(1f, 0.32f, 0.28f) : Fill;

            DrawCircle(c, r + 2, new Color(0, 0, 0, 0.32f));
            DrawArc(c, r - 1, 0, Mathf.Tau, 48, new Color(1, 1, 1, 0.13f), 3, true);
            if (frac > 0.002f)
                DrawArc(c, r - 1, -Mathf.Pi / 2, -Mathf.Pi / 2 + Mathf.Tau * frac, 48, fill with { A = pulse }, 3, true);

            var ic = (urgent ? fill : new Color(1, 1, 1, 0.9f)) with { A = urgent ? pulse : 0.9f };
            var s = r * 0.5f;
            Vector2 P(float x, float y) => c + new Vector2(x, y) * s;
            switch (Kind)
            {
                case Icon.Heart:
                    DrawCircle(P(-0.30f, -0.18f), s * 0.33f, ic);
                    DrawCircle(P(0.30f, -0.18f), s * 0.33f, ic);
                    DrawColoredPolygon([P(-0.62f, -0.08f), P(0.62f, -0.08f), P(0, 0.62f)], ic);
                    break;
                case Icon.Drop:
                    DrawCircle(P(0, 0.22f), s * 0.40f, ic);
                    DrawColoredPolygon([P(-0.38f, 0.12f), P(0.38f, 0.12f), P(0, -0.66f)], ic);
                    break;
                case Icon.Food:
                    // Fork and knife.
                    DrawLine(P(-0.32f, -0.62f), P(-0.32f, 0.62f), ic, s * 0.16f);
                    foreach (var x in new[] { -0.50f, -0.32f, -0.14f }) DrawLine(P(x, -0.62f), P(x, -0.22f), ic, s * 0.10f);
                    DrawArc(P(-0.32f, -0.22f), s * 0.18f, 0, Mathf.Pi, 8, ic, s * 0.10f);
                    DrawColoredPolygon([P(0.28f, -0.64f), P(0.46f, -0.30f), P(0.42f, 0.0f), P(0.30f, 0.0f)], ic);
                    DrawLine(P(0.34f, -0.05f), P(0.34f, 0.62f), ic, s * 0.16f);
                    break;
                case Icon.Bolt:
                    DrawColoredPolygon([P(0.12f, -0.70f), P(-0.40f, 0.10f), P(-0.04f, 0.10f), P(-0.14f, 0.70f), P(0.40f, -0.12f), P(0.04f, -0.12f)], ic);
                    break;
                case Icon.Lungs:
                    DrawLine(P(0, -0.66f), P(0, -0.05f), ic, s * 0.14f);
                    DrawColoredPolygon([P(-0.08f, -0.25f), P(-0.55f, -0.05f), P(-0.66f, 0.45f), P(-0.36f, 0.62f), P(-0.10f, 0.38f)], ic);
                    DrawColoredPolygon([P(0.08f, -0.25f), P(0.55f, -0.05f), P(0.66f, 0.45f), P(0.36f, 0.62f), P(0.10f, 0.38f)], ic);
                    break;
            }
        }
    }

    /// <summary>Thin horizontal compass without a box: ticks every 15°, letters at 45°, the heading in degrees under the centre.</summary>
    partial class Compass : Control
    {
        float _heading;
        public float Heading { get => _heading; set { if (Mathf.Abs(Mathf.AngleDifference(Mathf.DegToRad(value), Mathf.DegToRad(_heading))) > 0.002f) { _heading = value; QueueRedraw(); } } }

        static readonly string[] Names = ["N", "NE", "L", "SE", "S", "SO", "O", "NO"];
        public float? Marker;
        public float MarkerDistance;

        void Str(Font font, float x, float y, string s, int size, Color col)
        {
            var tw = font.GetStringSize(s, HorizontalAlignment.Left, -1, size).X;
            var at = new Vector2(x - tw / 2, y);
            DrawStringOutline(font, at, s, HorizontalAlignment.Left, -1, size, 4, new Color(0, 0, 0, 0.35f * col.A));
            DrawString(font, at, s, HorizontalAlignment.Left, -1, size, col);
        }

        public override void _Draw()
        {
            var font = ThemeDB.FallbackFont;
            var w = Size.X;
            var mid = w / 2;
            const float pxPerDeg = 3.0f;
            var start = Mathf.FloorToInt((_heading - mid / pxPerDeg) / 15f) * 15;
            for (var deg = start; deg <= _heading + mid / pxPerDeg + 15; deg += 15)
            {
                var x = mid + (deg - _heading) * pxPerDeg;
                var norm = ((deg % 360) + 360) % 360;
                var fade = Mathf.Clamp(1f - Mathf.Abs(x - mid) / mid, 0, 1);
                fade *= fade * (3 - 2 * fade);
                if (norm % 45 == 0)
                {
                    var label = Names[norm / 45];
                    var col = (norm == 0 ? new Color(1f, 0.62f, 0.32f) : Colors.White) with { A = 0.95f * fade };
                    Str(font, x, 18, label, label.Length == 1 ? 15 : 12, col);
                }
                else DrawLine(new Vector2(x, 7), new Vector2(x, 13), new Color(1, 1, 1, 0.55f * fade), 1.5f);
            }
            DrawLine(new Vector2(mid, 22), new Vector2(mid, 27), new Color(1, 1, 1, 0.9f), 2);
            Str(font, mid, 40, $"{Mathf.RoundToInt(_heading) % 360}", 11, new Color(1, 1, 1, 0.75f));
            if (Marker is { } m)
            {
                var off = Mathf.Clamp(Mathf.Wrap(m - _heading, -180f, 180f) * pxPerDeg, -mid + 10, mid - 10);
                var x = mid + off;
                var pin = new Color(1f, 0.78f, 0.25f);
                DrawColoredPolygon([new Vector2(x, 0), new Vector2(x + 5, 6), new Vector2(x, 12), new Vector2(x - 5, 6)], pin);
                Str(font, x, 40, $"{MarkerDistance:0} m", 10, pin);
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
