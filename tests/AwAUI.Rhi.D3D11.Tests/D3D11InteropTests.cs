using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.D3D11.Interop;

namespace AwAUI.Rhi.D3D11.Tests;

/// <summary>
/// 手写 COM vtable 槽位与结构布局的单元测试。槽位值对照 Windows SDK 头文件
/// （d3d11.h / dxgi.h / dxgi1_2.h / d3dcommon.h）的接口声明顺序；
/// 结构大小对照头文件的 x64（8 字节指针）布局。
/// </summary>
public class D3D11InteropTests
{
    [Fact]
    public void Released_back_buffer_is_rejected_before_native_binding()
    {
        var texture = new D3D11Texture(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 480, 300,
            GpuTextureFormat.Bgra8Unorm, D3D11Constants.DxgiFormatB8G8R8A8Unorm,
            GpuTextureUsage.RenderTarget, backBufferGeneration: 17);
        texture.Dispose();
        Assert.Equal(IntPtr.Zero, texture.Handle);
        Assert.Equal(IntPtr.Zero, texture.Srv);
        Assert.Equal(IntPtr.Zero, texture.Rtv);
        Assert.Equal(IntPtr.Zero, texture.KeyedMutex);
        var rtvError = Assert.Throws<ObjectDisposedException>(() => texture.GetLiveRenderTargetView());
        Assert.Contains("generation 17", rtvError.Message);
        Assert.Contains("480x300", rtvError.Message);
        var srvError = Assert.Throws<ObjectDisposedException>(() => texture.GetLiveShaderResourceView());
        Assert.Contains("generation 17", srvError.Message);
        var handleError = Assert.Throws<ObjectDisposedException>(() => texture.GetLiveHandle());
        Assert.Contains("generation 17", handleError.Message);
    }

    [Fact]
    public void Vtable_slots_match_documented_interface_order()
    {
        // IUnknown
        Assert.Equal(0, D3D11Vtables.IUnknown.QueryInterface);
        Assert.Equal(1, D3D11Vtables.IUnknown.AddRef);
        Assert.Equal(2, D3D11Vtables.IUnknown.Release);

        // ID3D11Device（ID3D11Device 直接继承 IUnknown）
        Assert.Equal(3, D3D11Vtables.Device.CreateBuffer);
        Assert.Equal(4, D3D11Vtables.Device.CreateTexture1D);
        Assert.Equal(5, D3D11Vtables.Device.CreateTexture2D);
        Assert.Equal(6, D3D11Vtables.Device.CreateTexture3D);
        Assert.Equal(7, D3D11Vtables.Device.CreateShaderResourceView);
        Assert.Equal(9, D3D11Vtables.Device.CreateRenderTargetView);
        Assert.Equal(11, D3D11Vtables.Device.CreateInputLayout);
        Assert.Equal(12, D3D11Vtables.Device.CreateVertexShader);
        Assert.Equal(15, D3D11Vtables.Device.CreatePixelShader);
        Assert.Equal(20, D3D11Vtables.Device.CreateBlendState);
        Assert.Equal(22, D3D11Vtables.Device.CreateRasterizerState);
        Assert.Equal(23, D3D11Vtables.Device.CreateSamplerState);
        Assert.Equal(24, D3D11Vtables.Device.CreateQuery);
        Assert.Equal(27, D3D11Vtables.Device.CreateDeferredContext);
        Assert.Equal(39, D3D11Vtables.Device.GetDeviceRemovedReason);
        Assert.Equal(40, D3D11Vtables.Device.GetImmediateContext);
        Assert.Equal(41, D3D11Vtables.Device.SetExceptionMode);
        Assert.Equal(42, D3D11Vtables.Device.GetExceptionMode);

        // ID3D11Device1（继承 ID3D11Device，d3d11_1.h）
        Assert.Equal(43, D3D11Vtables.Device1.GetImmediateContext1);
        Assert.Equal(48, D3D11Vtables.Device1.OpenSharedResource1);
        Assert.Equal(49, D3D11Vtables.Device1.OpenSharedResourceByName);

        // ID3D10Multithread（继承 IUnknown，d3d10.h）
        Assert.Equal(3, D3D11Vtables.Multithread.Enter);
        Assert.Equal(4, D3D11Vtables.Multithread.Leave);
        Assert.Equal(5, D3D11Vtables.Multithread.SetMultithreadProtected);
        Assert.Equal(6, D3D11Vtables.Multithread.GetMultithreadProtected);

        // IDXGIKeyedMutex（继承 IDXGIDeviceSubObject，dxgi.h）
        Assert.Equal(7, D3D11Vtables.DxgiKeyedMutex.GetDevice);
        Assert.Equal(8, D3D11Vtables.DxgiKeyedMutex.AcquireSync);
        Assert.Equal(9, D3D11Vtables.DxgiKeyedMutex.ReleaseSync);

        // ID3D11DeviceContext（ID3D11DeviceChild 带 3..6）
        Assert.Equal(3, D3D11Vtables.Context.GetDevice);
        Assert.Equal(7, D3D11Vtables.Context.VSSetConstantBuffers);
        Assert.Equal(8, D3D11Vtables.Context.PSSetShaderResources);
        Assert.Equal(9, D3D11Vtables.Context.PSSetShader);
        Assert.Equal(10, D3D11Vtables.Context.PSSetSamplers);
        Assert.Equal(11, D3D11Vtables.Context.VSSetShader);
        Assert.Equal(14, D3D11Vtables.Context.Map);
        Assert.Equal(15, D3D11Vtables.Context.Unmap);
        Assert.Equal(16, D3D11Vtables.Context.PSSetConstantBuffers);
        Assert.Equal(21, D3D11Vtables.Context.DrawInstanced);
        Assert.Equal(24, D3D11Vtables.Context.IASetPrimitiveTopology);
        Assert.Equal(27, D3D11Vtables.Context.Begin);
        Assert.Equal(28, D3D11Vtables.Context.End);
        Assert.Equal(29, D3D11Vtables.Context.GetData);
        Assert.Equal(33, D3D11Vtables.Context.OMSetRenderTargets);
        Assert.Equal(35, D3D11Vtables.Context.OMSetBlendState);
        Assert.Equal(43, D3D11Vtables.Context.RSSetState);
        Assert.Equal(44, D3D11Vtables.Context.RSSetViewports);
        Assert.Equal(45, D3D11Vtables.Context.RSSetScissorRects);
        Assert.Equal(46, D3D11Vtables.Context.CopySubresourceRegion);
        Assert.Equal(47, D3D11Vtables.Context.CopyResource);
        // UpdateSubresource 在 CopyResource 与 CopyStructureCount 之间（d3d11.h）。
        Assert.Equal(48, D3D11Vtables.Context.UpdateSubresource);
        Assert.Equal(49, D3D11Vtables.Context.CopyStructureCount);
        Assert.Equal(50, D3D11Vtables.Context.ClearRenderTargetView);
        Assert.Equal(58, D3D11Vtables.Context.ExecuteCommandList);
        Assert.Equal(110, D3D11Vtables.Context.ClearState);
        Assert.Equal(111, D3D11Vtables.Context.Flush);

        // IDXGISwapChain（IDXGIDeviceSubObject 的 GetDevice 在 7）
        Assert.Equal(7, D3D11Vtables.SwapChain.GetDevice);
        Assert.Equal(8, D3D11Vtables.SwapChain.Present);
        Assert.Equal(9, D3D11Vtables.SwapChain.GetBuffer);
        Assert.Equal(13, D3D11Vtables.SwapChain.ResizeBuffers);

        // DXGI 对象
        Assert.Equal(6, D3D11Vtables.DxgiObject.GetParent);
        Assert.Equal(7, D3D11Vtables.DxgiDevice.GetAdapter);
        Assert.Equal(8, D3D11Vtables.DxgiAdapter.GetDesc);
        Assert.Equal(14, D3D11Vtables.Factory2.IsWindowedStereoEnabled);
        Assert.Equal(15, D3D11Vtables.Factory2.CreateSwapChainForHwnd);

        // ID3DBlob
        Assert.Equal(3, D3D11Vtables.Blob.GetBufferPointer);
        Assert.Equal(4, D3D11Vtables.Blob.GetBufferSize);

        // DirectComposition（dcomp.h，design/58 D92）
        Assert.Equal(24, D3D11Vtables.Factory2.CreateSwapChainForComposition);
        Assert.Equal(3, D3D11Vtables.DCompDevice.Commit);
        Assert.Equal(6, D3D11Vtables.DCompDevice.CreateTargetForHwnd);
        Assert.Equal(7, D3D11Vtables.DCompDevice.CreateVisual);
        Assert.Equal(3, D3D11Vtables.DCompTarget.SetRoot);
        Assert.Equal(15, D3D11Vtables.DCompVisual.SetContent);
    }

    [Fact]
    public void DirectComposition_alpha_mode_and_iids_match_windows_sdk()
    {
        Assert.Equal(D3D11Constants.DxgiAlphaModePremultiplied, D3D11Swapchain.ResolveAlphaMode(useComposition: true));
        Assert.Equal(D3D11Constants.DxgiAlphaModeIgnore, D3D11Swapchain.ResolveAlphaMode(useComposition: false));
        Assert.Equal(D3D11Constants.DxgiAlphaModePremultiplied, D3D11Swapchain.ResolveAlphaMode(useComposition: true, premultiplied: true));
        Assert.Equal(D3D11Constants.DxgiAlphaModeIgnore, D3D11Swapchain.ResolveAlphaMode(useComposition: true, premultiplied: false));
        Assert.Equal(D3D11Constants.DxgiAlphaModeIgnore, D3D11Swapchain.ResolveAlphaMode(useComposition: false, premultiplied: true));

        // 不透明窗口承载合成型原生子视图（design/60 D101）：走 DirectComposition 合成交换链但保持 DXGI_ALPHA_MODE_IGNORE
        var opaqueCompDesc = D3D11Swapchain.BuildSwapChainDesc(
            800, 600, 3u,
            D3D11Constants.DxgiSwapEffectFlipDiscard,
            D3D11Swapchain.ResolveScaling(useComposition: true, D3D11Constants.DxgiSwapEffectFlipDiscard),
            useComposition: true,
            premultiplied: false);
        Assert.Equal(D3D11Constants.DxgiScalingStretch, opaqueCompDesc.Scaling);
        Assert.Equal(D3D11Constants.DxgiAlphaModeIgnore, opaqueCompDesc.AlphaMode);

        Assert.Equal(new Guid("c37ea93a-e7aa-450d-b16f-9746cb0407f3"), D3D11Iids.IdCompositionDevice);
        Assert.Equal(new Guid("eacdd04c-117e-4e17-88f4-d1b12b0e3d89"), D3D11Iids.IdCompositionTarget);
        Assert.Equal(new Guid("4d93059d-097b-4651-9a60-f0f25116e2f3"), D3D11Iids.IdCompositionVisual);
    }

    [Fact]
    public void Swapchain_scaling_prefers_none_for_hwnd_flip_and_stretch_for_composition_and_discard()
    {
        // HWND 翻转模型优先 DXGI_SCALING_NONE，防止拖拽缩放时 DWM 拉伸旧帧
        Assert.Equal(D3D11Constants.DxgiScalingNone, D3D11Swapchain.ResolveHwndScaling(D3D11Constants.DxgiSwapEffectFlipDiscard));
        Assert.Equal(D3D11Constants.DxgiScalingNone, D3D11Swapchain.ResolveHwndScaling(D3D11Constants.DxgiSwapEffectFlipSequential));
        Assert.Equal(D3D11Constants.DxgiScalingStretch, D3D11Swapchain.ResolveHwndScaling(D3D11Constants.DxgiSwapEffectFlipDiscard, preferNoScaling: false));
        Assert.Equal(D3D11Constants.DxgiScalingStretch, D3D11Swapchain.ResolveHwndScaling(D3D11Constants.DxgiSwapEffectFlipSequential, preferNoScaling: false));

        // 传统 DISCARD 与 DirectComposition 合成交换链只支持 DXGI_SCALING_STRETCH
        Assert.Equal(D3D11Constants.DxgiScalingStretch, D3D11Swapchain.ResolveHwndScaling(D3D11Constants.DxgiSwapEffectDiscard));
        Assert.Equal(D3D11Constants.DxgiScalingStretch, D3D11Swapchain.ResolveScaling(useComposition: true, D3D11Constants.DxgiSwapEffectFlipDiscard));
        Assert.Equal(D3D11Constants.DxgiScalingStretch, D3D11Swapchain.ResolveScaling(useComposition: true, D3D11Constants.DxgiSwapEffectFlipSequential));

        var compDesc = D3D11Swapchain.BuildSwapChainDesc(
            1280, 720, 3u,
            D3D11Constants.DxgiSwapEffectFlipDiscard,
            D3D11Swapchain.ResolveScaling(useComposition: true, D3D11Constants.DxgiSwapEffectFlipDiscard),
            useComposition: true);
        Assert.Equal(D3D11Constants.DxgiScalingStretch, compDesc.Scaling);
        Assert.Equal(D3D11Constants.DxgiAlphaModePremultiplied, compDesc.AlphaMode);
        Assert.Equal(3u, compDesc.BufferCount);
    }

    [Fact]
    public void Hwnd_swapchain_creation_falls_back_from_scaling_none_to_stretch_before_downgrading_swap_effect()
    {
        var attempts = new System.Collections.Generic.List<(int Effect, int Scaling, uint Buffers, int Alpha)>();
        var fakeHandle = new IntPtr(0x1234);

        int hr = D3D11Swapchain.TryCreateHwndSwapchain(
            960, 540, 3u,
            (in DxgiSwapChainDesc1 desc, out IntPtr created) =>
            {
                attempts.Add((desc.SwapEffect, desc.Scaling, desc.BufferCount, desc.AlphaMode));
                if (desc.SwapEffect == D3D11Constants.DxgiSwapEffectFlipDiscard && desc.Scaling == D3D11Constants.DxgiScalingStretch)
                {
                    created = fakeHandle;
                    return D3D11Constants.S_OK;
                }
                created = IntPtr.Zero;
                return D3D11Constants.DxgiErrorInvalidCall;
            },
            out IntPtr swapChain,
            out int chosenEffect,
            out int chosenScaling);

        Assert.Equal(D3D11Constants.S_OK, hr);
        Assert.Equal(fakeHandle, swapChain);
        Assert.Equal(D3D11Constants.DxgiSwapEffectFlipDiscard, chosenEffect);
        Assert.Equal(D3D11Constants.DxgiScalingStretch, chosenScaling);
        Assert.Equal(2, attempts.Count);
        Assert.Equal((D3D11Constants.DxgiSwapEffectFlipDiscard, D3D11Constants.DxgiScalingNone, 3u, D3D11Constants.DxgiAlphaModeIgnore), attempts[0]);
        Assert.Equal((D3D11Constants.DxgiSwapEffectFlipDiscard, D3D11Constants.DxgiScalingStretch, 3u, D3D11Constants.DxgiAlphaModeIgnore), attempts[1]);
    }

    [Fact]
    public void Hwnd_swapchain_creation_falls_back_through_flip_sequential_to_discard_with_stretch_only()
    {
        var attempts = new System.Collections.Generic.List<(int Effect, int Scaling, uint Buffers)>();
        var fakeHandle = new IntPtr(0x5678);

        int hr = D3D11Swapchain.TryCreateHwndSwapchain(
            800, 600, 3u,
            (in DxgiSwapChainDesc1 desc, out IntPtr created) =>
            {
                attempts.Add((desc.SwapEffect, desc.Scaling, desc.BufferCount));
                if (desc.SwapEffect == D3D11Constants.DxgiSwapEffectDiscard)
                {
                    created = fakeHandle;
                    return D3D11Constants.S_OK;
                }
                created = IntPtr.Zero;
                return D3D11Constants.DxgiErrorInvalidCall;
            },
            out IntPtr swapChain,
            out int chosenEffect,
            out int chosenScaling);

        Assert.Equal(D3D11Constants.S_OK, hr);
        Assert.Equal(fakeHandle, swapChain);
        Assert.Equal(D3D11Constants.DxgiSwapEffectDiscard, chosenEffect);
        Assert.Equal(D3D11Constants.DxgiScalingStretch, chosenScaling);
        Assert.Equal(
            [
                (D3D11Constants.DxgiSwapEffectFlipDiscard, D3D11Constants.DxgiScalingNone, 3u),
                (D3D11Constants.DxgiSwapEffectFlipDiscard, D3D11Constants.DxgiScalingStretch, 3u),
                (D3D11Constants.DxgiSwapEffectFlipSequential, D3D11Constants.DxgiScalingNone, 3u),
                (D3D11Constants.DxgiSwapEffectFlipSequential, D3D11Constants.DxgiScalingStretch, 3u),
                (D3D11Constants.DxgiSwapEffectDiscard, D3D11Constants.DxgiScalingStretch, 1u),
            ],
            attempts);
    }

    [Fact]
    public void Hwnd_swapchain_creation_returns_last_error_when_all_candidates_fail()
    {
        const int customError = unchecked((int)0x887A0022);
        int calls = 0;

        int hr = D3D11Swapchain.TryCreateHwndSwapchain(
            640, 480, 2u,
            (in DxgiSwapChainDesc1 _, out IntPtr created) =>
            {
                calls++;
                created = IntPtr.Zero;
                return calls == D3D11Swapchain.GetHwndSwapchainCandidates().Length ? customError : D3D11Constants.DxgiErrorInvalidCall;
            },
            out IntPtr swapChain,
            out int chosenEffect,
            out int chosenScaling);

        Assert.Equal(customError, hr);
        Assert.Equal(IntPtr.Zero, swapChain);
        Assert.Equal(0, chosenEffect);
        Assert.Equal(D3D11Constants.DxgiScalingStretch, chosenScaling);
        Assert.Equal(D3D11Swapchain.GetHwndSwapchainCandidates().Length, calls);
    }

    [Fact]
    public void Swap_effect_mode_parsing_and_precedence_cover_all_supported_values()
    {
        Assert.Equal("AWAUI_D3D11_SWAP_EFFECT", D3D11Swapchain.SwapEffectEnvironmentVariable);
        Assert.Equal("AWAUI_D3D11_COMPOSITION", D3D11Swapchain.CompositionEnvironmentVariable);

        Assert.Equal(D3D11SwapEffectMode.Auto, D3D11Swapchain.ParseSwapEffectMode(null, null));
        Assert.Equal(D3D11SwapEffectMode.Auto, D3D11Swapchain.ParseSwapEffectMode("", ""));
        Assert.Equal(D3D11SwapEffectMode.Auto, D3D11Swapchain.ParseSwapEffectMode("auto", null));
        Assert.Equal(D3D11SwapEffectMode.Auto, D3D11Swapchain.ParseSwapEffectMode("AUTO", "1"));
        Assert.Equal(D3D11SwapEffectMode.Composition, D3D11Swapchain.ParseSwapEffectMode("composition", null));
        Assert.Equal(D3D11SwapEffectMode.Composition, D3D11Swapchain.ParseSwapEffectMode(" dcomp ", null));
        Assert.Equal(D3D11SwapEffectMode.Composition, D3D11Swapchain.ParseSwapEffectMode(null, "1"));
        Assert.Equal(D3D11SwapEffectMode.Composition, D3D11Swapchain.ParseSwapEffectMode("", "true"));
        Assert.Equal(D3D11SwapEffectMode.FlipDiscard, D3D11Swapchain.ParseSwapEffectMode("flip_discard", null));
        Assert.Equal(D3D11SwapEffectMode.FlipDiscard, D3D11Swapchain.ParseSwapEffectMode("flip-discard", null));
        Assert.Equal(D3D11SwapEffectMode.FlipSequential, D3D11Swapchain.ParseSwapEffectMode("flip_sequential", null));
        Assert.Equal(D3D11SwapEffectMode.FlipSequential, D3D11Swapchain.ParseSwapEffectMode("flip-sequential", null));
        Assert.Equal(D3D11SwapEffectMode.Discard, D3D11Swapchain.ParseSwapEffectMode("discard", null));
        Assert.Equal(D3D11SwapEffectMode.Discard, D3D11Swapchain.ParseSwapEffectMode("bitblt", null));
        Assert.Equal(D3D11SwapEffectMode.Discard, D3D11Swapchain.ParseSwapEffectMode("discard", "1"));
        Assert.Equal(D3D11SwapEffectMode.Auto, D3D11Swapchain.ParseSwapEffectMode("unknown", null));
        Assert.Equal(D3D11SwapEffectMode.Composition, D3D11Swapchain.ParseSwapEffectMode("unknown", "1"));

        // 代码显式偏好优先于环境变量
        Assert.Equal(D3D11SwapEffectMode.Discard,
            D3D11Swapchain.ResolveSwapEffectMode(D3D11SwapEffectMode.Discard, "composition", "1"));
        Assert.Equal(D3D11SwapEffectMode.Composition,
            D3D11Swapchain.ResolveSwapEffectMode(null, null, "1"));
    }

    [Fact]
    public void Forced_composition_mode_keeps_alpha_ignore_for_opaque_windows_and_premultiplied_for_transparent()
    {
        // 不透明窗口在 composition 模式下启用 DirectComposition，但 AlphaMode 必须保持 IGNORE（#374）
        bool opaqueComp = D3D11Swapchain.ResolveShouldUseComposition(
            surfaceRequiresComposition: false,
            D3D11SwapEffectMode.Composition,
            compositionUnavailable: false);
        bool opaquePremul = D3D11Swapchain.ResolvePremultipliedAlpha(
            opaqueComp,
            surfaceRequiresPremultipliedAlpha: false);
        Assert.True(opaqueComp);
        Assert.False(opaquePremul);

        var opaqueDesc = D3D11Swapchain.BuildSwapChainDesc(
            1280, 720, 3u,
            D3D11Constants.DxgiSwapEffectFlipDiscard,
            D3D11Swapchain.ResolveScaling(useComposition: true, D3D11Constants.DxgiSwapEffectFlipDiscard),
            useComposition: opaqueComp,
            premultiplied: opaquePremul);
        Assert.Equal(D3D11Constants.DxgiAlphaModeIgnore, opaqueDesc.AlphaMode);
        Assert.Equal(D3D11Constants.DxgiScalingStretch, opaqueDesc.Scaling);

        // 透明窗口或挂载了自定义背景视觉节点（#351）时走 PREMULTIPLIED
        bool transparentComp = D3D11Swapchain.ResolveShouldUseComposition(
            surfaceRequiresComposition: true,
            D3D11SwapEffectMode.Auto,
            compositionUnavailable: false);
        bool transparentPremul = D3D11Swapchain.ResolvePremultipliedAlpha(
            transparentComp,
            surfaceRequiresPremultipliedAlpha: true);
        Assert.True(transparentComp);
        Assert.True(transparentPremul);
        Assert.Equal(D3D11Constants.DxgiAlphaModePremultiplied,
            D3D11Swapchain.ResolveAlphaMode(transparentComp, transparentPremul));

        // DirectComposition 不可用时关闭合成路径回退 HWND 交换链
        Assert.False(D3D11Swapchain.ResolveShouldUseComposition(
            surfaceRequiresComposition: false,
            D3D11SwapEffectMode.Composition,
            compositionUnavailable: true));
        Assert.False(D3D11Swapchain.ResolveShouldUseComposition(
            surfaceRequiresComposition: false,
            D3D11SwapEffectMode.Auto,
            compositionUnavailable: false));
        Assert.False(D3D11Swapchain.ResolveShouldUseComposition(
            surfaceRequiresComposition: false,
            D3D11SwapEffectMode.Discard,
            compositionUnavailable: false));
    }

    [Fact]
    public void Hwnd_swapchain_candidates_respect_configured_swap_effect_mode()
    {
        var discardAttempts = new System.Collections.Generic.List<(int Effect, int Scaling, uint Buffers)>();
        var fakeHandle = new IntPtr(0x7777);

        int discardHr = D3D11Swapchain.TryCreateHwndSwapchain(
            1024, 768, 3u,
            D3D11SwapEffectMode.Discard,
            (in DxgiSwapChainDesc1 desc, out IntPtr created) =>
            {
                discardAttempts.Add((desc.SwapEffect, desc.Scaling, desc.BufferCount));
                created = fakeHandle;
                return D3D11Constants.S_OK;
            },
            out IntPtr discardSwapChain,
            out int discardEffect,
            out int discardScaling);

        Assert.Equal(D3D11Constants.S_OK, discardHr);
        Assert.Equal(fakeHandle, discardSwapChain);
        Assert.Equal(D3D11Constants.DxgiSwapEffectDiscard, discardEffect);
        Assert.Equal(D3D11Constants.DxgiScalingStretch, discardScaling);
        Assert.Equal([(D3D11Constants.DxgiSwapEffectDiscard, D3D11Constants.DxgiScalingStretch, 1u)], discardAttempts);

        var seqAttempts = new System.Collections.Generic.List<(int Effect, int Scaling, uint Buffers)>();
        int seqHr = D3D11Swapchain.TryCreateHwndSwapchain(
            1024, 768, 3u,
            D3D11SwapEffectMode.FlipSequential,
            (in DxgiSwapChainDesc1 desc, out IntPtr created) =>
            {
                seqAttempts.Add((desc.SwapEffect, desc.Scaling, desc.BufferCount));
                created = IntPtr.Zero;
                return D3D11Constants.DxgiErrorInvalidCall;
            },
            out _,
            out _,
            out _);

        Assert.Equal(D3D11Constants.DxgiErrorInvalidCall, seqHr);
        Assert.Equal(
            [
                (D3D11Constants.DxgiSwapEffectFlipSequential, D3D11Constants.DxgiScalingNone, 3u),
                (D3D11Constants.DxgiSwapEffectFlipSequential, D3D11Constants.DxgiScalingStretch, 3u),
                (D3D11Constants.DxgiSwapEffectDiscard, D3D11Constants.DxgiScalingStretch, 1u),
            ],
            seqAttempts);

        // Auto / FlipDiscard / Composition(fallback) 保持完整五步候选序列
        Assert.Equal(5, D3D11Swapchain.GetHwndSwapchainCandidates(D3D11SwapEffectMode.Auto).Length);
        Assert.Equal(5, D3D11Swapchain.GetHwndSwapchainCandidates(D3D11SwapEffectMode.FlipDiscard).Length);
        Assert.Equal(5, D3D11Swapchain.GetHwndSwapchainCandidates(D3D11SwapEffectMode.Composition).Length);
        Assert.Equal(3, D3D11Swapchain.GetHwndSwapchainCandidates(D3D11SwapEffectMode.FlipSequential).Length);
        Assert.Equal(1, D3D11Swapchain.GetHwndSwapchainCandidates(D3D11SwapEffectMode.Discard).Length);
    }

    [Fact]
    public void Standalone_dcomp_target_creation_retries_topmost_true_only_on_already_composed_conflict()
    {
        Assert.Equal(unchecked((int)0x88980800), D3D11Constants.DCompositionErrorWindowAlreadyComposed);

        // 1. topmost=0 直接成功
        var okCalls = new System.Collections.Generic.List<int>();
        var ok = D3D11Swapchain.TryCreateStandaloneDCompTarget(
            new IntPtr(0x1010),
            (int topmost, out IntPtr target) =>
            {
                okCalls.Add(topmost);
                target = new IntPtr(0x2020);
                return D3D11Constants.S_OK;
            });
        Assert.True(ok.Succeeded);
        Assert.False(ok.IsTopmost);
        Assert.False(ok.RetriedWithTopmost);
        Assert.Null(ok.Diagnostic);
        Assert.Equal([0], okCalls);

        // 2. topmost=0 返回 0x88980800 -> 自动改试 topmost=1 成功
        var conflictCalls = new System.Collections.Generic.List<int>();
        var fallback = D3D11Swapchain.TryCreateStandaloneDCompTarget(
            new IntPtr(0x3030),
            (int topmost, out IntPtr target) =>
            {
                conflictCalls.Add(topmost);
                if (topmost == 0)
                {
                    target = IntPtr.Zero;
                    return D3D11Constants.DCompositionErrorWindowAlreadyComposed;
                }
                target = new IntPtr(0x4040);
                return D3D11Constants.S_OK;
            });
        Assert.True(fallback.Succeeded);
        Assert.Equal(new IntPtr(0x4040), fallback.Target);
        Assert.True(fallback.IsTopmost);
        Assert.True(fallback.RetriedWithTopmost);
        Assert.NotNull(fallback.Diagnostic);
        Assert.Contains("88980800", fallback.Diagnostic!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([0, 1], conflictCalls);

        // 3. 非冲突错误不重试 topmost=1
        const int eInvalidArg = unchecked((int)0x80070057);
        var otherCalls = new System.Collections.Generic.List<int>();
        var other = D3D11Swapchain.TryCreateStandaloneDCompTarget(
            new IntPtr(0x5050),
            (int topmost, out IntPtr target) =>
            {
                otherCalls.Add(topmost);
                target = IntPtr.Zero;
                return eInvalidArg;
            });
        Assert.False(other.Succeeded);
        Assert.False(other.RetriedWithTopmost);
        Assert.Equal(eInvalidArg, other.HResult);
        Assert.NotNull(other.Diagnostic);
        Assert.Contains("80070057", other.Diagnostic!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([0], otherCalls);

        // 4. 两次均失败返回含双错误码的诊断
        const int eFail = unchecked((int)0x80004005);
        var both = D3D11Swapchain.TryCreateStandaloneDCompTarget(
            new IntPtr(0x6060),
            (int topmost, out IntPtr target) =>
            {
                target = IntPtr.Zero;
                return topmost == 0 ? D3D11Constants.DCompositionErrorWindowAlreadyComposed : eFail;
            });
        Assert.False(both.Succeeded);
        Assert.True(both.RetriedWithTopmost);
        Assert.Equal(eFail, both.HResult);
        Assert.NotNull(both.Diagnostic);
        Assert.Contains("88980800", both.Diagnostic!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("80004005", both.Diagnostic!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Vtable_slots_are_strictly_increasing()
    {
        Assert.True(D3D11Vtables.Device.CreateBuffer < D3D11Vtables.Device.GetImmediateContext);
        Assert.True(D3D11Vtables.Context.GetDevice < D3D11Vtables.Context.ExecuteCommandList);
        Assert.True(D3D11Vtables.Context.ExecuteCommandList < D3D11Vtables.Context.ClearState);
        Assert.True(D3D11Vtables.Context.ClearState < D3D11Vtables.Context.Flush);
        Assert.True(D3D11Vtables.SwapChain.GetDevice < D3D11Vtables.SwapChain.GetLastPresentCount);
        Assert.True(D3D11Vtables.DxgiObject.GetParent < D3D11Vtables.DxgiDevice.GetAdapter);
        Assert.True(D3D11Vtables.DxgiAdapter.GetDesc < D3D11Vtables.Factory2.CreateSwapChainForHwnd);
    }

    [Fact]
    public void Struct_sizes_match_x64_header_layout()
    {
        // 指针/句柄 8 字节的结构（macOS arm64 与 x64 相同；本机测试直接验证布局）。
        Assert.Equal(24, SizeOf<D3D11BufferDesc>());                 // 6 × UINT
        Assert.Equal(44, SizeOf<D3D11Texture2DDesc>());              // 4 × UINT + format + sample(8) + 4 × UINT
        Assert.Equal(16, SizeOf<D3D11SubresourceData>());            // void* + 2 × UINT
        Assert.Equal(24, SizeOf<D3D11ShaderResourceViewDesc>());     // format + dimension + 16 字节联合体
        Assert.Equal(32, SizeOf<D3D11RenderTargetBlendDesc>());      // 7 × 4 + mask + 3 字节填充
        Assert.Equal(264, SizeOf<D3D11BlendDesc>());                 // 2 × BOOL + 8 × 32
        Assert.Equal(40, SizeOf<D3D11RasterizerDesc>());             // 10 × 4
        Assert.Equal(52, SizeOf<D3D11SamplerDesc>());                // 7 × 4 + BorderColor[4] + 2 × 4
        Assert.Equal(24, SizeOf<D3D11Viewport>());                   // 6 × FLOAT
        Assert.Equal(16, SizeOf<D3D11Rect>());                       // 4 × LONG
        Assert.Equal(24, SizeOf<D3D11Box>());                        // 6 × UINT
        Assert.Equal(16, SizeOf<D3D11MappedSubresource>());          // void* + 2 × UINT
        Assert.Equal(8, SizeOf<D3D11QueryDesc>());                   // query + misc
        Assert.Equal(16, SizeOf<D3D11QueryTimestampDisjoint>());     // UINT64 + BOOL(+padding)
        Assert.Equal(8, SizeOf<DxgiSampleDesc>());                   // 2 × UINT
        Assert.Equal(48, SizeOf<DxgiSwapChainDesc1>());              // 3 × UINT + BOOL + sample + 5 × 4
        Assert.Equal(304, SizeOf<DxgiAdapterDesc>());                // WCHAR[128] + 4 × UINT + 3 × SIZE_T + LUID
    }

    [Fact]
    public void Constants_match_windows_sdk_values()
    {
        Assert.Equal(7u, D3D11Constants.SDKVersion);
        Assert.Equal(0x20u, D3D11Constants.CreateDeviceBgraSupport);
        Assert.Equal(1, D3D11Constants.DriverTypeHardware);
        Assert.Equal(5, D3D11Constants.DriverTypeWarp);
        Assert.Equal(0xB000, D3D11Constants.FeatureLevel11_0);

        Assert.Equal(2u, D3D11Constants.UsageDynamic);
        Assert.Equal(3u, D3D11Constants.UsageStaging);
        Assert.Equal(0x4u, D3D11Constants.BindConstantBuffer);
        Assert.Equal(0x8u, D3D11Constants.BindShaderResource);
        Assert.Equal(0x20u, D3D11Constants.BindRenderTarget);

        Assert.Equal(2, D3D11Constants.MapWrite);
        Assert.Equal(5, D3D11Constants.MapWriteNoOverwrite);
        Assert.Equal(4, D3D11Constants.MapWriteDiscard);
        Assert.Equal(5, D3D11Constants.PrimitiveTopologyTriangleStrip);

        Assert.Equal(0, D3D11Constants.QueryEvent);
        Assert.Equal(2, D3D11Constants.QueryTimestamp);
        Assert.Equal(3, D3D11Constants.QueryTimestampDisjoint);
        Assert.Equal(1u, D3D11Constants.AsyncGetDataDoNotFlush);

        Assert.Equal(0x15, D3D11Constants.FilterMinMagMipLinear);
        Assert.Equal(3, D3D11Constants.TextureAddressClamp);
        Assert.Equal(8, D3D11Constants.ComparisonAlways);
        Assert.Equal(2, D3D11Constants.BlendOne);
        Assert.Equal(6, D3D11Constants.BlendInvSrcAlpha);
        Assert.Equal(1, D3D11Constants.BlendOpAdd);
        Assert.Equal((byte)0x0F, D3D11Constants.ColorWriteEnableAll);

        Assert.Equal(28, D3D11Constants.DxgiFormatR8G8B8A8Unorm);
        Assert.Equal(10, D3D11Constants.DxgiFormatR16G16B16A16Float);
        Assert.Equal(61, D3D11Constants.DxgiFormatR8Unorm);
        Assert.Equal(87, D3D11Constants.DxgiFormatB8G8R8A8Unorm);
        Assert.Equal(2, D3D11Constants.DxgiFormatR32G32B32A32Float);
        Assert.Equal(0x00000102, D3D11Constants.WaitTimeout);
        Assert.Equal(0x00000080, D3D11Constants.WaitAbandoned);
        Assert.Equal(new Guid("a04bfb29-08ef-43d6-a49c-a9bdbdcbe686"), D3D11Iids.Id3D11Device1);
        Assert.Equal(new Guid("9d8e1289-d7b3-465f-8126-250e349af85d"), D3D11Iids.IdxgiKeyedMutex);
        Assert.Equal(new Guid("9b7e4e00-342c-4106-a19f-4f2704f689f0"), D3D11Iids.Id3D10Multithread);
        Assert.Equal(0x20u, D3D11Constants.DxgiUsageRenderTargetOutput);
        Assert.Equal(0, D3D11Constants.DxgiScalingStretch);
        Assert.Equal(1, D3D11Constants.DxgiScalingNone);
        Assert.Equal(4, D3D11Constants.DxgiSwapEffectFlipDiscard);
        Assert.Equal(3, D3D11Constants.DxgiSwapEffectFlipSequential);
        Assert.Equal(0, D3D11Constants.DxgiSwapEffectDiscard);
        Assert.Equal(3, D3D11Constants.DxgiAlphaModeIgnore);
        Assert.Equal(0x087A0001, D3D11Constants.DxgiStatusOccluded);
        Assert.Equal(unchecked((int)0x887A0005), D3D11Constants.DxgiErrorDeviceRemoved);
        Assert.Equal(unchecked((int)0x887A0007), D3D11Constants.DxgiErrorDeviceReset);
        Assert.Equal(unchecked((int)0x887A0001), D3D11Constants.DxgiErrorInvalidCall);
    }

    [Fact]
    public void State_mapping_covers_every_blend_state()
    {
        foreach (GpuBlendState state in Enum.GetValues(typeof(GpuBlendState)))
        {
            var desc = D3D11Mappings.CreateBlendDesc(state);
            Assert.Equal(0, desc.AlphaToCoverageEnable);
            Assert.Equal(0, desc.IndependentBlendEnable);
            Assert.Equal(D3D11Constants.ColorWriteEnableAll, desc.RenderTarget0.RenderTargetWriteMask);
        }

        var replace = D3D11Mappings.CreateBlendDesc(GpuBlendState.Replace);
        Assert.Equal(0, replace.RenderTarget0.BlendEnable);

        var over = D3D11Mappings.CreateBlendDesc(GpuBlendState.PremultipliedOver);
        Assert.Equal(1, over.RenderTarget0.BlendEnable);
        Assert.Equal(D3D11Constants.BlendOne, over.RenderTarget0.SrcBlend);
        Assert.Equal(D3D11Constants.BlendInvSrcAlpha, over.RenderTarget0.DestBlend);
        Assert.Equal(D3D11Constants.BlendOpAdd, over.RenderTarget0.BlendOp);
        Assert.Equal(D3D11Constants.BlendOne, over.RenderTarget0.SrcBlendAlpha);
        Assert.Equal(D3D11Constants.BlendInvSrcAlpha, over.RenderTarget0.DestBlendAlpha);
        Assert.Equal(D3D11Constants.BlendOpAdd, over.RenderTarget0.BlendOpAlpha);
    }

    [Fact]
    public void Format_mapping_covers_rhi_formats()
    {
        Assert.Equal(D3D11Constants.DxgiFormatR8G8B8A8Unorm, D3D11Mappings.ToDxgiFormat(GpuTextureFormat.Rgba8Unorm));
        Assert.Equal(D3D11Constants.DxgiFormatB8G8R8A8Unorm, D3D11Mappings.ToDxgiFormat(GpuTextureFormat.Bgra8Unorm));
        Assert.Equal(D3D11Constants.DxgiFormatR8Unorm, D3D11Mappings.ToDxgiFormat(GpuTextureFormat.R8Unorm));
        Assert.Equal(D3D11Constants.DxgiFormatR16G16B16A16Float, D3D11Mappings.ToDxgiFormat(GpuTextureFormat.Rgba16Float));
        Assert.Equal(D3D11Constants.DxgiFormatR16G16B16A16Float, D3D11Mappings.ToPhysicalDxgiFormat(GpuTextureFormat.Rgba16Float));
        Assert.True(D3D11Mappings.IsSwapchainFormat(GpuTextureFormat.Bgra8Unorm));
        Assert.False(D3D11Mappings.IsSwapchainFormat(GpuTextureFormat.Rgba8Unorm));
        Assert.False(D3D11Mappings.IsSwapchainFormat(GpuTextureFormat.Rgba16Float));
    }

    [Fact]
    public void External_pixel_format_and_adapter_luid_mapping_match_interop_contract()
    {
        Assert.Equal(GpuTextureFormat.Rgba8Unorm, D3D11Mappings.ToGpuTextureFormat(ExternalGpuPixelFormat.Rgba8Unorm));
        Assert.Equal(GpuTextureFormat.Bgra8Unorm, D3D11Mappings.ToGpuTextureFormat(ExternalGpuPixelFormat.Bgra8Unorm));
        Assert.Equal(GpuTextureFormat.Rgba16Float, D3D11Mappings.ToGpuTextureFormat(ExternalGpuPixelFormat.Rgba16Float));
        Assert.Throws<GpuInteropException>(() => D3D11Mappings.ToGpuTextureFormat((ExternalGpuPixelFormat)255));

        byte[] luid = D3D11Mappings.EncodeAdapterLuid(0x11223344u, unchecked((int)0x55667788));
        Assert.Equal(new byte[] { 0x44, 0x33, 0x22, 0x11, 0x88, 0x77, 0x66, 0x55 }, luid);
    }

    [Fact]
    public void Mask_formats_use_native_r8_unorm_for_d3d11_sampling()
    {
        // D3D11 规范保证 DXGI_FORMAT_R8_UNORM SRV 绑定到 Texture2D<float4> 时硬件自动返回 (r, 0, 0, 1)。
        Assert.Equal(D3D11Constants.DxgiFormatR8Unorm, D3D11Mappings.ToPhysicalDxgiFormat(GpuTextureFormat.R8Unorm));
        Assert.Equal(D3D11Constants.DxgiFormatR8G8B8A8Unorm, D3D11Mappings.ToPhysicalDxgiFormat(GpuTextureFormat.Rgba8Unorm));
        Assert.Equal(D3D11Constants.DxgiFormatB8G8R8A8Unorm, D3D11Mappings.ToPhysicalDxgiFormat(GpuTextureFormat.Bgra8Unorm));
    }

    [Fact]
    public void Mask_rows_round_trip_through_rgba8_expansion()
    {
        byte[] mask = { 0, 64, 255, 128, 7 };
        var rgba = new byte[mask.Length * 4];
        var back = new byte[mask.Length];
        D3D11Mappings.ExpandMaskRow(mask, rgba, mask.Length);
        for (int i = 0; i < mask.Length; i++)
        {
            Assert.Equal(mask[i], rgba[i * 4]);
            Assert.Equal((byte)0, rgba[i * 4 + 1]);
            Assert.Equal((byte)0, rgba[i * 4 + 2]);
            Assert.Equal((byte)255, rgba[i * 4 + 3]);
        }
        D3D11Mappings.CollapseMaskRow(rgba, back, mask.Length);
        Assert.Equal(mask, back);
        // 源不足一行时按 0 补齐，不越界
        var shortMask = new byte[2];
        var padded = new byte[4 * 3];
        D3D11Mappings.ExpandMaskRow(shortMask, padded, 3);
        Assert.Equal((byte)0, padded[8]);
    }

    [Fact]
    public void Rasterizer_and_sampler_states_match_metal_semantics()
    {
        var raster = D3D11Mappings.CreateRasterizerDesc();
        Assert.Equal(D3D11Constants.FillSolid, raster.FillMode);
        Assert.Equal(D3D11Constants.CullNone, raster.CullMode);
        Assert.Equal(1, raster.ScissorEnable);
        Assert.Equal(1, raster.DepthClipEnable);

        foreach (GpuSamplerFilter filter in Enum.GetValues(typeof(GpuSamplerFilter)))
        {
            var sampler = D3D11Mappings.CreateSamplerDesc(filter);
            Assert.Equal(D3D11Constants.TextureAddressClamp, sampler.AddressU);
            Assert.Equal(D3D11Constants.TextureAddressClamp, sampler.AddressV);
            Assert.Equal(D3D11Constants.TextureAddressClamp, sampler.AddressW);
            Assert.Equal(float.MaxValue, sampler.MaxLOD);
            int expected = filter == GpuSamplerFilter.Linear
                ? D3D11Constants.FilterMinMagMipLinear
                : D3D11Constants.FilterMinMagMipPoint;
            Assert.Equal(expected, sampler.Filter);
        }
    }

    [Fact]
    public void AlignUp_matches_upload_ring_contract()
    {
        Assert.Equal(0, D3D11Mappings.AlignUp(0, 16));
        Assert.Equal(16, D3D11Mappings.AlignUp(1, 16));
        Assert.Equal(16, D3D11Mappings.AlignUp(16, 16));
        Assert.Equal(32, D3D11Mappings.AlignUp(17, 16));
        Assert.Equal(256, D3D11Mappings.AlignUp(256, 256));
        Assert.Equal(512, D3D11Mappings.AlignUp(257, 256));
    }

    [Fact]
    public void Clear_color_is_premultiplied_and_clamped()
    {
        Span<float> color = stackalloc float[4];
        D3D11Mappings.PremultiplyClearColor(new AwAUI.Color(0.8f, 0.4f, 0.2f, 0.5f), color);
        Assert.Equal(0.4f, color[0], 5);
        Assert.Equal(0.2f, color[1], 5);
        Assert.Equal(0.1f, color[2], 5);
        Assert.Equal(0.5f, color[3], 5);

        D3D11Mappings.PremultiplyClearColor(new AwAUI.Color(2f, -1f, 0.5f, 2f), color);
        Assert.Equal(1f, color[0], 5);
        Assert.Equal(0f, color[1], 5);
        Assert.Equal(0.5f, color[2], 5);
        Assert.Equal(1f, color[3], 5);
    }

    [Fact]
    public void Hlsl_source_defines_both_entry_points_and_bindings()
    {
        string source = D3D11Shaders.Source;
        Assert.Contains(D3D11Shaders.VertexFunction, source);
        Assert.Contains(D3D11Shaders.FragmentFunction, source);
        Assert.Contains("SV_VertexID", source);
        Assert.Contains("SV_InstanceID", source);
        Assert.Contains("SV_Position", source);
        Assert.Contains("SV_Target", source);
        // cbuffer b0 = 每批 uniform；b1 = 实例/裁剪形状在 float4 视图中的基址
        Assert.Contains("register(b0)", source);
        Assert.Contains("register(b1)", source);
        // 实例数组 t0、裁剪形状 t1、纹理 t2..t5（t 寄存器由缓冲视图与纹理视图共用）
        Assert.Contains("register(t0)", source);
        Assert.Contains("register(t1)", source);
        Assert.Contains("register(t2)", source);
        Assert.Contains("register(t3)", source);
        Assert.Contains("register(t4)", source);
        Assert.Contains("register(t5)", source);
        Assert.Equal("vs_5_0", D3D11Shaders.VertexProfile);
        Assert.Equal("ps_5_0", D3D11Shaders.FragmentProfile);
    }

    [Fact]
    public void Hlsl_instance_layout_matches_rhi_structs()
    {
        Assert.Equal(GpuQuadInstance.SizeInBytes, D3D11Shaders.InstanceSize);
        Assert.Equal(GpuPerspectiveQuadInstance.SizeInBytes, D3D11Shaders.PerspectiveInstanceSize);
        Assert.Equal(GpuClipShape.SizeInBytes, D3D11Shaders.ClipShapeSize);
        Assert.Equal(11, D3D11Shaders.InstanceWords);
        Assert.Equal(8, D3D11Shaders.PerspectiveInstanceWords);
        Assert.Equal(4, D3D11Shaders.ClipShapeWords);
        Assert.Equal(176, D3D11Shaders.InstanceSize);
        Assert.Equal(128, D3D11Shaders.PerspectiveInstanceSize);
        Assert.Equal(64, D3D11Shaders.ClipShapeSize);
        Assert.Equal(128, Unsafe.SizeOf<GpuPerspectiveQuadInstance>());
        string[] perspectiveFields = { "V0", "V1", "V2", "V3", "VCoord", "TexClamp", "Clip", "Params" };
        for (int i = 0; i < perspectiveFields.Length; i++)
            Assert.Equal(i * 16, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(perspectiveFields[i]));
        // loadInstance / loadPerspectiveInstance / loadClip 的步长必须与结构大小一致
        Assert.Contains("kInstanceWords = 11u", D3D11Shaders.Source);
        Assert.Contains("kPerspectiveInstanceWords = 8u", D3D11Shaders.Source);
        Assert.Contains("kClipWords = 4u", D3D11Shaders.Source);
    }

    [Fact]
    public void Hlsl_source_defines_perspective_quad_and_unpremultiplied_image()
    {
        string source = D3D11Shaders.Source;
        Assert.Contains(D3D11Shaders.PerspectiveVertexFunction, source);
        Assert.Contains(D3D11Shaders.PerspectiveFragmentFunction, source);
        Assert.Contains("loadPerspectiveInstance(", source);
        Assert.Contains("perspectiveEdgeDist(", source);
        Assert.Contains("noperspective float4 edgeDist", source);
        Assert.Contains("paintBits & 512u", source);
        Assert.Contains("flags & 2u", source);
    }

    [Fact]
    public void Hlsl_shader_uses_gaussian_recurrence_and_6_point_quadrature()
    {
        string source = D3D11Shaders.Source;
        Assert.Contains("exp(-2.0 * inv)", source);
        Assert.DoesNotContain("exp(-(float)(t * t) * inv)", source);
        Assert.Contains("GetDimensions(", source);
        Assert.Contains("normInv(", source);
        Assert.Contains("0.9324695142", source);
        Assert.Contains("0.1713244924", source);
    }

    static int SizeOf<T>() => System.Runtime.InteropServices.Marshal.SizeOf(typeof(T));
}
