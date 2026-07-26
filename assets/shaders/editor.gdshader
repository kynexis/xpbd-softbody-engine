shader_type canvas_item;

// NEW: A scale factor to control the size of the hexagon.
// A larger value makes the hexagon smaller. 2.5 is a good starting point.
uniform float scale = 2.5;
uniform vec2 node_size;

float hex_distance(vec2 p) {
    p = abs(p);
    return max(p.x * 0.866025 + p.y * 0.5, p.y);
}

void fragment() {

	COLOR = vec4(0.125, 0.125, 0.125, 1.0);
    vec2 centered_uv = UV - vec2(0.5);

    if (node_size.y > 0.0) {
        centered_uv.x *= node_size.x / node_size.y;
    }

    centered_uv *= scale;

    float hex_dist = hex_distance(centered_uv);

    COLOR.a = smoothstep(0.45, 0.455, hex_dist);
}