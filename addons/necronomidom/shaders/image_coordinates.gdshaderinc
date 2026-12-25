instance uniform vec4 image_raster_rect : instance_index(0);
instance uniform vec4 image_source_rect : instance_index(1);
varying flat vec2 image_device_adjugate_x;
varying flat vec2 image_device_adjugate_y;
varying flat vec2 image_device_origin;
varying flat float image_device_determinant;

// a * b + c without rounding the product first.
#if CURRENT_RENDERER == RENDERER_COMPATIBILITY
// Compatibility has no fma(). Clearing the low 12 mantissa bits splits each factor into halves whose products are
// exact, which recovers the product's rounding error; a second compensation recovers the sum's. Splitting by bits
// rather than by arithmetic leaves the compiler nothing to simplify away.
vec2 image_multiply_add(vec2 a, vec2 b, vec2 c) {
    vec2 a_high = uintBitsToFloat(floatBitsToUint(a) & uvec2(0xFFFFF000u));
    vec2 b_high = uintBitsToFloat(floatBitsToUint(b) & uvec2(0xFFFFF000u));
    vec2 a_low = a - a_high;
    vec2 b_low = b - b_high;
    vec2 product = a * b;
    vec2 product_error = ((a_high * b_high - product) + a_high * b_low + a_low * b_high) + a_low * b_low;
    vec2 sum = product + c;
    vec2 addend = sum - product;
    vec2 sum_error = (product - (sum - addend)) + (c - addend);
    return sum + (sum_error + product_error);
}
#else
vec2 image_multiply_add(vec2 a, vec2 b, vec2 c) {
    return fma(a, b, c);
}
#endif

vec2 image_source_center(vec2 device_center) {
    vec2 relative = device_center - image_device_origin;
    // Defer inverse division until it can be combined with the actual raster/source normalization.
    vec2 numerator = vec2(dot(image_device_adjugate_x, relative), dot(image_device_adjugate_y, relative))
        - image_raster_rect.xy * image_device_determinant;
    vec2 denominator = image_raster_rect.zw * image_device_determinant;
    vec2 scale = image_source_rect.zw / denominator;
    // Correct hardware reciprocal rounding using its arithmetic residual, not a coordinate epsilon or tie snap.
    scale += image_multiply_add(-scale, denominator, image_source_rect.zw) / denominator;
    return image_multiply_add(numerator, scale, image_source_rect.xy - vec2(0.5));
}
