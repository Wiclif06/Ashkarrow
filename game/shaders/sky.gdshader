// Real sky: three Poly Haven HDRI panoramas (clear with clouds, sunset, overcast) blended by weather and hour,
// rotated so the photographed sun sits where the game's sun is, with stars that come out at night.
shader_type sky;

uniform sampler2D clear_sky : source_color, filter_linear, repeat_enable, hint_default_black;
uniform sampler2D dusk_sky : source_color, filter_linear, repeat_enable, hint_default_black;
uniform sampler2D overcast_sky : source_color, filter_linear, repeat_enable, hint_default_black;
uniform float w_dusk = 0.0;
uniform float w_overcast = 0.0;
uniform float energy = 1.0;
uniform float rot_clear = 0.0;
uniform float rot_dusk = 0.0;
uniform float stars = 0.0;
uniform vec3 night_color = vec3(0.012, 0.016, 0.03);
uniform vec3 moon_dir = vec3(0.3, 0.8, -0.5);

vec3 pano(sampler2D tex, vec3 d, float rot) {
	float c = cos(rot), s = sin(rot);
	vec3 r = vec3(c * d.x - s * d.z, d.y, s * d.x + c * d.z);
	vec2 uv = vec2(atan(r.x, -r.z) / (2.0 * PI) + 0.5, acos(clamp(r.y, -1.0, 1.0)) / PI);
	return texture(tex, uv).rgb;
}

float hash(vec3 p) {
	p = fract(p * 0.3183099 + 0.1);
	p *= 17.0;
	return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float noise(vec3 p) {
	vec3 i = floor(p), f = fract(p);
	f = f * f * (3.0 - 2.0 * f);
	return mix(mix(mix(hash(i), hash(i + vec3(1, 0, 0)), f.x), mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), f.x), f.y),
		mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), f.x), mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
}

float fbm(vec3 p) {
	float s = 0.0, a = 0.5;
	for (int i = 0; i < 5; i++) { s += a * noise(p); p = p * 2.03 + 7.1; a *= 0.5; }
	return s;
}

// One layer of round stars: each cell of a cube-mapped grid may hold one, at a random spot, with its own size and tint.
vec3 star_layer(vec3 d, float cells, float chance, float size) {
	vec3 a = abs(d);
	float m = max(a.x, max(a.y, a.z));
	vec3 q = d / m;
	float face = a.x == m ? (d.x > 0.0 ? 1.0 : 2.0) : a.y == m ? (d.y > 0.0 ? 3.0 : 4.0) : (d.z > 0.0 ? 5.0 : 6.0);
	vec2 uv = (a.x == m ? q.yz : a.y == m ? q.xz : q.xy) * cells;
	vec2 c = floor(uv);
	float h = hash(vec3(c + 400.0, face * 13.7));
	if (h > chance) return vec3(0.0);
	float h2 = hash(vec3(c.yx + 91.0, face * 3.1)), h3 = hash(vec3(c + 713.0, face * 7.9));
	vec2 at = c + 0.25 + 0.5 * vec2(h2, h3);
	float mag = pow(hash(vec3(c + 57.0, face)), 5.0);
	float r = length(uv - at) / (size * (0.7 + 0.8 * mag));
	float twinkle = 0.8 + 0.2 * sin(TIME * (1.5 + h2 * 4.0) + h3 * 40.0);
	return mix(vec3(1.0, 0.82, 0.64), vec3(0.72, 0.84, 1.0), h2) * exp(-r * r * 3.0) * (0.3 + 3.0 * mag) * twinkle;
}

void sky() {
	vec3 d = EYEDIR;
	// Keep the horizon above the terrain line: lift the lower hemisphere to the horizon colour of the photo.
	vec3 dd = normalize(vec3(d.x, max(d.y, 0.02), d.z));
	vec3 clear = pano(clear_sky, dd, rot_clear);
	vec3 dusk = pano(dusk_sky, dd, rot_dusk);
	vec3 over = pano(overcast_sky, dd, 0.0);
	vec3 col = mix(clear, dusk, w_dusk);
	col = mix(col, over, w_overcast) * energy;
	// Night: round stars of many brightnesses, the Milky Way and a moon with its seas and halo, behind the clouds.
	if (stars > 0.001 && d.y > 0.0 && !AT_CUBEMAP_PASS) {
		float open = stars * (1.0 - w_overcast) * smoothstep(0.0, 0.3, d.y);
		// The clouds of the photo hide them.
		float cloud = smoothstep(0.25, 0.75, dot(clear, vec3(0.333))) * 0.75;
		open *= 1.0 - cloud;
		float moon_glare = 1.0 - 0.7 * smoothstep(0.75, 1.0, dot(d, moon_dir));
		vec3 field = star_layer(d, 70.0, 0.22, 0.075) + star_layer(d.zxy, 150.0, 0.16, 0.12) * 0.55;
		vec3 band_axis = normalize(vec3(0.55, 0.35, 0.76));
		float off = dot(d, band_axis);
		float band = exp(-off * off * 16.0);
		if (band > 0.02) {
			float dust = fbm(d * 5.0 + 3.0), fine = fbm(d * 17.0);
			float lane = smoothstep(0.42, 0.62, fbm(d * 7.0 + 11.0)) * exp(-off * off * 60.0);
			vec3 glow = mix(vec3(0.42, 0.5, 0.75), vec3(0.8, 0.68, 0.58), smoothstep(0.35, 0.7, dust));
			field += glow * band * dust * (0.35 + fine) * (1.0 - 0.8 * lane) * 0.2;
			field += star_layer(d.yzx, 260.0, 0.3 * band, 0.17) * 0.3;
		}
		col += field * open * moon_glare;
		// Moon, a little larger than life.
		float md = dot(d, moon_dir);
		float ang = acos(clamp(md, -1.0, 1.0));
		float rad = 0.0145;
		vec3 mx = normalize(cross(moon_dir, vec3(0.0, 1.0, 0.0)));
		vec3 my = cross(mx, moon_dir);
		vec2 mp = vec2(dot(d, mx), dot(d, my)) / rad;
		float disc = smoothstep(1.0, 0.94, ang / rad);
		float veil = stars * (1.0 - w_overcast) * (1.0 - cloud * 0.6);
		if (disc > 0.0) {
			vec3 n = vec3(mp, sqrt(max(0.0, 1.0 - dot(mp, mp))));
			float seas = smoothstep(0.4, 0.62, fbm(n * 1.9 + 4.0));
			float craters = fbm(n * 9.0);
			float lit = smoothstep(-0.15, 0.35, dot(n, normalize(vec3(0.55, 0.25, 0.75))));
			vec3 face = vec3(1.0, 0.97, 0.9) * (0.75 + 0.45 * craters) * mix(1.0, 0.5, seas) * (0.03 + 0.97 * lit);
			col = mix(col, face * 5.0, disc * veil);
		}
		col += vec3(0.5, 0.6, 0.85) * (0.16 * exp(-ang * 16.0) + 0.035 * exp(-ang * 3.5)) * veil * (1.0 - disc);
	}
	col += night_color * (1.0 - clamp(energy * 4.0, 0.0, 1.0)) * mix(1.7, 1.0, smoothstep(0.0, 0.35, d.y));
	COLOR = col;
}
