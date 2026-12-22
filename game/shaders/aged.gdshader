// Building materials after years without upkeep. World-space triplanar like the textures it replaces, plus the marks
// time leaves on them: uneven fading, rain streaks down the walls, plaster that came off in sheets and shows the
// bricks, dust and lichen on whatever faces up. Everything comes from the world position, so no two walls match.
shader_type spatial;

uniform sampler2D albedo_tex : source_color, hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D normal_tex : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D rough_tex : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D under_tex : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D under_nor : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D noise_tex : hint_default_white, filter_linear_mipmap, repeat_enable;
uniform vec3 tint : source_color = vec3(1.0);
uniform float metres = 2.0;
uniform float metallic = 0.0;
uniform float roughness = 1.0;
uniform float peel = 0.0;      // 1 = plaster that falls off
uniform float filth = 0.0;     // 1 = indoor floor nobody has swept for years
uniform float road = 0.0;      // 1 = asphalt
uniform float streaks = 1.0;   // rain marks on vertical faces

varying vec3 wpos;
varying vec3 wnor;

void vertex() {
	wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	wnor = normalize(MODEL_NORMAL_MATRIX * NORMAL);
}

// Distance to the borders of an irregular mosaic (0 on the border): crack nets.
float cracks(vec2 p) {
	vec2 c = floor(p), f = fract(p);
	float d1 = 8.0, d2 = 8.0;
	for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) {
		vec2 g = vec2(float(x), float(y));
		vec2 h = fract(sin(vec2(dot(c + g, vec2(127.1, 311.7)), dot(c + g, vec2(269.5, 183.3)))) * 43758.5453);
		float d = length(g + h - f);
		if (d < d1) { d2 = d1; d1 = d; } else if (d < d2) d2 = d;
	}
	return d2 - d1;
}

float nz(vec2 p) { return textureLod(noise_tex, p, 0.0).r; }

void fragment() {
	vec3 n = normalize(wnor);
	vec3 w = pow(abs(n), vec3(6.0));
	w /= w.x + w.y + w.z;
	vec2 uvs[3] = { vec2(wpos.z, -wpos.y), vec2(wpos.x, wpos.z), vec2(wpos.x, -wpos.y) };
	vec3 col = vec3(0.0), bump = vec3(0.0);
	float rough = 0.0;
	vec2 dx = dFdx(wpos.xz), dy = dFdy(wpos.xz);
	// Boxes face one axis, so only one or two of the three projections are read.
	for (int i = 0; i < 3; i++) {
		if (w[i] < 0.02) continue;
		vec2 uv = uvs[i] / metres;
		vec2 gx = i == 0 ? vec2(dFdx(wpos.z), -dFdx(wpos.y)) : i == 1 ? dx : vec2(dFdx(wpos.x), -dFdx(wpos.y));
		vec2 gy = i == 0 ? vec2(dFdy(wpos.z), -dFdy(wpos.y)) : i == 1 ? dy : vec2(dFdy(wpos.x), -dFdy(wpos.y));
		col += textureGrad(albedo_tex, uv, gx / metres, gy / metres).rgb * w[i];
		rough += textureGrad(rough_tex, uv, gx / metres, gy / metres).g * w[i];
		vec2 t = textureGrad(normal_tex, uv, gx / metres, gy / metres).xy * 2.0 - 1.0;
		bump += (i == 0 ? vec3(0.0, t.y, t.x) : i == 1 ? vec3(t.x, 0.0, -t.y) : vec3(t.x, t.y, 0.0)) * w[i];
	}
	col *= tint;
	rough *= roughness;

	float wall = 1.0 - smoothstep(0.4, 0.75, abs(n.y));
	float along = abs(n.x) > abs(n.z) ? wpos.z + wpos.x * 0.37 : wpos.x + wpos.z * 0.37;
	vec2 face = mix(wpos.xz, vec2(along, wpos.y), wall);

	// Uneven fading, metres wide and soft, with a finer mottling that never gets strong enough to read as a pattern.
	float broad = nz(face / 23.0 + 0.31), mid = nz(face / 6.7), fine = nz(face / 1.9 + 0.57);
	float tone = mix(0.74, 1.08, smoothstep(0.25, 0.75, broad * 0.6 + mid * 0.4));
	col *= tone * mix(0.94, 1.04, fine);
	float grey = dot(col, vec3(0.3, 0.59, 0.11));
	col = mix(col, vec3(grey) * vec3(1.03, 0.99, 0.92), 0.25 * broad + 0.1);

	// Rain streaks: narrow, long, in some stretches of the wall and not in others.
	if (wall * streaks > 0.01) {
		float s1 = nz(vec2(along * 0.33, wpos.y * 0.012 + 0.2)), s2 = nz(vec2(along * 1.1 + 0.4, wpos.y * 0.03));
		float where_ = smoothstep(0.42, 0.7, nz(vec2(along * 0.045 + 0.13, wpos.y * 0.05)));
		float run = smoothstep(0.5, 0.78, s1 * 0.6 + s2 * 0.4 + 0.08 * (fine - 0.5)) * where_ * wall * streaks;
		col *= mix(vec3(1.0), vec3(0.5, 0.48, 0.42), run * 0.85);
		rough = mix(rough, 1.0, run * 0.5);
	}

	// Fallen plaster.
	if (peel > 0.01 && wall > 0.5) {
		float big = nz(face / 11.0 + 0.77);
		float edge = big * 0.62 + nz(face / 2.9 + 0.11) * 0.26 + nz(face / 0.63) * 0.12;
		float cut = 0.665 - 0.05 * (peel - 1.0);
		float bare = smoothstep(cut, cut + 0.006, edge);
		float lip = smoothstep(cut - 0.02, cut, edge) * (1.0 - bare);
		if (bare > 0.0) {
			vec2 uv = face / 1.25;
			vec3 brick = texture(under_tex, uv * vec2(1.0, -1.0)).rgb * vec3(0.66, 0.68, 0.66) * mix(0.7, 1.05, mid);
			// Shadow of the plaster still standing around the hole.
			brick *= mix(0.45, 1.0, smoothstep(cut, cut + 0.035, edge));
			vec2 t = texture(under_nor, uv * vec2(1.0, -1.0)).xy * 2.0 - 1.0;
			col = mix(col, brick, bare);
			bump = mix(bump, abs(n.x) > abs(n.z) ? vec3(0.0, t.y, t.x) : vec3(t.x, t.y, 0.0), bare);
			rough = mix(rough, 0.95, bare);
		}
		col = mix(col, col * 1.18 + 0.02, lip * 0.7);   // pale broken rim
		// Hairline cracks running out of the damaged areas.
		float c = abs(nz(face / 4.3 + vec2(0.4, 0.9)) - 0.5);
		float crack = (1.0 - smoothstep(0.0, 0.0045, c)) * smoothstep(0.5, 0.62, big);
		col *= 1.0 - 0.55 * crack * (1.0 - bare);
	}

	// Dust and dark lichen on top faces.
	float top = smoothstep(0.6, 0.9, n.y);
	col *= mix(1.0, mix(0.72, 1.02, smoothstep(0.35, 0.65, mid * 0.5 + fine * 0.5)), top);

	if (filth > 0.01 && top > 0.5) {
		float dirt = smoothstep(0.38, 0.68, nz(wpos.xz / 7.0 + 0.3) * 0.6 + nz(wpos.xz / 1.3) * 0.4);
		col = mix(col * 0.8, vec3(0.15, 0.125, 0.09) * mix(0.7, 1.2, fine), (0.22 + 0.6 * dirt) * filth);
		rough = mix(rough, 0.95, dirt * filth);
	}

	// Old asphalt: a net of cracks with dirt in them, blown soil and moss gathering in drifts.
	if (road > 0.5 && top > 0.5) {
		vec2 p = wpos.xz + (vec2(mid, fine) - 0.5) * 1.6;
		float near = 1.0 - smoothstep(25.0, 60.0, -VERTEX.z);
		float worn = smoothstep(0.42, 0.62, nz(wpos.xz / 17.0 + 0.2));
		if (near > 0.0) {
			float net = 1.0 - smoothstep(0.0, 0.035, cracks(p / 1.9));
			float small_net = (1.0 - smoothstep(0.0, 0.07, cracks(p / 0.42))) * smoothstep(0.6, 0.85, worn);
			col *= 1.0 - 0.72 * near * max(net * smoothstep(0.15, 0.5, worn), small_net * 0.8);
		}
		float soil = smoothstep(0.53, 0.66, nz(wpos.xz / 13.0 + 0.61) * 0.62 + nz(wpos.xz / 2.3) * 0.28 + fine * 0.1);
		vec3 earth = mix(vec3(0.13, 0.105, 0.07), vec3(0.075, 0.095, 0.035), smoothstep(0.45, 0.6, nz(wpos.xz / 3.1 + 0.4))) * mix(0.7, 1.25, fine);
		col = mix(col, earth, soil * 0.85);
		rough = mix(rough, 1.0, soil);
	}

	ALBEDO = col;
	ROUGHNESS = clamp(rough, 0.35, 1.0);
	METALLIC = metallic;
	NORMAL = normalize((VIEW_MATRIX * vec4(normalize(n + bump * 0.9), 0.0)).xyz);
}
