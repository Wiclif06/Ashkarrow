// Converts Poly Haven photo-scanned conifers (millions of needle cards) into game-ready LODs.
//   - splits each source file into its tree variants (one glTF node each)
//   - needles ("twig" material): keeps a deterministic fraction of the 4-triangle cards and enlarges them
//     around their own centre so the crown stays full
//   - trunk: replaced by a tapered textured cylinder (same bark material)
//   - alpha BLEND → MASK (cutout): correct shadows, no sorting cost
// Output: game/assets/generated/trees/<variant>_lod<N>.gltf (+ .bin, textures copied)
//   node --max-old-space-size=8000 tools/build-trees.mjs
import { copyFile, mkdir, readFile, writeFile } from "node:fs/promises";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const raw = join(root, "local", "asset-cache", "raw");
const out = join(root, "game", "assets", "generated", "trees");

const sources = [
  { id: "fir_tree_01", twig: "twig", trunk: /trunk/, drop: [], lods: [{ keep: 0.11, scale: 2.15, segments: 14, keepBranches: true }, { keep: 0.036, scale: 4.9, segments: 8, keepBranches: false, tilt: 0.75 }, { keep: 0.0032, scale: 12.5, segments: 6, keepBranches: false, tilt: 0.9 }] },
  // Broadleaf shade tree (squares, fields): leaf cards thinned like the needles, small branches thinned by island,
  // the scanned trunk kept and simplified by vertex clustering on the far LODs.
  { id: "island_tree_02", twig: "leaves", trunk: null, branch: "branches", drop: [], lods: [
    { keep: 0.22, scale: 1.45, branchKeep: 0.18, cluster: 0 }, { keep: 0.025, scale: 3.1, branchKeep: 0.06, cluster: 0.05 },
    { keep: 0.006, scale: 5.6, branchKeep: 0, cluster: 0.16 }] },
  { id: "fir_sapling", twig: "twigs", trunk: null, drop: [], lods: [{ keep: 0.08, scale: 1.8, segments: 0, keepBranches: true }, { keep: 0.02, scale: 3.2, segments: 0, keepBranches: true }] },
];

const TYPES = { 5120: Int8Array, 5121: Uint8Array, 5122: Int16Array, 5123: Uint16Array, 5125: Uint32Array, 5126: Float32Array };
const COMPONENTS = { SCALAR: 1, VEC2: 2, VEC3: 3, VEC4: 4 };

function reader(g, bin, accessorIndex) {
  const a = g.accessors[accessorIndex];
  const bv = g.bufferViews[a.bufferView];
  const T = TYPES[a.componentType];
  const comps = COMPONENTS[a.type];
  const stride = (bv.byteStride || comps * T.BYTES_PER_ELEMENT) / T.BYTES_PER_ELEMENT;
  const start = bin.byteOffset + (bv.byteOffset || 0) + (a.byteOffset || 0);
  // Copy into an aligned buffer (source offsets are not always aligned to the element size).
  const bytes = bin.subarray(start - bin.byteOffset, start - bin.byteOffset + (a.count - 1) * stride * T.BYTES_PER_ELEMENT + comps * T.BYTES_PER_ELEMENT);
  const arr = new T(new Uint8Array(bytes).buffer);
  return { count: a.count, comps, get: (i, c) => arr[i * stride + c] };
}

function hash(n) {
  n = Math.imul(n ^ 0x9e3779b9, 0x85ebca6b);
  n ^= n >>> 13; n = Math.imul(n, 0xc2b2ae35); n ^= n >>> 16;
  return (n >>> 0) / 4294967296;
}

/** Builds a primitive from a subset of triangles of a source primitive, optionally transforming positions per island. */
function extract(g, bin, prim, { keepIsland = null, scale = 1, tilt = 0 } = {}) {
  const idx = reader(g, bin, prim.indices);
  const pos = reader(g, bin, prim.attributes.POSITION);
  const nrm = reader(g, bin, prim.attributes.NORMAL);
  const uv = reader(g, bin, prim.attributes.TEXCOORD_0);
  const tri = idx.count / 3;
  let island = null;
  if (keepIsland) {
    // Union-find over vertices to find each needle card.
    const parent = new Int32Array(pos.count);
    for (let i = 0; i < pos.count; i++) parent[i] = i;
    const find = (x) => { while (parent[x] !== x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; };
    for (let t = 0; t < tri; t++) {
      const a = find(idx.get(t * 3, 0)), b = find(idx.get(t * 3 + 1, 0)), c = find(idx.get(t * 3 + 2, 0));
      parent[b] = a; parent[find(c)] = a;
    }
    island = (v) => find(v);
  }
  // Island centres (for enlarging kept cards around themselves).
  const centre = new Map();
  if (island) {
    for (let v = 0; v < pos.count; v++) {
      const r = island(v);
      const c = centre.get(r) || [0, 0, 0, 0];
      c[0] += pos.get(v, 0); c[1] += pos.get(v, 1); c[2] += pos.get(v, 2); c[3]++;
      centre.set(r, c);
    }
  }
  const remap = new Int32Array(pos.count).fill(-1);
  const P = [], N = [], U = [], I = [];
  for (let t = 0; t < tri; t++) {
    const v0 = idx.get(t * 3, 0);
    if (island && !keepIsland(island(v0))) continue;
    for (let k = 0; k < 3; k++) {
      const v = idx.get(t * 3 + k, 0);
      if (remap[v] < 0) {
        remap[v] = P.length / 3;
        let x = pos.get(v, 0), y = pos.get(v, 1), z = pos.get(v, 2);
        let nx = nrm.get(v, 0), ny = nrm.get(v, 1), nz = nrm.get(v, 2);
        if (island && (scale !== 1 || tilt > 0)) {
          const root = island(v);
          const c = centre.get(root);
          const cx = c[0] / c[3], cy = c[1] / c[3], cz = c[2] / c[3];
          x = cx + (x - cx) * scale; y = cy + (y - cy) * scale; z = cz + (z - cz) * scale;
          if (tilt > 0) {
            // Needle cards are nearly horizontal and vanish edge-on from the ground at a distance: tip each card
            // about the horizontal axis across its branch by its own random angle so the crown reads as a volume.
            const rl = Math.hypot(cx, cz) || 1;
            const ax = -cz / rl, az = cx / rl;   // tangent around the trunk (unit, horizontal)
            const ang = (hash(root * 7 + 3) * 2 - 1) * tilt;
            const co = Math.cos(ang), si = Math.sin(ang);
            const rot = (px, py, pz) => {
              // Rodrigues about (ax, 0, az)
              const d = ax * px + az * pz;
              const cxp = 0 * pz - az * py, cyp = az * px - ax * pz, czp = ax * py - 0 * px;
              return [px * co + cxp * si + ax * d * (1 - co), py * co + cyp * si, pz * co + czp * si + az * d * (1 - co)];
            };
            const [rx, ry, rz] = rot(x - cx, y - cy, z - cz);
            x = cx + rx; y = cy + ry; z = cz + rz;
            [nx, ny, nz] = rot(nx, ny, nz);
          }
        }
        P.push(x, y, z);
        N.push(nx, ny, nz);
        U.push(uv.get(v, 0), uv.get(v, 1));
      }
      I.push(remap[v]);
    }
  }
  return { P, N, U, I, material: prim.material };
}

/** Simplifies a mesh by snapping vertices to a grid of the given cell size and dropping collapsed triangles. */
function cluster(p, cell) {
  if (!cell) return p;
  const key = new Map(), P = [], N = [], U = [], I = [], remap = [];
  for (let v = 0; v < p.P.length / 3; v++) {
    const k = Math.round(p.P[v * 3] / cell) + "," + Math.round(p.P[v * 3 + 1] / cell) + "," + Math.round(p.P[v * 3 + 2] / cell);
    let i = key.get(k);
    if (i === undefined) {
      i = P.length / 3; key.set(k, i);
      P.push(p.P[v * 3], p.P[v * 3 + 1], p.P[v * 3 + 2]); N.push(p.N[v * 3], p.N[v * 3 + 1], p.N[v * 3 + 2]); U.push(p.U[v * 2], p.U[v * 2 + 1]);
    }
    remap[v] = i;
  }
  for (let t = 0; t < p.I.length; t += 3) {
    const a = remap[p.I[t]], b = remap[p.I[t + 1]], c = remap[p.I[t + 2]];
    if (a !== b && b !== c && a !== c) I.push(a, b, c);
  }
  return { P, N, U, I, material: p.material };
}

/** Tapered cylinder approximating a scanned trunk, using its height and base radius. */
function cylinder(g, bin, prim, segments) {
  const pos = reader(g, bin, prim.attributes.POSITION);
  let h = 0, r = 0;
  for (let v = 0; v < pos.count; v++) {
    const y = pos.get(v, 1);
    h = Math.max(h, y);
    if (y < 1.2) r = Math.max(r, Math.hypot(pos.get(v, 0), pos.get(v, 2)));
  }
  r *= 0.8;
  const rings = 8, P = [], N = [], U = [], I = [];
  for (let j = 0; j <= rings; j++) {
    const t = j / rings, y = t * h, rr = r * (1 - t * 0.92) + 0.02;
    for (let i = 0; i <= segments; i++) {
      const a = (i / segments) * Math.PI * 2;
      P.push(Math.cos(a) * rr, y, Math.sin(a) * rr);
      N.push(Math.cos(a), 0.1, Math.sin(a));
      // Tileable bark: about one texture repeat per metre around and along the trunk.
      U.push((i / segments) * Math.max(1, Math.round(2 * Math.PI * r)), y);
    }
  }
  const w = segments + 1;
  for (let j = 0; j < rings; j++)
    for (let i = 0; i < segments; i++) {
      const a = j * w + i, b = a + 1, c = a + w, d = c + 1;
      I.push(a, c, b, b, c, d);
    }
  return { P, N, U, I, material: BARK };
}

// Index of the extra tileable-bark material appended to every output file.
const BARK = -1;
const barkTextures = ["bark_brown_02_diff.jpg", "bark_brown_02_nor.jpg", "bark_brown_02_rough.jpg"];

function withBark(src) {
  const images = [...src.images, ...barkTextures.map((f) => ({ uri: `textures/${f}` }))];
  const base = src.images.length;
  const textures = [...src.textures, ...barkTextures.map((_, i) => ({ sampler: 0, source: base + i }))];
  const t = src.textures.length;
  const material = {
    name: "tileable_bark",
    pbrMetallicRoughness: { baseColorTexture: { index: t }, metallicRoughnessTexture: { index: t + 2 }, metallicFactor: 0 },
    normalTexture: { index: t + 1 },
  };
  return { images, textures, materials: [...src.materials, material], barkIndex: src.materials.length };
}

function writeGltf(src, prims, name) {
  const chunks = [];
  let offset = 0;
  const bufferViews = [], accessors = [];
  const add = (typed, target, type, minmax) => {
    const bytes = Buffer.from(typed.buffer);
    const pad = (4 - (bytes.length % 4)) % 4;
    bufferViews.push({ buffer: 0, byteOffset: offset, byteLength: bytes.length, target });
    chunks.push(bytes, Buffer.alloc(pad));
    offset += bytes.length + pad;
    const acc = { bufferView: bufferViews.length - 1, componentType: typed instanceof Uint32Array ? 5125 : 5126, count: typed.length / COMPONENTS[type], type };
    if (minmax) Object.assign(acc, minmax);
    accessors.push(acc);
    return accessors.length - 1;
  };
  const extra = withBark(src);
  const primitives = [];
  for (const p of prims) {
    if (p.material === BARK) p.material = extra.barkIndex;
    if (p.I.length === 0) continue;
    const min = [Infinity, Infinity, Infinity], max = [-Infinity, -Infinity, -Infinity];
    for (let i = 0; i < p.P.length; i += 3) for (let k = 0; k < 3; k++) { min[k] = Math.min(min[k], p.P[i + k]); max[k] = Math.max(max[k], p.P[i + k]); }
    primitives.push({
      attributes: {
        POSITION: add(new Float32Array(p.P), 34962, "VEC3", { min, max }),
        NORMAL: add(new Float32Array(p.N), 34962, "VEC3"),
        TEXCOORD_0: add(new Float32Array(p.U), 34962, "VEC2"),
      },
      indices: add(new Uint32Array(p.I), 34963, "SCALAR"),
      material: p.material,
    });
  }
  // Needles: cutout instead of blending, tinted to a deeper green (the scans read pale and yellowish in game light).
  const materials = extra.materials.map((m) => m.alphaMode === "BLEND"
    ? { ...m, alphaMode: "MASK", alphaCutoff: 0.45, pbrMetallicRoughness: { ...m.pbrMetallicRoughness, baseColorFactor: [0.66, 0.80, 0.58, 1] } }
    : m);
  const gltf = {
    asset: { version: "2.0", generator: "ashkarrow build-trees" },
    scene: 0, scenes: [{ nodes: [0] }], nodes: [{ mesh: 0, name }],
    meshes: [{ name, primitives }],
    materials, textures: extra.textures, images: extra.images, samplers: src.samplers,
    buffers: [{ uri: `${name}.bin`, byteLength: offset }], bufferViews, accessors,
  };
  const tris = primitives.reduce((s, p) => s + accessors[p.indices].count / 3, 0);
  return { gltf, bin: Buffer.concat(chunks), tris };
}

await mkdir(join(out, "textures"), { recursive: true });
for (const f of barkTextures) await copyFile(join(root, "game", "assets", "ph", "textures", "bark_brown_02", f), join(out, "textures", f));
const only = process.argv[2];
for (const s of sources.filter((x) => !only || x.id === only)) {
  const dir = join(raw, s.id);
  const g = JSON.parse(await readFile(join(dir, `${s.id}.gltf`), "utf8"));
  const bin = await readFile(join(dir, g.buffers[0].uri));
  for (const img of g.images) await copyFile(join(dir, img.uri), join(out, img.uri));
  for (const node of g.nodes) {
    const variant = node.name.replace(/_LOD0$/, "");
    for (const [lodIndex, lod] of s.lods.entries()) {
      const prims = [];
      for (const prim of g.meshes[node.mesh].primitives) {
        const mat = g.materials[prim.material].name;
        if (mat.endsWith(s.twig)) prims.push(extract(g, bin, prim, { keepIsland: (r) => hash(r) < lod.keep, scale: lod.scale, tilt: lod.tilt ?? 0 }));
        else if (s.trunk && s.trunk.test(mat)) { if (lod.segments > 0) prims.push(cylinder(g, bin, prim, lod.segments)); }
        else if (s.branch && mat.endsWith(s.branch)) { if (lod.branchKeep > 0) prims.push(extract(g, bin, prim, { keepIsland: (r) => hash(r * 3 + 1) < lod.branchKeep })); }
        else if (s.branch) prims.push(cluster(extract(g, bin, prim), lod.cluster));
        else if (lod.keepBranches) prims.push(extract(g, bin, prim));
      }
      const name = `${variant}_lod${lodIndex}`;
      const { gltf, bin: data, tris } = writeGltf(g, prims, name);
      await writeFile(join(out, `${name}.gltf`), JSON.stringify(gltf));
      await writeFile(join(out, `${name}.bin`), data);
      console.log(`${name.padEnd(24)} ${tris.toLocaleString()} triangles`);
    }
  }
}
