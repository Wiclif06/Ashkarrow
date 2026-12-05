// Billowing smoke / dust for CPUParticles3D: a soft round mass eaten away by animated noise as it ages
// (each particle its own pattern), lit from above, faded where it meets the ground or a wall.
shader_type spatial;
render_mode blend_mix, depth_draw_never, cull_disabled, diffuse_lambert_wrap, specular_disabled;

uniform sampler2D noise_tex : repeat_enable, filter_linear_mipmap;
uniform sampler2D depth_tex : hint_depth_texture, filter_nearest;
uniform float soft_distance = 1.2;
uniform float erosion = 0.55;

varying float age;
varying float seed;

void vertex() {
	mat4 w = mat4(normalize(INV_VIEW_MATRIX[0]), normalize(INV_VIEW_MATRIX[1]), normalize(INV_VIEW_MATRIX[2]), MODEL_MATRIX[3]);
	float a = INSTANCE_CUSTOM.x;
	w = w * mat4(vec4(cos(a), -sin(a), 0.0, 0.0), vec4(sin(a), cos(a), 0.0, 0.0), vec4(0.0, 0.0, 1.0, 0.0), vec4(0.0, 0.0, 0.0, 1.0));
	MODELVIEW_MATRIX = VIEW_MATRIX * w;
	MODELVIEW_MATRIX = MODELVIEW_MATRIX * mat4(vec4(length(MODEL_MATRIX[0].xyz), 0.0, 0.0, 0.0), vec4(0.0, length(MODEL_MATRIX[1].xyz), 0.0, 0.0), vec4(0.0, 0.0, length(MODEL_MATRIX[2].xyz), 0.0), vec4(0.0, 0.0, 0.0, 1.0));
	MODELVIEW_NORMAL_MATRIX = mat3(MODELVIEW_MATRIX);
	age = INSTANCE_CUSTOM.y;
	seed = INSTANCE_CUSTOM.z;
}

void fragment() {
	float r = length(UV - 0.5) * 2.0;
	float shape = 1.0 - smoothstep(0.25, 1.0, r);
	float n = texture(noise_tex, UV * 0.75 + vec2(seed * 7.31, seed * 3.17) + vec2(0.0, TIME * 0.025)).r;
	float n2 = texture(noise_tex, UV * 1.7 + vec2(seed * 2.3 - TIME * 0.04, seed * 5.9)).r;
	float d = shape * (0.35 + 1.25 * n * (0.6 + 0.8 * n2));
	float thr = age * erosion;
	float a = smoothstep(thr, thr + 0.3, d);
	// Top lit, darker belly, a little relief from the noise.
	float shade = mix(0.55, 1.05, clamp(1.0 - UV.y + (n - 0.5) * 0.6, 0.0, 1.0));
	ALBEDO = COLOR.rgb * shade;
	ROUGHNESS = 1.0;
	float depth = texture(depth_tex, SCREEN_UV).r;
	vec4 view = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, depth, 1.0);
	view.xyz /= view.w;
	float fade = clamp((VERTEX.z - view.z) / soft_distance, 0.0, 1.0);
	ALPHA = a * COLOR.a * fade;
}
