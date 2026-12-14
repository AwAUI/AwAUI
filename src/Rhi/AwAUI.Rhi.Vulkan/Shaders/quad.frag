#version 450
#include "quad_common.glsl"

void main() {
    if (inFastKind == 1u) {
        outColor = inColor;
        return;
    }
    vec2 p = gl_FragCoord.xy + u.target.xy;
    if (inFastKind == 3u) {
        ivec2 ip = ivec2(floor(p));
        float cov = texelFetch(uCoverageTex, ip + ivec2(inData0.xy), 0).r;
        outColor = inColor * cov;
        return;
    }
    if (inFastKind == 4u) {
        bool inX = p.x >= inData1.x && p.x <= inData1.z;
        bool inY = p.y >= inData1.y && p.y <= inData1.w;
        if (inX && inY) {
            outColor = inColor;
            return;
        }
        if (inX || inY) {
            outColor = inColor * rectCoverage(inData0, p);
            return;
        }
        vec4 rx = instances[inInstance].radiiX;
        vec4 ry = instances[inInstance].radiiY;
        outColor = inColor * roundRectCoverage(inData0, rx, ry, p);
        return;
    }
    if (inFastKind == 2u) {
        outColor = inColor * rectCoverage(inData0, p);
        return;
    }
    if (inFastKind == 5u) {
        outColor = inColor * capsuleCoverage(inData0, inData1.x, p);
        return;
    }
    if (inFastKind == 6u) {
        bool inX = p.x >= inData2.x && p.x <= inData2.z;
        bool inY = p.y >= inData2.y && p.y <= inData2.w;
        if (inX || inY) {
            outColor = inColor * clamp(rectCoverage(inData0, p) - rectCoverage(inData1, p), 0.0, 1.0);
            return;
        }
        vec4 rx = instances[inInstance].radiiX;
        vec4 ry = instances[inInstance].radiiY;
        float lw = inData1.x - inData0.x, lh = inData1.y - inData0.y;
        vec4 irx = max(rx - lw, vec4(0.0));
        vec4 iry = max(ry - lh, vec4(0.0));
        float outer = roundRectCoverage(inData0, rx, ry, p);
        float inner = roundRectCoverage(inData1, irx, iry, p);
        outColor = inColor * clamp(outer - inner, 0.0, 1.0);
        return;
    }

    QuadInstance q = instances[inInstance];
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
            case 8u: {
                if (p.x < q.bounds.x || p.x > q.bounds.z || p.y < q.bounds.y || p.y > q.bounds.w) cov = 0.0;
                else cov = applyAliasing(capsuleCoverage(q.shape, q.extra.x, p), paintBits);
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
