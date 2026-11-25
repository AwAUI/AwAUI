using System;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Gles;

/// <summary>
/// 窗口表面的 EGL config 与设备上下文不匹配（例如透明窗口的 ARGB 视觉需要另一个 config，
/// 而 EGL 的一个设备只能绑定一种视觉）。只影响这个窗口：调用方应只让该窗口回退软件，
/// 不要停用整个 GPU 后端，也不要上报成初始化失败。
/// <para>
/// 与 EGL / OpenGL ES 初始化失败（<see cref="GpuException"/>、<see cref="PlatformNotSupportedException"/> 等）区分；
/// 派生自 <see cref="NotSupportedException"/> 以保持既有的“该表面无法使用 GPU”捕获语义。
/// </para>
/// </summary>
internal sealed class GlesVisualMismatchException : NotSupportedException
{
    public GlesVisualMismatchException(string message) : base(message) { }

    public GlesVisualMismatchException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>为窗口创建 GPU 渲染目标时失败的类别。</summary>
internal enum GlesTargetFailureKind
{
    /// <summary>EGL / OpenGL ES 初始化失败：整个后端回退软件（<see cref="GlesRenderBackend.InitializationFailedCode"/>）。</summary>
    Initialization,

    /// <summary>该窗口的视觉与设备 config 不匹配：只回退这个窗口（<see cref="GlesRenderBackend.VisualMismatchCode"/>）。</summary>
    VisualMismatch,
}

/// <summary>把创建窗口目标时的异常分类成窗口级 / 后端级失败（纯逻辑，可单元测试）。</summary>
internal static class GlesTargetFailure
{
    /// <summary>只有 <see cref="GlesVisualMismatchException"/> 是窗口级配置不匹配；其余都按初始化失败处理。</summary>
    public static GlesTargetFailureKind Classify(Exception e) =>
        e is GlesVisualMismatchException ? GlesTargetFailureKind.VisualMismatch : GlesTargetFailureKind.Initialization;

    /// <summary>是否属于“整个 GPU 后端无法使用”的初始化失败。</summary>
    public static bool IsInitializationFailure(Exception e) =>
        e is not GlesVisualMismatchException
        && (e is GpuException || e is NotSupportedException
            || e is DllNotFoundException || e is EntryPointNotFoundException || e is BadImageFormatException);
}
