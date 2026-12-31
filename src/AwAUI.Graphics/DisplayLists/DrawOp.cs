namespace AwAUI.Graphics;

/// <summary>
/// DisplayList 操作码（design/13）。数值是二进制格式的一部分，发布后不可改变；
/// 尚未实现的操作码保留编号。
/// </summary>
public enum DrawOp : byte
{
    None = 0,

    // 状态
    Save = 1,
    Restore = 2,
    Translate = 3,
    Transform = 4,
    ClipRect = 5,
    ClipRoundRect = 6,
    ClipPath = 7,

    // UI 高频图元
    FillRect = 16,
    FillRoundRect = 17,
    StrokeRect = 18,
    StrokeRoundRect = 19,
    DrawBorder = 20,            // 保留：CSS 边框（M1）
    DrawBoxShadow = 21,
    DrawLine = 22,
    FillEllipse = 23,        // 包括圆；仅记录矩形和画刷
    FillRects = 24,          // FillBatchCmd + Rect[]
    FillCircles = 25,        // FillBatchCmd + Point[]
    DrawPolyline = 26,       // DrawPolylineCmd + Point[]
    FillCircleInstances = 27, // PaintData + CircleInstance[]
    FillRoundRects = 28,      // FillBatchCmd + Rect[]
    DrawLines = 29,           // DrawPolylineCmd + LineSegment[]
    FillCircleUnion = 30,     // FillBatchCmd + Point[]，一次非零填充

    // 通用
    DrawCurve = 31,          // DrawCurveCmd + Point[]，可选面积和描边
    FillPath = 32,
    StrokePath = 33,
    DrawImage = 34,             // DrawImageCmd，Bitmap 在资源表中
    DrawImageNine = 35,         // 保留
    DrawGlyphRun = 36,          // DrawGlyphRunCmd，GlyphRun 在资源表中
    DrawTextDecoration = 37,    // 保留
    DrawBackdrop = 38,          // DrawBackdropCmd，Filter 在资源表中（FormatVersion 2）
    DrawGpuSurface = 39,        // DrawGpuSurfaceCmd，GpuSurface 在资源表中（design/33 D64）
    DrawVertices = 40,          // DrawVerticesCmd，VertexMesh 与可选 Bitmap 在资源表中（#324）

    // 分组
    PushLayer = 48,
    PopLayer = 49,
    DrawDisplayList = 50,
    DrawCustom = 51,            // 保留
    PushPerspectiveLayer = 52,  // PushPerspectiveLayerCmd，带 4×4 透视投影矩阵的隔离层（design/33 D63）
    PushVisualSlot = 53,        // PushVisualSlotCmd，间接合成槽（变换 + 透明度 + 局部裁剪，design/39 D82）
    PopVisualSlot = 54,         // 与 PushVisualSlot 配对弹出（design/39 D82）
    DrawGlyphRunInline = 55,    // DrawGlyphRunInlineCmd + 内联水平 X 偏移与字形 ID，零堆分配高频文本直出快路径
    DrawLiveTextSlot = 56,      // DrawLiveTextSlotCmd，间接动态文本字形槽（允许高频文本变更零重录复用 DisplayList）

    // 元数据
    Annotation = 64,
}

/// <summary>命令头中的标志位。</summary>
[System.Flags]
public enum DrawFlags : byte
{
    None = 0,
    AntiAlias = 1,
    /// <summary>FillPath / StrokePath：按 <see cref="EdgeCompensation.DarkOnLight"/> 调整部分覆盖度。</summary>
    DarkOnLightEdges = 2,
    /// <summary>FillPath / StrokePath：按 <see cref="EdgeCompensation.LightOnDark"/> 调整部分覆盖度。</summary>
    LightOnDarkEdges = 4,
}
