namespace AwAUI.Rhi.WebGL;

/// <summary>
/// 固定管线的 GLSL ES 3.00 源码（与 AwAUI.Rhi.Metal/MetalShaders.cs 逐函数一一对应）。
/// 实例数据经 11 个顶点属性（divisor = 1）进入顶点着色器，再以 flat varying 传给片元着色器——WebGL2 的片元着色器
/// 不能读取顶点缓冲，而这里每个实例的字段都必须原样到达片元阶段。裁剪形状是 4×N 的 RGBA32F 纹理，用 texelFetch 读取；
/// 其余纹理沿用 Metal 的整数纹素读取语义。
/// </summary>
internal static class WebGLShaderSources
{
    public const string VertexSource = """
#version 300 es
precision highp float;
precision highp int;

// GpuQuadInstance（176 字节）的字段，按 16 字节步长作为实例属性（每实例 11 个四元组）
layout(location = 0) in vec4 a_bounds;
layout(location = 1) in vec4 a_shape;
layout(location = 2) in vec4 a_radiiX;
layout(location = 3) in vec4 a_radiiY;
layout(location = 4) in vec4 a_color;
layout(location = 5) in vec4 a_paint0;
layout(location = 6) in vec4 a_paint1;
layout(location = 7) in vec4 a_tex;
layout(location = 8) in vec4 a_clip;
layout(location = 9) in vec4 a_extra;
layout(location = 10) in uvec4 a_kinds;

uniform vec4 u_target; // xy = 附件左上角设备像素，zw = 2 / 宽、2 / 高
uniform float u_flipY; // 1 = 默认帧缓冲（canvas 显示需要 y 翻转），0 = 纹理（存储行号即左上原点行号）

flat out vec4 v_shape;
flat out vec4 v_radiiX;
flat out vec4 v_radiiY;
flat out vec4 v_color;
flat out vec4 v_paint0;
flat out vec4 v_paint1;
flat out vec4 v_tex;
flat out vec4 v_clip;
flat out vec4 v_extra;
flat out uvec4 v_kinds;

void main()
{
    float x = ((gl_VertexID & 1) != 0) ? a_bounds.z : a_bounds.x;
    float y = ((gl_VertexID & 2) != 0) ? a_bounds.w : a_bounds.y;
    float ndcY = (y - u_target.y) * u_target.w - 1.0;
    if (u_flipY != 0.0) ndcY = -ndcY;
    gl_Position = vec4((x - u_target.x) * u_target.z - 1.0, ndcY, 0.0, 1.0);
    v_shape = a_shape;
    v_radiiX = a_radiiX;
    v_radiiY = a_radiiY;
    v_color = a_color;
    v_paint0 = a_paint0;
    v_paint1 = a_paint1;
    v_tex = a_tex;
    v_clip = a_clip;
    v_extra = a_extra;
    v_kinds = a_kinds;
}
""";

    public const string FragmentSource = """
#version 300 es
// awaui-webgl.js 按批次选用 0（完整）、1（纯色）、2（含位图）、3（混合）、
// 4（滤镜）、5（Src 图层合成）或 6（渐变、无混合）。
#define AWAUI_SIMPLE 0
#define AWAUI_BLEND (AWAUI_SIMPLE == 0 || AWAUI_SIMPLE == 3)
#define AWAUI_PAINT (AWAUI_BLEND || AWAUI_SIMPLE == 6)
precision highp float;
precision highp int;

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

uniform vec4 u_target;
uniform vec4 u_dst;
uniform vec2 u_targetSize;      // 附件的设备像素尺寸（附件的存储行 0 在左下）
uniform float u_flipY;          // 1 = 默认帧缓冲（gl_FragCoord 是翻转的），0 = 纹理
uniform highp sampler2D u_coverage;  // 槽位 0
#if (AWAUI_SIMPLE >= 1 && AWAUI_SIMPLE <= 3) || AWAUI_SIMPLE == 6
// 蒙版与离屏图层都来自逻辑槽位 0；未读的采样器保留各自的纹理格式。
uniform highp sampler2D u_layer;
#else
#define u_layer u_coverage
#endif
uniform highp sampler2D u_lut;       // 槽位 1
uniform highp sampler2D u_clip;      // 槽位 2
uniform highp sampler2D u_dstTex;    // 槽位 3
uniform highp sampler2D u_clips;     // 槽位 4：GpuClipShape 数组（4 × N 的 RGBA32F）

flat in vec4 v_shape;
flat in vec4 v_radiiX;
flat in vec4 v_radiiY;
flat in vec4 v_color;
flat in vec4 v_paint0;
flat in vec4 v_paint1;
flat in vec4 v_tex;
flat in vec4 v_clip;
flat in vec4 v_extra;
flat in uvec4 v_kinds;

out vec4 fragColor;

// ---------------------------------------------------------------- 覆盖率

// 像素 [p-0.5, p+0.5]² 与矩形 r 的重叠面积（与软件后端 FillRect 相同）
float rectCoverage(vec4 r, vec2 p)
{
    vec2 lo = max(p - 0.5, r.xy);
    vec2 hi = min(p + 0.5, r.zw);
    vec2 o = max(hi - lo, 0.0);
    return o.x * o.y;
}

// 单位像素被半平面 { x : n·(x − c) ≤ s } 覆盖的精确面积；n 为单位向量，s 为像素中心到边界的有符号距离（内部为正）
float halfPlaneCoverage(vec2 n, float s)
{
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

vec2 cornerRadius(vec4 r, vec4 rx, vec4 ry, vec2 p, out bool left, out bool top)
{
    left = p.x < (r.x + r.z) * 0.5;
    top = p.y < (r.y + r.w) * 0.5;
    if (top) return left ? vec2(rx.x, ry.x) : vec2(rx.y, ry.y);
    return left ? vec2(rx.w, ry.w) : vec2(rx.z, ry.z);
}

float roundRectCoverage(vec4 r, vec4 rx, vec4 ry, vec2 p)
{
    float base = rectCoverage(r, p);
    if (base <= 0.0) return 0.0;
    bool left, top;
    vec2 rad = cornerRadius(r, rx, ry, p, left, top);
    if (rad.x <= 0.0 || rad.y <= 0.0) return base;
    vec2 c = vec2(left ? r.x + rad.x : r.z - rad.x, top ? r.y + rad.y : r.w - rad.y);
    vec2 o = p - c;
    o = vec2(left ? -o.x : o.x, top ? -o.y : o.y);   // 指向角外为正
    if (o.x <= 0.0 || o.y <= 0.0) return base;
    // 到椭圆的近似有符号距离（圆时精确）与法线
    vec2 g = o / (rad * rad);
    float k1 = length(o / rad);
    float k2 = length(g);
    if (k2 <= 0.0) return base;
    float dist = k1 * (k1 - 1.0) / k2;
    vec2 n = g / k2;
    return min(base, halfPlaneCoverage(n, -dist));
}

float applyAliasing(float cov, uint paintBits)
{
    return (paintBits & 256u) != 0u ? (cov >= 0.5 ? 1.0 : 0.0) : cov;
}

// ---------------------------------------------------------------- 阴影（解析高斯模糊）

// Abramowitz–Stegun 7.1.26，最大误差 1.5e-7
float erfApprox(float x)
{
    float a = abs(x);
    float t = 1.0 / (1.0 + 0.3275911 * a);
    float y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * exp(-a * a);
    return x < 0.0 ? -y : y;
}

// 标准差 sigma 的高斯分布在 (-inf, x] 上的积分
float gaussCdf(float x, float sigma)
{
    return 0.5 + 0.5 * erfApprox(x * (0.70710678 / sigma));
}

// 圆角矩形在高度 y 处的水平范围
vec2 roundRectSpan(vec4 r, vec4 rx, vec4 ry, float y)
{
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

// [y0, y1] 上按 n 段分段常数积分：∑ 横向覆盖(y_k) · 纵向高斯权重
float blurBand(vec4 r, vec4 rx, vec4 ry, float sigma, vec2 p, float y0, float y1, int n)
{
    if (y1 <= y0) return 0.0;
    float step = (y1 - y0) / float(n);
    float sum = 0.0;
    float prev = gaussCdf(p.y - y0, sigma);
    for (int i = 0; i < n; i++) {
        float ya = y0 + step * float(i);
        float yb = ya + step;
        float next = gaussCdf(p.y - yb, sigma);
        vec2 span = roundRectSpan(r, rx, ry, 0.5 * (ya + yb));
        float h = gaussCdf(p.x - span.x, sigma) - gaussCdf(p.x - span.y, sigma);
        sum += h * (prev - next);
        prev = next;
    }
    return sum;
}

// 圆角矩形覆盖率与各向同性高斯核的卷积：直边部分在 y 方向精确积分，圆角带按分段常数积分
float blurredRoundRect(vec4 r, vec4 rx, vec4 ry, float sigma, vec2 p)
{
    float reach = 4.0 * sigma;
    float y0 = max(r.y, p.y - reach), y1 = min(r.w, p.y + reach);
    if (y1 <= y0) return 0.0;
    // 离左右两侧的圆角列都超过 4σ：横向因子恒为 1，只剩纵向的闭式积分
    if (p.x - reach > r.x + max(rx.x, rx.w) && p.x + reach < r.z - max(rx.y, rx.z))
        return clamp(gaussCdf(p.y - r.y, sigma) - gaussCdf(p.y - r.w, sigma), 0.0, 1.0);
    float m0 = min(r.y + max(ry.x, ry.y), r.w);
    float m1 = max(r.w - max(ry.z, ry.w), m0);
    float sum = 0.0;
    sum += blurBand(r, rx, ry, sigma, p, y0, min(y1, m0), 12);
    float a = max(y0, m0), b = min(y1, m1);
    if (b > a) {
        float h = gaussCdf(p.x - r.x, sigma) - gaussCdf(p.x - r.z, sigma);
        sum += h * (gaussCdf(p.y - a, sigma) - gaussCdf(p.y - b, sigma));
    }
    sum += blurBand(r, rx, ry, sigma, p, max(y0, m1), y1, 12);
    return clamp(sum, 0.0, 1.0);
}

float shadowShape(QuadInstance q, vec2 p)
{
    float sigma = q.extra.x;
    return sigma < 0.3 ? roundRectCoverage(q.shape, q.radiiX, q.radiiY, p)
                       : blurredRoundRect(q.shape, q.radiiX, q.radiiY, sigma, p);
}

#if AWAUI_PAINT
// ---------------------------------------------------------------- 画刷

float applySpread(float t, uint spread)
{
    if (spread == 1u) return t - floor(t);
    if (spread == 2u) {
        // GLSL ES 3.00 没有 fmod（ANGLE 也拒绝它）；mod 正好是 d 上的 [0, d) 回绕，
        // 与 Metal 的 fmod 加负值补偿等价。
        float m = mod(t, 2.0);
        return m > 1.0 ? 2.0 - m : m;
    }
    return clamp(t, 0.0, 1.0);
}

// 双点锥形渐变（QuadPaint.TwoPointConical）：取 r0 + t·dr ≥ 0 的最大根；无解返回 false（像素透明）。
// 不用 NaN 表示无解：着色器按快速数学编译，NaN 的比较与 isnan 不可靠。
bool twoPointConical(vec2 q, vec4 e, float a, out float t)
{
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

vec4 gradientColor(QuadInstance q, vec2 p, uint kind, uint spread, sampler2D lut)
{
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
        // 同上：mod 把任意角度回绕到 [0, 2π)，取代 GLSL ES 3.00 不提供的 fmod。
        float a = mod(atan(qy, qx) - q.paint1.w, twoPi);
        t = applySpread((a / twoPi - q.extra.x) * q.extra.y, spread);   // 转数 → t（Extra.xy，见 QuadPaint.Conic）
    }
    int row = int(q.paint0.w);
    float f = t * 255.0;
    int k = int(f);
    if (k >= 255) return texelFetch(lut, ivec2(255, row), 0);
    if (k < 0) return texelFetch(lut, ivec2(0, row), 0);
    vec4 c0 = texelFetch(lut, ivec2(k, row), 0);
    vec4 c1 = texelFetch(lut, ivec2(k + 1, row), 0);
    return c0 + (c1 - c0) * (f - float(k));
}

#endif

#if AWAUI_SIMPLE != 1
// 位图采样（QuadPaint.Image，与软件后端 ImageShader 相同）：(u, v) = (paint0·(p,1), paint1·(p,1)) 为纹素坐标；
// extra = 纹素下标的钳制范围 (x0, y0, x1, y1)（含两端）；mode 0 = 最近，1 = 双线性；paint1.w = 不透明度。
// 下标先在浮点域钳制再转整数（巨大或越界的坐标也只会读到钳制范围内的纹素）。
vec4 imageColor(QuadInstance q, vec2 p, uint mode, sampler2D img)
{
    vec3 hp = vec3(p, 1.0);
    vec2 uv = vec2(dot(q.paint0.xyz, hp), dot(q.paint1.xyz, hp));
    vec2 lo = q.extra.xy, hi = q.extra.zw;
    vec4 c;
    if (mode == 0u) {
        c = texelFetch(img, ivec2(clamp(floor(uv), lo, hi)), 0);
    } else {
        vec2 f = uv - 0.5;
        vec2 i0 = floor(f);
        vec2 t = clamp(f - i0, 0.0, 1.0);
        ivec2 a = ivec2(clamp(i0, lo, hi));
        ivec2 b = ivec2(clamp(i0 + 1.0, lo, hi));
        vec4 c00 = texelFetch(img, ivec2(a.x, a.y), 0);
        vec4 c10 = texelFetch(img, ivec2(b.x, a.y), 0);
        vec4 c01 = texelFetch(img, ivec2(a.x, b.y), 0);
        vec4 c11 = texelFetch(img, ivec2(b.x, b.y), 0);
        vec4 top = c00 + (c10 - c00) * t.x;
        vec4 bottom = c01 + (c11 - c01) * t.x;
        c = top + (bottom - top) * t.y;
    }
    if ((q.kinds.y & 512u) != 0u) c.rgb *= c.a;
    return c * q.paint1.w;
}

#endif

#if AWAUI_BLEND
// ---------------------------------------------------------------- 混合（W3C Compositing 1）

float hardLight(float cs, float cb) { return cs <= 0.5 ? cb * 2.0 * cs : cb + (2.0 * cs - 1.0) - cb * (2.0 * cs - 1.0); }

float softLight(float cs, float cb)
{
    if (cs <= 0.5) return cb - (1.0 - 2.0 * cs) * cb * (1.0 - cb);
    float d = cb <= 0.25 ? ((16.0 * cb - 12.0) * cb + 4.0) * cb : sqrt(cb);
    return cb + (2.0 * cs - 1.0) * (d - cb);
}


float luminosity(vec3 c) { return 0.3 * c.x + 0.59 * c.y + 0.11 * c.z; }
float saturation(vec3 c) { return max(c.x, max(c.y, c.z)) - min(c.x, min(c.y, c.z)); }

vec3 clipColor(vec3 c)
{
    float l = luminosity(c);
    float n = min(c.x, min(c.y, c.z));
    float x = max(c.x, max(c.y, c.z));
    if (n < 0.0) c = vec3(l) + (c - vec3(l)) * (l / (l - n));
    if (x > 1.0) c = vec3(l) + (c - vec3(l)) * ((1.0 - l) / (x - l));
    return c;
}

vec3 setLuminosity(vec3 c, float l)
{
    return clipColor(c + vec3(l - luminosity(c)));
}

vec3 setSaturation(vec3 c, float s)
{
    float n = min(c.x, min(c.y, c.z));
    float x = max(c.x, max(c.y, c.z));
    if (!(x > n)) return vec3(0.0);
    float k = s / (x - n);
    return vec3(c.x == n ? 0.0 : (c.x == x ? s : (c.x - n) * k),
                c.y == n ? 0.0 : (c.y == x ? s : (c.y - n) * k),
                c.z == n ? 0.0 : (c.z == x ? s : (c.z - n) * k));
}

vec3 nonSeparable(vec3 cs, vec3 cb, uint mode)
{
    if (mode == 17u) return setLuminosity(setSaturation(cs, saturation(cb)), luminosity(cb));   // Hue
    if (mode == 18u) return setLuminosity(setSaturation(cb, saturation(cs)), luminosity(cb));   // Saturation
    if (mode == 19u) return setLuminosity(cs, luminosity(cb));                                  // Color
    return setLuminosity(cb, luminosity(cs));                                                   // Luminosity
}

float blendChannel(float cs, float cb, float sa, float da, uint mode)
{
    float Cs = sa > 0.0 ? cs / sa : 0.0;
    float Cb = da > 0.0 ? cb / da : 0.0;
    float b;
    switch (mode) {
        case 6u: b = Cs * Cb; break;                                     // Multiply
        case 7u: b = Cs + Cb - Cs * Cb; break;                           // Screen
        case 8u: b = hardLight(Cb, Cs); break;                           // Overlay
        case 9u: b = min(Cs, Cb); break;                                 // Darken
        case 10u: b = max(Cs, Cb); break;                                // Lighten
        case 11u: b = Cb <= 0.0 ? 0.0 : (Cs >= 1.0 ? 1.0 : min(1.0, Cb / (1.0 - Cs))); break;          // ColorDodge
        case 12u: b = Cb >= 1.0 ? 1.0 : (Cs <= 0.0 ? 0.0 : 1.0 - min(1.0, (1.0 - Cb) / Cs)); break;    // ColorBurn
        case 13u: b = hardLight(Cs, Cb); break;                          // HardLight
        case 14u: b = softLight(Cs, Cb); break;                          // SoftLight
        case 15u: b = abs(Cs - Cb); break;                               // Difference
        case 16u: b = Cs + Cb - 2.0 * Cs * Cb; break;                    // Exclusion
        default: b = Cs; break;
    }
    return cs * (1.0 - da) + cb * (1.0 - sa) + sa * da * b;
}

vec4 blendModes(vec4 s, vec4 d, uint mode)
{
    switch (mode) {
        case 0u: return s + d * (1.0 - s.w);           // SrcOver
        case 1u: return s;                              // Src
        case 2u: return vec4(0.0);                      // Clear
        case 3u: return d * s.w;                        // DstIn
        case 4u: return d * (1.0 - s.w);                // DstOut
        case 5u: return min(vec4(1.0), s + d);          // Plus
        case 21u: return s * d.w;                       // SrcIn
        case 22u: return s * (1.0 - d.w);               // SrcOut
        case 23u: return s * d.w + d * (1.0 - s.w);     // SrcAtop
        case 24u: return d + s * (1.0 - d.w);           // DstOver
        case 25u: return d * s.w + s * (1.0 - d.w);     // DstAtop
        case 26u: return s * (1.0 - d.w) + d * (1.0 - s.w); // Xor
        default: break;
    }
    float sa = s.w, da = d.w;
    if (mode >= 17u && mode <= 20u) {
        vec3 Cs = vec3(sa > 0.0 ? s.x / sa : 0.0, sa > 0.0 ? s.y / sa : 0.0, sa > 0.0 ? s.z / sa : 0.0);
        vec3 Cb = vec3(da > 0.0 ? d.x / da : 0.0, da > 0.0 ? d.y / da : 0.0, da > 0.0 ? d.z / da : 0.0);
        vec3 b = nonSeparable(Cs, Cb, mode);
        return vec4(s.xyz * (1.0 - da) + d.xyz * (1.0 - sa) + (sa * da) * b,
                    sa + da - sa * da);
    }
    return vec4(blendChannel(s.x, d.x, sa, da, mode),
                blendChannel(s.y, d.y, sa, da, mode),
                blendChannel(s.z, d.z, sa, da, mode),
                sa + da - sa * da);
}

#endif

#if AWAUI_SIMPLE == 0 || AWAUI_SIMPLE == 4
// ---------------------------------------------------------------- 滤镜（QuadShape.Filter，与软件后端的 FilterExecutor 逐步相同）

vec4 filterRead(sampler2D t, ivec2 c, vec4 valid)
{
    if (c.x < int(valid.x) || c.y < int(valid.y) || c.x >= int(valid.z) || c.y >= int(valid.w)) return vec4(0.0);
    return texelFetch(t, c, 0);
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


vec4 filterPass(QuadInstance q, vec2 p, ivec2 ip, sampler2D src, sampler2D src2)
{
    uint op = q.kinds.z;
    ivec2 off = ivec2(q.tex.xy);
    if (op == 8u) return glassPass(q, ip, src);
    if (op == 0u) {
        vec4 c = filterRead(src, ip + off, q.radiiY);
        float a = c.w;
        vec4 u = a > 0.0 ? vec4(c.xyz / a, a) : vec4(0.0, 0.0, 0.0, a);
        float nr = clamp(dot(q.paint0, u) + q.extra.x, 0.0, 1.0);
        float ng = clamp(dot(q.paint1, u) + q.extra.y, 0.0, 1.0);
        float nb = clamp(dot(q.shape, u) + q.extra.z, 0.0, 1.0);
        float na = clamp(dot(q.radiiX, u) + q.extra.w, 0.0, 1.0);
        return vec4(nr * na, ng * na, nb * na, na);
    }
    if (op == 1u) {
        int k = int(q.extra.x);
        vec4 acc = vec4(0.0);
        for (int b = 0; b < k; b++)
            for (int a = 0; a < k; a++)
                acc += filterRead(src, ip * k + ivec2(a, b) + off, q.radiiY);
        return acc / float(k * k);
    }
    if (op == 2u || op == 3u) {
        float inv = q.extra.x;
        int r = int(q.extra.y);
        ivec2 axis = op == 2u ? ivec2(1, 0) : ivec2(0, 1);
        ivec2 c = ip + off;
        vec4 acc = vec4(0.0);
        for (int t = r; t >= 1; t--) {
            float w = exp(-float(t * t) * inv);
            acc += w * (filterRead(src, c - axis * t, q.radiiY) + filterRead(src, c + axis * t, q.radiiY));
        }
        acc += filterRead(src, c, q.radiiY);
        return acc * q.extra.z;
    }
    if (op == 4u) {
        float k = q.extra.x;
        vec2 uv = p / k - 0.5;
        vec2 f = floor(uv);
        vec2 t = uv - f;
        ivec2 i0 = ivec2(f) + off;
        vec4 c00 = filterRead(src, i0, q.radiiY);
        vec4 c10 = filterRead(src, i0 + ivec2(1, 0), q.radiiY);
        vec4 c01 = filterRead(src, i0 + ivec2(0, 1), q.radiiY);
        vec4 c11 = filterRead(src, i0 + ivec2(1, 1), q.radiiY);
        vec4 top = c00 + (c10 - c00) * t.x;
        vec4 bottom = c01 + (c11 - c01) * t.x;
        return top + (bottom - top) * t.y;
    }
    vec4 c = filterRead(src, ip + off, q.radiiY);
    float s = filterRead(src2, ip + ivec2(q.paint0.xy), q.radiiX).w;
    return c + q.color * (s * (1.0 - c.w));
}

#endif
// ---------------------------------------------------------------- 片元

void main()
{
    QuadInstance q;
    q.bounds = vec4(0.0);
    q.shape = v_shape;
    q.radiiX = v_radiiX;
    q.radiiY = v_radiiY;
    q.color = v_color;
    q.paint0 = v_paint0;
    q.paint1 = v_paint1;
    q.tex = v_tex;
    q.clip = v_clip;
    q.extra = v_extra;
    q.kinds = v_kinds;

    // 纹理附件：gl_FragCoord 的行号就是左上原点行号；默认帧缓冲需要翻转（canvas 自下而上合成）。
    float fy = u_flipY != 0.0 ? u_targetSize.y - gl_FragCoord.y : gl_FragCoord.y;
    vec2 p = u_target.xy + vec2(gl_FragCoord.x, fy);
    ivec2 ip = ivec2(floor(p));
#if AWAUI_SIMPLE == 4
    fragColor = filterPass(q, p, ip, u_coverage, u_lut);
#else
    uint shape = q.kinds.x;
    uint paintBits = q.kinds.y;
    float cov = 1.0;
    vec4 src;

#if !AWAUI_SIMPLE
    if (shape == 7u) {
        fragColor = filterPass(q, p, ip, u_coverage, u_lut);
        return;
    }
#endif
#if AWAUI_SIMPLE == 5
    src = texelFetch(u_coverage, ip + ivec2(q.tex.xy), 0);
    cov = q.color.x;
#else
    if (shape == 4u) {
        src = texelFetch(u_layer, ip + ivec2(q.tex.xy), 0);
        cov = q.color.x;
    } else {
        switch (shape) {
            case 0u: cov = rectCoverage(q.shape, p); break;
            case 1u:
            case 2u: {
                float outer = roundRectCoverage(q.shape, q.radiiX, q.radiiY, p);
                if (shape == 2u) {
                    float lw = q.tex.x - q.shape.x, lh = q.tex.y - q.shape.y;
                    vec4 irx = max(q.radiiX - lw, 0.0), iry = max(q.radiiY - lh, 0.0);
                    float inner = (q.tex.z > q.tex.x && q.tex.w > q.tex.y) ? roundRectCoverage(q.tex, irx, iry, p) : 0.0;
                    outer = clamp(outer - inner, 0.0, 1.0);
                }
                cov = applyAliasing(outer, paintBits);
                break;
            }
            case 3u: cov = texelFetch(u_coverage, ip + ivec2(q.tex.xy), 0).r; break;
            default: {
                // 内、外阴影共用一次模糊调用，减少驱动展开的代码。完全遮挡时跳过。
                bool outside = shape == 5u;
                float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
                if (outside ? box >= 1.0 : box <= 0.0) cov = 0.0;
                else {
                    float shadow = shadowShape(q, p);
                    cov = outside ? shadow * (1.0 - box) : (1.0 - shadow) * box;
                }
                break;
            }
        }
        src = q.color;
#if AWAUI_SIMPLE != 1
        uint paint = paintBits & 15u;
        if (paint == 5u) src = imageColor(q, p, (paintBits >> 4) & 15u, u_lut);
#if AWAUI_PAINT
        else if (paint != 0u) src = gradientColor(q, p, paint, (paintBits >> 4) & 15u, u_lut);
#endif
#endif
    }
#endif
    if (q.clip.z != 0.0) cov *= texelFetch(u_clip, ip + ivec2(q.clip.xy), 0).r;
    if (q.clip.w != 0.0) {
        int idx = int(q.clip.w) - 1;
        vec4 cRect = texelFetch(u_clips, ivec2(0, idx), 0);
        vec4 cRadiiX = texelFetch(u_clips, ivec2(1, idx), 0);
        vec4 cRadiiY = texelFetch(u_clips, ivec2(2, idx), 0);
        vec4 cFlags = texelFetch(u_clips, ivec2(3, idx), 0);
        float cc = roundRectCoverage(cRect, cRadiiX, cRadiiY, p);
        cov *= cFlags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }

#if AWAUI_SIMPLE == 5
    vec4 d = texelFetch(u_dstTex, ip - ivec2(u_dst.xy), 0);
    fragColor = d + (src - d) * cov;
#elif !AWAUI_BLEND
    fragColor = src * cov;
#else
    uint blend = q.kinds.w;
    if (blend == 0u) {
        fragColor = src * cov;
        return;
    }
    vec4 d = texelFetch(u_dstTex, ip - ivec2(u_dst.xy), 0);
    vec4 r = blendModes(src, d, blend - 1u);
    fragColor = d + (r - d) * cov;
#endif
#endif
}
""";

    public const string PerspectiveVertexSource = """
#version 300 es
precision highp float;
precision highp int;

// GpuPerspectiveQuadInstance（128 字节）的字段，按 16 字节步长作为实例属性（每实例 8 个 vec4）
layout(location = 0) in vec4 a_v0;
layout(location = 1) in vec4 a_v1;
layout(location = 2) in vec4 a_v2;
layout(location = 3) in vec4 a_v3;
layout(location = 4) in vec4 a_vCoord;
layout(location = 5) in vec4 a_texClamp;
layout(location = 6) in vec4 a_clip;
layout(location = 7) in vec4 a_params;

uniform vec4 u_target;
uniform float u_flipY;

out vec2 v_uv;
out vec2 v_edge;
flat out vec4 v_texClamp;
flat out vec4 v_clip;
flat out vec4 v_params;

void main()
{
    int vid = gl_VertexID & 3;
    vec4 v;
    float vv;
    vec2 edge;
    if (vid == 0) {
        v = a_v0;
        vv = a_vCoord.x;
        edge = vec2(0.0, 0.0);
    } else if (vid == 1) {
        v = a_v1;
        vv = a_vCoord.y;
        edge = vec2(1.0, 0.0);
    } else if (vid == 2) {
        v = a_v2;
        vv = a_vCoord.z;
        edge = vec2(0.0, 1.0);
    } else {
        v = a_v3;
        vv = a_vCoord.w;
        edge = vec2(1.0, 1.0);
    }
    float w = max(v.w, 1e-6);
    float clipX = (v.x - u_target.x * w) * u_target.z - w;
    float clipY = (v.y - u_target.y * w) * u_target.w - w;
    if (u_flipY != 0.0) clipY = -clipY;
    gl_Position = vec4(clipX, clipY, 0.0, w);
    v_uv = vec2(v.z, vv);
    v_edge = edge;
    v_texClamp = a_texClamp;
    v_clip = a_clip;
    v_params = a_params;
}
""";

    public const string PerspectiveFragmentSource = """
#version 300 es
precision highp float;
precision highp int;

uniform vec4 u_target;
uniform vec4 u_dst;
uniform vec2 u_targetSize;
uniform float u_flipY;
uniform highp sampler2D u_coverage;  // 槽位 0
uniform highp sampler2D u_clip;      // 槽位 2
uniform highp sampler2D u_dstTex;    // 槽位 3
uniform highp sampler2D u_clips;     // 槽位 4：GpuClipShape 数组（4 × N 的 RGBA32F）

in vec2 v_uv;
in vec2 v_edge;
flat in vec4 v_texClamp;
flat in vec4 v_clip;
flat in vec4 v_params;

out vec4 fragColor;

float rectCoverage(vec4 r, vec2 p)
{
    vec2 lo = max(p - 0.5, r.xy);
    vec2 hi = min(p + 0.5, r.zw);
    vec2 o = max(hi - lo, 0.0);
    return o.x * o.y;
}

float halfPlaneCoverage(vec2 n, float s)
{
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

vec2 cornerRadius(vec4 r, vec4 rx, vec4 ry, vec2 p, out bool left, out bool top)
{
    left = p.x < (r.x + r.z) * 0.5;
    top = p.y < (r.y + r.w) * 0.5;
    if (top) return left ? vec2(rx.x, ry.x) : vec2(rx.y, ry.y);
    return left ? vec2(rx.w, ry.w) : vec2(rx.z, ry.z);
}

float roundRectCoverage(vec4 r, vec4 rx, vec4 ry, vec2 p)
{
    float base = rectCoverage(r, p);
    if (base <= 0.0) return 0.0;
    bool left, top;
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

float hardLight(float cs, float cb) { return cs <= 0.5 ? cb * 2.0 * cs : cb + (2.0 * cs - 1.0) - cb * (2.0 * cs - 1.0); }

float softLight(float cs, float cb)
{
    if (cs <= 0.5) return cb - (1.0 - 2.0 * cs) * cb * (1.0 - cb);
    float d = cb <= 0.25 ? ((16.0 * cb - 12.0) * cb + 4.0) * cb : sqrt(cb);
    return cb + (2.0 * cs - 1.0) * (d - cb);
}

float luminosity(vec3 c) { return 0.3 * c.x + 0.59 * c.y + 0.11 * c.z; }
float saturation(vec3 c) { return max(c.x, max(c.y, c.z)) - min(c.x, min(c.y, c.z)); }

vec3 clipColor(vec3 c)
{
    float l = luminosity(c);
    float n = min(c.x, min(c.y, c.z));
    float x = max(c.x, max(c.y, c.z));
    if (n < 0.0) c = vec3(l) + (c - vec3(l)) * (l / (l - n));
    if (x > 1.0) c = vec3(l) + (c - vec3(l)) * ((1.0 - l) / (x - l));
    return c;
}

vec3 setLuminosity(vec3 c, float l) { return clipColor(c + vec3(l - luminosity(c))); }

vec3 setSaturation(vec3 c, float s)
{
    float n = min(c.x, min(c.y, c.z));
    float x = max(c.x, max(c.y, c.z));
    if (!(x > n)) return vec3(0.0);
    float k = s / (x - n);
    return vec3(c.x == n ? 0.0 : (c.x == x ? s : (c.x - n) * k),
                c.y == n ? 0.0 : (c.y == x ? s : (c.y - n) * k),
                c.z == n ? 0.0 : (c.z == x ? s : (c.z - n) * k));
}

vec3 nonSeparable(vec3 cs, vec3 cb, uint mode)
{
    if (mode == 17u) return setLuminosity(setSaturation(cs, saturation(cb)), luminosity(cb));
    if (mode == 18u) return setLuminosity(setSaturation(cb, saturation(cs)), luminosity(cb));
    if (mode == 19u) return setLuminosity(cs, luminosity(cb));
    return setLuminosity(cb, luminosity(cs));
}

float blendChannel(float cs, float cb, float sa, float da, uint mode)
{
    float Cs = sa > 0.0 ? cs / sa : 0.0;
    float Cb = da > 0.0 ? cb / da : 0.0;
    float b;
    switch (mode) {
        case 6u: b = Cs * Cb; break;
        case 7u: b = Cs + Cb - Cs * Cb; break;
        case 8u: b = hardLight(Cb, Cs); break;
        case 9u: b = min(Cs, Cb); break;
        case 10u: b = max(Cs, Cb); break;
        case 11u: b = Cb <= 0.0 ? 0.0 : (Cs >= 1.0 ? 1.0 : min(1.0, Cb / (1.0 - Cs))); break;
        case 12u: b = Cb >= 1.0 ? 1.0 : (Cs <= 0.0 ? 0.0 : 1.0 - min(1.0, (1.0 - Cb) / Cs)); break;
        case 13u: b = hardLight(Cs, Cb); break;
        case 14u: b = softLight(Cs, Cb); break;
        case 15u: b = abs(Cs - Cb); break;
        case 16u: b = Cs + Cb - 2.0 * Cs * Cb; break;
        default: b = Cs; break;
    }
    return cs * (1.0 - da) + cb * (1.0 - sa) + sa * da * b;
}

vec4 blendModes(vec4 s, vec4 d, uint mode)
{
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
    return vec4(blendChannel(s.x, d.x, sa, da, mode),
                blendChannel(s.y, d.y, sa, da, mode),
                blendChannel(s.z, d.z, sa, da, mode),
                sa + da - sa * da);
}

void main()
{
    float fy = u_flipY != 0.0 ? u_targetSize.y - gl_FragCoord.y : gl_FragCoord.y;
    vec2 p = u_target.xy + vec2(gl_FragCoord.x, fy);
    ivec2 ip = ivec2(floor(p));

    vec2 lo = v_texClamp.xy, hi = v_texClamp.zw;
    uint flags = uint(v_params.z + 0.5);
    vec4 src;
    if ((flags & 1u) == 0u) {
        src = texelFetch(u_coverage, ivec2(clamp(floor(v_uv), lo, hi)), 0);
    } else {
        vec2 f = v_uv - 0.5;
        vec2 i0 = floor(f);
        vec2 t = clamp(f - i0, 0.0, 1.0);
        ivec2 a = ivec2(clamp(i0, lo, hi));
        ivec2 b = ivec2(clamp(i0 + 1.0, lo, hi));
        vec4 c00 = texelFetch(u_coverage, ivec2(a.x, a.y), 0);
        vec4 c10 = texelFetch(u_coverage, ivec2(b.x, a.y), 0);
        vec4 c01 = texelFetch(u_coverage, ivec2(a.x, b.y), 0);
        vec4 c11 = texelFetch(u_coverage, ivec2(b.x, b.y), 0);
        vec4 top = c00 + (c10 - c00) * t.x;
        vec4 bottom = c01 + (c11 - c01) * t.x;
        src = top + (bottom - top) * t.y;
    }
    if ((flags & 2u) != 0u) {
        src.rgb *= src.a;
    }

    float cov = v_params.x;
    if (v_params.w != 0.0) {
        vec2 edgeDist = min(v_edge, vec2(1.0) - v_edge);
        vec2 fw = max(fwidth(v_edge), vec2(1e-6));
        vec2 ea = clamp(edgeDist / fw + 0.5, 0.0, 1.0);
        cov *= ea.x * ea.y;
    }

    if (v_clip.z != 0.0) cov *= texelFetch(u_clip, ip + ivec2(v_clip.xy), 0).r;
    if (v_clip.w != 0.0) {
        int idx = int(v_clip.w) - 1;
        vec4 cRect = texelFetch(u_clips, ivec2(0, idx), 0);
        vec4 cRadiiX = texelFetch(u_clips, ivec2(1, idx), 0);
        vec4 cRadiiY = texelFetch(u_clips, ivec2(2, idx), 0);
        vec4 cFlags = texelFetch(u_clips, ivec2(3, idx), 0);
        float cc = roundRectCoverage(cRect, cRadiiX, cRadiiY, p);
        cov *= cFlags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }

    uint blend = uint(v_params.y + 0.5);
    if (blend == 0u) {
        fragColor = src * cov;
        return;
    }
    vec4 d = texelFetch(u_dstTex, ip - ivec2(u_dst.xy), 0);
    vec4 r = blendModes(src, d, blend - 1u);
    fragColor = d + (r - d) * cov;
}
""";

    public const string TriangleMeshVertexSource = """
#version 300 es
precision highp float;
precision highp int;

// GpuTriangleInstance（144 字节）的字段，按 16 字节步长作为实例属性（每实例 9 个 vec4，#324）
layout(location = 0) in vec4 a_v0;
layout(location = 1) in vec4 a_v1;
layout(location = 2) in vec4 a_v2;
layout(location = 3) in vec4 a_c0;
layout(location = 4) in vec4 a_c1;
layout(location = 5) in vec4 a_c2;
layout(location = 6) in vec4 a_texClamp;
layout(location = 7) in vec4 a_clip;
layout(location = 8) in vec4 a_params;

uniform vec4 u_target;
uniform float u_flipY;

out vec4 v_color;
out vec2 v_uv;
flat out vec4 v_texClamp;
flat out vec4 v_clip;
flat out vec4 v_params;

void main()
{
    int vid = gl_VertexID;
    vec4 v;
    vec4 c;
    if (vid == 0) { v = a_v0; c = a_c0; }
    else if (vid == 1) { v = a_v1; c = a_c1; }
    else { v = a_v2; c = a_c2; }
    float clipX = (v.x - u_target.x) * u_target.z - 1.0;
    float clipY = (v.y - u_target.y) * u_target.w - 1.0;
    if (u_flipY != 0.0) clipY = -clipY;
    gl_Position = vec4(clipX, clipY, 0.0, 1.0);
    v_color = c;
    v_uv = v.zw;
    v_texClamp = a_texClamp;
    v_clip = a_clip;
    v_params = a_params;
}
""";

    public static string TriangleMeshFragmentSource { get; } = BuildTriangleMeshFragmentSource();

    static string BuildTriangleMeshFragmentSource()
    {
        const string oldHeader = """
uniform highp sampler2D u_coverage;  // 槽位 0
uniform highp sampler2D u_clip;      // 槽位 2
uniform highp sampler2D u_dstTex;    // 槽位 3
uniform highp sampler2D u_clips;     // 槽位 4：GpuClipShape 数组（4 × N 的 RGBA32F）

in vec2 v_uv;
in vec2 v_edge;
""";
        const string newHeader = """
uniform highp sampler2D u_lut;       // 槽位 1
uniform highp sampler2D u_clip;      // 槽位 2
uniform highp sampler2D u_dstTex;    // 槽位 3
uniform highp sampler2D u_clips;     // 槽位 4：GpuClipShape 数组（4 × N 的 RGBA32F）

in vec4 v_color;
in vec2 v_uv;
""";
        int mainIdx = PerspectiveFragmentSource.IndexOf("void main()", System.StringComparison.Ordinal);
        string prefix = PerspectiveFragmentSource[..mainIdx].Replace(oldHeader, newHeader, System.StringComparison.Ordinal);
        const string newMain = """
void main()
{
    float fy = u_flipY != 0.0 ? u_targetSize.y - gl_FragCoord.y : gl_FragCoord.y;
    vec2 p = u_target.xy + vec2(gl_FragCoord.x, fy);
    ivec2 ip = ivec2(floor(p));

    uint flags = uint(v_params.z + 0.5);
    vec4 src = v_color;
    if ((flags & 1u) != 0u) {
        vec2 lo = v_texClamp.xy, hi = v_texClamp.zw;
        vec4 texel;
        if ((flags & 2u) == 0u) {
            texel = texelFetch(u_lut, ivec2(clamp(floor(v_uv), lo, hi)), 0);
        } else {
            vec2 f = v_uv - 0.5;
            vec2 i0 = floor(f);
            vec2 t = clamp(f - i0, 0.0, 1.0);
            ivec2 a = ivec2(clamp(i0, lo, hi));
            ivec2 b = ivec2(clamp(i0 + 1.0, lo, hi));
            vec4 c00 = texelFetch(u_lut, ivec2(a.x, a.y), 0);
            vec4 c10 = texelFetch(u_lut, ivec2(b.x, a.y), 0);
            vec4 c01 = texelFetch(u_lut, ivec2(a.x, b.y), 0);
            vec4 c11 = texelFetch(u_lut, ivec2(b.x, b.y), 0);
            vec4 top = c00 + (c10 - c00) * t.x;
            vec4 bottom = c01 + (c11 - c01) * t.x;
            texel = top + (bottom - top) * t.y;
        }
        src *= texel;
    }
    src = clamp(src, vec4(0.0), vec4(1.0));

    float cov = v_params.x;
    if (v_clip.z != 0.0) cov *= texelFetch(u_clip, ip + ivec2(v_clip.xy), 0).r;
    if (v_clip.w != 0.0) {
        int idx = int(v_clip.w) - 1;
        vec4 cRect = texelFetch(u_clips, ivec2(0, idx), 0);
        vec4 cRadiiX = texelFetch(u_clips, ivec2(1, idx), 0);
        vec4 cRadiiY = texelFetch(u_clips, ivec2(2, idx), 0);
        vec4 cFlags = texelFetch(u_clips, ivec2(3, idx), 0);
        float cc = roundRectCoverage(cRect, cRadiiX, cRadiiY, p);
        cov *= cFlags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }

    uint blend = uint(v_params.y + 0.5);
    if (blend == 0u) {
        fragColor = src * cov;
        return;
    }
    vec4 d = texelFetch(u_dstTex, ip - ivec2(u_dst.xy), 0);
    vec4 r = blendModes(src, d, blend - 1u);
    fragColor = d + (r - d) * cov;
}
""";
        return prefix + newMain;
    }
}
