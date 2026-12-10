using System;
using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// Main menu. Returning players log in with user and password and go straight into the server. New players open the
/// character creator: first name, last name, the survivor (browsed on the right), user and password — the account
/// is created, the name and survivor are given to the character on the first join, and the game connects.
/// </summary>
public partial class MainMenu : Control
{
    public Action<string, string, string, bool>? OnAuth;        // backendUrl, user, pass, register
    public Action? OnHost;
    public Action<string>? OnJoin;
    public Action? OnQuit;

    LineEdit _user = null!, _pass = null!, _first = null!, _last = null!, _newUser = null!, _newPass = null!, _newPass2 = null!;
    Label _status = null!;
    VBoxContainer _authBox = null!, _playBox = null!, _createBox = null!;
    /// <summary>Connect as soon as the login succeeds (the menu path; tests may turn it off).</summary>
    public bool AutoConnect { get; set; } = true;
    Label _who = null!;
    Button _connectBtn = null!;
    bool _canHost;
    CharacterSelect _picker = null!;

    /// <summary>The survivor currently selected in the picker.</summary>
    public string SelectedCharacter => _picker.Selected;
    public void SelectCharacter(string id) => _picker.Select(id, notify: true);

    public string BackendUrl { get; set; } = "http://localhost:5032";
    public string LastUser { get; set; } = "";
    /// <summary>Game server joined by CONECTAR when this computer cannot host (ASHKARROW_SERVER, default this machine).</summary>
    public string ServerAddress { get; set; } = "127.0.0.1";

    Control _photoHolder = null!;
    TextureRect? _photo, _fog;
    double _t;

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("Screens.I");
        _t += delta;
        var s = _photoHolder.Size;
        if (_photo is not null)
        {
            var zoom = 1.06f + 0.04f * Mathf.Sin((float)_t * 0.06f);
            _photo.Size = s * zoom;
            _photo.Position = -(s * (zoom - 1)) * new Vector2(0.5f + 0.35f * Mathf.Sin((float)_t * 0.045f), 0.5f);
        }
        if (_fog is not null)
        {
            _fog.Size = s + new Vector2(512, 0);
            _fog.Position = new Vector2(-Mathf.PosMod((float)_t * 14f, 512f), 0);
        }
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        var bg = new ColorRect { Color = new Color(0.025f, 0.028f, 0.028f) };
        bg.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(bg);
        // A photo of the world, slowly drifting, graded dark so the survivor and the menu stand out.
        _photoHolder = new Control { ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
        _photoHolder.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_photoHolder);
        if (LoadingScreen.Backdrop() is { } tex)
        {
            _photo = new TextureRect { Texture = tex, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, MouseFilter = MouseFilterEnum.Ignore, Modulate = new Color(0.8f, 0.8f, 0.79f) };
            _photoHolder.AddChild(_photo);
        }
        AddChild(LoadingScreen.Shade(new Color(0.01f, 0.01f, 0.01f), 0.0f, 0.1f, 0.85f, vertical: true));
        AddChild(LoadingScreen.Vignette(0.75f));
        // Drifting ash and fog over the photo.
        var fog = new TextureRect
        {
            Texture = new NoiseTexture2D { Width = 512, Height = 256, Seamless = true, Noise = new FastNoiseLite { Frequency = 0.012f, FractalOctaves = 4 }, ColorRamp = new Gradient { Offsets = [0.35f, 1f], Colors = [new Color(1, 1, 1, 0), new Color(0.8f, 0.82f, 0.85f, 0.16f)] } },
            StretchMode = TextureRect.StretchModeEnum.Tile, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = MouseFilterEnum.Ignore,
        };
        _fog = fog;
        _photoHolder.AddChild(fog);

        // The survivor, lit in a dark space, fills the screen behind the menu.
        _picker = new CharacterSelect();
        AddChild(_picker);

        // Darken the left side so the menu reads cleanly over the scene.
        var shade = new TextureRect
        {
            Texture = new GradientTexture2D
            {
                Gradient = new Gradient { Offsets = [0f, 0.38f, 0.62f], Colors = [new Color(0.015f, 0.016f, 0.016f, 0.94f), new Color(0.015f, 0.016f, 0.016f, 0.72f), new Color(0.015f, 0.016f, 0.016f, 0)] },
                FillFrom = new Vector2(0, 0.5f), FillTo = new Vector2(1, 0.5f), Width = 512, Height = 4,
            },
            StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = MouseFilterEnum.Ignore,
        };
        shade.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(shade);

        var left = new VBoxContainer();
        left.SetAnchorsPreset(LayoutPreset.LeftWide, true);
        left.OffsetLeft = 120; left.OffsetRight = 560; left.OffsetTop = 0; left.OffsetBottom = 0;
        left.Alignment = BoxContainer.AlignmentMode.Center;
        left.AddThemeConstantOverride("separation", 12);
        AddChild(left);

        var title = Ui.Label("ASHKARROW", 52, new Color(0.94f, 0.93f, 0.90f));
        title.AddThemeConstantOverride("outline_size", 0);
        title.LabelSettings = new LabelSettings { FontSize = 52, FontColor = new Color(0.94f, 0.93f, 0.90f) };
        left.AddChild(Spaced(title, 14));
        var tag = new HBoxContainer();
        tag.AddThemeConstantOverride("separation", 12);
        tag.AddChild(new ColorRect { Color = Ui.Accent, CustomMinimumSize = new Vector2(28, 2), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        tag.AddChild(Ui.Label("SOBREVIVA  ·  CONSTRUA  ·  RESISTA", 12, Ui.Muted));
        left.AddChild(tag);
        left.AddChild(new Control { CustomMinimumSize = new Vector2(0, 44) });

        _authBox = new VBoxContainer();
        _authBox.AddThemeConstantOverride("separation", 8);
        left.AddChild(_authBox);
        _user = Field(_authBox, "Usuário", LastUser);
        _pass = Field(_authBox, "Senha", "");
        _pass.Secret = true;
        _pass.TextSubmitted += _ => Submit(false);
        _authBox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 8) });
        _authBox.AddChild(Primary("ENTRAR NO SERVIDOR", () => Submit(false)));
        _authBox.AddChild(Ghost("CRIAR PERSONAGEM", ShowCreator));

        // Character creator.
        _createBox = new VBoxContainer { Visible = false };
        _createBox.AddThemeConstantOverride("separation", 6);
        left.AddChild(_createBox);
        _createBox.AddChild(Ui.Label("CRIAR PERSONAGEM", 18, Ui.Accent));
        _createBox.AddChild(Ui.Label("Escolha o sobrevivente com as setas ao lado.", 12, Ui.Muted));
        var names = new HBoxContainer();
        names.AddThemeConstantOverride("separation", 10);
        var firstCol = new VBoxContainer();
        var lastCol = new VBoxContainer();
        names.AddChild(firstCol);
        names.AddChild(lastCol);
        _createBox.AddChild(names);
        _first = Field(firstCol, "Nome", "");
        _last = Field(lastCol, "Sobrenome", "");
        _first.CustomMinimumSize = _last.CustomMinimumSize = new Vector2(ColumnWidth / 2 - 5, 42);
        _newUser = Field(_createBox, "Usuário (para entrar)", "");
        _newPass = Field(_createBox, "Senha", "");
        _newPass.Secret = true;
        _newPass2 = Field(_createBox, "Confirmar senha", "");
        _newPass2.Secret = true;
        _newPass2.TextSubmitted += _ => Create();
        _createBox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
        _createBox.AddChild(Primary("CRIAR E ENTRAR", Create));
        _createBox.AddChild(TextButton("‹  Já tenho conta — entrar", ShowLogin));

        _playBox = new VBoxContainer { Visible = false };
        _playBox.AddThemeConstantOverride("separation", 10);
        left.AddChild(_playBox);
        var whoRow = new HBoxContainer();
        whoRow.AddThemeConstantOverride("separation", 8);
        whoRow.AddChild(new ColorRect { Color = new Color(0.45f, 0.78f, 0.42f), CustomMinimumSize = new Vector2(7, 7), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        _who = Ui.Label("", 13, Ui.Muted);
        whoRow.AddChild(_who);
        _playBox.AddChild(whoRow);
        _playBox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4) });
        _playBox.AddChild(Caption("ENTRANDO NO SERVIDOR…"));
        _playBox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 2) });
        _connectBtn = Primary("CONECTAR", Connect);
        _connectBtn.CustomMinimumSize = new Vector2(ColumnWidth, 54);
        _connectBtn.AddThemeFontSizeOverride("font_size", 18);
        _playBox.AddChild(_connectBtn);

        var footer = Ui.Label("Ashkarrow · build de desenvolvimento  ·  servidor local", 11, new Color(1, 1, 1, 0.35f));
        footer.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft);
        footer.OffsetLeft = 120; footer.OffsetTop = -40; footer.OffsetBottom = -20; footer.OffsetRight = 700;
        AddChild(footer);

        _status = Ui.Label("", 13, Ui.Accent);
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _status.CustomMinimumSize = new Vector2(400, 0);
        left.AddChild(_status);
    }

    /// <summary>Hosts the match on a computer with the server key (run-local.ps1), otherwise joins the game server.</summary>
    void Connect()
    {
        if (_canHost) OnHost?.Invoke();
        else OnJoin?.Invoke(ServerAddress);
    }

    const float ColumnWidth = 380;

    static Control Spaced(Label l, int spacing)
    {
        // Wide tracking for the logo.
        l.Text = string.Join(" ", l.Text.ToCharArray());
        l.LabelSettings!.FontSize = 46;
        l.LabelSettings.LineSpacing = 0;
        l.AddThemeConstantOverride("line_spacing", spacing);
        return l;
    }

    static StyleBoxFlat Flat(Color bg, Color border, int bottomOnly = -1, int radius = 3)
    {
        var s = new StyleBoxFlat
        {
            BgColor = bg, BorderColor = border,
            CornerRadiusTopLeft = radius, CornerRadiusTopRight = radius, CornerRadiusBottomLeft = radius, CornerRadiusBottomRight = radius,
            ContentMarginLeft = 14, ContentMarginRight = 14, ContentMarginTop = 8, ContentMarginBottom = 8,
        };
        if (bottomOnly >= 0) s.BorderWidthBottom = bottomOnly;
        else { s.BorderWidthLeft = 1; s.BorderWidthTop = 1; s.BorderWidthRight = 1; s.BorderWidthBottom = 1; }
        return s;
    }

    static Button Primary(string text, Action onPressed)
    {
        var b = new Button { Text = text, CustomMinimumSize = new Vector2(ColumnWidth, 46), FocusMode = FocusModeEnum.None, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        b.AddThemeStyleboxOverride("normal", Flat(Ui.Accent, Ui.Accent));
        b.AddThemeStyleboxOverride("hover", Flat(Ui.Accent.Lightened(0.12f), Ui.Accent.Lightened(0.12f)));
        b.AddThemeStyleboxOverride("pressed", Flat(Ui.Accent.Darkened(0.15f), Ui.Accent.Darkened(0.15f)));
        b.AddThemeStyleboxOverride("disabled", Flat(new Color(1, 1, 1, 0.06f), new Color(1, 1, 1, 0.06f)));
        b.AddThemeColorOverride("font_color", new Color(0.07f, 0.05f, 0.03f));
        b.AddThemeColorOverride("font_hover_color", new Color(0.04f, 0.03f, 0.02f));
        b.AddThemeColorOverride("font_pressed_color", new Color(0.04f, 0.03f, 0.02f));
        b.AddThemeFontSizeOverride("font_size", 15);
        b.Pressed += onPressed;
        return b;
    }

    static Button Ghost(string text, Action onPressed)
    {
        var b = new Button { Text = text, CustomMinimumSize = new Vector2(ColumnWidth, 42), FocusMode = FocusModeEnum.None, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        b.AddThemeStyleboxOverride("normal", Flat(new Color(1, 1, 1, 0.03f), new Color(1, 1, 1, 0.16f)));
        b.AddThemeStyleboxOverride("hover", Flat(new Color(1, 1, 1, 0.07f), Ui.Accent));
        b.AddThemeStyleboxOverride("pressed", Flat(new Color(1, 1, 1, 0.02f), Ui.Accent));
        b.AddThemeColorOverride("font_hover_color", Colors.White);
        b.AddThemeFontSizeOverride("font_size", 14);
        b.Pressed += onPressed;
        return b;
    }

    static Button TextButton(string text, Action onPressed)
    {
        var b = new Button { Text = text, Flat = true, FocusMode = FocusModeEnum.None };
        foreach (var s in new[] { "normal", "hover", "pressed" }) b.AddThemeStyleboxOverride(s, new StyleBoxEmpty());
        b.AddThemeColorOverride("font_color", Ui.Muted);
        b.AddThemeColorOverride("font_hover_color", Ui.Accent);
        b.AddThemeFontSizeOverride("font_size", 13);
        b.Pressed += onPressed;
        return b;
    }

    static Label Caption(string text) => Ui.Label(text, 10, new Color(1, 1, 1, 0.4f));

    static LineEdit InputField(string value)
    {
        var e = new LineEdit { Text = value, CustomMinimumSize = new Vector2(ColumnWidth, 42) };
        e.AddThemeStyleboxOverride("normal", Flat(new Color(1, 1, 1, 0.04f), new Color(1, 1, 1, 0.22f), 1, 2));
        e.AddThemeStyleboxOverride("focus", Flat(new Color(1, 1, 1, 0.06f), Ui.Accent, 2, 2));
        return e;
    }

    static LineEdit Field(VBoxContainer parent, string label, string value)
    {
        parent.AddChild(Caption(label.ToUpperInvariant()));
        var e = InputField(value);
        e.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        parent.AddChild(e);
        return e;
    }

    void Submit(bool register)
    {
        if (_user.Text.Trim() == "" || _pass.Text == "") { SetStatus("Informe usuário e senha."); return; }
        SetStatus(register ? "Criando conta…" : "Entrando…");
        OnAuth?.Invoke(BackendUrl, _user.Text.Trim(), _pass.Text, register);
    }

    void ShowCreator()
    {
        _authBox.Visible = false;
        _createBox.Visible = true;
        _picker.PickerVisible = true;
        SetStatus("");
        _first.GrabFocus();
    }

    void ShowLogin()
    {
        _createBox.Visible = false;
        _authBox.Visible = true;
        _picker.PickerVisible = false;
        SetStatus("");
    }

    /// <summary>Test hook: the creator filled in (password left empty).</summary>
    public void DebugShowCreator(string first, string last, string user)
    {
        ShowCreator();
        _first.Text = first; _last.Text = last; _newUser.Text = user;
    }

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    void Create()
    {
        var first = Cap(_first.Text.Trim());
        var last = Cap(_last.Text.Trim());
        var user = _newUser.Text.Trim();
        bool Letters(string t) => t.Length >= 2 && System.Linq.Enumerable.All(t, c => char.IsLetter(c) || c is '\'' or '-' or ' ');
        if (!Letters(first) || !Letters(last)) { SetStatus("Digite nome e sobrenome (só letras, 2 ou mais cada)."); return; }
        if ((first + " " + last).Length > 32) { SetStatus("Nome completo muito longo (máximo 32 letras)."); return; }
        if (user.Length < 3) { SetStatus("O usuário precisa de 3 caracteres ou mais."); return; }
        if (_newPass.Text.Length < 8) { SetStatus("A senha precisa de 8 caracteres ou mais."); return; }
        if (_newPass.Text != _newPass2.Text) { SetStatus("As senhas não conferem."); return; }
        CharacterChoice.SetName(user, $"{first} {last}");
        CharacterChoice.SetModel(user, _picker.Selected);
        _user.Text = user;
        _pass.Text = _newPass.Text;
        SetStatus("Criando personagem…");
        OnAuth?.Invoke(BackendUrl, user, _newPass.Text, true);
    }

    public void SetStatus(string text) => _status.Text = text;

    public void ShowPlay(string username, bool canHost)
    {
        _authBox.Visible = false;
        _createBox.Visible = false;
        _playBox.Visible = true;
        _picker.PickerVisible = false;
        var name = CharacterChoice.NameFor(username);
        _who.Text = name is null ? $"Conectado como {username}" : $"{name}  ·  {username}";
        _canHost = canHost;
        SetStatus("");
        if (AutoConnect) CallDeferred(MethodName.Connect);
    }
}

public partial class DeathScreen : Control
{
    public Action? OnRespawn;
    Label _cause = null!;
    Label _time = null!;
    Button _button = null!;
    ColorRect _fade = null!;
    Control _card = null!;
    double _shownAt;
    double _aliveSince = Time.GetTicksMsec() / 1000.0;

    const string VignetteShader = """
        shader_type canvas_item;
        uniform float t = 1.0;
        void fragment() {
            vec2 d = UV - vec2(0.5);
            float r = length(d * vec2(1.0, 0.8));
            float v = smoothstep(0.15, 0.85, r);
            // Desaturated dark-red veil, heavier at the edges.
            COLOR = vec4(mix(vec3(0.05, 0.0, 0.0), vec3(0.16, 0.0, 0.0), v), (0.55 + 0.4 * v) * t);
        }
        """;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        Visible = false;
        _fade = new ColorRect { Material = new ShaderMaterial { Shader = new Shader { Code = VignetteShader } }, MouseFilter = MouseFilterEnum.Stop };
        _fade.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(_fade);

        _card = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        _card.SetAnchorsPreset(LayoutPreset.Center, true);
        _card.OffsetLeft = -360; _card.OffsetRight = 360; _card.OffsetTop = -170; _card.OffsetBottom = 170;
        _card.AddThemeConstantOverride("separation", 10);
        AddChild(_card);

        var title = Ui.Label("VOCÊ MORREU", 64, new Color(0.82f, 0.13f, 0.1f), HorizontalAlignment.Center);
        title.AddThemeConstantOverride("shadow_offset_x", 0);
        title.AddThemeConstantOverride("shadow_offset_y", 3);
        title.AddThemeConstantOverride("shadow_outline_size", 14);
        title.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.85f));
        _card.AddChild(title);

        // Thin red rule that fades at both ends.
        var rule = new TextureRect
        {
            Texture = new GradientTexture2D
            {
                Width = 520, Height = 2,
                Gradient = new Gradient { Offsets = [0f, 0.5f, 1f], Colors = [new Color(0.8f, 0.15f, 0.1f, 0), new Color(0.8f, 0.15f, 0.1f, 0.9f), new Color(0.8f, 0.15f, 0.1f, 0)] },
            },
            StretchMode = TextureRect.StretchModeEnum.Scale, CustomMinimumSize = new Vector2(520, 2), SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
        };
        _card.AddChild(rule);

        _cause = Ui.Label("", 20, Ui.Text, HorizontalAlignment.Center);
        _card.AddChild(_cause);
        _time = Ui.Label("", 14, Ui.Muted, HorizontalAlignment.Center);
        _card.AddChild(_time);
        _card.AddChild(new Control { CustomMinimumSize = new Vector2(0, 8) });
        _card.AddChild(Ui.Label("Seu equipamento ficou no corpo. Outros jogadores podem saqueá-lo.", 13, new Color(0.7f, 0.66f, 0.62f), HorizontalAlignment.Center));
        _card.AddChild(new Control { CustomMinimumSize = new Vector2(0, 14) });

        _button = Ui.Button("RENASCER", () => OnRespawn?.Invoke(), 260);
        _button.CustomMinimumSize = new Vector2(260, 46);
        _button.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        _button.AddThemeFontSizeOverride("font_size", 17);
        var normal = Ui.Box(new Color(0.12f, 0.02f, 0.02f, 0.85f), new Color(0.75f, 0.16f, 0.12f, 0.9f), 1, 10);
        var hover = Ui.Box(new Color(0.42f, 0.06f, 0.05f, 0.95f), new Color(0.95f, 0.3f, 0.22f), 1, 10);
        var off = Ui.Box(new Color(0.08f, 0.04f, 0.04f, 0.6f), new Color(0.35f, 0.12f, 0.1f, 0.6f), 1, 10);
        _button.AddThemeStyleboxOverride("normal", normal);
        _button.AddThemeStyleboxOverride("hover", hover);
        _button.AddThemeStyleboxOverride("pressed", hover);
        _button.AddThemeStyleboxOverride("disabled", off);
        _button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        _card.AddChild(_button);
    }

    /// <summary>Call when the player (re)spawns, for the "survived for" line.</summary>
    public void MarkAlive() => _aliveSince = Time.GetTicksMsec() / 1000.0;

    public void Show(string cause)
    {
        _cause.Text = cause;
        var lived = Time.GetTicksMsec() / 1000.0 - _aliveSince;
        var h = (int)(lived / 3600); var m = (int)(lived / 60) % 60;
        _time.Text = h > 0 ? $"Sobreviveu {h} h {m} min" : $"Sobreviveu {Math.Max(m, 0)} min";
        Visible = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        _shownAt = Time.GetTicksMsec() / 1000.0;
        Modulate = new Color(1, 1, 1, 0);
        CreateTween().TweenProperty(this, "modulate:a", 1f, 1.2f).SetTrans(Tween.TransitionType.Sine);
        // The cursor reappears at the screen centre, on top of the button: block accidental clicks for a moment.
        _button.Disabled = true;
    }

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("Screens.I");
        if (!Visible || !_button.Disabled) return;
        var left = 3.0 - (Time.GetTicksMsec() / 1000.0 - _shownAt);
        if (left <= 0) { _button.Disabled = false; _button.Text = "RENASCER"; }
        else _button.Text = $"RENASCER ({Math.Ceiling(left):0})";
    }

    public void Close()
    {
        Visible = false;
        Input.MouseMode = Input.MouseModeEnum.Captured;
        MarkAlive();
    }
}

public partial class PauseMenu : Control
{
    public Action? OnResume, OnLeave;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        Visible = false;
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.6f) };
        dim.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(dim);
        var v = new VBoxContainer();
        v.SetAnchorsPreset(LayoutPreset.Center, true);
        v.OffsetLeft = -160; v.OffsetRight = 160; v.OffsetTop = -100; v.OffsetBottom = 100;
        v.AddThemeConstantOverride("separation", 10);
        AddChild(v);
        v.AddChild(Ui.Label("PAUSA", 26, Ui.Text, HorizontalAlignment.Center));
        v.AddChild(Ui.Label("O mundo continua — você não está seguro.", 12, Ui.Muted, HorizontalAlignment.Center));
        var gfx = new GraphicsPanel { Visible = false };
        gfx.SetAnchorsPreset(LayoutPreset.Center, true);
        gfx.OffsetLeft = -230; gfx.OffsetRight = 230; gfx.OffsetTop = -260; gfx.OffsetBottom = 260;
        gfx.OnClose = () => { gfx.Visible = false; v.Visible = true; };
        AddChild(gfx);
        v.AddChild(Ui.Button("CONTINUAR", () => OnResume?.Invoke()));
        v.AddChild(Ui.Button("GRÁFICOS", () => { v.Visible = false; gfx.Visible = true; }));
        v.AddChild(Ui.Button("SAIR DA PARTIDA", () => OnLeave?.Invoke()));
        VisibilityChanged += () => { if (!Visible) { gfx.Visible = false; v.Visible = true; } };
    }
}
