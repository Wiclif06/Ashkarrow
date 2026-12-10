shader_type canvas_item;
// Thermal night-vision goggles: the scene amplified into bright phosphor green with grain, scan lines and a
// vignette; warm bodies (drawn hot red/yellow by thermal_body.gdshader) keep their colour.
uniform sampler2D screen : hint_screen_texture, filter_linear;
uniform float gain = 5.0;
uniform float time_seed = 0.0;

float hash(vec2 p) { return fract(sin(dot(p, vec2(12.9898, 78.233)) + time_seed) * 43758.5453); }

void fragment() {
	vec3 c = texture(screen, SCREEN_UV).rgb;
	// Warm bodies are drawn flat, fully saturated red to yellow (thermal_body): red channel at the top, blue well below.
	bool hot = c.r > 0.93 && c.r - c.b > 0.45 && c.g < c.r + 0.02;
	float lum = dot(c, vec3(0.3, 0.59, 0.11));
	float amp = 1.0 - exp(-lum * gain * 2.2);          // amplify the dark, keep the bright from clipping hard
	amp = amp * 0.92 + 0.08;
	vec3 green = vec3(0.35, 1.0, 0.45) * amp + vec3(0.05, 0.12, 0.05);
	float grain = (hash(SCREEN_UV * 900.0) - 0.5) * 0.12;
	float scan = 0.96 + 0.04 * sin(SCREEN_UV.y * 900.0);
	vec2 d = SCREEN_UV - 0.5;
	float vig = smoothstep(0.75, 0.32, length(d * vec2(1.5, 1.0)));
	vec3 heat = mix(vec3(1.0, 0.2, 0.0), vec3(1.0, 0.95, 0.35), clamp(c.g / max(c.r, 0.01), 0.0, 1.0));
	vec3 col = hot ? heat : green * scan + grain;
	COLOR = vec4(col * vig, 1.0);
}
