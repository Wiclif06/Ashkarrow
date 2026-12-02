# Dev tool: prints the node tree, skeleton, size and animations of the imported Mixamo files.
#   godot --headless --path game --script res://tools/inspect_models.gd
extends SceneTree

func _init():
	for f in ["survivor", "zombie_common", "zombie_brute"]:
		dump("res://assets/characters/mixamo/characters/%s.fbx" % f)
	dump("res://assets/characters/mixamo/animations/zombie_walk.fbx")
	quit()

func dump(path):
	print("== ", path)
	var scene = load(path)
	if scene == null:
		print("  (failed to load)")
		return
	var root = scene.instantiate()
	walk(root, root, 1)
	for ap in root.find_children("*", "AnimationPlayer", true, false):
		for n in ap.get_animation_list():
			var a = ap.get_animation(n)
			print("  anim '", n, "' len=", a.length, " tracks=", a.get_track_count(), " first=", a.track_get_path(0) if a.get_track_count() > 0 else "")
	root.free()

func walk(n, root, depth):
	var extra = ""
	if n is Skeleton3D:
		extra = " bones=%d first=%s hips_rest=%s" % [n.get_bone_count(), n.get_bone_name(0), str(n.get_bone_global_rest(0).origin)]
	if n is MeshInstance3D:
		extra = " aabb=%s surfaces=%d" % [str(n.get_aabb().size), n.mesh.get_surface_count()]
	if depth < 5:
		print("  ".repeat(depth), n.name, " (", n.get_class(), ")", extra, "  path=", root.get_path_to(n))
	for c in n.get_children():
		walk(c, root, depth + 1)
