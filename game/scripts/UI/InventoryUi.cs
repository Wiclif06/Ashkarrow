using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.UI;

/// <summary>
/// Inventory screen (Tab): what lies on the ground around you on the left, your character with the clothing slots in
/// the middle, your backpack on the right. Items are dragged between them: onto the body to wear/hold, back into the
/// backpack to take off, onto the ground to drop. Click selects (details and buttons), double click uses.
/// Every action is a request; the server validates and answers with the new inventory.
/// </summary>
public partial class InventoryUi : Control
{
    public Action<string>? OnUse, OnEquip, OnDrop;
    public Action<string, string>? OnTake, OnPut;
    /// <summary>Move a carried item into a compartment (pockets, a worn piece's id, shoulder, holster, belt).</summary>
    public Action<string, string>? OnMove;
    public Action<string, bool>? OnWear;
    public Action<string, string, bool>? OnPickUp;
    public Action<string>? OnNotice;
    /// <summary>Items lying within reach: (spot/pile id, definition id, name).</summary>
    public Func<List<(string Cid, string Def, string Name)>>? Nearby;
    public string Model { get; set; } = Survivors.Default;

    public bool IsOpen => Visible;
    public string? ContainerId => _containerId;

    static readonly (string Slot, string Label)[] LeftSlots = [("Head", "Cabeça"), ("Torso", "Tronco"), ("Vest", "Colete"), ("Hands", "Mãos")];
    static readonly (string Slot, string Label)[] RightSlots = [("Back", "Costas"), ("Legs", "Pernas"), ("Feet", "Pés"), ("Weapon", "Em mãos")];

    static readonly Color PanelBg = new(0.055f, 0.06f, 0.055f, 0.93f);
    static readonly Color Edge = new(1, 1, 1, 0.07f);
    static readonly Color SlotBg = new(0.09f, 0.095f, 0.088f, 0.95f);

    JsonElement? _inventory;
    JsonElement? _container;
    string? _containerId;
    string? _equipped;
    readonly HashSet<string> _worn = new();
    readonly Dictionary<string, JsonElement> _items = new();

    VBoxContainer _bag = null!;
    HFlowContainer _ground = null!, _corpse = null!;
    Label _groundCount = null!, _corpseCount = null!;
    Control _leftPanel = null!;
    /// <summary>Compartments folded shut by a click on their header (kept while the game runs).</summary>
    static readonly HashSet<string> Folded = new();
    // Hover tooltip.
    PanelContainer _tip = null!;
    VBoxContainer _tipBody = null!;
    Drag? _hover;
    bool _tipPinned;
    double _hoverT;
    /// <summary>Drop targets: compartment id → its panel.</summary>
    readonly Dictionary<string, Control> _compPanels = new();
    public const float Cell = 50, Gap = 4;
    Control _bagZone = null!, _groundZone = null!, _dollZone = null!, _corpseZone = null!;
    Label _weightLabel = null!, _stats = null!, _corpseTitle = null!, _groundEmpty = null!;
    ProgressBar _weightBar = null!;
    readonly Dictionary<string, SlotBox> _slots = new();
    PanelContainer _details = null!;
    VBoxContainer _detailsBody = null!;
    SubViewport _dollView = null!;
    Humanoid? _doll;
    string _dollModel = "";
    Node3D _dollPivot = null!;
    string _groundKey = "";
    double _groundTimer;

    // Selection / drag state.
    Drag? _selected;
    Drag? _drag;
    Vector2 _pressAt;
    bool _pressed;
    Control? _ghost;

    public record Drag(string Kind, string Id, string Def, string Name, string Cid = "", string Meta = "");   // Kind: bag, worn, ground, corpse

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        AddChild(new ColorRect { Color = new Color(0.01f, 0.012f, 0.01f, 0.72f), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore });

        var root = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        root.AddThemeConstantOverride("separation", 14);
        root.SetAnchorsPreset(LayoutPreset.FullRect, true);
        root.OffsetLeft = 40; root.OffsetRight = -40; root.OffsetTop = 40; root.OffsetBottom = -64;
        AddChild(root);

        // ---- left: the vicinity — an open chest / body / stash, then the ground around you
        var left = Panel(root, 380);
        _leftPanel = left;
        var leftCol = Col(left);
        leftCol.AddChild(Header("PERTO DE VOCÊ", "baús, corpos e o chão ao seu alcance · arraste para pegar"));
        var leftScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, MouseFilter = MouseFilterEnum.Pass };
        leftCol.AddChild(leftScroll);
        var leftList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        leftList.AddThemeConstantOverride("separation", 8);
        var lpad = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        lpad.AddThemeConstantOverride("margin_right", 12);
        leftScroll.AddChild(lpad);
        lpad.AddChild(leftList);
        _corpseZone = Section(leftList, out _corpseTitle, out _corpseCount, out _corpse);
        _corpseZone.Visible = false;
        _groundZone = Section(leftList, out var groundTitle, out _groundCount, out _ground);
        groundTitle.Text = "NO CHÃO";
        _groundEmpty = Ui.Label("Nada por perto. Itens no chão aparecem aqui quando você está ao lado deles.", 11, Ui.Muted);
        _groundEmpty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _groundEmpty.CustomMinimumSize = new Vector2(300, 0);
        _ground.AddChild(_groundEmpty);

        // ---- middle: character with slots
        var mid = Panel(root, 520);
        var midCol = Col(mid);
        midCol.AddChild(Header("PERSONAGEM", "arraste roupas para vestir"));
        var body = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        body.AddThemeConstantOverride("separation", 8);
        midCol.AddChild(body);
        var lslots = SlotColumn(body, LeftSlots);
        _dollZone = new SubViewportContainer { Stretch = true, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        body.AddChild(_dollZone);
        BuildDollView((SubViewportContainer)_dollZone);
        var rslots = SlotColumn(body, RightSlots);
        _ = lslots; _ = rslots;
        _stats = Ui.Label("", 12, Ui.Muted, HorizontalAlignment.Center);
        midCol.AddChild(_stats);

        // ---- right: backpack + details
        var right = Panel(root, 0);
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var rightCol = Col(right);
        rightCol.AddChild(Header("INVENTÁRIO", "cada roupa e bolsa tem o seu compartimento · arraste entre eles"));
        var wrow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        wrow.AddThemeConstantOverride("separation", 10);
        _weightBar = Ui.Bar(Ui.Olive, 200, 6);
        _weightBar.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _weightBar.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _weightLabel = Ui.Label("", 12, Ui.Muted, HorizontalAlignment.Right);
        wrow.AddChild(_weightBar);
        wrow.AddChild(_weightLabel);
        rightCol.AddChild(wrow);
        _bagZone = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, MouseFilter = MouseFilterEnum.Pass };
        rightCol.AddChild(_bagZone);
        _bag = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        _bag.AddThemeConstantOverride("separation", 8);
        var pad = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        pad.AddThemeConstantOverride("margin_right", 16);
        _bagZone.AddChild(pad);
        pad.AddChild(_bag);
        _details = new PanelContainer { CustomMinimumSize = new Vector2(0, 132), MouseFilter = MouseFilterEnum.Stop };
        _details.AddThemeStyleboxOverride("panel", Ui.Box(new Color(0.08f, 0.085f, 0.078f, 0.95f), Edge, 1, 12));
        _detailsBody = new VBoxContainer();
        _detailsBody.AddThemeConstantOverride("separation", 6);
        _details.AddChild(_detailsBody);
        rightCol.AddChild(_details);

        _tip = new PanelContainer { Visible = false, MouseFilter = MouseFilterEnum.Ignore, ZIndex = 90, CustomMinimumSize = new Vector2(230, 0) };
        _tip.AddThemeStyleboxOverride("panel", Ui.Box(new Color(0.03f, 0.035f, 0.03f, 0.96f), new Color(1, 1, 1, 0.18f), 1, 9));
        _tipBody = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _tipBody.AddThemeConstantOverride("separation", 2);
        _tip.AddChild(_tipBody);

        var help = Ui.Label("Arraste: corpo = vestir/segurar · compartimento = guardar ali · chão = largar     Clique duplo: usar     Tab ou Esc: fechar", 12, new Color(1, 1, 1, 0.5f), HorizontalAlignment.Center);
        help.SetAnchorsPreset(LayoutPreset.BottomWide, true);
        help.OffsetTop = -46; help.OffsetBottom = -22;
        AddChild(help);
        AddChild(_tip);
    }

    /// <summary>A vicinity section: header bar (name and how full) over a grid of item cells.</summary>
    static PanelContainer Section(Container parent, out Label title, out Label count, out HFlowContainer flow)
    {
        var p = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        p.AddThemeStyleboxOverride("panel", Ui.Box(new Color(0.075f, 0.08f, 0.072f, 0.95f), new Color(1, 1, 1, 0.09f), 1, 8));
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        v.AddThemeConstantOverride("separation", 6);
        p.AddChild(v);
        var head = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        v.AddChild(head);
        title = Ui.Label("", 12, Ui.Text);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.ClipText = true;
        head.AddChild(title);
        count = Ui.Label("", 11, Ui.Accent, HorizontalAlignment.Right);
        head.AddChild(count);
        flow = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(0, Cell) };
        flow.AddThemeConstantOverride("h_separation", (int)Gap);
        flow.AddThemeConstantOverride("v_separation", (int)Gap);
        v.AddChild(flow);
        parent.AddChild(p);
        return p;
    }

    /// <summary>The DayZ-style condition grades.</summary>
    public static (string Word, Color Color, Color Tint) Condition(double dur) => dur switch
    {
        >= 70 => ("Intacto", new Color(0.62f, 0.8f, 0.5f), new Color(0.12f, 0.125f, 0.115f, 0.97f)),
        >= 50 => ("Desgastado", new Color(0.88f, 0.8f, 0.42f), new Color(0.16f, 0.15f, 0.09f, 0.97f)),
        >= 30 => ("Danificado", new Color(0.95f, 0.6f, 0.26f), new Color(0.19f, 0.12f, 0.07f, 0.97f)),
        > 0 => ("Muito danificado", new Color(0.92f, 0.32f, 0.22f), new Color(0.21f, 0.08f, 0.06f, 0.97f)),
        _ => ("Arruinado", new Color(0.62f, 0.18f, 0.14f), new Color(0.12f, 0.04f, 0.04f, 0.97f)),
    };

    JsonElement? DataOf(Drag d)
    {
        if (d.Kind is "bag" or "worn") return _items.TryGetValue(d.Id, out var it) ? it : null;
        if (d.Kind == "corpse" && _container is { } c)
            foreach (var it in c.GetProperty("items").EnumerateArray())
                if (it.GetProperty("id").GetString() == d.Id) return it;
        return null;
    }

    /// <summary>Test hooks: fold / unfold a compartment, and show the tooltip of the first tile of an item.</summary>
    public void DebugFold(string cid) { if (!Folded.Remove(cid)) Folded.Add(cid); Render(); }
    public void DebugTip(string def)
    {
        static ItemTile? Find(Node n, string def)
        {
            foreach (var c in n.GetChildren())
                if (c is ItemTile t && t.Item.Def == def) return t;
                else if (Find(c, def) is { } hit) return hit;
            return null;
        }
        _tipPinned = def != "";
        if (!_tipPinned || (Find(_bag, def) ?? Find(_ground, def)) is not { } tile) { _tip.Visible = false; return; }
        ShowTip(tile.Item);
        var r = tile.GetGlobalRect();
        _tip.GlobalPosition = r.Position + new Vector2(r.Size.X * 0.6f, r.Size.Y * 0.7f);
    }

    void ShowTip(Drag d)
    {
        _tipBody.QueueFreeChildren();
        var data = DataOf(d);
        var rarity = data?.GetProperty("rarity").GetString() ?? "Common";
        _tipBody.AddChild(Ui.Label(d.Name, 13, Ui.RarityColor(rarity)));
        if (data is { } x)
        {
            var qty = x.GetProperty("quantity").GetInt32();
            _tipBody.AddChild(Ui.Label($"{ItemRules.Pt(x.GetProperty("category").GetString()!)} · {x.GetProperty("weight").GetDouble() * qty:0.00} kg" + (qty > 1 ? $" · ×{qty}" : ""), 11, Ui.Muted));
            var (word, color, _) = Condition(x.GetProperty("durability").GetDouble());
            _tipBody.AddChild(Ui.Label(word, 11, color));
        }
        else _tipBody.AddChild(Ui.Label(d.Kind == "ground" ? "No chão" : "", 11, Ui.Muted));
        var hint = d.Kind switch
        {
            "ground" or "corpse" => "Clique duplo: pegar",
            "worn" => "Clique duplo: tirar",
            _ when ItemRules.Consumables.ContainsKey(d.Def) => "Clique duplo: usar",
            _ when SlotOf(d.Def) is not null => "Clique duplo: vestir / segurar",
            _ => "",
        };
        if (hint != "") _tipBody.AddChild(Ui.Label(hint, 10, new Color(1, 1, 1, 0.4f)));
        _tip.Visible = true;
        _tip.ResetSize();
    }

    // ------------------------------------------------------------------ layout helpers

    static PanelContainer Panel(Container parent, float width)
    {
        var p = new PanelContainer { CustomMinimumSize = new Vector2(width, 0), MouseFilter = MouseFilterEnum.Ignore };
        p.AddThemeStyleboxOverride("panel", Ui.Box(PanelBg, Edge, 1, 16));
        parent.AddChild(p);
        return p;
    }

    static VBoxContainer Col(Container parent)
    {
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        v.AddThemeConstantOverride("separation", 10);
        parent.AddChild(v);
        return v;
    }

    static Control Header(string title, string hint)
    {
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        v.AddThemeConstantOverride("separation", 0);
        v.AddChild(Ui.Label(title, 16, Ui.Text));
        if (hint != "") v.AddChild(Ui.Label(hint, 11, Ui.Muted));
        return v;
    }

    static GridContainer Grid(Container parent, int columns, float minHeight = 0)
    {
        var g = new GridContainer { Columns = columns, MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(0, minHeight) };
        g.AddThemeConstantOverride("h_separation", 8);
        g.AddThemeConstantOverride("v_separation", 8);
        parent.AddChild(g);
        return g;
    }

    VBoxContainer SlotColumn(Container parent, (string Slot, string Label)[] slots)
    {
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
        v.AddThemeConstantOverride("separation", 10);
        parent.AddChild(v);
        foreach (var (slot, label) in slots)
        {
            var box = new SlotBox(slot, label);
            v.AddChild(box);
            _slots[slot] = box;
        }
        return v;
    }

    void BuildDollView(SubViewportContainer frame)
    {
        _dollView = new SubViewport { OwnWorld3D = true, TransparentBg = true, Msaa3D = Viewport.Msaa.Msaa4X, Size = new Vector2I(300, 520) };
        frame.AddChild(_dollView);
        _dollView.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.ClearColor, AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.6f, 0.62f, 0.66f), AmbientLightEnergy = 0.5f, TonemapMode = Godot.Environment.ToneMapper.Filmic,
            },
        });
        _dollView.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-35, 30, 0), LightEnergy = 1.5f, ShadowEnabled = true });
        _dollView.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-10, 200, 0), LightEnergy = 0.7f, LightColor = new Color(0.75f, 0.85f, 1f) });
        _dollView.AddChild(new Camera3D { Fov = 28, Current = true, Position = new Vector3(0, 0.95f, 4.3f), RotationDegrees = new Vector3(-2, 0, 0) });
        var floor = new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.55f, BottomRadius = 0.55f, Height = 0.02f } };
        floor.MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0, 0, 0, 0.35f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
        _dollView.AddChild(floor);
        _dollPivot = new Node3D();
        _dollView.AddChild(_dollPivot);
    }

    void EnsureDoll()
    {
        if (_doll is not null && _dollModel == Model) return;
        _doll?.QueueFree();
        _dollModel = Model;
        _doll = Humanoid.Create(HumanoidStyle.Survivor, Model);
        _doll.RotationDegrees = new Vector3(0, 180, 0);   // face the camera
        _dollPivot.AddChild(_doll);
    }

    // ------------------------------------------------------------------ open / data

    public void Open()
    {
        Visible = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        EnsureDoll();
        _groundKey = "";
        Render();
        RenderGround();
    }

    public void Close()
    {
        Visible = false;
        _containerId = null;
        _container = null;
        EndDrag();
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    public void SetInventory(JsonElement inv)
    {
        _inventory = inv;
        _equipped = inv.GetProperty("equipped").ValueKind == JsonValueKind.Null ? null : inv.GetProperty("equipped").GetString();
        _worn.Clear();
        if (inv.TryGetProperty("worn", out var worn))
            foreach (var w in worn.EnumerateArray()) _worn.Add(w.GetString()!);
        if (Visible) Render();
    }

    public void ShowContainer(JsonElement c)
    {
        _containerId = c.GetProperty("id").GetString();
        _container = c;
        if (!Visible) Open(); else RenderCorpse();
    }

    // ------------------------------------------------------------------ rendering

    void Render()
    {
        _items.Clear();
        _bag.QueueFreeChildren();
        _compPanels.Clear();
        foreach (var s in _slots.Values) s.Set(null);
        if (_inventory is not { } inv) return;
        double warmth = 0, armor = 0;
        foreach (var it in inv.GetProperty("items").EnumerateArray())
        {
            var id = it.GetProperty("id").GetString()!;
            var def = it.GetProperty("definitionId").GetString()!;
            _items[id] = it;
            if (_worn.Contains(id) && ItemRules.Clothing.TryGetValue(def, out var cd))
            {
                warmth += cd.Warmth;
                armor += cd.Armor;
                _slots[cd.Slot].Set(Info(it, "worn"));
                continue;
            }
            if (id == _equipped) { _slots["Weapon"].Set(Info(it, "worn")); continue; }
        }
        RenderCargo(inv);
        _stats.Text = $"Agasalho +{warmth:0.0} °C     Proteção {Math.Min(armor, 0.5) * 100:0}%";
        _doll?.SetHeld(_equipped is { } e && _items.TryGetValue(e, out var held) ? held.GetProperty("definitionId").GetString()!
            + (held.TryGetProperty("metadata", out var hm) && ItemRules.Suppressed(hm.ValueKind == System.Text.Json.JsonValueKind.String ? hm.GetString() : null) ? WeaponModels.SuppressedSuffix : "") : "");
        _doll?.SetOutfit(OutfitOf(_worn, _items));
        RenderCorpse();
        ShowDetails(_selected is { } sel && (sel.Kind is "bag" or "worn") && !_items.ContainsKey(sel.Id) ? null : _selected);
    }

    /// <summary>The carried items, compartment by compartment: weapon hangers, pockets, then every worn piece with room.</summary>
    void RenderCargo(JsonElement inv)
    {
        if (!inv.TryGetProperty("cargo", out var cargo)) return;
        var place = new Dictionary<string, string>();
        foreach (var p in cargo.GetProperty("place").EnumerateObject()) place[p.Name] = p.Value.GetString()!;
        var sizes = new Dictionary<string, int>();
        foreach (var p in cargo.GetProperty("sizes").EnumerateObject()) sizes[p.Name] = p.Value.GetInt32();
        var overflow = cargo.GetProperty("overflow").EnumerateArray().Select(o => o.GetString()!).ToHashSet();
        int SizeOf(string id) => sizes.GetValueOrDefault(id, 1);
        IEnumerable<JsonElement> In(string comp) => _items.Where(kv => place.GetValueOrDefault(kv.Key) == comp && !overflow.Contains(kv.Key))
            .Select(kv => kv.Value).OrderByDescending(v => SizeOf(v.GetProperty("id").GetString()!));

        var comps = cargo.GetProperty("compartments").EnumerateArray().ToList();
        // Weapon hangers in one row.
        var hangers = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        hangers.AddThemeConstantOverride("separation", 8);
        _bag.AddChild(hangers);
        foreach (var c in comps.Where(c => c.GetProperty("weapon").GetBoolean()))
        {
            var cid = c.GetProperty("id").GetString()!;
            var shape = cid switch { Cargo.Shoulder => (4, 2), Cargo.Holster => (2, 1), _ => (1, 1) };
            var panel = CompPanel(c.GetProperty("name").GetString()!.ToUpperInvariant(), "", null, out var flow, hanger: true);
            panel.SizeFlagsHorizontal = cid == Cargo.Shoulder ? SizeFlags.ExpandFill : SizeFlags.Fill;
            hangers.AddChild(panel);
            _compPanels[cid] = panel;
            var held = In(cid).FirstOrDefault();
            if (held.ValueKind == JsonValueKind.Object) flow.AddChild(new ItemTile(Info(held, "bag"), held, shape.Item1, shape.Item2));
            else flow.AddChild(new EmptyCell(shape.Item1, shape.Item2, cid switch { Cargo.Shoulder => "fuzil / escopeta", Cargo.Holster => "pistola", _ => "faca" }));
        }
        foreach (var c in comps.Where(c => !c.GetProperty("weapon").GetBoolean()))
        {
            var cid = c.GetProperty("id").GetString()!;
            var cells = c.GetProperty("cells").GetInt32();
            var used = c.GetProperty("used").GetInt32();
            var def = c.GetProperty("def").ValueKind == JsonValueKind.String ? c.GetProperty("def").GetString() : null;
            var panel = CompPanel(c.GetProperty("name").GetString()!.ToUpperInvariant(), $"{used} / {cells}", def, out var flow, fold: cid);
            _bag.AddChild(panel);
            _compPanels[cid] = panel;
            foreach (var it in In(cid))
            {
                var (w, h) = Cargo.Shape(SizeOf(it.GetProperty("id").GetString()!));
                flow.AddChild(new ItemTile(Info(it, "bag"), it, w, h));
            }
            for (var i = used; i < cells; i++) flow.AddChild(new EmptyCell(1, 1, ""));
        }
        if (overflow.Count > 0)
        {
            var panel = CompPanel("SEM LUGAR — largue ou vista algo com bolsos", "", null, out var flow, danger: true);
            _bag.AddChild(panel);
            foreach (var id in overflow.Where(_items.ContainsKey))
            {
                var (w, h) = Cargo.Shape(SizeOf(id));
                flow.AddChild(new ItemTile(Info(_items[id], "bag"), _items[id], w, h));
            }
        }
        var total = cargo.GetProperty("cells").GetInt32();
        var usedCells = cargo.GetProperty("usedCells").GetInt32();
        _weightBar.MaxValue = Math.Max(1, total);
        _weightBar.Value = usedCells;
        _weightLabel.Text = $"{usedCells} / {total} slots     {inv.GetProperty("weight").GetDouble():0.0} kg";
    }

    PanelContainer CompPanel(string title, string count, string? def, out HFlowContainer flow, bool hanger = false, bool danger = false, string? fold = null)
    {
        var folded = fold is not null && Folded.Contains(fold);
        var p = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        p.AddThemeStyleboxOverride("panel", Ui.Box(danger ? new Color(0.16f, 0.05f, 0.04f, 0.9f) : new Color(0.075f, 0.08f, 0.072f, 0.95f),
            danger ? Ui.Danger : new Color(1, 1, 1, 0.09f), 1, 8));
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        v.AddThemeConstantOverride("separation", 6);
        p.AddChild(v);
        var head = new HBoxContainer { MouseFilter = fold is null ? MouseFilterEnum.Ignore : MouseFilterEnum.Stop };
        head.AddThemeConstantOverride("separation", 6);
        v.AddChild(head);
        if (fold is not null)
        {
            head.MouseDefaultCursorShape = CursorShape.PointingHand;
            head.TooltipText = folded ? "Clique para abrir" : "Clique para recolher";
            head.GuiInput += e =>
            {
                if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) return;
                if (!Folded.Remove(fold)) Folded.Add(fold);
                Callable.From(Render).CallDeferred();
            };
            head.AddChild(Ui.Label(folded ? "▸" : "▾", 13, Ui.Muted));
        }
        if (def is not null) head.AddChild(new ItemIcon { Definition = def, CustomMinimumSize = new Vector2(22, 22) });
        var t = Ui.Label(title, hanger ? 10 : 12, danger ? Ui.Danger : hanger ? Ui.Muted : Ui.Text);
        t.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        t.ClipText = true;
        head.AddChild(t);
        if (count != "") head.AddChild(Ui.Label(count, 12, Ui.Accent, HorizontalAlignment.Right));
        flow = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore };
        flow.AddThemeConstantOverride("h_separation", (int)Gap);
        flow.AddThemeConstantOverride("v_separation", (int)Gap);
        v.AddChild(flow);
        flow.Visible = !folded;
        return p;
    }

    void RenderCorpse()
    {
        _corpse.QueueFreeChildren();
        _corpseZone.Visible = _container is not null;
        if (_container is not { } c) return;
        _corpseTitle.Text = c.GetProperty("title").GetString()!.ToUpperInvariant();
        var items = c.GetProperty("items");
        var n = items.GetArrayLength();
        var slots = c.TryGetProperty("slots", out var sl) ? sl.GetInt32() : 0;
        var maxKg = c.TryGetProperty("maxKg", out var mk) ? mk.GetDouble() : 0;
        var kg = items.EnumerateArray().Sum(it => it.GetProperty("weight").GetDouble() * it.GetProperty("quantity").GetInt32());
        _corpseCount.Text = slots > 0 ? $"{n} / {slots}     {kg:0.0} / {maxKg:0} kg" : $"{n} {(n == 1 ? "item" : "itens")}     {kg:0.0} kg";
        foreach (var it in items.EnumerateArray().OrderByDescending(it => Cargo.Size(it.GetProperty("definitionId").GetString()!, it.GetProperty("category").GetString()!)))
        {
            var (w, h) = Cargo.Shape(Cargo.Size(it.GetProperty("definitionId").GetString()!, it.GetProperty("category").GetString()!));
            _corpse.AddChild(new ItemTile(Info(it, "corpse", _containerId!), it, Math.Min(w, 4), h));
        }
        for (var i = n; i < Math.Min(slots, 60); i++) _corpse.AddChild(new EmptyCell(1, 1, ""));
        if (n == 0 && slots == 0) _corpse.AddChild(Ui.Label("Vazio.", 12, Ui.Muted));
    }

    void RenderGround()
    {
        var near = Nearby?.Invoke() ?? [];
        var key = string.Join("|", near.Select(n => n.Cid + n.Def));
        if (key == _groundKey) return;
        _groundKey = key;
        foreach (var child in _ground.GetChildren()) if (child != _groundEmpty) child.QueueFree();
        _groundEmpty.Visible = near.Count == 0;
        _groundCount.Text = near.Count == 0 ? "" : $"{near.Count} {(near.Count == 1 ? "item" : "itens")}";
        foreach (var (cid, def, name) in near.OrderByDescending(n => Cargo.Size(n.Def)))
        {
            var (w, h) = Cargo.Shape(Cargo.Size(def));
            _ground.AddChild(new ItemTile(new Drag("ground", "", def, name, cid), null, Math.Min(w, 4), h));
        }
    }

    static Drag Info(JsonElement it, string kind, string cid = "") =>
        new(kind, it.GetProperty("id").GetString()!, it.GetProperty("definitionId").GetString()!, it.GetProperty("name").GetString()!, cid,
            it.TryGetProperty("metadata", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.String ? m.GetString()! : "");

    void ShowDetails(Drag? d)
    {
        _selected = d;
        _detailsBody.QueueFreeChildren();
        if (d is null)
        {
            _detailsBody.AddChild(Ui.Label("Clique num item para ver os detalhes.", 12, Ui.Muted));
            return;
        }
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        _detailsBody.AddChild(row);
        row.AddChild(new ItemIcon { Definition = d.Def, CustomMinimumSize = new Vector2(84, 84) });
        var text = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        text.AddThemeConstantOverride("separation", 2);
        row.AddChild(text);
        JsonElement? it = d.Kind is "bag" or "worn" && _items.TryGetValue(d.Id, out var found) ? found : null;
        var rarity = it?.GetProperty("rarity").GetString() ?? "Common";
        text.AddChild(Ui.Label(d.Name, 16, Ui.RarityColor(rarity)));
        var lines = new List<string>();
        if (it is { } x)
        {
            var qty = x.GetProperty("quantity").GetInt32();
            lines.Add($"{ItemRules.Pt(x.GetProperty("category").GetString()!)} · {ItemRules.RarityPt(rarity)} · {x.GetProperty("weight").GetDouble() * qty:0.00} kg" + (qty > 1 ? $" · ×{qty}" : ""));
            var dur = x.GetProperty("durability").GetDouble();
            lines.Add($"Condição: {Condition(dur).Word}" + (dur < 100 ? $" ({dur:0}%)" : ""));
        }
        else lines.Add(d.Kind == "ground" ? "No chão, ao seu lado." : "No corpo.");
        if (ItemRules.Clothing.TryGetValue(d.Def, out var cd))
            lines.Add($"Veste: {ItemRules.SlotPt(cd.Slot)} · agasalho +{cd.Warmth:0.00} °C" + (cd.Armor > 0 ? $" · proteção {cd.Armor * 100:0}%" : "") + (cd.RainProof ? " · impermeável" : ""));
        if (ItemRules.Weapons.TryGetValue(d.Def, out var w))
            lines.Add(w.Mode == FireMode.Melee ? $"Arma branca · dano {w.Damage:0}" : $"Dano {w.Damage:0} · pente {w.Magazine} · alcance {w.Range:0} m"
                );
        if (ItemRules.Weapons.ContainsKey(d.Def))
        {
            var mounted = ItemRules.Tokens(d.Meta).Select(t => ItemRules.ByToken(t)?.Name).Where(n => n is not null).ToList();
            if (mounted.Count > 0) lines.Add("Acoplado: " + string.Join(", ", mounted));
            var fits = ItemRules.Attachments.Values.Where(a => ItemRules.Fits(d.Def, a.Id)).Select(a => a.Name).ToList();
            if (fits.Count > 0) lines.Add("Aceita: " + string.Join(", ", fits));
        }
        if (ItemRules.Attachments.TryGetValue(d.Def, out var att))
            lines.Add(att.Slot switch { "muzzle" => "Silenciador", "optic" => "Mira", "grip" => "Empunhadura", _ => "Trilho lateral" } + " para " + att.Hint + ".");
        if (d.Def == ItemRules.Suppressor) lines.Add("O disparo fica bem mais baixo e os zumbis só ouvem de perto.");
        if (ItemRules.Consumables.TryGetValue(d.Def, out var fx))
            lines.Add(string.Join(" · ", new[] { fx.Hunger > 0 ? $"fome +{fx.Hunger:0}" : "", fx.Thirst > 0 ? $"sede +{fx.Thirst:0}" : "", fx.Health > 0 ? $"vida +{fx.Health:0}" : "",
                fx.StopBleeding ? "para sangramento" : "", fx.FixFractures ? "imobiliza fratura" : "", fx.Infection < 0 ? "trata infecção" : "" }.Where(s => s != "")));
        foreach (var l in lines) text.AddChild(Ui.Label(l, 12, Ui.Muted));

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 8);
        _detailsBody.AddChild(buttons);
        foreach (var (label, act) in Actions(d)) buttons.AddChild(Ui.Button(label, act, 96));
    }

    static string ShortName(string token) => token switch
    {
        _ when token.StartsWith("suppressor") => "silenciador", "reddot" => "red dot", "holo" => "holográfica", "acog" => "luneta 4x",
        "scope8" => "luneta 8x", "vgrip" or "agrip" => "empunhadura", "laser" => "laser", "light" => "lanterna", _ => token,
    };

    IEnumerable<(string, Action)> Actions(Drag d)
    {
        switch (d.Kind)
        {
            case "bag":
                if (ItemRules.Clothing.ContainsKey(d.Def)) yield return ("Vestir", () => OnWear?.Invoke(d.Id, true));
                else if (ItemRules.Weapons.ContainsKey(d.Def)) yield return ("Segurar", () => OnWear?.Invoke(d.Id, true));
                else if (ItemRules.Consumables.ContainsKey(d.Def)) yield return ("Usar", () => OnUse?.Invoke(d.Id));
                else if (ItemRules.Attachments.ContainsKey(d.Def)) yield return ("Acoplar na arma", () => OnUse?.Invoke(d.Id));
                else if (d.Def == "veh_repairkit") yield return ("Reparar veículo", () => OnUse?.Invoke(d.Id));
                else if (d.Def == "veh_fuelcan") yield return ("Abastecer veículo", () => OnUse?.Invoke(d.Id));
                foreach (var t in ItemRules.Tokens(d.Meta))
                    yield return ("Tirar " + ShortName(t), () => OnUse?.Invoke("detach:" + d.Id + ":" + t));
                if (_containerId is not null) yield return ("Guardar no corpo", () => OnPut?.Invoke(_containerId, d.Id));
                yield return ("Largar", () => OnDrop?.Invoke(d.Id));
                break;
            case "worn":
                yield return (ItemRules.Weapons.ContainsKey(d.Def) ? "Guardar" : "Tirar", () => OnWear?.Invoke(d.Id, false));
                foreach (var t in ItemRules.Tokens(d.Meta))
                    yield return ("Tirar " + ShortName(t), () => OnUse?.Invoke("detach:" + d.Id + ":" + t));
                yield return ("Largar", () => OnDrop?.Invoke(d.Id));
                break;
            case "ground":
                yield return ("Pegar", () => OnPickUp?.Invoke(d.Cid, "", false));
                if (ItemRules.Clothing.ContainsKey(d.Def)) yield return ("Vestir", () => OnPickUp?.Invoke(d.Cid, "", true));
                break;
            case "corpse":
                yield return ("Pegar", () => OnTake?.Invoke(d.Cid, d.Id));
                if (ItemRules.Clothing.ContainsKey(d.Def)) yield return ("Vestir", () => OnPickUp?.Invoke(d.Cid, d.Id, true));
                break;
        }
    }

    // ------------------------------------------------------------------ input: select, double click, drag

    public override void _Process(double delta)
    {
        using var __prof = Ashkarrow.Core.Prof.S("InventoryUi.I");
        if (!Visible) return;
        _groundTimer -= delta;
        if (_groundTimer <= 0) { _groundTimer = 0.4; RenderGround(); }
        if (_dollPivot is not null && _drag is null) _dollPivot.RotateY((float)delta * 0.25f * Mathf.Sin((float)Time.GetTicksMsec() / 2500f));
        if (_ghost is not null) _ghost.GlobalPosition = GetGlobalMousePosition() - _ghost.Size / 2;
        foreach (var s in _slots.Values) s.Highlight(_drag is not null && Fits(_drag, s.Slot));
        // Hover tooltip, DayZ style: name, weight and condition after a short pause over an item.
        var mp = GetGlobalMousePosition();
        if (_tipPinned) return;
        var over = _drag is null ? TileAt(mp) : null;
        if (over != _hover) { _hover = over; _hoverT = 0; _tip.Visible = false; }
        else if (over is not null && !_tip.Visible && (_hoverT += delta) > 0.35) ShowTip(over);
        if (_tip.Visible)
        {
            var vs = GetViewportRect().Size;
            _tip.GlobalPosition = new Vector2(Mathf.Min(mp.X + 18, vs.X - _tip.Size.X - 8), Mathf.Min(mp.Y + 20, vs.Y - _tip.Size.Y - 8));
        }
    }

    public override void _Input(InputEvent e)
    {
        if (!Visible) return;
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } mb:
            {
                var hit = TileAt(mb.GlobalPosition);
                if (hit is null) { _pressed = false; return; }
                if (mb.DoubleClick) { QuickUse(hit); GetViewport().SetInputAsHandled(); return; }
                _pressed = true;
                _pressAt = mb.GlobalPosition;
                _drag = null;
                ShowDetails(hit);
                GetViewport().SetInputAsHandled();
                break;
            }
            case InputEventMouseMotion mm when _pressed && _drag is null && mm.GlobalPosition.DistanceTo(_pressAt) > 6:
                if (TileAt(_pressAt) is { } start) BeginDrag(start);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } up:
                _pressed = false;
                if (_drag is { } d)
                {
                    Dropped(d, up.GlobalPosition);
                    EndDrag();
                    GetViewport().SetInputAsHandled();
                }
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true } rb:
                if (TileAt(rb.GlobalPosition) is { } r) { QuickUse(r); GetViewport().SetInputAsHandled(); }
                break;
        }
    }

    Drag? TileAt(Vector2 p)
    {
        foreach (var s in _slots.Values)
            if (s.Item is not null && s.GetGlobalRect().HasPoint(p)) return s.Item;
        foreach (var grid in new Control[] { _bag, _ground, _corpse })
            if (FindTile(grid, p) is { } hit) return hit;
        return null;
    }

    static Drag? FindTile(Node n, Vector2 p)
    {
        foreach (var c in n.GetChildren())
        {
            if (c is ItemTile t) { if (t.IsVisibleInTree() && t.GetGlobalRect().HasPoint(p)) return t.Item; }
            else if (FindTile(c, p) is { } hit) return hit;
        }
        return null;
    }

    void BeginDrag(Drag d)
    {
        _drag = d;
        _ghost = new ItemIcon { Definition = d.Def, Size = new Vector2(72, 72), Modulate = new Color(1, 1, 1, 0.85f), ZIndex = 100 };
        AddChild(_ghost);
    }

    void EndDrag()
    {
        _drag = null;
        _ghost?.QueueFree();
        _ghost = null;
    }

    static string? SlotOf(string def) =>
        ItemRules.Clothing.TryGetValue(def, out var c) ? c.Slot : ItemRules.Weapons.ContainsKey(def) ? "Weapon" : null;

    /// <summary>Worn clothing as the comma-separated definition ids <see cref="Humanoid.SetOutfit"/> takes.</summary>
    public static string OutfitOf(IEnumerable<string> worn, IReadOnlyDictionary<string, JsonElement> items) =>
        string.Join(",", worn.Where(items.ContainsKey).Select(w => items[w].GetProperty("definitionId").GetString()).Order());

    static bool Fits(Drag d, string slot) => d.Kind != "worn" && SlotOf(d.Def) == slot;

    /// <summary>Double click / right click: the obvious action for the item where it is.</summary>
    void QuickUse(Drag d)
    {
        switch (d.Kind)
        {
            case "bag" when ItemRules.Consumables.ContainsKey(d.Def) || d.Def is "veh_repairkit" or "veh_fuelcan": OnUse?.Invoke(d.Id); break;
            case "bag" when SlotOf(d.Def) is not null: OnWear?.Invoke(d.Id, true); break;
            case "worn": OnWear?.Invoke(d.Id, false); break;
            case "ground": OnPickUp?.Invoke(d.Cid, "", false); break;
            case "corpse": OnTake?.Invoke(d.Cid, d.Id); break;
        }
    }

    void Dropped(Drag d, Vector2 at)
    {
        bool Over(Control c) => c.IsVisibleInTree() && c.GetGlobalRect().HasPoint(at);
        var slot = _slots.Values.FirstOrDefault(s => s.GetGlobalRect().HasPoint(at))?.Slot;
        var onBody = slot is not null || Over(_dollZone);
        if (onBody)
        {
            if (d.Kind == "worn") return;   // already on the body
            var target = SlotOf(d.Def);
            if (target is null) { OnNotice?.Invoke(ItemRules.Consumables.ContainsKey(d.Def) ? "Clique duas vezes para usar." : "Isso não se veste."); return; }
            if (slot is not null && slot != target) { OnNotice?.Invoke($"Isso vai em: {(target == "Weapon" ? "Em mãos" : ItemRules.SlotPt(target))}."); return; }
            switch (d.Kind)
            {
                case "bag": OnWear?.Invoke(d.Id, true); break;
                case "ground": OnPickUp?.Invoke(d.Cid, "", true); break;
                case "corpse": OnPickUp?.Invoke(d.Cid, d.Id, true); break;
            }
            return;
        }
        if (_compPanels.FirstOrDefault(kv => Over(kv.Value)) is { Value: not null } comp)
        {
            switch (d.Kind)
            {
                case "bag" or "worn": OnMove?.Invoke(d.Id, comp.Key); break;
                case "ground": OnPickUp?.Invoke(d.Cid, "", false); break;
                case "corpse": OnTake?.Invoke(d.Cid, d.Id); break;
            }
            return;
        }
        if (Over(_bagZone))
        {
            switch (d.Kind)
            {
                case "worn": OnWear?.Invoke(d.Id, false); break;
                case "ground": OnPickUp?.Invoke(d.Cid, "", false); break;
                case "corpse": OnTake?.Invoke(d.Cid, d.Id); break;
            }
            return;
        }
        if (_corpseZone.Visible && Over(_corpseZone) && _containerId is not null)
        {
            if (d.Kind is "bag" or "worn") OnPut?.Invoke(_containerId, d.Id);
            return;
        }
        if (Over(_groundZone) || Over(_leftPanel))
        {
            if (d.Kind is "bag" or "worn") OnDrop?.Invoke(d.Id);
        }
    }

    // ------------------------------------------------------------------ widgets

    /// <summary>A backpack / ground / corpse item: picture, name, quantity and condition.</summary>
    partial class ItemTile : PanelContainer
    {
        public readonly Drag Item;

        /// <summary>Compact tile spanning w × h cells of a compartment.</summary>
        void Cells(Drag item, JsonElement? data, int w, int h)
        {
            CustomMinimumSize = new Vector2(w * Cell + (w - 1) * Gap, h * Cell + (h - 1) * Gap);
            var rarity = data?.GetProperty("rarity").GetString() ?? "Common";
            var tint = data is { } dd ? Condition(dd.GetProperty("durability").GetDouble()).Tint : new Color(0.12f, 0.125f, 0.115f, 0.97f);
            AddThemeStyleboxOverride("panel", Ui.Box(tint, Ui.RarityColor(rarity) with { A = rarity == "Common" ? 0.25f : 0.75f }, 1, 4));
            var icon = new ItemIcon { Definition = item.Def, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
            AddChild(icon);
            if (w >= 2)
            {
                var name = Ui.Label(item.Name, 9, new Color(1, 1, 1, 0.75f));
                name.ClipText = true;
                name.SetAnchorsPreset(LayoutPreset.BottomWide, true);
                name.OffsetTop = -14; name.OffsetLeft = 3; name.OffsetRight = -3;
                icon.AddChild(name);
            }
            if (data is { } x)
            {
                var qty = x.GetProperty("quantity").GetInt32();
                if (qty > 1)
                {
                    var badge = Ui.Label($"{qty}", 10, Ui.Accent, HorizontalAlignment.Right);
                    badge.SetAnchorsPreset(LayoutPreset.TopRight, true);
                    badge.OffsetLeft = -30; badge.OffsetRight = -3;
                    icon.AddChild(badge);
                }
                var dur = x.GetProperty("durability").GetDouble();
                if (dur < 100)
                {
                    var bar = new ColorRect { Color = Condition(dur).Color, MouseFilter = MouseFilterEnum.Ignore };
                    bar.SetAnchorsPreset(LayoutPreset.BottomLeft, true);
                    bar.OffsetTop = -2; bar.OffsetRight = (float)(dur / 100) * CustomMinimumSize.X;
                    icon.AddChild(bar);
                }
            }
        }

        public ItemTile(Drag item, JsonElement? data, int w = 0, int h = 0)
        {
            Item = item;
            MouseFilter = MouseFilterEnum.Ignore;
            if (w > 0)
            {
                Cells(item, data, w, h);
                return;
            }
            CustomMinimumSize = new Vector2(104, 124);
            var rarity = data?.GetProperty("rarity").GetString() ?? "Common";
            AddThemeStyleboxOverride("panel", Ui.Box(SlotBg, Ui.RarityColor(rarity) with { A = rarity == "Common" ? 0.18f : 0.7f }, 1, 6));
            var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            v.AddThemeConstantOverride("separation", 2);
            AddChild(v);
            var icon = new ItemIcon { Definition = item.Def, CustomMinimumSize = new Vector2(0, 74), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            v.AddChild(icon);
            var name = Ui.Label(item.Name, 11, Ui.Text, HorizontalAlignment.Center);
            name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            name.CustomMinimumSize = new Vector2(92, 0);
            name.MaxLinesVisible = 2;
            v.AddChild(name);
            if (data is { } x)
            {
                var qty = x.GetProperty("quantity").GetInt32();
                if (qty > 1)
                {
                    var badge = Ui.Label($"×{qty}", 11, Ui.Accent, HorizontalAlignment.Right);
                    badge.SetAnchorsPreset(LayoutPreset.TopRight, true);
                    icon.AddChild(badge);
                    badge.Position = new Vector2(0, 0);
                }
                var dur = x.GetProperty("durability").GetDouble();
                if (dur < 100)
                {
                    var bar = new ColorRect { Color = dur > 50 ? Ui.Olive : dur > 20 ? Ui.Accent : Ui.Danger, CustomMinimumSize = new Vector2(0, 3), SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
                    bar.Scale = new Vector2((float)(dur / 100), 1);
                    v.AddChild(bar);
                }
            }
        }
    }

    /// <summary>An empty cell (or an empty weapon hanger) in a compartment.</summary>
    partial class EmptyCell : PanelContainer
    {
        public EmptyCell(int w, int h, string hint)
        {
            MouseFilter = MouseFilterEnum.Ignore;
            CustomMinimumSize = new Vector2(w * Cell + (w - 1) * Gap, h * Cell + (h - 1) * Gap);
            AddThemeStyleboxOverride("panel", Ui.Box(new Color(0.05f, 0.052f, 0.048f, 0.9f), new Color(1, 1, 1, 0.06f), 1, 4));
            if (hint != "") AddChild(Ui.Label(hint, 10, new Color(1, 1, 1, 0.28f), HorizontalAlignment.Center));
        }
    }

    /// <summary>A body slot next to the character: empty outline or the worn item.</summary>
    partial class SlotBox : PanelContainer
    {
        public readonly string Slot;
        public Drag? Item { get; private set; }
        readonly ItemIcon _icon;
        readonly Label _name;
        readonly string _label;
        bool _lit;

        public SlotBox(string slot, string label)
        {
            Slot = slot;
            _label = label;
            MouseFilter = MouseFilterEnum.Ignore;
            CustomMinimumSize = new Vector2(96, 104);
            var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            v.AddThemeConstantOverride("separation", 2);
            AddChild(v);
            v.AddChild(Ui.Label(label.ToUpperInvariant(), 10, Ui.Muted, HorizontalAlignment.Center));
            _icon = new ItemIcon { CustomMinimumSize = new Vector2(0, 58), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            v.AddChild(_icon);
            _name = Ui.Label("", 10, Ui.Text, HorizontalAlignment.Center);
            _name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _name.CustomMinimumSize = new Vector2(86, 0);
            _name.MaxLinesVisible = 2;
            v.AddChild(_name);
            Style();
        }

        /// <summary>The faint outline shown in an empty slot (what goes there), like the silhouettes in DayZ.</summary>
        static string Placeholder(string slot) => slot switch
        {
            "Weapon" => ItemRules.Weapons.Keys.FirstOrDefault(k => k.StartsWith("rifle_")) ?? "",
            _ => new[] { "cloth_cap", "cloth_flannel", "mil_vest_l3", "cloth_gloves", "mil_backpack", "cloth_cargo", "cloth_boots" }
                .FirstOrDefault(d => ItemRules.Clothing.TryGetValue(d, out var c) && c.Slot == slot)
                ?? ItemRules.Clothing.FirstOrDefault(kv => kv.Value.Slot == slot).Key ?? "",
        };

        public void Set(Drag? item)
        {
            Item = item;
            _icon.Definition = item?.Def ?? Placeholder(Slot);
            _icon.Modulate = item is null ? new Color(0.55f, 0.6f, 0.55f, 0.16f) : Colors.White;
            _name.Text = item?.Name ?? "vazio";
            _name.Modulate = item is null ? new Color(1, 1, 1, 0.35f) : Colors.White;
            Style();
        }

        public void Highlight(bool on)
        {
            if (on == _lit) return;
            _lit = on;
            Style();
        }

        void Style() => AddThemeStyleboxOverride("panel", Ui.Box(_lit ? new Color(0.16f, 0.14f, 0.08f, 0.96f) : SlotBg,
            _lit ? Ui.Accent : Item is null ? new Color(1, 1, 1, 0.08f) : new Color(1, 1, 1, 0.2f), _lit ? 2 : 1, 5));
    }
}
