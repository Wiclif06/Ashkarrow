using System;
using Godot;

namespace Ashkarrow.UI;

/// <summary>Main menu: login/registration against the backend, then host a local match or join one.</summary>
public partial class MainMenu : Control
{
    public Action<string, string, string, bool>? OnAuth;        // backendUrl, user, pass, register
    public Action? OnHost;
    public Action<string>? OnJoin;
    public Action? OnQuit;

    LineEdit _url = null!, _user = null!, _pass = null!, _ip = null!;
    Label _status = null!;
    VBoxContainer _authBox = null!, _playBox = null!;
    Label _who = null!;
    Button _hostBtn = null!;
    CharacterSelect _picker = null!;
    GraphicsPanel _gfx = null!;

    /// <summary>The survivor currently selected in the picker.</summary>
    public string SelectedCharacter => _picker.Selected;
    public void SelectCharacter(string id) => _picker.Select(id, notify: true);

    public string BackendUrl { get; set; } = "http://localhost:5032";
    public string LastUser { get; set; } = "";

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        var bg = new ColorRect { Color = new Color(0.025f, 0.028f, 0.028f) };
        bg.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(bg);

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
        _url = Field(_authBox, "Servidor de contas", BackendUrl);
        _user = Field(_authBox, "Usuário", LastUser);
        _pass = Field(_authBox, "Senha", "");
        _pass.Secret = true;
        _pass.TextSubmitted += _ => Submit(false);
        _authBox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 8) });
        _authBox.AddChild(Primary("ENTRAR", () => Submit(false)));
        _authBox.AddChild(Ghost("CRIAR CONTA", () => Submit(true)));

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
        _hostBtn = Primary("JOGAR  ·  HOSPEDAR PARTIDA", () => OnHost?.Invoke());
        _playBox.AddChild(_hostBtn);
        _playBox.AddChild(new Control { CustomMinimumSize = new Vector2(0, 6) });
        _playBox.AddChild(Caption("ENTRAR NO SERVIDOR DE UM AMIGO"));
        var joinRow = new HBoxContainer();
        joinRow.AddThemeConstantOverride("separation", 8);
        _ip = InputField("127.0.0.1");
        _ip.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _ip.TextSubmitted += t => OnJoin?.Invoke(t.Trim());
        joinRow.AddChild(_ip);
        var join = Ghost("CONECTAR", () => OnJoin?.Invoke(_ip.Text.Trim()));
        join.CustomMinimumSize = new Vector2(130, 42);
        joinRow.AddChild(join);
        _playBox.AddChild(joinRow);

        _status = Ui.Label("", 13, Ui.Accent);
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _status.CustomMinimumSize = new Vector2(400, 0);
        left.AddChild(_status);
        left.AddChild(new Control { CustomMinimumSize = new Vector2(0, 26) });
        var bottom = new HBoxContainer();
        bottom.AddThemeConstantOverride("separation", 26);
        bottom.AddChild(TextButton("GRÁFICOS", () => _gfx.Visible = !_gfx.Visible));
        bottom.AddChild(TextButton("SAIR", () => OnQuit?.Invoke()));
        left.AddChild(bottom);

        _gfx = new GraphicsPanel { Visible = false };
        _gfx.SetAnchorsPreset(LayoutPreset.Center, true);
        _gfx.OffsetLeft = -230; _gfx.OffsetRight = 230; _gfx.OffsetTop = -260; _gfx.OffsetBottom = 260;
        _gfx.OnClose = () => _gfx.Visible = false;
        AddChild(_gfx);

        var ver = Ui.Label("protótipo · build de desenvolvimento", 11, new Color(1, 1, 1, 0.3f), HorizontalAlignment.Right);
        ver.SetAnchorsPreset(LayoutPreset.BottomRight, true);
        ver.OffsetLeft = -420; ver.OffsetTop = -36; ver.OffsetRight = -30; ver.OffsetBottom = -14;
        AddChild(ver);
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
        OnAuth?.Invoke(_url.Text.Trim(), _user.Text.Trim(), _pass.Text, register);
    }

    public void SetStatus(string text) => _status.Text = text;

    public void ShowPlay(string username, bool canHost)
    {
        _authBox.Visible = false;
        _playBox.Visible = true;
        _picker.PickerVisible = true;
        _who.Text = $"Conectado como {username}";
        _hostBtn.Disabled = !canHost;
        _hostBtn.TooltipText = canHost ? "" : "Este computador não tem a chave de servidor configurada (use run-local.ps1).";
        SetStatus(canHost ? "" : "Para hospedar, inicie o jogo pelo script run-local.ps1.");
    }
}

public partial class DeathScreen : Control
{
    public Action? OnRespawn;
    Label _cause = null!;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        Visible = false;
        var dim = new ColorRect { Color = new Color(0.02f, 0, 0, 0.78f) };
        dim.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(dim);
        var v = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        v.SetAnchorsPreset(LayoutPreset.Center, true);
        v.OffsetLeft = -300; v.OffsetRight = 300; v.OffsetTop = -120; v.OffsetBottom = 120;
        v.AddThemeConstantOverride("separation", 14);
        AddChild(v);
        v.AddChild(Ui.Label("VOCÊ MORREU", 44, Ui.Danger, HorizontalAlignment.Center));
        _cause = Ui.Label("", 16, Ui.Text, HorizontalAlignment.Center);
        v.AddChild(_cause);
        v.AddChild(Ui.Label("Seu equipamento ficou no corpo. Outros jogadores podem saqueá-lo.", 13, Ui.Muted, HorizontalAlignment.Center));
        _button = Ui.Button("RENASCER", () => OnRespawn?.Invoke(), 220);
        _button.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        v.AddChild(_button);
    }

    Button _button = null!;

    public void Show(string cause)
    {
        _cause.Text = cause;
        Visible = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        // The cursor reappears at the screen centre, on top of the button: block accidental clicks for a moment.
        _button.Disabled = true;
        GetTree().CreateTimer(3.0).Timeout += () => _button.Disabled = false;
    }

    public void Close()
    {
        Visible = false;
        Input.MouseMode = Input.MouseModeEnum.Captured;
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
