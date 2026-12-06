# Rebuilds the OpenGameArt CC0 guns as game-ready glTF (game/assets/ext/weapons2/<key>.glb, never committed).
#   blender -b --factory-startup -P tools/build-weapons2.py -- <unzipped sources dir> game/assets/ext/weapons2 [keys...]
# Sources (all CC0, downloaded from opengameart.org, unzip each archive into a folder named after it):
#   revolver_fbx_gltf_blend_textures.zip, pistolfbxgltftexturesblend_1.zip, ak_0.zip (loafbrr_1)
#   Hunting_Rifle.zip, Lee_Enfield.zip, Old_Revolver.zip (Lucian Pavel), Shotgun_1.zip (Jean PFP)
# Each gun: parts baked into one "Body" (+ "Magazine" when it has one), PBR metal-rough materials (old diffuse/spec
# sets converted), textures at most 1024 px, barrel along +X, top up.
import bpy, sys, os, numpy as np
from mathutils import Matrix, Vector
X, OUT = sys.argv[sys.argv.index("--")+1:][:2]
os.makedirs(OUT, exist_ok=True)

def pixels(img, size=1024):
    if img.size[0] > size: img.scale(size, size)
    w, h = img.size
    return np.array(img.pixels[:], dtype=np.float32).reshape(h, w, 4)

def new_img(name, a):
    h, w = a.shape[:2]
    im = bpy.data.images.new(name, w, h, alpha=False)
    im.pixels.foreach_set(np.ascontiguousarray(a, dtype=np.float32).ravel())
    im.pack()
    return im

def material(name, base, normal, mr):
    m = bpy.data.materials.new(name); m.use_nodes = True
    nt = m.node_tree; b = nt.nodes["Principled BSDF"]
    t = nt.nodes.new("ShaderNodeTexImage"); t.image = base; nt.links.new(t.outputs[0], b.inputs["Base Color"])
    if normal is not None:
        tn = nt.nodes.new("ShaderNodeTexImage"); tn.image = normal; tn.image.colorspace_settings.name = "Non-Color"
        nm = nt.nodes.new("ShaderNodeNormalMap"); nt.links.new(tn.outputs[0], nm.inputs["Color"]); nt.links.new(nm.outputs[0], b.inputs["Normal"])
    tm = nt.nodes.new("ShaderNodeTexImage"); tm.image = mr; tm.image.colorspace_settings.name = "Non-Color"
    sp = nt.nodes.new("ShaderNodeSeparateColor"); nt.links.new(tm.outputs[0], sp.inputs[0])
    nt.links.new(sp.outputs[1], b.inputs["Roughness"]); nt.links.new(sp.outputs[2], b.inputs["Metallic"])
    return m

def spec_material(name, d, n, s):
    """Old diffuse/normal/specular sets -> metal-rough (gloss from spec, metal where spec is strong)."""
    D = pixels(bpy.data.images.load(d)); N = pixels(bpy.data.images.load(n)); Sp = pixels(bpy.data.images.load(s))
    lum = Sp[..., :3].mean(-1)
    mr = np.zeros_like(D); mr[..., 3] = 1
    mr[..., 1] = np.clip(1.0 - lum * 1.1, 0.22, 1.0)
    mr[..., 2] = np.clip((lum - 0.28) / 0.25, 0, 1)
    D[..., 3] = 1; N[..., 3] = 1
    return material(name, new_img(name + "_albedo", D), new_img(name + "_normal", N), new_img(name + "_mr", mr))

def shotgun_material():
    p = os.path.join(X, "Shotgun_1/Shotgun/doubleBarrel")
    D = pixels(bpy.data.images.load(p + "D.png")); R = pixels(bpy.data.images.load(p + "R.png")); AO = pixels(bpy.data.images.load(p + "AO.png"))
    lum = D[..., :3].mean(-1)
    metal = (lum < 0.05).astype(np.float32)
    steel = np.array([0.20, 0.20, 0.21], np.float32)
    A = D.copy()
    A[..., :3] = A[..., :3] * (1 - metal[..., None]) + steel * metal[..., None]
    A[..., :3] *= (0.55 + 0.45 * AO[..., :1])
    A[..., 3] = 1
    mr = np.zeros_like(D); mr[..., 3] = 1
    mr[..., 1] = np.clip(R[..., 0], 0.25, 1.0)
    mr[..., 2] = metal * 0.9
    return material("dbarrel", new_img("dbarrel_albedo", A), None, new_img("dbarrel_mr", mr))

W = {
 "w2_ak":       ("ak_0/GLTF/AK.gltf", ["AK", "Bolt", "Lock", "Trigger"], "Magazine.001", None),
 "w2_pistol":   ("pistolfbxgltftexturesblend_1/GLTF/Pistol.gltf", ["Pistol_Frame", "Pistol_Barrel", "Pistol_Hammer", "Pistol_Slide", "Pistol_Slide4", "Pistol_Trigger"], "Pistol_Magazine.001", None),
 "w2_revolver": ("revolver_fbx_gltf_blend_textures/GLTF/RevolverExport.gltf", ["REV_", "Hammer", "LOW_", "357 Bullet.00"], None, None),
 "w2_hunting":  ("Hunting_Rifle/Hunting Rifle.fbx", ["Hunting Rifle"], None, ("Hunting_Rifle/Hunting Rifle", ".png", "_NRM.png", "_SPEC.png")),
 "w2_enfield":  ("Lee_Enfield/FP Hunting Rifle.fbx", ["FP Hunting Rifle"], None, ("Lee_Enfield/FP Hunting Rifle", ".png", " NRM.png", " SPEC.png")),
 "w2_oldrev":   ("Old_Revolver/Revolver.fbx", ["Revolver"], None, ("Old_Revolver/Revolver", ".png", "_NRM.png", "_SPEC.png")),
 "w2_dbarrel":  ("Shotgun_1/Shotgun/doubleBarrel.obj", [""], None, "shotgun"),
}

DROP = {"w2_oldrev": [((-9, -9, -9), (-3.0, 9, 9))], "w2_enfield": [((-0.05, -0.1, -0.45), (0.4, 0.1, -0.3))]}
def drop_parts(o, boxes):
    import bmesh
    bm = bmesh.new(); bm.from_mesh(o.data); bm.verts.ensure_lookup_table()
    seen = set(); kill = []
    for v in bm.verts:
        if v.index in seen: continue
        stack = [v]; comp = []; seen.add(v.index)
        while stack:
            x = stack.pop(); comp.append(x)
            for e in x.link_edges:
                y = e.other_vert(x)
                if y.index not in seen: seen.add(y.index); stack.append(y)
        a = np.array([c.co[:] for c in comp]); lo, hi = a.min(0), a.max(0)
        if any((lo >= np.array(b0)).all() and (hi <= np.array(b1)).all() for b0, b1 in boxes): kill += comp
    bmesh.ops.delete(bm, geom=kill, context="VERTS"); bm.to_mesh(o.data); bm.free()
    print("DROPPED", len(kill), "verts")

def baked(o, dg):
    me = bpy.data.meshes.new_from_object(o.evaluated_get(dg), preserve_all_data_layers=True, depsgraph=dg)
    me.transform(o.matrix_world)
    ob = bpy.data.objects.new(o.name + "_b", me)
    return ob

only = sys.argv[sys.argv.index("--")+3:] if len(sys.argv) > sys.argv.index("--")+3 else []
for key, (rel, keep, mag, mats) in W.items():
    if only and key not in only: continue
    bpy.ops.wm.read_factory_settings(use_empty=True)
    p = os.path.join(X, rel)
    if p.endswith(".gltf"): bpy.ops.import_scene.gltf(filepath=p)
    elif p.endswith(".fbx"): bpy.ops.import_scene.fbx(filepath=p)
    else: bpy.ops.wm.obj_import(filepath=p)
    # rest pose for rigged models
    for a in [o for o in bpy.context.scene.objects if o.type == "ARMATURE"]:
        if a.animation_data: a.animation_data.action = None
        for pb in a.pose.bones: pb.matrix_basis = Matrix()
    bpy.context.view_layer.update()
    dg = bpy.context.evaluated_depsgraph_get()
    body, magob = [], None
    for o in list(bpy.context.scene.objects):
        if o.type != "MESH": continue
        if mag and o.name == mag: magob = baked(o, dg)
        elif any(o.name.startswith(k) for k in keep) and o.name != mag and not (key == "w2_revolver" and "Fired" in o.name): body.append(baked(o, dg))
    for o in list(bpy.data.objects):
        if o not in body and o is not magob: bpy.data.objects.remove(o, do_unlink=True)
    col = bpy.context.scene.collection
    for o in body + ([magob] if magob else []): col.objects.link(o)
    if mats == "shotgun":
        m = shotgun_material()
        for o in body: o.data.materials.clear(); o.data.materials.append(m)
    elif mats:
        b, d, n, s = mats; b = os.path.join(X, b)
        m = spec_material(key, b + d, b + n, b + s)
        for o in body: o.data.materials.clear(); o.data.materials.append(m)
    else:
        for o in body + ([magob] if magob else []):
            for mt in o.data.materials:
                if mt and mt.node_tree:
                    for nd in mt.node_tree.nodes:
                        if nd.type == "TEX_IMAGE" and nd.image and nd.image.size[0] > 1024: nd.image.scale(1024, 1024)
    # join body
    bpy.ops.object.select_all(action="DESELECT")
    for o in body: o.select_set(True)
    bpy.context.view_layer.objects.active = body[0]
    if len(body) > 1: bpy.ops.object.join()
    B = bpy.context.view_layer.objects.active; B.name = "Body"
    if magob: magob.name = "Magazine"
    objs = [B] + ([magob] if magob else [])
    # orient: longest axis -> X, height -> Z, stock/grip (taller half) -> -X
    def verts(): return np.array([v.co[:] for o in objs for v in o.data.vertices])
    v = verts(); ext = v.max(0) - v.min(0); order = np.argsort(-ext)
    R = Matrix.Identity(4)
    if order[0] == 1: R = Matrix.Rotation(np.pi/2, 4, "Z") @ R
    elif order[0] == 2: R = Matrix.Rotation(-np.pi/2, 4, "Y") @ R
    for o in objs: o.data.transform(R)
    v = verts(); ext = v.max(0) - v.min(0)
    if ext[1] > ext[2]:
        for o in objs: o.data.transform(Matrix.Rotation(np.pi/2, 4, "X"))
    v = verts(); mid = (v[:, 0].max() + v[:, 0].min()) / 2
    lo = v[v[:, 0] < mid]; hi = v[v[:, 0] >= mid]
    if (hi[:, 2].max() - hi[:, 2].min()) > (lo[:, 2].max() - lo[:, 2].min()):
        for o in objs: o.data.transform(Matrix.Rotation(np.pi, 4, "Z"))
    if key in DROP: drop_parts(B, DROP[key])
    v = verts(); print("BUILT", key, "size", np.round(v.max(0) - v.min(0), 3), "tris", sum(len(o.data.polygons) for o in objs))
    bpy.ops.export_scene.gltf(filepath=os.path.join(OUT, key + ".glb"), export_format="GLB", export_animations=False, export_apply=True, export_image_format="AUTO")
