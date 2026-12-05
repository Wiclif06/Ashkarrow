using System;
using System.Collections.Generic;
using System.Linq;

namespace Ashkarrow.Core;

/// <summary>
/// Inventory by compartments, counted in slots (cells), not weight: every piece of clothing and every bag has its own
/// room (a T-shirt 4, cargo trousers 8, a military backpack 42…), the body has two pockets, and weapons have their own
/// places — a long gun on the shoulder, a pistol in the holster, a blade on the belt. Each item takes a number of cells
/// by its size (a bandage 1, a pistol 2, a rifle 8). The same rules run on the server (which decides) and the client.
/// </summary>
public static class Cargo
{
    public const int PocketCells = 4;
    public const string Shoulder = "shoulder", Holster = "holster", Belt = "belt", Pockets = "pockets";

    /// <summary>Room inside each wearable (cells). Hats, gloves and trainers have none.</summary>
    public static readonly Dictionary<string, int> Room = new()
    {
        ["cloth_tshirt"] = 4, ["cloth_flannel"] = 6, ["cloth_hoodie"] = 6, ["cloth_jacket_leather"] = 8, ["cloth_raincoat"] = 8,
        ["cloth_parka"] = 10, ["cloth_jeans"] = 6, ["cloth_cargo"] = 8, ["cloth_boots"] = 2, ["mil_helmet"] = 2, ["mil_vest_l3"] = 10,
        ["bag_waist"] = 8, ["bag_school"] = 20, ["bag_hiking"] = 32, ["mil_backpack"] = 42, ["bag_expedition"] = 56,
    };

    public static int RoomOf(string def) => Room.GetValueOrDefault(def);

    /// <summary>Items this big (long guns, vests, bags) only go inside a bag, never in clothing pockets.</summary>
    public const int BulkySize = 6;
    public static bool IsBag(string? def) => def is not null && (def.StartsWith("bag_") || def == "mil_backpack");

    /// <summary>Cells an item takes.</summary>
    public static int Size(string def, string category = "") => def switch
    {
        var d when d.StartsWith("sniper_") || d.StartsWith("rifle_") || d.StartsWith("shotgun_") || d.StartsWith("lmg_") => 8,
        var d when d.StartsWith("smg_") => 4,
        var d when d.StartsWith("pistol_") => 2,
        "melee_knife" or "melee_dagger" or "melee_kitchen" or "melee_kunai" => 1,
        "melee_katana" or "melee_bigaxe" or "melee_sledge" or "melee_spear" or "melee_shovel" or "melee_bat" => 6,
        var d when d.StartsWith("melee_") => 3,
        var d when d.StartsWith("ammo_") || d.StartsWith("att_") => 1,
        var d when d.StartsWith("food_") => 1,
        var d when d.StartsWith("drink_") => 2,
        "med_bloodbag" => 2,
        var d when d.StartsWith("med_") => 1,
        "cloth_beanie" or "cloth_cap" or "cloth_gloves" => 1,
        "cloth_tshirt" or "cloth_sneakers" or "cloth_boots" or "bag_waist" => 2,
        "cloth_jeans" or "cloth_cargo" or "cloth_flannel" or "cloth_hoodie" => 3,
        "cloth_jacket_leather" or "cloth_raincoat" or "cloth_parka" or "mil_helmet" => 4,
        "mil_vest_l3" or "bag_school" => 6,
        var d when d.StartsWith("bag_") || d == "mil_backpack" => 8,
        _ => category switch
        {
            "Tool" => 2, "BuildingMaterial" => 3, "VehiclePart" => 4, "Explosive" => 2, "MilitaryGear" => 3, "Clothing" => 3,
            "Resource" => 2, "Rare" or "Key" => 1, _ => 1,
        },
    };

    /// <summary>How an item of that many cells is drawn: width × height in cells.</summary>
    public static (int W, int H) Shape(int size) => size switch
    {
        1 => (1, 1), 2 => (2, 1), 3 => (3, 1), 4 => (2, 2), 6 => (3, 2), 8 => (4, 2), _ => (Math.Min(size, 4), (size + 3) / 4),
    };

    /// <summary>The weapon place an item can hang on (shoulder, holster, belt), if any.</summary>
    public static string? HangsOn(string def) =>
        !ItemRules.Weapons.ContainsKey(def) ? null : def.StartsWith("pistol_") ? Holster : def.StartsWith("melee_") ? Belt : Shoulder;

    static readonly string[] SlotOrder = ["Head", "Torso", "Vest", "Legs", "Feet", "Hands", "Back"];

    public record Compartment(string Id, string Name, string? Def, int Cells, bool Weapon);
    public record Thing(Guid Id, string Def, string Category);

    public sealed class Result
    {
        public List<Compartment> Compartments = [];
        public Dictionary<Guid, string> Place = new();
        public Dictionary<string, int> Used = new();
        public List<Guid> Overflow = [];
        public int Cells => Compartments.Where(c => !c.Weapon).Sum(c => c.Cells);
        public int UsedCells => Compartments.Where(c => !c.Weapon).Sum(c => Used[c.Id]);
    }

    /// <summary>
    /// Where everything carried goes. <paramref name="worn"/> are the worn pieces (slot, item id, definition, name) — each
    /// adds its room; <paramref name="carried"/> are the items in the inventory that are neither worn nor in the hands.
    /// Items keep the compartment they were put in when it still fits (<paramref name="prefer"/>); the rest go to the
    /// first place with room (weapons to their hanger first, big things first). What fits nowhere is overflow.
    /// </summary>
    public static Result Layout(IEnumerable<(string Slot, Guid Id, string Def, string Name)> worn, IEnumerable<Thing> carried,
        IReadOnlyDictionary<Guid, string>? prefer = null)
    {
        var r = new Result();
        r.Compartments.Add(new(Shoulder, "Ombro", null, 1, true));
        r.Compartments.Add(new(Holster, "Coldre", null, 1, true));
        r.Compartments.Add(new(Belt, "Cinto", null, 1, true));
        r.Compartments.Add(new(Pockets, "Bolsos", null, PocketCells, false));
        foreach (var w in worn.Where(w => RoomOf(w.Def) > 0).OrderBy(w => Array.IndexOf(SlotOrder, w.Slot)))
            r.Compartments.Add(new(w.Id.ToString(), w.Name, w.Def, RoomOf(w.Def), false));
        foreach (var c in r.Compartments) r.Used[c.Id] = 0;
        var byId = r.Compartments.ToDictionary(c => c.Id);
        bool Fits(Compartment c, Thing t) => c.Weapon ? r.Used[c.Id] == 0 && HangsOn(t.Def) == c.Id
            : r.Used[c.Id] + Size(t.Def, t.Category) <= c.Cells && (Size(t.Def, t.Category) < BulkySize || IsBag(c.Def));
        void Put(Compartment c, Thing t)
        {
            r.Place[t.Id] = c.Id;
            r.Used[c.Id] += c.Weapon ? 1 : Size(t.Def, t.Category);
        }
        var list = carried.ToList();
        var rest = new List<Thing>();
        foreach (var t in list)
        {
            if (prefer is not null && prefer.TryGetValue(t.Id, out var want) && byId.TryGetValue(want, out var c) && Fits(c, t)) Put(c, t);
            else rest.Add(t);
        }
        foreach (var t in rest.OrderByDescending(t => HangsOn(t.Def) is null ? 0 : 1).ThenByDescending(t => Size(t.Def, t.Category)))
        {
            var spot = r.Compartments.FirstOrDefault(c => c.Weapon && Fits(c, t)) ?? r.Compartments.FirstOrDefault(c => !c.Weapon && Fits(c, t));
            if (spot is null) r.Overflow.Add(t.Id);
            else Put(spot, t);
        }
        return r;
    }
}
