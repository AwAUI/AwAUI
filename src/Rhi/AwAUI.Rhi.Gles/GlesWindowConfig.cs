using System;
using AwAUI.Rhi.Gles.Interop;

namespace AwAUI.Rhi.Gles;

/// <summary>
/// 判断一个 EGL config 能否用于给定窗口的视觉（纯逻辑，可单元测试）。
/// <para>
/// 上下文与窗口表面必须使用同一个 EGL config。透明窗口（ARGB 32 位 visual）与普通窗口在设有合成器的
/// X11 桌面上会匹配到不同的 config：这是“该窗口的配置不匹配”，只应让这个窗口回退软件，
/// 与 EGL 初始化失败（整个后端回退）区分开（见 <see cref="GlesVisualMismatchException"/>）。
/// </para>
/// </summary>
internal static class GlesWindowConfig
{
    /// <summary>
    /// config 是否可用于这个窗口：必须支持 <c>EGL_WINDOW_BIT</c>；视觉已知时
    /// <c>EGL_NATIVE_VISUAL_ID</c> 还必须与窗口的 <c>VisualID</c> 一致。
    /// </summary>
    /// <param name="getConfigAttrib">
    /// 读取 EGL config 属性的注入点：参数是属性名，返回属性值；查询失败时返回 null。
    /// </param>
    /// <param name="visualId">窗口的 X11 <c>VisualID</c>；0 表示未知，此时不约束视觉。</param>
    public static bool IsCompatible(Func<int, int?> getConfigAttrib, IntPtr visualId)
    {
        if (getConfigAttrib is null) throw new ArgumentNullException(nameof(getConfigAttrib));

        int? surfaceType = getConfigAttrib(EglConstants.EGL_SURFACE_TYPE);
        if (surfaceType is null) return false;
        if ((surfaceType.Value & EglConstants.EGL_WINDOW_BIT) == 0) return false;

        if (visualId == IntPtr.Zero) return true;

        int? nativeVisual = getConfigAttrib(EglConstants.EGL_NATIVE_VISUAL_ID);
        if (nativeVisual is null) return false;
        return nativeVisual.Value == EglConfigAttributes.ToEglInt(visualId);
    }
}
