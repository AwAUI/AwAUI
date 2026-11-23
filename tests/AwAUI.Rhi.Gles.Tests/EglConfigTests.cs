using System;
using AwAUI.Rhi.Gles.Interop;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>EGL 属性列表的构造（配置、上下文、pbuffer 表面）。</summary>
public class EglConfigTests
{
    static int ValueOf(int[] attributes, int name)
    {
        for (int i = 0; i + 1 < attributes.Length; i += 2)
            if (attributes[i] == name) return attributes[i + 1];
        return int.MinValue;
    }

    [Fact]
    public void Window_config_without_visual_requests_rgba8_es3()
    {
        var attributes = EglConfigAttributes.BuildWindow(IntPtr.Zero, alpha: true);

        Assert.Equal(EglConstants.EGL_WINDOW_BIT, ValueOf(attributes, EglConstants.EGL_SURFACE_TYPE));
        Assert.Equal(EglConstants.EGL_OPENGL_ES3_BIT, ValueOf(attributes, EglConstants.EGL_RENDERABLE_TYPE));
        Assert.Equal(8, ValueOf(attributes, EglConstants.EGL_RED_SIZE));
        Assert.Equal(8, ValueOf(attributes, EglConstants.EGL_GREEN_SIZE));
        Assert.Equal(8, ValueOf(attributes, EglConstants.EGL_BLUE_SIZE));
        Assert.Equal(8, ValueOf(attributes, EglConstants.EGL_ALPHA_SIZE));
        Assert.Equal(0, ValueOf(attributes, EglConstants.EGL_DEPTH_SIZE));
        Assert.Equal(0, ValueOf(attributes, EglConstants.EGL_STENCIL_SIZE));
        Assert.Equal(EglConstants.EGL_NONE, attributes[attributes.Length - 1]);
        Assert.Equal(0, (attributes.Length - 1) % 2);
        Assert.DoesNotContain(EglConstants.EGL_NATIVE_VISUAL_ID, attributes);
    }

    [Fact]
    public void Opaque_window_config_requests_no_alpha()
    {
        var attributes = EglConfigAttributes.BuildWindow(IntPtr.Zero, alpha: false);
        Assert.Equal(0, ValueOf(attributes, EglConstants.EGL_ALPHA_SIZE));
    }

    [Fact]
    public void Visual_id_replaces_the_color_size_constraints()
    {
        IntPtr visualId = (IntPtr)0x21;
        var attributes = EglConfigAttributes.BuildWindow(visualId, alpha: true);

        Assert.Equal(0x21, ValueOf(attributes, EglConstants.EGL_NATIVE_VISUAL_ID));
        // 匹配了 X 视觉之后不再约束 RGBA 位宽（否则唯一匹配的配置可能被排除）
        Assert.Equal(int.MinValue, ValueOf(attributes, EglConstants.EGL_RED_SIZE));
        Assert.Equal(int.MinValue, ValueOf(attributes, EglConstants.EGL_ALPHA_SIZE));
        Assert.Equal(EglConstants.EGL_NONE, attributes[attributes.Length - 1]);
    }

    [Fact]
    public void Pbuffer_config_uses_the_pbuffer_bit_and_has_no_visual_id()
    {
        var attributes = EglConfigAttributes.BuildPbuffer(alpha: true);
        Assert.Equal(EglConstants.EGL_PBUFFER_BIT, ValueOf(attributes, EglConstants.EGL_SURFACE_TYPE));
        Assert.Equal(EglConstants.EGL_OPENGL_ES3_BIT, ValueOf(attributes, EglConstants.EGL_RENDERABLE_TYPE));
        Assert.Equal(int.MinValue, ValueOf(attributes, EglConstants.EGL_NATIVE_VISUAL_ID));
        Assert.Equal(EglConstants.EGL_NONE, attributes[attributes.Length - 1]);
    }

    [Fact]
    public void Context_attributes_request_es3()
    {
        var attributes = EglConfigAttributes.BuildContext();
        Assert.Equal(3, attributes.Length);
        Assert.Equal(EglConstants.EGL_CONTEXT_CLIENT_VERSION, attributes[0]);
        Assert.Equal(3, attributes[1]);
        Assert.Equal(EglConstants.EGL_NONE, attributes[2]);
    }

    [Fact]
    public void Pbuffer_surface_attributes_carry_size()
    {
        var attributes = EglConfigAttributes.BuildPbufferSurface(2, 3);
        Assert.Equal(5, attributes.Length);
        Assert.Equal(EglConstants.EGL_WIDTH, attributes[0]);
        Assert.Equal(2, attributes[1]);
        Assert.Equal(EglConstants.EGL_HEIGHT, attributes[2]);
        Assert.Equal(3, attributes[3]);
        Assert.Equal(EglConstants.EGL_NONE, attributes[4]);
    }

    [Fact]
    public void Visual_id_conversion_truncates_to_eglint()
    {
        Assert.Equal(0x21, EglConfigAttributes.ToEglInt((IntPtr)0x21));
        Assert.Equal(0, EglConfigAttributes.ToEglInt(IntPtr.Zero));
    }
}
