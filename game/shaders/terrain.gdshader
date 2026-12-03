shader_type spatial;
render_mode cull_back;

// Photographic terrain (Poly Haven CC0 textures) blended by slope, height and noise masks.
uniform sampler2D grass_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D grass_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D grass_rough : hint_roughness_r, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D forest_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D forest_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D forest_rough : hint_roughness_r, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D mud_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D mud_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rock_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rock_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rock_rough : hint_roughness_r, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D road_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D road_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D road_mask : filter_linear_mipmap, repeat_disable;
uniform float world_size = 2048.0;
uniform float tile = 0.22;          // texture repeats per metre
uniform float water_level = 1.5;

varying vec3 wpos;
varying vec3 wnorm;

float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float vnoise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), f.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), f.x), f.y);
}
float fbm(vec2 p) {
	float v = 0.0;
	float a = 0.5;
	for (int i = 0; i < 4; i++) { v += a * vnoise(p); p *= 2.03; a *= 0.5; }
	return v;
}

// Two scales, blended by noise, to break visible repetition.
vec3 tex2(sampler2D t, vec2 uv, float m) { return mix(texture(t, uv).rgb, texture(t, uv * 0.27 + 0.37).rgb, m); }

void vertex() {
	wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	wnorm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
	vec2 uv = wpos.xz * tile;
	float m = smoothstep(0.35, 0.65, fbm(wpos.xz * 0.04));

	float slope = 1.0 - clamp(wnorm.y, 0.0, 1.0);
	float forest = smoothstep(0.48, 0.62, fbm(wpos.xz * 0.018 + 4.0));
	float mud = smoothstep(0.62, 0.74, fbm(wpos.xz * 0.05 + 11.0));
	float rock = smoothstep(0.20, 0.38, slope + (fbm(wpos.xz * 0.2) - 0.5) * 0.12);
	float shore = 1.0 - smoothstep(water_level - 0.2, water_level + 1.0, wpos.y);
	mud = max(mud, shore);

	// Grade the dry-grass scan towards a muted, damp olive.
	vec3 alb = tex2(grass_albedo, uv, m) * vec3(0.60, 0.76, 0.46);
	// Lush meadow patches between the drier ones.
	float lush = smoothstep(0.4, 0.7, fbm(wpos.xz * 0.008 + 31.0));
	alb = mix(alb, alb * vec3(0.78, 1.0, 0.72), lush);
	vec3 nrm = tex2(grass_normal, uv, m);
	float rgh = tex2(grass_rough, uv, m).r;
	alb = mix(alb, tex2(forest_albedo, uv * 1.4, m), forest);
	nrm = mix(nrm, tex2(forest_normal, uv * 1.4, m), forest);
	rgh = mix(rgh, tex2(forest_rough, uv * 1.4, m).r, forest);
	alb = mix(alb, tex2(mud_albedo, uv * 1.6, m), mud);
	nrm = mix(nrm, tex2(mud_normal, uv * 1.6, m), mud);
	rgh = mix(rgh, 0.55, mud * shore);
	alb = mix(alb, tex2(rock_albedo, uv * 0.6, m), rock);
	nrm = mix(nrm, tex2(rock_normal, uv * 0.6, m), rock);
	rgh = mix(rgh, tex2(rock_rough, uv * 0.6, m).r, rock);

	// Roads: asphalt where the mask says so, with a dusty worn edge.
	float road = texture(road_mask, (wpos.xz + world_size * 0.5) / world_size).r;
	vec3 asphalt = texture(road_albedo, wpos.xz * 0.25).rgb;
	alb = mix(alb, mix(alb * 0.8 + vec3(0.05), asphalt, smoothstep(0.35, 0.7, road)), smoothstep(0.02, 0.35, road));
	nrm = mix(nrm, texture(road_normal, wpos.xz * 0.25).rgb, smoothstep(0.35, 0.7, road));
	rgh = mix(rgh, 0.82, road);
	rock *= 1.0 - road;

	// Large-scale tonal variation so fields are not uniformly coloured.
	alb *= 0.80 + 0.26 * fbm(wpos.xz * 0.012 + 20.0);
	ALBEDO = alb;
	NORMAL_MAP = nrm;
	NORMAL_MAP_DEPTH = 1.2;
	ROUGHNESS = clamp(rgh, 0.35, 1.0);
	SPECULAR = 0.3;
}
