using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// Full-screen loading screen shown from the moment you press play until the world is built and streamed in:
/// dark backdrop with a slow vignette, the title, a rotating survival tip, the current step and a thin progress bar.
/// The progress creeps forward on its own while the main thread is busy so it never looks frozen.
/// </summary>
public partial class LoadingScreen : Control
{
    static readonly string[] Tips =
    [
        "Beba água sempre que puder: a sede mata mais rápido que a fome.",
        "Infectados ouvem tiros de longe. Prefira a faca quando estiver sozinho.",
        "Marque um destino no mapa (M) com o botão direito para seguir a luz.",
        "Dois cliques com o botão direito no mapa deixam o marcador fixo.",
        "Deitado (segure Ctrl) você fica quase invisível no capim alto.",
        "Roupas quentes seguram a temperatura à noite e na chuva.",
        "Sangrando? Use um curativo antes que a vida acabe.",
        "O mercado negro fica na zona segura: lá ninguém pode atirar.",
        "Converse com quem está perto: o chat (Enter) alcança 50 metros.",
    ];

    Label _step = null!, _tip = null!, _pct = null!;
    ColorRect _fill = null!;
    Control _track = null!;
    float _progress, _target;
    double _tipTimer;
    int _tipIndex;
    bool _closing;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        var bg = new ColorRect { Color = new Color(0.03f, 0.033f, 0.03f) };
        bg.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(bg);
        // Soft radial glow behind the title.
        var glow = new TextureRect
        {
            Texture = new GradientTexture2D
            {
                Gradient = new Gradient { Offsets = [0f, 1f], Colors = [new Color(0.42f, 0.47f, 0.30f, 0.22f), new Color(0, 0, 0, 0)] },
                Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1f, 0.5f), Width = 256, Height = 256,
            },
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore,
        };
        glow.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(glow);

        var col = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        col.SetAnchorsPreset(LayoutPreset.FullRect);
        col.AddThemeConstantOverride("separation", 14);
        AddChild(col);
        var title = Ui.Label("A S H K A R R O W", 46, new Color(0.92f, 0.92f, 0.88f), HorizontalAlignment.Center);
        col.AddChild(title);
        col.AddChild(Ui.Label("SOBREVIVA · CONSTRUA · RESISTA", 13, Ui.Accent, HorizontalAlignment.Center));

        var bottom = new VBoxContainer();
        bottom.SetAnchorsPreset(LayoutPreset.BottomWide, true);
        bottom.OffsetTop = -150; bottom.OffsetBottom = -50; bottom.OffsetLeft = 120; bottom.OffsetRight = -120;
        bottom.AddThemeConstantOverride("separation", 10);
        AddChild(bottom);
        _tip = Ui.Label(Tips[0], 15, new Color(0.78f, 0.78f, 0.74f), HorizontalAlignment.Center);
        _tip.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        bottom.AddChild(_tip);
        var row = new HBoxContainer();
        bottom.AddChild(row);
        _step = Ui.Label("Preparando…", 13, Ui.Muted);
        _step.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(_step);
        _pct = Ui.Label("0%", 13, Ui.Muted, HorizontalAlignment.Right);
        row.AddChild(_pct);
        _track = new ColorRect { Color = new Color(1, 1, 1, 0.08f), CustomMinimumSize = new Vector2(0, 3) };
        bottom.AddChild(_track);
        _fill = new ColorRect { Color = Ui.Accent, Size = new Vector2(0, 3) };
        _track.AddChild(_fill);

        _tipIndex = (int)(GD.Randi() % (uint)Tips.Length);
        _tip.Text = Tips[_tipIndex];
    }

    /// <summary>Show a step and move the bar towards <paramref name="progress"/> (0..1).</summary>
    public void SetStep(string text, float progress)
    {
        if (_step is null) return;
        _step.Text = text;
        _target = Mathf.Max(_target, Mathf.Clamp(progress, 0, 1));
    }

    /// <summary>Fill the bar and fade out, then free the node.</summary>
    public void Finish()
    {
        if (_closing) return;
        _closing = true;
        _target = 1;
        SetStep("Pronto", 1);
        var tw = CreateTween();
        tw.TweenInterval(0.35);
        tw.TweenProperty(this, "modulate:a", 0.0, 0.6);
        tw.TweenCallback(Callable.From(QueueFree));
    }

    public override void _Process(double delta)
    {
        var dt = (float)delta;
        // Creep a little past the last reported step so long synchronous work still shows movement.
        var creep = Mathf.Min(_target + 0.08f, 0.97f);
        _progress = Mathf.MoveToward(_progress, _closing ? 1 : Mathf.Max(_target, Mathf.Lerp(_progress, creep, dt * 0.25f)), dt * 1.2f);
        _fill.Size = new Vector2(_track.Size.X * _progress, 3);
        _pct.Text = $"{Mathf.RoundToInt(_progress * 100)}%";
        _tipTimer += delta;
        if (_tipTimer > 6)
        {
            _tipTimer = 0;
            _tipIndex = (_tipIndex + 1) % Tips.Length;
            _tip.Text = Tips[_tipIndex];
        }
    }
}
