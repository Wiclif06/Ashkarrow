using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Ashkarrow.Core;
using Godot;

namespace Ashkarrow.Net;

/// <summary>Server side of the compartment inventory (<see cref="Cargo"/>): who carries what where, and room checks.</summary>
public partial class ServerGame
{
    static IEnumerable<(string Slot, Guid Id, string Def, string Name)> WornOf(ServerPlayer p, Guid? without = null) =>
        p.Worn.Where(w => w.Value != without).Select(w => (w.Key, w.Value, p.Items.FirstOrDefault(i => i.Id == w.Value)))
            .Where(x => x.Item3 is not null).Select(x => (x.Key, x.Value, x.Item3!.DefinitionId, x.Item3.Name));

    static IEnumerable<Cargo.Thing> CarriedOf(ServerPlayer p, Guid? alsoCarry = null) =>
        p.Items.Where(i => (!p.Worn.ContainsValue(i.Id) || i.Id == alsoCarry) && (i.Id != p.Equipped || i.Id == alsoCarry))
            .Select(i => new Cargo.Thing(i.Id, i.DefinitionId, i.Category));

    /// <summary>Current layout; remembers where each item ended up so it stays there.</summary>
    Cargo.Result LayoutOf(ServerPlayer p)
    {
        var r = Cargo.Layout(WornOf(p), CarriedOf(p), p.Place);
        p.Place = r.Place;
        return r;
    }

    string CategoryOf(string def) => _itemDefsCache?.FirstOrDefault(d => d.Id == def)?.Category ?? "";

    /// <summary>Is there a place for one more item of this kind? Ammo of a kind already carried just joins its stack;
    /// clothing for an empty body slot goes straight onto the body.</summary>
    bool HasRoom(ServerPlayer p, string def, string category = "")
    {
        if (category == "") category = CategoryOf(def);
        if (def.StartsWith("ammo_") && p.Items.Any(i => i.DefinitionId == def)) return true;
        if (ItemRules.Clothing.TryGetValue(def, out var cl) && !p.Worn.ContainsKey(cl.Slot)) return true;
        var probe = new Cargo.Thing(Guid.NewGuid(), def, category);
        var r = Cargo.Layout(WornOf(p), CarriedOf(p).Append(probe), p.Place);
        return !r.Overflow.Contains(probe.Id) && r.Overflow.Count <= LayoutOf(p).Overflow.Count;
    }

    /// <summary>Would taking off this worn piece (it goes into another compartment, its contents too) still fit?</summary>
    bool CanTakeOff(ServerPlayer p, Guid wornId)
    {
        var before = LayoutOf(p).Overflow.Count;
        var r = Cargo.Layout(WornOf(p, wornId), CarriedOf(p, wornId), p.Place);
        return r.Overflow.Count <= before;
    }

    /// <summary>Can the weapon in the hands be put away (shoulder / holster / belt or a compartment)?</summary>
    bool CanStow(ServerPlayer p, Guid weaponId)
    {
        var before = LayoutOf(p).Overflow.Count;
        var r = Cargo.Layout(WornOf(p), CarriedOf(p, weaponId), p.Place);
        return !r.Overflow.Contains(weaponId) && r.Overflow.Count <= before;
    }

    /// <summary>Inventory screen: move an item into another compartment (or onto a weapon hanger).</summary>
    public void OnMoveToCompartment(int peer, string itemText, string compartment)
    {
        if (!_players.TryGetValue(peer, out var p) || !p.Alive || !Guid.TryParse(itemText, out var id)) return;
        if (p.Items.FirstOrDefault(i => i.Id == id) is not { } item) return;
        if (p.Worn.ContainsValue(id) || p.Equipped == id)
        {
            OnSetWorn(peer, itemText, false);
            if (p.Worn.ContainsValue(id) || p.Equipped == id) return;
        }
        var prefer = new Dictionary<Guid, string>(p.Place) { [id] = compartment };
        // The moved item claims its place first; the others keep theirs if they still fit.
        var carried = CarriedOf(p).OrderBy(t => t.Id == id ? 0 : 1);
        var r = Cargo.Layout(WornOf(p), carried, prefer);
        if (!r.Place.TryGetValue(id, out var got) || got != compartment)
        {
            Notice(p, Cargo.HangsOn(item.DefinitionId) is null && compartment is Cargo.Shoulder or Cargo.Holster or Cargo.Belt
                ? "Isso não vai pendurado aí." : $"Não cabe aí ({Cargo.Size(item.DefinitionId, item.Category)} slots).");
            SendInventory(p);
            return;
        }
        p.Place = r.Place;
        SendInventory(p);
    }

    /// <summary>After clothing came off the body or left the inventory: whatever no longer fits anywhere falls to the ground.</summary>
    async Task SpillOverflow(ServerPlayer p, IReadOnlySet<Guid>? had = null)
    {
        var r = LayoutOf(p);
        var spill = r.Overflow.Where(id => had is null || !had.Contains(id)).ToList();
        foreach (var id in spill)
        {
            if (p.Items.FirstOrDefault(i => i.Id == id) is not { } item) continue;
            var forward = new Vector3(-Mathf.Sin(p.Yaw), 0, -Mathf.Cos(p.Yaw));
            var pos = _world.Ground(p.Pos.X + forward.X * 0.8f, p.Pos.Z + forward.Z * 0.8f);
            if (pos.Y < p.Pos.Y - 1.5f || pos.Y > p.Pos.Y + 1.5f) pos = p.Pos;
            try
            {
                var d = await _api.Drop(BackendClient.NewOp(), id, new Vec3(pos.X, pos.Y, pos.Z), p.CharacterId);
                _loot[d.ContainerId] = (pos, item.DefinitionId, item.Name, 0);
                _piles[d.ContainerId] = d.ExpiresAt;
                _net.Rpc(GameNet.MethodName.GroundAdded, d.ContainerId.ToString(), pos, item.DefinitionId, item.Name);
                Notice(p, $"Sem espaço: {item.Name} caiu no chão.");
            }
            catch (BackendException e) { GD.PushWarning("[server] spill: " + e.Message); }
        }
        if (spill.Count > 0) { await RefreshInventory(p); SendInventory(p); }
    }

    /// <summary>After taking something into the inventory: whatever new has no place goes back where it came from.</summary>
    async Task ReturnOverflow(ServerPlayer p, IReadOnlySet<Guid> before, Guid back)
    {
        var extra = LayoutOf(p).Overflow.Where(id => !before.Contains(id)).ToList();
        foreach (var id in extra)
        {
            var name = p.Items.FirstOrDefault(i => i.Id == id)?.Name ?? "item";
            try { await _api.Move(BackendClient.NewOp(), id, back, p.CharacterId); Notice(p, $"Sem espaço para {name}: ficou onde estava."); }
            catch (BackendException e) { GD.PushWarning("[server] return overflow: " + e.Message); }
        }
        if (extra.Count > 0) await RefreshInventory(p);
    }

    object CargoJson(ServerPlayer p)
    {
        var r = LayoutOf(p);
        return new
        {
            compartments = r.Compartments.Select(c => new { id = c.Id, name = c.Name, def = c.Def, cells = c.Cells, used = r.Used[c.Id], weapon = c.Weapon }),
            place = r.Place.ToDictionary(k => k.Key.ToString(), k => k.Value),
            sizes = p.Items.ToDictionary(i => i.Id.ToString(), i => Cargo.Size(i.DefinitionId, i.Category)),
            overflow = r.Overflow,
            cells = r.Cells,
            usedCells = r.UsedCells,
        };
    }

    // ------------------------------------------------------------------ test hooks

    public string DebugCargo(int peer)
    {
        if (!_players.TryGetValue(peer, out var p)) return "no player";
        var r = LayoutOf(p);
        string Name(string comp) => r.Compartments.FirstOrDefault(c => c.Id == comp)?.Name ?? comp;
        var parts = r.Compartments.Select(c => $"{c.Name} {r.Used[c.Id]}/{c.Cells}[{string.Join(",", r.Place.Where(kv => kv.Value == c.Id).Select(kv => p.Items.FirstOrDefault(i => i.Id == kv.Key)?.DefinitionId))}]");
        return $"{r.UsedCells}/{r.Cells} slots · " + string.Join(" · ", parts) + (r.Overflow.Count > 0 ? $" · SEM LUGAR {r.Overflow.Count}" : "");
    }

    /// <summary>Compartment the first carried item of that kind sits in ("worn", "hands" or "" when absent).</summary>
    public string DebugPlaceOf(int peer, string def)
    {
        if (!_players.TryGetValue(peer, out var p) || p.Items.FirstOrDefault(i => i.DefinitionId == def) is not { } it) return "";
        if (p.Worn.ContainsValue(it.Id)) return "worn";
        if (p.Equipped == it.Id) return "hands";
        return LayoutOf(p).Place.GetValueOrDefault(it.Id, "overflow");
    }

    public string DebugIdOf(int peer, string def) =>
        _players.TryGetValue(peer, out var p) ? p.Items.FirstOrDefault(i => i.DefinitionId == def)?.Id.ToString() ?? "" : "";

    public bool DebugHasRoom(int peer, string def) => _players.TryGetValue(peer, out var p) && HasRoom(p, def);

    public void DebugMove(int peer, string def, string compartment) => OnMoveToCompartment(peer, DebugIdOf(peer, def), compartment);
    public void DebugWear(int peer, string def, bool on) => OnSetWorn(peer, DebugIdOf(peer, def), on);
}
