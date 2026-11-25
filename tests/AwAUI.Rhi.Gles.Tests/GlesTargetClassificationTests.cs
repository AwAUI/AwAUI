using System;
using System.Collections.Generic;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Gles.Interop;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>
/// 窗口视觉 / EGL config 不匹配与初始化失败的分类（纯逻辑，不需要真实合成器或 EGL 设备）。
/// 两者必须以不同方式处理：配置不匹配只回退该窗口，初始化失败才降级整个后端。
/// </summary>
public class GlesTargetClassificationTests
{
    /// <summary>用字典模拟 EGL config 的属性查询；缺失的属性返回 null（相当于 eg…GetConfigAttrib 失败）。</summary>
    static Func<int, int?> Attribs(params int[] pairs)
    {
        var values = new Dictionary<int, int>();
        for (int i = 0; i + 1 < pairs.Length; i += 2) values[pairs[i]] = pairs[i + 1];
        return name => values.TryGetValue(name, out int value) ? value : null;
    }

    [Fact]
    public void Window_bit_is_required()
    {
        var attribs = Attribs(EglConstants.EGL_SURFACE_TYPE, EglConstants.EGL_PBUFFER_BIT,
            EglConstants.EGL_NATIVE_VISUAL_ID, 0x21);
        Assert.False(GlesWindowConfig.IsCompatible(attribs, IntPtr.Zero));
        Assert.False(GlesWindowConfig.IsCompatible(attribs, (IntPtr)0x21));
    }

    [Fact]
    public void Matching_visual_is_accepted()
    {
        var attribs = Attribs(EglConstants.EGL_SURFACE_TYPE, EglConstants.EGL_WINDOW_BIT,
            EglConstants.EGL_NATIVE_VISUAL_ID, 0x21);
        Assert.True(GlesWindowConfig.IsCompatible(attribs, (IntPtr)0x21));
    }

    [Fact]
    public void Unknown_window_visual_only_needs_the_window_bit()
    {
        var attribs = Attribs(EglConstants.EGL_SURFACE_TYPE, EglConstants.EGL_WINDOW_BIT,
            EglConstants.EGL_NATIVE_VISUAL_ID, 0x21);
        Assert.True(GlesWindowConfig.IsCompatible(attribs, IntPtr.Zero));
    }

    [Fact]
    public void A_different_visual_is_rejected()
    {
        var attribs = Attribs(EglConstants.EGL_SURFACE_TYPE, EglConstants.EGL_WINDOW_BIT,
            EglConstants.EGL_NATIVE_VISUAL_ID, 0x21);
        Assert.False(GlesWindowConfig.IsCompatible(attribs, (IntPtr)0x22));
    }

    [Fact]
    public void Missing_attributes_are_rejected()
    {
        Assert.False(GlesWindowConfig.IsCompatible(Attribs(), IntPtr.Zero));
        Assert.False(GlesWindowConfig.IsCompatible(
            Attribs(EglConstants.EGL_SURFACE_TYPE, EglConstants.EGL_WINDOW_BIT), (IntPtr)0x21));
    }

    [Fact]
    public void Null_attribute_reader_throws()
    {
        Assert.Throws<ArgumentNullException>(() => GlesWindowConfig.IsCompatible(null!, IntPtr.Zero));
    }

    [Fact]
    public void Visual_mismatch_is_classified_as_window_level()
    {
        var failure = new GlesVisualMismatchException("another visual");
        Assert.Equal(GlesTargetFailureKind.VisualMismatch, GlesTargetFailure.Classify(failure));
        Assert.False(GlesTargetFailure.IsInitializationFailure(failure));
    }

    [Fact]
    public void Initialization_failures_are_classified_as_backend_level()
    {
        var failures = new Exception[]
        {
            new GpuException("eglInitialize failed"),
            new PlatformNotSupportedException("EGL is not available"),
            new DllNotFoundException("libEGL"),
            new EntryPointNotFoundException("eglChooseConfig"),
            new BadImageFormatException("bad libEGL"),
        };
        foreach (Exception failure in failures)
        {
            Assert.Equal(GlesTargetFailureKind.Initialization, GlesTargetFailure.Classify(failure));
            Assert.True(GlesTargetFailure.IsInitializationFailure(failure), failure.GetType().Name);
        }
    }

    [Fact]
    public void Unrelated_exceptions_are_not_initialization_failures()
    {
        Assert.False(GlesTargetFailure.IsInitializationFailure(new InvalidOperationException("programming error")));
    }
}
