shader_type spatial;
// A warm body seen through thermal goggles: white-yellow where it faces the viewer, red towards the edges.
render_mode unshaded, cull_back, depth_draw_opaque, fog_disabled;

void fragment() {
	float facing = clamp(dot(NORMAL, VIEW), 0.0, 1.0);
	float edge = pow(1.0 - facing, 1.4);
	ALBEDO = mix(vec3(1.0, 0.92, 0.05), vec3(1.0, 0.12, 0.0), edge);
}
