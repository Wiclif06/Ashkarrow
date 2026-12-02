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

    public string BackendUrl { get; set; } = "http://localhost:5032";
    public string LastUser { get; set; } = "";

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        var bg = new ColorRect { Color = new Color(0.025f, 0.028f, 0.025f) };
        bg.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(bg);
        var shade = new ColorRect { Color = new Color(0.30f, 0.16f, 0.05f, 0.08f) };
        shade.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(shade);

        var left = new VBoxContainer();
        left.SetAnchorsPreset(LayoutPreset.LeftWide, true);
        left.OffsetLeft = 110; left.OffsetRight = 640; left.OffsetTop = 150;
        left.AddThemeConstantOverride("separation", 14);
        AddChild(left);

        var title = Ui.Label("A S H K A R R O W", 54, Ui.Text);
        left.AddChild(title);
        left.AddChild(new ColorRect { Color = Ui.Accent, CustomMinimumSize = new Vector2(90, 3), SizeFlagsHorizontal = SizeFlags.ShrinkBegin });
        left.AddChild(Ui.Label("Sobreviva. Construa. Resista.", 16, Ui.Muted));
        left.AddChild(new Control { CustomMinimumSize = new Vector2(0, 30) });

        _authBox = new VBoxContainer();
        _authBox.AddThemeConstantOverride("separation", 10);
        left.AddChild(_authBox);
        _url = Field(_authBox, "Servidor de contas", BackendUrl);
        _user = Field(_authBox, "Usuário", LastUser);
        _pass = Field(_authBox, "Senha", "");
        _pass.Secret = true;
        _pass.TextSubmitted += _ => Submit(false);
        var authRow = new HBoxContainer();
        authRow.AddThemeConstantOverride("separation", 10);
        authRow.AddChild(Ui.Button("ENTRAR", () => Submit(false), 160));
        authRow.AddChild(Ui.Button("CRIAR CONTA", () => Submit(true), 160));
        _authBox.AddChild(authRow);

        _playBox = new VBoxContainer { Visible = false };
        _playBox.AddThemeConstantOverride("separation", 10);
        left.AddChild(_playBox);
        _who = Ui.Label("", 15, Ui.Olive);
        _playBox.AddChild(_who);
        _hostBtn = Ui.Button("HOSPEDAR PARTIDA LOCAL", () => OnHost?.Invoke(), 340);
        _playBox.AddChild(_hostBtn);
        _ip = Field(_playBox, "Conectar a (IP)", "127.0.0.1");
        _playBox.AddChild(Ui.Button("CONECTAR", () => OnJoin?.Invoke(_ip.Text.Trim()), 340));

        _status = Ui.Label("", 14, Ui.Accent);
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _status.CustomMinimumSize = new Vector2(500, 0);
        left.AddChild(_status);
        left.AddChild(new Control { CustomMinimumSize = new Vector2(0, 20) });
        var quit = Ui.Button("SAIR", () => OnQuit?.Invoke(), 120);
        quit.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        left.AddChild(quit);

        var ver = Ui.Label("protótipo jogável · build de desenvolvimento", 12, Ui.Muted, HorizontalAlignment.Right);
        ver.SetAnchorsPreset(LayoutPreset.BottomRight, true);
        ver.OffsetLeft = -420; ver.OffsetTop = -40; ver.OffsetRight = -30; ver.OffsetBottom = -16;
        AddChild(ver);
    }

    static LineEdit Field(VBoxContainer parent, string label, string value)
    {
        parent.AddChild(Ui.Label(label.ToUpperInvariant(), 11, Ui.Muted));
        var e = new LineEdit { Text = value, CustomMinimumSize = new Vector2(340, 38) };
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
        v.AddChild(Ui.Button("CONTINUAR", () => OnResume?.Invoke()));
        v.AddChild(Ui.Button("SAIR DA PARTIDA", () => OnLeave?.Invoke()));
    }
}
