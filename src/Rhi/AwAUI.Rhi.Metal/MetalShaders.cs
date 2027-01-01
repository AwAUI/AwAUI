using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Metal;

/// <summary>
/// 固定管线的 MSL 源码（design/03 D10：手写、运行时由系统编译）。实例与常量的布局见 <see cref="GpuQuadInstance"/>、<see cref="GpuQuadUniforms"/>。
/// 覆盖率与混合公式与软件后端（AwAUI.Render）一致：矩形是精确面积覆盖率；圆角按到椭圆距离的半平面覆盖率；
/// 混合模式照搬 W3C Compositing 1 的可分离公式，覆盖率在目标与结果之间线性插值。
/// </summary>
internal static partial class MetalShaders
{
    public const string CircleVertex = "circle_vertex";
    public const string CircleFragment = "circle_fragment";
    public const string CapsuleVertex = "capsule_vertex";
    public const string CapsuleFragment = "capsule_fragment";
    public const string VertexFunction = "quad_vertex";
    public const string FragmentFunction = "quad_fragment";
    public const string FragmentFastFunction = "quad_fragment_fast";
    public const string FragmentSolidFunction = "quad_fragment_solid";
    public const string FragmentFilterFunction = "quad_fragment_filter";
    public const string FragmentGlassFunction = "quad_fragment_glass";
    public const string FragmentLcdFunction = "quad_fragment_lcd";
    public const string FragmentFbFetchFunction = "quad_fragment_fbfetch";
    public const string PerspectiveVertexFunction = "perspective_quad_vertex";
    public const string PerspectiveFragmentFunction = "perspective_quad_fragment";
    public const string TriangleMeshVertexFunction = "triangle_mesh_vertex";
    public const string TriangleMeshFragmentFunction = "triangle_mesh_fragment";

    public static string GetSource(bool supportsFramebufferFetch) =>
        supportsFramebufferFetch ? Source + FbFetchExtension : Source;

    public const string Source = """
#include <metal_stdlib>
using namespace metal;

struct QuadInstance {
    float4 bounds;
    float4 shape;
    float4 radiiX;
    float4 radiiY;
    float4 color;
    float4 paint0;
    float4 paint1;
    float4 tex;
    float4 clip;
    float4 extra;
    uint4 kinds;
};

struct ClipShape {
    float4 rect;
    float4 radiiX;
    float4 radiiY;
    float4 flags;
};

struct QuadUniforms {
    float4 target;
    float4 dst;
};

struct VOut {
    float4 position [[position]];
    uint instance [[flat]];
    uint fastKind [[flat]];
    float4 color [[flat]];
    float4 data0 [[flat]];
    float4 data1 [[flat]];
    float4 data2 [[flat]];
};

vertex VOut quad_vertex(uint vid [[vertex_id]], uint iid [[instance_id]],
                        const device QuadInstance* instances [[buffer(0)]],
                        constant QuadUniforms& u [[buffer(1)]])
{
    float4 b = instances[iid].bounds;
    float4 shape = instances[iid].shape;
    float4 color = instances[iid].color;
    float4 clip = instances[iid].clip;
    uint4 kinds = instances[iid].kinds;

    float2 pos;
    uint fastKind = 0u;
    float4 data0 = float4(0.0);
    float4 data1 = float4(0.0);
    float4 data2 = float4(0.0);

    bool fastBase = (kinds.w == 0u) && (clip.z == 0.0) && (clip.w == 0.0) && ((kinds.y & 15u) == 0u);

    if (kinds.x == 8u) {
        float4 extra = instances[iid].extra;
        float2 a = shape.xy;
        float2 b2 = shape.zw;
        float r = extra.x + 1.0;
        float2 dir = b2 - a;
        float len = length(dir);
        float2 ux = len > 1e-5 ? dir / len : float2(1.0, 0.0);
        float2 nx = float2(-ux.y, ux.x);
        float2 endPt = (vid & 1u) ? (b2 + ux * r) : (a - ux * r);
        float side = (vid & 2u) ? 1.0 : -1.0;
        pos = endPt + nx * (side * r);
        if (fastBase && extra.y == 0.0 && ((kinds.y & 256u) == 0u)) {
            fastKind = 5u;
            data0 = shape;
            data1 = extra;
        }
    } else {
        float x = (vid & 1u) ? b.z : b.x;
        float y = (vid & 2u) ? b.w : b.y;
        pos = float2(x, y);

        if (fastBase) {
            if (kinds.x == 0u) {
                if (shape.x <= b.x && shape.y <= b.y && shape.z >= b.z && shape.w >= b.w) {
                    fastKind = 1u;
                } else {
                    fastKind = 2u;
                    data0 = shape;
                }
            } else if (kinds.x == 3u) {
                float4 tex = instances[iid].tex;
                if (tex.z == 0.0) {
                    fastKind = 3u;
                    data0 = tex;
                }
            } else if (kinds.x == 1u && ((kinds.y & 256u) == 0u)) {
                float4 rx = instances[iid].radiiX;
                float4 ry = instances[iid].radiiY;
                fastKind = 4u;
                data0 = shape;
                data1 = float4(
                    shape.x + max(rx.x, rx.w) + 0.5,
                    shape.y + max(ry.x, ry.y) + 0.5,
                    shape.z - max(rx.y, rx.z) - 0.5,
                    shape.w - max(ry.z, ry.w) - 0.5);
            } else if (kinds.x == 2u && ((kinds.y & 256u) == 0u)) {
                float4 tex = instances[iid].tex;
                if (tex.z > tex.x && tex.w > tex.y) {
                    float4 rx = instances[iid].radiiX;
                    float4 ry = instances[iid].radiiY;
                    float lw = tex.x - shape.x, lh = tex.y - shape.y;
                    float4 irx = max(rx - lw, 0.0), iry = max(ry - lh, 0.0);
                    fastKind = 6u;
                    data0 = shape;
                    data1 = tex;
                    data2 = float4(
                        max(shape.x + max(rx.x, rx.w), tex.x + max(irx.x, irx.w)),
                        max(shape.y + max(ry.x, ry.y), tex.y + max(iry.x, iry.y)),
                        min(shape.z - max(rx.y, rx.z), tex.z - max(irx.y, irx.z)),
                        min(shape.w - max(ry.z, ry.w), tex.w - max(iry.z, iry.w)));
                }
            }
        }
    }

    VOut o;
    o.position = float4((pos.x - u.target.x) * u.target.z - 1.0, 1.0 - (pos.y - u.target.y) * u.target.w, 0.0, 1.0);
    o.instance = iid;
    o.fastKind = fastKind;
    o.color = color;
    o.data0 = data0;
    o.data1 = data1;
    o.data2 = data2;
    return o;
}

// ---------------------------------------------------------------- 覆盖率

// 像素 [p-0.5, p+0.5]² 与矩形 r 的重叠面积（与软件后端 FillRect 相同）
static float rectCoverage(float4 r, float2 p)
{
    float2 lo = max(p - 0.5, r.xy);
    float2 hi = min(p + 0.5, r.zw);
    float2 o = max(hi - lo, 0.0);
    return o.x * o.y;
}

static float capsuleCoverage(float4 seg, float r, float2 p)
{
    float2 a = seg.xy;
    float2 ab = seg.zw - a;
    float ab2 = dot(ab, ab);
    float t = ab2 > 1e-6 ? clamp(dot(p - a, ab) / ab2, 0.0, 1.0) : 0.0;
    float2 d = p - (a + ab * t);
    return clamp(0.5 - (length(d) - r), 0.0, 1.0);
}

// 单位像素被半平面 { x : n·(x − c) ≤ s } 覆盖的精确面积；n 为单位向量，s 为像素中心到边界的有符号距离（内部为正）
static float halfPlaneCoverage(float2 n, float s)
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

static float segmentCoverage(float4 seg, float r, float capKind, float2 p)
{
    if (capKind < 0.5) return capsuleCoverage(seg, r, p);
    float2 a = seg.xy;
    float2 b = seg.zw;
    float2 ab = b - a;
    float len = length(ab);
    if (len <= 1e-5) {
        if (capKind < 1.5) return 0.0;
        return rectCoverage(float4(a.x - r, a.y - r, a.x + r, a.y + r), p);
    }
    float2 dir = ab / len;
    float2 n = float2(-dir.y, dir.x);
    float2 rel = p - 0.5 * (a + b);
    float hl = 0.5 * len + (capKind > 1.5 ? r : 0.0);
    float du = abs(dot(rel, dir));
    float dv = abs(dot(rel, n));
    float covU = clamp(halfPlaneCoverage(dir, hl - du) + halfPlaneCoverage(dir, hl + du) - 1.0, 0.0, 1.0);
    float covV = clamp(halfPlaneCoverage(n, r - dv) + halfPlaneCoverage(n, r + dv) - 1.0, 0.0, 1.0);
    return covU * covV;
}

static float2 cornerRadius(float4 r, float4 rx, float4 ry, float2 p, thread bool& left, thread bool& top)
{
    left = p.x < (r.x + r.z) * 0.5;
    top = p.y < (r.y + r.w) * 0.5;
    if (top) return left ? float2(rx.x, ry.x) : float2(rx.y, ry.y);
    return left ? float2(rx.w, ry.w) : float2(rx.z, ry.z);
}

static float roundRectCoverage(float4 r, float4 rx, float4 ry, float2 p)
{
    float base = rectCoverage(r, p);
    if (base <= 0.0) return 0.0;
    bool left, top;
    float2 rad = cornerRadius(r, rx, ry, p, left, top);
    if (rad.x <= 0.0 || rad.y <= 0.0) return base;
    float2 c = float2(left ? r.x + rad.x : r.z - rad.x, top ? r.y + rad.y : r.w - rad.y);
    float2 o = p - c;
    o = float2(left ? -o.x : o.x, top ? -o.y : o.y);   // 指向角外为正
    if (o.x <= 0.0 || o.y <= 0.0) return base;
    // 到椭圆的近似有符号距离（圆时精确）与法线
    float2 g = o / (rad * rad);
    float k1 = length(o / rad);
    float k2 = length(g);
    if (k2 <= 0.0) return base;
    float dist = k1 * (k1 - 1.0) / k2;
    float2 n = g / k2;
    return min(base, halfPlaneCoverage(n, -dist));
}

// One float4 per circle; base_instance points just past the shared batch header.
struct CircleOut {
    float4 position [[position]];
    float4 shape [[flat]];
    float4 color [[flat]];
    float2 radius [[flat]];
};

vertex CircleOut circle_vertex(uint vid [[vertex_id]], uint iid [[instance_id]], uint first [[base_instance]],
                               const device float4* stream [[buffer(0)]], constant QuadUniforms& u [[buffer(1)]])
{
    float4 clip = stream[first - 3];
    float4 shape = stream[iid];
    float2 lo = max(floor(shape.xy), clip.xy);
    float2 hi = min(ceil(shape.zw), clip.zw);
    float2 p = float2((vid & 1u) ? hi.x : lo.x, (vid & 2u) ? hi.y : lo.y);
    CircleOut o;
    o.position = float4((p.x - u.target.x) * u.target.z - 1.0, 1.0 - (p.y - u.target.y) * u.target.w, 0.0, 1.0);
    o.shape = shape;
    o.color = stream[first - 2];
    o.radius = stream[first - 1].xy;
    return o;
}

fragment float4 circle_fragment(CircleOut in [[stage_in]], constant QuadUniforms& u [[buffer(1)]])
{
    float2 p = in.position.xy + u.target.xy;
    return in.color * roundRectCoverage(in.shape, float4(in.radius.x), float4(in.radius.y), p);
}

// One float4 (ax, ay, bx, by) per segment; base_instance points just past the 3-float4 batch header.
struct CapsuleOut {
    float4 position [[position]];
    float4 seg [[flat]];
    float4 color [[flat]];
    float4 clip [[flat]];
    float2 params [[flat]];
};

vertex CapsuleOut capsule_vertex(uint vid [[vertex_id]], uint iid [[instance_id]], uint first [[base_instance]],
                                 const device float4* stream [[buffer(0)]], constant QuadUniforms& u [[buffer(1)]])
{
    float4 clip = stream[first - 3];
    float4 color = stream[first - 2];
    float4 prm = stream[first - 1];
    float4 seg = stream[iid];
    float2 a = seg.xy;
    float2 b2 = seg.zw;
    float r = prm.x + 1.0;
    float2 dir = b2 - a;
    float len = length(dir);
    float2 ux = len > 1e-5 ? dir / len : float2(1.0, 0.0);
    float2 nx = float2(-ux.y, ux.x);
    float2 endPt = (vid & 1u) ? (b2 + ux * r) : (a - ux * r);
    float side = (vid & 2u) ? 1.0 : -1.0;
    float2 p = endPt + nx * (side * r);
    CapsuleOut o;
    o.position = float4((p.x - u.target.x) * u.target.z - 1.0, 1.0 - (p.y - u.target.y) * u.target.w, 0.0, 1.0);
    o.seg = seg;
    o.color = color;
    o.clip = clip;
    o.params = prm.xy;
    return o;
}

fragment float4 capsule_fragment(CapsuleOut in [[stage_in]], constant QuadUniforms& u [[buffer(1)]])
{
    float2 p = in.position.xy + u.target.xy;
    if (p.x < in.clip.x || p.x > in.clip.z || p.y < in.clip.y || p.y > in.clip.w) return float4(0.0);
    return in.color * segmentCoverage(in.seg, in.params.x, in.params.y, p);
}

static float applyAliasing(float cov, uint paintBits)
{
    return (paintBits & 256u) != 0u ? (cov >= 0.5 ? 1.0 : 0.0) : cov;
}

// ---------------------------------------------------------------- 阴影（解析高斯模糊）

// Abramowitz–Stegun 7.1.26，最大误差 1.5e-7
static float erfApprox(float x)
{
    float a = abs(x);
    float t = 1.0 / (1.0 + 0.3275911 * a);
    float y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * exp(-a * a);
    return x < 0.0 ? -y : y;
}

// 标准差 sigma 的高斯分布在 (-inf, x] 上的积分
static float gaussCdf(float x, float sigma)
{
    return 0.5 + 0.5 * erfApprox(x * (0.70710678 / sigma));
}

// 圆角矩形在高度 y 处的水平范围
static float2 roundRectSpan(float4 r, float4 rx, float4 ry, float y)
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
    return float2(l, rr);
}

// 标准正态分布分位数近似（Abramowitz–Stegun 26.2.23，最大误差 4.5e-4）
static float normInv(float u)
{
    float p = clamp(u, 1e-6, 1.0 - 1e-6);
    float q = p < 0.5 ? p : 1.0 - p;
    float t = sqrt(-2.0 * log(q));
    float num = 2.515517 + t * (0.802853 + t * 0.010328);
    float den = 1.0 + t * (1.432788 + t * (0.189269 + t * 0.001308));
    float z = t - num / den;
    return p < 0.5 ? -z : z;
}

// [y0, y1] 上按高斯 CDF 空间 u = Φ((y - p.y) / σ) 做 6 点 Gauss-Legendre 求积：
// 纵向高斯核被解析吸收（小 σ 零走样，常宽矩形零误差），6 次采样精度高于 12 段中点法且 ALU 减半。
static float blurBand(float4 r, float4 rx, float4 ry, float sigma, float2 p, float y0, float y1)
{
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
        float2 span = roundRectSpan(r, rx, ry, y);
        sum += w * (gaussCdf(p.x - span.x, sigma) - gaussCdf(p.x - span.y, sigma));
    }
    return sum * uhalf;
}

// 圆角矩形覆盖率与各向同性高斯核的卷积：直边部分在 y 方向精确积分，圆角带按 6 点 Gauss-Legendre 求积
static float blurredRoundRect(float4 r, float4 rx, float4 ry, float sigma, float2 p)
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
    sum += blurBand(r, rx, ry, sigma, p, y0, min(y1, m0));
    float a = max(y0, m0), b = min(y1, m1);
    if (b > a) {
        float h = gaussCdf(p.x - r.x, sigma) - gaussCdf(p.x - r.z, sigma);
        sum += h * (gaussCdf(p.y - a, sigma) - gaussCdf(p.y - b, sigma));
    }
    sum += blurBand(r, rx, ry, sigma, p, max(y0, m1), y1);
    return clamp(sum, 0.0, 1.0);
}

static float shadowShape(QuadInstance q, float2 p)
{
    float sigma = q.extra.x;
    return sigma < 0.3 ? roundRectCoverage(q.shape, q.radiiX, q.radiiY, p)
                       : blurredRoundRect(q.shape, q.radiiX, q.radiiY, sigma, p);
}

// ---------------------------------------------------------------- 画刷

static float applySpread(float t, uint spread)
{
    if (spread == 1u) return t - floor(t);
    if (spread == 2u) {
        float m = fmod(t, 2.0);
        if (m < 0.0) m += 2.0;
        return m > 1.0 ? 2.0 - m : m;
    }
    return clamp(t, 0.0, 1.0);
}

// 双点锥形渐变（QuadPaint.TwoPointConical）：取 r0 + t·dr ≥ 0 的最大根；无解返回 false（像素透明）。
// 不用 NaN 表示无解：着色器按快速数学编译，NaN 的比较与 isnan 不可靠。
static bool twoPointConical(float2 q, float4 e, float a, thread float& t)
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

static float4 gradientColor(QuadInstance q, float2 p, uint kind, uint spread, texture2d<float> lut)
{
    float3 hp = float3(p, 1.0);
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
        if (!twoPointConical(float2(qx, qy), q.extra, q.paint1.w, tc)) return float4(0.0);
        t = applySpread(tc, spread);
    } else {
        float qy = dot(q.paint1.xyz, hp);
        const float twoPi = 6.28318530718;
        float a = fmod(atan2(qy, qx) - q.paint1.w, twoPi);
        if (a < 0.0) a += twoPi;
        t = applySpread((a / twoPi - q.extra.x) * q.extra.y, spread);   // 转数 → t（Extra.xy，见 QuadPaint.Conic）
    }
    uint row = uint(q.paint0.w);
    float f = t * 255.0;
    int k = int(f);
    if (k >= 255) return lut.read(uint2(255, row));
    if (k < 0) return lut.read(uint2(0, row));
    float4 c0 = lut.read(uint2(k, row));
    float4 c1 = lut.read(uint2(k + 1, row));
    return c0 + (c1 - c0) * (f - float(k));
}

// 位图采样（QuadPaint.Image，与软件后端 ImageShader 相同）：(u, v) = (paint0·(p,1), paint1·(p,1)) 为纹素坐标；
// extra = 纹素下标的钳制范围 (x0, y0, x1, y1)（含两端）；mode 0 = 最近，1 = 双线性；paint1.w = 不透明度。
// 下标先在浮点域钳制再转整数（巨大或越界的坐标也只会读到钳制范围内的纹素）。
static float4 imageColor(QuadInstance q, float2 p, uint paintBits, texture2d<float> img)
{
    uint mode = (paintBits >> 4) & 15u;
    float3 hp = float3(p, 1.0);
    float2 uv = float2(dot(q.paint0.xyz, hp), dot(q.paint1.xyz, hp));
    float2 lo = q.extra.xy, hi = q.extra.zw;
    float4 c;
    if (mode == 0u) {
        c = img.read(uint2(clamp(floor(uv), lo, hi)));
    } else {
        float2 f = uv - 0.5;
        float2 i0 = floor(f);
        float2 t = clamp(f - i0, 0.0, 1.0);
        uint2 a = uint2(clamp(i0, lo, hi));
        uint2 b = uint2(clamp(i0 + 1.0, lo, hi));
        float4 c00 = img.read(uint2(a.x, a.y));
        float4 c10 = img.read(uint2(b.x, a.y));
        float4 c01 = img.read(uint2(a.x, b.y));
        float4 c11 = img.read(uint2(b.x, b.y));
        float4 top = c00 + (c10 - c00) * t.x;
        float4 bottom = c01 + (c11 - c01) * t.x;
        c = top + (bottom - top) * t.y;
    }
    if ((paintBits & 512u) != 0u) c.rgb *= c.a;
    return c * q.paint1.w;
}

// ---------------------------------------------------------------- 混合（W3C Compositing 1）

static float hardLight(float cs, float cb) { return cs <= 0.5 ? cb * 2.0 * cs : cb + (2.0 * cs - 1.0) - cb * (2.0 * cs - 1.0); }

static float softLight(float cs, float cb)
{
    if (cs <= 0.5) return cb - (1.0 - 2.0 * cs) * cb * (1.0 - cb);
    float d = cb <= 0.25 ? ((16.0 * cb - 12.0) * cb + 4.0) * cb : sqrt(cb);
    return cb + (2.0 * cs - 1.0) * (d - cb);
}


static float luminosity(float3 c) { return 0.3 * c.x + 0.59 * c.y + 0.11 * c.z; }
static float saturation(float3 c) { return max(c.x, max(c.y, c.z)) - min(c.x, min(c.y, c.z)); }

static float3 clipColor(float3 c)
{
    float l = luminosity(c);
    float n = min(c.x, min(c.y, c.z));
    float x = max(c.x, max(c.y, c.z));
    if (n < 0.0) c = float3(l) + (c - float3(l)) * (l / (l - n));
    if (x > 1.0) c = float3(l) + (c - float3(l)) * ((1.0 - l) / (x - l));
    return c;
}

static float3 setLuminosity(float3 c, float l)
{
    return clipColor(c + float3(l - luminosity(c)));
}

static float3 setSaturation(float3 c, float s)
{
    float n = min(c.x, min(c.y, c.z));
    float x = max(c.x, max(c.y, c.z));
    if (!(x > n)) return float3(0.0);
    float k = s / (x - n);
    return float3(c.x == n ? 0.0 : (c.x == x ? s : (c.x - n) * k),
                  c.y == n ? 0.0 : (c.y == x ? s : (c.y - n) * k),
                  c.z == n ? 0.0 : (c.z == x ? s : (c.z - n) * k));
}

static float3 nonSeparable(float3 cs, float3 cb, uint mode)
{
    if (mode == 17u) return setLuminosity(setSaturation(cs, saturation(cb)), luminosity(cb));   // Hue
    if (mode == 18u) return setLuminosity(setSaturation(cb, saturation(cs)), luminosity(cb));   // Saturation
    if (mode == 19u) return setLuminosity(cs, luminosity(cb));                                  // Color
    return setLuminosity(cb, luminosity(cs));                                                   // Luminosity
}

static float blendChannel(float cs, float cb, float sa, float da, uint mode)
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

static float4 blendModes(float4 s, float4 d, uint mode)
{
    switch (mode) {
        case 0u: return s + d * (1.0 - s.w);           // SrcOver
        case 1u: return s;                              // Src
        case 2u: return float4(0.0);                    // Clear
        case 3u: return d * s.w;                        // DstIn
        case 4u: return d * (1.0 - s.w);                // DstOut
        case 5u: return min(float4(1.0), s + d);        // Plus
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
        float3 Cs = float3(sa > 0.0 ? s.x / sa : 0.0, sa > 0.0 ? s.y / sa : 0.0, sa > 0.0 ? s.z / sa : 0.0);
        float3 Cb = float3(da > 0.0 ? d.x / da : 0.0, da > 0.0 ? d.y / da : 0.0, da > 0.0 ? d.z / da : 0.0);
        float3 b = nonSeparable(Cs, Cb, mode);
        return float4(s.xyz * (1.0 - da) + d.xyz * (1.0 - sa) + (sa * da) * b,
                      sa + da - sa * da);
    }
    return float4(blendChannel(s.x, d.x, sa, da, mode),
                  blendChannel(s.y, d.y, sa, da, mode),
                  blendChannel(s.z, d.z, sa, da, mode),
                  sa + da - sa * da);
}

// ---------------------------------------------------------------- 滤镜（QuadShape.Filter，与软件后端的 FilterExecutor 逐步相同）

static float4 filterRead(texture2d<float> t, int2 c, float4 valid)
{
    if (c.x < int(valid.x) || c.y < int(valid.y) || c.x >= int(valid.z) || c.y >= int(valid.w)) return float4(0.0);
    return t.read(uint2(c));
}

static float4 applyColorMatrix(QuadInstance q, float4 c)
{
    float a = c.w;
    float4 u = a > 0.0 ? float4(c.xyz / a, a) : float4(0.0, 0.0, 0.0, a);
    float nr = clamp(dot(q.paint0, u) + q.extra.x, 0.0, 1.0);
    float ng = clamp(dot(q.paint1, u) + q.extra.y, 0.0, 1.0);
    float nb = clamp(dot(q.shape, u) + q.extra.z, 0.0, 1.0);
    float na = clamp(dot(q.radiiX, u) + q.extra.w, 0.0, 1.0);
    return float4(nr * na, ng * na, nb * na, na);
}

// ---------------------------------------------------------------- 液态玻璃（QuadFilterOp.Glass = 8，与 GlassMath / FilterExecutor.Glass 逐句相同）

static float glassPick(float4 v, int i) {
    return i == 0 ? v.x : (i == 1 ? v.y : (i == 2 ? v.z : v.w));
}

static void glassSdf(QuadInstance q, float2 u, thread float& s, thread float2& n) {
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
    n = float2(wx < 0.0 ? -nax : nax, wy < 0.0 ? -nay : nay);
    s = -d;
}

static float glassLens(float x) {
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

static float4 glassFetch(texture2d<float> t, int2 c, int2 vmin, int2 vmax) {
    if (c.x < vmin.x || c.y < vmin.y || c.x >= vmax.x || c.y >= vmax.y) return float4(0.0);
    return t.read(uint2(c));
}

static float4 glassBilinear(texture2d<float> t, float2 uv, int2 vmin, int2 vmax) {
    if (vmax.x <= vmin.x || vmax.y <= vmin.y) return float4(0.0);
    uv = clamp(uv, float2(vmin), float2(vmax - int2(1)));
    float2 f = floor(uv);
    int2 i0 = int2(f);
    float2 tt = uv - f;
    int2 i1 = min(i0 + int2(1), vmax - int2(1));
    float4 c00 = t.read(uint2(i0));
    float4 c10 = t.read(uint2(i1.x, i0.y));
    float4 c01 = t.read(uint2(i0.x, i1.y));
    float4 c11 = t.read(uint2(i1));
    float4 top = c00 + (c10 - c00) * tt.x;
    float4 bottom = c01 + (c11 - c01) * tt.x;
    return top + (bottom - top) * tt.y;
}

static float4 glassPass(QuadInstance q, int2 ip, texture2d<float> src) {
    int2 off = int2(q.tex.xy);
    int2 vmin = max(int2(q.radiiY.xy), int2(0));
    int2 vmax = min(int2(q.radiiY.zw), int2(int(src.get_width()), int(src.get_height())));
    float i11 = q.paint0.x;
    float i12 = q.paint0.y;
    float i21 = q.paint0.z;
    float i22 = q.paint0.w;
    float2 pc = float2(ip) + 0.5;
    float ux = pc.x * i11 + pc.y * i21 + q.paint1.x;
    float uy = pc.x * i12 + pc.y * i22 + q.paint1.y;
    float s;
    float2 n;
    glassSdf(q, float2(ux, uy), s, n);
    if (s < 0.0) return glassFetch(src, ip + off, vmin, vmax);
    float4 c;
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
        float2 dd = float2(dlx * q.clip.x + dly * q.clip.z, dlx * q.clip.y + dly * q.clip.w);
        float2 b = float2(ip + off);
        float4 cg = glassBilinear(src, b + dd, vmin, vmax);
        if (k > 0.0) {
            float4 cr = glassBilinear(src, b + dd * (1.0 - k), vmin, vmax);
            float4 cb = glassBilinear(src, b + dd * (1.0 + k), vmin, vmax);
            c = float4(cr.x, cg.y, cb.z, max(max(cr.w, cg.w), cb.w));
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
        c = float4(c.xyz + (float3(c.w) - c.xyz) * h, c.w);
    }
    return c;
}


static float4 filterPass(QuadInstance q, float2 p, int2 ip, texture2d<float> src, texture2d<float> src2)
{
    constexpr sampler linPix(coord::pixel, filter::linear, address::clamp_to_edge);
    uint op = q.kinds.z;
    int2 off = int2(q.tex.xy);
    if (op == 8u) return glassPass(q, ip, src);
    int2 srcSize = int2(int(src.get_width()), int(src.get_height()));
    int2 vmin = max(int2(q.radiiY.xy), int2(0));
    int2 vmax = min(int2(q.radiiY.zw), srcSize);
    if (op == 0u) {
        return applyColorMatrix(q, filterRead(src, ip + off, q.radiiY));
    }
    if (op == 1u) {
        int k = int(q.extra.x);
        int2 base = ip * k + off;
        float4 acc = float4(0.0);
        if (base.x >= vmin.x && base.y >= vmin.y && base.x + k <= vmax.x && base.y + k <= vmax.y) {
            int b = 0;
            for (; b + 1 < k; b += 2) {
                float py = float(base.y + b + 1);
                int a = 0;
                for (; a + 1 < k; a += 2)
                    acc += 4.0 * src.sample(linPix, float2(float(base.x + a + 1), py));
                if (a < k)
                    acc += 2.0 * src.sample(linPix, float2(float(base.x + a) + 0.5, py));
            }
            if (b < k) {
                float py = float(base.y + b) + 0.5;
                int a = 0;
                for (; a + 1 < k; a += 2)
                    acc += 2.0 * src.sample(linPix, float2(float(base.x + a + 1), py));
                if (a < k)
                    acc += src.read(uint2(base.x + a, base.y + b));
            }
        } else {
            int a0 = max(0, vmin.x - base.x);
            int a1 = min(k, vmax.x - base.x);
            int b0 = max(0, vmin.y - base.y);
            int b1 = min(k, vmax.y - base.y);
            for (int b = b0; b < b1; b++)
                for (int a = a0; a < a1; a++)
                    acc += src.read(uint2(base.x + a, base.y + b));
        }
        return acc / float(k * k);
    }
    if (op == 6u) {
        // 水平可分离降采样（1×k 硬件双线性加速）
        int k = int(q.extra.x);
        int bx = ip.x * k + off.x;
        int by = ip.y + off.y;
        float4 acc = float4(0.0);
        if (by >= vmin.y && by < vmax.y) {
            if (bx >= vmin.x && bx + k <= vmax.x) {
                float py = float(by) + 0.5;
                int a = 0;
                for (; a + 1 < k; a += 2)
                    acc += 2.0 * src.sample(linPix, float2(float(bx + a + 1), py));
                if (a < k)
                    acc += src.read(uint2(bx + a, by));
            } else {
                int a0 = max(0, vmin.x - bx);
                int a1 = min(k, vmax.x - bx);
                for (int a = a0; a < a1; a++)
                    acc += src.read(uint2(bx + a, by));
            }
        }
        return acc / float(k);
    }
    if (op == 7u) {
        // 垂直可分离降采样（k×1 硬件双线性加速）
        int k = int(q.extra.x);
        int bx = ip.x + off.x;
        int by = ip.y * k + off.y;
        float4 acc = float4(0.0);
        if (bx >= vmin.x && bx < vmax.x) {
            if (by >= vmin.y && by + k <= vmax.y) {
                float px = float(bx) + 0.5;
                int b = 0;
                for (; b + 1 < k; b += 2)
                    acc += 2.0 * src.sample(linPix, float2(px, float(by + b + 1)));
                if (b < k)
                    acc += src.read(uint2(bx, by + b));
            } else {
                int b0 = max(0, vmin.y - by);
                int b1 = min(k, vmax.y - by);
                for (int b = b0; b < b1; b++)
                    acc += src.read(uint2(bx, by + b));
            }
        }
        return acc / float(k);
    }
    if (op == 2u || op == 3u) {
        float inv = q.extra.x;
        int r = int(q.extra.y);
        bool isX = (op == 2u);
        int2 axis = isX ? int2(1, 0) : int2(0, 1);
        int2 cp = ip + off;
        float c = inv > 0.0 ? exp(-2.0 * inv) : 1.0;
        float d = inv > 0.0 ? exp(-inv) : 1.0;
        float g = d;
        int2 lo = cp - axis * r;
        int2 hi = cp + axis * r;
        if (lo.x >= vmin.x && lo.y >= vmin.y && hi.x < vmax.x && hi.y < vmax.y) {
            float2 fc = float2(cp) + 0.5;
            float2 fa = float2(axis);
            float4 acc = src.read(uint2(cp));
            int t = 1;
            for (; t + 1 <= r; t += 2) {
                float w1 = g; d *= c; g *= d;
                float w2 = g; d *= c; g *= d;
                float w12 = w1 + w2;
                float dist = float(t) + w2 / max(w12, 1e-20);
                acc += w12 * (src.sample(linPix, fc - fa * dist) + src.sample(linPix, fc + fa * dist));
            }
            if (t <= r) {
                acc += g * (src.read(uint2(cp - axis * t)) + src.read(uint2(cp + axis * t)));
            }
            return acc * q.extra.z;
        }
        int orth = isX ? cp.y : cp.x;
        if (orth < (isX ? vmin.y : vmin.x) || orth >= (isX ? vmax.y : vmax.x)) return float4(0.0);
        int pos = isX ? cp.x : cp.y;
        int pMin = isX ? vmin.x : vmin.y;
        int pMax = isX ? vmax.x : vmax.y;
        float4 acc = (pos >= pMin && pos < pMax) ? src.read(uint2(cp)) : float4(0.0);
        for (int t = 1; t <= r; t++) {
            float4 s = float4(0.0);
            if (pos - t >= pMin && pos - t < pMax) s += src.read(uint2(cp - axis * t));
            if (pos + t >= pMin && pos + t < pMax) s += src.read(uint2(cp + axis * t));
            acc += g * s;
            d *= c;
            g *= d;
        }
        return acc * q.extra.z;
    }
    if (op == 4u) {
        float k = q.extra.x;
        float2 uv = p / k - 0.5;
        float2 f = floor(uv);
        float2 t = uv - f;
        int2 i0 = int2(f) + off;
        if (i0.x >= vmin.x && i0.y >= vmin.y && i0.x + 1 < vmax.x && i0.y + 1 < vmax.y)
            return src.sample(linPix, float2(i0) + t + 0.5);
        float4 c00 = filterRead(src, i0, q.radiiY);
        float4 c10 = filterRead(src, i0 + int2(1, 0), q.radiiY);
        float4 c01 = filterRead(src, i0 + int2(0, 1), q.radiiY);
        float4 c11 = filterRead(src, i0 + int2(1, 1), q.radiiY);
        float4 top = c00 + (c10 - c00) * t.x;
        float4 bottom = c01 + (c11 - c01) * t.x;
        return top + (bottom - top) * t.y;
    }
    float4 c = filterRead(src, ip + off, q.radiiY);
    float s = filterRead(src2, ip + int2(q.paint0.xy), q.radiiX).w;
    return c + q.color * (s * (1.0 - c.w));
}

static float4 sampleLayer(QuadInstance q, float2 p, int2 ip, texture2d<float> coverageTex)
{
    uint mode = q.kinds.z;
    float4 src;
    if ((mode & 1u) != 0u) {
        float k = q.tex.z;
        float2 uv = p / k - 0.5;
        float2 f = floor(uv);
        float2 t = uv - f;
        int2 i0 = int2(f) + int2(q.tex.xy);
        int4 v = int4(q.radiiY);
        if (i0.x >= v.x && i0.y >= v.y && i0.x + 1 < v.z && i0.y + 1 < v.w) {
            constexpr sampler linPix(coord::pixel, filter::linear, address::clamp_to_edge);
            src = coverageTex.sample(linPix, float2(i0) + t + 0.5);
        } else {
            float4 c00 = filterRead(coverageTex, i0, q.radiiY);
            float4 c10 = filterRead(coverageTex, i0 + int2(1, 0), q.radiiY);
            float4 c01 = filterRead(coverageTex, i0 + int2(0, 1), q.radiiY);
            float4 c11 = filterRead(coverageTex, i0 + int2(1, 1), q.radiiY);
            float4 top = c00 + (c10 - c00) * t.x;
            float4 bottom = c01 + (c11 - c01) * t.x;
            src = top + (bottom - top) * t.y;
        }
    } else {
        src = coverageTex.read(uint2(ip + int2(q.tex.xy)));
    }
    if ((mode & 2u) != 0u) src = applyColorMatrix(q, src);
    return src;
}

static float applyClips(QuadInstance q, float2 p, int2 ip, float cov,
                        const device ClipShape* clips, texture2d<float> clipTex)
{
    if (q.clip.z != 0.0) cov *= clipTex.read(uint2(ip + int2(q.clip.xy))).r;
    if (q.clip.w != 0.0) {
        ClipShape c = clips[uint(q.clip.w) - 1u];
        float cc = roundRectCoverage(c.rect, c.radiiX, c.radiiY, p);
        cov *= c.flags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }
    return cov;
}

// ---------------------------------------------------------------- 片元（通用 + 特化入口）

// 纯滤镜通道专用入口（零阴影/混合/渐变分支，极低寄存器压力）
fragment float4 quad_fragment_filter(VOut in [[stage_in]],
                                     const device QuadInstance* instances [[buffer(0)]],
                                     constant QuadUniforms& u [[buffer(1)]],
                                     texture2d<float> coverageTex [[texture(0)]],
                                     texture2d<float> lutTex [[texture(1)]])
{
    QuadInstance q = instances[in.instance];
    float2 p = in.position.xy + u.target.xy;
    int2 ip = int2(floor(p));
    return filterPass(q, p, ip, coverageTex, lutTex);
}

// 玻璃不走通用滤镜分发；着色器只需要源纹理与已预计算的实例参数。
fragment float4 quad_fragment_glass(VOut in [[stage_in]],
                                    const device QuadInstance* instances [[buffer(0)]],
                                    constant QuadUniforms& u [[buffer(1)]],
                                    texture2d<float> coverageTex [[texture(0)]]) {
    QuadInstance q = instances[in.instance];
    int2 ip = int2(floor(in.position.xy + u.target.xy));
    return glassPass(q, ip, coverageTex);
}

// 轻量常规绘制入口（无解析阴影、无滤镜、无高级混合，提升 Apple Silicon SIMD 占用率）
// 纯色和字形混合批次直接消费顶点已算好的分类，避免通用管线中渐变、图片和裁剪分支的寄存器开销。
// 由 FrameEncoder.CanUseSolidQuads 保证 fastKind 只可能是 1、2、3、4。
fragment float4 quad_fragment_solid(VOut in [[stage_in]],
                                    const device QuadInstance* instances [[buffer(0)]],
                                    constant QuadUniforms& u [[buffer(1)]],
                                    texture2d<float> coverageTex [[texture(0)]])
{
    if (in.fastKind == 1u) return in.color;
    float2 p = in.position.xy + u.target.xy;
    if (in.fastKind == 3u) {
        int2 ip = int2(floor(p));
        float cov = coverageTex.read(uint2(ip + int2(in.data0.xy))).r;
        return in.color * cov;
    }
    if (in.fastKind == 4u) {
        bool inX = p.x >= in.data1.x && p.x <= in.data1.z;
        bool inY = p.y >= in.data1.y && p.y <= in.data1.w;
        if (inX && inY) return in.color;
        if (!inX && !inY) {
            float4 rx = instances[in.instance].radiiX;
            float4 ry = instances[in.instance].radiiY;
            return in.color * roundRectCoverage(in.data0, rx, ry, p);
        }
    }
    return in.color * rectCoverage(in.data0, p);
}

fragment float4 quad_fragment_fast(VOut in [[stage_in]],
                                   const device QuadInstance* instances [[buffer(0)]],
                                   constant QuadUniforms& u [[buffer(1)]],
                                   const device ClipShape* clips [[buffer(2)]],
                                   texture2d<float> coverageTex [[texture(0)]],
                                   texture2d<float> lutTex [[texture(1)]],
                                   texture2d<float> clipTex [[texture(2)]])
{
    if (in.fastKind == 1u) return in.color;
    float2 p = in.position.xy + u.target.xy;
    if (in.fastKind == 3u) {
        int2 ip = int2(floor(p));
        float cov = coverageTex.read(uint2(ip + int2(in.data0.xy))).r;
        return in.color * cov;
    }
    if (in.fastKind == 4u) {
        bool inX = p.x >= in.data1.x && p.x <= in.data1.z;
        bool inY = p.y >= in.data1.y && p.y <= in.data1.w;
        if (inX && inY) return in.color;
        if (inX || inY) return in.color * rectCoverage(in.data0, p);
        float4 rx = instances[in.instance].radiiX;
        float4 ry = instances[in.instance].radiiY;
        return in.color * roundRectCoverage(in.data0, rx, ry, p);
    }
    if (in.fastKind == 2u) return in.color * rectCoverage(in.data0, p);
    if (in.fastKind == 5u) return in.color * segmentCoverage(in.data0, in.data1.x, in.data1.z, p);
    if (in.fastKind == 6u) {
        bool inX = p.x >= in.data2.x && p.x <= in.data2.z;
        bool inY = p.y >= in.data2.y && p.y <= in.data2.w;
        if (inX || inY)
            return in.color * clamp(rectCoverage(in.data0, p) - rectCoverage(in.data1, p), 0.0, 1.0);
        float4 rx = instances[in.instance].radiiX;
        float4 ry = instances[in.instance].radiiY;
        float lw = in.data1.x - in.data0.x, lh = in.data1.y - in.data0.y;
        float4 irx = max(rx - lw, 0.0), iry = max(ry - lh, 0.0);
        float outer = roundRectCoverage(in.data0, rx, ry, p);
        float inner = roundRectCoverage(in.data1, irx, iry, p);
        return in.color * clamp(outer - inner, 0.0, 1.0);
    }

    QuadInstance q = instances[in.instance];
    int2 ip = int2(floor(p));
    uint shape = q.kinds.x;
    uint paintBits = q.kinds.y;
    float cov;
    float4 src;
    if (shape == 4u) {
        src = sampleLayer(q, p, ip, coverageTex);
        cov = q.color.x;
    } else {
        if (shape == 0u) cov = rectCoverage(q.shape, p);
        else if (shape == 1u) cov = applyAliasing(roundRectCoverage(q.shape, q.radiiX, q.radiiY, p), paintBits);
        else if (shape == 2u) {
            float lw = q.tex.x - q.shape.x, lh = q.tex.y - q.shape.y;
            float4 irx = max(q.radiiX - lw, 0.0), iry = max(q.radiiY - lh, 0.0);
            float outer = roundRectCoverage(q.shape, q.radiiX, q.radiiY, p);
            float inner = (q.tex.z > q.tex.x && q.tex.w > q.tex.y) ? roundRectCoverage(q.tex, irx, iry, p) : 0.0;
            cov = applyAliasing(clamp(outer - inner, 0.0, 1.0), paintBits);
        } else if (shape == 3u) {
            int2 tc = ip + int2(q.tex.xy);
            if (q.tex.z > 0.0) tc = clamp(tc, int2(q.shape.xy), int2(q.shape.zw));
            cov = coverageTex.read(uint2(tc)).r;
        } else if (shape == 8u) {
            if (p.x < q.bounds.x || p.x > q.bounds.z || p.y < q.bounds.y || p.y > q.bounds.w) cov = 0.0;
            else cov = applyAliasing(segmentCoverage(q.shape, q.extra.x, q.extra.z, p), paintBits);
        } else {
            // 清晰内阴影（sigma < 0.3，例如 Apple Glass 1px 高光边）：无需 blurredRoundRect 解析积分
            float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
            cov = box <= 0.0 ? 0.0 : (1.0 - roundRectCoverage(q.shape, q.radiiX, q.radiiY, p)) * box;
        }
        uint paint = paintBits & 15u;
        if (paint == 0u) src = q.color;
        else if (paint == 5u) src = imageColor(q, p, paintBits, lutTex);
        else src = gradientColor(q, p, paint, (paintBits >> 4) & 15u, lutTex);
    }
    cov = applyClips(q, p, ip, cov, clips, clipTex);
    return src * cov;
}

fragment float4 quad_fragment(VOut in [[stage_in]],
                              const device QuadInstance* instances [[buffer(0)]],
                              constant QuadUniforms& u [[buffer(1)]],
                              const device ClipShape* clips [[buffer(2)]],
                              texture2d<float> coverageTex [[texture(0)]],
                              texture2d<float> lutTex [[texture(1)]],
                              texture2d<float> clipTex [[texture(2)]],
                              texture2d<float> dstTex [[texture(3)]])
{
    if (in.fastKind == 1u) return in.color;
    float2 p = in.position.xy + u.target.xy;
    if (in.fastKind == 3u) {
        int2 ip = int2(floor(p));
        float cov = coverageTex.read(uint2(ip + int2(in.data0.xy))).r;
        return in.color * cov;
    }
    if (in.fastKind == 4u) {
        bool inX = p.x >= in.data1.x && p.x <= in.data1.z;
        bool inY = p.y >= in.data1.y && p.y <= in.data1.w;
        if (inX && inY) return in.color;
        if (inX || inY) return in.color * rectCoverage(in.data0, p);
        float4 rx = instances[in.instance].radiiX;
        float4 ry = instances[in.instance].radiiY;
        return in.color * roundRectCoverage(in.data0, rx, ry, p);
    }
    if (in.fastKind == 2u) return in.color * rectCoverage(in.data0, p);
    if (in.fastKind == 5u) return in.color * segmentCoverage(in.data0, in.data1.x, in.data1.z, p);
    if (in.fastKind == 6u) {
        bool inX = p.x >= in.data2.x && p.x <= in.data2.z;
        bool inY = p.y >= in.data2.y && p.y <= in.data2.w;
        if (inX || inY)
            return in.color * clamp(rectCoverage(in.data0, p) - rectCoverage(in.data1, p), 0.0, 1.0);
        float4 rx = instances[in.instance].radiiX;
        float4 ry = instances[in.instance].radiiY;
        float lw = in.data1.x - in.data0.x, lh = in.data1.y - in.data0.y;
        float4 irx = max(rx - lw, 0.0), iry = max(ry - lh, 0.0);
        float outer = roundRectCoverage(in.data0, rx, ry, p);
        float inner = roundRectCoverage(in.data1, irx, iry, p);
        return in.color * clamp(outer - inner, 0.0, 1.0);
    }

    QuadInstance q = instances[in.instance];
    int2 ip = int2(floor(p));
    uint shape = q.kinds.x;
    uint paintBits = q.kinds.y;
    float cov = 1.0;
    float4 src;

    if (shape == 7u) {
        return filterPass(q, p, ip, coverageTex, lutTex);
    }
    if (shape == 4u) {
        src = sampleLayer(q, p, ip, coverageTex);
        cov = q.color.x;
    } else {
        switch (shape) {
            case 0u: cov = rectCoverage(q.shape, p); break;
            case 1u: cov = applyAliasing(roundRectCoverage(q.shape, q.radiiX, q.radiiY, p), paintBits); break;
            case 2u: {
                float lw = q.tex.x - q.shape.x, lh = q.tex.y - q.shape.y;
                float4 irx = max(q.radiiX - lw, 0.0), iry = max(q.radiiY - lh, 0.0);
                float outer = roundRectCoverage(q.shape, q.radiiX, q.radiiY, p);
                float inner = (q.tex.z > q.tex.x && q.tex.w > q.tex.y) ? roundRectCoverage(q.tex, irx, iry, p) : 0.0;
                cov = applyAliasing(clamp(outer - inner, 0.0, 1.0), paintBits);
                break;
            }
            case 3u: {
                int2 tc = ip + int2(q.tex.xy);
                if (q.tex.z > 0.0) tc = clamp(tc, int2(q.shape.xy), int2(q.shape.zw));
                cov = coverageTex.read(uint2(tc)).r;
                break;
            }
            case 5u: {
                // 外阴影：被盒子完全盖住的像素不必求模糊
                float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
                cov = box >= 1.0 ? 0.0 : shadowShape(q, p) * (1.0 - box);
                break;
            }
            case 8u: {
                if (p.x < q.bounds.x || p.x > q.bounds.z || p.y < q.bounds.y || p.y > q.bounds.w) cov = 0.0;
                else cov = applyAliasing(segmentCoverage(q.shape, q.extra.x, q.extra.z, p), paintBits);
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
        else if (paint == 5u) src = imageColor(q, p, paintBits, lutTex);
        else src = gradientColor(q, p, paint, (paintBits >> 4) & 15u, lutTex);
    }
    cov = applyClips(q, p, ip, cov, clips, clipTex);

    uint blend = q.kinds.w;
    if (blend == 0u) return src * cov;
    float4 d = dstTex.read(uint2(ip - int2(u.dst.xy)));
    float4 r = blendModes(src, d, blend - 1u);
    return d + (r - d) * cov;
}

// ---------------------------------------------------------------- 透视四边形（GpuPipelineKind.PerspectiveQuad）

struct PerspectiveQuadInstance {
    float4 v0;
    float4 v1;
    float4 v2;
    float4 v3;
    float4 vCoord;
    float4 texClamp;
    float4 clip;
    float4 params;
};

struct PerspectiveVOut {
    float4 position [[position]];
    float2 uv;
    float4 edgeDist [[center_no_perspective]];
    uint instance [[flat]];
};

static float perspectiveEdgeDist(float2 p, float2 a, float2 b, float orient)
{
    float2 e = b - a;
    float len = length(e);
    if (len < 1e-5) return 100.0;
    float2 n = float2(-e.y, e.x) * (orient / len);
    return dot(p - a, n);
}

vertex PerspectiveVOut perspective_quad_vertex(uint vid [[vertex_id]], uint iid [[instance_id]],
                                               const device PerspectiveQuadInstance* instances [[buffer(0)]],
                                               constant QuadUniforms& u [[buffer(1)]])
{
    PerspectiveQuadInstance q = instances[iid];
    float4 v;
    float vy;
    if (vid == 0u) { v = q.v0; vy = q.vCoord.x; }
    else if (vid == 1u) { v = q.v1; vy = q.vCoord.y; }
    else if (vid == 2u) { v = q.v2; vy = q.vCoord.z; }
    else { v = q.v3; vy = q.vCoord.w; }
    float w = v.w;
    PerspectiveVOut o;
    o.position = float4((v.x - u.target.x * w) * u.target.z - w,
                        w - (v.y - u.target.y * w) * u.target.w,
                        0.0, w);
    o.uv = float2(v.z, vy);
    if (q.params.w != 0.0) {
        float2 p0 = q.v0.xy / q.v0.w;
        float2 p1 = q.v1.xy / q.v1.w;
        float2 p2 = q.v2.xy / q.v2.w;
        float2 p3 = q.v3.xy / q.v3.w;
        float2 pv = v.xy / w;
        float2 d1 = p1 - p0, d2 = p3 - p0, d3 = p2 - p0;
        float area = (d1.x * d2.y - d1.y * d2.x) + (d2.x * d3.y - d2.y * d3.x);
        float orient = area >= 0.0 ? 1.0 : -1.0;
        o.edgeDist = float4(
            perspectiveEdgeDist(pv, p0, p1, orient),
            perspectiveEdgeDist(pv, p1, p3, orient),
            perspectiveEdgeDist(pv, p3, p2, orient),
            perspectiveEdgeDist(pv, p2, p0, orient));
    } else {
        o.edgeDist = float4(100.0);
    }
    o.instance = iid;
    return o;
}

fragment float4 perspective_quad_fragment(PerspectiveVOut in [[stage_in]],
                                          const device PerspectiveQuadInstance* instances [[buffer(0)]],
                                          constant QuadUniforms& u [[buffer(1)]],
                                          const device ClipShape* clips [[buffer(2)]],
                                          texture2d<float> srcTex [[texture(0)]],
                                          texture2d<float> clipTex [[texture(2)]],
                                          texture2d<float> dstTex [[texture(3)]])
{
    PerspectiveQuadInstance q = instances[in.instance];
    float2 p = in.position.xy + u.target.xy;
    int2 ip = int2(floor(p));
    uint flags = uint(q.params.z);
    float2 lo = q.texClamp.xy, hi = q.texClamp.zw;
    float4 src;
    if ((flags & 1u) == 0u) {
        src = srcTex.read(uint2(clamp(floor(in.uv), lo, hi)));
    } else {
        constexpr sampler linearPixelSampler(coord::pixel, filter::linear, address::clamp_to_edge);
        src = srcTex.sample(linearPixelSampler, clamp(in.uv, lo + 0.5, hi + 0.5));
    }
    if ((flags & 2u) != 0u) src.rgb *= src.a;

    float cov = q.params.x;
    if (q.params.w != 0.0) {
        float4 ec = clamp(in.edgeDist + 0.5, 0.0, 1.0);
        cov *= (ec.x * ec.y) * (ec.z * ec.w);
    }
    if (q.clip.z != 0.0) cov *= clipTex.read(uint2(ip + int2(q.clip.xy))).r;
    if (q.clip.w != 0.0) {
        ClipShape c = clips[uint(q.clip.w) - 1u];
        float cc = roundRectCoverage(c.rect, c.radiiX, c.radiiY, p);
        cov *= c.flags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }

    uint blend = uint(q.params.y);
    if (blend == 0u) return src * cov;
    float4 d = dstTex.read(uint2(ip - int2(u.dst.xy)));
    float4 r = blendModes(src, d, blend - 1u);
    return d + (r - d) * cov;
}

// ---------------------------------------------------------------- 三角形网格（GpuPipelineKind.TriangleMesh，#324）

struct TriangleMeshInstance {
    float4 v0;
    float4 v1;
    float4 v2;
    float4 c0;
    float4 c1;
    float4 c2;
    float4 texClamp;
    float4 clip;
    float4 params;
};

struct TriangleMeshVOut {
    float4 position [[position]];
    float4 color;
    float2 uv;
    uint instance [[flat]];
};

vertex TriangleMeshVOut triangle_mesh_vertex(uint vid [[vertex_id]], uint iid [[instance_id]],
                                             const device TriangleMeshInstance* instances [[buffer(0)]],
                                             constant QuadUniforms& u [[buffer(1)]])
{
    TriangleMeshInstance t = instances[iid];
    float4 v;
    float4 c;
    if (vid == 0u) { v = t.v0; c = t.c0; }
    else if (vid == 1u) { v = t.v1; c = t.c1; }
    else { v = t.v2; c = t.c2; }
    TriangleMeshVOut o;
    o.position = float4((v.x - u.target.x) * u.target.z - 1.0,
                        1.0 - (v.y - u.target.y) * u.target.w,
                        0.0, 1.0);
    o.color = c;
    o.uv = v.zw;
    o.instance = iid;
    return o;
}

fragment float4 triangle_mesh_fragment(TriangleMeshVOut in [[stage_in]],
                                       const device TriangleMeshInstance* instances [[buffer(0)]],
                                       constant QuadUniforms& u [[buffer(1)]],
                                       const device ClipShape* clips [[buffer(2)]],
                                       texture2d<float> lutTex [[texture(1)]],
                                       texture2d<float> clipTex [[texture(2)]],
                                       texture2d<float> dstTex [[texture(3)]])
{
    TriangleMeshInstance t = instances[in.instance];
    float2 p = in.position.xy + u.target.xy;
    int2 ip = int2(floor(p));
    uint flags = uint(t.params.z + 0.5);
    float4 src = in.color;
    if ((flags & 1u) != 0u) {
        float2 lo = t.texClamp.xy, hi = t.texClamp.zw;
        float4 texel;
        if ((flags & 2u) == 0u) {
            texel = lutTex.read(uint2(clamp(floor(in.uv), lo, hi)));
        } else {
            constexpr sampler linearPixelSampler(coord::pixel, filter::linear, address::clamp_to_edge);
            texel = lutTex.sample(linearPixelSampler, clamp(in.uv, lo + 0.5, hi + 0.5));
        }
        src *= texel;
    }
    src = clamp(src, 0.0, 1.0);

    float cov = t.params.x;
    if (t.clip.z != 0.0) cov *= clipTex.read(uint2(ip + int2(t.clip.xy))).r;
    if (t.clip.w != 0.0) {
        ClipShape c = clips[uint(t.clip.w) - 1u];
        float cc = roundRectCoverage(c.rect, c.radiiX, c.radiiY, p);
        cov *= c.flags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }

    uint blend = uint(t.params.y + 0.5);
    if (blend == 0u) return src * cov;
    float4 d = dstTex.read(uint2(ip - int2(u.dst.xy)));
    float4 r = blendModes(src, d, blend - 1u);
    return d + (r - d) * cov;
}
""";

    // Apple Silicon（MTLGPUFamilyApple4+）帧缓冲片上直读扩展：在 TBDR tile memory 内直接读 color(0)，零 DstCopy 与零 Pass 打断
    internal const string FbFetchExtension = """

#if defined(__ENVIRONMENT_MAC_OS_X_VERSION_MIN_REQUIRED__)
// Bgra8Unorm 窗口上的整帧纯色批次。每个像素只由一个线程按原始绘制顺序写一次。
// 每块 16×16，tiles 的前缀是各块的链头，其余项为 (实例下标 << 16) | 下一项。
// 与 MetalCommandList.Rows 的 32 B 紧凑字形对应。行槽在已完成提交的共享 MTLBuffer 后半部，
// 只在实例下标最高位被设置时读取；旧的纯色批次仍只读取前半部的普通实例和 tiles。
struct ResidentMask { ushort4 bounds; int2 uv; float4 color; };
kernel void quad_solid_rows(const device QuadInstance* instances [[buffer(0)]],
                             const device uint* tiles [[buffer(1)]],
                             constant float4& clear [[buffer(2)]],
                             texture2d<float, access::read> mask [[texture(0)]],
                             texture2d<float, access::write> target [[texture(1)]],
                             uint2 xy [[thread_position_in_grid]])
{
    uint w = target.get_width();
    if (xy.x >= w || xy.y >= target.get_height()) return;
    uint tile = (xy.y >> 4) * ((w + 15u) >> 4) + (xy.x >> 4);
    float2 p = float2(xy) + 0.5f;
    float4 dst = rint(saturate(clear) * 255.0f) / 255.0f;
    for (uint node = tiles[tile] & 65535u; node != 0u; ) {
        uint pair = tiles[node];
        node = pair & 65535u;
        uint refId = pair >> 16;
        float cov;
        float4 color;
        if ((refId & 0x8000u) != 0u) {
            uint slot = (refId >> 7) & 31u;
            const device uchar* base = (const device uchar*)instances;
            int dy = ((const device int*)(base + 98176))[slot];
            const device ResidentMask& g = ((const device ResidentMask*)(base + 98304))[slot * 96u + (refId & 127u)];
            int2 at = int2(xy) - int2(0, dy);
            int4 bounds = int4(g.bounds);
            if (any(at < bounds.xy) || any(at >= bounds.zw)) continue;
            cov = mask.read(uint2(at + g.uv)).r;
            color = g.color;
        } else {
            const device QuadInstance& q = instances[refId];
            float4 bounds = q.bounds;
            if (any(p < bounds.xy) || any(p >= bounds.zw)) continue;
            if (q.kinds.x == 3u) cov = mask.read(uint2(int2(xy) + int2(q.tex.xy))).r;
            else if (q.kinds.x == 1u) cov = roundRectCoverage(q.shape, q.radiiX, q.radiiY, p);
            else cov = rectCoverage(q.shape, p);
            color = q.color;
        }
        // BGRA8Unorm 光栅混合在计算因子前钳制片元输出，含超出 sRGB 范围的自绘颜色。
        float4 src = saturate(color * cov);
        dst = rint(saturate(src + dst * (1.0f - src.a)) * 255.0f) / 255.0f;
    }
    target.write(dst, xy);
}
#endif

fragment float4 quad_fragment_fbfetch(VOut in [[stage_in]],
                                      float4 fbColor [[color(0)]],
                                      const device QuadInstance* instances [[buffer(0)]],
                                      constant QuadUniforms& u [[buffer(1)]],
                                      const device ClipShape* clips [[buffer(2)]],
                                      texture2d<float> coverageTex [[texture(0)]],
                                      texture2d<float> lutTex [[texture(1)]],
                                      texture2d<float> clipTex [[texture(2)]])
{
    QuadInstance q = instances[in.instance];
    float2 p = in.position.xy + u.target.xy;
    int2 ip = int2(floor(p));
    uint shape = q.kinds.x;
    uint paintBits = q.kinds.y;
    float cov = 1.0;
    float4 src;

    if (shape == 4u) {
        src = sampleLayer(q, p, ip, coverageTex);
        cov = q.color.x;
    } else {
        switch (shape) {
            case 0u: cov = rectCoverage(q.shape, p); break;
            case 1u: cov = applyAliasing(roundRectCoverage(q.shape, q.radiiX, q.radiiY, p), paintBits); break;
            case 2u: {
                float lw = q.tex.x - q.shape.x, lh = q.tex.y - q.shape.y;
                float4 irx = max(q.radiiX - lw, 0.0), iry = max(q.radiiY - lh, 0.0);
                float outer = roundRectCoverage(q.shape, q.radiiX, q.radiiY, p);
                float inner = (q.tex.z > q.tex.x && q.tex.w > q.tex.y) ? roundRectCoverage(q.tex, irx, iry, p) : 0.0;
                cov = applyAliasing(clamp(outer - inner, 0.0, 1.0), paintBits);
                break;
            }
            case 3u: {
                int2 tc = ip + int2(q.tex.xy);
                if (q.tex.z > 0.0) tc = clamp(tc, int2(q.shape.xy), int2(q.shape.zw));
                cov = coverageTex.read(uint2(tc)).r;
                break;
            }
            case 5u: {
                float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
                cov = box >= 1.0 ? 0.0 : shadowShape(q, p) * (1.0 - box);
                break;
            }
            case 8u: {
                if (p.x < q.bounds.x || p.x > q.bounds.z || p.y < q.bounds.y || p.y > q.bounds.w) cov = 0.0;
                else cov = applyAliasing(segmentCoverage(q.shape, q.extra.x, q.extra.z, p), paintBits);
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
        else if (paint == 5u) src = imageColor(q, p, paintBits, lutTex);
        else src = gradientColor(q, p, paint, (paintBits >> 4) & 15u, lutTex);
    }
    cov = applyClips(q, p, ip, cov, clips, clipTex);

    uint blend = q.kinds.w;
    if (blend == 0u) return src * cov + fbColor * (1.0 - src.w * cov);
    float4 r = blendModes(src, fbColor, blend - 1u);
    return fbColor + (r - fbColor) * cov;
}
""";

    // 单独编译的 LCD 双源混合片元函数，不改变预编译 .metallib 源指纹。
    public const string LcdExtension = """

struct LcdOut {
    float4 color0 [[color(0), index(0)]];
    float4 color1 [[color(0), index(1)]];
};

fragment LcdOut quad_fragment_lcd(VOut in [[stage_in]],
                                  const device QuadInstance* instances [[buffer(0)]],
                                  constant QuadUniforms& u [[buffer(1)]],
                                  const device ClipShape* clips [[buffer(2)]],
                                  texture2d<float> coverageTex [[texture(0)]],
                                  texture2d<float> lutTex [[texture(1)]],
                                  texture2d<float> clipTex [[texture(2)]],
                                  texture2d<float> dstTex [[texture(3)]])
{
    float2 p = in.position.xy + u.target.xy;
    int2 ip = int2(floor(p));
    float3 cov;
    float3 rgb;
    if (in.fastKind == 3u) {
        cov = coverageTex.read(uint2(ip + int2(in.data0.xy))).rgb;
        if (in.data0.w > 0.5) cov = cov.bgr;
        rgb = in.color.rgb;
    } else {
        QuadInstance q = instances[in.instance];
        cov = coverageTex.read(uint2(ip + int2(q.tex.xy))).rgb;
        if (q.tex.w > 0.5) cov = cov.bgr;
        if (q.clip.z != 0.0) cov *= clipTex.read(uint2(ip + int2(q.clip.xy))).r;
        if (q.clip.w != 0.0) {
            ClipShape c = clips[uint(q.clip.w) - 1u];
            float cc = roundRectCoverage(c.rect, c.radiiX, c.radiiY, p);
            cov *= c.flags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
        }
        rgb = q.color.rgb;
    }
    float a = max(cov.r, max(cov.g, cov.b));
    LcdOut o;
    o.color0 = float4(rgb * cov, a);
    o.color1 = float4(cov, a);
    return o;
}
""";
}
