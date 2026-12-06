using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Ashkarrow.Core;
using Ashkarrow.UI;
using Ashkarrow.World;
using Godot;

namespace Ashkarrow.Net;

/// <summary>
/// Client side of player bases and chests: builds the buildings and chests the server lists, animates base doors
/// and chest lids, shows the prompts ([E] at a base door or in front of a chest, Tab at an open chest) and the
/// keypad where a visitor types the door code.
/// </summary>
public partial class ClientGame
{
    readonly Dictionary<int, (Node3D Root, Door? Door, BasePrefabs.Spec Spec, Vector3 Pos, float Yaw, int Owner, string OwnerName, string Breaches)> _baseNodes = new();
    readonly Dictionary<string, (Chest Node, Vector3 Pos, float Yaw)> _chestNodes = new();
    int _nearBaseDoor = -1;
    string? _nearChest;
    PanelContainer? _keypad;
    LineEdit? _keypadField;
    Label? _keypadTitle;
    int _keypadBase;

    const int BaseDoorIdOffset = 1_000_000;

    public void OnStructures(string json)
    {
        var d = JsonDocument.Parse(json).RootElement;
        var seenBases = new HashSet<int>();
        foreach (var b in d.GetProperty("bases").EnumerateArray())
        {
            var id = b.GetProperty("id").GetInt32();
            seenBases.Add(id);
            var prefab = b.GetProperty("prefab").GetString()!;
            if (!BasePrefabs.All.TryGetValue(prefab, out var spec)) continue;
            var pos = new Vector3(b.GetProperty("x").GetSingle(), b.GetProperty("y").GetSingle(), b.GetProperty("z").GetSingle());
            var yaw = b.GetProperty("yaw").GetSingle();
            var open = b.GetProperty("open").GetBoolean();
            var breachList = b.TryGetProperty("breaches", out var br) ? br.EnumerateArray().Select(x => x.GetString()!).ToList() : new List<string>();
            var breachKey = string.Join(",", breachList.OrderBy(x => x));
            if (_baseNodes.TryGetValue(id, out var have) && have.Breaches != breachKey)
            {
                // A wall section came down (or was repaired): rebuild the shell with its holes.
                have.Root.QueueFree();
                have.Door?.QueueFree();
                _baseNodes.Remove(id);
                have = default;
            }
            if (have.Root is not null)
            {
                if (have.Door is not null && have.Door.IsOpen != open) have.Door.SetOpen(open, instant: true);
                _baseNodes[id] = have with { Owner = b.GetProperty("owner").GetInt32(), OwnerName = b.GetProperty("ownerName").GetString() ?? "" };
                continue;
            }
            var root = BasePrefabs.Build(spec, pos, yaw, breaches: breachList);
            AddChild(root);
            Door? door = null;
            if (!breachList.Contains(BasePrefabs.DoorCellKey(spec)))
            {
            door = Door.Create(new DoorDef(BaseDoorIdOffset + id, BasePrefabs.DoorHinge(spec, pos, yaw), BasePrefabs.DoorW, BasePrefabs.DoorH), visuals: true, collision: true);
            AddChild(door);
            door.Dress(spec.Style, BasePrefabs.DoorW, BasePrefabs.DoorH);
            door.SetOpen(open, instant: true);
            }
            _baseNodes[id] = (root, door, spec, pos, yaw, b.GetProperty("owner").GetInt32(), b.GetProperty("ownerName").GetString() ?? "", breachKey);
        }
        foreach (var gone in _baseNodes.Keys.Where(k => !seenBases.Contains(k)).ToList())
        {
            _baseNodes[gone].Root.QueueFree();
            _baseNodes[gone].Door?.QueueFree();
            _baseNodes.Remove(gone);
        }
        var seenChests = new HashSet<string>();
        foreach (var c in d.GetProperty("chests").EnumerateArray())
        {
            var id = c.GetProperty("id").GetString()!;
            seenChests.Add(id);
            var open = c.GetProperty("open").GetBoolean();
            if (_chestNodes.TryGetValue(id, out var have)) { if (have.Node.IsOpen != open) have.Node.SetOpen(open, instant: true); continue; }
            var pos = new Vector3(c.GetProperty("x").GetSingle(), c.GetProperty("y").GetSingle(), c.GetProperty("z").GetSingle());
            var yaw = c.GetProperty("yaw").GetSingle();
            var node = Chest.Create(id, pos, yaw, c.TryGetProperty("kind", out var kp) ? kp.GetString() : null);
            AddChild(node);
            node.SetOpen(open, instant: true);
            _chestNodes[id] = (node, pos, yaw);
        }
        foreach (var gone in _chestNodes.Keys.Where(k => !seenChests.Contains(k)).ToList())
        {
            _chestNodes[gone].Node.QueueFree();
            _chestNodes.Remove(gone);
        }
    }

    public void OnBaseDoor(int id, bool open)
    {
        if (_baseNodes.TryGetValue(id, out var b)) b.Door?.SetOpen(open);
    }

    public void OnChestState(string id, bool open)
    {
        if (_chestNodes.TryGetValue(id, out var c)) c.Node.SetOpen(open);
        // A chest shut while its items were on screen: close the panel.
        if (!open && _inv.IsOpen && _inv.ContainerId == id) _inv.Close();
    }

    /// <summary>The visitor's keypad: type the code, Enter to try, Esc to give up.</summary>
    public void OnCodePrompt(int baseId, string title)
    {
        if (_keypad is null)
        {
            _keypad = new PanelContainer { Visible = false };
            _keypad.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.Center);
            _keypad.OffsetLeft = -170; _keypad.OffsetRight = 170; _keypad.OffsetTop = -95; _keypad.OffsetBottom = 95;
            var sb = Ui.Box(new Color(0.04f, 0.045f, 0.04f, 0.96f), Ui.Accent, 1, 18);
            sb.CornerRadiusTopLeft = sb.CornerRadiusTopRight = sb.CornerRadiusBottomLeft = sb.CornerRadiusBottomRight = 10;
            _keypad.AddThemeStyleboxOverride("panel", sb);
            var col = new VBoxContainer();
            col.AddThemeConstantOverride("separation", 10);
            _keypad.AddChild(col);
            col.AddChild(Ui.Label("🔒  PORTA TRANCADA", 18, Ui.Accent, HorizontalAlignment.Center));
            _keypadTitle = Ui.Label("", 13, Ui.Muted, HorizontalAlignment.Center);
            col.AddChild(_keypadTitle);
            _keypadField = new LineEdit { Secret = true, PlaceholderText = "senha (4 a 8 números)", MaxLength = 8, Alignment = HorizontalAlignment.Center, CustomMinimumSize = new Vector2(0, 42) };
            _keypadField.AddThemeFontSizeOverride("font_size", 22);
            _keypadField.TextSubmitted += t => SubmitCode(t);
            col.AddChild(_keypadField);
            var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
            row.AddThemeConstantOverride("separation", 10);
            row.AddChild(Ui.Button("Abrir", () => SubmitCode(_keypadField.Text), 130));
            row.AddChild(Ui.Button("Cancelar", CloseKeypad, 130));
            col.AddChild(row);
            _hud.GetParent().AddChild(_keypad);
        }
        _keypadBase = baseId;
        _keypadTitle!.Text = title;
        _keypadField!.Text = "";
        _keypad.Visible = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        _keypadField.GrabFocus();
    }

    void SubmitCode(string code)
    {
        ToServer(GameNet.MethodName.UseStructure, "code", _keypadBase.ToString(), code.Trim());
        CloseKeypad();
    }

    void CloseKeypad()
    {
        if (_keypad is null) return;
        _keypad.Visible = false;
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    bool KeypadOpen => _keypad is { Visible: true };

    /// <summary>Base doors and chests near the player: override the prompt when they are the closest thing.</summary>
    void StructuresNear()
    {
        _nearBaseDoor = -1;
        _nearChest = null;
        if (_me is null || !_alive) return;
        var chestPt = _me.GlobalPosition + Vector3.Up;
        var best = 1.9f;
        foreach (var (id, b) in _baseNodes)
        {
            if (b.Door is null) continue;
            var d = BasePrefabs.DoorCenter(b.Spec, b.Pos, b.Yaw).DistanceTo(chestPt);
            if (d < best) { best = d; _nearBaseDoor = id; }
        }
        foreach (var (id, c) in _chestNodes)
        {
            if (!Chest.InFront(c.Pos, c.Yaw, _me.GlobalPosition, 1.5f + c.Node.Kind.D / 2)) continue;
            var d = c.Pos.DistanceTo(_me.GlobalPosition) - c.Node.Kind.D / 2;
            if (d < best) { best = d; _nearChest = id; _nearBaseDoor = -1; }
        }
        if (_inv.IsOpen) return;
        if (_nearBaseDoor >= 0)
        {
            var b = _baseNodes[_nearBaseDoor];
            var mine = b.OwnerName != "" ? $" — base de {b.OwnerName}" : "";
            _hud.SetPrompt(b.Door!.IsOpen ? "[E] Fechar porta" : $"[E] Abrir porta{mine}");
            _nearDoor = -1;
            _nearContainer = null;
            _nearTrader = false;
        }
        else if (_nearChest is not null)
        {
            var k = _chestNodes[_nearChest].Node.Kind;
            var what = k.Name.ToLowerInvariant();
            _hud.SetPrompt(_chestNodes[_nearChest].Node.IsOpen ? $"[E] Fechar {what}   ·   [Tab] Ver o que tem dentro" : k.Safe ? $"[E] Abrir {what} (trancado: só o dono)" : $"[E] Abrir {what}");
            _nearDoor = -1;
            _nearContainer = null;
            _nearTrader = false;
        }
    }

    /// <summary>E on a base door or a chest. Returns true when handled.</summary>
    bool UseStructureNear()
    {
        if (_nearBaseDoor >= 0) { ToServer(GameNet.MethodName.UseStructure, "door", _nearBaseDoor.ToString(), ""); return true; }
        if (_nearChest is not null) { ToServer(GameNet.MethodName.UseStructure, "chest", _nearChest, ""); return true; }
        return false;
    }

    /// <summary>Tab in front of an open chest opens the inventory with the chest beside it. Returns true when handled.</summary>
    bool OpenChestInventory()
    {
        if (_nearChest is null || !_chestNodes.TryGetValue(_nearChest, out var c) || !c.Node.IsOpen) return false;
        _inv.Open();
        ToServer(GameNet.MethodName.OpenContainer, _nearChest);
        return true;
    }

    // Test hooks.
    public int DebugBaseNodes => _baseNodes.Count;
    public int DebugChestNodes => _chestNodes.Count;
    public int DebugNearBaseDoor => _nearBaseDoor;
    public string? DebugNearChest => _nearChest;
    public bool DebugKeypadOpen => KeypadOpen;
    public void DebugUseStructure() => UseStructureNear();
    public bool DebugOpenChestInventory() => OpenChestInventory();
    public void DebugSubmitCode(string code) => SubmitCode(code);
    public void DebugUseChestId(string id) => ToServer(GameNet.MethodName.UseStructure, "chest", id, "");
    public bool DebugInventoryHasContainer => _inv.IsOpen && _inv.ContainerId is not null;
    public bool DebugClientBaseDoorOpen(int id) => _baseNodes.TryGetValue(id, out var b) && b.Door?.IsOpen == true;
    public (Vector3 Pos, float Yaw)? DebugBaseDoorSpot(int id)
    {
        if (!_baseNodes.TryGetValue(id, out var b)) return null;
        var hinge = BasePrefabs.DoorHinge(b.Spec, b.Pos, b.Yaw);
        var outward = hinge.Basis.Z with { Y = 0 };
        return (BasePrefabs.DoorCenter(b.Spec, b.Pos, b.Yaw) + outward.Normalized() * 1.3f - Vector3.Up, Mathf.Atan2(outward.X, outward.Z));
    }
    public (Vector3 Pos, float Yaw)? DebugChestSpot(string id) => _chestNodes.TryGetValue(id, out var c) ? (c.Pos, c.Yaw) : null;
}
