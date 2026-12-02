shader_type spatial;

// Procedural terrain material: grass/dirt/rock blend by slope, height and noise (no texture assets needed).
uniform vec3 grass_a : source_color = vec3(0.19, 0.23, 0.11);
uniform vec3 grass_b : source_color = vec3(0.29, 0.29, 0.15);
uniform vec3 dry_grass : source_color = vec3(0.36, 0.33, 0.20);
uniform vec3 dirt : source_color = vec3(0.27, 0.22, 0.16);
uniform vec3 rock : source_color = vec3(0.34, 0.33, 0.31);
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
	for (int i = 0; i < 5; i++) { v += a * vnoise(p); p *= 2.03; a *= 0.5; }
	return v;
}

void vertex() {
	wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	wnorm = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
}

void fragment() {
	float large = fbm(wpos.xz * 0.025);
	float medium = fbm(wpos.xz * 0.11);
	float fine = fbm(wpos.xz * 1.3);
	vec3 g = mix(grass_a, grass_b, medium);
	g = mix(g, dry_grass, smoothstep(0.55, 0.75, large));
	g *= 0.82 + 0.36 * fine;
	float slope = 1.0 - clamp(wnorm.y, 0.0, 1.0);
	vec3 c = mix(g, dirt * (0.85 + 0.3 * fine), smoothstep(0.58, 0.72, fbm(wpos.xz * 0.045 + 13.0)));
	c = mix(c, rock * (0.75 + 0.5 * fine), smoothstep(0.22, 0.40, slope));
	float shore = 1.0 - smoothstep(water_level - 0.2, water_level + 1.2, wpos.y);
	c = mix(c, dirt * 0.55, shore);
	ALBEDO = c;
	ROUGHNESS = mix(0.95, 0.6, shore);
	SPECULAR = 0.25;
}
