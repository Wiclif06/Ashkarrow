namespace Ashkarrow.Api.Domain;

/// <summary>Default content. Everything here is written to the database on first start and is
/// editable afterwards by administrators (no hard-coded balance values at runtime).</summary>
public static class SeedData
{
    static ItemDefinition I(string id, string name, ItemCategory c, Rarity r, double w, int stack = 1, bool dur = false) =>
        new() { Id = id, Name = name, Category = c, Rarity = r, Weight = w, MaxStack = stack, HasDurability = dur };

    /// <summary>English names shipped by earlier versions; items still carrying them are renamed on startup.</summary>
    public static readonly IReadOnlyDictionary<string, string> LegacyItemNames = new Dictionary<string, string>
    {
        ["pistol_vk9"] = "VK-9 Pistol",
        ["pistol_marrow45"] = "Marrow .45",
        ["smg_rook"] = "Rook SMG",
        ["rifle_ranger"] = "AR-M Ranger",
        ["rifle_kestrel"] = "Kestrel Battle Rifle",
        ["shotgun_brakk"] = "Brakk 12 Shotgun",
        ["sniper_harrow"] = "Harrow .308 Marksman",
        ["sniper_longwatch"] = "Longwatch .50",
        ["melee_knife"] = "Combat Knife",
        ["melee_machete"] = "Machete",
        ["melee_axe"] = "Fire Axe",
        ["ammo_9mm"] = "9mm Rounds",
        ["ammo_45"] = ".45 Rounds",
        ["ammo_556"] = "5.56 Rounds",
        ["ammo_308"] = ".308 Rounds",
        ["ammo_12g"] = "12 Gauge Shells",
        ["ammo_50"] = ".50 Rounds",
        ["food_beans"] = "Canned Beans",
        ["food_mre"] = "Military Ration",
        ["food_raw_meat"] = "Raw Meat",
        ["food_cooked_meat"] = "Cooked Meat",
        ["food_fish"] = "Fresh Fish",
        ["drink_water"] = "Water Bottle",
        ["med_bandage"] = "Bandage",
        ["med_splint"] = "Splint",
        ["med_antibiotics"] = "Antibiotics",
        ["med_bloodbag"] = "Blood Bag",
        ["med_morphine"] = "Morphine Autoinjector",
        ["mat_wood"] = "Wood Planks",
        ["mat_metal"] = "Metal Sheets",
        ["mat_concrete"] = "Concrete Mix",
        ["mat_steel"] = "Reinforced Steel",
        ["mat_nails"] = "Nails",
        ["exp_grenade"] = "M-7 Frag Grenade",
        ["exp_c4"] = "C4 Charge",
        ["veh_tire"] = "Tire",
        ["veh_battery"] = "Car Battery",
        ["veh_sparkplug"] = "Spark Plug",
        ["veh_fuelcan"] = "Fuel Canister (20L)",
        ["cloth_tshirt"] = "T-Shirt",
        ["cloth_flannel"] = "Flannel Shirt",
        ["cloth_hoodie"] = "Hoodie",
        ["cloth_jacket_leather"] = "Leather Jacket",
        ["cloth_raincoat"] = "Raincoat",
        ["cloth_parka"] = "Winter Parka",
        ["cloth_jeans"] = "Jeans",
        ["cloth_cargo"] = "Cargo Pants",
        ["cloth_beanie"] = "Beanie",
        ["cloth_cap"] = "Baseball Cap",
        ["cloth_sneakers"] = "Sneakers",
        ["cloth_boots"] = "Hiking Boots",
        ["cloth_gloves"] = "Work Gloves",
        ["mil_vest_l3"] = "Plate Carrier (L3)",
        ["mil_helmet"] = "Combat Helmet",
        ["mil_backpack"] = "Assault Backpack",
        ["tool_hammer"] = "Hammer",
        ["tool_wrench"] = "Wrench",
        ["tool_fishingrod"] = "Fishing Rod",
        ["tool_lockpick"] = "Lockpick",
        ["rare_nvg"] = "Night Vision Goggles",
        ["rare_bunker_card"] = "Bunker Access Card",
        ["key_vehicle"] = "Vehicle Key",
    };

    public static IEnumerable<ItemDefinition> Items() =>
    [
        // Weapons (fictional models)
        I("pistol_vk9", "Pistola VK-9", ItemCategory.Weapon, Rarity.Common, 0.9, dur: true),
        I("pistol_marrow45", "Pistola Marrow .45", ItemCategory.Weapon, Rarity.Uncommon, 1.1, dur: true),
        I("smg_rook", "Submetralhadora Rook", ItemCategory.Weapon, Rarity.Uncommon, 2.6, dur: true),
        I("rifle_ranger", "Fuzil AR-M Ranger", ItemCategory.Weapon, Rarity.Rare, 3.4, dur: true),
        I("rifle_kestrel", "Fuzil de batalha Kestrel", ItemCategory.Weapon, Rarity.Epic, 4.1, dur: true),
        I("shotgun_brakk", "Espingarda Brakk 12", ItemCategory.Weapon, Rarity.Uncommon, 3.2, dur: true),
        I("sniper_harrow", "Rifle de precisão Harrow .308", ItemCategory.Weapon, Rarity.Epic, 5.0, dur: true),
        I("sniper_longwatch", "Rifle Longwatch .50", ItemCategory.Weapon, Rarity.Legendary, 11.0, dur: true),
        I("melee_knife", "Faca de combate", ItemCategory.Weapon, Rarity.Common, 0.3, dur: true),
        I("melee_machete", "Facão", ItemCategory.Weapon, Rarity.Common, 0.8, dur: true),
        I("melee_axe", "Machado de bombeiro", ItemCategory.Weapon, Rarity.Common, 1.6, dur: true),
        // Ammo
        I("ammo_9mm", "Munição 9mm", ItemCategory.Ammo, Rarity.Common, 0.01, 60),
        I("ammo_45", "Munição .45", ItemCategory.Ammo, Rarity.Common, 0.015, 50),
        I("ammo_556", "Munição 5.56", ItemCategory.Ammo, Rarity.Uncommon, 0.012, 60),
        I("ammo_308", "Munição .308", ItemCategory.Ammo, Rarity.Rare, 0.025, 40),
        I("ammo_12g", "Cartuchos calibre 12", ItemCategory.Ammo, Rarity.Common, 0.04, 30),
        I("ammo_50", "Munição .50", ItemCategory.Ammo, Rarity.Legendary, 0.11, 10),
        // Food & water
        I("food_beans", "Feijão enlatado", ItemCategory.Food, Rarity.Common, 0.4, 5),
        I("food_mre", "Ração militar", ItemCategory.Food, Rarity.Uncommon, 0.5, 3),
        I("food_raw_meat", "Carne crua", ItemCategory.Food, Rarity.Common, 0.3, 10),
        I("food_cooked_meat", "Carne assada", ItemCategory.Food, Rarity.Common, 0.3, 10),
        I("food_fish", "Peixe fresco", ItemCategory.Food, Rarity.Common, 0.4, 5),
        I("drink_water", "Garrafa de água", ItemCategory.Food, Rarity.Common, 0.6, 3),
        // Medical
        I("med_bandage", "Atadura", ItemCategory.Medical, Rarity.Common, 0.05, 10),
        I("med_splint", "Tala", ItemCategory.Medical, Rarity.Uncommon, 0.3, 3),
        I("med_antibiotics", "Antibióticos", ItemCategory.Medical, Rarity.Rare, 0.05, 5),
        I("med_bloodbag", "Bolsa de sangue", ItemCategory.Medical, Rarity.Rare, 0.5, 2),
        I("med_morphine", "Morfina autoinjetável", ItemCategory.Medical, Rarity.Epic, 0.05, 3),
        // Building
        I("mat_wood", "Tábuas de madeira", ItemCategory.BuildingMaterial, Rarity.Common, 0.5, 100),
        I("mat_metal", "Chapas de metal", ItemCategory.BuildingMaterial, Rarity.Uncommon, 1.0, 50),
        I("mat_concrete", "Mistura de concreto", ItemCategory.BuildingMaterial, Rarity.Rare, 2.0, 50),
        I("mat_steel", "Aço reforçado", ItemCategory.BuildingMaterial, Rarity.Epic, 2.5, 25),
        I("mat_nails", "Pregos", ItemCategory.BuildingMaterial, Rarity.Common, 0.01, 200),
        // Explosives (virtual)
        I("exp_grenade", "Granada de fragmentação M-7", ItemCategory.Explosive, Rarity.Rare, 0.4, 3),
        I("exp_c4", "Carga de C4", ItemCategory.Explosive, Rarity.Epic, 1.0, 5),
        // Vehicle parts
        I("veh_tire", "Pneu", ItemCategory.VehiclePart, Rarity.Uncommon, 9.0),
        I("veh_battery", "Bateria de carro", ItemCategory.VehiclePart, Rarity.Uncommon, 12.0),
        I("veh_sparkplug", "Vela de ignição", ItemCategory.VehiclePart, Rarity.Common, 0.1, 5),
        I("veh_fuelcan", "Galão de combustível (20 L)", ItemCategory.VehiclePart, Rarity.Uncommon, 16.0),
        // Clothing & military gear
        I("cloth_tshirt", "Camiseta", ItemCategory.Clothing, Rarity.Common, 0.2, dur: true),
        I("cloth_flannel", "Camisa de flanela", ItemCategory.Clothing, Rarity.Common, 0.4, dur: true),
        I("cloth_hoodie", "Moletom com capuz", ItemCategory.Clothing, Rarity.Common, 0.6, dur: true),
        I("cloth_jacket_leather", "Jaqueta de couro", ItemCategory.Clothing, Rarity.Uncommon, 1.2, dur: true),
        I("cloth_raincoat", "Capa de chuva", ItemCategory.Clothing, Rarity.Uncommon, 0.8, dur: true),
        I("cloth_parka", "Parka de inverno", ItemCategory.Clothing, Rarity.Rare, 1.6, dur: true),
        I("cloth_jeans", "Calça jeans", ItemCategory.Clothing, Rarity.Common, 0.7, dur: true),
        I("cloth_cargo", "Calça cargo", ItemCategory.Clothing, Rarity.Uncommon, 0.7, dur: true),
        I("cloth_beanie", "Gorro", ItemCategory.Clothing, Rarity.Common, 0.1, dur: true),
        I("cloth_cap", "Boné", ItemCategory.Clothing, Rarity.Common, 0.1, dur: true),
        I("cloth_sneakers", "Tênis", ItemCategory.Clothing, Rarity.Common, 0.6, dur: true),
        I("cloth_boots", "Botas de trilha", ItemCategory.Clothing, Rarity.Uncommon, 1.1, dur: true),
        I("cloth_gloves", "Luvas de trabalho", ItemCategory.Clothing, Rarity.Common, 0.1, dur: true),
        I("mil_vest_l3", "Colete balístico (N3)", ItemCategory.MilitaryGear, Rarity.Epic, 6.5, dur: true),
        I("mil_helmet", "Capacete de combate", ItemCategory.MilitaryGear, Rarity.Rare, 1.4, dur: true),
        I("mil_backpack", "Mochila tática", ItemCategory.MilitaryGear, Rarity.Rare, 1.8, dur: true),
        // Tools
        I("tool_hammer", "Martelo", ItemCategory.Tool, Rarity.Common, 0.7, dur: true),
        I("tool_wrench", "Chave inglesa", ItemCategory.Tool, Rarity.Common, 0.6, dur: true),
        I("tool_fishingrod", "Vara de pescar", ItemCategory.Tool, Rarity.Common, 1.0, dur: true),
        I("tool_lockpick", "Gazua", ItemCategory.Tool, Rarity.Rare, 0.05, 5),
        // Rare
        I("rare_nvg", "Óculos de visão noturna", ItemCategory.Rare, Rarity.Legendary, 0.9, dur: true),
        I("rare_bunker_card", "Cartão de acesso ao bunker", ItemCategory.Rare, Rarity.Legendary, 0.01),
        // Keys
        I("key_vehicle", "Chave de veículo", ItemCategory.Key, Rarity.Common, 0.02),
    ];

    public static IEnumerable<BaseTierConfig> BaseTiers() =>
    [
        new() { Level = 1, Name = "Nível 1", Material = "Madeira", StructureHp = 1_000, C4Required = 1, MaxMembers = 2, UpgradeCost = 0, UpkeepCostPerDay = 50 },
        new() { Level = 2, Name = "Nível 2", Material = "Metal", StructureHp = 2_500, C4Required = 2, MaxMembers = 4, UpgradeCost = 500, UpkeepCostPerDay = 120 },
        new() { Level = 3, Name = "Nível 3", Material = "Concreto", StructureHp = 5_000, C4Required = 4, MaxMembers = 6, UpgradeCost = 1_500, UpkeepCostPerDay = 250 },
        new() { Level = 4, Name = "Nível 4", Material = "Aço reforçado", StructureHp = 10_000, C4Required = 8, MaxMembers = 10, UpgradeCost = 4_000, UpkeepCostPerDay = 500 },
        new() { Level = 5, Name = "Nível 5", Material = "Bunker militar", StructureHp = 20_000, C4Required = 16, MaxMembers = 15, UpgradeCost = 10_000, UpkeepCostPerDay = 1_000 },
    ];

    public static IEnumerable<VehicleTypeConfig> VehicleTypes() =>
    [
        new() { Type = VehicleType.Hatchback, Name = "Hatchback", MaxSpeedKmh = 145, Seats = 4, TrunkCapacityKg = 60, FuelCapacityL = 40, ConsumptionLPer100Km = 7, BodyHp = 800, Price = 4_000 },
        new() { Type = VehicleType.Sedan, Name = "Sedan", MaxSpeedKmh = 170, Seats = 4, TrunkCapacityKg = 90, FuelCapacityL = 55, ConsumptionLPer100Km = 9, BodyHp = 1_000, Price = 6_500 },
        new() { Type = VehicleType.Pickup4x4, Name = "Caminhonete 4x4", MaxSpeedKmh = 150, Seats = 2, TrunkCapacityKg = 250, FuelCapacityL = 80, ConsumptionLPer100Km = 13, BodyHp = 1_500, Price = 9_000 },
        new() { Type = VehicleType.Suv, Name = "SUV", MaxSpeedKmh = 160, Seats = 5, TrunkCapacityKg = 140, FuelCapacityL = 70, ConsumptionLPer100Km = 12, BodyHp = 1_400, Price = 10_000 },
        new() { Type = VehicleType.Motorcycle, Name = "Motocicleta", MaxSpeedKmh = 180, Seats = 2, TrunkCapacityKg = 10, FuelCapacityL = 15, ConsumptionLPer100Km = 4, BodyHp = 350, Price = 3_000 },
        new() { Type = VehicleType.CargoTruck, Name = "Caminhão de transporte", MaxSpeedKmh = 100, Seats = 3, TrunkCapacityKg = 1_200, FuelCapacityL = 200, ConsumptionLPer100Km = 28, BodyHp = 3_000, Price = 18_000 },
        new() { Type = VehicleType.MilitaryJeep, Name = "Jipe militar", MaxSpeedKmh = 130, Seats = 4, TrunkCapacityKg = 120, FuelCapacityL = 75, ConsumptionLPer100Km = 15, BodyHp = 2_200, Price = 15_000 },
        new() { Type = VehicleType.ArmoredCarrier, Name = "Blindado militar", MaxSpeedKmh = 95, Seats = 8, TrunkCapacityKg = 400, FuelCapacityL = 300, ConsumptionLPer100Km = 45, BodyHp = 9_000, Price = 60_000 },
    ];

    public static IEnumerable<TraderPrice> TraderPrices() =>
    [
        new() { ItemDefinitionId = "food_beans", BuyPrice = 15, SellPrice = 5 },
        new() { ItemDefinitionId = "drink_water", BuyPrice = 10, SellPrice = 3 },
        new() { ItemDefinitionId = "med_bandage", BuyPrice = 20, SellPrice = 6 },
        new() { ItemDefinitionId = "med_antibiotics", BuyPrice = 150, SellPrice = 50 },
        new() { ItemDefinitionId = "mat_wood", BuyPrice = 4, SellPrice = 1 },
        new() { ItemDefinitionId = "mat_metal", BuyPrice = 12, SellPrice = 4 },
        new() { ItemDefinitionId = "ammo_9mm", BuyPrice = 2, SellPrice = 1 },
        new() { ItemDefinitionId = "pistol_vk9", BuyPrice = 400, SellPrice = 120 },
        new() { ItemDefinitionId = "tool_hammer", BuyPrice = 60, SellPrice = 20 },
        new() { ItemDefinitionId = "veh_fuelcan", BuyPrice = 120, SellPrice = 40 },
    ];
}
