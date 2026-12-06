#version 450
#define PERSPECTIVE_QUAD
#include "quad_common.glsl"

struct PerspectiveQuadInstance {
    vec4 v0;
    vec4 v1;
    vec4 v2;
    vec4 v3;
    vec4 vCoord;
    vec4 texClamp;
    vec4 clip;
    vec4 params;
};

layout(std430, set = 0, binding = 0) readonly buffer PerspectiveInstanceBuffer {
    PerspectiveQuadInstance pInstances[];
};

layout(location = 0) flat in uint inInstance;
layout(location = 1) in vec2 inUv;
layout(location = 2) in vec2 inEdge;

void main() {
    PerspectiveQuadInstance q = pInstances[inInstance];
    vec2 p = gl_FragCoord.xy + u.target.xy;
    ivec2 ip = ivec2(floor(p));

    vec2 lo = q.texClamp.xy;
    vec2 hi = q.texClamp.zw;
    uint flags = uint(q.params.z + 0.5);
    vec4 src;
    if ((flags & 1u) == 0u) {
        src = texelFetch(uCoverageTex, ivec2(clamp(floor(inUv), lo, hi)), 0);
    } else {
        vec2 f = inUv - 0.5;
        vec2 i0 = floor(f);
        vec2 t = clamp(f - i0, vec2(0.0), vec2(1.0));
        ivec2 a = ivec2(clamp(i0, lo, hi));
        ivec2 b = ivec2(clamp(i0 + 1.0, lo, hi));
        vec4 c00 = texelFetch(uCoverageTex, ivec2(a.x, a.y), 0);
        vec4 c10 = texelFetch(uCoverageTex, ivec2(b.x, a.y), 0);
        vec4 c01 = texelFetch(uCoverageTex, ivec2(a.x, b.y), 0);
        vec4 c11 = texelFetch(uCoverageTex, ivec2(b.x, b.y), 0);
        vec4 top = c00 + (c10 - c00) * t.x;
        vec4 bottom = c01 + (c11 - c01) * t.x;
        src = top + (bottom - top) * t.y;
    }
    if ((flags & 2u) != 0u) {
        src.rgb *= src.a;
    }

    float cov = q.params.x;
    if (q.params.w != 0.0) {
        vec2 edgeDist = min(inEdge, 1.0 - inEdge);
        vec2 fw = max(fwidth(inEdge), vec2(1e-6));
        vec2 ea = clamp(edgeDist / fw + 0.5, vec2(0.0), vec2(1.0));
        cov *= ea.x * ea.y;
    }
    cov = applyClipMask(q.clip, p, ip, cov);

    uint blend = uint(q.params.y + 0.5);
    if (blend == 0u) {
        outColor = src * cov;
        return;
    }
    vec4 d = texelFetch(uDstTex, ip - ivec2(u.dst.xy), 0);
    vec4 r = blendModes(src, d, blend - 1u);
    outColor = d + (r - d) * cov;
}
