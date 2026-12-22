// Car paint left in the open: chalky fading, dust lying on whatever faces up, mud splashed low, rust eating the
// lower edges and spreading in blisters. Uses the model's own coordinates, so it stays put when the vehicle moves.
shader_type spatial;

uniform vec3 paint : source_color = vec3(0.5);
uniform float rust = 0.3;
uniform float dust = 0.5;
uniform sampler2D noise_tex : hint_default_white, filter_linear_mipmap, repeat_enable;

varying vec3 lpos;
varying vec3 lnor;
varying float seed;

void vertex() {
	lpos = VERTEX;
	lnor = NORMAL;
	// Another start in the noise for every wreck standing in the world (whole metres: a moving car changes nothing visible).
	seed = rust > 0.6 ? fract(floor(MODEL_MATRIX[3].x) * 0.137 + floor(MODEL_MATRIX[3].z) * 0.291) : 0.0;
}

float n3(vec3 p, vec3 w) {
	return texture(noise_tex, p.zy + seed).r * w.x + texture(noise_tex, p.xz + seed).r * w.y + texture(noise_tex, p.xy + seed).r * w.z;
}

void fragment() {
	vec3 w = pow(abs(normalize(lnor)), vec3(4.0));
	w /= w.x + w.y + w.z;
	float broad = n3(lpos / 5.0, w), mid = n3(lpos / 1.7, w), fine = n3(lpos / 0.45, w);
	float grey = dot(paint, vec3(0.3, 0.59, 0.11));
	vec3 col = mix(paint, vec3(grey), 0.12 + 0.35 * rust) * mix(0.8, 1.08, mid);
	float rough = mix(0.34, 0.8, clamp(rust * 0.8 + dust * 0.35, 0.0, 1.0));
	float metal = mix(0.45, 0.1, rust);
	float up = smoothstep(0.35, 0.95, normalize(lnor).y);
	float low = 1.0 - smoothstep(0.25, 0.95, lpos.y);
	// Rust, with a stained halo of lifting paint round it.
	float r = broad * 0.68 + mid * 0.24 + fine * 0.08 + low * 0.08 + up * 0.03;
	float cut = mix(0.84, 0.56, rust);
	float bare = smoothstep(cut, cut + 0.02, r), halo = smoothstep(cut - 0.09, cut, r);
	vec3 rc = mix(vec3(0.13, 0.055, 0.03), vec3(0.2, 0.09, 0.04), smoothstep(0.35, 0.65, fine)) * mix(0.8, 1.2, mid);
	col = mix(col, col * vec3(0.75, 0.6, 0.48), halo * 0.8);
	col = mix(col, rc, bare);
	rough = mix(rough, 0.95, bare);
	metal = mix(metal, 0.0, bare);
	// Dust and mud.
	float d = clamp(up * (0.45 + 0.7 * mid) + low * (0.35 + 0.6 * fine), 0.0, 1.0) * dust;
	col = mix(col, vec3(0.27, 0.235, 0.18), d * 0.75);
	rough = mix(rough, 0.95, d);
	metal *= 1.0 - d;
	ALBEDO = col;
	ROUGHNESS = rough;
	METALLIC = metal;
	CLEARCOAT = (1.0 - rust) * (1.0 - d) * 0.6 * (1.0 - bare);
	CLEARCOAT_ROUGHNESS = 0.25;
}
