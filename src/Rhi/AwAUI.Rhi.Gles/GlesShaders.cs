using System;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Gles;

/// <summary>
/// 固定管线的 GLSL ES 3.00 源码（与 <c>MetalShaders</c> 一一对应，design/03 D10：手写、运行时编译）。
/// 实例与常量的布局见 <see cref="GpuQuadInstance"/>、<see cref="GpuQuadUniforms"/>；覆盖率与混合公式与软件后端一致。
/// <para>
/// 与 Metal 版的差异只在数据通路，不在算法：
/// </para>
/// <list type="bullet">
/// <item>实例数据走 11 个实例化顶点属性（location 0..10，divisor 1，stride 176），顶点着色器把 10 个字段以
/// <c>flat</c> varying 传给片元着色器（GLES 3.0 的片元着色器不能读顶点缓冲）。</item>
/// <item>常量走 std140 的 <c>QuadUniforms</c> UBO（绑定 0）。</item>
/// <item>片元坐标：x 取 <c>gl_FragCoord.x + target.x</c>；y 由顶点着色器把逻辑设备坐标插值传入，取所在像素的中心。
/// <b>不要读 <c>gl_FragCoord.y</c></b>：Mesa 上同一个着色器程序在离屏 FBO 与窗口默认帧缓冲之间切换、或窗口高度变化后，
/// 它仍按上一个目标翻转，内容会镜像或消失（#193、#226、#227）。</item>
/// <item>裁剪形状数组走 RGBA32F 纹理（每个形状 4 个纹素），没有 UBO 的 16 KB 上限。</item>
/// <item>所有纹素读取都先做纹理边界检查，越界返回透明黑（与 Metal 的 <c>texture.read</c> 一致）。</item>
/// </list>
/// 纹理槽位与 Metal 相同：0 覆盖率 / 图层，1 渐变表（位图绘制时为位图），2 裁剪蒙版，3 目标拷贝；裁剪形状用单独的 4 号单元。
/// </summary>
internal static class GlesShaders
{
    /// <summary>顶点着色器入口（GLSL 没有命名入口，保留与 Metal 对应的名字供诊断）。</summary>
    public const string VertexEntry = "main";

    public const string FragmentEntry = "main";

    /// <summary>实例数据的字节大小与顶点属性布局（供设备代码与测试共用）。</summary>
    public const int InstanceStride = GpuQuadInstance.SizeInBytes;

    public const int InstanceAttributeCount = 11;

    /// <summary><see cref="GpuPipelineKind.PerspectiveQuad"/> 实例数据的字节大小与顶点属性数量（8 × vec4 = 128 字节）。</summary>
    public const int PerspectiveInstanceStride = GpuPerspectiveQuadInstance.SizeInBytes;

    public const int PerspectiveInstanceAttributeCount = 8;

    /// <summary><see cref="GpuPipelineKind.TriangleMesh"/> 实例数据的字节大小与顶点属性数量（9 × vec4 = 144 字节，#324）。</summary>
    public const int TriangleMeshInstanceStride = GpuTriangleInstance.SizeInBytes;

    public const int TriangleMeshInstanceAttributeCount = 9;

    /// <summary>每个 <see cref="GpuClipShape"/> 在裁剪形状纹理里占用的纹素列数（64 字节 = 4 个 RGBA32F 纹素）。</summary>
    public const int ClipShapeTexels = 4;

    public const string VertexSource = """
#version 300 es
precision highp float;
precision highp int;

layout(std140) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

layout(location = 0) in vec4 aBounds;
layout(location = 1) in vec4 aShape;
layout(location = 2) in vec4 aRadiiX;
layout(location = 3) in vec4 aRadiiY;
layout(location = 4) in vec4 aColor;
layout(location = 5) in vec4 aPaint0;
layout(location = 6) in vec4 aPaint1;
layout(location = 7) in vec4 aTex;
layout(location = 8) in vec4 aClip;
layout(location = 9) in vec4 aExtra;
layout(location = 10) in uvec4 aKinds;

flat out vec4 vShape;
flat out vec4 vRadiiX;
flat out vec4 vRadiiY;
flat out vec4 vColor;
flat out vec4 vPaint0;
flat out vec4 vPaint1;
flat out vec4 vTex;
flat out vec4 vClip;
flat out vec4 vExtra;
flat out uvec4 vKinds;
out float vLogicalY;

void main()
{
    float x = (gl_VertexID & 1) != 0 ? aBounds.z : aBounds.x;
    float y = (gl_VertexID & 2) != 0 ? aBounds.w : aBounds.y;
    // u.target.w < 0 指示默认帧缓冲（FBO 0）直出：翻转 NDC y 使逻辑第 0 行落在窗口顶部；
    // u.target.w > 0 为离屏 FBO：逻辑行号 == FBO 行号（见 GlesCoordinates）。
    float ndcY = u.target.w < 0.0
        ? (1.0 + (y - u.target.y) * u.target.w)
        : ((y - u.target.y) * u.target.w - 1.0);
    gl_Position = vec4((x - u.target.x) * u.target.z - 1.0,
                       ndcY,
                       0.0, 1.0);
    vLogicalY = y;
    vShape = aShape;
    vRadiiX = aRadiiX;
    vRadiiY = aRadiiY;
    vColor = aColor;
    vPaint0 = aPaint0;
    vPaint1 = aPaint1;
    vTex = aTex;
    vClip = aClip;
    vExtra = aExtra;
    vKinds = aKinds;
}
""";

    public const string FragmentSource = """
#version 300 es
precision highp float;
precision highp int;
precision highp sampler2D;

layout(std140) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

uniform sampler2D coverageTex;
uniform sampler2D lutTex;
uniform sampler2D clipTex;
uniform sampler2D dstTex;
uniform sampler2D clipShapesTex;

flat in vec4 vShape;
flat in vec4 vRadiiX;
flat in vec4 vRadiiY;
flat in vec4 vColor;
flat in vec4 vPaint0;
flat in vec4 vPaint1;
flat in vec4 vTex;
flat in vec4 vClip;
flat in vec4 vExtra;
flat in uvec4 vKinds;
in float vLogicalY;

layout(location = 0) out vec4 fragColor;

struct QuadInstance {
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

// 纹理读取一律先检查边界：越界返回透明黑，与 Metal 的 texture.read 语义一致
vec4 readTex(sampler2D t, ivec2 c)
{
    ivec2 size = textureSize(t, 0);
    if (c.x < 0 || c.y < 0 || c.x >= size.x || c.y >= size.y) return vec4(0.0);
    return texelFetch(t, c, 0);
}

vec4 readClipShape(int index, int column)
{
    ivec2 size = textureSize(clipShapesTex, 0);
    if (index < 0 || index >= size.y || column < 0 || column >= size.x) return vec4(0.0);
    return texelFetch(clipShapesTex, ivec2(column, index), 0);
}

// ---------------------------------------------------------------- 覆盖率

// 像素 [p-0.5, p+0.5]² 与矩形 r 的重叠面积（与软件后端 FillRect 相同）
float rectCoverage(vec4 r, vec2 p)
{
    vec2 lo = max(p - vec2(0.5), r.xy);
    vec2 hi = min(p + vec2(0.5), r.zw);
    vec2 o = max(hi - lo, vec2(0.0));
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
    float baseCov = rectCoverage(r, p);
    if (baseCov <= 0.0) return 0.0;
    bool left;
    bool top;
    vec2 rad = cornerRadius(r, rx, ry, p, left, top);
    if (rad.x <= 0.0 || rad.y <= 0.0) return baseCov;
    vec2 c = vec2(left ? r.x + rad.x : r.z - rad.x, top ? r.y + rad.y : r.w - rad.y);
    vec2 o = p - c;
    o = vec2(left ? -o.x : o.x, top ? -o.y : o.y);   // 指向角外为正
    if (o.x <= 0.0 || o.y <= 0.0) return baseCov;
    // 到椭圆的近似有符号距离（圆时精确）与法线
    vec2 g = o / (rad * rad);
    float k1 = length(o / rad);
    float k2 = length(g);
    if (k2 <= 0.0) return baseCov;
    float dist = k1 * (k1 - 1.0) / k2;
    vec2 n = g / k2;
    return min(baseCov, halfPlaneCoverage(n, -dist));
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
    float l = r.x;
    float rr = r.z;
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

// 标准正态分布分位数近似（Abramowitz–Stegun 26.2.23，最大误差 4.5e-4）
float normInv(float u)
{
    float p = clamp(u, 1e-6, 1.0 - 1e-6);
    float q = p < 0.5 ? p : 1.0 - p;
    float t = sqrt(-2.0 * log(q));
    float num = 2.515517 + t * (0.802853 + t * 0.010328);
    float den = 1.0 + t * (1.432788 + t * (0.189269 + t * 0.001308));
    float z = t - num / den;
    return p < 0.5 ? -z : z;
}

// [y0, y1] 上按高斯 CDF 空间 u = Φ((y - p.y) / σ) 做 6 点 Gauss-Legendre 求积
float blurBand(vec4 r, vec4 rx, vec4 ry, float sigma, vec2 p, float y0, float y1)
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
        vec2 span = roundRectSpan(r, rx, ry, y);
        sum += w * (gaussCdf(p.x - span.x, sigma) - gaussCdf(p.x - span.y, sigma));
    }
    return sum * uhalf;
}

// 圆角矩形覆盖率与各向同性高斯核的卷积：直边部分在 y 方向精确积分，圆角带按 6 点 Gauss-Legendre 求积
float blurredRoundRect(vec4 r, vec4 rx, vec4 ry, float sigma, vec2 p)
{
    float reach = 4.0 * sigma;
    float y0 = max(r.y, p.y - reach);
    float y1 = min(r.w, p.y + reach);
    if (y1 <= y0) return 0.0;
    // 离左右两侧的圆角列都超过 4σ：横向因子恒为 1，只剩纵向的闭式积分
    if (p.x - reach > r.x + max(rx.x, rx.w) && p.x + reach < r.z - max(rx.y, rx.z))
        return clamp(gaussCdf(p.y - r.y, sigma) - gaussCdf(p.y - r.w, sigma), 0.0, 1.0);
    float m0 = min(r.y + max(ry.x, ry.y), r.w);
    float m1 = max(r.w - max(ry.z, ry.w), m0);
    float sum = 0.0;
    sum += blurBand(r, rx, ry, sigma, p, y0, min(y1, m0));
    float a = max(y0, m0);
    float b = min(y1, m1);
    if (b > a) {
        float h = gaussCdf(p.x - r.x, sigma) - gaussCdf(p.x - r.z, sigma);
        sum += h * (gaussCdf(p.y - a, sigma) - gaussCdf(p.y - b, sigma));
    }
    sum += blurBand(r, rx, ry, sigma, p, max(y0, m1), y1);
    return clamp(sum, 0.0, 1.0);
}

float shadowShape(QuadInstance q, vec2 p)
{
    float sigma = q.extra.x;
    return sigma < 0.3 ? roundRectCoverage(q.shape, q.radiiX, q.radiiY, p)
                       : blurredRoundRect(q.shape, q.radiiX, q.radiiY, sigma, p);
}

// ---------------------------------------------------------------- 画刷

float applySpread(float t, uint spread)
{
    if (spread == 1u) return t - floor(t);
    if (spread == 2u) {
        float m = mod(t, 2.0);
        return m > 1.0 ? 2.0 - m : m;
    }
    return clamp(t, 0.0, 1.0);
}

// 双点锥形渐变（QuadPaint.TwoPointConical）：取 r0 + t·dr ≥ 0 的最大根；无解返回 false（像素透明）。
bool twoPointConical(vec2 pt, vec4 e, float a, out float t)
{
    t = 0.0;
    float b = dot(pt, e.xy) + e.z * e.w;
    float c = dot(pt, pt) - e.z * e.z;
    if (abs(a) < 1e-5) {
        if (b == 0.0) return false;
        t = c / (2.0 * b);
        return e.z + t * e.w >= 0.0;
    }
    float disc = b * b - a * c;
    if (disc < 0.0) return false;
    float sq = sqrt(disc);
    float t1 = (b + sq) / a;
    float t2 = (b - sq) / a;
    float hi = max(t1, t2);
    float lo = min(t1, t2);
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
        float a = mod(atan(qy, qx) - q.paint1.w, twoPi);
        if (a < 0.0) a += twoPi;
        t = applySpread((a / twoPi - q.extra.x) * q.extra.y, spread);   // 转数 → t（Extra.xy，见 QuadPaint.Conic）
    }
    int row = int(q.paint0.w);
    float f = t * 255.0;
    int k = int(f);
    if (k >= 255) return readTex(lut, ivec2(255, row));
    if (k < 0) return readTex(lut, ivec2(0, row));
    vec4 c0 = readTex(lut, ivec2(k, row));
    vec4 c1 = readTex(lut, ivec2(k + 1, row));
    return c0 + (c1 - c0) * (f - float(k));
}

// 位图采样（QuadPaint.Image）：(u, v) = (paint0·(p,1), paint1·(p,1)) 为纹素坐标；
// extra = 纹素下标的钳制范围 (x0, y0, x1, y1)（含两端）；mode 0 = 最近，1 = 双线性；paint1.w = 不透明度。
vec4 imageColor(QuadInstance q, vec2 p, uint mode, sampler2D img)
{
    vec3 hp = vec3(p, 1.0);
    vec2 uv = vec2(dot(q.paint0.xyz, hp), dot(q.paint1.xyz, hp));
    vec2 lo = q.extra.xy;
    vec2 hi = q.extra.zw;
    vec4 c;
    if (mode == 0u) {
        c = readTex(img, ivec2(clamp(floor(uv), lo, hi)));
    } else {
        vec2 f = uv - vec2(0.5);
        vec2 i0 = floor(f);
        vec2 t = clamp(f - i0, 0.0, 1.0);
        ivec2 a = ivec2(clamp(i0, lo, hi));
        ivec2 b = ivec2(clamp(i0 + vec2(1.0), lo, hi));
        vec4 c00 = readTex(img, ivec2(a.x, a.y));
        vec4 c10 = readTex(img, ivec2(b.x, a.y));
        vec4 c01 = readTex(img, ivec2(a.x, b.y));
        vec4 c11 = readTex(img, ivec2(b.x, b.y));
        vec4 topRow = c00 + (c10 - c00) * t.x;
        vec4 bottomRow = c01 + (c11 - c01) * t.x;
        c = topRow + (bottomRow - topRow) * t.y;
    }
    if ((q.kinds.y & 512u) != 0u) c.rgb *= c.a;
    return c * q.paint1.w;
}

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
    float sa = s.w;
    float da = d.w;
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

// ---------------------------------------------------------------- 滤镜（QuadShape.Filter，与软件后端的 FilterExecutor 逐步相同）

vec4 filterRead(sampler2D t, ivec2 c, vec4 valid)
{
    if (c.x < int(valid.x) || c.y < int(valid.y) || c.x >= int(valid.z) || c.y >= int(valid.w)) return vec4(0.0);
    ivec2 size = textureSize(t, 0);
    if (c.x < 0 || c.y < 0 || c.x >= size.x || c.y >= size.y) return vec4(0.0);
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
    ivec2 srcSize = textureSize(src, 0);
    ivec2 vmin = max(ivec2(q.radiiY.xy), ivec2(0));
    ivec2 vmax = min(ivec2(q.radiiY.zw), srcSize);
    if (op == 0u) {
        vec4 c = filterRead(src, ip + off, q.radiiY);
        float a = c.w;
        vec4 un = a > 0.0 ? vec4(c.xyz / a, a) : vec4(0.0, 0.0, 0.0, a);
        float nr = clamp(dot(q.paint0, un) + q.extra.x, 0.0, 1.0);
        float ng = clamp(dot(q.paint1, un) + q.extra.y, 0.0, 1.0);
        float nb = clamp(dot(q.shape, un) + q.extra.z, 0.0, 1.0);
        float na = clamp(dot(q.radiiX, un) + q.extra.w, 0.0, 1.0);
        return vec4(nr * na, ng * na, nb * na, na);
    }
    if (op == 1u) {
        int k = int(q.extra.x);
        ivec2 base = ip * k + off;
        int a0 = max(0, vmin.x - base.x);
        int a1 = min(k, vmax.x - base.x);
        int b0 = max(0, vmin.y - base.y);
        int b1 = min(k, vmax.y - base.y);
        vec4 acc = vec4(0.0);
        for (int b = b0; b < b1; b++)
            for (int a = a0; a < a1; a++)
                acc += texelFetch(src, base + ivec2(a, b), 0);
        return acc / float(k * k);
    }
    if (op == 6u || op == 7u) {
        // 可分离盒式降采样：沿一个轴求 k 个纹素的平均，两步合计 2k 次读取（代替 k²）
        int k = int(q.extra.x);
        ivec2 step1 = op == 6u ? ivec2(1, 0) : ivec2(0, 1);
        ivec2 base = (op == 6u ? ivec2(ip.x * k, ip.y) : ivec2(ip.x, ip.y * k)) + off;
        vec4 acc = vec4(0.0);
        int pos = op == 6u ? base.x : base.y;
        int orthPos = op == 6u ? base.y : base.x;
        int lo1 = op == 6u ? vmin.x : vmin.y;
        int hi1 = op == 6u ? vmax.x : vmax.y;
        int orthLo = op == 6u ? vmin.y : vmin.x;
        int orthHi = op == 6u ? vmax.y : vmax.x;
        if (orthPos >= orthLo && orthPos < orthHi) {
            int a1 = min(k, hi1 - pos);
            for (int a = max(0, lo1 - pos); a < a1; a++)
                acc += texelFetch(src, base + step1 * a, 0);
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
            vec4 acc = texelFetch(src, cp, 0);
            for (int t = 1; t <= r; t++) {
                acc += g * (texelFetch(src, cp - axis * t, 0) + texelFetch(src, cp + axis * t, 0));
                d *= c;
                g *= d;
            }
            return acc * q.extra.z;
        }
        int orth = isX ? cp.y : cp.x;
        if (orth < (isX ? vmin.y : vmin.x) || orth >= (isX ? vmax.y : vmax.x)) return vec4(0.0);
        int pos = isX ? cp.x : cp.y;
        int pMin = isX ? vmin.x : vmin.y;
        int pMax = isX ? vmax.x : vmax.y;
        vec4 acc = (pos >= pMin && pos < pMax) ? texelFetch(src, cp, 0) : vec4(0.0);
        for (int t = 1; t <= r; t++) {
            vec4 s = vec4(0.0);
            if (pos - t >= pMin && pos - t < pMax) s += texelFetch(src, cp - axis * t, 0);
            if (pos + t >= pMin && pos + t < pMax) s += texelFetch(src, cp + axis * t, 0);
            acc += g * s;
            d *= c;
            g *= d;
        }
        return acc * q.extra.z;
    }
    if (op == 4u) {
        float k = q.extra.x;
        vec2 uv = p / k - vec2(0.5);
        vec2 f = floor(uv);
        vec2 t = uv - f;
        ivec2 i0 = ivec2(f) + off;
        vec4 c00, c10, c01, c11;
        if (i0.x >= vmin.x && i0.y >= vmin.y && i0.x + 1 < vmax.x && i0.y + 1 < vmax.y) {
            c00 = texelFetch(src, i0, 0);
            c10 = texelFetch(src, i0 + ivec2(1, 0), 0);
            c01 = texelFetch(src, i0 + ivec2(0, 1), 0);
            c11 = texelFetch(src, i0 + ivec2(1, 1), 0);
        } else {
            c00 = filterRead(src, i0, q.radiiY);
            c10 = filterRead(src, i0 + ivec2(1, 0), q.radiiY);
            c01 = filterRead(src, i0 + ivec2(0, 1), q.radiiY);
            c11 = filterRead(src, i0 + ivec2(1, 1), q.radiiY);
        }
        vec4 topRow = c00 + (c10 - c00) * t.x;
        vec4 bottomRow = c01 + (c11 - c01) * t.x;
        return topRow + (bottomRow - topRow) * t.y;
    }
    vec4 c = filterRead(src, ip + off, q.radiiY);
    float s = filterRead(src2, ip + ivec2(q.paint0.xy), q.radiiX).w;
    return c + q.color * (s * (1.0 - c.w));
}

// 图层合成：kinds.z 的 bit 0 / bit 1 把滤镜末尾的上采样 / 颜色矩阵融合进合成通道（与 Vulkan 的 sampleLayer 相同），
// 省掉两张全尺寸离屏目标与对应的通道切换。
vec4 sampleLayer(QuadInstance q, vec2 p, ivec2 ip, sampler2D layerTex)
{
    uint mode = q.kinds.z;
    vec4 c;
    if ((mode & 1u) != 0u) {
        vec2 uv = p / q.tex.z - vec2(0.5);
        vec2 f = floor(uv);
        vec2 t = uv - f;
        ivec2 i0 = ivec2(f) + ivec2(q.tex.xy);
        vec4 c00 = filterRead(layerTex, i0, q.radiiY);
        vec4 c10 = filterRead(layerTex, i0 + ivec2(1, 0), q.radiiY);
        vec4 c01 = filterRead(layerTex, i0 + ivec2(0, 1), q.radiiY);
        vec4 c11 = filterRead(layerTex, i0 + ivec2(1, 1), q.radiiY);
        vec4 topRow = c00 + (c10 - c00) * t.x;
        vec4 bottomRow = c01 + (c11 - c01) * t.x;
        c = topRow + (bottomRow - topRow) * t.y;
    } else {
        c = readTex(layerTex, ip + ivec2(q.tex.xy));
    }
    if ((mode & 2u) != 0u) {
        float a = c.w;
        vec4 un = a > 0.0 ? vec4(c.xyz / a, a) : vec4(0.0, 0.0, 0.0, a);
        float nr = clamp(dot(q.paint0, un) + q.extra.x, 0.0, 1.0);
        float ng = clamp(dot(q.paint1, un) + q.extra.y, 0.0, 1.0);
        float nb = clamp(dot(q.shape, un) + q.extra.z, 0.0, 1.0);
        float na = clamp(dot(q.radiiX, un) + q.extra.w, 0.0, 1.0);
        c = vec4(nr * na, ng * na, nb * na, na);
    }
    return c;
}

// ---------------------------------------------------------------- 片元

void main()
{
    QuadInstance q;
    q.shape = vShape;
    q.radiiX = vRadiiX;
    q.radiiY = vRadiiY;
    q.color = vColor;
    q.paint0 = vPaint0;
    q.paint1 = vPaint1;
    q.tex = vTex;
    q.clip = vClip;
    q.extra = vExtra;
    q.kinds = vKinds;

    vec2 p = vec2(gl_FragCoord.x + u.target.x, floor(vLogicalY) + 0.5);
    ivec2 ip = ivec2(floor(p));
    uint shape = q.kinds.x;
    uint paintBits = q.kinds.y;
    float cov = 1.0;
    vec4 src;

    if (shape == 7u) {
        fragColor = filterPass(q, p, ip, coverageTex, lutTex);
        return;
    }
    if (shape == 4u) {
        src = sampleLayer(q, p, ip, coverageTex);
        cov = q.color.x;
    } else {
        if (shape == 0u) {
            cov = rectCoverage(q.shape, p);
        } else if (shape == 1u) {
            cov = applyAliasing(roundRectCoverage(q.shape, q.radiiX, q.radiiY, p), paintBits);
        } else if (shape == 2u) {
            float lw = q.tex.x - q.shape.x;
            float lh = q.tex.y - q.shape.y;
            vec4 irx = max(q.radiiX - lw, vec4(0.0));
            vec4 iry = max(q.radiiY - lh, vec4(0.0));
            float outer = roundRectCoverage(q.shape, q.radiiX, q.radiiY, p);
            float inner = (q.tex.z > q.tex.x && q.tex.w > q.tex.y) ? roundRectCoverage(q.tex, irx, iry, p) : 0.0;
            cov = applyAliasing(clamp(outer - inner, 0.0, 1.0), paintBits);
        } else if (shape == 3u) {
            ivec2 tc = ip + ivec2(q.tex.xy);
            if (q.tex.z > 0.0) tc = clamp(tc, ivec2(q.shape.xy), ivec2(q.shape.zw));
            cov = readTex(coverageTex, tc).r;
        } else if (shape == 5u) {
            // 外阴影：被盒子完全盖住的像素不必求模糊
            float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
            cov = box >= 1.0 ? 0.0 : shadowShape(q, p) * (1.0 - box);
        } else {
            float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
            cov = box <= 0.0 ? 0.0 : (1.0 - shadowShape(q, p)) * box;
        }
        uint paint = paintBits & 15u;
        if (paint == 0u) {
            src = q.color;
        } else if (paint == 5u) {
            src = imageColor(q, p, (paintBits >> 4) & 15u, lutTex);
        } else {
            src = gradientColor(q, p, paint, (paintBits >> 4) & 15u, lutTex);
        }
    }
    if (q.clip.z != 0.0) cov *= readTex(clipTex, ip + ivec2(q.clip.xy)).r;
    if (q.clip.w != 0.0) {
        int clipIndex = int(q.clip.w) - 1;
        vec4 cRect = readClipShape(clipIndex, 0);
        vec4 cRadiiX = readClipShape(clipIndex, 1);
        vec4 cRadiiY = readClipShape(clipIndex, 2);
        vec4 cFlags = readClipShape(clipIndex, 3);
        float cc = roundRectCoverage(cRect, cRadiiX, cRadiiY, p);
        cov *= cFlags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }

    uint blend = q.kinds.w;
    if (blend == 0u) {
        fragColor = src * cov;
        return;
    }
    vec4 d = readTex(dstTex, ip - ivec2(u.dst.xy));
    vec4 r = blendModes(src, d, blend - 1u);
    fragColor = d + (r - d) * cov;
}
""";

    public const string PerspectiveVertexSource = """
#version 300 es
precision highp float;
precision highp int;

layout(std140) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

layout(location = 0) in vec4 aV0;
layout(location = 1) in vec4 aV1;
layout(location = 2) in vec4 aV2;
layout(location = 3) in vec4 aV3;
layout(location = 4) in vec4 aVCoord;
layout(location = 5) in vec4 aTexClamp;
layout(location = 6) in vec4 aClip;
layout(location = 7) in vec4 aParams;

out vec2 vUv;
out vec2 vEdge;
out float vLogicalYw;
flat out vec4 vTexClamp;
flat out vec4 vClip;
flat out vec4 vParams;

void main()
{
    int vid = gl_VertexID & 3;
    vec4 v;
    float vv;
    vec2 edge;
    if (vid == 0) {
        v = aV0;
        vv = aVCoord.x;
        edge = vec2(0.0, 0.0);
    } else if (vid == 1) {
        v = aV1;
        vv = aVCoord.y;
        edge = vec2(1.0, 0.0);
    } else if (vid == 2) {
        v = aV2;
        vv = aVCoord.z;
        edge = vec2(0.0, 1.0);
    } else {
        v = aV3;
        vv = aVCoord.w;
        edge = vec2(1.0, 1.0);
    }
    float w = max(v.w, 1e-6);
    // u.target.w < 0 指示默认帧缓冲直出（与 Quad 顶点着色器一致）
    float clipY = u.target.w < 0.0
        ? (w + (v.y - u.target.y * w) * u.target.w)
        : ((v.y - u.target.y * w) * u.target.w - w);
    gl_Position = vec4(
        (v.x - u.target.x * w) * u.target.z - w,
        clipY,
        0.0,
        w);
    vUv = vec2(v.z, vv);
    vEdge = edge;
    vLogicalYw = v.y;
    vTexClamp = aTexClamp;
    vClip = aClip;
    vParams = aParams;
}
""";

    public const string PerspectiveFragmentSource = """
#version 300 es
precision highp float;
precision highp int;
precision highp sampler2D;

layout(std140) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

uniform sampler2D coverageTex;
uniform sampler2D clipTex;
uniform sampler2D dstTex;
uniform sampler2D clipShapesTex;

in vec2 vUv;
in vec2 vEdge;
in float vLogicalYw;
flat in vec4 vTexClamp;
flat in vec4 vClip;
flat in vec4 vParams;

layout(location = 0) out vec4 fragColor;

vec4 readTex(sampler2D t, ivec2 c)
{
    ivec2 size = textureSize(t, 0);
    if (c.x < 0 || c.y < 0 || c.x >= size.x || c.y >= size.y) return vec4(0.0);
    return texelFetch(t, c, 0);
}

vec4 readClipShape(int index, int column)
{
    ivec2 size = textureSize(clipShapesTex, 0);
    if (index < 0 || index >= size.y || column < 0 || column >= size.x) return vec4(0.0);
    return texelFetch(clipShapesTex, ivec2(column, index), 0);
}

float rectCoverage(vec4 r, vec2 p)
{
    vec2 lo = max(p - vec2(0.5), r.xy);
    vec2 hi = min(p + vec2(0.5), r.zw);
    vec2 o = max(hi - lo, vec2(0.0));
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
    float baseCov = rectCoverage(r, p);
    if (baseCov <= 0.0) return 0.0;
    bool left;
    bool top;
    vec2 rad = cornerRadius(r, rx, ry, p, left, top);
    if (rad.x <= 0.0 || rad.y <= 0.0) return baseCov;
    vec2 c = vec2(left ? r.x + rad.x : r.z - rad.x, top ? r.y + rad.y : r.w - rad.y);
    vec2 o = p - c;
    o = vec2(left ? -o.x : o.x, top ? -o.y : o.y);
    if (o.x <= 0.0 || o.y <= 0.0) return baseCov;
    vec2 g = o / (rad * rad);
    float k1 = length(o / rad);
    float k2 = length(g);
    if (k2 <= 0.0) return baseCov;
    float dist = k1 * (k1 - 1.0) / k2;
    vec2 n = g / k2;
    return min(baseCov, halfPlaneCoverage(n, -dist));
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
    float sa = s.w;
    float da = d.w;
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
    // gl_FragCoord.w = 1/w：把透视校正插值的 y·w 还原为屏幕空间的 y
    vec2 p = vec2(gl_FragCoord.x + u.target.x, floor(vLogicalYw * gl_FragCoord.w) + 0.5);
    ivec2 ip = ivec2(floor(p));

    vec2 lo = vTexClamp.xy;
    vec2 hi = vTexClamp.zw;
    uint flags = uint(vParams.z + 0.5);
    vec4 src;
    if ((flags & 1u) == 0u) {
        src = readTex(coverageTex, ivec2(clamp(floor(vUv), lo, hi)));
    } else {
        vec2 f = vUv - vec2(0.5);
        vec2 i0 = floor(f);
        vec2 t = clamp(f - i0, 0.0, 1.0);
        ivec2 a = ivec2(clamp(i0, lo, hi));
        ivec2 b = ivec2(clamp(i0 + vec2(1.0), lo, hi));
        vec4 c00 = readTex(coverageTex, ivec2(a.x, a.y));
        vec4 c10 = readTex(coverageTex, ivec2(b.x, a.y));
        vec4 c01 = readTex(coverageTex, ivec2(a.x, b.y));
        vec4 c11 = readTex(coverageTex, ivec2(b.x, b.y));
        vec4 topRow = c00 + (c10 - c00) * t.x;
        vec4 bottomRow = c01 + (c11 - c01) * t.x;
        src = topRow + (bottomRow - topRow) * t.y;
    }
    if ((flags & 2u) != 0u) {
        src.rgb *= src.a;
    }

    float cov = vParams.x;
    if (vParams.w != 0.0) {
        vec2 edgeDist = min(vEdge, vec2(1.0) - vEdge);
        vec2 fw = max(fwidth(vEdge), vec2(1e-6));
        vec2 ea = clamp(edgeDist / fw + vec2(0.5), 0.0, 1.0);
        cov *= ea.x * ea.y;
    }

    if (vClip.z != 0.0) cov *= readTex(clipTex, ip + ivec2(vClip.xy)).r;
    if (vClip.w != 0.0) {
        int clipIndex = int(vClip.w) - 1;
        vec4 cRect = readClipShape(clipIndex, 0);
        vec4 cRadiiX = readClipShape(clipIndex, 1);
        vec4 cRadiiY = readClipShape(clipIndex, 2);
        vec4 cFlags = readClipShape(clipIndex, 3);
        float cc = roundRectCoverage(cRect, cRadiiX, cRadiiY, p);
        cov *= cFlags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }

    uint blend = uint(vParams.y + 0.5);
    if (blend == 0u) {
        fragColor = src * cov;
        return;
    }
    vec4 d = readTex(dstTex, ip - ivec2(u.dst.xy));
    vec4 r = blendModes(src, d, blend - 1u);
    fragColor = d + (r - d) * cov;
}
""";

    const string QuadFastPrelude = """
#version 300 es
precision highp float;
precision highp int;
precision highp sampler2D;

layout(std140) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

uniform sampler2D coverageTex;
uniform sampler2D lutTex;
uniform sampler2D clipTex;
uniform sampler2D clipShapesTex;

flat in vec4 vShape;
flat in vec4 vRadiiX;
flat in vec4 vRadiiY;
flat in vec4 vColor;
flat in vec4 vPaint0;
flat in vec4 vPaint1;
flat in vec4 vTex;
flat in vec4 vClip;
flat in vec4 vExtra;
flat in uvec4 vKinds;
in float vLogicalY;

layout(location = 0) out vec4 fragColor;

struct QuadInstance {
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

vec4 readTex(sampler2D t, ivec2 c)
{
    ivec2 size = textureSize(t, 0);
    if (c.x < 0 || c.y < 0 || c.x >= size.x || c.y >= size.y) return vec4(0.0);
    return texelFetch(t, c, 0);
}

vec4 readClipShape(int index, int column)
{
    ivec2 size = textureSize(clipShapesTex, 0);
    if (index < 0 || index >= size.y || column < 0 || column >= size.x) return vec4(0.0);
    return texelFetch(clipShapesTex, ivec2(column, index), 0);
}

float rectCoverage(vec4 r, vec2 p)
{
    vec2 lo = max(p - vec2(0.5), r.xy);
    vec2 hi = min(p + vec2(0.5), r.zw);
    vec2 o = max(hi - lo, vec2(0.0));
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
    float baseCov = rectCoverage(r, p);
    if (baseCov <= 0.0) return 0.0;
    bool left;
    bool top;
    vec2 rad = cornerRadius(r, rx, ry, p, left, top);
    if (rad.x <= 0.0 || rad.y <= 0.0) return baseCov;
    vec2 c = vec2(left ? r.x + rad.x : r.z - rad.x, top ? r.y + rad.y : r.w - rad.y);
    vec2 o = p - c;
    o = vec2(left ? -o.x : o.x, top ? -o.y : o.y);
    if (o.x <= 0.0 || o.y <= 0.0) return baseCov;
    vec2 g = o / (rad * rad);
    float k1 = length(o / rad);
    float k2 = length(g);
    if (k2 <= 0.0) return baseCov;
    float dist = k1 * (k1 - 1.0) / k2;
    vec2 n = g / k2;
    return min(baseCov, halfPlaneCoverage(n, -dist));
}

float applyAliasing(float cov, uint paintBits)
{
    return (paintBits & 256u) != 0u ? (cov >= 0.5 ? 1.0 : 0.0) : cov;
}

""";

    // Android 窗口上的纯色批次。与 QuadFast 共享覆盖率与越界采样；裁剪、渐变、
    // 位图、拉伸掩码等在 CPU 端排除，不让整屏片元承担这些分支的寄存器开销。
    internal const string QuadSolidFragmentSource = QuadFastPrelude + """

void main()
{
    vec2 p = vec2(gl_FragCoord.x + u.target.x, floor(vLogicalY) + 0.5);
    if (vKinds.x == 0u) {
        fragColor = vColor * rectCoverage(vShape, p);
        return;
    }
    if (vKinds.x == 3u) {
        fragColor = vColor * readTex(coverageTex, ivec2(floor(p)) + ivec2(vTex.xy)).r;
        return;
    }
    float cov = roundRectCoverage(vShape, vRadiiX, vRadiiY, p);
    if (vKinds.x == 2u) {
        vec4 irx = max(vRadiiX - (vTex.x - vShape.x), vec4(0.0));
        vec4 iry = max(vRadiiY - (vTex.y - vShape.y), vec4(0.0));
        float inner = (vTex.z > vTex.x && vTex.w > vTex.y) ? roundRectCoverage(vTex, irx, iry, p) : 0.0;
        cov = clamp(cov - inner, 0.0, 1.0);
    }
    fragColor = vColor * cov;
}
""";

    /// <summary>
    /// 轻量常规片元着色器（<see cref="GpuPipelineKind.QuadFast"/>）：
    /// 不含解析高斯阴影循环、滤镜循环、液态玻璃与 W3C 高级混合分支，大幅降低移动端 Mali/Adreno 寄存器压力并提升着色器占用率。
    /// </summary>
    public const string QuadFastFragmentSource = QuadFastPrelude + """

float applySpread(float t, uint spread)
{
    if (spread == 1u) return t - floor(t);
    if (spread == 2u) {
        float m = mod(t, 2.0);
        return m > 1.0 ? 2.0 - m : m;
    }
    return clamp(t, 0.0, 1.0);
}

bool twoPointConical(vec2 pt, vec4 e, float a, out float t)
{
    t = 0.0;
    float b = dot(pt, e.xy) + e.z * e.w;
    float c = dot(pt, pt) - e.z * e.z;
    if (abs(a) < 1e-5) {
        if (b == 0.0) return false;
        t = c / (2.0 * b);
        return e.z + t * e.w >= 0.0;
    }
    float disc = b * b - a * c;
    if (disc < 0.0) return false;
    float sq = sqrt(disc);
    float t1 = (b + sq) / a;
    float t2 = (b - sq) / a;
    float hi = max(t1, t2);
    float lo = min(t1, t2);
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
        float a = mod(atan(qy, qx) - q.paint1.w, twoPi);
        if (a < 0.0) a += twoPi;
        t = applySpread((a / twoPi - q.extra.x) * q.extra.y, spread);
    }
    int row = int(q.paint0.w);
    float f = t * 255.0;
    int k = int(f);
    if (k >= 255) return readTex(lut, ivec2(255, row));
    if (k < 0) return readTex(lut, ivec2(0, row));
    vec4 c0 = readTex(lut, ivec2(k, row));
    vec4 c1 = readTex(lut, ivec2(k + 1, row));
    return c0 + (c1 - c0) * (f - float(k));
}

vec4 imageColor(QuadInstance q, vec2 p, uint mode, sampler2D img)
{
    vec3 hp = vec3(p, 1.0);
    vec2 uv = vec2(dot(q.paint0.xyz, hp), dot(q.paint1.xyz, hp));
    vec2 lo = q.extra.xy;
    vec2 hi = q.extra.zw;
    vec4 c;
    if (mode == 0u) {
        c = readTex(img, ivec2(clamp(floor(uv), lo, hi)));
    } else {
        vec2 f = uv - vec2(0.5);
        vec2 i0 = floor(f);
        vec2 t = clamp(f - i0, 0.0, 1.0);
        ivec2 a = ivec2(clamp(i0, lo, hi));
        ivec2 b = ivec2(clamp(i0 + vec2(1.0), lo, hi));
        vec4 c00 = readTex(img, ivec2(a.x, a.y));
        vec4 c10 = readTex(img, ivec2(b.x, a.y));
        vec4 c01 = readTex(img, ivec2(a.x, b.y));
        vec4 c11 = readTex(img, ivec2(b.x, b.y));
        vec4 topRow = c00 + (c10 - c00) * t.x;
        vec4 bottomRow = c01 + (c11 - c01) * t.x;
        c = topRow + (bottomRow - topRow) * t.y;
    }
    if ((q.kinds.y & 512u) != 0u) c.rgb *= c.a;
    return c * q.paint1.w;
}

vec4 filterRead(sampler2D t, ivec2 c, vec4 valid)
{
    if (c.x < int(valid.x) || c.y < int(valid.y) || c.x >= int(valid.z) || c.y >= int(valid.w)) return vec4(0.0);
    ivec2 size = textureSize(t, 0);
    if (c.x < 0 || c.y < 0 || c.x >= size.x || c.y >= size.y) return vec4(0.0);
    return texelFetch(t, c, 0);
}

// 图层合成：kinds.z 的 bit 0 / bit 1 把滤镜末尾的上采样 / 颜色矩阵融合进合成通道（与 Vulkan 的 sampleLayer 相同），
// 省掉两张全尺寸离屏目标与对应的通道切换。
vec4 sampleLayer(QuadInstance q, vec2 p, ivec2 ip, sampler2D layerTex)
{
    uint mode = q.kinds.z;
    vec4 c;
    if ((mode & 1u) != 0u) {
        vec2 uv = p / q.tex.z - vec2(0.5);
        vec2 f = floor(uv);
        vec2 t = uv - f;
        ivec2 i0 = ivec2(f) + ivec2(q.tex.xy);
        vec4 c00 = filterRead(layerTex, i0, q.radiiY);
        vec4 c10 = filterRead(layerTex, i0 + ivec2(1, 0), q.radiiY);
        vec4 c01 = filterRead(layerTex, i0 + ivec2(0, 1), q.radiiY);
        vec4 c11 = filterRead(layerTex, i0 + ivec2(1, 1), q.radiiY);
        vec4 topRow = c00 + (c10 - c00) * t.x;
        vec4 bottomRow = c01 + (c11 - c01) * t.x;
        c = topRow + (bottomRow - topRow) * t.y;
    } else {
        c = readTex(layerTex, ip + ivec2(q.tex.xy));
    }
    if ((mode & 2u) != 0u) {
        float a = c.w;
        vec4 un = a > 0.0 ? vec4(c.xyz / a, a) : vec4(0.0, 0.0, 0.0, a);
        float nr = clamp(dot(q.paint0, un) + q.extra.x, 0.0, 1.0);
        float ng = clamp(dot(q.paint1, un) + q.extra.y, 0.0, 1.0);
        float nb = clamp(dot(q.shape, un) + q.extra.z, 0.0, 1.0);
        float na = clamp(dot(q.radiiX, un) + q.extra.w, 0.0, 1.0);
        c = vec4(nr * na, ng * na, nb * na, na);
    }
    return c;
}

void main()
{
    vec2 p = vec2(gl_FragCoord.x + u.target.x, floor(vLogicalY) + 0.5);

    uint shape = vKinds.x;
    uint paintBits = vKinds.y;

    // 极热路径：无裁剪纯色矩形 / 无裁剪纯色字形掩码直接返回
    if (paintBits == 0u && vClip.z == 0.0 && vClip.w == 0.0) {
        if (shape == 0u) {
            fragColor = vColor * rectCoverage(vShape, p);
            return;
        }
        if (shape == 3u && vTex.z == 0.0) {
            ivec2 ipFast = ivec2(floor(p));
            fragColor = vColor * readTex(coverageTex, ipFast + ivec2(vTex.xy)).r;
            return;
        }
    }

    QuadInstance q;
    q.shape = vShape;
    q.radiiX = vRadiiX;
    q.radiiY = vRadiiY;
    q.color = vColor;
    q.paint0 = vPaint0;
    q.paint1 = vPaint1;
    q.tex = vTex;
    q.clip = vClip;
    q.extra = vExtra;
    q.kinds = vKinds;

    ivec2 ip = ivec2(floor(p));
    float cov = 1.0;
    vec4 src;

    if (shape == 4u) {
        src = sampleLayer(q, p, ip, coverageTex);
        cov = q.color.x;
    } else {
        if (shape == 0u) {
            cov = rectCoverage(q.shape, p);
        } else if (shape == 1u) {
            cov = applyAliasing(roundRectCoverage(q.shape, q.radiiX, q.radiiY, p), paintBits);
        } else if (shape == 2u) {
            float lw = q.tex.x - q.shape.x;
            float lh = q.tex.y - q.shape.y;
            vec4 irx = max(q.radiiX - lw, vec4(0.0));
            vec4 iry = max(q.radiiY - lh, vec4(0.0));
            float outer = roundRectCoverage(q.shape, q.radiiX, q.radiiY, p);
            float inner = (q.tex.z > q.tex.x && q.tex.w > q.tex.y) ? roundRectCoverage(q.tex, irx, iry, p) : 0.0;
            cov = applyAliasing(clamp(outer - inner, 0.0, 1.0), paintBits);
        } else if (shape == 3u) {
            ivec2 tc = ip + ivec2(q.tex.xy);
            if (q.tex.z > 0.0) tc = clamp(tc, ivec2(q.shape.xy), ivec2(q.shape.zw));
            cov = readTex(coverageTex, tc).r;
        } else {
            // 锐利内阴影（sigma < 0.3，例如 1px 玻璃高光）：无解析高斯积分
            float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
            cov = box <= 0.0 ? 0.0 : (1.0 - roundRectCoverage(q.shape, q.radiiX, q.radiiY, p)) * box;
        }
        uint paint = paintBits & 15u;
        if (paint == 0u) {
            src = q.color;
        } else if (paint == 5u) {
            src = imageColor(q, p, (paintBits >> 4) & 15u, lutTex);
        } else {
            src = gradientColor(q, p, paint, (paintBits >> 4) & 15u, lutTex);
        }
    }
    if (q.clip.z != 0.0) cov *= readTex(clipTex, ip + ivec2(q.clip.xy)).r;
    if (q.clip.w != 0.0) {
        int clipIndex = int(q.clip.w) - 1;
        vec4 cRect = readClipShape(clipIndex, 0);
        vec4 cRadiiX = readClipShape(clipIndex, 1);
        vec4 cRadiiY = readClipShape(clipIndex, 2);
        vec4 cFlags = readClipShape(clipIndex, 3);
        float cc = roundRectCoverage(cRect, cRadiiX, cRadiiY, p);
        cov *= cFlags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }
    fragColor = src * cov;
}
""";

    /// <summary>纯滤镜通道专用片元着色器（<see cref="GpuPipelineKind.QuadFilter"/>）。</summary>
    public const string QuadFilterFragmentSource = """
#version 300 es
precision highp float;
precision highp int;
precision highp sampler2D;

layout(std140) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

uniform sampler2D coverageTex;
uniform sampler2D lutTex;

flat in vec4 vShape;
flat in vec4 vRadiiX;
flat in vec4 vRadiiY;
flat in vec4 vColor;
flat in vec4 vPaint0;
flat in vec4 vPaint1;
flat in vec4 vTex;
flat in vec4 vClip;
flat in vec4 vExtra;
flat in uvec4 vKinds;
in float vLogicalY;

layout(location = 0) out vec4 fragColor;

vec4 filterRead(sampler2D t, ivec2 c, vec4 valid)
{
    if (c.x < int(valid.x) || c.y < int(valid.y) || c.x >= int(valid.z) || c.y >= int(valid.w)) return vec4(0.0);
    ivec2 size = textureSize(t, 0);
    if (c.x < 0 || c.y < 0 || c.x >= size.x || c.y >= size.y) return vec4(0.0);
    return texelFetch(t, c, 0);
}

void main()
{
    vec2 p = vec2(gl_FragCoord.x + u.target.x, floor(vLogicalY) + 0.5);
    ivec2 ip = ivec2(floor(p));
    uint op = vKinds.z;
    ivec2 off = ivec2(vTex.xy);
    ivec2 srcSize = textureSize(coverageTex, 0);
    ivec2 vmin = max(ivec2(vRadiiY.xy), ivec2(0));
    ivec2 vmax = min(ivec2(vRadiiY.zw), srcSize);

    if (op == 0u) {
        vec4 c = filterRead(coverageTex, ip + off, vRadiiY);
        float a = c.w;
        vec4 un = a > 0.0 ? vec4(c.xyz / a, a) : vec4(0.0, 0.0, 0.0, a);
        float nr = clamp(dot(vPaint0, un) + vExtra.x, 0.0, 1.0);
        float ng = clamp(dot(vPaint1, un) + vExtra.y, 0.0, 1.0);
        float nb = clamp(dot(vShape, un) + vExtra.z, 0.0, 1.0);
        float na = clamp(dot(vRadiiX, un) + vExtra.w, 0.0, 1.0);
        fragColor = vec4(nr * na, ng * na, nb * na, na);
        return;
    }
    if (op == 1u) {
        int k = int(vExtra.x);
        ivec2 base = ip * k + off;
        int a0 = max(0, vmin.x - base.x);
        int a1 = min(k, vmax.x - base.x);
        int b0 = max(0, vmin.y - base.y);
        int b1 = min(k, vmax.y - base.y);
        vec4 acc = vec4(0.0);
        for (int b = b0; b < b1; b++)
            for (int a = a0; a < a1; a++)
                acc += texelFetch(coverageTex, base + ivec2(a, b), 0);
        fragColor = acc / float(k * k);
        return;
    }
    if (op == 6u || op == 7u) {
        // 可分离盒式降采样：沿一个轴求 k 个纹素的平均，两步合计 2k 次读取（代替 k²）
        int k = int(vExtra.x);
        ivec2 step1 = op == 6u ? ivec2(1, 0) : ivec2(0, 1);
        ivec2 base = (op == 6u ? ivec2(ip.x * k, ip.y) : ivec2(ip.x, ip.y * k)) + off;
        vec4 acc = vec4(0.0);
        int pos = op == 6u ? base.x : base.y;
        int orthPos = op == 6u ? base.y : base.x;
        int lo1 = op == 6u ? vmin.x : vmin.y;
        int hi1 = op == 6u ? vmax.x : vmax.y;
        int orthLo = op == 6u ? vmin.y : vmin.x;
        int orthHi = op == 6u ? vmax.y : vmax.x;
        if (orthPos >= orthLo && orthPos < orthHi) {
            int a1 = min(k, hi1 - pos);
            for (int a = max(0, lo1 - pos); a < a1; a++)
                acc += texelFetch(coverageTex, base + step1 * a, 0);
        }
        fragColor = acc / float(k);
        return;
    }
    if (op == 2u || op == 3u) {
        float inv = vExtra.x;
        int r = int(vExtra.y);
        bool isX = (op == 2u);
        ivec2 axis = isX ? ivec2(1, 0) : ivec2(0, 1);
        ivec2 cp = ip + off;
        float c = inv > 0.0 ? exp(-2.0 * inv) : 1.0;
        float d = inv > 0.0 ? exp(-inv) : 1.0;
        float g = d;
        ivec2 lo = cp - axis * r;
        ivec2 hi = cp + axis * r;
        if (lo.x >= vmin.x && lo.y >= vmin.y && hi.x < vmax.x && hi.y < vmax.y) {
            vec4 acc = texelFetch(coverageTex, cp, 0);
            for (int t = 1; t <= r; t++) {
                acc += g * (texelFetch(coverageTex, cp - axis * t, 0) + texelFetch(coverageTex, cp + axis * t, 0));
                d *= c;
                g *= d;
            }
            fragColor = acc * vExtra.z;
            return;
        }
        int orth = isX ? cp.y : cp.x;
        if (orth < (isX ? vmin.y : vmin.x) || orth >= (isX ? vmax.y : vmax.x)) {
            fragColor = vec4(0.0);
            return;
        }
        int pos = isX ? cp.x : cp.y;
        int pMin = isX ? vmin.x : vmin.y;
        int pMax = isX ? vmax.x : vmax.y;
        vec4 acc = (pos >= pMin && pos < pMax) ? texelFetch(coverageTex, cp, 0) : vec4(0.0);
        for (int t = 1; t <= r; t++) {
            vec4 s = vec4(0.0);
            if (pos - t >= pMin && pos - t < pMax) s += texelFetch(coverageTex, cp - axis * t, 0);
            if (pos + t >= pMin && pos + t < pMax) s += texelFetch(coverageTex, cp + axis * t, 0);
            acc += g * s;
            d *= c;
            g *= d;
        }
        fragColor = acc * vExtra.z;
        return;
    }
    if (op == 4u) {
        float k = vExtra.x;
        vec2 uv = p / k - vec2(0.5);
        vec2 f = floor(uv);
        vec2 t = uv - f;
        ivec2 i0 = ivec2(f) + off;
        vec4 c00, c10, c01, c11;
        if (i0.x >= vmin.x && i0.y >= vmin.y && i0.x + 1 < vmax.x && i0.y + 1 < vmax.y) {
            c00 = texelFetch(coverageTex, i0, 0);
            c10 = texelFetch(coverageTex, i0 + ivec2(1, 0), 0);
            c01 = texelFetch(coverageTex, i0 + ivec2(0, 1), 0);
            c11 = texelFetch(coverageTex, i0 + ivec2(1, 1), 0);
        } else {
            c00 = filterRead(coverageTex, i0, vRadiiY);
            c10 = filterRead(coverageTex, i0 + ivec2(1, 0), vRadiiY);
            c01 = filterRead(coverageTex, i0 + ivec2(0, 1), vRadiiY);
            c11 = filterRead(coverageTex, i0 + ivec2(1, 1), vRadiiY);
        }
        vec4 topRow = c00 + (c10 - c00) * t.x;
        vec4 bottomRow = c01 + (c11 - c01) * t.x;
        fragColor = topRow + (bottomRow - topRow) * t.y;
        return;
    }
    vec4 cc = filterRead(coverageTex, ip + off, vRadiiY);
    float s2 = filterRead(lutTex, ip + ivec2(vPaint0.xy), vRadiiX).w;
    fragColor = cc + vColor * (s2 * (1.0 - cc.w));
}
""";

    /// <summary>液态玻璃专用滤镜片元着色器（<see cref="GpuPipelineKind.QuadGlass"/>）。</summary>
    public const string QuadGlassFragmentSource = """
#version 300 es
precision highp float;
precision highp int;
precision highp sampler2D;

layout(std140) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

uniform sampler2D coverageTex;

flat in vec4 vShape;
flat in vec4 vRadiiX;
flat in vec4 vRadiiY;
flat in vec4 vColor;
flat in vec4 vPaint0;
flat in vec4 vPaint1;
flat in vec4 vTex;
flat in vec4 vClip;
flat in vec4 vExtra;
flat in uvec4 vKinds;
in float vLogicalY;

layout(location = 0) out vec4 fragColor;

float glassPick(vec4 v, int i) {
    return i == 0 ? v.x : (i == 1 ? v.y : (i == 2 ? v.z : v.w));
}

void glassSdf(vec2 uPos, out float s, out vec2 n) {
    float wx = uPos.x - vShape.x;
    float wy = uPos.y - vShape.y;
    float ax = abs(wx);
    float ay = abs(wy);
    int corner = wy < 0.0 ? (wx < 0.0 ? 0 : 1) : (wx < 0.0 ? 3 : 2);
    float rx = glassPick(vRadiiX, corner);
    float ry = glassPick(vColor, corner);
    float ex = ax - (vShape.z - rx);
    float ey = ay - (vShape.w - ry);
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
        float qx = ax - vShape.z;
        float qy = ay - vShape.w;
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

void main()
{
    vec2 p = vec2(gl_FragCoord.x + u.target.x, floor(vLogicalY) + 0.5);
    ivec2 ip = ivec2(floor(p));
    ivec2 off = ivec2(vTex.xy);
    ivec2 vmin = max(ivec2(vRadiiY.xy), ivec2(0));
    ivec2 vmax = min(ivec2(vRadiiY.zw), textureSize(coverageTex, 0));
    vec2 pc = vec2(ip) + 0.5;
    float ux = pc.x * vPaint0.x + pc.y * vPaint0.z + vPaint1.x;
    float uy = pc.x * vPaint0.y + pc.y * vPaint0.w + vPaint1.y;
    float s;
    vec2 n;
    glassSdf(vec2(ux, uy), s, n);
    if (s < 0.0) {
        fragColor = glassFetch(coverageTex, ip + off, vmin, vmax);
        return;
    }
    float bezel = vPaint1.z;
    float disp = vPaint1.w;
    float k = vExtra.x;
    bool inBezel = bezel > 0.0 && disp != 0.0 && s < bezel;
    bool inBand = vExtra.y > 0.0 && vExtra.z > 0.0 && s < vExtra.z;
    if (!inBezel && !inBand) {
        fragColor = glassFetch(coverageTex, ip + off, vmin, vmax);
        return;
    }
    vec4 c;
    if (inBezel) {
        float m = disp * glassLens(min(s / bezel, 1.0));
        float dlx = n.x * m;
        float dly = n.y * m;
        vec2 dd = vec2(dlx * vClip.x + dly * vClip.z, dlx * vClip.y + dly * vClip.w);
        vec2 b = vec2(ip + off);
        vec4 cg = glassBilinear(coverageTex, b + dd, vmin, vmax);
        if (k > 0.0) {
            vec4 cr = glassBilinear(coverageTex, b + dd * (1.0 - k), vmin, vmax);
            vec4 cb = glassBilinear(coverageTex, b + dd * (1.0 + k), vmin, vmax);
            c = vec4(cr.x, cg.y, cb.z, max(max(cr.w, cg.w), cb.w));
        } else {
            c = cg;
        }
    } else {
        c = glassFetch(coverageTex, ip + off, vmin, vmax);
    }
    if (inBand) {
        float t = 1.0 - min(s / vExtra.z, 1.0);
        float band = t * t;
        float dt = n.x * vTex.z + n.y * vTex.w;
        float lit = dt > 0.0 ? 0.2 + 0.8 * dt * dt : 0.2 + 0.4 * dt * dt;
        float h = min(vExtra.y * band * lit, 1.0);
        c = vec4(c.xyz + (vec3(c.w) - c.xyz) * h, c.w);
    }
    fragColor = c;
}
""";

    /// <summary>生成片上帧缓冲直读混合片元着色器源码（支持 <c>GL_EXT_shader_framebuffer_fetch</c> 或 <c>GL_ARM_shader_framebuffer_fetch</c>）。</summary>
    internal static string BuildFramebufferFetchFragmentSource(bool useArmExtension)
    {
        string extLine = useArmExtension
            ? "#extension GL_ARM_shader_framebuffer_fetch : require"
            : "#extension GL_EXT_shader_framebuffer_fetch : require";
        string src = FragmentSource.Replace(
            "#version 300 es",
            "#version 300 es\n" + extLine);
        if (!useArmExtension)
        {
            src = src.Replace(
                "layout(location = 0) out vec4 fragColor;",
                "layout(location = 0) inout vec4 fragColor;");
        }
        string dstRead = useArmExtension
            ? "vec4 d = gl_LastFragColorARM;"
            : "vec4 d = fragColor;";
        src = src.Replace(
            "vec4 d = readTex(dstTex, ip - ivec2(u.dst.xy));",
            dstRead);
        src = src.Replace(
            """
    if (blend == 0u) {
        fragColor = src * cov;
        return;
    }
""",
            $$"""
    if (blend == 0u) {
        {{dstRead}}
        vec4 s = src * cov;
        fragColor = s + d * (1.0 - s.w);
        return;
    }
""");
        return src;
    }

    /// <summary>取得管线种类的着色器源码。</summary>
    public static bool TryGet(GpuPipelineKind kind, out string vertex, out string fragment)
    {
        switch (kind)
        {
            case GpuPipelineKind.Quad:
                vertex = VertexSource;
                fragment = FragmentSource;
                return true;
            case GpuPipelineKind.QuadSolid:
                vertex = VertexSource;
                fragment = QuadSolidFragmentSource;
                return true;
            case GpuPipelineKind.QuadFast:
                vertex = VertexSource;
                fragment = QuadFastFragmentSource;
                return true;
            case GpuPipelineKind.QuadFilter:
                vertex = VertexSource;
                fragment = QuadFilterFragmentSource;
                return true;
            case GpuPipelineKind.QuadGlass:
                vertex = VertexSource;
                fragment = QuadGlassFragmentSource;
                return true;
            case GpuPipelineKind.QuadFramebufferFetch:
                vertex = VertexSource;
                fragment = BuildFramebufferFetchFragmentSource(useArmExtension: false);
                return true;
            case GpuPipelineKind.PerspectiveQuad:
                vertex = PerspectiveVertexSource;
                fragment = PerspectiveFragmentSource;
                return true;
            case GpuPipelineKind.TriangleMesh:
                vertex = TriangleMeshVertexSource;
                fragment = TriangleMeshFragmentSource;
                return true;
            default:
                vertex = string.Empty;
                fragment = string.Empty;
                return false;
        }
    }

    public const string TriangleMeshVertexSource = """
#version 300 es
precision highp float;
precision highp int;

layout(std140) uniform QuadUniforms {
    vec4 target;
    vec4 dst;
} u;

layout(location = 0) in vec4 aV0;
layout(location = 1) in vec4 aV1;
layout(location = 2) in vec4 aV2;
layout(location = 3) in vec4 aC0;
layout(location = 4) in vec4 aC1;
layout(location = 5) in vec4 aC2;
layout(location = 6) in vec4 aTexClamp;
layout(location = 7) in vec4 aClip;
layout(location = 8) in vec4 aParams;

out vec4 vColor;
out vec2 vUv;
out float vLogicalY;
flat out vec4 vTexClamp;
flat out vec4 vClip;
flat out vec4 vParams;

void main()
{
    int vid = gl_VertexID;
    vec4 v;
    vec4 c;
    if (vid == 0) { v = aV0; c = aC0; }
    else if (vid == 1) { v = aV1; c = aC1; }
    else { v = aV2; c = aC2; }
    float clipY = u.target.w < 0.0
        ? (1.0 + (v.y - u.target.y) * u.target.w)
        : ((v.y - u.target.y) * u.target.w - 1.0);
    gl_Position = vec4((v.x - u.target.x) * u.target.z - 1.0, clipY, 0.0, 1.0);
    vColor = c;
    vUv = v.zw;
    vLogicalY = v.y;
    vTexClamp = aTexClamp;
    vClip = aClip;
    vParams = aParams;
}
""";

    public static string TriangleMeshFragmentSource { get; } = BuildTriangleMeshFragmentSource();

    static string BuildTriangleMeshFragmentSource()
    {
        const string oldHeader = """
uniform sampler2D coverageTex;
uniform sampler2D clipTex;
uniform sampler2D dstTex;
uniform sampler2D clipShapesTex;

in vec2 vUv;
in vec2 vEdge;
in float vLogicalYw;
""";
        const string newHeader = """
uniform sampler2D lutTex;
uniform sampler2D clipTex;
uniform sampler2D dstTex;
uniform sampler2D clipShapesTex;

in vec4 vColor;
in vec2 vUv;
in float vLogicalY;
""";
        int mainIdx = PerspectiveFragmentSource.IndexOf("void main()", StringComparison.Ordinal);
        string prefix = PerspectiveFragmentSource[..mainIdx].Replace(oldHeader, newHeader, StringComparison.Ordinal);
        const string newMain = """
void main()
{
    vec2 p = vec2(gl_FragCoord.x + u.target.x, floor(vLogicalY) + 0.5);
    ivec2 ip = ivec2(floor(p));

    uint flags = uint(vParams.z + 0.5);
    vec4 src = vColor;
    if ((flags & 1u) != 0u) {
        vec2 lo = vTexClamp.xy;
        vec2 hi = vTexClamp.zw;
        vec4 texel;
        if ((flags & 2u) == 0u) {
            texel = readTex(lutTex, ivec2(clamp(floor(vUv), lo, hi)));
        } else {
            vec2 f = vUv - vec2(0.5);
            vec2 i0 = floor(f);
            vec2 t = clamp(f - i0, 0.0, 1.0);
            ivec2 a = ivec2(clamp(i0, lo, hi));
            ivec2 b = ivec2(clamp(i0 + vec2(1.0), lo, hi));
            vec4 c00 = readTex(lutTex, ivec2(a.x, a.y));
            vec4 c10 = readTex(lutTex, ivec2(b.x, a.y));
            vec4 c01 = readTex(lutTex, ivec2(a.x, b.y));
            vec4 c11 = readTex(lutTex, ivec2(b.x, b.y));
            vec4 topRow = c00 + (c10 - c00) * t.x;
            vec4 bottomRow = c01 + (c11 - c01) * t.x;
            texel = topRow + (bottomRow - topRow) * t.y;
        }
        src *= texel;
    }
    src = clamp(src, vec4(0.0), vec4(1.0));

    float cov = vParams.x;
    if (vClip.z != 0.0) cov *= readTex(clipTex, ip + ivec2(vClip.xy)).r;
    if (vClip.w != 0.0) {
        int clipIndex = int(vClip.w) - 1;
        vec4 cRect = readClipShape(clipIndex, 0);
        vec4 cRadiiX = readClipShape(clipIndex, 1);
        vec4 cRadiiY = readClipShape(clipIndex, 2);
        vec4 cFlags = readClipShape(clipIndex, 3);
        float cc = roundRectCoverage(cRect, cRadiiX, cRadiiY, p);
        cov *= cFlags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }

    uint blend = uint(vParams.y + 0.5);
    if (blend == 0u) {
        fragColor = src * cov;
        return;
    }
    vec4 d = readTex(dstTex, ip - ivec2(u.dst.xy));
    vec4 r = blendModes(src, d, blend - 1u);
    fragColor = d + (r - d) * cov;
}
""";
        return prefix + newMain;
    }

    /// <summary>当前支持的全部管线种类（测试据此检查完整性）。</summary>
    public static GpuPipelineKind[] PipelineKinds => new[]
    {
        GpuPipelineKind.Quad,
        GpuPipelineKind.QuadFast,
        GpuPipelineKind.QuadSolid,
        GpuPipelineKind.QuadFilter,
        GpuPipelineKind.QuadGlass,
        GpuPipelineKind.QuadFramebufferFetch,
        GpuPipelineKind.PerspectiveQuad,
        GpuPipelineKind.TriangleMesh,
    };

    /// <summary>顶点属性个数（<see cref="InstanceAttributeCount"/> 是实例结构体的字段数，二者相同）。</summary>
    public static int AttributeCount => InstanceAttributeCount;

    /// <summary>片元着色器使用的纹理单元个数（0..3 为槽位，4 为裁剪形状）。</summary>
    public const int TextureUnitCount = 5;
}
