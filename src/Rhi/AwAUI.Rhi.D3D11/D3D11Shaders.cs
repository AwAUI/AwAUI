using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.D3D11;

/// <summary>
/// 固定管线的 HLSL 源码（design/03 D10：手写、运行时由 D3DCompile 编译）。
/// 实例与常量的布局见 <see cref="GpuQuadInstance"/>、<see cref="GpuQuadUniforms"/>；
/// 覆盖率与混合公式从 Metal 参考实现（MetalShaders）逐行移植，与软件后端在容差内一致。
/// <para>
/// 与 Metal 的差别只在绑定模型：D3D11 的 t 寄存器由缓冲视图与纹理视图共用，
/// 因此实例数组绑定在 t0、裁剪形状数组绑定在 t1 的 <c>Buffer&lt;float4&gt;</c> 视图上，
/// 纹理移到 t2..t5；每个 Upload 范围按 16 字节对齐，着色器用常量里的 float4 基址索引。
/// </para>
/// </summary>
internal static partial class D3D11Shaders
{
    public const string VertexFunction = "quad_vertex";
    public const string FragmentFunction = "quad_fragment";
    public const string PerspectiveVertexFunction = "perspective_quad_vertex";
    public const string PerspectiveFragmentFunction = "perspective_quad_fragment";
    public const string VertexProfile = "vs_5_0";
    public const string FragmentProfile = "ps_5_0";

    /// <summary>一个 <see cref="GpuQuadInstance"/> 占 11 个 float4（176 字节）。</summary>
    public const int InstanceWords = 11;

    /// <summary>一个 <see cref="GpuPerspectiveQuadInstance"/> 占 8 个 float4（128 字节）。</summary>
    public const int PerspectiveInstanceWords = 8;

    /// <summary>一个 <see cref="GpuClipShape"/> 占 4 个 float4（64 字节）。</summary>
    public const int ClipShapeWords = 4;

    public const int InstanceSize = InstanceWords * 16;
    public const int PerspectiveInstanceSize = PerspectiveInstanceWords * 16;
    public const int ClipShapeSize = ClipShapeWords * 16;

    public const string Source = """
// ---------------------------------------------------------------- 布局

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

cbuffer QuadUniformsCB : register(b0) {
    float4 uTarget;   // xy = 附件左上角设备像素；zw = 2 / 宽、2 / 高
    float4 uDst;      // xy = 目标拷贝纹理左上角设备像素
};

cbuffer QuadBufferBases : register(b1) {
    uint instanceBase;   // 实例范围的第一个 float4
    uint clipBase;       // 裁剪形状范围的第一个 float4
    uint2 bufferPad;
};

// 上传块按 16 字节对齐；实例/裁剪形状按 float4 重新解释（不含格式转换）。
Buffer<float4> instanceWords : register(t0);
Buffer<float4> clipWords : register(t1);

Texture2D<float4> coverageTex : register(t2);
Texture2D<float4> lutTex : register(t3);
Texture2D<float4> clipTex : register(t4);
Texture2D<float4> dstTex : register(t5);

// 以上声明固定为 float4：D3D11 的纹理静态类型必须与 SRV 的组件数一致。
// RHI 的 R8 掩码 / 字形图集因此以 RGBA8 存储（r = 覆盖率，g/b = 0，a = 1），
// 与 Metal 的 texture2d<float> 读取 R8 时得到的 (r, 0, 0, 1) 相同（见 D3D11Mappings.ToPhysicalDxgiFormat）。

static const uint kInstanceWords = 11u;
static const uint kClipWords = 4u;

QuadInstance loadInstance(uint index) {
    uint b = instanceBase + index * kInstanceWords;
    QuadInstance q;
    q.bounds = instanceWords[b + 0u];
    q.shape = instanceWords[b + 1u];
    q.radiiX = instanceWords[b + 2u];
    q.radiiY = instanceWords[b + 3u];
    q.color = instanceWords[b + 4u];
    q.paint0 = instanceWords[b + 5u];
    q.paint1 = instanceWords[b + 6u];
    q.tex = instanceWords[b + 7u];
    q.clip = instanceWords[b + 8u];
    q.extra = instanceWords[b + 9u];
    q.kinds = asuint(instanceWords[b + 10u]);
    return q;
}

ClipShape loadClip(uint index) {
    uint b = clipBase + index * kClipWords;
    ClipShape c;
    c.rect = clipWords[b + 0u];
    c.radiiX = clipWords[b + 1u];
    c.radiiY = clipWords[b + 2u];
    c.flags = clipWords[b + 3u];
    return c;
}

struct VOut {
    float4 position : SV_Position;
    nointerpolation uint instance : TEXCOORD0;
};

VOut quad_vertex(uint vid : SV_VertexID, uint iid : SV_InstanceID) {
    QuadInstance q = loadInstance(iid);
    float4 b = q.bounds;
    float x = ((vid & 1u) != 0u) ? b.z : b.x;
    float y = ((vid & 2u) != 0u) ? b.w : b.y;
    VOut o;
    o.position = float4((x - uTarget.x) * uTarget.z - 1.0, 1.0 - (y - uTarget.y) * uTarget.w, 0.0, 1.0);
    o.instance = iid;
    return o;
}

// ---------------------------------------------------------------- 覆盖率

// 像素 [p-0.5, p+0.5]^2 与矩形 r 的重叠面积（与软件后端 FillRect 相同）
float rectCoverage(float4 r, float2 p) {
    float2 lo = max(p - 0.5, r.xy);
    float2 hi = min(p + 0.5, r.zw);
    float2 o = max(hi - lo, 0.0);
    return o.x * o.y;
}

// 单位像素被半平面 { x : n·(x − c) <= s } 覆盖的精确面积；n 为单位向量，s 为像素中心到边界的有符号距离（内部为正）
float halfPlaneCoverage(float2 n, float s) {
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

void cornerRadius(float4 r, float4 rx, float4 ry, float2 p, out bool left, out bool top, out float2 rad) {
    left = p.x < (r.x + r.z) * 0.5;
    top = p.y < (r.y + r.w) * 0.5;
    if (top) rad = left ? float2(rx.x, ry.x) : float2(rx.y, ry.y);
    else rad = left ? float2(rx.w, ry.w) : float2(rx.z, ry.z);
}

float roundRectCoverage(float4 r, float4 rx, float4 ry, float2 p) {
    float base = rectCoverage(r, p);
    if (base <= 0.0) return 0.0;
    bool left, top;
    float2 rad;
    cornerRadius(r, rx, ry, p, left, top, rad);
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

float applyAliasing(float cov, uint paintBits) {
    return (paintBits & 256u) != 0u ? (cov >= 0.5 ? 1.0 : 0.0) : cov;
}

// ---------------------------------------------------------------- 阴影（解析高斯模糊）

// Abramowitz–Stegun 7.1.26，最大误差 1.5e-7
float erfApprox(float x) {
    float a = abs(x);
    float t = 1.0 / (1.0 + 0.3275911 * a);
    float y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * exp(-a * a);
    return x < 0.0 ? -y : y;
}

// 标准差 sigma 的高斯分布在 (-inf, x] 上的积分
float gaussCdf(float x, float sigma) {
    return 0.5 + 0.5 * erfApprox(x * (0.70710678 / sigma));
}

// 圆角矩形在高度 y 处的水平范围
float2 roundRectSpan(float4 r, float4 rx, float4 ry, float y) {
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
float normInv(float u) {
    float p = clamp(u, 1e-6, 1.0 - 1e-6);
    float q = p < 0.5 ? p : 1.0 - p;
    float t = sqrt(-2.0 * log(q));
    float num = 2.515517 + t * (0.802853 + t * 0.010328);
    float den = 1.0 + t * (1.432788 + t * (0.189269 + t * 0.001308));
    float z = t - num / den;
    return p < 0.5 ? -z : z;
}

// [y0, y1] 上按高斯 CDF 空间 u = Φ((y - p.y) / σ) 做 6 点 Gauss-Legendre 求积
float blurBand(float4 r, float4 rx, float4 ry, float sigma, float2 p, float y0, float y1) {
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
float blurredRoundRect(float4 r, float4 rx, float4 ry, float sigma, float2 p) {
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

float shadowShape(QuadInstance q, float2 p) {
    float sigma = q.extra.x;
    return sigma < 0.3 ? roundRectCoverage(q.shape, q.radiiX, q.radiiY, p)
                       : blurredRoundRect(q.shape, q.radiiX, q.radiiY, sigma, p);
}

// ---------------------------------------------------------------- 画刷

float applySpread(float t, uint spread) {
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
bool twoPointConical(float2 q, float4 e, float a, out float t) {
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

float4 gradientColor(QuadInstance q, float2 p, uint kind, uint spread, Texture2D<float4> lut) {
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
        if (!twoPointConical(float2(qx, qy), q.extra, q.paint1.w, tc)) return float4(0.0, 0.0, 0.0, 0.0);
        t = applySpread(tc, spread);
    } else {
        float qy = dot(q.paint1.xyz, hp);
        const float twoPi = 6.28318530718;
        float a = fmod(atan2(qy, qx) - q.paint1.w, twoPi);
        if (a < 0.0) a += twoPi;
        t = applySpread((a / twoPi - q.extra.x) * q.extra.y, spread);   // 转数 → t（Extra.xy，见 QuadPaint.Conic）
    }
    int row = (int)q.paint0.w;
    float f = t * 255.0;
    int k = (int)f;
    if (k >= 255) return lut.Load(int3(255, row, 0));
    if (k < 0) return lut.Load(int3(0, row, 0));
    float4 c0 = lut.Load(int3(k, row, 0));
    float4 c1 = lut.Load(int3(k + 1, row, 0));
    return c0 + (c1 - c0) * (f - (float)k);
}

// 位图采样（QuadPaint.Image，与软件后端 ImageShader 相同）：(u, v) = (paint0·(p,1), paint1·(p,1)) 为纹素坐标；
// extra = 纹素下标的钳制范围 (x0, y0, x1, y1)（含两端）；mode 0 = 最近，1 = 双线性；paint1.w = 不透明度。
// 下标先在浮点域钳制再转整数（巨大或越界的坐标也只会读到钳制范围内的纹素）。
float4 imageColor(QuadInstance q, float2 p, uint paintBits, Texture2D<float4> img) {
    uint mode = (paintBits >> 4) & 15u;
    float3 hp = float3(p, 1.0);
    float2 uv = float2(dot(q.paint0.xyz, hp), dot(q.paint1.xyz, hp));
    float2 lo = q.extra.xy, hi = q.extra.zw;
    float4 c;
    if (mode == 0u) {
        c = img.Load(int3((int2)clamp(floor(uv), lo, hi), 0));
    } else {
        float2 f = uv - 0.5;
        float2 i0 = floor(f);
        float2 t = clamp(f - i0, 0.0, 1.0);
        int2 a = (int2)clamp(i0, lo, hi);
        int2 b = (int2)clamp(i0 + 1.0, lo, hi);
        float4 c00 = img.Load(int3(a.x, a.y, 0));
        float4 c10 = img.Load(int3(b.x, a.y, 0));
        float4 c01 = img.Load(int3(a.x, b.y, 0));
        float4 c11 = img.Load(int3(b.x, b.y, 0));
        float4 top = c00 + (c10 - c00) * t.x;
        float4 bottom = c01 + (c11 - c01) * t.x;
        c = top + (bottom - top) * t.y;
    }
    if ((paintBits & 512u) != 0u) c.rgb *= c.a;
    return c * q.paint1.w;
}

// ---------------------------------------------------------------- 混合（W3C Compositing 1）

float hardLight(float cs, float cb) { return cs <= 0.5 ? cb * 2.0 * cs : cb + (2.0 * cs - 1.0) - cb * (2.0 * cs - 1.0); }

float softLight(float cs, float cb) {
    if (cs <= 0.5) return cb - (1.0 - 2.0 * cs) * cb * (1.0 - cb);
    float d = cb <= 0.25 ? ((16.0 * cb - 12.0) * cb + 4.0) * cb : sqrt(cb);
    return cb + (2.0 * cs - 1.0) * (d - cb);
}


float luminosity(float3 c) { return 0.3 * c.x + 0.59 * c.y + 0.11 * c.z; }
float saturation(float3 c) { return max(c.x, max(c.y, c.z)) - min(c.x, min(c.y, c.z)); }

float3 clipColor(float3 c) {
    float l = luminosity(c);
    float n = min(c.x, min(c.y, c.z));
    float x = max(c.x, max(c.y, c.z));
    if (n < 0.0) c = float3(l, l, l) + (c - float3(l, l, l)) * (l / (l - n));
    if (x > 1.0) c = float3(l, l, l) + (c - float3(l, l, l)) * ((1.0 - l) / (x - l));
    return c;
}

float3 setLuminosity(float3 c, float l) {
    float d = l - luminosity(c);
    return clipColor(c + float3(d, d, d));
}

float3 setSaturation(float3 c, float s) {
    float n = min(c.x, min(c.y, c.z));
    float x = max(c.x, max(c.y, c.z));
    if (!(x > n)) return float3(0.0, 0.0, 0.0);
    float k = s / (x - n);
    return float3(c.x == n ? 0.0 : (c.x == x ? s : (c.x - n) * k),
                  c.y == n ? 0.0 : (c.y == x ? s : (c.y - n) * k),
                  c.z == n ? 0.0 : (c.z == x ? s : (c.z - n) * k));
}

float3 nonSeparable(float3 cs, float3 cb, uint mode) {
    if (mode == 17u) return setLuminosity(setSaturation(cs, saturation(cb)), luminosity(cb));   // Hue
    if (mode == 18u) return setLuminosity(setSaturation(cb, saturation(cs)), luminosity(cb));   // Saturation
    if (mode == 19u) return setLuminosity(cs, luminosity(cb));                                  // Color
    return setLuminosity(cb, luminosity(cs));                                                   // Luminosity
}

float blendChannel(float cs, float cb, float sa, float da, uint mode) {
    float Cs = sa > 0.0 ? cs / sa : 0.0;
    float Cb = da > 0.0 ? cb / da : 0.0;
    float b;
    switch ((int)mode) {
        case 6: b = Cs * Cb; break;                                     // Multiply
        case 7: b = Cs + Cb - Cs * Cb; break;                           // Screen
        case 8: b = hardLight(Cb, Cs); break;                           // Overlay
        case 9: b = min(Cs, Cb); break;                                 // Darken
        case 10: b = max(Cs, Cb); break;                                // Lighten
        case 11: b = Cb <= 0.0 ? 0.0 : (Cs >= 1.0 ? 1.0 : min(1.0, Cb / (1.0 - Cs))); break;          // ColorDodge
        case 12: b = Cb >= 1.0 ? 1.0 : (Cs <= 0.0 ? 0.0 : 1.0 - min(1.0, (1.0 - Cb) / Cs)); break;    // ColorBurn
        case 13: b = hardLight(Cs, Cb); break;                          // HardLight
        case 14: b = softLight(Cs, Cb); break;                          // SoftLight
        case 15: b = abs(Cs - Cb); break;                               // Difference
        case 16: b = Cs + Cb - 2.0 * Cs * Cb; break;                    // Exclusion
        default: b = Cs; break;
    }
    return cs * (1.0 - da) + cb * (1.0 - sa) + sa * da * b;
}

float4 blendModes(float4 s, float4 d, uint mode) {
    switch ((int)mode) {
        case 0: return s + d * (1.0 - s.w);           // SrcOver
        case 1: return s;                              // Src
        case 2: return float4(0.0, 0.0, 0.0, 0.0);     // Clear
        case 3: return d * s.w;                        // DstIn
        case 4: return d * (1.0 - s.w);                // DstOut
        case 5: return min((float4)1.0, s + d);        // Plus
        case 21: return s * d.w;                       // SrcIn
        case 22: return s * (1.0 - d.w);               // SrcOut
        case 23: return s * d.w + d * (1.0 - s.w);     // SrcAtop
        case 24: return d + s * (1.0 - d.w);           // DstOver
        case 25: return d * s.w + s * (1.0 - d.w);     // DstAtop
        case 26: return s * (1.0 - d.w) + d * (1.0 - s.w); // Xor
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

float4 filterRead(Texture2D<float4> t, int2 c, float4 valid) {
    if (c.x < (int)valid.x || c.y < (int)valid.y || c.x >= (int)valid.z || c.y >= (int)valid.w) return float4(0.0, 0.0, 0.0, 0.0);
    return t.Load(int3(c, 0));
}

float4 filterPass(QuadInstance q, float2 p, int2 ip, Texture2D<float4> src, Texture2D<float4> src2) {
    uint op = q.kinds.z;
    int2 off = (int2)q.tex.xy;
    uint srcW, srcH;
    src.GetDimensions(srcW, srcH);
    int2 vmin = max((int2)q.radiiY.xy, int2(0, 0));
    int2 vmax = min((int2)q.radiiY.zw, int2((int)srcW, (int)srcH));
    if (op == 0u) {
        float4 c = filterRead(src, ip + off, q.radiiY);
        float a = c.w;
        float4 u = a > 0.0 ? float4(c.xyz / a, a) : float4(0.0, 0.0, 0.0, a);
        float nr = clamp(dot(q.paint0, u) + q.extra.x, 0.0, 1.0);
        float ng = clamp(dot(q.paint1, u) + q.extra.y, 0.0, 1.0);
        float nb = clamp(dot(q.shape, u) + q.extra.z, 0.0, 1.0);
        float na = clamp(dot(q.radiiX, u) + q.extra.w, 0.0, 1.0);
        return float4(nr * na, ng * na, nb * na, na);
    }
    if (op == 1u) {
        int k = (int)q.extra.x;
        int2 base = ip * k + off;
        int a0 = max(0, vmin.x - base.x);
        int a1 = min(k, vmax.x - base.x);
        int b0 = max(0, vmin.y - base.y);
        int b1 = min(k, vmax.y - base.y);
        float4 acc = float4(0.0, 0.0, 0.0, 0.0);
        for (int b = b0; b < b1; b++)
            for (int a = a0; a < a1; a++)
                acc += src.Load(int3(base + int2(a, b), 0));
        return acc / (float)(k * k);
    }
    if (op == 2u || op == 3u) {
        float inv = q.extra.x;
        int r = (int)q.extra.y;
        bool isX = (op == 2u);
        int2 axis = isX ? int2(1, 0) : int2(0, 1);
        int2 cp = ip + off;
        float c = inv > 0.0 ? exp(-2.0 * inv) : 1.0;
        float d = inv > 0.0 ? exp(-inv) : 1.0;
        float g = d;
        int2 lo = cp - axis * r;
        int2 hi = cp + axis * r;
        if (lo.x >= vmin.x && lo.y >= vmin.y && hi.x < vmax.x && hi.y < vmax.y) {
            float4 acc = src.Load(int3(cp, 0));
            for (int t = 1; t <= r; t++) {
                acc += g * (src.Load(int3(cp - axis * t, 0)) + src.Load(int3(cp + axis * t, 0)));
                d *= c;
                g *= d;
            }
            return acc * q.extra.z;
        }
        int orth = isX ? cp.y : cp.x;
        if (orth < (isX ? vmin.y : vmin.x) || orth >= (isX ? vmax.y : vmax.x)) return float4(0.0, 0.0, 0.0, 0.0);
        int pos = isX ? cp.x : cp.y;
        int pMin = isX ? vmin.x : vmin.y;
        int pMax = isX ? vmax.x : vmax.y;
        float4 acc = (pos >= pMin && pos < pMax) ? src.Load(int3(cp, 0)) : float4(0.0, 0.0, 0.0, 0.0);
        for (int t = 1; t <= r; t++) {
            float4 s = float4(0.0, 0.0, 0.0, 0.0);
            if (pos - t >= pMin && pos - t < pMax) s += src.Load(int3(cp - axis * t, 0));
            if (pos + t >= pMin && pos + t < pMax) s += src.Load(int3(cp + axis * t, 0));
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
        int2 i0 = (int2)f + off;
        float4 c00 = filterRead(src, i0, q.radiiY);
        float4 c10 = filterRead(src, i0 + int2(1, 0), q.radiiY);
        float4 c01 = filterRead(src, i0 + int2(0, 1), q.radiiY);
        float4 c11 = filterRead(src, i0 + int2(1, 1), q.radiiY);
        float4 top = c00 + (c10 - c00) * t.x;
        float4 bottom = c01 + (c11 - c01) * t.x;
        return top + (bottom - top) * t.y;
    }
    float4 c = filterRead(src, ip + off, q.radiiY);
    float s = filterRead(src2, ip + (int2)q.paint0.xy, q.radiiX).w;
    return c + q.color * (s * (1.0 - c.w));
}

// ---------------------------------------------------------------- 片元

float4 quad_fragment(VOut input) : SV_Target {
    QuadInstance q = loadInstance(input.instance);
    float2 p = input.position.xy + uTarget.xy;
    int2 ip = (int2)floor(p);
    uint shape = q.kinds.x;
    uint paintBits = q.kinds.y;
    float cov = 1.0;
    float4 src;

    if (shape == 7u) {
        return filterPass(q, p, ip, coverageTex, lutTex);
    }
    if (shape == 4u) {
        src = coverageTex.Load(int3(ip + (int2)q.tex.xy, 0));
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
        }
        else if (shape == 3u) cov = coverageTex.Load(int3(ip + (int2)q.tex.xy, 0)).r;
        else if (shape == 5u) {
            // 外阴影：被盒子完全盖住的像素不必求模糊
            float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
            cov = box >= 1.0 ? 0.0 : shadowShape(q, p) * (1.0 - box);
        }
        else {
            float box = roundRectCoverage(q.paint0, q.paint1, q.tex, p);
            cov = box <= 0.0 ? 0.0 : (1.0 - shadowShape(q, p)) * box;
        }
        uint paint = paintBits & 15u;
        if (paint == 0u) src = q.color;
        else if (paint == 5u) src = imageColor(q, p, paintBits, lutTex);
        else src = gradientColor(q, p, paint, (paintBits >> 4) & 15u, lutTex);
    }
    if (q.clip.z != 0.0) cov *= clipTex.Load(int3(ip + (int2)q.clip.xy, 0)).r;
    if (q.clip.w != 0.0) {
        ClipShape c = loadClip((uint)q.clip.w - 1u);
        float cc = roundRectCoverage(c.rect, c.radiiX, c.radiiY, p);
        cov *= c.flags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }

    uint blend = q.kinds.w;
    if (blend == 0u) return src * cov;
    float4 d = dstTex.Load(int3(ip - (int2)uDst.xy, 0));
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

static const uint kPerspectiveInstanceWords = 8u;

PerspectiveQuadInstance loadPerspectiveInstance(uint index) {
    uint b = instanceBase + index * kPerspectiveInstanceWords;
    PerspectiveQuadInstance q;
    q.v0 = instanceWords[b + 0u];
    q.v1 = instanceWords[b + 1u];
    q.v2 = instanceWords[b + 2u];
    q.v3 = instanceWords[b + 3u];
    q.vCoord = instanceWords[b + 4u];
    q.texClamp = instanceWords[b + 5u];
    q.clip = instanceWords[b + 6u];
    q.params = instanceWords[b + 7u];
    return q;
}

struct PVOut {
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    nointerpolation uint instance : TEXCOORD1;
    noperspective float4 edgeDist : TEXCOORD2;
};

float perspectiveEdgeDist(float2 p, float2 a, float2 b, float orient) {
    float2 e = b - a;
    float len = length(e);
    if (len < 1e-5) return 100.0;
    float2 n = float2(-e.y, e.x) * (orient / len);
    return dot(p - a, n);
}

PVOut perspective_quad_vertex(uint vid : SV_VertexID, uint iid : SV_InstanceID) {
    PerspectiveQuadInstance q = loadPerspectiveInstance(iid);
    float4 v;
    float vy;
    if (vid == 0u) { v = q.v0; vy = q.vCoord.x; }
    else if (vid == 1u) { v = q.v1; vy = q.vCoord.y; }
    else if (vid == 2u) { v = q.v2; vy = q.vCoord.z; }
    else { v = q.v3; vy = q.vCoord.w; }
    float w = v.w;
    PVOut o;
    o.position = float4((v.x - uTarget.x * w) * uTarget.z - w,
                        w - (v.y - uTarget.y * w) * uTarget.w,
                        0.0, w);
    o.uv = float2(v.z, vy);
    o.instance = iid;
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
        o.edgeDist = float4(100.0, 100.0, 100.0, 100.0);
    }
    return o;
}

float4 perspective_quad_fragment(PVOut input) : SV_Target {
    PerspectiveQuadInstance q = loadPerspectiveInstance(input.instance);
    float2 p = input.position.xy + uTarget.xy;
    int2 ip = (int2)floor(p);
    uint flags = (uint)q.params.z;
    float2 lo = q.texClamp.xy, hi = q.texClamp.zw;
    float4 src;
    if ((flags & 1u) == 0u) {
        src = coverageTex.Load(int3((int2)clamp(floor(input.uv), lo, hi), 0));
    } else {
        float2 f = input.uv - 0.5;
        float2 i0 = floor(f);
        float2 t = clamp(f - i0, 0.0, 1.0);
        int2 a = (int2)clamp(i0, lo, hi);
        int2 b = (int2)clamp(i0 + 1.0, lo, hi);
        float4 c00 = coverageTex.Load(int3(a.x, a.y, 0));
        float4 c10 = coverageTex.Load(int3(b.x, a.y, 0));
        float4 c01 = coverageTex.Load(int3(a.x, b.y, 0));
        float4 c11 = coverageTex.Load(int3(b.x, b.y, 0));
        float4 top = c00 + (c10 - c00) * t.x;
        float4 bottom = c01 + (c11 - c01) * t.x;
        src = top + (bottom - top) * t.y;
    }
    if ((flags & 2u) != 0u) src.rgb *= src.a;

    float cov = q.params.x;
    if (q.params.w != 0.0) {
        float4 ec = clamp(input.edgeDist + 0.5, 0.0, 1.0);
        cov *= (ec.x * ec.y) * (ec.z * ec.w);
    }
    if (q.clip.z != 0.0) cov *= clipTex.Load(int3(ip + (int2)q.clip.xy, 0)).r;
    if (q.clip.w != 0.0) {
        ClipShape c = loadClip((uint)q.clip.w - 1u);
        float cc = roundRectCoverage(c.rect, c.radiiX, c.radiiY, p);
        cov *= c.flags.x != 0.0 ? (cc >= 0.5 ? 1.0 : 0.0) : cc;
    }

    uint blend = (uint)q.params.y;
    if (blend == 0u) return src * cov;
    float4 d = dstTex.Load(int3(ip - (int2)uDst.xy, 0));
    float4 r = blendModes(src, d, blend - 1u);
    return d + (r - d) * cov;
}
""";
}
