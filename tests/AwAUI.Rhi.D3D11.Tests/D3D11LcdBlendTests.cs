using AwAUI.Graphics;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.D3D11.Interop;

namespace AwAUI.Rhi.D3D11.Tests;

/// <summary>D3D11 LCD 双源混合状态、着色器源指纹与设备能力验证（跨平台无驱动可运行）。</summary>
public sealed class D3D11LcdBlendTests
{
    [Fact]
    public void Lcd_dual_source_blend_desc_uses_inv_src1_color_and_alpha()
    {
        var desc = D3D11Mappings.CreateBlendDesc(GpuBlendState.LcdDualSource);
        Assert.Equal(1, desc.RenderTarget0.BlendEnable);
        Assert.Equal(D3D11Constants.BlendOne, desc.RenderTarget0.SrcBlend);
        Assert.Equal(D3D11Constants.BlendInvSrc1Color, desc.RenderTarget0.DestBlend);
        Assert.Equal(D3D11Constants.BlendOpAdd, desc.RenderTarget0.BlendOp);
        Assert.Equal(D3D11Constants.BlendOne, desc.RenderTarget0.SrcBlendAlpha);
        Assert.Equal(D3D11Constants.BlendInvSrc1Alpha, desc.RenderTarget0.DestBlendAlpha);
        Assert.Equal(D3D11Constants.BlendOpAdd, desc.RenderTarget0.BlendOpAlpha);
        Assert.Equal(D3D11Constants.ColorWriteEnableAll, desc.RenderTarget0.RenderTargetWriteMask);
    }

    [Fact]
    public void Base_hlsl_source_hash_remains_aligned_with_precompiled_dxbc()
    {
        Assert.Equal(D3D11Shaders.BytecodeSourceHash, D3D11Shaders.SourceHash(D3D11Shaders.Source));
        Assert.Contains(D3D11Shaders.LcdFragmentFunction, D3D11Shaders.LcdSource);
        Assert.Contains("SV_Target1", D3D11Shaders.LcdSource);
    }

    [Fact]
    public void Fake_d3d11_device_advertises_dual_source_and_subpixel_text_capability()
    {
        using var harness = new D3D11LifecycleTests.FakeD3D11ComHarness();
        using var device = harness.CreateDevice();
        Assert.True(device.Capabilities.SupportsDualSourceBlend);
        using var backend = new GpuRenderBackend(device, ownsDevice: false);
        Assert.True((backend.Capabilities & BackendCapabilities.SubpixelText) != 0);
    }
}
