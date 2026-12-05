// Downloads the CC0 assets used by the game from Poly Haven (https://polyhaven.com, license CC0).
// Every file is verified against the MD5 published by the Poly Haven API. Re-running skips files already present.
//   node tools/fetch-assets.mjs
import { createHash } from "node:crypto";
import { mkdir, readFile, writeFile, stat } from "node:fs/promises";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const gameAssets = join(root, "game", "assets", "ph");
const rawCache = join(root, "local", "asset-cache", "raw"); // heavy scans, processed by Blender, never imported

const models = [
  // vegetation
  "grass_medium_01", "grass_medium_02", "fern_02", "shrub_02", "shrub_04", "nettle_plant",
  // rocks & forest debris
  "boulder_01", "rock_moss_set_01", "rock_moss_set_02", "dead_tree_trunk", "tree_stump_01",
  // town props
  "street_lamp_01", "trashbag", "modular_electricity_poles",
  // loot containers
  "wooden_military_crate", "old_military_crate", "wooden_crate_01", "wooden_crate_02", "ammo_box", "medical_box", "metal_tool_chest",
  // set dressing
  "concrete_road_barrier", "concrete_road_barrier_02", "covered_car", "old_tyre", "wooden_barrels_01", "Barrel_01", "metal_jerrycan",
  "propane_tank", "cardboard_box_01", "metal_trash_can", "fire_hydrant", "portable_generator", "flood_lights", "modular_chainlink_fence",
  "rollershutter_door", "rollershutter_window_01",
  // first-person weapons
  "service_pistol", "fish_knife", "bolt_action_rifle_7_62", "machete", "hatchet",
  // city buildings
  "modular_urban_apartments_facade", "modular_factory_facade", "rollershutter_window_02",
  // furniture (house interiors)
  "Sofa_01", "sofa_02", "ArmChair_01", "Rockingchair_01", "CoffeeTable_01", "WoodenTable_02", "dining_table", "WoodenChair_01",
  "dining_chair_02", "plastic_monobloc_chair_01", "old_bed_frame", "vintage_day_bed", "Shelf_01", "wooden_bookshelf_worn",
  "drawer_cabinet", "painted_wooden_cabinet", "vintage_cabinet_01", "modern_wooden_cabinet", "ClassicNightstand_01", "side_table_01",
  "steel_frame_shelves_01", "metal_office_desk", "potted_plant_01", "hanging_picture_frame_01",
];
const rawModels = ["fir_tree_01", "fir_sapling", "island_tree_02"];   // reduced to game LODs by tools/build-trees.mjs
const textures = [
  "aerial_grass_rock", "forrest_ground_01", "brown_mud_leaves_01", "rocky_terrain_02",
  "asphalt_02", "brushed_concrete", "brick_4", "plastered_wall", "rusty_metal_02", "wood_planks_dirt", "bark_brown_02",
  // houses
  "clay_roof_tiles", "grey_roof_tiles", "red_slate_roof_tiles_01", "beige_wall_001", "blue_plaster_weathered",
  "brick_wall_001", "brown_planks_05", "broken_wall", "concrete_tile_facade",
  // realistic ground: beach sand, grass, forest floor, rock
  "coast_sand_01", "leafy_grass", "forest_leaves_02", "aerial_rocks_02",
];
const hdris = ["overcast_soil_puresky", "kloofendal_48d_partly_cloudy_puresky", "belfast_sunset_puresky"];

async function api(id) {
  const r = await fetch(`https://api.polyhaven.com/files/${id}`);
  if (!r.ok) throw new Error(`${id}: API ${r.status}`);
  return r.json();
}

async function exists(path, size) {
  try { return (await stat(path)).size === size; } catch { return false; }
}

async function download(file, dest) {
  if (await exists(dest, file.size)) return 0;
  const r = await fetch(file.url);
  if (!r.ok) throw new Error(`${file.url}: ${r.status}`);
  const buf = Buffer.from(await r.arrayBuffer());
  const md5 = createHash("md5").update(buf).digest("hex");
  if (file.md5 && md5 !== file.md5) throw new Error(`${file.url}: checksum mismatch`);
  await mkdir(dirname(dest), { recursive: true });
  await writeFile(dest, buf);
  return buf.length;
}

async function gltf(id, res, baseDir) {
  const files = (await api(id)).gltf?.[res];
  if (!files) throw new Error(`${id}: no glTF ${res}`);
  const main = files.gltf;
  const dir = join(baseDir, id);
  let bytes = await download(main, join(dir, `${id}.gltf`));
  for (const [rel, f] of Object.entries(main.include ?? {})) bytes += await download(f, join(dir, rel));
  return bytes;
}

async function texture(id) {
  const f = await api(id);
  let bytes = 0;
  for (const [map, suffix] of [["Diffuse", "diff"], ["nor_gl", "nor"], ["Rough", "rough"]]) {
    const file = f[map]?.["2k"]?.jpg;
    if (!file) { console.warn(`  ${id}: missing ${map}`); continue; }
    bytes += await download(file, join(gameAssets, "textures", id, `${id}_${suffix}.jpg`));
  }
  return bytes;
}

let total = 0;
const step = async (label, fn) => {
  const b = await fn();
  total += b;
  console.log(`${label.padEnd(36)} ${(b / 1e6).toFixed(1)} MB`);
};
for (const id of models) await step(`model ${id}`, () => gltf(id, "1k", join(gameAssets, "models")));
for (const id of rawModels) await step(`raw scan ${id}`, () => gltf(id, "1k", rawCache));
for (const id of textures) await step(`texture ${id}`, () => texture(id));
for (const id of hdris) await step(`hdri ${id}`, async () => download((await api(id)).hdri["2k"].hdr, join(gameAssets, "hdri", `${id}_2k.hdr`)));
await writeFile(join(gameAssets, "LICENSE.txt"), "All files in this folder come from Poly Haven (https://polyhaven.com) and are licensed CC0 1.0 (public domain).\n");
console.log(`downloaded ${(total / 1e6).toFixed(0)} MB`);
