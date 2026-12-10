shader_type spatial;
render_mode blend_mix, depth_draw_always, cull_disabled, specular_schlick_ggx, shadows_disabled;

// Sea around the island and the lakes (one plane at the water level). Swell and chop come from summed travelling
// waves turned into a normal; colour by the water's thickness over the bottom; foam where the waves break on the
// beach. Calm water inland (lakes), rolling swell at sea.
uniform sampler2D depth_tex : hint_depth_texture, filter_linear;
uniform sampler2D screen_tex : hint_screen_texture, filter_linear_mipmap;
uniform float coast_r = 3064.0;
uniform vec3 deep_color : source_color = vec3(0.015, 0.085, 0.12);
uniform vec3 mid_color : source_color = vec3(0.015, 0.1, 0.13);
uniform vec3 shallow_color : source_color = vec3(0.05, 0.26, 0.25);
uniform vec3 lake_color : source_color = vec3(0.05, 0.10, 0.08);

// Near the camera a dense patch really moves with the waves; the far plane is cut away under it.
uniform bool displaced = false;
uniform vec3 patch_center = vec3(0.0);
uniform float patch_r = 280.0;
// The waves' clock, set by the game (World/Waves.cs runs the same waves on the CPU for swimmers).
uniform float wave_time = 0.0;

varying vec3 wpos;

// Sine-free hash: stays precise at the map's large coordinates (sin() of huge arguments turned into blocky squares).
float hash(vec2 p) { vec3 p3 = fract(vec3(p.xyx) * 0.1031); p3 += dot(p3, p3.yzx + 33.33); return fract((p3.x + p3.y) * p3.z); }
float vnoise(vec2 p) {
	vec2 i = floor(p);
	vec2 f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), f.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), f.x), f.y);
}

// Surface height: long swell rolling towards the shore, crossing chop, and fine ripples.
float wave(vec2 p, float t, float sea, vec2 toShore) {
	float h = 0.0;
	// Swell: crests parallel to the coast, travelling towards it.
	float along = dot(p, toShore);
	h += sea * 0.45 * sin(along * 0.09 - t * 0.9 + vnoise(p * 0.004) * 6.0);
	h += sea * 0.22 * sin(along * 0.17 - t * 1.3 + vnoise(p * 0.01 + 3.0) * 4.0);
	// Chop from a few other directions.
	h += (0.05 + 0.12 * sea) * sin(dot(p, vec2(0.31, 0.12)) - t * 1.9);
	h += (0.04 + 0.10 * sea) * sin(dot(p, vec2(-0.17, 0.36)) - t * 2.3);
	h += (0.03 + 0.06 * sea) * sin(dot(p, vec2(0.52, -0.41)) - t * 3.1);
	// Ripples.
	// Wind gusts: patches of rougher water drifting across.
	float gust = vnoise(p * 0.02 + vec2(t * 0.05, t * 0.03));
	h += (0.03 + 0.05 * gust) * sin(dot(p, vec2(0.83, 0.55)) * 1.7 - t * 3.7 + vnoise(p * 0.3) * 3.0);
	h += (0.02 + 0.04 * gust) * sin(dot(p, vec2(-0.64, 0.77)) * 2.3 - t * 4.3 + vnoise(p * 0.4 + 7.0) * 3.0);
	h += 0.025 * (vnoise(p * 1.3 + vec2(t * 0.6, t * 0.4)) + vnoise(p * 2.1 - vec2(t * 0.5, -t * 0.7)));
	return h;
}

void vertex() {
	wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	if (displaced) {
		vec2 p = wpos.xz;
		float ax = p.x * p.x;
		float az = p.y * p.y;
		float e = pow(ax * ax + az * az, 0.25);
		float sea = smoothstep(coast_r - 450.0, coast_r + 40.0, e);
		vec2 g = vec2(sign(p.x) * ax * abs(p.x), sign(p.y) * az * abs(p.y));
		vec2 toShore = -normalize(g + vec2(1e-6));
		float fade = 1.0 - smoothstep(patch_r * 0.6, patch_r * 0.95, length(p - patch_center.xz));
		float h = wave(p, wave_time, sea, toShore) * fade;
		VERTEX.y += h;
		wpos.y += h;
	}
}

void fragment() {
	vec2 p = wpos.xz;
	if (!displaced && length(p - patch_center.xz) < patch_r - 3.0) discard;
	float ax = p.x * p.x;
	float az = p.y * p.y;
	float e = pow(ax * ax + az * az, 0.25);
	float sea = smoothstep(coast_r - 450.0, coast_r + 40.0, e);
	// Towards the shore: the gradient of the rounded-square norm, pointing inwards.
	vec2 g = vec2(sign(p.x) * ax * abs(p.x), sign(p.y) * az * abs(p.y));
	vec2 toShore = -normalize(g + vec2(1e-6));
	float t = wave_time;

	// Normal from finite differences (fade the detail with distance to avoid shimmering).
	float dist = length(VERTEX);
	float eps = 0.25 + dist * 0.004;
	float h0 = wave(p, t, sea, toShore);
	float hx = wave(p + vec2(eps, 0.0), t, sea, toShore);
	float hz = wave(p + vec2(0.0, eps), t, sea, toShore);
	float flat_k = 1.0 - smoothstep(150.0, 1200.0, dist) * 0.75;
	vec3 n = normalize(vec3(-(hx - h0) / eps * flat_k, 1.0, -(hz - h0) / eps * flat_k));
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	// Water thickness along the view ray (bottom depth minus surface depth).
	float d = texture(depth_tex, SCREEN_UV).r;
	vec4 v = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, d, 1.0);
	v.xyz /= v.w;
	// Vertical depth of the water column under this point (not along the view ray: that read as foam right under the camera).
	vec3 bottom = (INV_VIEW_MATRIX * vec4(v.xyz, 1.0)).xyz;
	float thick = max(0.0, wpos.y - bottom.y);
	float deepK = 1.0 - exp(-thick * 0.35);

	vec3 col = mix(shallow_color, mid_color, smoothstep(0.0, 0.5, deepK));
	col = mix(col, deep_color, smoothstep(0.5, 1.0, deepK));
	col = mix(lake_color * (0.8 + 0.4 * deepK), col, sea);
	// Crests a touch lighter (light through the wave).
	col += vec3(0.02, 0.05, 0.05) * clamp(h0, 0.0, 1.0) * sea;

	// Foam: a lacy band on the waterline everywhere, and breaking waves running up the beach at sea.
	float lace = smoothstep(0.45, 0.8, vnoise(p * 0.9 + vec2(t * 0.3, 0.0)) * 0.6 + vnoise(p * 3.1 - vec2(0.0, t * 0.4)) * 0.4);
	float edge = 1.0 - smoothstep(0.0, 0.5 + 0.6 * sea, thick);
	float along = dot(p, toShore);
	float breaker = smoothstep(0.72, 0.98, sin(along * 0.09 - t * 0.9 + vnoise(p * 0.004) * 6.0)) * (1.0 - smoothstep(0.3, 3.0, thick)) * sea;
	// Right by the camera the "thin water" is a swimmer's own hands or something just under the surface, not a
	// beach: no foam there.
	float foam = clamp(edge * lace + breaker * (0.5 + 0.5 * lace), 0.0, 1.0) * smoothstep(3.0, 12.0, dist);

	// Refraction: the bottom seen through the surface, bent by the waves and absorbed with depth (red goes first,
	// then green), so the shallows read turquoise over sand and the open water deepens to blue.
	vec2 ruv = SCREEN_UV + n.xz * 0.035 * clamp(thick, 0.0, 1.5) * (1.0 - smoothstep(60.0, 400.0, dist));
	float rd = texture(depth_tex, ruv).r;
	vec4 rv = INV_PROJECTION_MATRIX * vec4(ruv * 2.0 - 1.0, rd, 1.0);
	rv.xyz /= rv.w;
	if (rv.z > VERTEX.z) ruv = SCREEN_UV;   // the offset sample is in front of the water: no bend there
	vec3 under = textureLod(screen_tex, ruv, 0.0).rgb;
	vec3 absorb = exp(-thick * vec3(0.55, 0.16, 0.12) * mix(1.6, 1.0, sea));
	if (d <= 0.000001) absorb = vec3(0.0);
	// Fresnel: look across the water and it mirrors the sky, look down and you see in.
	float fres = pow(1.0 - clamp(dot(n, normalize(CAMERA_POSITION_WORLD - wpos)), 0.0, 1.0), 4.0);
	float k = clamp(fres * 0.8 + deepK * 0.35, 0.0, 1.0);
	// The bottom is already lit in the screen image: it goes out as emission, the water body as albedo.
	EMISSION = under * absorb * (1.0 - k) * (1.0 - foam);
	vec3 body = col * mix(1.0 - absorb, vec3(1.0), k);
	ALBEDO = mix(body, vec3(0.88, 0.9, 0.9), foam);
	ROUGHNESS = mix(0.04, 0.7, foam);
	METALLIC = 0.0;
	SPECULAR = 0.32;
	ALPHA = 1.0;
}
