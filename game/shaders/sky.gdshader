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

void sky() {
	vec3 d = EYEDIR;
	// Keep the horizon above the terrain line: lift the lower hemisphere to the horizon colour of the photo.
	vec3 dd = normalize(vec3(d.x, max(d.y, 0.02), d.z));
	vec3 clear = pano(clear_sky, dd, rot_clear);
	vec3 dusk = pano(dusk_sky, dd, rot_dusk);
	vec3 over = pano(overcast_sky, dd, 0.0);
	vec3 col = mix(clear, dusk, w_dusk);
	col = mix(col, over, w_overcast) * energy;
	// Stars: a fixed field of tiny points, only in the upper sky, fading with clouds.
	if (stars > 0.001 && d.y > 0.0) {
		vec3 cell = floor(d * 380.0);
		float h = hash(cell);
		float star = step(0.9965, h) * smoothstep(0.0, 0.25, d.y) * (0.5 + 0.5 * sin(TIME * (1.0 + h * 3.0) + h * 40.0));
		col += vec3(0.9, 0.93, 1.0) * star * stars * (1.0 - w_overcast) * 1.6;
	}
	col += night_color * (1.0 - clamp(energy * 4.0, 0.0, 1.0)) * smoothstep(-0.1, 0.4, d.y);
	COLOR = col;
}
