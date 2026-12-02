using Godot;

namespace Ashkarrow.UI;

/// <summary>Shared visual language: black / graphite / olive with a restrained orange accent.</summary>
public static class Ui
{
    public static readonly Color Bg = new(0.035f, 0.038f, 0.035f, 0.92f);
    public static readonly Color Panel = new(0.07f, 0.075f, 0.068f, 0.90f);
    public static readonly Color Line = new(0.30f, 0.33f, 0.24f, 0.9f);
    public static readonly Color Olive = new(0.42f, 0.47f, 0.30f);
    public static readonly Color Accent = new(0.86f, 0.47f, 0.16f);
    public static readonly Color Text = new(0.86f, 0.86f, 0.82f);
    public static readonly Color Muted = new(0.55f, 0.56f, 0.52f);
    public static readonly Color Danger = new(0.78f, 0.20f, 0.16f);

    public static Color RarityColor(string rarity) => rarity switch
    {
        "Uncommon" => new Color(0.55f, 0.72f, 0.45f),
        "Rare" => new Color(0.40f, 0.62f, 0.85f),
        "Epic" => new Color(0.72f, 0.48f, 0.86f),
        "Legendary" => Accent,
        _ => Text,
    };

    public static StyleBoxFlat Box(Color bg, Color? border = null, int borderWidth = 1, int pad = 10)
    {
        var s = new StyleBoxFlat
        {
            BgColor = bg, BorderColor = border ?? Line,
            BorderWidthLeft = borderWidth, BorderWidthTop = borderWidth, BorderWidthRight = borderWidth, BorderWidthBottom = borderWidth,
            ContentMarginLeft = pad, ContentMarginRight = pad, ContentMarginTop = pad * 0.7f, ContentMarginBottom = pad * 0.7f,
        };
        return s;
    }

    public static Theme CreateTheme()
    {
        var t = new Theme { DefaultFontSize = 15 };
        t.SetColor("font_color", "Label", Text);
        t.SetColor("font_color", "Button", Text);
        t.SetColor("font_hover_color", "Button", Colors.White);
        t.SetColor("font_pressed_color", "Button", Accent);
        t.SetColor("font_disabled_color", "Button", Muted);
        t.SetStylebox("normal", "Button", Box(new Color(0.10f, 0.11f, 0.095f, 0.95f), Line));
        t.SetStylebox("hover", "Button", Box(new Color(0.15f, 0.16f, 0.12f, 0.95f), Olive));
        t.SetStylebox("pressed", "Button", Box(new Color(0.08f, 0.08f, 0.07f, 0.95f), Accent));
        t.SetStylebox("disabled", "Button", Box(new Color(0.08f, 0.08f, 0.08f, 0.6f), new Color(0.2f, 0.2f, 0.2f)));
        t.SetStylebox("focus", "Button", new StyleBoxEmpty());
        t.SetStylebox("normal", "LineEdit", Box(new Color(0.04f, 0.045f, 0.04f, 0.95f), Line, 1, 8));
        t.SetStylebox("focus", "LineEdit", Box(new Color(0.04f, 0.045f, 0.04f, 0.95f), Accent, 1, 8));
        t.SetColor("font_color", "LineEdit", Text);
        t.SetColor("font_placeholder_color", "LineEdit", Muted);
        t.SetColor("caret_color", "LineEdit", Accent);
        t.SetStylebox("panel", "PanelContainer", Box(Panel, Line, 1, 14));
        t.SetStylebox("panel", "Panel", Box(Panel, Line, 1, 14));
        t.SetStylebox("background", "ProgressBar", Box(new Color(0.12f, 0.12f, 0.11f, 0.85f), new Color(0, 0, 0, 0), 0, 0));
        t.SetStylebox("fill", "ProgressBar", Box(Olive, new Color(0, 0, 0, 0), 0, 0));
        t.SetStylebox("panel", "TooltipPanel", Box(Bg, Line, 1, 8));
        return t;
    }

    public static Label Label(string text, int size = 15, Color? color = null, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var l = new Label { Text = text, HorizontalAlignment = align };
        l.AddThemeFontSizeOverride("font_size", size);
        if (color is { } c) l.AddThemeColorOverride("font_color", c);
        return l;
    }

    public static Button Button(string text, System.Action onPressed, int minWidth = 0)
    {
        var b = new Button { Text = text, CustomMinimumSize = new Vector2(minWidth, 34), FocusMode = Control.FocusModeEnum.None };
        b.Pressed += onPressed;
        return b;
    }

    public static ProgressBar Bar(Color fill, float width = 170, float height = 6)
    {
        var bar = new ProgressBar { MinValue = 0, MaxValue = 100, ShowPercentage = false, CustomMinimumSize = new Vector2(width, height) };
        bar.AddThemeStyleboxOverride("fill", Box(fill, new Color(0, 0, 0, 0), 0, 0));
        return bar;
    }
}
