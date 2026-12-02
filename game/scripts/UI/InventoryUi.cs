using System;
using System.Text.Json;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.UI;

/// <summary>Inventory screen: own items on the left, opened container (crate/corpse) on the right.
/// Click to use/equip, "Guardar" to store, "Pegar" to take. Every action is validated by the server.</summary>
public partial class InventoryUi : Control
{
    public Action<string>? OnUse, OnEquip;
    public Action<string, string>? OnTake, OnPut;

    VBoxContainer _mine = null!, _theirs = null!;
    Label _weight = null!, _containerTitle = null!;
    PanelContainer _containerPanel = null!;
    JsonElement? _inventory;
    string? _containerId;
    string? _equipped;
    readonly System.Collections.Generic.HashSet<string> _worn = new();

    public bool IsOpen => Visible;
    public string? ContainerId => _containerId;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect, true);
        Visible = false;
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.55f) };
        dim.SetAnchorsPreset(LayoutPreset.FullRect, true);
        AddChild(dim);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 18);
        row.SetAnchorsPreset(LayoutPreset.Center, true);
        row.OffsetLeft = -620; row.OffsetRight = 620; row.OffsetTop = -330; row.OffsetBottom = 330;
        AddChild(row);

        var left = Column(row, "INVENTÁRIO", out _mine, out _weight);
        _containerPanel = Column(row, "", out _theirs, out _containerTitle);
        left.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _containerPanel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
    }

    PanelContainer Column(HBoxContainer parent, string title, out VBoxContainer list, out Label sub)
    {
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(600, 660) };
        var v = new VBoxContainer();
        v.AddThemeConstantOverride("separation", 8);
        panel.AddChild(v);
        var header = new HBoxContainer();
        var t = Ui.Label(title, 17, Ui.Text);
        t.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        sub = Ui.Label("", 13, Ui.Muted, HorizontalAlignment.Right);
        header.AddChild(t);
        header.AddChild(sub);
        v.AddChild(header);
        v.AddChild(new HSeparator());
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 4);
        scroll.AddChild(list);
        v.AddChild(scroll);
        parent.AddChild(panel);
        return panel;
    }

    public void Open()
    {
        Visible = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        Render();
    }

    public void Close()
    {
        Visible = false;
        _containerId = null;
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
        _containerTitle.Text = c.GetProperty("title").GetString()!.ToUpperInvariant();
        Clear(_theirs);
        var items = c.GetProperty("items");
        if (items.GetArrayLength() == 0) _theirs.AddChild(Ui.Label("Vazio.", 14, Ui.Muted));
        foreach (var item in items.EnumerateArray())
        {
            var id = item.GetProperty("id").GetString()!;
            _theirs.AddChild(ItemRow(item, false, [("Pegar", () => OnTake?.Invoke(_containerId!, id))]));
        }
        _containerPanel.Visible = true;
        if (!Visible) Open();
    }

    void Render()
    {
        _containerPanel.Visible = _containerId is not null;
        Clear(_mine);
        if (_inventory is not { } inv) return;
        var items = inv.GetProperty("items");
        double warmth = 0, armor = 0;
        foreach (var it in items.EnumerateArray())
            if (_worn.Contains(it.GetProperty("id").GetString()!) && ItemRules.Clothing.TryGetValue(it.GetProperty("definitionId").GetString()!, out var cd))
            { warmth += cd.Warmth; armor += cd.Armor; }
        _weight.Text = $"Agasalho +{warmth:0.0} °C · Proteção {Math.Min(armor, 0.5) * 100:0}%   ·   {inv.GetProperty("weight").GetDouble():0.0} / {inv.GetProperty("maxWeight").GetDouble():0} kg";
        if (items.GetArrayLength() == 0) _mine.AddChild(Ui.Label("Nada. Vasculhe casas e corpos (E).", 14, Ui.Muted));
        foreach (var item in items.EnumerateArray())
        {
            var id = item.GetProperty("id").GetString()!;
            var def = item.GetProperty("definitionId").GetString()!;
            var actions = new System.Collections.Generic.List<(string, Action)>();
            if (ItemRules.Weapons.ContainsKey(def)) actions.Add((_equipped == id ? "Guardar arma" : "Equipar", () => OnEquip?.Invoke(id)));
            else if (ItemRules.Consumables.ContainsKey(def)) actions.Add(("Usar", () => OnUse?.Invoke(id)));
            else if (ItemRules.Clothing.ContainsKey(def)) actions.Add((_worn.Contains(id) ? "Tirar" : "Vestir", () => OnUse?.Invoke(id)));
            if (_containerId is not null) actions.Add(("Guardar", () => OnPut?.Invoke(_containerId, id)));
            _mine.AddChild(ItemRow(item, _equipped == id, actions.ToArray(), _worn.Contains(id)));
        }
    }

    static Control ItemRow(JsonElement item, bool equipped, (string Label, Action Action)[] actions, bool worn = false)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", Ui.Box(new Color(0.09f, 0.095f, 0.085f, 0.95f), equipped || worn ? Ui.Accent : new Color(0.16f, 0.17f, 0.14f), 1, 8));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        panel.AddChild(row);
        var rarity = item.GetProperty("rarity").GetString()!;
        row.AddChild(new ColorRect { Color = Ui.RarityColor(rarity), CustomMinimumSize = new Vector2(3, 34) });
        var text = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var qty = item.GetProperty("quantity").GetInt32();
        var name = item.GetProperty("name").GetString() + (qty > 1 ? $"  ×{qty}" : "") + (equipped ? "  [EM MÃOS]" : "") + (worn ? "  [VESTINDO]" : "");
        text.AddChild(Ui.Label(name, 14, Ui.RarityColor(rarity)));
        var cat = ItemRules.Pt(item.GetProperty("category").GetString()!);
        var weight = item.GetProperty("weight").GetDouble() * qty;
        var dur = item.GetProperty("durability").GetDouble();
        var defId = item.GetProperty("definitionId").GetString()!;
        var wear = ItemRules.Clothing.TryGetValue(defId, out var cdef) ? $" · {ItemRules.SlotPt(cdef.Slot)} +{cdef.Warmth:0.0} °C" + (cdef.Armor > 0 ? $" · prot. {cdef.Armor * 100:0}%" : "") : "";
        var detail = $"{cat} · {ItemRules.RarityPt(rarity)} · {weight:0.0} kg" + wear + (dur < 100 ? $" · condição {dur:0}%" : "");
        text.AddChild(Ui.Label(detail, 11, Ui.Muted));
        row.AddChild(text);
        foreach (var (label, action) in actions) row.AddChild(Ui.Button(label, action, 88));
        return panel;
    }

    static void Clear(Node n)
    {
        foreach (var c in n.GetChildren()) c.QueueFree();
    }
}
