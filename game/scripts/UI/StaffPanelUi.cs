using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// The Owner's staff panel (/painelstaff), four tabs:
/// Staff — online players as cards (role, health, distance, IP) with kick, ban (time or permanent), IP ban, warn,
/// kill, god, heal, go to / bring, plus the ban lists with unban and a server restart;
/// Itens — every item of the server as a picture card with a rarity frame, filtered by category or search: click to take;
/// Bases — give one of the 3 small / 2 medium buildings to a player ID (placed in front of you), remove the nearest;
/// Mundo — weather (sun, rain, storm, fog, automatic) and the clock (dawn, noon, dusk, night, stop/run);
/// Veículos — vehicle cards, spawn one in front of you.
/// Every button is a request: the server and the backend check the Owner role again and answer with fresh data.
/// </summary>
public partial class StaffPanelUi : Control
{
    /// <summary>Sends one action (a JSON object with "a" and its arguments) to the server.</summary>
    public Action<Dictionary<string, object>>? Send;
    public bool IsOpen => Visible;
    public string CurrentTab => _tabs is null ? "" : _tabs.GetTabTitle(_tabs.CurrentTab);

    TabContainer _tabs = null!;
    VBoxContainer _players = null!, _bans = null!;
    HFlowContainer _items = null!, _bases = null!, _vehicles = null!, _cats = null!, _prefabs = null!;
    LineEdit _reason = null!, _hours = null!, _search = null!, _qty = null!, _baseName = null!, _baseOwner = null!;
    Label _status = null!, _vehNear = null!, _worldNow = null!;
    HBoxContainer _stats = null!;
    JsonElement? _data;
    string _cat = "";

    static readonly Dictionary<string, string> CategoryNames = new()
    {
        ["Weapon"] = "Armas", ["Ammo"] = "Munição", ["Food"] = "Comida", ["Medical"] = "Médico", ["BuildingMaterial"] = "Construção",
        ["Explosive"] = "Explosivos", ["VehiclePart"] = "Veículo", ["Clothing"] = "Roupas", ["MilitaryGear"] = "Militar",
        ["Tool"] = "Ferramentas", ["Rare"] = "Raros", ["Key"] = "Chaves", ["Resource"] = "Recursos",
    };

    static readonly Dictionary<string, string> RarityNames = new()
    {
        ["Common"] = "Comum", ["Uncommon"] = "Incomum", ["Rare"] = "Raro", ["Epic"] = "Épico", ["Legendary"] = "Lendário",
    };

    static StyleBoxFlat Card(Color bg, Color border, int width = 1, int radius = 8, int pad = 10)
    {
        var s = Ui.Box(bg, border, width, pad);
        s.CornerRadiusTopLeft = s.CornerRadiusTopRight = s.CornerRadiusBottomLeft = s.CornerRadiusBottomRight = radius;
        return s;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        AddChild(new ColorRect { Color = new Color(0.01f, 0.012f, 0.01f, 0.82f), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore });
        var shell = new PanelContainer();
        shell.SetAnchorsPreset(LayoutPreset.FullRect, true);
        shell.OffsetLeft = 90; shell.OffsetRight = -90; shell.OffsetTop = 36; shell.OffsetBottom = -36;
        shell.AddThemeStyleboxOverride("panel", Card(new Color(0.045f, 0.05f, 0.045f, 0.97f), Ui.Line, 1, 12, 20));
        AddChild(shell);
        var frame = new VBoxContainer();
        frame.AddThemeConstantOverride("separation", 12);
        shell.AddChild(frame);

        // Header: badge, title, live numbers, status.
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 14);
        var badge = new PanelContainer { CustomMinimumSize = new Vector2(46, 46) };
        badge.AddThemeStyleboxOverride("panel", Card(Ui.Accent.Darkened(0.35f), Ui.Accent, 2, 10, 4));
        badge.AddChild(Ui.Label("★", 24, Colors.White, HorizontalAlignment.Center));
        head.AddChild(badge);
        var titles = new VBoxContainer();
        titles.AddThemeConstantOverride("separation", 0);
        titles.AddChild(Ui.Label("PAINEL STAFF", 26, Ui.Accent));
        titles.AddChild(Ui.Label("Administração do servidor · acesso do dono", 13, Ui.Muted));
        head.AddChild(titles);
        head.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _stats = new HBoxContainer();
        _stats.AddThemeConstantOverride("separation", 8);
        head.AddChild(_stats);
        frame.AddChild(head);

        _tabs = new TabContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        _tabs.AddThemeStyleboxOverride("panel", Card(new Color(0.06f, 0.065f, 0.058f, 0.95f), Ui.Line, 1, 8, 14));
        _tabs.AddThemeStyleboxOverride("tab_selected", WithBottom(Card(new Color(0.12f, 0.13f, 0.1f), Ui.Accent, 0, 6, 14), Ui.Accent));
        _tabs.AddThemeStyleboxOverride("tab_unselected", Card(new Color(0.06f, 0.065f, 0.058f), Ui.Line, 0, 6, 14));
        _tabs.AddThemeStyleboxOverride("tab_hovered", Card(new Color(0.1f, 0.11f, 0.09f), Ui.Line, 0, 6, 14));
        _tabs.AddThemeFontSizeOverride("font_size", 16);
        _tabs.AddThemeColorOverride("font_selected_color", Ui.Accent);
        _tabs.AddThemeColorOverride("font_unselected_color", Ui.Muted);
        frame.AddChild(_tabs);

        // Staff tab.
        var staff = Tab("Staff");
        var opts = new HBoxContainer();
        opts.AddThemeConstantOverride("separation", 8);
        opts.AddChild(Ui.Label("Motivo / texto", 13, Ui.Muted));
        _reason = new LineEdit { PlaceholderText = "motivo do ban, texto do aviso…", CustomMinimumSize = new Vector2(340, 0) };
        opts.AddChild(_reason);
        opts.AddChild(Ui.Label("Horas de ban", 13, Ui.Muted));
        _hours = new LineEdit { PlaceholderText = "vazio = permanente", CustomMinimumSize = new Vector2(180, 0) };
        opts.AddChild(_hours);
        opts.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        opts.AddChild(Tinted(Ui.Button("⟳  Reiniciar servidor (60 s)", () => Act("restart", ("seconds", 60)), 240), Ui.Danger));
        staff.AddChild(opts);
        staff.AddChild(Section("JOGADORES ONLINE"));
        _players = List(staff, 3);
        staff.AddChild(Section("BANIDOS"));
        _bans = List(staff, 1);

        // Items tab.
        var items = Tab("Itens");
        var bar = new HBoxContainer();
        bar.AddThemeConstantOverride("separation", 8);
        _search = new LineEdit { PlaceholderText = "🔍  buscar por nome ou id…", CustomMinimumSize = new Vector2(320, 0) };
        _search.TextChanged += _ => FillItems();
        bar.AddChild(_search);
        bar.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        bar.AddChild(Ui.Label("Quantidade", 13, Ui.Muted));
        foreach (var n in new[] { 1, 10, 50 })
            bar.AddChild(Chip(n.ToString(), () => _qty.Text = n.ToString()));
        _qty = new LineEdit { Text = "1", CustomMinimumSize = new Vector2(70, 0), Alignment = HorizontalAlignment.Center };
        bar.AddChild(_qty);
        items.AddChild(bar);
        _cats = new HFlowContainer();
        _cats.AddThemeConstantOverride("h_separation", 6);
        _cats.AddThemeConstantOverride("v_separation", 6);
        items.AddChild(_cats);
        items.AddChild(Ui.Label("Clique num item para pegar a quantidade escolhida.", 12, Ui.Muted));
        _items = Grid(items);

        // Bases tab: the five buildings, given to a player ID.
        var bases = Tab("Bases");
        var bb = new HBoxContainer();
        bb.AddThemeConstantOverride("separation", 8);
        bb.AddChild(Ui.Label("ID do dono", 13, Ui.Muted));
        _baseOwner = new LineEdit { PlaceholderText = "ex.: 7", CustomMinimumSize = new Vector2(90, 0), Alignment = HorizontalAlignment.Center };
        bb.AddChild(_baseOwner);
        bb.AddChild(Ui.Label("A base aparece na sua frente, com a porta virada para você. O dono define a senha com /base senha 1234.", 12, Ui.Muted));
        bb.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        bb.AddChild(Tinted(Ui.Button("✕  Remover a base mais próxima", () => Act("baseprefabremove"), 260), Ui.Danger));
        bases.AddChild(bb);
        bases.AddChild(Section("MODELOS — 3 PEQUENAS · 2 MÉDIAS"));
        _prefabs = new HFlowContainer();
        _prefabs.AddThemeConstantOverride("h_separation", 10);
        _prefabs.AddThemeConstantOverride("v_separation", 10);
        bases.AddChild(_prefabs);
        bases.AddChild(Section("BASES NO MAPA (MAIS PRÓXIMAS)"));
        _bases = Grid(bases);
        _baseName = new LineEdit();   // kept for the old "claim here" action used by tests

        // World tab: weather and clock.
        var world = Tab("Mundo");
        _worldNow = Ui.Label("", 15, Ui.Text);
        world.AddChild(_worldNow);
        world.AddChild(Section("CLIMA"));
        var wx = new HFlowContainer();
        wx.AddThemeConstantOverride("h_separation", 10);
        foreach (var (label, mode, c) in new[] { ("☀  Sol", "Clear", Ui.Accent), ("🌧  Chuva", "Rain", Ui.RarityColor("Rare")), ("⛈  Tempestade", "Storm", Ui.RarityColor("Epic")), ("🌫  Neblina", "Fog", Ui.Muted), ("⟳  Automático", "auto", Ui.Olive) })
            wx.AddChild(Tinted(Ui.Button(label, () => Act("weather", ("mode", mode), ("label", label[3..])), 170), c));
        world.AddChild(wx);
        world.AddChild(Section("HORA DO DIA"));
        var tm = new HFlowContainer();
        tm.AddThemeConstantOverride("h_separation", 10);
        foreach (var (label, hour) in new[] { ("🌅  Amanhecer 06:00", 6.0), ("☀  Meio-dia 12:00", 12.0), ("🌇  Entardecer 18:00", 18.0), ("🌙  Noite 22:00", 22.0), ("🌑  Madrugada 02:00", 2.0) })
            tm.AddChild(Tinted(Ui.Button(label, () => Act("time", ("hour", hour)), 200), hour is >= 6 and < 19 ? Ui.Accent : Ui.RarityColor("Rare")));
        tm.AddChild(Tinted(Ui.Button("⏸  Parar / andar o relógio", () => Act("timefreeze"), 230), Ui.Olive));
        world.AddChild(tm);
        world.AddChild(Ui.Label("À noite (19:30 às 05:30) saem mais zumbis perto dos jogadores, com mais corredores entre eles.", 12, Ui.Muted));

        // Vehicles tab.
        var veh = Tab("Veículos");
        var vh = new HBoxContainer();
        vh.AddChild(Ui.Label("O veículo aparece na sua frente. F entra / sai · W/S acelera e freia · A/D vira · Espaço = freio de mão.", 13, Ui.Muted));
        vh.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _vehNear = Ui.Label("", 13, Ui.Muted);
        vh.AddChild(_vehNear);
        vh.AddChild(Tinted(Ui.Button("Remover o mais próximo", () => Act("vehicleremove"), 200), Ui.Danger));
        veh.AddChild(vh);
        _vehicles = Grid(veh);

        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", 8);
        _status = Ui.Label("", 13, Ui.Muted);
        foot.AddChild(_status);
        foot.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        foot.AddChild(Ui.Button("⟳  Atualizar", () => Act("open"), 140));
        foot.AddChild(Ui.Button("Fechar (Esc)", Close, 150));
        frame.AddChild(foot);
    }

    static StyleBoxFlat WithBottom(StyleBoxFlat s, Color c)
    {
        s.BorderWidthBottom = 3;
        s.BorderColor = c;
        s.CornerRadiusBottomLeft = s.CornerRadiusBottomRight = 0;
        return s;
    }

    VBoxContainer Tab(string title)
    {
        var v = new VBoxContainer { Name = title };
        v.AddThemeConstantOverride("separation", 10);
        _tabs.AddChild(v);
        return v;
    }

    static Label Section(string text)
    {
        var l = Ui.Label(text, 13, Ui.Olive.Lightened(0.25f));
        l.AddThemeConstantOverride("outline_size", 0);
        return l;
    }

    static VBoxContainer List(VBoxContainer parent, float weight)
    {
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsStretchRatio = weight, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        parent.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(list);
        return list;
    }

    static HFlowContainer Grid(VBoxContainer parent)
    {
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        parent.AddChild(scroll);
        var grid = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 10);
        scroll.AddChild(grid);
        return grid;
    }

    static Button Tinted(Button b, Color c)
    {
        b.AddThemeStyleboxOverride("normal", Card(c.Darkened(0.72f) with { A = 0.95f }, c.Darkened(0.2f), 1, 6, 10));
        b.AddThemeStyleboxOverride("hover", Card(c.Darkened(0.55f) with { A = 0.95f }, c, 1, 6, 10));
        b.AddThemeStyleboxOverride("pressed", Card(c.Darkened(0.8f) with { A = 0.95f }, c, 1, 6, 10));
        return b;
    }

    static Button Chip(string text, Action a, bool on = false)
    {
        var b = new Button { Text = text, FocusMode = FocusModeEnum.None, CustomMinimumSize = new Vector2(0, 30) };
        b.AddThemeFontSizeOverride("font_size", 13);
        var c = on ? Ui.Accent : Ui.Line;
        b.AddThemeStyleboxOverride("normal", Card(on ? Ui.Accent.Darkened(0.7f) : new Color(0.08f, 0.085f, 0.075f), c, 1, 14, 12));
        b.AddThemeStyleboxOverride("hover", Card(new Color(0.13f, 0.14f, 0.11f), Ui.Accent, 1, 14, 12));
        b.AddThemeStyleboxOverride("pressed", Card(Ui.Accent.Darkened(0.7f), Ui.Accent, 1, 14, 12));
        if (on) b.AddThemeColorOverride("font_color", Ui.Accent);
        b.Pressed += a;
        return b;
    }

    static PanelContainer Stat(string label, string value, Color c)
    {
        var p = new PanelContainer();
        p.AddThemeStyleboxOverride("panel", Card(new Color(0.07f, 0.075f, 0.065f), c.Darkened(0.3f), 1, 8, 10));
        var v = new VBoxContainer();
        v.AddThemeConstantOverride("separation", -2);
        v.AddChild(Ui.Label(value, 20, c, HorizontalAlignment.Center));
        v.AddChild(Ui.Label(label, 11, Ui.Muted, HorizontalAlignment.Center));
        p.AddChild(v);
        return p;
    }

    void Act(string action, params (string Key, object Value)[] args)
    {
        var d = new Dictionary<string, object> { ["a"] = action };
        foreach (var (k, v) in args) d[k] = v;
        _status.Text = "enviando…";
        Send?.Invoke(d);
    }

    public void Open()
    {
        Visible = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    public void Close()
    {
        Visible = false;
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    public void ShowTab(int index) => _tabs.CurrentTab = index;

    public void SetData(string json)
    {
        _data = JsonDocument.Parse(json).RootElement;
        _status.Text = $"● conectado · atualizado às {DateTime.Now:HH:mm:ss}";
        var d = _data.Value;

        var players = d.GetProperty("players").EnumerateArray().ToList();
        var banCount = d.GetProperty("bans").GetArrayLength() + d.GetProperty("ipbans").GetArrayLength();
        Clear(_stats);
        _stats.AddChild(Stat("online", players.Count.ToString(), Ui.Olive.Lightened(0.3f)));
        _stats.AddChild(Stat("itens", d.GetProperty("items").GetArrayLength().ToString(), Ui.Text));
        _stats.AddChild(Stat("bases", (d.TryGetProperty("placed", out var pl) ? pl.GetArrayLength() : 0).ToString(), Ui.Accent));
        _stats.AddChild(Stat("banidos", banCount.ToString(), Ui.Danger.Lightened(0.2f)));

        Clear(_players);
        foreach (var p in players) _players.AddChild(PlayerCard(p));
        Clear(_bans);
        foreach (var b in d.GetProperty("bans").EnumerateArray())
        {
            var name = b.GetProperty("name").GetString()!;
            _bans.AddChild(Line($"⛔  {name}", $"{b.GetProperty("reason").GetString()}  ·  até {b.GetProperty("until").GetString()}", "Desbanir", () => Act("unban", ("name", name))));
        }
        foreach (var ip in d.GetProperty("ipbans").EnumerateArray())
        {
            var addr = ip.GetString()!;
            _bans.AddChild(Line($"⛔  IP {addr}", "banimento por IP", "Liberar IP", () => Act("unbanip", ("ip", addr))));
        }
        if (_bans.GetChildCount() == 0) _bans.AddChild(Ui.Label("Ninguém banido.", 14, Ui.Muted));

        FillCategories();
        FillItems();

        Clear(_prefabs);
        if (d.TryGetProperty("prefabs", out var prefabs))
            foreach (var pf in prefabs.EnumerateArray())
            {
                var id = pf.GetProperty("id").GetString()!;
                var card = new PanelContainer { CustomMinimumSize = new Vector2(220, 0) };
                card.AddThemeStyleboxOverride("panel", Card(new Color(0.075f, 0.08f, 0.07f), Ui.Line, 1, 10, 12));
                var col = new VBoxContainer();
                col.AddThemeConstantOverride("separation", 4);
                col.AddChild(Tag(pf.GetProperty("size").GetString()!.ToUpperInvariant(), pf.GetProperty("size").GetString() == "Pequena" ? Ui.Olive.Lightened(0.2f) : Ui.Accent));
                col.AddChild(Ui.Label(pf.GetProperty("name").GetString()!, 16, Ui.Text));
                col.AddChild(Ui.Label($"{pf.GetProperty("w").GetDouble():0.#} × {pf.GetProperty("d").GetDouble():0.#} m  ·  porta com senha", 12, Ui.Muted));
                col.AddChild(Tinted(Ui.Button("Dar para o ID", () => Act("baseprefab", ("prefab", id), ("owner", int.TryParse(_baseOwner.Text.Trim().TrimStart('#'), out var o) ? o : 0))), Ui.Olive));
                card.AddChild(col);
                _prefabs.AddChild(card);
            }
        Clear(_bases);
        if (d.TryGetProperty("placed", out var placed))
            foreach (var b in placed.EnumerateArray())
            {
                var card = new PanelContainer { CustomMinimumSize = new Vector2(250, 0) };
                card.AddThemeStyleboxOverride("panel", Card(new Color(0.075f, 0.08f, 0.07f), Ui.Line, 1, 8, 12));
                var v = new VBoxContainer();
                v.AddChild(Ui.Label($"⌂ #{b.GetProperty("id").GetInt32()}  {b.GetProperty("name").GetString()}", 16, Ui.Text));
                v.AddChild(Ui.Label($"dono: {b.GetProperty("ownerName").GetString()} (ID {b.GetProperty("owner").GetInt32()})", 13, Ui.Muted));
                v.AddChild(Ui.Label($"{b.GetProperty("dist").GetDouble():0} m  ·  senha {(b.GetProperty("code").GetBoolean() ? "definida" : "não definida")}", 13, Ui.Muted));
                card.AddChild(v);
                _bases.AddChild(card);
            }
        if (_bases.GetChildCount() == 0) _bases.AddChild(Ui.Label("Nenhuma base dada ainda.", 14, Ui.Muted));
        if (d.TryGetProperty("weather", out var wxNow))
        {
            var hour = d.GetProperty("hour").GetDouble();
            var wxName = wxNow.GetString() switch { "Clear" => "Sol", "Rain" => "Chuva", "Storm" => "Tempestade", "Fog" => "Neblina", var x => x };
            _worldNow.Text = $"Agora: {(int)hour:00}:{(int)(hour % 1 * 60):00}{(d.GetProperty("frozen").GetBoolean() ? " (parado)" : "")}  ·  {wxName}  ·  {(d.GetProperty("night").GetBoolean() ? $"noite — {d.GetProperty("nightZombies").GetInt32()} zumbis extras" : "dia")}";
        }

        Clear(_vehicles);
        foreach (var v in d.GetProperty("vehicles").EnumerateArray())
        {
            var type = v.GetProperty("type").GetString()!;
            var card = new PanelContainer { CustomMinimumSize = new Vector2(270, 0) };
            card.AddThemeStyleboxOverride("panel", Card(new Color(0.075f, 0.08f, 0.07f), Ui.Line, 1, 10, 10));
            var col = new VBoxContainer();
            col.AddThemeConstantOverride("separation", 6);
            var pic = new PanelContainer();
            pic.AddThemeStyleboxOverride("panel", Card(new Color(0.16f, 0.17f, 0.16f), new Color(0, 0, 0, 0), 0, 6, 0));
            pic.AddChild(new ItemIcon { Definition = "veh:" + type, CustomMinimumSize = new Vector2(250, 160) });
            col.AddChild(pic);
            col.AddChild(Ui.Label(v.GetProperty("name").GetString()!, 16, Ui.Text));
            col.AddChild(Tinted(Ui.Button("Spawnar na minha frente", () => Act("vehicle", ("type", type))), Ui.Olive));
            card.AddChild(col);
            _vehicles.AddChild(card);
        }
        _vehNear.Text = $"Veículos a 15 m: {d.GetProperty("nearVehicles").GetInt32()}   ";
    }

    Control PlayerCard(JsonElement p)
    {
        var peer = p.GetProperty("peer").GetInt32();
        var god = p.GetProperty("god").GetBoolean();
        var alive = p.GetProperty("alive").GetBoolean();
        var name = p.GetProperty("name").GetString()!;
        var role = p.GetProperty("role").GetString()!;
        var hp = p.GetProperty("hp").GetDouble();
        var roleColor = role switch { "Owner" => Ui.Accent, "Admin" => Ui.RarityColor("Epic"), "Moderator" => Ui.RarityColor("Rare"), _ => Ui.Muted };

        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", Card(new Color(0.075f, 0.08f, 0.07f), alive ? Ui.Line : Ui.Danger.Darkened(0.3f), 1, 8, 12));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 14);
        card.AddChild(row);
        // Avatar: initial on a disc in the role colour.
        var av = new PanelContainer { CustomMinimumSize = new Vector2(52, 52), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        av.AddThemeStyleboxOverride("panel", Card(roleColor.Darkened(0.55f), roleColor, 2, 26, 0));
        av.AddChild(Centered(Ui.Label(name[..1].ToUpperInvariant(), 24, Colors.White, HorizontalAlignment.Center)));
        row.AddChild(av);
        var info = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) };
        info.AddThemeConstantOverride("separation", 3);
        var line1 = new HBoxContainer();
        line1.AddThemeConstantOverride("separation", 8);
        line1.AddChild(Ui.Label(name, 17, Ui.Text));
        if (p.TryGetProperty("id", out var gid)) line1.AddChild(Tag($"ID {gid.GetInt32()}", Ui.Text));
        line1.AddChild(Tag(role, roleColor));
        if (god) line1.AddChild(Tag("GOD", Ui.RarityColor("Legendary")));
        if (!alive) line1.AddChild(Tag("MORTO", Ui.Danger));
        info.AddChild(line1);
        var hpRow = new HBoxContainer();
        hpRow.AddThemeConstantOverride("separation", 8);
        var bar = Ui.Bar(hp > 50 ? Ui.Olive.Lightened(0.2f) : hp > 20 ? Ui.Accent : Ui.Danger, 160, 8);
        bar.Value = hp;
        bar.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        hpRow.AddChild(bar);
        hpRow.AddChild(Ui.Label($"{hp:0} de vida  ·  {p.GetProperty("dist").GetDouble():0} m  ·  IP {p.GetProperty("ip").GetString()}", 12, Ui.Muted));
        info.AddChild(hpRow);
        row.AddChild(info);
        var actions = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = FlowContainer.AlignmentMode.End };
        actions.AddThemeConstantOverride("h_separation", 6);
        actions.AddThemeConstantOverride("v_separation", 6);
        actions.AddChild(Small("Aviso", () => Act("warn", ("peer", peer), ("reason", _reason.Text))));
        actions.AddChild(Small("Ir até", () => Act("tpto", ("peer", peer))));
        actions.AddChild(Small("Puxar", () => Act("bring", ("peer", peer))));
        actions.AddChild(Small("Curar", () => Act("heal", ("peer", peer)), Ui.Olive));
        actions.AddChild(Small(god ? "God: off" : "God", () => Act("god", ("peer", peer)), Ui.RarityColor("Legendary")));
        actions.AddChild(Small("Matar", () => Act("kill", ("peer", peer)), Ui.Danger));
        actions.AddChild(Small("Expulsar", () => Act("kick", ("peer", peer), ("reason", _reason.Text)), Ui.Danger));
        actions.AddChild(Small("Banir", () => Act("ban", ("peer", peer), ("reason", _reason.Text), ("hours", Hours())), Ui.Danger));
        actions.AddChild(Small("Banir IP", () => Act("ipban", ("peer", peer), ("reason", _reason.Text)), Ui.Danger));
        row.AddChild(actions);
        return card;
    }

    static Control Centered(Label l)
    {
        l.VerticalAlignment = VerticalAlignment.Center;
        l.SizeFlagsVertical = SizeFlags.ExpandFill;
        return l;
    }

    static PanelContainer Tag(string text, Color c)
    {
        var p = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        p.AddThemeStyleboxOverride("panel", Card(c.Darkened(0.7f), c, 1, 10, 7));
        p.AddChild(Ui.Label(text, 11, c));
        return p;
    }

    Control Line(string title, string detail, string button, Action a)
    {
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", Card(new Color(0.075f, 0.06f, 0.055f), Ui.Danger.Darkened(0.4f), 1, 8, 10));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        row.AddChild(Ui.Label(title, 15, Ui.Text));
        row.AddChild(Ui.Label(detail, 13, Ui.Muted));
        row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        row.AddChild(Small(button, a, Ui.Olive));
        card.AddChild(row);
        return card;
    }

    double Hours() => double.TryParse(_hours.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h) && h > 0 ? h : 0;

    void FillCategories()
    {
        if (_data is not { } d) return;
        Clear(_cats);
        var counts = d.GetProperty("items").EnumerateArray().GroupBy(i => i.GetProperty("cat").GetString() ?? "").ToDictionary(g => g.Key, g => g.Count());
        _cats.AddChild(Chip($"Todos  {counts.Values.Sum()}", () => { _cat = ""; FillCategories(); FillItems(); }, _cat == ""));
        foreach (var (cat, n) in counts.OrderBy(c => c.Key == "Weapon" ? 0 : 1).ThenBy(c => CategoryNames.GetValueOrDefault(c.Key, c.Key)))
        {
            var key = cat;
            _cats.AddChild(Chip($"{CategoryNames.GetValueOrDefault(cat, cat)}  {n}", () => { _cat = key; FillCategories(); FillItems(); }, _cat == cat));
        }
    }

    void FillItems()
    {
        if (_data is not { } d || _items is null) return;
        Clear(_items);
        var q = _search.Text.Trim().ToLowerInvariant();
        var shown = 0;
        foreach (var it in d.GetProperty("items").EnumerateArray())
        {
            var id = it.GetProperty("id").GetString()!;
            var name = it.GetProperty("name").GetString()!;
            var cat = it.GetProperty("cat").GetString() ?? "";
            if (_cat != "" && cat != _cat) continue;
            if (q != "" && !name.ToLowerInvariant().Contains(q) && !id.Contains(q)) continue;
            var rarity = it.TryGetProperty("rarity", out var r) ? r.GetString() ?? "Common" : "Common";
            _items.AddChild(ItemCard(id, name, cat, rarity));
            shown++;
        }
        if (shown == 0) _items.AddChild(Ui.Label("Nenhum item encontrado.", 14, Ui.Muted));
    }

    /// <summary>A clickable picture card: the rendered model on a soft backdrop, framed in the rarity colour.</summary>
    Button ItemCard(string id, string name, string cat, string rarity)
    {
        var rc = Ui.RarityColor(rarity);
        var b = new Button { CustomMinimumSize = new Vector2(150, 196), FocusMode = FocusModeEnum.None, TooltipText = $"{name}\n{id}\n{CategoryNames.GetValueOrDefault(cat, cat)} · {RarityNames.GetValueOrDefault(rarity, rarity)}" };
        b.AddThemeStyleboxOverride("normal", Card(new Color(0.08f, 0.085f, 0.075f), rc.Darkened(0.35f), 1, 10, 6));
        b.AddThemeStyleboxOverride("hover", Card(new Color(0.12f, 0.13f, 0.11f), rc, 2, 10, 6));
        b.AddThemeStyleboxOverride("pressed", Card(rc.Darkened(0.75f), rc, 2, 10, 6));
        b.Pressed += () => Act("give", ("def", id), ("qty", int.TryParse(_qty.Text, out var n) ? Math.Clamp(n, 1, 1000) : 1));
        var col = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        col.SetAnchorsPreset(LayoutPreset.FullRect, true);
        col.OffsetLeft = 8; col.OffsetRight = -8; col.OffsetTop = 8; col.OffsetBottom = -6;
        col.AddThemeConstantOverride("separation", 4);
        var pic = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        pic.AddThemeStyleboxOverride("panel", Card(rc.Darkened(0.82f) with { A = 1 }, new Color(0, 0, 0, 0), 0, 8, 2));
        pic.AddChild(new ItemIcon { Definition = id, CustomMinimumSize = new Vector2(0, 112) });
        col.AddChild(pic);
        var label = Ui.Label(name, 12, Ui.Text, HorizontalAlignment.Center);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.MaxLinesVisible = 2;
        label.CustomMinimumSize = new Vector2(130, 0);
        label.MouseFilter = MouseFilterEnum.Ignore;
        col.AddChild(label);
        var rl = Ui.Label(RarityNames.GetValueOrDefault(rarity, rarity).ToUpperInvariant(), 10, rc, HorizontalAlignment.Center);
        rl.MouseFilter = MouseFilterEnum.Ignore;
        col.AddChild(rl);
        b.AddChild(col);
        return b;
    }

    static Button Small(string text, Action a, Color? tint = null)
    {
        var b = Ui.Button(text, a);
        b.CustomMinimumSize = new Vector2(0, 30);
        b.AddThemeFontSizeOverride("font_size", 13);
        return tint is { } c ? Tinted(b, c) : b;
    }

    static void Clear(Node n)
    {
        foreach (var c in n.GetChildren()) { n.RemoveChild(c); c.QueueFree(); }
    }

    /// <summary>Test hook: press the "Pegar" button of an item (after a search) with the given quantity.</summary>
    public void DebugGive(string def, int qty) => Act("give", ("def", def), ("qty", qty));
    public void DebugAct(string action, params (string, object)[] args) => Act(action, args);
    public int DebugPlayerRows => _players.GetChildCount();
    public int DebugItemRows => _items.GetChildCount();
    public void DebugCategory(string cat) { _cat = cat; FillCategories(); FillItems(); }
}
