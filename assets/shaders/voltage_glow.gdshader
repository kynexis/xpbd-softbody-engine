shader_type canvas_item;

render_mode blend_add;

// This uniform will be controlled from C# to set the effect's brightness.
uniform float voltage_intensity : hint_range(0.0, 1.0) = 0.0;

// A simple, fast random function for generating noise.
float random(vec2 uv) {
    return fract(sin(dot(uv, vec2(12.9898, 78.233))) * 43758.5453);
}

// A noise function that creates procedural "splotches".
float noise(vec2 uv) {
    vec2 i = floor(uv);
    vec2 f = fract(uv);
    float a = random(i);
    float b = random(i + vec2(1.0, 0.0));
    float c = random(i + vec2(0.0, 1.0));
    float d = random(i + vec2(1.0, 1.0));
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(a, b, u.x) + (c - a) * u.y * (1.0 - u.x) + (d - b) * u.y * u.x;
}

void fragment() {
    // 1. Calculate distance from the center to create a circular mask.
    float dist = distance(UV, vec2(0.5));
    // Smooth the edge to prevent aliasing.
    float circle_mask = 1.0 - smoothstep(0.48, 0.5, dist);

    // If we're outside the circle, make the pixel transparent.
    if (circle_mask < 0.01) {
        discard;
    }

    // 2. Create the animated noise pattern.
    // We scale the UV coordinates and add time to make the noise scroll and warp.
    vec2 noise_uv = UV * 15.0; // Controls the size/density of the motes
    noise_uv.y += TIME * 0.5; // Controls the upward drift speed
    float noise_value = noise(noise_uv);

    // 3. Create the final color.
    // The base color is an energetic yellow.
    vec4 glow_color = vec4(1.0, 1.0, 0.6, 1.0);

    // 4. Combine everything.
    // We use `step` to create hard-edged motes from the smooth noise.
    // The threshold is animated with time to make the motes "shimmer".
    float shimmer_threshold = 0.6 + (sin(TIME * 5.0) * 0.1);
    float motes = step(shimmer_threshold, noise_value);

    // The final color's alpha is the combination of the circle mask, the motes pattern,
    // and the intensity controlled from our C# code.
    COLOR = glow_color;
    COLOR.a = circle_mask * motes * voltage_intensity;
}