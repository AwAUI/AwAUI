#version 450
#include "quad_common.glsl"

void main() {
    QuadInstance q = instances[inInstance];
    vec2 p = gl_FragCoord.xy + u.target.xy;
    ivec2 ip = ivec2(floor(p));
    uint shape = q.kinds.x;
    uint paintBits = q.kinds.y;
    float cov = 1.0;
    vec4 src;

    if (shape == 7u) {
        outColor = filterPass(q, p, ip);
        return;
    }
    if (shape == 4u) {
        src = sampleLayer(q, p, ip);
        cov = q.color.x;
    } else {
        switch (shape) {
            case 0u: cov = rectCoverage(q.shape, p); break;
            case 1u: cov = applyAliasing(roundRectCoverage(q.shape, q.radiiX, q.radiiY, p), paintBits); break;
            case 2u: {
                float lw = q.tex.x - q.shape.x, lh = q.tex.y - q.shape.y;
                vec4 irx = max(q.radiiX - lw, vec4(0.0));
                vec4 iry = max(q.radiiY - lh, vec4(0.0));
                float outer = roundRectCoverage(q.shape, q.radiiX, q.radiiY, p);
                float inner = (q.tex.z > q.tex.x && q.tex.w > q.tex.y) ? roundRectCoverage(q.tex, irx, iry, p) : 0.0;
                cov = applyAliasing(clamp(outer - inner, 0.0, 1.0), paintBits);
                break;
            }
            case 3u: {
                ivec2 tc = ip + ivec2(q.tex.xy);
                if (q.tex.z > 0.0) tc = clamp(tc, ivec2(q.shape.xy), ivec2(q.shape.zw));
                cov = texelFetch(uCoverageTex, tc, 0).r;
                break;
            }
            case 5u: {
                float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
                cov = box >= 1.0 ? 0.0 : shadowShape(q, p) * (1.0 - box);
                break;
            }
            default: {
                float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
                cov = box <= 0.0 ? 0.0 : (1.0 - shadowShape(q, p)) * box;
                break;
            }
        }
        uint paint = paintBits & 15u;
        if (paint == 0u) src = q.color;
        else if (paint == 5u) src = imageColor(q, p, (paintBits >> 4) & 15u);
        else src = gradientColor(q, p, paint, (paintBits >> 4) & 15u);
    }
    cov = applyClips(q, p, ip, cov);

    uint blend = q.kinds.w;
    if (blend == 0u) {
        outColor = src * cov;
        return;
    }
    vec4 d = texelFetch(uDstTex, ip - ivec2(u.dst.xy), 0);
    vec4 r = blendModes(src, d, blend - 1u);
    outColor = d + (r - d) * cov;
}
