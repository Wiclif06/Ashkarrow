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

    GridContainer _bag = null!, _ground = null!, _corpse = null!;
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

    public record Drag(string Kind, string Id, string Def, string Name, string Cid = "");   // Kind: bag, worn, ground, corpse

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

        // ---- left: ground + open corpse
        var left = Panel(root, 380);
        var leftCol = Col(left);
        leftCol.AddChild(Header("NO CHÃO", "arraste para a mochila ou para o corpo"));
        _groundZone = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        leftCol.AddChild(_groundZone);
        _groundEmpty = Ui.Label("Nada por perto.\nItens no chão aparecem aqui quando você está ao lado deles.", 12, Ui.Muted);
        _groundEmpty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _groundZone.AddChild(_groundEmpty);
        _ground = Grid((Container)_groundZone, 3);
        _corpseZone = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _corpseZone.AddThemeConstantOverride("separation", 6);
        leftCol.AddChild(_corpseZone);
        _corpseTitle = Ui.Label("", 14, Ui.Text);
        _corpseZone.AddChild(new HSeparator());
        _corpseZone.AddChild(_corpseTitle);
        _corpse = Grid((Container)_corpseZone, 3, 240);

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
        rightCol.AddChild(Header("MOCHILA", ""));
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
        _bag = new GridContainer { Columns = 5, SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        _bag.AddThemeConstantOverride("h_separation", 8);
        _bag.AddThemeConstantOverride("v_separation", 8);
        _bagZone.AddChild(_bag);
        _details = new PanelContainer { CustomMinimumSize = new Vector2(0, 132), MouseFilter = MouseFilterEnum.Stop };
        _details.AddThemeStyleboxOverride("panel", Ui.Box(new Color(0.08f, 0.085f, 0.078f, 0.95f), Edge, 1, 12));
        _detailsBody = new VBoxContainer();
        _detailsBody.AddThemeConstantOverride("separation", 6);
        _details.AddChild(_detailsBody);
        rightCol.AddChild(_details);

        var help = Ui.Label("Arraste: corpo = vestir/segurar · mochila = tirar/pegar · chão = largar     Clique duplo: usar     Tab ou Esc: fechar", 12, new Color(1, 1, 1, 0.5f), HorizontalAlignment.Center);
        help.SetAnchorsPreset(LayoutPreset.BottomWide, true);
        help.OffsetTop = -46; help.OffsetBottom = -22;
        AddChild(help);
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
            _bag.AddChild(new ItemTile(Info(it, "bag"), it));
        }
        if (_bag.GetChildCount() == 0)
            _bag.AddChild(Ui.Label("Mochila vazia.", 12, Ui.Muted));
        var weight = inv.GetProperty("weight").GetDouble();
        var max = inv.GetProperty("maxWeight").GetDouble();
        _weightBar.MaxValue = max;
        _weightBar.Value = weight;
        _weightLabel.Text = $"{weight:0.0} / {max:0} kg";
        _stats.Text = $"Agasalho +{warmth:0.0} °C     Proteção {Math.Min(armor, 0.5) * 100:0}%";
        _doll?.SetHeld(_equipped is { } e && _items.TryGetValue(e, out var held) ? held.GetProperty("definitionId").GetString()! : "");
        _doll?.SetOutfit(OutfitOf(_worn, _items));
        RenderCorpse();
        ShowDetails(_selected is { } sel && (sel.Kind is "bag" or "worn") && !_items.ContainsKey(sel.Id) ? null : _selected);
    }

    void RenderCorpse()
    {
        _corpse.QueueFreeChildren();
        _corpseZone.Visible = _container is not null;
        if (_container is not { } c) return;
        _corpseTitle.Text = c.GetProperty("title").GetString()!.ToUpperInvariant();
        var items = c.GetProperty("items");
        if (items.GetArrayLength() == 0) _corpse.AddChild(Ui.Label("Vazio.", 12, Ui.Muted));
        foreach (var it in items.EnumerateArray())
            _corpse.AddChild(new ItemTile(Info(it, "corpse", _containerId!), it));
    }

    void RenderGround()
    {
        var near = Nearby?.Invoke() ?? [];
        var key = string.Join("|", near.Select(n => n.Cid + n.Def));
        if (key == _groundKey) return;
        _groundKey = key;
        _ground.QueueFreeChildren();
        _groundEmpty.Visible = near.Count == 0;
        foreach (var (cid, def, name) in near)
            _ground.AddChild(new ItemTile(new Drag("ground", "", def, name, cid), null));
    }

    static Drag Info(JsonElement it, string kind, string cid = "") =>
        new(kind, it.GetProperty("id").GetString()!, it.GetProperty("definitionId").GetString()!, it.GetProperty("name").GetString()!, cid);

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
            if (dur < 100) lines.Add($"Condição {dur:0}%");
        }
        else lines.Add(d.Kind == "ground" ? "No chão, ao seu lado." : "No corpo.");
        if (ItemRules.Clothing.TryGetValue(d.Def, out var cd))
            lines.Add($"Veste: {ItemRules.SlotPt(cd.Slot)} · agasalho +{cd.Warmth:0.00} °C" + (cd.Armor > 0 ? $" · proteção {cd.Armor * 100:0}%" : "") + (cd.RainProof ? " · impermeável" : ""));
        if (ItemRules.Weapons.TryGetValue(d.Def, out var w))
            lines.Add(w.Mode == FireMode.Melee ? $"Arma branca · dano {w.Damage:0}" : $"Dano {w.Damage:0} · pente {w.Magazine} · alcance {w.Range:0} m");
        if (ItemRules.Consumables.TryGetValue(d.Def, out var fx))
            lines.Add(string.Join(" · ", new[] { fx.Hunger > 0 ? $"fome +{fx.Hunger:0}" : "", fx.Thirst > 0 ? $"sede +{fx.Thirst:0}" : "", fx.Health > 0 ? $"vida +{fx.Health:0}" : "",
                fx.StopBleeding ? "para sangramento" : "", fx.FixFractures ? "imobiliza fratura" : "", fx.Infection < 0 ? "trata infecção" : "" }.Where(s => s != "")));
        foreach (var l in lines) text.AddChild(Ui.Label(l, 12, Ui.Muted));

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 8);
        _detailsBody.AddChild(buttons);
        foreach (var (label, act) in Actions(d)) buttons.AddChild(Ui.Button(label, act, 96));
    }

    IEnumerable<(string, Action)> Actions(Drag d)
    {
        switch (d.Kind)
        {
            case "bag":
                if (ItemRules.Clothing.ContainsKey(d.Def)) yield return ("Vestir", () => OnWear?.Invoke(d.Id, true));
                else if (ItemRules.Weapons.ContainsKey(d.Def)) yield return ("Segurar", () => OnWear?.Invoke(d.Id, true));
                else if (ItemRules.Consumables.ContainsKey(d.Def)) yield return ("Usar", () => OnUse?.Invoke(d.Id));
                if (_containerId is not null) yield return ("Guardar no corpo", () => OnPut?.Invoke(_containerId, d.Id));
                yield return ("Largar", () => OnDrop?.Invoke(d.Id));
                break;
            case "worn":
                yield return (ItemRules.Weapons.ContainsKey(d.Def) ? "Guardar" : "Tirar", () => OnWear?.Invoke(d.Id, false));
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
        if (!Visible) return;
        _groundTimer -= delta;
        if (_groundTimer <= 0) { _groundTimer = 0.4; RenderGround(); }
        if (_dollPivot is not null && _drag is null) _dollPivot.RotateY((float)delta * 0.25f * Mathf.Sin((float)Time.GetTicksMsec() / 2500f));
        if (_ghost is not null) _ghost.GlobalPosition = GetGlobalMousePosition() - _ghost.Size / 2;
        foreach (var s in _slots.Values) s.Highlight(_drag is not null && Fits(_drag, s.Slot));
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
        foreach (var grid in new[] { _bag, _ground, _corpse })
            foreach (var c in grid.GetChildren())
                if (c is ItemTile t && t.IsVisibleInTree() && t.GetGlobalRect().HasPoint(p)) return t.Item;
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
            case "bag" when ItemRules.Consumables.ContainsKey(d.Def): OnUse?.Invoke(d.Id); break;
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
        if (Over(_groundZone) || Over(_groundZone.GetParent<Control>()))
        {
            if (d.Kind is "bag" or "worn") OnDrop?.Invoke(d.Id);
        }
    }

    // ------------------------------------------------------------------ widgets

    /// <summary>A backpack / ground / corpse item: picture, name, quantity and condition.</summary>
    partial class ItemTile : PanelContainer
    {
        public readonly Drag Item;

        public ItemTile(Drag item, JsonElement? data)
        {
            Item = item;
            MouseFilter = MouseFilterEnum.Ignore;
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

        public void Set(Drag? item)
        {
            Item = item;
            _icon.Definition = item?.Def ?? "";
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
