using AwAUI.Graphics;

namespace AwAUI.Scene;

/// <summary>
/// 支持直接提交 <see cref="SceneFrame"/>（保留层 / 合成器路径）的渲染目标特性（design/18）。
/// 由后端的 <see cref="RenderTarget.GetFeature{T}"/> 返回；不支持的后端返回 null，宿主回退到 <see cref="RenderTarget.Render"/>。
/// </summary>
public abstract class SceneRenderTarget
{
    /// <summary>合成并呈现一帧场景。</summary>
    public abstract void RenderScene(SceneFrame frame, in RenderOptions options);
}
