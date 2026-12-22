# Models the game's own long guns from scratch (game/assets/guns/<key>.glb, committed: nothing third-party in them).
#   blender -b --factory-startup -P tools/build-rifles.py -- game/assets/guns [keys...]      ("tex" = only the textures)
# The materials are only names in the .glb; the textures they share go to game/assets/guns/tex (WeaponModels puts them on).
# Written in millimetres: X forward (muzzle), Z up, Y left; the origin is the top-front of the pistol grip / wrist.
# Edges are bevelled and the bevels wear to bare metal (or pale wood). Textures are painted here with numpy.
import bpy, bmesh, sys, os, math, random
import numpy as np
from mathutils import Vector

ARGS = sys.argv[sys.argv.index("--") + 1:]
OUT, ONLY = os.path.abspath(ARGS[0]), ARGS[1:]
os.makedirs(OUT, exist_ok=True)
N = 512
TILE = 0.22     # metres covered by one texture repeat
MATS, PARTS, CUR = {}, [], ["Body"]

# ---------------------------------------------------------------- textures

def noise(rng, fx, fy):
    """Tileable value noise with fx by fy cells, 0..1."""
    g = rng.random((fy, fx))
    y, x = np.mgrid[0:N, 0:N] / N
    xf, yf = x * fx, y * fy
    xi, yi = xf.astype(int), yf.astype(int)
    u, v = xf - xi, yf - yi
    u, v = u * u * (3 - 2 * u), v * v * (3 - 2 * v)
    a, b = g[yi % fy, xi % fx], g[yi % fy, (xi + 1) % fx]
    c, d = g[(yi + 1) % fy, xi % fx], g[(yi + 1) % fy, (xi + 1) % fx]
    return (a * (1 - u) + b * u) * (1 - v) + (c * (1 - u) + d * u) * v

def fbm(rng, fx, fy, octs=5):
    s, a, t = 0, 1, 0
    for o in range(octs):
        s = s + a * noise(rng, min(N // 2, fx << o), min(N // 2, fy << o)); t += a; a *= .5
    return s / t

def scratches(rng, n):
    m = np.zeros((N, N))
    for _ in range(n):
        x, y, a, l = rng.random() * N, rng.random() * N, rng.normal(0, .5), rng.integers(15, 120)
        s = rng.random() * .8 + .2
        for t in range(l): m[int(y + math.sin(a) * t) % N, int(x + math.cos(a) * t) % N] = s * math.sin(math.pi * t / l)
    return m

def image(name, a):
    im = bpy.data.images.new(name, N, N, alpha=False)
    im.colorspace_settings.name = "Non-Color"      # the values go to the file as they are
    px = np.ones((N, N, 4), np.float32); px[..., :3] = np.clip(a, 0, 1)
    im.pixels.foreach_set(px.ravel())
    os.makedirs(os.path.join(OUT, "tex"), exist_ok=True)
    im.filepath_raw = os.path.join(OUT, "tex", name + ".png"); im.file_format = "PNG"; im.save()

def normal(h, k):
    dx, dy = (np.roll(h, -1, 1) - np.roll(h, 1, 1)) * k, (np.roll(h, -1, 0) - np.roll(h, 1, 0)) * k
    n = np.stack([-dx, -dy, np.ones_like(h)], -1)
    return n / np.linalg.norm(n, axis=-1, keepdims=True) * .5 + .5

def mat(key):
    if key not in MATS: MATS[key] = bpy.data.materials.new(key)
    return MATS[key]

def paint(key):
    kind, col = SPEC[key]
    rng = np.random.default_rng(sum(map(ord, key)))
    col = np.array(col)
    big, fine = fbm(rng, 4, 4), noise(rng, 256, 256)
    scr = scratches(rng, 160 if kind == "metal" else 60)
    if kind == "metal":
        rust = np.clip((fbm(rng, 9, 9, 6) - .63) * 6, 0, 1) * np.clip(noise(rng, 90, 90) * 1.6 - .35, 0, 1)
        a = col * (.75 + .5 * big + .1 * (fine - .5))[..., None]
        a = a + scr[..., None] * .2
        a = a * (1 - rust[..., None] * .75) + np.array([.23, .105, .05]) * rust[..., None] * .75
        rough = .36 + .26 * big + .08 * fine + .35 * rust - .1 * scr
        metal = .92 - .8 * rust
        h = fine * .15 - scr * .5 + rust * .5; k = 1.2
    elif kind == "worn":
        a = col * (.8 + .4 * big)[..., None]
        rough = .34 + .2 * big; metal = np.full((N, N), .95); h = fine * .1; k = .8
    elif kind == "wood":
        warp = fbm(rng, 3, 5) * 5
        y = np.mgrid[0:N, 0:N][0] / N
        rings = .5 + .5 * np.sin((y * 14 + warp) * math.tau)
        grain = noise(rng, 6, 256) * .6 + noise(rng, 12, 128) * .4
        pores = np.clip((noise(rng, 24, 256) - .72) * 5, 0, 1)
        grime = np.clip((fbm(rng, 5, 5) - .5) * 3, 0, 1)
        v = .62 + .3 * rings * .6 + .35 * (grain - .5) - .3 * pores
        a = col * v[..., None] * (1 - .4 * grime[..., None])
        a = a + scr[..., None] * np.array([.18, .12, .07])
        rough = .5 + .2 * grime + .15 * pores - .1 * rings; metal = np.zeros((N, N))
        h = -pores * .8 + grain * .3 - scr * .6; k = 1.6
    else:   # polymer
        dust = np.clip((fbm(rng, 5, 5) - .52) * 3, 0, 1)
        a = col * (.85 + .3 * big)[..., None] + scr[..., None] * .06
        a = a * (1 - .25 * dust[..., None]) + np.array([.25, .21, .16]) * .25 * dust[..., None]
        rough = .66 + .15 * big + .12 * dust; metal = np.zeros((N, N))
        h = noise(rng, 200, 200) * .6 + fine * .4; k = .55
    mr = np.stack([np.ones((N, N)), np.clip(rough, .15, 1), np.clip(metal, 0, 1)], -1)
    srgb = np.where(np.clip(a, 0, 1) <= .0031308, a * 12.92, 1.055 * np.clip(a, 1e-6, 1) ** (1 / 2.4) - .055)
    image(key + "_a", srgb); image(key + "_n", normal(h, k)); image(key + "_m", mr)

# key -> (kind, linear colour). WEAR: what a rubbed edge of that material shows.
SPEC = {
    "blued": ("metal", (.030, .032, .038)), "park": ("metal", (.050, .052, .050)), "grey": ("metal", (.085, .088, .09)),
    "bolt": ("worn", (.36, .35, .33)), "edge": ("worn", (.17, .165, .16)), "brass": ("worn", (.55, .36, .13)),
    "poly": ("poly", (.020, .020, .022)), "olive": ("poly", (.075, .082, .045)), "tan": ("poly", (.235, .165, .095)),
    "tanmetal": ("poly", (.255, .185, .11)), "rubber": ("poly", (.012, .012, .012)), "smoke": ("poly", (.05, .042, .03)),
    "polyedge": ("poly", (.05, .05, .052)), "oliveedge": ("poly", (.13, .135, .085)), "tanedge": ("poly", (.34, .26, .17)),
    "walnut": ("wood", (.205, .088, .036)), "beech": ("wood", (.36, .165, .06)), "red": ("wood", (.30, .095, .03)),
    "woodedge": ("wood", (.46, .28, .14)),
}
WEAR = {"blued": "edge", "park": "edge", "grey": "bolt", "poly": "polyedge", "olive": "oliveedge", "tan": "tanedge", "tanmetal": "tanedge",
        "smoke": "polyedge"}

# ---------------------------------------------------------------- solids

def link(bm, m, bevel=0, seg=2, cuts=(), shape=None, smooth=35):
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new("p"); bm.to_mesh(me); bm.free()
    o = bpy.data.objects.new("p", me); bpy.context.scene.collection.objects.link(o)
    me.materials.append(mat(m)); me.materials.append(mat(WEAR.get(m, m)))
    tmp = []
    for c in cuts:
        md = o.modifiers.new("c", "BOOLEAN"); md.operation = "DIFFERENCE"; md.solver = "EXACT"; md.object = c; tmp.append(c)
    if bevel:
        md = o.modifiers.new("b", "BEVEL"); md.width = bevel; md.segments = seg; md.limit_method = "ANGLE"; md.angle_limit = math.radians(34)
        md.use_clamp_overlap = True
        if m in WEAR and bevel <= 3.5: md.material = 1
    dg = bpy.context.evaluated_depsgraph_get(); dg.update()
    done = bpy.data.meshes.new_from_object(o.evaluated_get(dg))
    for x in tmp + [o]: bpy.data.objects.remove(x, do_unlink=True)
    if shape:
        for v in done.vertices: v.co = shape(v.co.copy())
    PARTS.append((CUR[0], done, smooth))

def solid(pts, w, y=0):
    bm = bmesh.new()
    a = [bm.verts.new((x, y - w / 2, z)) for x, z in pts]; b = [bm.verts.new((x, y + w / 2, z)) for x, z in pts]
    bm.faces.new(a); bm.faces.new(b[::-1])
    for i in range(len(pts)): j = (i + 1) % len(pts); bm.faces.new((a[j], a[i], b[i], b[j]))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    return bm

def cutter(bm):
    me = bpy.data.meshes.new("c"); bm.to_mesh(me); bm.free()
    o = bpy.data.objects.new("c", me); bpy.context.scene.collection.objects.link(o); o.hide_render = True
    return o

def cut(pts, w=200, y=0): return cutter(solid(pts, w, y))
def slot(x0, x1, z0, z1, w=200, y=0):
    """Rounded slot through the side."""
    r = (z1 - z0) / 2; zc = (z0 + z1) / 2
    p = [(x1 - r + r * math.cos(a), zc + r * math.sin(a)) for a in np.linspace(-math.pi / 2, math.pi / 2, 7)]
    p += [(x0 + r + r * math.cos(a), zc + r * math.sin(a)) for a in np.linspace(math.pi / 2, 3 * math.pi / 2, 7)]
    return cut(p, w, y)

def soften(pts, times=2, k=.22):
    """Rounds the outline (corner cutting): stocks and grips have no hard corners."""
    for _ in range(times):
        out = []
        for (x0, z0), (x1, z1) in zip(pts, pts[1:] + pts[:1]):
            L = math.hypot(x1 - x0, z1 - z0); f = min(k, 26 / max(L, 1e-6))
            out += [(x0 + (x1 - x0) * f, z0 + (z1 - z0) * f), (x1 - (x1 - x0) * f, z1 - (z1 - z0) * f)]
        pts = out
    return pts

def prof(pts, w, m, b=1.2, seg=2, y=0, cuts=(), shape=None):
    if b >= 5: pts = soften(pts)
    link(solid(pts, w, y), m, b, seg, cuts, shape)
def box(x0, x1, z0, z1, w, m, b=1.0, y=0, cuts=()): prof([(x0, z0), (x1, z0), (x1, z1), (x0, z1)], w, m, b, 2, y, cuts)

def lathe(pts, m, z=0, y=0, axis="x", at=0, n=28, cuts=()):
    """Turned part: pts = (position along the axis, radius)."""
    bm = bmesh.new(); rings = []
    for p, r in pts:
        ring = []
        for i in range(n):
            a = math.tau * (i + .5) / n; c, s = math.cos(a) * r, math.sin(a) * r
            ring.append(bm.verts.new((p, y + c, z + s) if axis == "x" else (at + c, p, z + s) if axis == "y" else (at + c, y + s, p)))
        rings.append(ring)
    for a, b in zip(rings, rings[1:]):
        for i in range(n): j = (i + 1) % n; bm.faces.new((a[i], a[j], b[j], b[i]))
    bm.faces.new(rings[0]); bm.faces.new(rings[-1][::-1])
    link(bm, m, 0, cuts=cuts)

def rod(x0, x1, r, z, m, y=0, n=20): lathe([(x0, r * .85), (x0 + r * .15, r), (x1 - r * .15, r), (x1, r * .85)], m, z, y, n=n)
def pin(x, z, w, r=3.2, m="edge"):
    """A pin or screw head showing on both sides of a part w wide."""
    lathe([(-w / 2 - .7, r * .8), (-w / 2 - .3, r), (w / 2 + .3, r), (w / 2 + .7, r * .8)], m, z, axis="y", at=x, n=12)

def rail(x0, x1, z, w=21, m="blued"):
    prof([(x0, z), (x1, z), (x1, z + 5), (x0, z + 5)], w - 5, m, .4)
    x = x0 + 1
    while x + 5.2 <= x1: box(x, x + 5.2, z + 4.2, z + 9, w, m, .7); x += 10

def barrel(x0, x1, z, r, m="blued", r0=None):
    r0 = r0 or r * 1.3
    lathe([(x0, r0), (x0 + 45, r0), (x0 + 70, r), (x1 - 2, r), (x1, r - 1.2), (x1, 4.2), (x1 - 25, 4)], m, z)

def hider(x0, x1, z, r, m="blued", slots=3):
    """Slotted flash hider / brake over the muzzle."""
    L = x1 - x0; cs = []
    for i in range(slots):
        a = x0 + L * (.3 + .6 * i / slots); cs.append(cut([(a, z - 3.2), (a + L * .4 / slots, z - 3.2), (a + L * .4 / slots, z + 3.2), (a, z + 3.2)]))
    lathe([(x0, r * .82), (x0 + 6, r), (x1 - 3, r), (x1, r - 2), (x1, r * .55), (x0 + L * .28, r * .5)], m, z, cuts=cs)

def pgrip(m, w=30):
    prof([(-40, 12), (3, 12), (2, -8), (-5, -28), (-9, -52), (-17, -92), (-24, -98), (-56, -93), (-60, -86), (-48, -40), (-46, -10)], w, m, 6, 4)
    for i in range(9):
        z = -26 - i * 7
        for s in (1, -1): box(-42 + z * .16, -13 + z * .1, z, z + 3.4, 2, m, .5, y=s * (w / 2 - .3))

def trigger(x=8, z=6, m="blued", w=11, L=62):
    o = [(x - 8, z), (x + L, z), (x + L, z - 16), (x + L - 9, z - 33), (x + 12, z - 34), (x, z - 24)]
    i = [(x - 5, z + 9), (x + L - 3.4, z + 9), (x + L - 3.4, z - 15), (x + L - 10.5, z - 30), (x + 13, z - 31), (x + 3, z - 22)]
    prof(o, w, m, .8, cuts=[cut(i)])
    prof([(x + 24, z + 2), (x + 33, z + 2), (x + 30, z - 10), (x + 33, z - 24), (x + 29, z - 25), (x + 24, z - 12)], 7, "edge", 1.2)

def flip(x, z, front):
    """Folding iron sight standing up on a rail (its own node: taken off when an optic goes on)."""
    CUR[0] = "Sight"
    box(x - 11, x + 11, z, z + 8, 20, "blued", 1)
    if front:
        rod3(x, z + 8, z + 30, 1.3, "edge")
        for s in (1, -1): prof([(x - 6, z + 8), (x + 6, z + 8), (x + 3, z + 30), (x - 3, z + 30)], 2.4, "blued", .6, y=s * 8.6)
    else:
        prof([(x - 3, z + 8), (x + 3, z + 8), (x + 3, z + 26), (x - 3, z + 26)], 19, "blued", .8, cuts=[cutx(x, z + 27, 6)])
        for s in (1, -1): box(x - 3, x + 3, z + 20, z + 32, 3, "blued", .8, y=s * 13.5)
    CUR[0] = "Body"

def rod3(x, z0, z1, r, m): lathe([(z0, r), (z1, r)], m, axis="z", at=x, n=10)
def cutx(x, z, r):
    bm = bmesh.new()
    a = [bm.verts.new((x - 30, r * math.cos(t), z + r * math.sin(t))) for t in np.linspace(0, math.tau, 20, endpoint=False)]
    b = [bm.verts.new((x + 30, v.co.y, v.co.z)) for v in a]
    bm.faces.new(a); bm.faces.new(b[::-1])
    for i in range(20): bm.faces.new((a[(i + 1) % 20], a[i], b[i], b[(i + 1) % 20]))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    return cutter(bm)

def port(x0, x1, z0, z1, w, m="bolt"):
    """Ejection port on the right with the bolt carrier behind it."""
    y = -w / 2
    box(x0 - 3, x1 + 3, z0 - 2.5, z1 + 2.5, 1.6, "blued", .5, y=y)
    box(x0, x1, z0, z1, 1.6, m, .4, y=y - .5)
    box(x0, x0 + 9, z0 + 2, z1 - 2, 2, "blued", .4, y=y - .9)

def handle(x, z, w, L=26, m="bolt", side=-1):
    lathe([(side * (w / 2 - 3), 3.4), (side * (w / 2 + L * .5), 3.4), (side * (w / 2 + L * .6), 6), (side * (w / 2 + L), 6.5), (side * (w / 2 + L + 2), 4)], m, z, axis="y", at=x, n=16)

def mag(pts, w, m="blued", ribs=3):
    CUR[0] = "Magazine"
    prof(pts, w, m, 2, 3)
    z0, z1 = min(p[1] for p in pts), max(p[1] for p in pts)
    # floor plate and pressed ribs
    low = sorted(pts, key=lambda p: p[1])[:2]; a, b = min(low), max(low)
    prof([(a[0] - 3, a[1] - 5), (b[0] + 3, b[1] - 5), (b[0] + 3, b[1] + 2), (a[0] - 3, a[1] + 2)], w + 3, m, 1.2)
    def span(z):
        xs = []
        for (xa, za), (xb, zb) in zip(pts, pts[1:] + pts[:1]):
            if (za - z) * (zb - z) < 0: xs.append(xa + (xb - xa) * (z - za) / (zb - za))
        return min(xs), max(xs)
    zs = np.linspace(z1 - 38, z0 + 10, 9)
    for i in range(ribs):
        f = (i + 1) / (ribs + 1)
        line = [(lambda s: s[0] + (s[1] - s[0]) * f)(span(z + .013)) for z in zs]
        prof([(x - 2, z) for x, z in zip(line, zs)] + [(x + 2, z) for x, z in list(zip(line, zs))[::-1]], w + 1.8, m, .6)
    CUR[0] = "Body"

def taper(*keys):
    """Width profile along X for stocks: (x, factor)."""
    xs, fs = [k[0] for k in keys], [k[1] for k in keys]
    def f(v): v.y *= float(np.interp(v.x, xs, fs)); return v
    return f

def bands(x, z, h, w, m="blued"): prof([(x, z), (x + 11, z), (x + 11, z + h), (x, z + h)], w, m, 3.4, 3)

def hooded_front(x, z, h=20):
    """Front sight post in a ring on its ramp."""
    prof([(x - 14, z), (x + 12, z), (x + 7, z + 8), (x - 8, z + 8)], 12, "blued", 1)
    rod3(x, z + 6, z + h, 1.3, "edge")
    for s in (1, -1): prof([(x - 6, z + 5), (x + 6, z + 5), (x + 4, z + h + 1), (x - 4, z + h + 1)], 2, "blued", .6, y=s * 7.5)

def leaf_rear(x, z, L=60):
    box(x, x + L, z, z + 5, 17, "blued", 1)
    prof([(x + 3, z + 5), (x + L - 4, z + 5), (x + 7, z + 11), (x + 3, z + 14)], 13, "blued", .7)
    for s in (1, -1): box(x + 2, x + 6, z + 11, z + 17, 4.5, "blued", .5, y=s * 4.6)
    for s in (1, -1): box(x + 16, x + 25, z + 6, z + 11, 5, "edge", .8, y=s * 9)

# ---------------------------------------------------------------- the guns

def fal():
    prof([(-62, 22), (-62, 60), (-45, 72), (180, 72), (205, 64), (205, 30), (172, 26), (90, 22), (62, 10), (-40, 10)], 36, "park", 2)
    prof([(-58, 70), (-40, 78), (150, 78), (158, 70)], 26, "blued", 4, 3)
    prof([(88, 30), (170, 30), (170, 0), (92, 0)], 33, "park", 2)
    mag([(97, 24), (161, 24), (163, -50), (168, -112), (106, -118), (100, -50)], 26, "park", 2)
    port(62, 128, 44, 62, 36)
    handle(150, 62, 36, 20, "blued", 1)
    for x, z in ((-20, 24), (45, 24), (180, 45), (-45, 40)): pin(x, z, 36)
    prof([(2, 22), (26, 26), (26, 20), (4, 14)], 5, "blued", 1, y=20)          # selector
    prof([(205, 30), (205, 66), (450, 62), (450, 36), (330, 26)], 46, "poly", 7, 4, cuts=[slot(x, x + 38, 44, 54) for x in (232, 286, 340, 394)])
    for i in range(7): box(225 + i * 30, 233 + i * 30, 27, 31, 26, "polyedge", 1)
    rod(200, 520, 7, 72, "blued")
    barrel(205, 660, 50, 8.6)
    prof([(495, 38), (532, 38), (532, 80), (518, 86), (495, 80)], 21, "blued", 2.4)
    hooded_front(516, 84, 23)
    hider(650, 742, 50, 11.5, slots=4)
    prof([(-36, 76), (-14, 76), (-20, 92), (-30, 92)], 20, "blued", 1, cuts=[cutx(-25, 101, 8)])
    prof([(-62, 62), (-62, 16), (-95, 8), (-322, -60), (-332, -52), (-332, 48), (-320, 56), (-140, 62)], 40, "poly", 8, 4, shape=taper((-332, 1), (-120, .86), (-62, .84)))
    box(-346, -331, -58, 52, 37, "rubber", 3)
    prof([(182, 76), (282, 78), (286, 86), (276, 91), (190, 90), (180, 84)], 9, "poly", 3, 3, y=-15)      # carry handle folded
    pgrip("poly"); trigger(8, 10, "park")

def sks():
    prof([(-335, 2), (-90, 16), (-40, 24), (20, 28), (372, 38), (380, 30), (378, 14), (330, 8), (170, 4), (60, 2), (20, -6), (-20, -26), (-60, -36), (-110, -42), (-338, -112)],
         46, "beech", 11, 5, shape=taper((-338, .92), (-120, .84), (-45, .74), (30, .95), (120, 1), (380, .78)))
    box(-349, -336, -110, 0, 40, "blued", 3)
    prof([(-52, 24), (-52, 50), (-36, 64), (128, 64), (146, 58), (165, 58), (165, 24)], 32, "blued", 5, 3)
    for x in (-34, -26, -18): box(x, x + 3, 40, 65.5, 33, "blued", .8)
    port(52, 108, 44, 60, 32); handle(104, 52, 32, 24)
    prof([(68, 8), (165, 8), (162, -34), (148, -48), (84, -24)], 27, "blued", 3)
    leaf_rear(160, 58, 66)
    prof([(228, 46), (365, 46), (365, 72), (228, 72)], 34, "beech", 10, 4, cuts=[slot(262, 292, 60, 67), slot(308, 338, 60, 67)])
    barrel(160, 640, 46, 8)
    bands(366, 10, 62, 34); prof([(377, 36), (404, 36), (404, 70), (377, 76)], 19, "blued", 2)
    rod(404, 570, 3, 30, "edge")
    prof([(398, 22), (432, 22), (640, 18), (652, 14), (432, 10), (398, 12)], 8, "bolt", 1.6)            # folded spike bayonet
    box(556, 582, 12, 40, 13, "blued", 2)
    prof([(588, 38), (622, 38), (616, 60), (594, 60)], 18, "blued", 2); hooded_front(605, 58, 21)
    trigger(6, 0, "blued", 13); pin(40, 14, 40, 4); pin(-150, -14, 34, 3)
    box(-262, -240, -98, -84, 10, "blued", 2)

def garand():
    prof([(-345, 0), (-95, 18), (-40, 26), (30, 30), (330, 36), (330, 8), (150, 2), (60, 0), (20, -8), (-20, -30), (-60, -40), (-110, -46), (-348, -122)],
         48, "walnut", 12, 5, shape=taper((-348, .92), (-120, .85), (-45, .72), (30, .95), (120, 1), (330, .82)))
    box(-359, -346, -120, -2, 41, "blued", 3)
    prof([(-60, 24), (-60, 54), (-44, 66), (-10, 66), (6, 54), (104, 54), (112, 66), (150, 64), (150, 24)], 34, "park", 3)
    box(8, 102, 50, 58, 20, "bolt", 3)                                                                     # bolt in the open action
    prof([(-46, 64), (-20, 64), (-24, 84), (-42, 84)], 16, "park", 2, cuts=[cutx(-33, 85, 5)])
    for s in (1, -1): lathe([(s * 9, 5), (s * 10, 9), (s * 17, 9), (s * 18, 7)], "park", 72, axis="y", at=-33, n=18)
    handle(96, 50, 34, 16, "park"); prof([(100, 34), (330, 28), (330, 20), (100, 24)], 6, "park", 1.5, y=-24)
    prof([(150, 40), (326, 40), (326, 72), (150, 74)], 37, "walnut", 11, 5)
    bands(326, 6, 68, 41, "park")
    prof([(337, 12), (540, 14), (540, 68), (337, 72)], 36, "walnut", 11, 5, shape=taper((337, 1), (540, .82)))
    bands(538, 12, 58, 33, "park")
    barrel(150, 690, 48, 8.4, "park"); rod(545, 655, 8, 28, "park"); prof([(640, 20), (660, 20), (660, 58), (640, 58)], 19, "park", 3)
    hooded_front(662, 56, 24)
    trigger(6, 0, "park", 14); pin(120, 16, 45, 4, "park"); pin(-150, -16, 38, 3)
    bands(-252, -104, 20, 14)

def bullpup():
    prof([(-338, -52), (-342, 50), (-326, 74), (-60, 78), (60, 78), (205, 70), (214, 58), (212, 34), (150, 26), (75, 16), (-60, 12), (-84, -4), (-182, -8), (-205, -46), (-240, -58)],
         48, "olive", 7, 4, cuts=[slot(118, 142, 40, 52), slot(152, 176, 40, 52), slot(-318, -262, -36, -22)], shape=taper((-342, .86), (-200, 1), (40, 1), (214, .78)))
    box(-354, -340, -52, 56, 38, "rubber", 3)
    prof([(-40, 10), (92, 14), (106, 2), (98, -30), (60, -62), (20, -90), (-6, -96), (-36, -94), (-50, -80), (-46, -30)], 32, "olive", 7, 4,
         cuts=[cut([(8, 2), (84, 4), (90, -6), (84, -26), (50, -52), (10, -66), (2, -30)])])
    prof([(30, 8), (39, 8), (35, -8), (38, -24), (34, -25), (28, -10)], 7, "edge", 1.2)
    for i in range(8): box(-42, -14, -30 - i * 7, -26.5 - i * 7, 33, "oliveedge", .6)
    mag([(-172, 8), (-106, 8), (-104, -40), (-92, -100), (-88, -138), (-152, -148), (-160, -100), (-172, -40)], 25, "smoke", 3)
    port(-168, -110, 34, 54, 48)
    prof([(-332, 56), (-120, 60), (-120, 74), (-326, 72)], 50, "poly", 2, 2)
    box(-330, -326, -40, 50, 49.5, "poly", 1); box(-96, -92, 16, 74, 49.5, "poly", 1)
    rail(-70, 200, 76); flip(182, 85, True); flip(-44, 85, False)
    barrel(205, 400, 52, 8.4); prof([(210, 42), (246, 42), (246, 74), (232, 78), (210, 78)], 22, "blued", 2)
    hider(392, 446, 52, 11)
    handle(120, 62, 40, 18, "blued", 1); lathe([(-26, 4), (26, 4)], "blued", 22, axis="y", at=6, n=14)
    for x, z in ((-70, 34), (90, 48), (-300, 20), (-210, 30)): pin(x, z, 48, 3.6)

def t17():
    prof([(-72, 28), (-72, 74), (-62, 84), (322, 84), (332, 76), (332, 38), (320, 30)], 40, "tanmetal", 3, 2,
         cuts=[slot(x, x + 32, 50, 58) for x in (196, 242, 288)])
    rail(-66, 326, 82); rail(200, 326, 22, 21)
    for s in (1, -1):
        for x in range(200, 322, 10): box(x, x + 5, 62, 76, 3.4, "blued", .6, y=s * 21)
    prof([(-62, 32), (176, 32), (174, -8), (90, -12), (84, 10), (60, 12), (-46, 12)], 35, "tan", 3, 3)
    mag([(98, 12), (164, 12), (166, -50), (171, -116), (107, -122), (102, -50)], 26, "blued", 3)
    port(56, 124, 50, 70, 40); handle(168, 66, 40, 18, "blued", 1); handle(168, 66, 40, 18, "blued")
    lathe([(-19, 6.5), (19, 6.5)], "blued", 22, axis="y", at=14, n=18); prof([(10, 25), (30, 23), (30, 18), (10, 18)], 40, "blued", 1)
    prof([(-72, 80), (-72, 34), (-120, 30), (-138, 6), (-170, -10), (-296, -52), (-308, -44), (-308, 66), (-296, 78)], 36, "tan", 5, 3,
         cuts=[cut([(-150, 24), (-285, 24), (-285, -26), (-180, 6)])])
    prof([(-108, 76), (-108, 92), (-120, 97), (-262, 97), (-272, 90), (-272, 76)], 32, "tan", 6, 4)
    box(-322, -307, -52, 74, 37, "rubber", 3); box(-84, -70, 32, 80, 42, "poly", 2)
    barrel(325, 520, 58, 9); prof([(332, 48), (362, 48), (362, 80), (350, 84), (332, 84)], 24, "blued", 2); rod(362, 376, 8, 74, "blued")
    hider(512, 574, 58, 12.5, slots=3)
    flip(306, 91, True); flip(-46, 91, False)
    for x, z in ((-40, 22), (80, 22), (166, 24), (180, 44)): pin(x, z, 38, 3.4)
    pgrip("tan"); trigger(8, 12, "tan")

def lever():
    prof([(-42, 50), (-42, 6), (-85, -8), (-140, -24), (-342, -92), (-350, -20), (-346, 4), (-200, 22), (-100, 38)], 42, "walnut", 11, 5,
         shape=taper((-350, .95), (-150, .88), (-90, .78), (-42, .78)))
    prof([(-359, -94), (-341, -96), (-346, 6), (-357, 4), (-352, -44)], 37, "blued", 2)
    prof([(-48, 4), (-48, 48), (-34, 58), (132, 58), (150, 52), (150, 8), (60, 2)], 31, "blued", 2.4, 3)
    port(46, 110, 38, 55, 31)
    prof([(70, 14), (112, 14), (116, 20), (108, 28), (72, 28)], 32, "edge", 1)                              # loading gate
    prof([(-38, 54), (-24, 54), (-30, 70), (-42, 80), (-50, 78), (-42, 66)], 8, "edge", 1.4)                # hammer
    prof([(52, 4), (62, 2), (62, -22), (50, -34), (8, -34), (-8, -22), (-22, -26), (-100, -56), (-122, -52), (-126, -38), (-110, -24), (-30, 4), (0, 6)], 11, "blued", 2, 3,
         cuts=[cut([(2, 0), (56, 0), (56, -20), (47, -29), (11, -29), (0, -16)]), cut([(-28, -6), (-22, -19), (-100, -49), (-116, -46), (-118, -38), (-106, -30)])])
    prof([(26, 4), (34, 4), (31, -8), (34, -20), (30, -21), (25, -8)], 6, "edge", 1)
    prof([(150, 10), (150, 46), (372, 44), (376, 38), (376, 18), (372, 12)], 39, "walnut", 9, 4, shape=taper((150, .82), (260, 1), (376, .82)))
    bands(368, 8, 40, 34)
    lathe([(148, 11), (640, 9), (640, 4.2), (610, 4)], "blued", 48, n=8)
    rod(150, 606, 8.4, 24, "blued"); bands(586, 13, 46, 23)
    leaf_rear(178, 55, 44); prof([(604, 55), (632, 55), (622, 70), (616, 70)], 5, "blued", 1); rod3(619, 68, 73, 1.6, "brass")
    for x, z in ((-20, 24), (20, 14), (124, 40), (136, 18)): pin(x, z, 31, 3.4)

def svd():
    prof([(-2, 34), (-56, 50), (-300, 46), (-326, 40), (-334, -70), (-318, -78), (-84, -100), (-34, -102), (-20, -90), (0, -14)], 37, "red", 9, 5,
         cuts=[cut([(-62, 8), (-92, 22), (-286, 16), (-294, -4), (-292, -46), (-100, -68), (-74, -58)])], shape=taper((-334, .95), (-90, .9), (0, .86)))
    prof([(-236, 44), (-120, 48), (-124, 66), (-140, 72), (-222, 70), (-234, 62)], 34, "rubber", 8, 4)
    box(-346, -331, -74, 40, 33, "rubber", 3)
    prof([(-46, 18), (-46, 52), (-30, 70), (120, 70), (168, 64), (168, 14), (60, 10), (-10, 10)], 33, "blued", 2)
    for x in (-20, -8, 4): box(x, x + 4, 52, 72, 30, "blued", 1)
    port(58, 126, 46, 62, 33); handle(118, 54, 33, 24)
    prof([(-4, 32), (110, 46), (110, 40), (0, 22)], 3, "edge", 1, y=-18)
    mag([(92, 18), (162, 18), (166, -20), (176, -62), (112, -76), (98, -20)], 25, "blued", 0)
    leaf_rear(166, 66, 52)
    prof([(170, 24), (170, 68), (200, 72), (420, 64), (430, 56), (430, 32), (420, 26)], 42, "red", 9, 4,
         cuts=[slot(x, x + 26, 50, 58) for x in (226, 266, 306, 346, 386)])
    bands(426, 26, 40, 36); rod(425, 520, 7, 66, "blued")
    barrel(165, 800, 48, 7.8); prof([(505, 38), (538, 38), (538, 72), (524, 78), (505, 76)], 20, "blued", 2)
    prof([(708, 40), (742, 40), (736, 62), (714, 62)], 17, "blued", 2); hooded_front(725, 60, 21)
    hider(792, 872, 48, 10.5, slots=4)
    for x, z in ((-28, 28), (40, 24), (150, 30)): pin(x, z, 33)
    trigger(8, 10)

def chassis():
    lathe([(-62, 15), (-58, 17), (168, 17), (172, 15)], "grey", 52, n=32)
    port(40, 118, 48, 60, 33)
    lathe([(-98, 9), (-94, 11), (-60, 11)], "bolt", 52)
    lathe([(-14, 4), (-38, 4), (-46, 9), (-58, 11), (-66, 8)], "bolt", 40, axis="y", at=-30, n=18)
    prof([(-72, 20), (-72, 44), (180, 44), (196, 50), (440, 50), (452, 42), (448, 18), (330, 10), (180, 6), (172, -4), (90, -4), (84, 12), (-46, 12)], 42, "tanmetal", 4, 2,
         cuts=[slot(x, x + 34, 26, 34) for x in (214, 262, 310, 358, 402)])
    for s in (1, -1): prof([(196, 40), (446, 40), (446, 52), (196, 52)], 5, "tanmetal", 1.6, y=s * 17)
    rail(-60, 170, 68, m="grey"); rail(300, 440, 7, m="blued")
    mag([(96, 8), (164, 8), (168, -40), (172, -94), (108, -98), (102, -40)], 25, "blued", 3)
    lathe([(168, 16), (230, 16), (260, 13.5), (730, 12.4), (730, 5), (700, 4)], "grey", 52)
    for i in range(6):
        a = math.tau * i / 6 + .5
        lathe([(300, 1), (308, 2.6), (690, 2.6), (698, 1)], "blued", 52 + 11.6 * math.sin(a), 11.6 * math.cos(a), n=8)
    box(728, 800, 38, 66, 34, "grey", 4, cuts=[cut([(x, 43), (x + 8, 43), (x + 5, 61), (x - 3, 61)]) for x in (744, 762, 780)] + [cutx(790, 52, 5.5)])
    prof([(-72, 42), (-72, 14), (-120, 10), (-150, -8), (-300, -66), (-312, -58), (-312, 40), (-296, 46)], 34, "tanmetal", 4, 2,
         cuts=[cut([(-150, 26), (-280, 26), (-280, -36), (-168, 6)])])
    prof([(-272, 44), (-268, 66), (-256, 72), (-138, 72), (-124, 64), (-120, 48)], 33, "poly", 7, 4)
    box(-330, -311, -62, 50, 38, "rubber", 4); rod(-318, -296, 5, 0, "blued", y=0)
    pgrip("poly"); trigger(8, 12, "tanmetal")
    # bipod folded forward under the fore-end
    box(404, 436, -2, 10, 30, "blued", 2)
    for s in (1, -1):
        rod(420, 610, 5.2, 0, "blued", y=s * 15); rod(604, 668, 3.8, 0, "bolt", y=s * 15); lathe([(664, 4), (668, 8), (684, 8), (688, 5)], "rubber", 0, s * 15)
    for x, z in ((-40, 28), (60, 28), (176, 24)): pin(x, z, 42, 4)

GUNS = {"fal": fal, "sks": sks, "garand": garand, "bullpup": bullpup, "t17": t17, "lever": lever, "svd": svd, "chassis": chassis}

def finish(key):
    objs = []
    for node in ("Body", "Sight", "Magazine"):
        mine = [(m, s) for n, m, s in PARTS if n == node]
        if not mine: continue
        obs = []
        for me, smooth in mine:
            for p in me.polygons: p.use_smooth = True
            me.set_sharp_from_angle(angle=math.radians(smooth))
            uv = me.uv_layers.new(name="UVMap")
            ou, ov = random.random(), random.random()
            for p in me.polygons:
                n = p.normal; ax = max(range(3), key=lambda i: abs(n[i]))
                for li in p.loop_indices:
                    c = me.vertices[me.loops[li].vertex_index].co * .001 / TILE
                    u, v = (c.y, c.z) if ax == 0 else (c.x, c.z) if ax == 1 else (c.x, c.y)
                    uv.data[li].uv = (u + ou, v + ov)
            me.transform(__import__("mathutils").Matrix.Scale(.001, 4))
            o = bpy.data.objects.new(node, me); bpy.context.scene.collection.objects.link(o); obs.append(o)
        bpy.ops.object.select_all(action="DESELECT")
        for o in obs: o.select_set(True)
        bpy.context.view_layer.objects.active = obs[0]
        bpy.ops.object.join()
        o = bpy.context.view_layer.objects.active; o.name = node
        o.modifiers.new("t", "TRIANGULATE").keep_custom_normals = True
        w = o.modifiers.new("w", "WEIGHTED_NORMAL"); w.keep_sharp = True
        objs.append(o)
    bpy.ops.object.select_all(action="SELECT")
    path = os.path.join(OUT, key + ".glb")
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLB", use_selection=True, export_apply=True, export_tangents=True, export_yup=True)
    xs = [v.co for o in objs for v in o.data.vertices]
    print("GUN", key, "tris", sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons), "x", round(min(v.x for v in xs), 3), round(max(v.x for v in xs), 3),
          "z", round(min(v.z for v in xs), 3), round(max(v.z for v in xs), 3), "MB", round(os.path.getsize(path) / 1e6, 2))

if not ONLY or "tex" in ONLY:
    for key in SPEC: paint(key)

for key, build in GUNS.items():
    if ONLY and key not in ONLY: continue
    bpy.ops.wm.read_factory_settings(use_empty=True)
    MATS.clear(); PARTS.clear(); CUR[0] = "Body"; random.seed(key)
    build(); finish(key)
