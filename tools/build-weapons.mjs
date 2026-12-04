// Prepares the CC0 weapon packs for the game.
//   node tools/build-weapons.mjs            (downloads the packs once, then copies models + textures)
//
// Sources (all CC0 1.0, public domain):
//   - "Free CC0 Guns & Explosives Pack" and "Free CC0 Melee Weapons Pack" by 3dmodelscc0 (itch.io), PBR textures
// The packs are downloaded and unpacked under local/asset-cache (never committed). Each weapon goes to
// game/assets/ext/weapons/<key>/ as model.fbx + albedo/normal/roughness/metallic.png, with Godot .import files that
// limit the textures to 1024 px (512 for roughness/metallic) and flip DirectX normal maps to Godot's convention.
import { execFileSync } from "node:child_process";
import { existsSync } from "node:fs";
import { copyFile, mkdir, readdir, writeFile, stat } from "node:fs/promises";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const cache = join(root, "local", "asset-cache");
const out = join(root, "game", "assets", "ext", "weapons");

const packs = [
  { page: "https://3dmodelscc0.itch.io/free-cc0-guns-explosives-pack", dir: "guns3d", file: "guns.rar", inner: "Guns&Explosives" },
  { page: "https://3dmodelscc0.itch.io/free-cc0-melee-weapons-pack", dir: "melee3d", file: "melee.rar", inner: "MeleeWeaponsPack#1" },
];

// folder in the pack -> key used by the game
const weapons = {
  "AK-47": "ak47", "M4A1": "m4a1", "Luger": "luger", "Pistol_MK": "makarov", "GreaseGun": "greasegun", "Suomi_KP": "suomi",
  "Shotgun": "shotgun", "Sniper": "sniper", "Flare_Gun": "flaregun", "FragGrenade": "frag", "C4": "c4",
  "Combat_Knife": "combat_knife", "Crowbar": "crowbar", "Dagger": "dagger", "FireAxe": "fireaxe", "Hammer": "hammer",
  "Katana": "katana", "KitchenKnife": "kitchen_knife", "Kunai": "kunai", "Machete": "machete", "MedievalMace": "mace",
  "MedievalWarhammer": "warhammer", "NailBat": "nailbat", "PoliceBaton": "baton", "Rusty_pipe": "pipe",
  "Sledgehammer": "sledgehammer", "Spade": "spade", "Spear": "spear", "TireIron": "tireiron", "Tomahawk": "tomahawk",
  "Tomahawk_Modern": "tomahawk_modern", "TwoHandedAxe": "twohanded_axe",
};

async function itchUrl(page) {
  const cookies = (r) => (r.headers.getSetCookie?.() ?? []).map((c) => c.split(";")[0]);
  const csrfOf = (h) => h.match(/name="csrf_token" value="([^"]+)"/)?.[1] ?? h.match(/csrf_token":"([^"]+)"/)?.[1];
  const r1 = await fetch(page);
  let jar = cookies(r1);
  const csrf = csrfOf(await r1.text());
  const form = (token) => ({ "content-type": "application/x-www-form-urlencoded", "x-requested-with": "XMLHttpRequest", cookie: jar.join("; ") });
  const r2 = await fetch(page + "/download_url", { method: "POST", headers: form(), body: "csrf_token=" + encodeURIComponent(csrf) });
  jar = [...jar, ...cookies(r2)];
  const dl = (await r2.json()).url;
  const r3 = await fetch(dl, { headers: { cookie: jar.join("; ") } });
  jar = [...jar, ...cookies(r3)];
  const h3 = await r3.text();
  const id = h3.match(/data-upload_id="(\d+)"/)?.[1];
  const r4 = await fetch(`${page}/file/${id}?source=game_download&after_download_lightbox=1&as_props=1`, {
    method: "POST", headers: { ...form(), referer: dl }, body: "csrf_token=" + encodeURIComponent(csrfOf(h3) ?? csrf),
  });
  return JSON.parse((await r4.text()).replace(/[\u0000-\u001f]/g, " ")).url;
}

async function fetchPack(p) {
  const dir = join(cache, p.dir);
  const archive = join(dir, p.file);
  await mkdir(join(dir, "x"), { recursive: true });
  if (!existsSync(archive)) {
    console.log(`downloading ${p.page}`);
    const r = await fetch(await itchUrl(p.page));
    if (!r.ok) throw new Error(`${p.page}: ${r.status}`);
    await writeFile(archive, Buffer.from(await r.arrayBuffer()));
  }
  if (!existsSync(join(dir, "x", p.inner))) {
    // Windows' bsdtar reads rar; elsewhere use bsdtar/unrar from the PATH.
    const tar = process.platform === "win32" ? "C:\\Windows\\System32\\tar.exe" : "bsdtar";
    execFileSync(tar, ["-xf", archive], { cwd: join(dir, "x"), stdio: "inherit" });
  }
  return join(dir, "x", p.inner);
}

const texImport = (src, { limit, normal, invertY, srgb }) => `[remap]

importer="texture"
type="CompressedTexture2D"

[deps]

source_file="${src}"

[params]

compress/mode=2
compress/high_quality=false
compress/lossy_quality=0.7
compress/normal_map=${normal ? 1 : 2}
compress/channel_pack=${srgb ? 0 : 1}
mipmaps/generate=true
mipmaps/limit=-1
roughness/mode=0
process/fix_alpha_border=true
process/premult_alpha=false
process/normal_map_invert_y=${invertY}
process/hdr_as_srgb=false
process/size_limit=${limit}
detect_3d/compress_to=1
`;

const sceneImport = (src) => `[remap]

importer="scene"
importer_version=1
type="PackedScene"

[deps]

source_file="${src}"

[params]

nodes/root_type=""
nodes/apply_root_scale=true
nodes/root_scale=1.0
meshes/ensure_tangents=true
meshes/generate_lods=true
meshes/create_shadow_meshes=true
meshes/light_baking=0
animation/import=false
materials/extract=0
fbx/importer=0
fbx/allow_geometry_helper_nodes=false
fbx/embedded_image_handling=0
`;

let copied = 0;
for (const p of packs) {
  const src = await fetchPack(p);
  for (const folder of await readdir(src)) {
    const key = weapons[folder];
    if (!key) continue;
    const files = await readdir(join(src, folder));
    const dest = join(out, key);
    await mkdir(dest, { recursive: true });
    const res = `res://assets/ext/weapons/${key}/`;
    const pick = (re) => files.find((f) => re.test(f));
    const plan = [
      [pick(/\.fbx$/i), "model.fbx", null],
      [pick(/_Base_Colou?r?\.png$/i), "albedo.png", { limit: 1024, srgb: true }],
      [pick(/_Normal(_DirectX)?\.png$/i), "normal.png", { limit: 1024, normal: true }],
      [pick(/_Roughness\.png$/i), "roughness.png", { limit: 512 }],
      [pick(/_Metallic\.png$/i), "metallic.png", { limit: 512 }],
      [pick(/_Emissive\.png$/i), "emission.png", { limit: 512, srgb: true }],
    ];
    for (const [file, name, tex] of plan) {
      if (!file) continue;
      const target = join(dest, name);
      const s = await stat(join(src, folder, file));
      if (!existsSync(target) || (await stat(target)).size !== s.size) { await copyFile(join(src, folder, file), target); copied++; }
      const importer = tex ? texImport(res + name, { ...tex, invertY: tex.normal && /DirectX/i.test(file) }) : sceneImport(res + name);
      if (!existsSync(target + ".import")) await writeFile(target + ".import", importer);
    }
  }
}
await writeFile(join(out, "LICENSE.txt"),
  "Weapon models and textures: \"Free CC0 Guns & Explosives Pack\" and \"Free CC0 Melee Weapons Pack\" by 3dmodelscc0\n" +
  "(https://3dmodelscc0.itch.io), released as CC0 1.0 (public domain). Rebuilt by tools/build-weapons.mjs.\n");
console.log(`weapons ready in ${out} (${copied} files copied)`);
