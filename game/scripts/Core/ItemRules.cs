using System.Collections.Generic;

namespace Ashkarrow.Core;

public enum FireMode { Semi, Auto, Melee }

/// <summary>Weapon behaviour. Item ids match the backend catalog.</summary>
public record WeaponDef(string ItemId, string Ammo, float Damage, int Magazine, float SecondsPerShot, FireMode Mode,
    int Pellets, float Spread, float Recoil, float Range, float ReloadSeconds);

/// <summary>What using a consumable does to the character (applied by the server).</summary>
public record ConsumableEffect(float Health = 0, float Hunger = 0, float Thirst = 0, float Energy = 0, float Infection = 0,
    bool StopBleeding = false, bool FixFractures = false, float Stamina = 0);

public record ClothingDef(string Slot, float Warmth, float Armor, bool RainProof = false);

public static class ItemRules
{
    public static readonly Dictionary<string, WeaponDef> Weapons = new()
    {
        ["pistol_vk9"] = new("pistol_vk9", "ammo_9mm", 26, 15, 0.22f, FireMode.Semi, 1, 0.010f, 1.4f, 120, 1.6f),
        ["pistol_marrow45"] = new("pistol_marrow45", "ammo_45", 36, 8, 0.30f, FireMode.Semi, 1, 0.012f, 2.2f, 120, 1.8f),
        ["smg_rook"] = new("smg_rook", "ammo_9mm", 21, 30, 0.075f, FireMode.Auto, 1, 0.025f, 0.9f, 150, 2.1f),
        ["rifle_ranger"] = new("rifle_ranger", "ammo_556", 34, 30, 0.095f, FireMode.Auto, 1, 0.012f, 1.2f, 400, 2.4f),
        ["rifle_kestrel"] = new("rifle_kestrel", "ammo_308", 52, 20, 0.14f, FireMode.Auto, 1, 0.010f, 2.0f, 500, 2.7f),
        ["shotgun_brakk"] = new("shotgun_brakk", "ammo_12g", 14, 6, 0.85f, FireMode.Semi, 8, 0.06f, 4.5f, 45, 3.2f),
        ["sniper_harrow"] = new("sniper_harrow", "ammo_308", 88, 5, 1.1f, FireMode.Semi, 1, 0.002f, 5.0f, 800, 3.0f),
        ["sniper_longwatch"] = new("sniper_longwatch", "ammo_50", 160, 5, 1.6f, FireMode.Semi, 1, 0.001f, 8.0f, 1200, 3.6f),
        ["melee_knife"] = new("melee_knife", "", 32, 0, 0.42f, FireMode.Melee, 1, 0, 0.6f, 2.3f, 0),
        ["melee_machete"] = new("melee_machete", "", 38, 0, 0.55f, FireMode.Melee, 1, 0, 0.8f, 2.4f, 0),
        ["melee_axe"] = new("melee_axe", "", 48, 0, 0.8f, FireMode.Melee, 1, 0, 1.2f, 2.4f, 0),
    };

    /// <summary>Unarmed fallback.</summary>
    public static readonly WeaponDef Fists = new("fists", "", 9, 0, 0.5f, FireMode.Melee, 1, 0, 0.4f, 1.8f, 0);

    public static readonly Dictionary<string, ConsumableEffect> Consumables = new()
    {
        ["food_beans"] = new(Hunger: 30, Thirst: -2),
        ["food_mre"] = new(Hunger: 55, Energy: 10),
        ["food_raw_meat"] = new(Hunger: 15, Infection: 12),
        ["food_cooked_meat"] = new(Hunger: 35),
        ["food_fish"] = new(Hunger: 22, Thirst: 4),
        ["drink_water"] = new(Thirst: 45),
        ["med_bandage"] = new(StopBleeding: true, Health: 3),
        ["med_splint"] = new(FixFractures: true),
        ["med_antibiotics"] = new(Infection: -60),
        ["med_bloodbag"] = new(Health: 40),
        ["med_morphine"] = new(Health: 20, Stamina: 100, Energy: 15),
    };

    /// <summary>Wearable items: one per slot. Warmth raises the body temperature the character settles at (°C);
    /// Armor is the fraction of incoming damage absorbed (summed, capped at 50 %).</summary>
    public static readonly Dictionary<string, ClothingDef> Clothing = new()
    {
        ["cloth_tshirt"] = new("Torso", 0.10f, 0f),
        ["cloth_flannel"] = new("Torso", 0.30f, 0.01f),
        ["cloth_hoodie"] = new("Torso", 0.45f, 0.01f),
        ["cloth_jacket_leather"] = new("Torso", 0.55f, 0.06f),
        ["cloth_raincoat"] = new("Torso", 0.50f, 0.01f, RainProof: true),
        ["cloth_parka"] = new("Torso", 1.00f, 0.03f, RainProof: true),
        ["cloth_jeans"] = new("Legs", 0.25f, 0.02f),
        ["cloth_cargo"] = new("Legs", 0.30f, 0.03f),
        ["cloth_beanie"] = new("Head", 0.25f, 0f),
        ["cloth_cap"] = new("Head", 0.05f, 0f),
        ["cloth_sneakers"] = new("Feet", 0.10f, 0.01f),
        ["cloth_boots"] = new("Feet", 0.25f, 0.03f),
        ["cloth_gloves"] = new("Hands", 0.10f, 0.01f),
        ["mil_helmet"] = new("Head", 0.10f, 0.15f),
        ["mil_vest_l3"] = new("Vest", 0.10f, 0.30f),
        ["mil_backpack"] = new("Back", 0f, 0f),
    };

    public static string SlotPt(string slot) => slot switch
    {
        "Torso" => "Tronco", "Legs" => "Pernas", "Head" => "Cabeça", "Feet" => "Pés", "Hands" => "Mãos", "Vest" => "Colete", "Back" => "Costas", _ => slot,
    };

    public const float HeadshotMultiplier = 2.5f;
    public const float LimbMultiplier = 0.7f;

    /// <summary>Where a bullet landed on a body.</summary>
    public enum HitZone { Head, Body, Limb }

    /// <summary>
    /// Firearm shots needed to kill from full health, whatever the gun: infected die to 1 head shot, 3 body shots or
    /// 5 shots in the arms, legs, hands or feet; players to 1, 10 and 20. A shotgun blast counts as one shot.
    /// </summary>
    public static int ShotsToKill(HitZone zone, bool player) => zone switch
    {
        HitZone.Head => 1,
        HitZone.Body => player ? 10 : 3,
        _ => player ? 20 : 5,
    };

    public static string Pt(string category) => category switch
    {
        "Weapon" => "Arma", "Ammo" => "Munição", "Food" => "Alimento", "Medical" => "Medicamento",
        "BuildingMaterial" => "Material", "Explosive" => "Explosivo", "VehiclePart" => "Peça automotiva",
        "Clothing" => "Roupa", "MilitaryGear" => "Equip. militar", "Tool" => "Ferramenta", "Rare" => "Raro",
        "Key" => "Chave", _ => category,
    };

    public static string RarityPt(string rarity) => rarity switch
    {
        "Common" => "Comum", "Uncommon" => "Incomum", "Rare" => "Raro", "Epic" => "Épico", "Legendary" => "Lendário", _ => rarity,
    };
}
