using System.Numerics;
using System.Runtime.InteropServices;

namespace AwAUI.Render.Rhi;

/// <summary>
/// <see cref="GpuPipelineKind.Quad"/> 管线的实例数据（176 字节，按 16 字节对齐的 11 个四元组）。
/// 这是 RHI 与各图形 API 着色器之间的契约：每个后端的着色器都必须按这里的语义实现。
/// <para>
/// 坐标一律为「设备像素」（渲染目标所在的全局像素坐标，像素中心在 .5）。一个实例画一个轴对齐的四边形
/// <see cref="Bounds"/>（整数坐标，调用方已与裁剪矩形求交），片元着色器在其中按 <see cref="QuadShape"/> 求覆盖率、
/// 按 <see cref="QuadPaint"/> 求预乘颜色，再乘以可选的裁剪蒙版：
/// </para>
/// <code>
/// cov  = shapeCoverage(p) · (Clip.z != 0 ? clipTexture.read(floor(p) + Clip.xy).r : 1)
///                        · (Clip.w != 0 ? roundRectCoverage(clipShapes[Clip.w − 1], p) : 1)
/// src  = paint(p)                                    // 预乘
/// 输出 = Kinds.w == 0 ? src · cov                    // 交给固定功能混合（通常 PremultipliedOver）
///                     : lerp(d, blend(src, d), cov)  // d = dstTexture.read(floor(p) − Uniforms.Dst.xy)，固定功能为 Replace
/// </code>
/// <para>纹理槽位：0 覆盖率或图层纹理，1 渐变查找表，2 裁剪蒙版，3 目标拷贝（读目标的混合模式）。读取均为整数纹素，不做过滤。</para>
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuQuadInstance
{
    /// <summary>要光栅化的四边形：left, top, right, bottom（整数）。</summary>
    public Vector4 Bounds;

    /// <summary>形状矩形 left, top, right, bottom（矩形、圆角矩形、外圈、阴影形状）。</summary>
    public Vector4 Shape;

    /// <summary>四角水平半径：左上、右上、右下、左下。阴影种类中为模糊形状的半径。</summary>
    public Vector4 RadiiX;

    /// <summary>四角垂直半径，顺序同 <see cref="RadiiX"/>。</summary>
    public Vector4 RadiiY;

    /// <summary>纯色画刷的预乘颜色；<see cref="QuadShape.Layer"/> 时 x 为图层不透明度。</summary>
    public Vector4 Color;

    /// <summary>
    /// 渐变参数第一行：q.x = dot(xyz, (p, 1))；w 为查找表行号。
    /// 阴影种类中为原始形状矩形（外阴影要挖掉的盒子 / 内阴影所在的盒子）。
    /// </summary>
    public Vector4 Paint0;

    /// <summary>
    /// 渐变参数第二行：q.y = dot(xyz, (p, 1))；锥形渐变的 w 为起始角（弧度），双点锥形渐变的 w 为 a（见 <see cref="QuadPaint.TwoPointConical"/>）。
    /// 阴影种类中为原始形状的水平半径。
    /// </summary>
    public Vector4 Paint1;

    /// <summary>
    /// 覆盖率 / 图层纹理的映射：纹素 = floor(p) + xy。
    /// <see cref="QuadShape.Ring"/> 中为内圈矩形 left, top, right, bottom；阴影种类中为原始形状的垂直半径。
    /// </summary>
    public Vector4 Texture;

    /// <summary>
    /// 裁剪：xy = 蒙版映射（纹素 = floor(p) + xy），z ≠ 0 表示启用蒙版；
    /// w ≠ 0 表示解析裁剪形状，取 <see cref="GpuQuadUniforms.ClipShapeSlot"/> 处数组的第 w − 1 项。
    /// 液态玻璃滤镜中复用于传递正向变换的线性部分（见 <see cref="QuadFilterOp.Glass"/>），裁剪在合成时施加。
    /// </summary>
    public Vector4 Clip;

    /// <summary>
    /// 种类相关参数：阴影种类中 x = 高斯 σ（设备像素）；双点锥形渐变中为 (cd.x, cd.y, r0, dr)；
    /// 锥形渐变中 xy = (bias, scale)：t = (转数 − bias) · scale，再按扩展模式映射（见 <see cref="QuadPaint.Conic"/>）。
    /// </summary>
    public Vector4 Extra;

    /// <summary>x = <see cref="QuadShape"/>；y = <see cref="QuadPaint"/> | (扩展模式 &lt;&lt; 4) | (不抗锯齿 &lt;&lt; 8)；z = <see cref="QuadShape.Filter"/> 的操作（<see cref="QuadFilterOp"/>），其他形状为 0；w = 0 或 混合模式 + 1（读目标）。</summary>
    public QuadKinds Kinds;

    public const int SizeInBytes = 176;
}

/// <summary>四个 32 位无符号整数（与着色器的 uint4 对应）。</summary>
[StructLayout(LayoutKind.Sequential)]
public struct QuadKinds
{
    public uint Shape;
    public uint Paint;
    public uint Reserved;
    public uint Blend;
}

/// <summary><see cref="GpuQuadInstance.Kinds"/>.x：覆盖率的求法。</summary>
public static class QuadShape
{
    /// <summary>轴对齐矩形的精确面积覆盖率（水平重叠 × 垂直重叠）。</summary>
    public const uint Rect = 0;
    /// <summary>四角独立的椭圆角圆角矩形，角区按到椭圆的距离求半平面覆盖率。</summary>
    public const uint RoundRect = 1;
    /// <summary>
    /// 外圈圆角矩形减去内圈（描边矩形 / 圆角矩形）。内圈矩形在 Texture；内圈半径 = max(外圈半径 − 线宽, 0)，
    /// 水平线宽 = 内圈 left − 外圈 left，垂直线宽 = 内圈 top − 外圈 top。
    /// </summary>
    public const uint Ring = 2;
    /// <summary>A8 覆盖率纹理（路径掩码、字形）：纹素 = floor(p) + Texture.xy。</summary>
    public const uint Mask = 3;
    /// <summary>RGBA 图层纹理（预乘）作为颜色，覆盖率 = Color.x（不透明度）。</summary>
    public const uint Layer = 4;
    /// <summary>外阴影：模糊的形状（Shape/Radii，σ = Extra.x）×（1 − 原始形状覆盖率）。</summary>
    public const uint OuterShadow = 5;
    /// <summary>内阴影：（1 − 模糊的洞）× 原始形状覆盖率。</summary>
    public const uint InsetShadow = 6;

    /// <summary>
    /// 滤镜的一步（第九批，见 <see cref="QuadFilterOp"/>）：读槽位 0 的输入图像（与槽位 1 的第二输入），输出预乘颜色，覆盖率恒为 1、不读裁剪，
    /// 以 Replace 写入离屏目标。<see cref="GpuQuadInstance.Kinds"/>.z = 操作；输入纹素 = floor(p) + Texture.xy（降采样为 floor(p)·k + Texture.xy），
    /// RadiiY = 输入图像在纹理中的有效范围 (x0, y0, x1, y1)，范围外读作透明黑。
    /// </summary>
    public const uint Filter = 7;

    /// <summary>
    /// 解析胶囊线段（圆端描边快路径）：Shape = (ax, ay, bx, by)，Extra.x = 半径（线宽 / 2，设备像素），
    /// Extra.y = 0 表示未触及裁剪边界（免片元裁剪），1 表示需按 Bounds 裁剪。顶点着色器沿线段方向生成紧致旋转带状四边形。
    /// </summary>
    public const uint Capsule = 8;
}

/// <summary>
/// <see cref="QuadShape.Filter"/> 的操作（<see cref="GpuQuadInstance.Kinds"/>.z）。语义与软件后端的滤镜执行器逐步相同（design/03「滤镜」）。
/// </summary>
public static class QuadFilterOp
{
    /// <summary>颜色矩阵：非预乘颜色 u = (rgb / a, a)，结果 = clamp(dot(行, u) + 偏移)，再预乘。行 R、G、B、A 在 Paint0、Paint1、Shape、RadiiX，偏移在 Extra。</summary>
    public const uint ColorMatrix = 0;

    /// <summary>k×k 方块平均（Extra.x = k）：输出纹素 i 读输入纹素 i·k + (0..k−1) + Texture.xy。</summary>
    public const uint Downsample = 1;

    /// <summary>水平高斯卷积：Extra = (1 / 2σ², 半径 r, 1 / 权重和)，权重 exp(−t²/2σ²)，t = −r..r。</summary>
    public const uint BlurX = 2;

    /// <summary>垂直高斯卷积，参数同 <see cref="BlurX"/>。</summary>
    public const uint BlurY = 3;

    /// <summary>双线性放大（Extra.x = k）：u = p / k − 0.5（p 为像素中心），读输入纹素 floor(u) + Texture.xy 及其右 / 下邻。</summary>
    public const uint Upsample = 4;

    /// <summary>投影合成：I = 输入（槽位 0），S = 第二输入（槽位 1，纹素 = floor(p) + Paint0.xy，有效范围 RadiiX），输出 I + Color × S.a × (1 − I.a)。</summary>
    public const uint DropShadow = 5;

    /// <summary>水平可分离降采样（Extra.x = k）：输出纹素 (i, y) 读输入 (i·k + 0..k−1, y) + Texture.xy。</summary>
    public const uint DownsampleX = 6;

    /// <summary>垂直可分离降采样（Extra.x = k）：输出纹素 (x, j) 读输入 (x, j·k + 0..k−1) + Texture.xy。</summary>
    public const uint DownsampleY = 7;

    /// <summary>
    /// 液态玻璃（折射 + 边缘高光，与软件后端的 FilterExecutor.Glass 逐句相同，见 AwAUI.Render.Raster.GlassMath）。
    /// 支持特化管线时绑定 <see cref="GpuPipelineKind.QuadGlass"/>，否则使用通用 <see cref="GpuPipelineKind.Quad"/>。
    /// Shape = 局部中心与半宽高 (cx, cy, hx, hy)；RadiiX / Color = 四角水平 / 垂直半径（左上、右上、右下、左下，已钳制到半宽高）；
    /// Paint0 = 设备 → 局部逆变换的 (M11, M12, M21, M22)；Paint1 = (M31, M32, 弧面宽度, 位移)；
    /// Clip = 局部 → 设备线性变换 (M11, M12, M21, M22)，Texture.zw = 局部光源方向；两者均在建计划时计算。
    /// Extra.xyz = (色散, 高光强度, 高光带宽)。输入纹素 = p + Texture.xy − 0.5（双线性，钳制在 RadiiY 内）。
    /// </summary>
    public const uint Glass = 8;
}

/// <summary><see cref="GpuQuadInstance.Kinds"/>.y 的低 4 位：画刷种类。</summary>
public static class QuadPaint
{
    public const uint Solid = 0;
    public const uint Linear = 1;
    public const uint Radial = 2;
    /// <summary>
    /// 锥形渐变。q = (Paint0·(p,1), Paint1·(p,1)) 是以圆心为原点的渐变空间坐标，Paint1.w = 起始角（弧度）；
    /// 转数 u = ((atan2(q.y, q.x) − 起始角) mod 2π) / 2π ∈ [0, 1)，t = (u − Extra.x) · Extra.y，再按扩展模式映射后查表。
    /// </summary>
    public const uint Conic = 3;

    /// <summary>
    /// 双点锥形渐变（带焦点的径向渐变，Canvas 2D 的 createRadialGradient 语义）。q = (Paint0·(p,1), Paint1·(p,1)) 是以起始圆圆心为原点、
    /// 归一化后的渐变空间坐标；Extra = (cd.x, cd.y, r0, dr)：结束圆圆心、起始圆半径、半径差（同一单位），Paint1.w = a = cd·cd − dr²。
    /// 解 a·t² − 2b·t + c = 0（b = q·cd + r0·dr，c = q·q − r0²），取 r0 + t·dr ≥ 0 的最大根；|a| &lt; 1e-5 时为一次方程 t = c / 2b。
    /// 无解的像素输出透明。t 再按扩展模式映射后查表。
    /// </summary>
    public const uint TwoPointConical = 4;

    /// <summary>
    /// 位图采样（DisplayList 的 DrawImage）。纹理绑定在渐变表的槽位（<see cref="GpuQuadUniforms.GradientTextureSlot"/>，按整数纹素读取）。
    /// (u, v) = (Paint0·(p,1), Paint1·(p,1)) 是设备像素中心 p 对应的纹素坐标；Extra = (x0, y0, x1, y1) 是纹素下标的钳制范围（含两端，
    /// 源矩形之外的纹素不会被读到）；Paint1.w = 不透明度（乘到预乘颜色上）。扩展模式位（<see cref="SpreadShift"/>）为采样方式：
    /// 0 = 最近（纹素 ⌊u⌋, ⌊v⌋），1 = 双线性（纹素中心在 i + 0.5，读 ⌊u − 0.5⌋ 与其右 / 下邻的四个纹素按小数部分插值）。
    /// 下标先在浮点域钳制再转为整数。语义与软件后端的 ImageShader 相同；缩小用的 mip 级别由 CPU 构造后作为普通纹理上传。
    /// </summary>
    public const uint Image = 5;

    /// <summary>扩展模式所在的位移（0 = Pad、1 = Repeat、2 = Reflect）。</summary>
    public const int SpreadShift = 4;

    /// <summary>不抗锯齿标志：覆盖率按 0.5 取阈值。</summary>
    public const uint Aliased = 1u << 8;

    /// <summary>外部纹理为非预乘 Alpha（<see cref="Image"/> 时片元着色器将 rgb 乘以 a）。</summary>
    public const uint Unpremultiplied = 1u << 9;
}

/// <summary><see cref="GpuPipelineKind.Quad"/> 管线的常量（32 字节），绑定在 <see cref="Slot"/>。</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuQuadUniforms
{
    /// <summary>xy = 附件左上角纹素对应的设备像素坐标；zw = 2 / 附件宽、2 / 附件高。</summary>
    public Vector4 Target;

    /// <summary>xy = 目标拷贝纹理左上角对应的设备像素坐标。</summary>
    public Vector4 Dst;

    /// <summary>实例数组的缓冲槽位。</summary>
    public const int InstanceSlot = 0;

    /// <summary><see cref="GpuClipShape"/> 数组的缓冲槽位（没有解析裁剪时也要绑定一个缓冲）。</summary>
    public const int ClipShapeSlot = 2;

    /// <summary>常量的槽位。</summary>
    public const int Slot = 1;

    public const int CoverageTextureSlot = 0;
    public const int GradientTextureSlot = 1;
    public const int ClipTextureSlot = 2;
    public const int DstTextureSlot = 3;

    /// <summary>每个实例的顶点数（三角形带）。</summary>
    public const int VertexCount = 4;
}

/// <summary>
/// 解析裁剪形状（64 字节）：轴对齐的圆角矩形（半径全为 0 时即抗锯齿的矩形裁剪），覆盖率求法与 <see cref="QuadShape.RoundRect"/> 相同。
/// 一帧的所有裁剪形状放在一个数组里，实例经 <see cref="GpuQuadInstance.Clip"/>.w 引用。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuClipShape
{
    /// <summary>left, top, right, bottom（设备像素）。</summary>
    public Vector4 Rect;
    public Vector4 RadiiX;
    public Vector4 RadiiY;
    /// <summary>x ≠ 0：不抗锯齿（覆盖率按 0.5 取阈值）。</summary>
    public Vector4 Flags;

    public const int SizeInBytes = 64;
}

/// <summary>
/// <see cref="GpuPipelineKind.PerspectiveQuad"/> 管线的实例数据（128 字节 = 8 个 16 字节四元组，design/33 D63）。
/// 与 <see cref="GpuQuadUniforms"/> 共用常量槽、裁剪形状槽与纹理槽（源离屏图层纹理绑定在槽 0）。
/// 四个顶点按三角形带顺序（0 = 左上、1 = 右上、2 = 左下、3 = 右下）给出未经透视除法的齐次设备坐标 <c>(px, py, u, w)</c>（要求 <c>w &gt; 0</c>，
/// 跨越近平面的四边形由调用方在 CPU 端裁剪后拆分为凸四边形/退化四边形提交）。
/// 顶点着色器按 <c>clip = ((px - Target.x·w)·Target.z - w, w - (py - Target.y·w)·Target.w, 0, w)</c> 输出齐次裁剪坐标，
/// 由 GPU 硬件完成 <c>1/w</c> 透视校正插值。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuPerspectiveQuadInstance
{
    /// <summary>顶点 0（左上）：(px, py, uTexel, w)。</summary>
    public Vector4 V0;

    /// <summary>顶点 1（右上）：(px, py, uTexel, w)。</summary>
    public Vector4 V1;

    /// <summary>顶点 2（左下）：(px, py, uTexel, w)。</summary>
    public Vector4 V2;

    /// <summary>顶点 3（右下）：(px, py, uTexel, w)。</summary>
    public Vector4 V3;

    /// <summary>四个顶点对应的纹素 V 坐标：(v0, v1, v2, v3)。</summary>
    public Vector4 VCoord;

    /// <summary>源纹理有效纹素下标钳制范围：(x0, y0, x1, y1)。</summary>
    public Vector4 TexClamp;

    /// <summary>裁剪参数（与 <see cref="GpuQuadInstance.Clip"/> 语义一致）：xy = 蒙版偏移，z ≠ 0 启用蒙版，w ≠ 0 为解析裁剪形状索引。</summary>
    public Vector4 Clip;

    /// <summary>
    /// 绘制参数：x = 不透明度（0..1）；y = 0 表示固定功能 SrcOver，否则为 (int)BlendMode + 1（读目标混合）；
    /// z = 采样与格式标志（bit0: 1=双线性/0=最近邻；bit1: 1=非预乘转预乘）；w = 边缘抗锯齿开关（0/1）。
    /// </summary>
    public Vector4 Params;

    public const int SizeInBytes = 128;
}

/// <summary>
/// <see cref="GpuPipelineKind.TriangleMesh"/> 管线的实例数据（144 字节 = 9 个 16 字节四元组，#324）。
/// 与 <see cref="GpuQuadUniforms"/> 共用常量槽、裁剪形状槽与纹理槽（可选位图纹理绑定在 <see cref="GpuQuadUniforms.GradientTextureSlot"/> 槽 1）。
/// 每次以 <see cref="VertexCount"/> = 3 发起 <c>DrawInstanced(3, triangleCount, first)</c>，3 顶点的 <c>TRIANGLE_STRIP</c> 即单个独立三角形，
/// 无需改动现有 RHI 命令接口或 WebGL 协议。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuTriangleInstance
{
    /// <summary>顶点 0：(px, py, uTexel, vTexel)。</summary>
    public Vector4 V0;

    /// <summary>顶点 1：(px, py, uTexel, vTexel)。</summary>
    public Vector4 V1;

    /// <summary>顶点 2：(px, py, uTexel, vTexel)。</summary>
    public Vector4 V2;

    /// <summary>顶点 0 预乘颜色（已乘全局 Tint）：(r, g, b, a)。</summary>
    public Vector4 C0;

    /// <summary>顶点 1 预乘颜色（已乘全局 Tint）：(r, g, b, a)。</summary>
    public Vector4 C1;

    /// <summary>顶点 2 预乘颜色（已乘全局 Tint）：(r, g, b, a)。</summary>
    public Vector4 C2;

    /// <summary>纹理有效纹素下标钳制范围：(x0, y0, x1, y1)。无纹理时为 0。</summary>
    public Vector4 TexClamp;

    /// <summary>裁剪参数（与 <see cref="GpuQuadInstance.Clip"/> 语义一致）：xy = 蒙版偏移，z ≠ 0 启用蒙版，w ≠ 0 为解析裁剪形状索引。</summary>
    public Vector4 Clip;

    /// <summary>
    /// 绘制参数：x = 不透明度（0..1）；y = 0 表示固定功能 SrcOver，否则为 (int)BlendMode + 1（读目标混合）；
    /// z = 标志位（bit0: 1=启用纹理采样；bit1: 1=双线性/0=最近邻）；w = 保留（0）。
    /// </summary>
    public Vector4 Params;

    public const int SizeInBytes = 144;
    public const int VertexCount = 3;
}
