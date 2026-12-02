shader_type spatial;
render_mode cull_disabled, depth_draw_always;

// Chain-link mesh drawn procedurally (the scanned wire texture ships as JPG, without the alpha it needs).
uniform vec3 wire_color : source_color = vec3(0.46, 0.47, 0.48);
uniform float cell = 0.055;     // diamond size in metres

varying vec3 lpos;
varying float dist;

void vertex() {
	lpos = VERTEX;
	dist = length((MODELVIEW_MATRIX * vec4(VERTEX, 1.0)).xyz);
}

void fragment() {
	vec2 p = lpos.xy / cell;
	vec2 d = vec2(p.x + p.y, p.x - p.y);
	vec2 f = abs(fract(d) - 0.5);
	float wire = smoothstep(0.38, 0.45, max(f.x, f.y));
	// Far away the individual wires alias; fade to a light, even screen-door look instead.
	float far = smoothstep(8.0, 35.0, dist);
	ALPHA = mix(wire, 0.32, far);
	ALPHA_SCISSOR_THRESHOLD = 0.3;
	ALBEDO = wire_color;
	METALLIC = 0.75;
	ROUGHNESS = 0.45;
}
