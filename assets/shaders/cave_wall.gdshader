shader_type canvas_item;

uniform sampler2D sdf_texture : repeat_disable, filter_linear;
uniform float wall_threshold : hint_range(-10.0, 10.0) = 0.0;

// Crisp border line vs soft outer aura controls
uniform float rim_thickness : hint_range(0.05, 2.0) = 0.4; // Sharp inner rim line
uniform float glow_width : hint_range(0.1, 5.0) = 1.2;     // Subtle outer lava glow

uniform vec4 wall_color : source_color = vec4(0.08, 0.07, 0.10, 1.0);       // Dark rock fill
uniform vec4 rim_color_inner : source_color = vec4(1.0, 0.45, 0.05, 1.0);  // Hot bright orange
uniform vec4 rim_color_outer : source_color = vec4(0.8, 0.05, 0.0, 0.5);   // Fading red glow

void fragment() {
    float dist = texture(sdf_texture, UV).r;
    
    // 1-pixel screen-space anti-aliased sharp wall edge
    float aa_width = max(fwidth(dist) * 0.75, 0.01);
    float wall_alpha = 1.0 - smoothstep(wall_threshold - aa_width, wall_threshold + aa_width, dist);
    
    // Distance from the wall boundary
    float abs_dist = abs(dist - wall_threshold);
    
    // Tight crisp rim line
    float sharp_rim = 1.0 - smoothstep(0.0, rim_thickness, abs_dist);
    // Soft outer glow backdrop
    float soft_glow = 1.0 - smoothstep(0.0, glow_width, abs_dist);
    
    // Combine sharp rim line with soft background glow
    vec4 rim_col = mix(rim_color_outer, rim_color_inner, sharp_rim);
    vec4 final_color = mix(wall_color, rim_col, max(sharp_rim, soft_glow * 0.6));
    
    // Composite: Solid wall interior + glowing border
    float total_alpha = max(wall_alpha, soft_glow * rim_color_inner.a);
    
    COLOR = vec4(final_color.rgb, total_alpha);
}