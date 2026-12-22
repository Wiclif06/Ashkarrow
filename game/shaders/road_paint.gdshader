// Road markings worn away by tyres, sun and dirt: what is left is broken, faded and grey.
shader_type spatial;

uniform sampler2D noise_tex : hint_default_white, filter_linear_mipmap, repeat_enable;
varying vec3 wpos;

void vertex() { wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }

void fragment() {
	float big = texture(noise_tex, wpos.xz / 31.0).r, mid = texture(noise_tex, wpos.xz / 5.0).r, fine = texture(noise_tex, wpos.xz / 0.8).r;
	float left = mid * 0.4 + fine * 0.6 + (0.5 - big) * 0.35;
	if (left > 0.535) discard;
	ALBEDO = vec3(0.4, 0.385, 0.345) * mix(0.6, 1.05, 1.0 - mid) * mix(1.0, 0.7, smoothstep(0.46, 0.535, left));
	ROUGHNESS = 0.92;
	SPECULAR = 0.25;
}
