#version 450
#define PERSPECTIVE_QUAD
#include "quad_common.glsl"

struct TriangleMeshInstance {
    vec4 v0;
    vec4 v1;
    vec4 v2;
    vec4 c0;
    vec4 c1;
    vec4 c2;
    vec4 texClamp;
    vec4 clip;
    vec4 params;
};

layout(std430, set = 0, binding = 0) readonly buffer TriangleMeshInstanceBuffer {
    TriangleMeshInstance tInstances[];
};

layout(location = 0) flat in uint inInstance;
layout(location = 1) in vec4 inColor;
layout(location = 2) in vec2 inUv;

void main() {
    TriangleMeshInstance t = tInstances[inInstance];
    vec2 p = gl_FragCoord.xy + u.target.xy;
    ivec2 ip = ivec2(floor(p));

    uint flags = uint(t.params.z + 0.5);
    vec4 src = inColor;
    if ((flags & 1u) != 0u) {
        vec2 lo = t.texClamp.xy;
        vec2 hi = t.texClamp.zw;
        vec4 texel;
        if ((flags & 2u) == 0u) {
            texel = texelFetch(uLutTex, ivec2(clamp(floor(inUv), lo, hi)), 0);
        } else {
            vec2 f = inUv - 0.5;
            vec2 i0 = floor(f);
            vec2 frac = clamp(f - i0, vec2(0.0), vec2(1.0));
            ivec2 a = ivec2(clamp(i0, lo, hi));
            ivec2 b = ivec2(clamp(i0 + 1.0, lo, hi));
            vec4 c00 = texelFetch(uLutTex, ivec2(a.x, a.y), 0);
            vec4 c10 = texelFetch(uLutTex, ivec2(b.x, a.y), 0);
            vec4 c01 = texelFetch(uLutTex, ivec2(a.x, b.y), 0);
            vec4 c11 = texelFetch(uLutTex, ivec2(b.x, b.y), 0);
            vec4 top = c00 + (c10 - c00) * frac.x;
            vec4 bottom = c01 + (c11 - c01) * frac.x;
            texel = top + (bottom - top) * frac.y;
        }
        src *= texel;
    }
    src = clamp(src, vec4(0.0), vec4(1.0));

    float cov = applyClipMask(t.clip, p, ip, t.params.x);
    uint blend = uint(t.params.y + 0.5);
    if (blend == 0u) {
        outColor = src * cov;
        return;
    }
    vec4 d = texelFetch(uDstTex, ip - ivec2(u.dst.xy), 0);
    vec4 r = blendModes(src, d, blend - 1u);
    outColor = d + (r - d) * cov;
}
