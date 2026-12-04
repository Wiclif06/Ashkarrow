using System;
using System.Text.Json;
using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// Black-market screen (E at the trader in the safe zone): your wallet, what the trader pays for the things in your
/// backpack and what they sell. Every button is a request; the server checks you stand at the counter, the backend
/// moves the money and the items, and the screen refreshes with the answer.
/// </summary>
public partial class TraderUi : Control
{
    public Action<string, int>? OnSell;
    public Action<string>? OnBuy;
    public Action? OnClosed;
    public bool IsOpen => Visible;

    Label _wallet = null!, _title = null!, _blurb = null!;
    Control _sellPanel = null!;
    VBoxContainer _sellList = null!, _buyList = null!;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        AddChild(new ColorRect { Color = new Color(0.01f, 0.012f, 0.01f, 0.75f), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore });

        var frame = new VBoxContainer();
        frame.SetAnchorsPreset(LayoutPreset.FullRect, true);
        frame.OffsetLeft = 120; frame.OffsetRight = -120; frame.OffsetTop = 50; frame.OffsetBottom = -50;
        frame.AddThemeConstantOverride("separation", 12);
        AddChild(frame);

        var head = new HBoxContainer();
        _title = Ui.Label("MERCADO NEGRO", 26, new Color(0.85f, 0.25f, 0.2f));
        head.AddChild(_title);
        head.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _wallet = Ui.Label("Carteira: —", 20, Ui.Accent);
        head.AddChild(_wallet);
        frame.AddChild(head);
        _blurb = Ui.Label("Vende o que você achou, compra o que precisa. Sem perguntas.", 14, Ui.Muted);
        frame.AddChild(_blurb);

        var cols = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        cols.AddThemeConstantOverride("separation", 14);
        frame.AddChild(cols);
        _sellList = Column(cols, "VENDER  (sua mochila)");
        _sellPanel = (Control)_sellList.GetParent().GetParent().GetParent();
        _buyList = Column(cols, "COMPRAR");

        var foot = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        foot.AddChild(Ui.Button("Fechar (E / Esc)", Close, 180));
        frame.AddChild(foot);
    }

    static VBoxContainer Column(HBoxContainer parent, string title)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        parent.AddChild(panel);
        var v = new VBoxContainer();
        v.AddThemeConstantOverride("separation", 8);
        panel.AddChild(v);
        v.AddChild(Ui.Label(title, 17, Ui.Text));
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        v.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 4);
        scroll.AddChild(list);
        return list;
    }

    public void Open()
    {
        Visible = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    public void Close()
    {
        if (!Visible) return;
        Visible = false;
        Input.MouseMode = Input.MouseModeEnum.Captured;
        OnClosed?.Invoke();
    }

    /// <summary>Trader data from the server: { wallet, sell: [{id, name, qty, price}], buy: [{def, name, price}] }.</summary>
    public void Show(string json)
    {
        var s = JsonDocument.Parse(json).RootElement;
        _wallet.Text = $"Carteira: $ {s.GetProperty("wallet").GetInt64():N0}";
        var legal = s.TryGetProperty("market", out var m) && m.GetString() == "legal";
        _title.Text = s.TryGetProperty("title", out var t) ? t.GetString() : "MERCADO NEGRO";
        _title.AddThemeColorOverride("font_color", legal ? new Color(0.45f, 0.85f, 0.5f) : new Color(0.85f, 0.25f, 0.2f));
        _blurb.Text = legal
            ? "Comerciante licenciado da zona segura: mercadoria garantida, preço 50% acima do mercado negro. Não compra itens."
            : "Vende o que você achou, compra o que precisa. Sem perguntas.";
        _sellPanel.Visible = !legal;
        foreach (var c in _sellList.GetChildren()) c.QueueFree();
        foreach (var c in _buyList.GetChildren()) c.QueueFree();
        var sells = 0;
        foreach (var it in s.GetProperty("sell").EnumerateArray())
        {
            var id = it.GetProperty("id").GetString()!;
            var qty = it.GetProperty("qty").GetInt32();
            var price = it.GetProperty("price").GetInt64();
            var name = it.GetProperty("name").GetString()!;
            var row = Row(qty > 1 ? $"{name}  ×{qty}" : name, $"$ {price:N0} cada");
            row.AddChild(Ui.Button("Vender 1", () => OnSell?.Invoke(id, 1), 96));
            if (qty > 1) row.AddChild(Ui.Button("Tudo", () => OnSell?.Invoke(id, qty), 70));
            _sellList.AddChild(row);
            sells++;
        }
        if (sells == 0) _sellList.AddChild(Ui.Label("Nada que o mercado compre na sua mochila.", 14, Ui.Muted));
        foreach (var it in s.GetProperty("buy").EnumerateArray())
        {
            var def = it.GetProperty("def").GetString()!;
            var row = Row(it.GetProperty("name").GetString()!, $"$ {it.GetProperty("price").GetInt64():N0}");
            row.AddChild(Ui.Button("Comprar", () => OnBuy?.Invoke(def), 96));
            _buyList.AddChild(row);
        }
        Open();
    }

    static HBoxContainer Row(string name, string price)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        var n = Ui.Label(name, 15);
        n.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        n.ClipText = true;
        row.AddChild(n);
        var p = Ui.Label(price, 15, Ui.Accent);
        p.CustomMinimumSize = new Vector2(110, 0);
        p.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(p);
        return row;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!Visible) return;
        if (e.IsActionPressed("ui_cancel") || e.IsActionPressed("interact"))
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }
}
