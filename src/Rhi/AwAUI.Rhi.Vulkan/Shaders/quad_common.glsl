// Shared Vulkan GLSL 450 functions for AwAUI fixed-function 2D pipelines.
// Matches AwAUI.Rhi.Metal (MetalShaders.cs) & AwAUI.Render software rasterizer formulas.

#ifndef PERSPECTIVE_QUAD
struct QuadInstance {
    vec4 bounds;
    vec4 shape;
    vec4 radiiX;
    vec4 radiiY;
    vec4 color;
    vec4 paint0;
    vec4 paint1;
    vec4 tex;
    vec4 clip;
    vec4 extra;
    uvec4 kinds;
};
#endif

struct ClipShape {
    vec4 rect;
    vec4 radiiX;
    vec4 radiiY;
    vec4 flags;
};

#ifndef PERSPECTIVE_QUAD
layout(std430, set = 0, binding = 0) readonly buffer InstanceBuffer {
    QuadInstance instances[];
};
#endif

layout(std430, set = 0, binding = 1) readonly buffer ClipShapeBuffer {
    ClipShape clips[];
};

layout(set = 0, binding = 2) uniform sampler2D uCoverageTex;
layout(set = 0, binding = 3) uniform sampler2D uLutTex;
layout(set = 0, binding = 4) uniform sampler2D uClipTex;
layout(set = 0, binding = 5) uniform sampler2D uDstTex;

layout(push_constant) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

#ifndef PERSPECTIVE_QUAD
layout(location = 0) flat in uint inInstance;
layout(location = 1) flat in uint inFastKind;
layout(location = 2) flat in vec4 inColor;
layout(location = 3) flat in vec4 inData0;
layout(location = 4) flat in vec4 inData1;
layout(location = 5) flat in vec4 inData2;
#endif
layout(location = 0) out vec4 outColor;

// ---------------------------------------------------------------- Coverage

float rectCoverage(vec4 r, vec2 p) {
    vec2 lo = max(p - 0.5, r.xy);
    vec2 hi = min(p + 0.5, r.zw);
    vec2 o = max(hi - lo, vec2(0.0));
    return o.x * o.y;
}

float capsuleCoverage(vec4 seg, float r, vec2 p) {
    vec2 a = seg.xy;
    vec2 ab = seg.zw - a;
    float ab2 = dot(ab, ab);
    float t = ab2 > 1e-6 ? clamp(dot(p - a, ab) / ab2, 0.0, 1.0) : 0.0;
    vec2 d = p - (a + ab * t);
    return clamp(0.5 - (length(d) - r), 0.0, 1.0);
}

float halfPlaneCoverage(vec2 n, float s) {
    float a = max(abs(n.x), abs(n.y));
    float b = min(abs(n.x), abs(n.y));
    float h = 0.5 * (a + b);
    if (s >= h) return 1.0;
    if (s <= -h) return 0.0;
    float k = 0.5 * (a - b);
    if (abs(s) <= k || b < 1e-6) return clamp(0.5 + s / max(a, 1e-6), 0.0, 1.0);
    float t = h - abs(s);
    float corner = t * t / (2.0 * a * b);
    return s > 0.0 ? 1.0 - corner : corner;
}

vec2 cornerRadius(vec4 r, vec4 rx, vec4 ry, vec2 p, out bool left, out bool top) {
    left = p.x < (r.x + r.z) * 0.5;
    top = p.y < (r.y + r.w) * 0.5;
    if (top) return left ? vec2(rx.x, ry.x) : vec2(rx.y, ry.y);
    return left ? vec2(rx.w, ry.w) : vec2(rx.z, ry.z);
}

float roundRectCoverage(vec4 r, vec4 rx, vec4 ry, vec2 p) {
    float base = rectCoverage(r, p);
    if (base <= 0.0) return 0.0;
    bool left;
    bool top;
    vec2 rad = cornerRadius(r, rx, ry, p, left, top);
    if (rad.x <= 0.0 || rad.y <= 0.0) return base;
    vec2 c = vec2(left ? r.x + rad.x : r.z - rad.x, top ? r.y + rad.y : r.w - rad.y);
    vec2 o = p - c;
    o = vec2(left ? -o.x : o.x, top ? -o.y : o.y);
    if (o.x <= 0.0 || o.y <= 0.0) return base;
    vec2 g = o / (rad * rad);
    float k1 = length(o / rad);
    float k2 = length(g);
    if (k2 <= 0.0) return base;
    float dist = k1 * (k1 - 1.0) / k2;
    vec2 n = g / k2;
    return min(base, halfPlaneCoverage(n, -dist));
}

float applyAliasing(float cov, uint paintBits) {
    return (paintBits & 256u) != 0u ? (cov >= 0.5 ? 1.0 : 0.0) : cov;
}

// ---------------------------------------------------------------- Shadows (Analytic Gaussian)

float erfApprox(float x) {
    float a = abs(x);
    float t = 1.0 / (1.0 + 0.3275911 * a);
    float y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * exp(-a * a);
    return x < 0.0 ? -y : y;
}

float gaussCdf(float x, float sigma) {
    return 0.5 + 0.5 * erfApprox(x * (0.70710678 / sigma));
}

vec2 roundRectSpan(vec4 r, vec4 rx, vec4 ry, float y) {
    float l = r.x, rr = r.z;
    if (rx.x > 0.0 && ry.x > 0.0 && y < r.y + ry.x) {
        float d = (r.y + ry.x - y) / ry.x;
        l = r.x + rx.x * (1.0 - sqrt(max(0.0, 1.0 - d * d)));
    } else if (rx.w > 0.0 && ry.w > 0.0 && y > r.w - ry.w) {
        float d = (y - (r.w - ry.w)) / ry.w;
        l = r.x + rx.w * (1.0 - sqrt(max(0.0, 1.0 - d * d)));
    }
    if (rx.y > 0.0 && ry.y > 0.0 && y < r.y + ry.y) {
        float d = (r.y + ry.y - y) / ry.y;
        rr = r.z - rx.y * (1.0 - sqrt(max(0.0, 1.0 - d * d)));
    } else if (rx.z > 0.0 && ry.z > 0.0 && y > r.w - ry.z) {
        float d = (y - (r.w - ry.z)) / ry.z;
        rr = r.z - rx.z * (1.0 - sqrt(max(0.0, 1.0 - d * d)));
    }
    return vec2(l, rr);
}

// Standard normal quantile approximation (Abramowitz-Stegun 26.2.23, max error 4.5e-4)
float normInv(float u) {
    float p = clamp(u, 1e-6, 1.0 - 1e-6);
    float q = p < 0.5 ? p : 1.0 - p;
    float t = sqrt(-2.0 * log(q));
    float num = 2.515517 + t * (0.802853 + t * 0.010328);
    float den = 1.0 + t * (1.432788 + t * (0.189269 + t * 0.001308));
    float z = t - num / den;
    return p < 0.5 ? -z : z;
}

// 6-point Gauss-Legendre quadrature in Gaussian CDF space u = Phi((y - p.y) / sigma)
float blurBand(vec4 r, vec4 rx, vec4 ry, float sigma, vec2 p, float y0, float y1) {
    if (y1 <= y0) return 0.0;
    float u0 = gaussCdf(y0 - p.y, sigma);
    float u1 = gaussCdf(y1 - p.y, sigma);
    float du = u1 - u0;
    if (du <= 1e-7) return 0.0;
    float umid = 0.5 * (u0 + u1);
    float uhalf = 0.5 * du;
    float sum = 0.0;
    for (int i = 0; i < 6; i++) {
        float x = i < 3
            ? (i == 0 ? -0.9324695142 : (i == 1 ? -0.6612093865 : -0.2386191861))
            : (i == 3 ?  0.2386191861 : (i == 4 ?  0.6612093865 :  0.9324695142));
        float w = (i == 0 || i == 5) ? 0.1713244924 : ((i == 1 || i == 4) ? 0.3607615730 : 0.4679139346);
        float y = clamp(p.y + sigma * normInv(umid + uhalf * x), y0, y1);
        vec2 span = roundRectSpan(r, rx, ry, y);
        sum += w * (gaussCdf(p.x - span.x, sigma) - gaussCdf(p.x - span.y, sigma));
    }
    return sum * uhalf;
}

float blurredRoundRect(vec4 r, vec4 rx, vec4 ry, float sigma, vec2 p) {
    float reach = 4.0 * sigma;
    float y0 = max(r.y, p.y - reach), y1 = min(r.w, p.y + reach);
    if (y1 <= y0) return 0.0;
    if (p.x - reach > r.x + max(rx.x, rx.w) && p.x + reach < r.z - max(rx.y, rx.z))
        return clamp(gaussCdf(p.y - r.y, sigma) - gaussCdf(p.y - r.w, sigma), 0.0, 1.0);
    float m0 = min(r.y + max(ry.x, ry.y), r.w);
    float m1 = max(r.w - max(ry.z, ry.w), m0);
    float sum = 0.0;
    sum += blurBand(r, rx, ry, sigma, p, y0, min(y1, m0));
    float a = max(y0, m0), b = min(y1, m1);
    if (b > a) {
        float h = gaussCdf(p.x - r.x, sigma) - gaussCdf(p.x - r.z, sigma);
        sum += h * (gaussCdf(p.y - a, sigma) - gaussCdf(p.y - b, sigma));
    }
    sum += blurBand(r, rx, ry, sigma, p, max(y0, m1), y1);
    return clamp(sum, 0.0, 1.0);
}

#ifndef PERSPECTIVE_QUAD
float shadowShape(QuadInstance q, vec2 p) {
    float sigma = q.extra.x;
    return sigma < 0.3 ? roundRectCoverage(q.shape, q.radiiX, q.radiiY, p)
                       : blurredRoundRect(q.shape, q.radiiX, q.radiiY, sigma, p);
}

// ---------------------------------------------------------------- Paint (Gradients & Images)

float applySpread(float t, uint spread) {
    if (spread == 1u) return t - floor(t);
    if (spread == 2u) {
        float m = mod(t, 2.0);
        return m > 1.0 ? 2.0 - m : m;
    }
    return clamp(t, 0.0, 1.0);
}

bool twoPointConical(vec2 q, vec4 e, float a, out float t) {
    t = 0.0;
    float b = dot(q, e.xy) + e.z * e.w;
    float c = dot(q, q) - e.z * e.z;
    if (abs(a) < 1e-5) {
        if (b == 0.0) return false;
        t = c / (2.0 * b);
        return e.z + t * e.w >= 0.0;
    }
    float disc = b * b - a * c;
    if (disc < 0.0) return false;
    float sq = sqrt(disc);
    float t1 = (b + sq) / a, t2 = (b - sq) / a;
    float hi = max(t1, t2), lo = min(t1, t2);
    if (e.z + hi * e.w >= 0.0) { t = hi; return true; }
    if (e.z + lo * e.w >= 0.0) { t = lo; return true; }
    return false;
}

vec4 gradientColor(QuadInstance q, vec2 p, uint kind, uint spread) {
    vec3 hp = vec3(p, 1.0);
    float qx = dot(q.paint0.xyz, hp);
    float t;
    if (kind == 1u) {
        t = applySpread(qx, spread);
    } else if (kind == 2u) {
        float qy = dot(q.paint1.xyz, hp);
        t = applySpread(sqrt(qx * qx + qy * qy), spread);
    } else if (kind == 4u) {
        float qy = dot(q.paint1.xyz, hp);
        float tc = 0.0;
        if (!twoPointConical(vec2(qx, qy), q.extra, q.paint1.w, tc)) return vec4(0.0);
        t = applySpread(tc, spread);
    } else {
        float qy = dot(q.paint1.xyz, hp);
        const float twoPi = 6.28318530718;
        float angle = (qx == 0.0 && qy == 0.0) ? 0.0 : atan(qy, qx);
        float a = mod(angle - q.paint1.w, twoPi);
        t = applySpread((a / twoPi - q.extra.x) * q.extra.y, spread);
    }
    int row = int(uint(q.paint0.w));
    float f = t * 255.0;
    int k = int(f);
    if (k >= 255) return texelFetch(uLutTex, ivec2(255, row), 0);
    if (k < 0) return texelFetch(uLutTex, ivec2(0, row), 0);
    vec4 c0 = texelFetch(uLutTex, ivec2(k, row), 0);
    vec4 c1 = texelFetch(uLutTex, ivec2(k + 1, row), 0);
    return c0 + (c1 - c0) * (f - float(k));
}

vec4 imageColor(QuadInstance q, vec2 p, uint mode) {
    vec3 hp = vec3(p, 1.0);
    vec2 uv = vec2(dot(q.paint0.xyz, hp), dot(q.paint1.xyz, hp));
    vec2 lo = q.extra.xy, hi = q.extra.zw;
    vec4 c;
    if (mode == 0u) {
        c = texelFetch(uLutTex, ivec2(clamp(floor(uv), lo, hi)), 0);
    } else {
        vec2 f = uv - 0.5;
        vec2 i0 = floor(f);
        vec2 t = clamp(f - i0, vec2(0.0), vec2(1.0));
        ivec2 a = ivec2(clamp(i0, lo, hi));
        ivec2 b = ivec2(clamp(i0 + 1.0, lo, hi));
        vec4 c00 = texelFetch(uLutTex, ivec2(a.x, a.y), 0);
        vec4 c10 = texelFetch(uLutTex, ivec2(b.x, a.y), 0);
        vec4 c01 = texelFetch(uLutTex, ivec2(a.x, b.y), 0);
        vec4 c11 = texelFetch(uLutTex, ivec2(b.x, b.y), 0);
        vec4 top = c00 + (c10 - c00) * t.x;
        vec4 bottom = c01 + (c11 - c01) * t.x;
        c = top + (bottom - top) * t.y;
    }
    if ((q.kinds.y & 512u) != 0u) c.rgb *= c.a;
    return c * q.paint1.w;
}
#endif

// ---------------------------------------------------------------- Blend Modes (W3C Compositing 1)

float hardLight(float cs, float cb) {
    return cs <= 0.5 ? cb * 2.0 * cs : cb + (2.0 * cs - 1.0) - cb * (2.0 * cs - 1.0);
}

float softLight(float cs, float cb) {
    if (cs <= 0.5) return cb - (1.0 - 2.0 * cs) * cb * (1.0 - cb);
    float d = cb <= 0.25 ? ((16.0 * cb - 12.0) * cb + 4.0) * cb : sqrt(cb);
    return cb + (2.0 * cs - 1.0) * (d - cb);
}

float luminosity(vec3 c) { return 0.3 * c.x + 0.59 * c.y + 0.11 * c.z; }
float saturation(vec3 c) { return max(c.x, max(c.y, c.z)) - min(c.x, min(c.y, c.z)); }

vec3 clipColor(vec3 c) {
    float l = luminosity(c);
    float n = min(c.x, min(c.y, c.z));
    float x = max(c.x, max(c.y, c.z));
    if (n < 0.0) c = vec3(l) + (c - vec3(l)) * (l / (l - n));
    if (x > 1.0) c = vec3(l) + (c - vec3(l)) * ((1.0 - l) / (x - l));
    return c;
}

vec3 setLuminosity(vec3 c, float l) {
    return clipColor(c + vec3(l - luminosity(c)));
}

vec3 setSaturation(vec3 c, float s) {
    float n = min(c.x, min(c.y, c.z));
    float x = max(c.x, max(c.y, c.z));
    if (!(x > n)) return vec3(0.0);
    float k = s / (x - n);
    return vec3(
        c.x == n ? 0.0 : (c.x == x ? s : (c.x - n) * k),
        c.y == n ? 0.0 : (c.y == x ? s : (c.y - n) * k),
        c.z == n ? 0.0 : (c.z == x ? s : (c.z - n) * k)
    );
}

vec3 nonSeparable(vec3 cs, vec3 cb, uint mode) {
    if (mode == 17u) return setLuminosity(setSaturation(cs, saturation(cb)), luminosity(cb));
    if (mode == 18u) return setLuminosity(setSaturation(cb, saturation(cs)), luminosity(cb));
    if (mode == 19u) return setLuminosity(cs, luminosity(cb));
    return setLuminosity(cb, luminosity(cs));
}

float blendChannel(float cs, float cb, float sa, float da, uint mode) {
    float Cs = sa > 0.0 ? cs / sa : 0.0;
    float Cb = da > 0.0 ? cb / da : 0.0;
    float b;
    switch (mode) {
        case 6u:  b = Cs * Cb; break;
        case 7u:  b = Cs + Cb - Cs * Cb; break;
        case 8u:  b = hardLight(Cb, Cs); break;
        case 9u:  b = min(Cs, Cb); break;
        case 10u: b = max(Cs, Cb); break;
        case 11u: b = Cb <= 0.0 ? 0.0 : (Cs >= 1.0 ? 1.0 : min(1.0, Cb / (1.0 - Cs))); break;
        case 12u: b = Cb >= 1.0 ? 1.0 : (Cs <= 0.0 ? 0.0 : 1.0 - min(1.0, (1.0 - Cb) / Cs)); break;
        case 13u: b = hardLight(Cs, Cb); break;
        case 14u: b = softLight(Cs, Cb); break;
        case 15u: b = abs(Cs - Cb); break;
        case 16u: b = Cs + Cb - 2.0 * Cs * Cb; break;
        default:  b = Cs; break;
    }
    return cs * (1.0 - da) + cb * (1.0 - sa) + sa * da * b;
}

vec4 blendModes(vec4 s, vec4 d, uint mode) {
    switch (mode) {
        case 0u: return s + d * (1.0 - s.w);
        case 1u: return s;
        case 2u: return vec4(0.0);
        case 3u: return d * s.w;
        case 4u: return d * (1.0 - s.w);
        case 5u: return min(vec4(1.0), s + d);
        case 21u: return s * d.w;
        case 22u: return s * (1.0 - d.w);
        case 23u: return s * d.w + d * (1.0 - s.w);
        case 24u: return d + s * (1.0 - d.w);
        case 25u: return d * s.w + s * (1.0 - d.w);
        case 26u: return s * (1.0 - d.w) + d * (1.0 - s.w);
        default: break;
    }
    float sa = s.w, da = d.w;
    if (mode >= 17u && mode <= 20u) {
        vec3 Cs = vec3(sa > 0.0 ? s.x / sa : 0.0, sa > 0.0 ? s.y / sa : 0.0, sa > 0.0 ? s.z / sa : 0.0);
        vec3 Cb = vec3(da > 0.0 ? d.x / da : 0.0, da > 0.0 ? d.y / da : 0.0, da > 0.0 ? d.z / da : 0.0);
        vec3 b = nonSeparable(Cs, Cb, mode);
        return vec4(s.xyz * (1.0 - da) + d.xyz * (1.0 - sa) + (sa * da) * b, sa + da - sa * da);
    }
    return vec4(
        blendChannel(s.x, d.x, sa, da, mode),
        blendChannel(s.y, d.y, sa, da, mode),
        blendChannel(s.z, d.z, sa, da, mode),
        sa + da - sa * da
    );
}

// ---------------------------------------------------------------- Filters & Layers

#ifndef PERSPECTIVE_QUAD
vec4 filterRead(sampler2D t, ivec2 c, vec4 valid) {
    if (c.x < int(valid.x) || c.y < int(valid.y) || c.x >= int(valid.z) || c.y >= int(valid.w))
        return vec4(0.0);
    return texelFetch(t, c, 0);
}

vec4 sampleLinearPx(sampler2D t, vec2 px, vec2 invSize) {
    return texture(t, px * invSize);
}

vec4 applyColorMatrix(QuadInstance q, vec4 c) {
    float a = c.w;
    vec4 un = a > 0.0 ? vec4(c.xyz / a, a) : vec4(0.0, 0.0, 0.0, a);
    float nr = clamp(dot(q.paint0, un) + q.extra.x, 0.0, 1.0);
    float ng = clamp(dot(q.paint1, un) + q.extra.y, 0.0, 1.0);
    float nb = clamp(dot(q.shape,  un) + q.extra.z, 0.0, 1.0);
    float na = clamp(dot(q.radiiX, un) + q.extra.w, 0.0, 1.0);
    return vec4(nr * na, ng * na, nb * na, na);
}

// ---------------------------------------------------------------- 液态玻璃（QuadFilterOp.Glass = 8，与 GlassMath / FilterExecutor.Glass 逐句相同）

float glassPick(vec4 v, int i) {
    return i == 0 ? v.x : (i == 1 ? v.y : (i == 2 ? v.z : v.w));
}

void glassSdf(QuadInstance q, vec2 u, out float s, out vec2 n) {
    float cx = q.shape.x;
    float cy = q.shape.y;
    float hx = q.shape.z;
    float hy = q.shape.w;
    float wx = u.x - cx;
    float wy = u.y - cy;
    float ax = abs(wx);
    float ay = abs(wy);
    int corner = wy < 0.0 ? (wx < 0.0 ? 0 : 1) : (wx < 0.0 ? 3 : 2);
    float rx = glassPick(q.radiiX, corner);
    float ry = glassPick(q.color, corner);
    float ex = ax - (hx - rx);
    float ey = ay - (hy - ry);
    float d;
    float nax;
    float nay;
    if (ex > 0.0 && ey > 0.0 && rx > 0.0 && ry > 0.0) {
        float kx = ex / rx;
        float ky = ey / ry;
        float k = sqrt(kx * kx + ky * ky);
        float gx = ex / (rx * rx);
        float gy = ey / (ry * ry);
        float gl = sqrt(gx * gx + gy * gy);
        d = (k - 1.0) * k / gl;
        nax = gx / gl;
        nay = gy / gl;
    } else {
        float qx = ax - hx;
        float qy = ay - hy;
        if (qx > qy) { d = qx; nax = 1.0; nay = 0.0; }
        else { d = qy; nax = 0.0; nay = 1.0; }
    }
    n = vec2(wx < 0.0 ? -nax : nax, wy < 0.0 ? -nay : nay);
    s = -d;
}

float glassLens(float x) {
    float a = 1.0 - x;
    float a2 = a * a;
    float a4 = a2 * a2;
    float a6 = a4 * a2;
    float b = 1.0 - a4;
    float b15 = b * sqrt(b);
    float den = b15 + a6;
    if (!(den > 0.0)) return 0.0;
    float sinA = sqrt(a6 / den);
    float cosA = sqrt(b15 / den);
    float sinB = sinA * (1.0 / 1.5);
    float cosB = sqrt(1.0 - sinB * sinB);
    float sinD = sinA * cosB - cosA * sinB;
    float cosD = cosA * cosB + sinA * sinB;
    return sinD / cosD * 0.894427191;
}

vec4 glassFetch(sampler2D t, ivec2 c, ivec2 vmin, ivec2 vmax) {
    if (c.x < vmin.x || c.y < vmin.y || c.x >= vmax.x || c.y >= vmax.y) return vec4(0.0);
    return texelFetch(t, c, 0);
}

vec4 glassBilinear(sampler2D t, vec2 uv, ivec2 vmin, ivec2 vmax) {
    if (vmax.x <= vmin.x || vmax.y <= vmin.y) return vec4(0.0);
    uv = clamp(uv, vec2(vmin), vec2(vmax - ivec2(1)));
    vec2 f = floor(uv);
    ivec2 i0 = ivec2(f);
    vec2 tt = uv - f;
    ivec2 i1 = min(i0 + ivec2(1), vmax - ivec2(1));
    vec4 c00 = texelFetch(t, i0, 0);
    vec4 c10 = texelFetch(t, ivec2(i1.x, i0.y), 0);
    vec4 c01 = texelFetch(t, ivec2(i0.x, i1.y), 0);
    vec4 c11 = texelFetch(t, i1, 0);
    vec4 top = c00 + (c10 - c00) * tt.x;
    vec4 bottom = c01 + (c11 - c01) * tt.x;
    return top + (bottom - top) * tt.y;
}

vec4 glassPass(QuadInstance q, ivec2 ip, sampler2D src) {
    ivec2 off = ivec2(q.tex.xy);
    ivec2 vmin = max(ivec2(q.radiiY.xy), ivec2(0));
    ivec2 vmax = min(ivec2(q.radiiY.zw), textureSize(src, 0));
    float i11 = q.paint0.x;
    float i12 = q.paint0.y;
    float i21 = q.paint0.z;
    float i22 = q.paint0.w;
    vec2 pc = vec2(ip) + 0.5;
    float ux = pc.x * i11 + pc.y * i21 + q.paint1.x;
    float uy = pc.x * i12 + pc.y * i22 + q.paint1.y;
    float s;
    vec2 n;
    glassSdf(q, vec2(ux, uy), s, n);
    if (s < 0.0) return glassFetch(src, ip + off, vmin, vmax);
    vec4 c;
    float bezel = q.paint1.z;
    float disp = q.paint1.w;
    float k = q.extra.x;
    // 弧面带 / 高光带之外（平坦区）透镜剖面与高光衰减都为 0，结果恰为原纹素：跳过透镜与位移采样
    bool inBezel = bezel > 0.0 && disp != 0.0 && s < bezel;
    bool inBand = q.extra.y > 0.0 && q.extra.z > 0.0 && s < q.extra.z;
    if (!inBezel && !inBand) return glassFetch(src, ip + off, vmin, vmax);
    if (inBezel) {
        float m = disp * glassLens(min(s / bezel, 1.0));
        float dlx = n.x * m;
        float dly = n.y * m;
        vec2 dd = vec2(dlx * q.clip.x + dly * q.clip.z, dlx * q.clip.y + dly * q.clip.w);
        vec2 b = vec2(ip + off);
        vec4 cg = glassBilinear(src, b + dd, vmin, vmax);
        if (k > 0.0) {
            vec4 cr = glassBilinear(src, b + dd * (1.0 - k), vmin, vmax);
            vec4 cb = glassBilinear(src, b + dd * (1.0 + k), vmin, vmax);
            c = vec4(cr.x, cg.y, cb.z, max(max(cr.w, cg.w), cb.w));
        } else {
            c = cg;
        }
    } else {
        c = glassFetch(src, ip + off, vmin, vmax);
    }
    if (inBand) {
        float t = 1.0 - min(s / q.extra.z, 1.0);
        float band = t * t;
        float dt = n.x * q.tex.z + n.y * q.tex.w;
        float lit = dt > 0.0 ? 0.2 + 0.8 * dt * dt : 0.2 + 0.4 * dt * dt;
        float h = min(q.extra.y * band * lit, 1.0);
        c = vec4(c.xyz + (vec3(c.w) - c.xyz) * h, c.w);
    }
    return c;
}


vec4 filterPass(QuadInstance q, vec2 p, ivec2 ip) {
    uint op = q.kinds.z;
    ivec2 off = ivec2(q.tex.xy);
    if (op == 8u) return glassPass(q, ip, uCoverageTex);
    ivec2 srcSize = textureSize(uCoverageTex, 0);
    vec2 invSrc = 1.0 / vec2(srcSize);
    ivec2 vmin = max(ivec2(q.radiiY.xy), ivec2(0));
    ivec2 vmax = min(ivec2(q.radiiY.zw), srcSize);

    if (op == 0u) {
        return applyColorMatrix(q, filterRead(uCoverageTex, ip + off, q.radiiY));
    }
    if (op == 1u) {
        int k = int(q.extra.x);
        ivec2 base = ip * k + off;
        vec4 acc = vec4(0.0);
        if (base.x >= vmin.x && base.y >= vmin.y && base.x + k <= vmax.x && base.y + k <= vmax.y) {
            int b = 0;
            for (; b + 1 < k; b += 2) {
                float py = float(base.y + b + 1);
                int a = 0;
                for (; a + 1 < k; a += 2)
                    acc += 4.0 * sampleLinearPx(uCoverageTex, vec2(float(base.x + a + 1), py), invSrc);
                if (a < k)
                    acc += 2.0 * sampleLinearPx(uCoverageTex, vec2(float(base.x + a) + 0.5, py), invSrc);
            }
            if (b < k) {
                float py = float(base.y + b) + 0.5;
                int a = 0;
                for (; a + 1 < k; a += 2)
                    acc += 2.0 * sampleLinearPx(uCoverageTex, vec2(float(base.x + a + 1), py), invSrc);
                if (a < k)
                    acc += texelFetch(uCoverageTex, ivec2(base.x + a, base.y + b), 0);
            }
        } else {
            int a0 = max(0, vmin.x - base.x);
            int a1 = min(k, vmax.x - base.x);
            int b0 = max(0, vmin.y - base.y);
            int b1 = min(k, vmax.y - base.y);
            for (int b = b0; b < b1; b++)
                for (int a = a0; a < a1; a++)
                    acc += texelFetch(uCoverageTex, base + ivec2(a, b), 0);
        }
        return acc / float(k * k);
    }
    if (op == 6u) {
        int k = int(q.extra.x);
        int bx = ip.x * k + off.x;
        int by = ip.y + off.y;
        vec4 acc = vec4(0.0);
        if (by >= vmin.y && by < vmax.y) {
            if (bx >= vmin.x && bx + k <= vmax.x) {
                float py = float(by) + 0.5;
                int a = 0;
                for (; a + 1 < k; a += 2)
                    acc += 2.0 * sampleLinearPx(uCoverageTex, vec2(float(bx + a + 1), py), invSrc);
                if (a < k)
                    acc += texelFetch(uCoverageTex, ivec2(bx + a, by), 0);
            } else {
                int a0 = max(0, vmin.x - bx);
                int a1 = min(k, vmax.x - bx);
                for (int a = a0; a < a1; a++)
                    acc += texelFetch(uCoverageTex, ivec2(bx + a, by), 0);
            }
        }
        return acc / float(k);
    }
    if (op == 7u) {
        int k = int(q.extra.x);
        int bx = ip.x + off.x;
        int by = ip.y * k + off.y;
        vec4 acc = vec4(0.0);
        if (bx >= vmin.x && bx < vmax.x) {
            if (by >= vmin.y && by + k <= vmax.y) {
                float px = float(bx) + 0.5;
                int b = 0;
                for (; b + 1 < k; b += 2)
                    acc += 2.0 * sampleLinearPx(uCoverageTex, vec2(px, float(by + b + 1)), invSrc);
                if (b < k)
                    acc += texelFetch(uCoverageTex, ivec2(bx, by + b), 0);
            } else {
                int b0 = max(0, vmin.y - by);
                int b1 = min(k, vmax.y - by);
                for (int b = b0; b < b1; b++)
                    acc += texelFetch(uCoverageTex, ivec2(bx, by + b), 0);
            }
        }
        return acc / float(k);
    }
    if (op == 2u || op == 3u) {
        float inv = q.extra.x;
        int r = int(q.extra.y);
        bool isX = (op == 2u);
        ivec2 axis = isX ? ivec2(1, 0) : ivec2(0, 1);
        ivec2 cp = ip + off;
        float c = inv > 0.0 ? exp(-2.0 * inv) : 1.0;
        float d = inv > 0.0 ? exp(-inv) : 1.0;
        float g = d;
        ivec2 lo = cp - axis * r;
        ivec2 hi = cp + axis * r;
        if (lo.x >= vmin.x && lo.y >= vmin.y && hi.x < vmax.x && hi.y < vmax.y) {
            vec2 fc = vec2(cp) + 0.5;
            vec2 fa = vec2(axis);
            vec4 acc = texelFetch(uCoverageTex, cp, 0);
            int t = 1;
            for (; t + 1 <= r; t += 2) {
                float w1 = g; d *= c; g *= d;
                float w2 = g; d *= c; g *= d;
                float w12 = w1 + w2;
                float dist = float(t) + w2 / max(w12, 1e-20);
                acc += w12 * (sampleLinearPx(uCoverageTex, fc - fa * dist, invSrc) + sampleLinearPx(uCoverageTex, fc + fa * dist, invSrc));
            }
            if (t <= r) {
                acc += g * (texelFetch(uCoverageTex, cp - axis * t, 0) + texelFetch(uCoverageTex, cp + axis * t, 0));
            }
            return acc * q.extra.z;
        }
        int orth = isX ? cp.y : cp.x;
        if (orth < (isX ? vmin.y : vmin.x) || orth >= (isX ? vmax.y : vmax.x)) return vec4(0.0);
        int pos = isX ? cp.x : cp.y;
        int pMin = isX ? vmin.x : vmin.y;
        int pMax = isX ? vmax.x : vmax.y;
        vec4 acc = (pos >= pMin && pos < pMax) ? texelFetch(uCoverageTex, cp, 0) : vec4(0.0);
        for (int t = 1; t <= r; t++) {
            vec4 s = vec4(0.0);
            if (pos - t >= pMin && pos - t < pMax) s += texelFetch(uCoverageTex, cp - axis * t, 0);
            if (pos + t >= pMin && pos + t < pMax) s += texelFetch(uCoverageTex, cp + axis * t, 0);
            acc += g * s;
            d *= c;
            g *= d;
        }
        return acc * q.extra.z;
    }
    if (op == 4u) {
        float k = q.extra.x;
        vec2 uv = p / k - 0.5;
        vec2 f = floor(uv);
        vec2 t = uv - f;
        ivec2 i0 = ivec2(f) + off;
        if (i0.x >= vmin.x && i0.y >= vmin.y && i0.x + 1 < vmax.x && i0.y + 1 < vmax.y)
            return sampleLinearPx(uCoverageTex, vec2(i0) + t + 0.5, invSrc);
        vec4 c00 = filterRead(uCoverageTex, i0, q.radiiY);
        vec4 c10 = filterRead(uCoverageTex, i0 + ivec2(1, 0), q.radiiY);
        vec4 c01 = filterRead(uCoverageTex, i0 + ivec2(0, 1), q.radiiY);
        vec4 c11 = filterRead(uCoverageTex, i0 + ivec2(1, 1), q.radiiY);
        vec4 top = c00 + (c10 - c00) * t.x;
        vec4 bottom = c01 + (c11 - c01) * t.x;
        return top + (bottom - top) * t.y;
    }
    vec4 c = filterRead(uCoverageTex, ip + off, q.radiiY);
    float s = filterRead(uLutTex, ip + ivec2(q.paint0.xy), q.radiiX).w;
    return c + q.color * (s * (1.0 - c.w));
}

vec4 sampleLayer(QuadInstance q, vec2 p, ivec2 ip) {
    uint mode = q.kinds.z;
    vec4 src;
    if ((mode & 1u) != 0u) {
        float k = q.tex.z;
        vec2 uv = p / k - 0.5;
        vec2 f = floor(uv);
        vec2 t = uv - f;
        ivec2 i0 = ivec2(f) + ivec2(q.tex.xy);
        ivec4 v = ivec4(q.radiiY);
        if (i0.x >= v.x && i0.y >= v.y && i0.x + 1 < v.z && i0.y + 1 < v.w) {
            vec2 invSrc = 1.0 / vec2(textureSize(uCoverageTex, 0));
            src = sampleLinearPx(uCoverageTex, vec2(i0) + t + 0.5, invSrc);
        } else {
            vec4 c00 = filterRead(uCoverageTex, i0, q.radiiY);
            vec4 c10 = filterRead(uCoverageTex, i0 + ivec2(1, 0), q.radiiY);
            vec4 c01 = filterRead(uCoverageTex, i0 + ivec2(0, 1), q.radiiY);
            vec4 c11 = filterRead(uCoverageTex, i0 + ivec2(1, 1), q.radiiY);
            vec4 top = c00 + (c10 - c00) * t.x;
            vec4 bottom = c01 + (c11 - c01) * t.x;
            src = top + (bottom - top) * t.y;
        }
    } else {
        src = texelFetch(uCoverageTex, ip + ivec2(q.tex.xy), 0);
    }
    if ((mode & 2u) != 0u) src = applyColorMatrix(q, src);
    return src;
}
#endif

float applyClipMask(vec4 clip, vec2 p, ivec2 ip, float cov) {
    if (clip.z != 0.0) cov *= texelFetch(uClipTex, ip + ivec2(clip.xy), 0).r;
    if (clip.w != 0.0) {
        ClipShape c = clips[uint(clip.w) - 1u];
        float cc = roundRectCoverage(c.rect, c.radiiX, c.radiiY, p);
        cov *= c.flags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }
    return cov;
}

#ifndef PERSPECTIVE_QUAD
float applyClips(QuadInstance q, vec2 p, ivec2 ip, float cov) {
    return applyClipMask(q.clip, p, ip, cov);
}
#endif
