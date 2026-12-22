using System.Collections.Generic;
using System.Linq;

namespace Ashkarrow.Core;

public enum FireMode { Semi, Auto, Melee }

/// <summary>Weapon behaviour. Item ids match the backend catalog.</summary>
public record WeaponDef(string ItemId, string Ammo, float Damage, int Magazine, float SecondsPerShot, FireMode Mode,
    int Pellets, float Spread, float Recoil, float Range, float ReloadSeconds);

/// <summary>What using a consumable does to the character (applied by the server).</summary>
public record ConsumableEffect(float Health = 0, float Hunger = 0, float Thirst = 0, float Energy = 0, float Infection = 0,
    bool StopBleeding = false, bool FixFractures = false, float Stamina = 0, bool CureFever = false);

public record ClothingDef(string Slot, float Warmth, float Armor, bool RainProof = false);

public static class ItemRules
{
    public static readonly Dictionary<string, WeaponDef> Weapons = new()
    {
        // pistols
        ["pistol_vk9"] = new("pistol_vk9", "ammo_9mm", 26, 15, 0.22f, FireMode.Semi, 1, 0.01f, 1.4f, 75, 1.6f),
        ["pistol_marrow45"] = new("pistol_marrow45", "ammo_45", 36, 8, 0.3f, FireMode.Semi, 1, 0.012f, 2.2f, 70, 1.8f),
        ["pistol_makarov"] = new("pistol_makarov", "ammo_9mm", 24, 8, 0.24f, FireMode.Semi, 1, 0.012f, 1.6f, 60, 1.7f),
        ["pistol_luger"] = new("pistol_luger", "ammo_9mm", 27, 8, 0.26f, FireMode.Semi, 1, 0.01f, 1.5f, 65, 1.9f),
        ["pistol_m1911"] = new("pistol_m1911", "ammo_45", 34, 7, 0.28f, FireMode.Semi, 1, 0.011f, 2f, 70, 1.8f),
        // revolvers: six rounds, loaded one by one (slow reload), heavy hit
        ["pistol_magnum"] = new("pistol_magnum", "ammo_357", 48, 6, 0.42f, FireMode.Semi, 1, 0.009f, 3.2f, 80, 3.4f),
        ["pistol_nagant"] = new("pistol_nagant", "ammo_357", 34, 7, 0.45f, FireMode.Semi, 1, 0.013f, 2.2f, 60, 3.8f),
        // submachine guns
        ["smg_rook"] = new("smg_rook", "ammo_45", 24, 30, 0.133f, FireMode.Auto, 1, 0.028f, 1f, 140, 2.4f),
        ["smg_suomi"] = new("smg_suomi", "ammo_9mm", 21, 50, 0.067f, FireMode.Auto, 1, 0.024f, 0.8f, 160, 2.8f),
        // assault rifles, marksman rifle and light machine gun
        ["rifle_ranger"] = new("rifle_ranger", "ammo_556", 34, 30, 0.075f, FireMode.Auto, 1, 0.012f, 1.2f, 500, 2.4f),
        ["rifle_m4dmr"] = new("rifle_m4dmr", "ammo_556", 40, 20, 0.18f, FireMode.Semi, 1, 0.004f, 1.4f, 750, 2.5f),
        ["rifle_kestrel"] = new("rifle_kestrel", "ammo_762", 40, 30, 0.1f, FireMode.Auto, 1, 0.014f, 1.5f, 450, 2.6f),
        ["rifle_akm"] = new("rifle_akm", "ammo_762", 40, 30, 0.1f, FireMode.Auto, 1, 0.013f, 1.4f, 450, 2.5f),
        ["rifle_akwood"] = new("rifle_akwood", "ammo_762", 40, 30, 0.1f, FireMode.Auto, 1, 0.015f, 1.55f, 450, 2.7f),
        ["lmg_rpk"] = new("lmg_rpk", "ammo_762", 40, 40, 0.1f, FireMode.Auto, 1, 0.016f, 1.3f, 600, 4.5f),
        // bolt-action rifles (one round per bolt cycle)
        ["rifle_mosin"] = new("rifle_mosin", "ammo_308", 80, 5, 1.3f, FireMode.Semi, 1, 0.003f, 3.5f, 850, 3.4f),
        ["rifle_mosin_pu"] = new("rifle_mosin_pu", "ammo_308", 80, 5, 1.3f, FireMode.Semi, 1, 0.0015f, 3.5f, 1000, 3.4f),
        ["rifle_enfield"] = new("rifle_enfield", "ammo_308", 78, 10, 1.15f, FireMode.Semi, 1, 0.003f, 3.4f, 850, 3.8f),
        ["rifle_hunting"] = new("rifle_hunting", "ammo_308", 62, 5, 0.35f, FireMode.Semi, 1, 0.004f, 3f, 700, 2.8f),
        // battle rifles, carbines and marksman rifles of the second batch
        ["rifle_fal"] = new("rifle_fal", "ammo_308", 56, 20, 0.092f, FireMode.Auto, 1, 0.011f, 2.3f, 750, 2.8f),
        ["rifle_t17"] = new("rifle_t17", "ammo_308", 54, 20, 0.1f, FireMode.Auto, 1, 0.009f, 1.9f, 750, 2.6f),
        ["rifle_bullpup"] = new("rifle_bullpup", "ammo_556", 34, 30, 0.08f, FireMode.Auto, 1, 0.011f, 1.05f, 500, 2.9f),
        ["rifle_sks"] = new("rifle_sks", "ammo_762", 44, 10, 0.22f, FireMode.Semi, 1, 0.007f, 1.7f, 550, 2.6f),
        ["rifle_garand"] = new("rifle_garand", "ammo_308", 66, 8, 0.27f, FireMode.Semi, 1, 0.004f, 2.7f, 800, 2.3f),
        ["rifle_lever"] = new("rifle_lever", "ammo_357", 58, 10, 0.75f, FireMode.Semi, 1, 0.005f, 2.2f, 300, 4.2f),
        ["rifle_svd"] = new("rifle_svd", "ammo_308", 72, 10, 0.32f, FireMode.Semi, 1, 0.002f, 2.9f, 1100, 2.9f),
        // shotguns (pump action; the double barrel fires both barrels quickly, then breaks open to reload)
        ["shotgun_double"] = new("shotgun_double", "ammo_12g", 15, 2, 0.25f, FireMode.Semi, 8, 0.065f, 4.8f, 45, 2.6f),
        ["shotgun_brakk"] = new("shotgun_brakk", "ammo_12g", 14, 6, 0.85f, FireMode.Semi, 8, 0.06f, 4.5f, 50, 3.2f),
        ["shotgun_tactical"] = new("shotgun_tactical", "ammo_12g", 14, 8, 0.7f, FireMode.Semi, 8, 0.055f, 4.2f, 55, 3.6f),
        // sniper rifles
        ["sniper_harrow"] = new("sniper_harrow", "ammo_308", 88, 5, 1.1f, FireMode.Semi, 1, 0.002f, 5f, 1300, 3f),
        ["sniper_longwatch"] = new("sniper_longwatch", "ammo_50", 160, 5, 1.6f, FireMode.Semi, 1, 0.001f, 8f, 1800, 3.6f),
        ["sniper_chassis"] = new("sniper_chassis", "ammo_308", 94, 10, 1.25f, FireMode.Semi, 1, 0.0012f, 4.4f, 1500, 3.2f),
        // blades
        ["melee_knife"] = new("melee_knife", "", 32, 0, 0.42f, FireMode.Melee, 1, 0f, 0.6f, 2.3f, 0f),
        ["melee_dagger"] = new("melee_dagger", "", 34, 0, 0.44f, FireMode.Melee, 1, 0f, 0.6f, 2.3f, 0f),
        ["melee_kitchen"] = new("melee_kitchen", "", 28, 0, 0.42f, FireMode.Melee, 1, 0f, 0.5f, 2.2f, 0f),
        ["melee_kunai"] = new("melee_kunai", "", 26, 0, 0.38f, FireMode.Melee, 1, 0f, 0.5f, 2.2f, 0f),
        ["melee_machete"] = new("melee_machete", "", 38, 0, 0.55f, FireMode.Melee, 1, 0f, 0.8f, 2.4f, 0f),
        ["melee_katana"] = new("melee_katana", "", 52, 0, 0.6f, FireMode.Melee, 1, 0f, 0.9f, 2.7f, 0f),
        // axes
        ["melee_axe"] = new("melee_axe", "", 48, 0, 0.8f, FireMode.Melee, 1, 0f, 1.2f, 2.6f, 0f),
        ["melee_hatchet"] = new("melee_hatchet", "", 40, 0, 0.62f, FireMode.Melee, 1, 0f, 0.9f, 2.3f, 0f),
        ["melee_tomahawk"] = new("melee_tomahawk", "", 42, 0, 0.62f, FireMode.Melee, 1, 0f, 0.9f, 2.4f, 0f),
        ["melee_tomahawk_tac"] = new("melee_tomahawk_tac", "", 44, 0, 0.6f, FireMode.Melee, 1, 0f, 0.9f, 2.4f, 0f),
        ["melee_bigaxe"] = new("melee_bigaxe", "", 60, 0, 1f, FireMode.Melee, 1, 0f, 1.5f, 2.7f, 0f),
        // hammers, clubs and tools
        ["melee_hammer"] = new("melee_hammer", "", 30, 0, 0.55f, FireMode.Melee, 1, 0f, 0.8f, 2.1f, 0f),
        ["melee_sledge"] = new("melee_sledge", "", 62, 0, 1.1f, FireMode.Melee, 1, 0f, 1.6f, 2.6f, 0f),
        ["melee_warhammer"] = new("melee_warhammer", "", 54, 0, 0.9f, FireMode.Melee, 1, 0f, 1.3f, 2.6f, 0f),
        ["melee_mace"] = new("melee_mace", "", 50, 0, 0.85f, FireMode.Melee, 1, 0f, 1.2f, 2.5f, 0f),
        ["melee_crowbar"] = new("melee_crowbar", "", 36, 0, 0.65f, FireMode.Melee, 1, 0f, 0.9f, 2.5f, 0f),
        ["melee_tireiron"] = new("melee_tireiron", "", 30, 0, 0.55f, FireMode.Melee, 1, 0f, 0.8f, 2.3f, 0f),
        ["melee_pipe"] = new("melee_pipe", "", 32, 0, 0.6f, FireMode.Melee, 1, 0f, 0.9f, 2.5f, 0f),
        ["melee_bat"] = new("melee_bat", "", 40, 0, 0.7f, FireMode.Melee, 1, 0f, 1f, 2.6f, 0f),
        ["melee_baton"] = new("melee_baton", "", 26, 0, 0.45f, FireMode.Melee, 1, 0f, 0.7f, 2.3f, 0f),
        ["melee_shovel"] = new("melee_shovel", "", 38, 0, 0.8f, FireMode.Melee, 1, 0f, 1.1f, 2.7f, 0f),
        ["melee_spear"] = new("melee_spear", "", 46, 0, 0.75f, FireMode.Melee, 1, 0f, 1f, 3, 0f),
    };

    /// <summary>Recorded gunshot per weapon (game/assets/audio/guns, CC0). The index travels in the shot effect.</summary>
    public static readonly string[] GunSounds = ["pistol_9mm", "pistol_45", "smg", "rifle_556", "rifle_762", "shotgun", "sniper", "sniper_heavy",
        "pistol_380", "pistol_38", "smg_ppsh", "shotgun_pump", "rifle_3006", "rifle_sks"];

    public const string Suppressor = "att_suppressor";
    /// <summary>Weapons that take some muzzle suppressor.</summary>
    public static bool TakesSuppressor(string def) => Attachments.Values.Any(a => a.Slot == "muzzle" && Fits(def, a.Id));
    public static bool Suppressed(string? metadata) => metadata?.Contains("suppressor") == true;

    /// <summary>A weapon accessory: the item id, the token it leaves in the weapon's metadata, its slot (one per slot)
    /// and the weapons it fits. Same table as the backend's InventoryService.Attachments.</summary>
    public record AttachmentDef(string Id, string Token, string Slot, string Name, string Hint);

    public static readonly Dictionary<string, AttachmentDef> Attachments = new()
    {
        ["att_suppressor"] = new("att_suppressor", "suppressor", "muzzle", "Silenciador 9mm/.45", "pistolas e submetralhadoras"),
        ["att_suppressor_556"] = new("att_suppressor_556", "suppressor_556", "muzzle", "Silenciador 5,56", "fuzis 5,56 (M4A1, M4 DMR, bullpup)"),
        ["att_suppressor_762"] = new("att_suppressor_762", "suppressor_762", "muzzle", "Silenciador 7,62", "fuzis 7,62 e .308 (AK, FAL, T-17, SKS, SVD, Mosin, Lee-Enfield, rifle de caça, M24)"),
        ["att_reddot"] = new("att_reddot", "reddot", "optic", "Mira red dot", "fuzis, submetralhadoras e escopetas"),
        ["att_holo"] = new("att_holo", "holo", "optic", "Mira holográfica", "fuzis, submetralhadoras e escopetas"),
        ["att_acog"] = new("att_acog", "acog", "optic", "Luneta 4x", "fuzis de assalto"),
        ["att_scope8"] = new("att_scope8", "scope8", "optic", "Luneta 8x", "fuzis de assalto e de ferrolho"),
        ["att_vgrip"] = new("att_vgrip", "vgrip", "grip", "Empunhadura vertical", "fuzis, submetralhadoras e escopeta tática: -25% recuo"),
        ["att_agrip"] = new("att_agrip", "agrip", "grip", "Empunhadura angulada", "fuzis e submetralhadoras: mira mais rápida, -12% recuo"),
        ["att_laser"] = new("att_laser", "laser", "rail", "Mira laser", "pistolas, submetralhadoras, fuzis, escopetas: tiro do quadril mais preciso"),
        ["att_flashlight"] = new("att_flashlight", "light", "rail", "Lanterna tática", "pistolas, submetralhadoras, fuzis, escopetas (L liga/desliga)"),
    };

    static bool Pistol(string w) => w.StartsWith("pistol_");
    static bool Smg(string w) => w.StartsWith("smg_");
    static bool Assault(string w) => w is "rifle_ranger" or "rifle_kestrel" or "rifle_akm" or "rifle_akwood" or "lmg_rpk" or "rifle_m4dmr" or "rifle_fal" or "rifle_t17" or "rifle_bullpup";
    static bool Shotgun(string w) => w.StartsWith("shotgun_");
    static bool Bolt(string w) => w is "rifle_mosin" or "rifle_enfield" or "rifle_mosin_pu" or "sniper_harrow" or "sniper_longwatch" or "sniper_chassis";
    /// <summary>Guns that come with an optic from the factory (no rail free for another).</summary>
    static bool BuiltInOptic(string w) => w is "rifle_m4dmr" or "rifle_mosin_pu" or "rifle_akm" or "shotgun_tactical" or "sniper_harrow" or "sniper_longwatch" or "rifle_svd" or "sniper_chassis";

    /// <summary>Does accessory <paramref name="att"/> fit weapon <paramref name="w"/>?</summary>
    public static bool Fits(string w, string att) => att switch
    {
        "att_suppressor" => Pistol(w) && w is not ("pistol_luger" or "pistol_magnum" or "pistol_nagant") || Smg(w),
        "att_suppressor_556" => Weapons.TryGetValue(w, out var a) && a.Ammo == "ammo_556",
        "att_suppressor_762" => w is "rifle_kestrel" or "rifle_akm" or "rifle_akwood" or "lmg_rpk" or "rifle_mosin" or "rifle_mosin_pu" or "rifle_enfield" or "rifle_hunting" or "sniper_harrow" or "rifle_fal" or "rifle_t17" or "rifle_sks" or "rifle_svd" or "sniper_chassis",
        "att_reddot" or "att_holo" => (Assault(w) || Smg(w) || Shotgun(w) && w != "shotgun_double") && !BuiltInOptic(w),
        "att_acog" => Assault(w) && !BuiltInOptic(w),
        "att_scope8" => (Assault(w) || w is "rifle_mosin" or "rifle_enfield" or "rifle_hunting") && !BuiltInOptic(w),
        "att_vgrip" => Assault(w) || Smg(w) || w == "shotgun_tactical",
        "att_agrip" => Assault(w) || Smg(w),
        "att_laser" or "att_flashlight" => Pistol(w) || Smg(w) || Assault(w) || Shotgun(w),
        _ => false,
    };

    /// <summary>Accessory tokens recorded on a weapon's metadata ("suppressor,acog,vgrip").</summary>
    public static IEnumerable<string> Tokens(string? metadata) =>
        string.IsNullOrEmpty(metadata) ? [] : metadata.Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries)
            .Where(t => Attachments.Values.Any(a => a.Token == t));

    public static AttachmentDef? ByToken(string token) => Attachments.Values.FirstOrDefault(a => a.Token == token);

    /// <summary>Model id of a weapon with its accessories, as sent to every client: "rifle_ranger+sup+acog+vgrip+light".</summary>
    public static string ViewId(string def, string? metadata)
    {
        var parts = new List<string> { def };
        var toks = Tokens(metadata).ToList();
        if (toks.Any(t => t.StartsWith("suppressor"))) parts.Add("sup");
        foreach (var t in new[] { "reddot", "holo", "acog", "scope8", "vgrip", "agrip", "laser", "light" })
            if (toks.Contains(t)) parts.Add(t);
        return string.Join("+", parts);
    }

    /// <summary>Recoil multiplier from the grip on a weapon view id.</summary>
    public static float RecoilFactor(string viewId) => viewId.Contains("+vgrip") ? 0.75f : viewId.Contains("+agrip") ? 0.88f : 1f;
    /// <summary>Hip-fire spread multiplier (a laser tightens it).</summary>
    public static float HipSpreadFactor(string viewId) => viewId.Contains("+laser") ? 0.6f : 1f;

    public static int GunSoundIndex(string weaponId) => weaponId switch
    {
        "pistol_vk9" => 0, "pistol_marrow45" => 1, "pistol_makarov" => 8, "pistol_luger" => 9,
        "smg_rook" => 2, "smg_suomi" => 10,
        "rifle_ranger" or "rifle_m4dmr" => 3, "rifle_kestrel" or "rifle_akm" => 4, "lmg_rpk" => 13,
        "rifle_mosin" or "rifle_mosin_pu" => 7, "shotgun_brakk" => 5, "shotgun_tactical" => 11,
        "sniper_harrow" => 6, "sniper_longwatch" => 12,
        "pistol_m1911" => 1, "pistol_magnum" or "pistol_nagant" => 9, "rifle_akwood" => 4,
        "rifle_enfield" => 7, "rifle_hunting" => 12, "rifle_fal" or "rifle_t17" => 4, "rifle_bullpup" => 3, "rifle_sks" => 13, "rifle_garand" => 12, "rifle_lever" => 9, "rifle_svd" or "sniper_chassis" => 6, "shotgun_double" => 5,
        _ => weaponId.StartsWith("pistol") ? 0 : weaponId.StartsWith("shotgun") ? 5 : weaponId.StartsWith("sniper") ? 6 : 3,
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
        ["med_dipirona"] = new(Health: 2, CureFever: true),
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
        ["bag_waist"] = new("Back", 0f, 0f),
        ["bag_school"] = new("Back", 0f, 0f),
        ["bag_hiking"] = new("Back", 0.05f, 0f),
        ["mil_backpack"] = new("Back", 0.05f, 0f),
        ["bag_expedition"] = new("Back", 0.08f, 0f),
    };

    /// <summary>What a character can carry with nothing on the back (pockets only).</summary>
    public const float BaseCarryKg = 20f;
    public const int BaseCarrySlots = 12;

    /// <summary>Extra room each bag gives, by rarity: pochete (comum) → mochila cargueira (épica).</summary>
    public static readonly Dictionary<string, (float Kg, int Slots)> BagRoom = new()
    {
        ["bag_waist"] = (8, 5),
        ["bag_school"] = (14, 10),
        ["bag_hiking"] = (26, 18),
        ["mil_backpack"] = (36, 26),
        ["bag_expedition"] = (50, 34),
    };

    /// <summary>Carry limit with the given bag on the back (or none).</summary>
    public static (float Kg, int Slots) Capacity(string? backDef) =>
        backDef is not null && BagRoom.TryGetValue(backDef, out var r) ? (BaseCarryKg + r.Kg, BaseCarrySlots + r.Slots) : (BaseCarryKg, BaseCarrySlots);

    public static string SlotPt(string slot) => slot switch
    {
        "Torso" => "Tronco", "Legs" => "Pernas", "Head" => "Cabeça", "Feet" => "Pés", "Hands" => "Mãos", "Vest" => "Colete", "Back" => "Costas", _ => slot,
    };

    public const float HeadshotMultiplier = 2.5f;
    public const float LimbMultiplier = 0.7f;

    /// <summary>Where a bullet landed on a body.</summary>
    public enum HitZone { Head, Body, Limb, Leg }

    /// <summary>
    /// Firearm shots needed to kill an infected from full health with a typical rifle (head, body, arms/legs).
    /// Weaker guns need more, heavier ones fewer (see <see cref="ZombieShare"/>).
    /// </summary>
    public static int ShotsToKill(HitZone zone, bool player) => zone switch
    {
        HitZone.Head => 1,
        HitZone.Body => player ? 3 : 3,
        _ => player ? 6 : 5,
    };

    /// <summary>Damage a bullet's weight keeps at a distance: shot pellets lose it quickly (deadly up close, weak
    /// past ~30 m), other rounds keep it to half their range and lose up to a quarter towards the end.</summary>
    public static float Falloff(WeaponDef w, float distance) => w.Pellets > 1
        ? System.Math.Clamp(1f - (distance - 6f) / 30f, 0.2f, 1f)
        : 1f - 0.25f * System.Math.Clamp((distance - w.Range * 0.5f) / (w.Range * 0.5f), 0f, 1f);

    /// <summary>Rounds that go through a combat helmet (rifle-calibre sniper and bolt-action rounds).</summary>
    public static bool PiercesHelmet(WeaponDef w) => w.Damage >= 80;

    /// <summary>
    /// Damage to a player (100 health) from one trigger pull: <paramref name="pellets"/> of the gun's projectiles hit,
    /// the best zone among them is <paramref name="zone"/>. A head shot kills outright unless a helmet stops it (then
    /// the blow still hurts, and heavy rifle rounds go through anyway). Body hits are softened by the vest and the
    /// clothes (<paramref name="bodyArmor"/>, 0..0.5); arms and legs take 60 %.
    /// Typical shots to kill an unarmoured body: pistol 4, SMG 4-5, assault rifle 3, bolt-action/marksman 2,
    /// .50 sniper 1, shotgun blast 1 point-blank (2-3 at 15 m).
    /// </summary>
    public static float PlayerDamage(WeaponDef w, HitZone zone, int pellets, float distance, bool helmet, double bodyArmor)
    {
        var raw = w.Damage * pellets * Falloff(w, distance);
        return zone switch
        {
            HitZone.Head when !helmet || PiercesHelmet(w) => 1000f,
            HitZone.Head => raw * 1.4f,
            HitZone.Body => raw * (float)(1 - bodyArmor),
            _ => raw * 0.6f,
        };
    }

    /// <summary>Share of an infected's health taken by one trigger pull (head: all of it). A rifle round (34) takes a
    /// third in the body; the rest scale with their damage.</summary>
    public static float ZombieShare(WeaponDef w, HitZone zone, int pellets, float distance) => zone == HitZone.Head
        ? 1f
        : w.Ammo == "ammo_50" ? 1f               // a .50 round kills wherever it lands
        : IsSniper(w) ? (zone == HitZone.Body ? 0.75f : 0.5f)   // .308 sniper: two anywhere (body: one more weakens it badly)
        : w.Damage * pellets * Falloff(w, distance) / 34f / ShotsToKill(zone, false);

    public static bool IsSniper(WeaponDef w) => w.ItemId.StartsWith("sniper");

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
