using System;
using System.Collections.Generic;
using AwAUI.Rhi.Gles.Interop;

namespace AwAUI.Rhi.Gles;

/// <summary>配置选择用的表面类别。</summary>
internal enum EglSurfaceKind
{
    Window,
    Pbuffer,
}

/// <summary>
/// EGL 属性列表的构造（纯逻辑，可单元测试）。语义见 EGL 1.4 的 <c>eglChooseConfig</c> /
/// <c>eglCreateContext</c> / <c>eglCreatePbufferSurface</c>。
/// <para>
/// 给定 X11 VisualID 时只用 <c>EGL_NATIVE_VISUAL_ID</c> 约束视觉（不再要求 RGBA 位宽）：视觉本身决定了
/// 像素格式，额外要求 8 位 alpha 可能把唯一匹配的配置排除掉，导致 <c>eglCreateWindowSurface</c> 报 BadMatch。
/// </para>
/// </summary>
internal static class EglConfigAttributes
{
    /// <summary>窗口表面的 <c>eglChooseConfig</c> 属性列表（以 EGL_NONE 结束）。</summary>
    public static int[] BuildWindow(IntPtr visualId, bool alpha)
    {
        List<int> list =
        [
            with(capacity: 24),
            EglConstants.EGL_SURFACE_TYPE, EglConstants.EGL_WINDOW_BIT,
            EglConstants.EGL_RENDERABLE_TYPE, EglConstants.EGL_OPENGL_ES3_BIT,
        ];
        if (visualId != IntPtr.Zero)
        {
            list.Add(EglConstants.EGL_NATIVE_VISUAL_ID);
            list.Add(ToEglInt(visualId));
        }
        else
        {
            AddColorSizes(list, alpha);
        }
        list.Add(EglConstants.EGL_NONE);
        return list.ToArray();
    }

    /// <summary>离屏（pbuffer）表面的 <c>eglChooseConfig</c> 属性列表。</summary>
    public static int[] BuildPbuffer(bool alpha)
    {
        List<int> list =
        [
            with(capacity: 24),
            EglConstants.EGL_SURFACE_TYPE, EglConstants.EGL_PBUFFER_BIT,
            EglConstants.EGL_RENDERABLE_TYPE, EglConstants.EGL_OPENGL_ES3_BIT,
        ];
        AddColorSizes(list, alpha);
        list.Add(EglConstants.EGL_NONE);
        return list.ToArray();
    }

    /// <summary>上下文属性列表：请求 OpenGL ES 3.0。</summary>
    public static int[] BuildContext() => new[]
    {
        EglConstants.EGL_CONTEXT_CLIENT_VERSION, 3,
        EglConstants.EGL_NONE,
    };

    /// <summary>1×1（或指定大小）pbuffer 表面的属性列表。</summary>
    public static int[] BuildPbufferSurface(int width, int height) => new[]
    {
        EglConstants.EGL_WIDTH, width,
        EglConstants.EGL_HEIGHT, height,
        EglConstants.EGL_NONE,
    };

    static void AddColorSizes(List<int> list, bool alpha)
    {
        list.Add(EglConstants.EGL_RED_SIZE); list.Add(8);
        list.Add(EglConstants.EGL_GREEN_SIZE); list.Add(8);
        list.Add(EglConstants.EGL_BLUE_SIZE); list.Add(8);
        list.Add(EglConstants.EGL_ALPHA_SIZE); list.Add(alpha ? 8 : 0);
        list.Add(EglConstants.EGL_DEPTH_SIZE); list.Add(0);
        list.Add(EglConstants.EGL_STENCIL_SIZE); list.Add(0);
        list.Add(EglConstants.EGL_SAMPLE_BUFFERS); list.Add(0);
        list.Add(EglConstants.EGL_SAMPLES); list.Add(0);
    }

    /// <summary>
    /// X VisualID 是 Xlib 的 <c>unsigned long</c>（64 位平台上 64 位），而 EGLint 是 32 位有符号；
    /// VisualID 的实际取值总是 32 位，这里按位截断。
    /// </summary>
    public static int ToEglInt(IntPtr visualId) => unchecked((int)visualId.ToInt64());
}
