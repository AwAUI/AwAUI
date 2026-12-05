#version 450
#include "quad_common.glsl"

// Specialized fragment shader for filter passes (color matrix, separable downsample, Gaussian blur, upsample, drop shadow).
void main() {
    QuadInstance q = instances[inInstance];
    vec2 p = gl_FragCoord.xy + u.target.xy;
    ivec2 ip = ivec2(floor(p));
    outColor = filterPass(q, p, ip);
}
