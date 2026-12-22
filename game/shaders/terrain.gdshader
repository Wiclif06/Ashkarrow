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
uniform sampler2D lush_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable, hint_default_black;
uniform sampler2D lush_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D leaves_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable, hint_default_black;
uniform sampler2D leaves_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D sand_albedo : source_color, filter_linear_mipmap_anisotropic, repeat_enable, hint_default_black;
uniform sampler2D sand_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D sand_rough : hint_roughness_r, filter_linear_mipmap_anisotropic, repeat_enable;
uniform bool has_extra = false;
uniform sampler2D road_mask : filter_linear_mipmap, repeat_disable;
uniform float world_size = 2048.0;
uniform float tile = 0.22;          // texture repeats per metre
uniform float water_level = 1.5;
uniform float coast_r = 3064.0;

varying vec3 wpos;
varying vec3 wnorm;

// Sine-free hash: stays precise at the map's large coordinates (sin() of huge arguments turned into blocky squares).
float hash(vec2 p) { vec3 p3 = fract(vec3(p.xyx) * 0.1031); p3 += dot(p3, p3.yzx + 33.33); return fract((p3.x + p3.y) * p3.z); }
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

varying float cam_dist;

// No visible tiling (after Inigo Quilez's "texture repetition", technique 3): a slow noise picks one of eight random
// offsets for the texture and blends between neighbouring picks, so the same patch never lines up into rows.
vec3 notile(sampler2D t, vec2 uv) {
	vec2 dx = dFdx(uv);
	vec2 dy = dFdy(uv);
	float l = vnoise(uv * 0.11) * 8.0;
	float ia = floor(l);
	float f = fract(l);
	vec2 offa = fract(vec2(0.7548, 0.5698) * (ia + 1.0)) * 7.0;
	vec2 offb = fract(vec2(0.7548, 0.5698) * (ia + 2.0)) * 7.0;
	vec3 a = textureGrad(t, uv + offa, dx, dy).rgb;
	vec3 b = textureGrad(t, uv + offb, dx, dy).rgb;
	return mix(a, b, smoothstep(0.2, 0.8, f - 0.1 * dot(a - b, vec3(1.0))));
}
// Two scales: the fine one up close, the large one taking over with distance (and in noise patches), so far fields
// show broad variation instead of a fine repeating weave.
vec3 tex2(sampler2D t, vec2 uv, float m) {
	float far = smoothstep(25.0, 140.0, cam_dist);
	return mix(notile(t, uv), notile(t, uv * 0.23 + 0.37), clamp(m * 0.6 + far * 0.75, 0.0, 1.0));
}

void vertex() {
	wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	wnorm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
	cam_dist = length((MODELVIEW_MATRIX * vec4(VERTEX, 1.0)).xyz);
}

void fragment() {
	vec2 uv = wpos.xz * tile;
	float m = smoothstep(0.35, 0.65, fbm(wpos.xz * 0.04));

	float slope = 1.0 - clamp(wnorm.y, 0.0, 1.0);
	float forest = smoothstep(0.42, 0.68, fbm(wpos.xz * 0.018 + 4.0));
	float mud = smoothstep(0.6, 0.8, fbm(wpos.xz * 0.05 + 11.0)) * 0.8;
	float rock = smoothstep(0.20, 0.38, slope + (fbm(wpos.xz * 0.2) - 0.5) * 0.12);
	float shore = 1.0 - smoothstep(water_level - 0.2, water_level + 1.0, wpos.y);
	mud = max(mud, shore);

	// Grade the dry-grass scan towards a muted, damp olive.
	vec3 alb = tex2(grass_albedo, uv, m) * vec3(0.60, 0.76, 0.46);
	// Lush meadow patches between the drier ones.
	float lush = smoothstep(0.4, 0.7, fbm(wpos.xz * 0.008 + 31.0));
	vec3 nrm = tex2(grass_normal, uv, m);
	if (has_extra) {
		// Real green meadow (leafy grass scan) in the lush patches, graded to match the dry grass.
		vec3 lg = tex2(lush_albedo, uv * 1.3, m) * vec3(0.72, 0.82, 0.62);
		alb = mix(alb, lg, lush * 0.85);
		nrm = mix(nrm, tex2(lush_normal, uv * 1.3, m), lush * 0.85);
	} else {
		alb = mix(alb, alb * vec3(0.78, 1.0, 0.72), lush);
	}
	float rgh = tex2(grass_rough, uv, m).r;
	vec3 fa = tex2(forest_albedo, uv * 1.4, m);
	vec3 fn = tex2(forest_normal, uv * 1.4, m);
	if (has_extra) {
		// Fallen leaves and needles over part of the forest floor.
		float lv = smoothstep(0.4, 0.62, fbm(wpos.xz * 0.06 + 51.0));
		fa = mix(fa, tex2(leaves_albedo, uv * 1.1, m), lv);
		fn = mix(fn, tex2(leaves_normal, uv * 1.1, m), lv);
	}
	alb = mix(alb, fa, forest);
	nrm = mix(nrm, fn, forest);
	rgh = mix(rgh, tex2(forest_rough, uv * 1.4, m).r, forest);
	alb = mix(alb, tex2(mud_albedo, uv * 1.6, m), mud);
	nrm = mix(nrm, tex2(mud_normal, uv * 1.6, m), mud);
	rgh = mix(rgh, 0.55, mud * shore);
	alb = mix(alb, tex2(rock_albedo, uv * 0.6, m), rock);
	nrm = mix(nrm, tex2(rock_normal, uv * 0.6, m), rock);
	rgh = mix(rgh, tex2(rock_rough, uv * 0.6, m).r, rock);

	// Beach and seabed: fine pale sand with wind ripples, darker and glossy where the waves wet it.
	float ax = wpos.x * wpos.x;
	float az = wpos.z * wpos.z;
	float e = pow(ax * ax + az * az, 0.25);
	float sand = smoothstep(coast_r - 330.0, coast_r - 190.0, e + (fbm(wpos.xz * 0.02) - 0.5) * 80.0);
	if (sand > 0.001) {
		float ripple = 0.5 + 0.5 * sin(dot(wpos.xz, vec2(0.9, 0.5)) * 3.0 + fbm(wpos.xz * 0.3) * 6.0);
		vec3 sandc = vec3(0.40, 0.335, 0.235) * (0.82 + 0.26 * fbm(wpos.xz * 0.7)) * (0.9 + 0.2 * fbm(wpos.xz * 0.03 + 7.0)) * (0.95 + 0.05 * ripple);
		vec3 sandn = mix(vec3(0.5, 0.5, 1.0), tex2(mud_normal, uv * 2.0, m), 0.25);
		float sandr = 0.85;
		if (has_extra) {
			// Photographed beach sand (Poly Haven coast_sand_01), warmed a little, with the large ripples on top.
			sandc = tex2(sand_albedo, uv * 1.2, m) * vec3(1.02, 0.97, 0.88) * (0.92 + 0.12 * fbm(wpos.xz * 0.03 + 7.0)) * (0.96 + 0.04 * ripple);
			sandn = tex2(sand_normal, uv * 1.2, m);
			sandr = tex2(sand_rough, uv * 1.2, m).r;
		}
		float wet = 1.0 - smoothstep(water_level - 0.2, water_level + 0.9, wpos.y);
		sandc = mix(sandc, sandc * vec3(0.55, 0.53, 0.5), wet);
		alb = mix(alb, sandc, sand);
		nrm = mix(nrm, sandn, sand);
		rgh = mix(rgh, mix(sandr, 0.3, wet), sand);
		rock *= 1.0 - sand;
	}

	// Roads: asphalt where the mask says so, with a dusty worn edge.
	float road = texture(road_mask, (wpos.xz + world_size * 0.5) / world_size).r;
	vec3 asphalt = texture(road_albedo, wpos.xz * 0.25).rgb;
	alb = mix(alb, mix(alb * 0.8 + vec3(0.05), asphalt, smoothstep(0.35, 0.7, road)), smoothstep(0.02, 0.35, road));
	nrm = mix(nrm, texture(road_normal, wpos.xz * 0.25).rgb, smoothstep(0.35, 0.7, road));
	rgh = mix(rgh, 0.82, road);
	rock *= 1.0 - road;
	// The verge creeps over roads nobody drives: soil and moss in drifts, thicker towards the edges, and long cracks.
	if (road > 0.05) {
		float drift = fbm(wpos.xz * 0.09 + 3.0) * 0.6 + fbm(wpos.xz * 0.55) * 0.4 + (1.0 - smoothstep(0.45, 1.0, road)) * 0.3;
		vec3 earth = mix(vec3(0.13, 0.105, 0.07), vec3(0.08, 0.1, 0.035), smoothstep(0.4, 0.6, fbm(wpos.xz * 0.35 + 9.0)));
		alb = mix(alb, earth * (0.75 + 0.5 * fbm(wpos.xz * 2.5)), smoothstep(0.54, 0.7, drift) * 0.85);
		float line = abs(fbm(wpos.xz * 0.5 + 17.0) - 0.5);
		alb *= 1.0 - 0.55 * (1.0 - smoothstep(0.0, 0.012, line)) * smoothstep(0.5, 0.8, road) * (1.0 - smoothstep(20.0, 60.0, cam_dist));
	}

	// Large-scale tonal variation so fields are not uniformly coloured.
	alb *= 0.80 + 0.26 * fbm(wpos.xz * 0.012 + 20.0);
	ALBEDO = alb;
	NORMAL_MAP = nrm;
	NORMAL_MAP_DEPTH = 1.2;
	ROUGHNESS = clamp(rgh, 0.35, 1.0);
	SPECULAR = 0.3;
}
