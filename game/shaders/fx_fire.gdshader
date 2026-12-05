// Flames / fireball for CPUParticles3D: additive, hot core to dark red edges, licked by scrolling noise, the
// hot part shrinking as the particle ages so a burst reads as a rolling fireball that cools into smoke.
shader_type spatial;
render_mode blend_add, unshaded, depth_draw_never, cull_disabled;

uniform sampler2D noise_tex : repeat_enable, filter_linear_mipmap;
uniform sampler2D depth_tex : hint_depth_texture, filter_nearest;
uniform float soft_distance = 0.8;
uniform float intensity = 2.2;
uniform float rise = 0.6;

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
	vec2 uv = UV - 0.5;
	float r = length(uv * vec2(1.0, 0.85)) * 2.0;
	float shape = 1.0 - smoothstep(0.1, 1.0, r);
	float n = texture(noise_tex, UV * 0.9 + vec2(seed * 5.1, seed * 2.7 + TIME * rise)).r;
	float n2 = texture(noise_tex, UV * 2.1 + vec2(seed * 1.3 + TIME * 0.11, TIME * rise * 1.7)).r;
	float heat = shape * (0.3 + 1.4 * n * n2 * 1.6) - age * 0.75;
	float a = smoothstep(0.02, 0.35, heat);
	vec3 col = mix(vec3(0.35, 0.03, 0.0), vec3(1.0, 0.36, 0.04), smoothstep(0.05, 0.45, heat));
	col = mix(col, vec3(1.0, 0.78, 0.4), smoothstep(0.45, 0.8, heat));
	col = mix(col, vec3(1.0, 0.95, 0.85), smoothstep(0.85, 1.1, heat));
	float depth = texture(depth_tex, SCREEN_UV).r;
	vec4 view = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, depth, 1.0);
	view.xyz /= view.w;
	float fade = clamp((VERTEX.z - view.z) / soft_distance, 0.0, 1.0);
	ALBEDO = col * intensity * COLOR.rgb;
	ALPHA = a * COLOR.a * fade;
}
