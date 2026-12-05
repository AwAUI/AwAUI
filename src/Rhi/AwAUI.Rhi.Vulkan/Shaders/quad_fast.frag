#version 450
#include "quad_common.glsl"

// Lightweight specialized fragment shader for regular quads (no analytic blurred shadow, no filter, no advanced blend).
void main() {
    QuadInstance q = instances[inInstance];
    vec2 p = gl_FragCoord.xy + u.target.xy;
    ivec2 ip = ivec2(floor(p));
    uint shape = q.kinds.x;
    uint paintBits = q.kinds.y;
    float cov;
    vec4 src;

    if (shape == 4u) {
        src = sampleLayer(q, p, ip);
        cov = q.color.x;
    } else {
        if (shape == 0u) cov = rectCoverage(q.shape, p);
        else if (shape == 1u) cov = applyAliasing(roundRectCoverage(q.shape, q.radiiX, q.radiiY, p), paintBits);
        else if (shape == 2u) {
            float lw = q.tex.x - q.shape.x, lh = q.tex.y - q.shape.y;
            vec4 irx = max(q.radiiX - lw, vec4(0.0));
            vec4 iry = max(q.radiiY - lh, vec4(0.0));
            float outer = roundRectCoverage(q.shape, q.radiiX, q.radiiY, p);
            float inner = (q.tex.z > q.tex.x && q.tex.w > q.tex.y) ? roundRectCoverage(q.tex, irx, iry, p) : 0.0;
            cov = applyAliasing(clamp(outer - inner, 0.0, 1.0), paintBits);
        } else if (shape == 3u) {
            ivec2 tc = ip + ivec2(q.tex.xy);
            if (q.tex.z > 0.0) tc = clamp(tc, ivec2(q.shape.xy), ivec2(q.shape.zw));
            cov = texelFetch(uCoverageTex, tc, 0).r;
        } else {
            // Crisp inset shadow (sigma < 0.3, e.g. 1px glass highlight): no analytic Gaussian integral.
            float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
            cov = box <= 0.0 ? 0.0 : (1.0 - roundRectCoverage(q.shape, q.radiiX, q.radiiY, p)) * box;
        }
        uint paint = paintBits & 15u;
        if (paint == 0u) src = q.color;
        else if (paint == 5u) src = imageColor(q, p, (paintBits >> 4) & 15u);
        else src = gradientColor(q, p, paint, (paintBits >> 4) & 15u);
    }
    cov = applyClips(q, p, ip, cov);
    outColor = src * cov;
}
