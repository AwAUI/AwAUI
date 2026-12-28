using System;
using System.Runtime.CompilerServices;

namespace AwAUI.Rhi.D3D11.Interop;

/// <summary>
/// 手写 COM vtable 非托管函数指针直接 <c>calli</c> 调用（调用约定统一为 Stdcall：x64/Arm64 上等价默认 ABI，x86 上 COM 使用 stdcall）。
/// 纯句柄/标量方法在内部 Discharge 指针调用，裸指针入参方法标记 <c>unsafe</c> 向调用方 Propagate 内存契约。
/// </summary>
internal static class Com
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe IntPtr Slot(IntPtr obj, int slot)
    {
        if (obj == IntPtr.Zero) throw new ArgumentNullException(nameof(obj));
        return ((IntPtr*)*(IntPtr*)obj)[slot];
    }

    public static void AddRef(IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, D3D11Vtables.IUnknown.AddRef))(obj); }
    }

    public static void Release(IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, D3D11Vtables.IUnknown.Release))(obj); }
    }

    public static int QueryInterface(IntPtr obj, ref Guid iid, out IntPtr result)
    {
        Guid local = iid;
        IntPtr value;
        int hr = unsafe(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(obj, D3D11Vtables.IUnknown.QueryInterface))(obj, &local, &value));
        result = value;
        return hr;
    }

    public static bool SetMultithreadProtected(IntPtr multithread, bool enable)
    {
        if (multithread == IntPtr.Zero) return false;
        return unsafe(((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Slot(multithread, D3D11Vtables.Multithread.SetMultithreadProtected))(multithread, enable ? 1 : 0)) != 0;
    }

    // ---------------------------------------------------------------- ID3D11Device

    public static unsafe int CreateBuffer(IntPtr device, D3D11BufferDesc* desc, D3D11SubresourceData* initial, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11BufferDesc*, D3D11SubresourceData*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateBuffer))(device, desc, initial, &value);
        result = value;
        return hr;
    }

    public static unsafe int CreateTexture2D(IntPtr device, D3D11Texture2DDesc* desc, D3D11SubresourceData* initial, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11Texture2DDesc*, D3D11SubresourceData*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateTexture2D))(device, desc, initial, &value);
        result = value;
        return hr;
    }

    public static unsafe int CreateShaderResourceView(IntPtr device, IntPtr resource, D3D11ShaderResourceViewDesc* desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D3D11ShaderResourceViewDesc*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateShaderResourceView))(device, resource, desc, &value);
        result = value;
        return hr;
    }

    public static int CreateRenderTargetView(IntPtr device, IntPtr resource, IntPtr desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
        int hr = unsafe(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateRenderTargetView))(device, resource, desc, &value));
        result = value;
        return hr;
    }

    public static unsafe int CreateVertexShader(IntPtr device, IntPtr bytecode, UIntPtr size, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, UIntPtr, IntPtr, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateVertexShader))(device, bytecode, size, IntPtr.Zero, &value);
        result = value;
        return hr;
    }

    public static unsafe int CreatePixelShader(IntPtr device, IntPtr bytecode, UIntPtr size, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, UIntPtr, IntPtr, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreatePixelShader))(device, bytecode, size, IntPtr.Zero, &value);
        result = value;
        return hr;
    }

    public static unsafe int CreateBlendState(IntPtr device, D3D11BlendDesc* desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11BlendDesc*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateBlendState))(device, desc, &value);
        result = value;
        return hr;
    }

    public static unsafe int CreateRasterizerState(IntPtr device, D3D11RasterizerDesc* desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11RasterizerDesc*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateRasterizerState))(device, desc, &value);
        result = value;
        return hr;
    }

    public static unsafe int CreateSamplerState(IntPtr device, D3D11SamplerDesc* desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11SamplerDesc*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateSamplerState))(device, desc, &value);
        result = value;
        return hr;
    }

    public static unsafe int CreateQuery(IntPtr device, D3D11QueryDesc* desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11QueryDesc*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateQuery))(device, desc, &value);
        result = value;
        return hr;
    }

    public static int GetDeviceRemovedReason(IntPtr device) =>
        unsafe(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(device, D3D11Vtables.Device.GetDeviceRemovedReason))(device));

    public static int OpenSharedResource(IntPtr device, IntPtr handle, ref Guid iid, out IntPtr result)
    {
        Guid local = iid;
        IntPtr value = IntPtr.Zero;
        int hr = unsafe(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.OpenSharedResource))(device, handle, &local, &value));
        result = value;
        return hr;
    }

    public static int OpenSharedResource1(IntPtr device1, IntPtr handle, ref Guid iid, out IntPtr result)
    {
        Guid local = iid;
        IntPtr value = IntPtr.Zero;
        int hr = unsafe(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Slot(device1, D3D11Vtables.Device1.OpenSharedResource1))(device1, handle, &local, &value));
        result = value;
        return hr;
    }

    // ---------------------------------------------------------------- ID3D11DeviceContext

    public static unsafe int Map(IntPtr context, IntPtr resource, uint subresource, int mapType, uint flags, D3D11MappedSubresource* mapped) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, D3D11MappedSubresource*, int>)Slot(context, D3D11Vtables.Context.Map))(context, resource, subresource, mapType, flags, mapped);

    public static void Unmap(IntPtr context, IntPtr resource, uint subresource)
    {
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Slot(context, D3D11Vtables.Context.Unmap))(context, resource, subresource); }
    }

    public static unsafe void UpdateSubresource(IntPtr context, IntPtr resource, uint dstSubresource, D3D11Box* box, void* data, uint rowPitch, uint depthPitch) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, D3D11Box*, void*, uint, uint, void>)Slot(context, D3D11Vtables.Context.UpdateSubresource))(context, resource, dstSubresource, box, data, rowPitch, depthPitch);

    public static unsafe void CopySubresourceRegion(IntPtr context, IntPtr destination, uint dstSubresource, uint dstX, uint dstY, uint dstZ, IntPtr source, uint srcSubresource, D3D11Box* box) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11Box*, void>)Slot(context, D3D11Vtables.Context.CopySubresourceRegion))(context, destination, dstSubresource, dstX, dstY, dstZ, source, srcSubresource, box);

    public static unsafe void OMSetRenderTargets(IntPtr context, uint count, IntPtr* views, IntPtr depthStencil) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Slot(context, D3D11Vtables.Context.OMSetRenderTargets))(context, count, views, depthStencil);

    public static unsafe void ClearRenderTargetView(IntPtr context, IntPtr view, float* color) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)Slot(context, D3D11Vtables.Context.ClearRenderTargetView))(context, view, color);

    public static unsafe void RSSetViewports(IntPtr context, uint count, D3D11Viewport* viewports) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11Viewport*, void>)Slot(context, D3D11Vtables.Context.RSSetViewports))(context, count, viewports);

    public static unsafe void RSSetScissorRects(IntPtr context, uint count, D3D11Rect* rects) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11Rect*, void>)Slot(context, D3D11Vtables.Context.RSSetScissorRects))(context, count, rects);

    public static void RSSetState(IntPtr context, IntPtr state)
    {
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Slot(context, D3D11Vtables.Context.RSSetState))(context, state); }
    }

    public static unsafe void OMSetBlendState(IntPtr context, IntPtr state, float* blendFactor, uint sampleMask) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, uint, void>)Slot(context, D3D11Vtables.Context.OMSetBlendState))(context, state, blendFactor, sampleMask);

    public static void VSSetShader(IntPtr context, IntPtr shader)
    {
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Slot(context, D3D11Vtables.Context.VSSetShader))(context, shader, IntPtr.Zero, 0u); }
    }

    public static void PSSetShader(IntPtr context, IntPtr shader)
    {
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Slot(context, D3D11Vtables.Context.PSSetShader))(context, shader, IntPtr.Zero, 0u); }
    }

    public static unsafe void VSSetConstantBuffers(IntPtr context, uint start, uint count, IntPtr* buffers) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Slot(context, D3D11Vtables.Context.VSSetConstantBuffers))(context, start, count, buffers);

    public static unsafe void PSSetConstantBuffers(IntPtr context, uint start, uint count, IntPtr* buffers) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Slot(context, D3D11Vtables.Context.PSSetConstantBuffers))(context, start, count, buffers);

    public static unsafe void VSSetShaderResources(IntPtr context, uint start, uint count, IntPtr* views) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Slot(context, D3D11Vtables.Context.VSSetShaderResources))(context, start, count, views);

    public static unsafe void PSSetShaderResources(IntPtr context, uint start, uint count, IntPtr* views) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Slot(context, D3D11Vtables.Context.PSSetShaderResources))(context, start, count, views);

    public static unsafe void PSSetSamplers(IntPtr context, uint start, uint count, IntPtr* samplers) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Slot(context, D3D11Vtables.Context.PSSetSamplers))(context, start, count, samplers);

    public static void IASetPrimitiveTopology(IntPtr context, int topology)
    {
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, int, void>)Slot(context, D3D11Vtables.Context.IASetPrimitiveTopology))(context, topology); }
    }

    public static void DrawInstanced(IntPtr context, uint vertexCount, uint instanceCount, uint startVertex, uint startInstance)
    {
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, void>)Slot(context, D3D11Vtables.Context.DrawInstanced))(context, vertexCount, instanceCount, startVertex, startInstance); }
    }

    public static void Begin(IntPtr context, IntPtr async)
    {
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Slot(context, D3D11Vtables.Context.Begin))(context, async); }
    }

    public static void End(IntPtr context, IntPtr async)
    {
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Slot(context, D3D11Vtables.Context.End))(context, async); }
    }

    public static unsafe int GetData(IntPtr context, IntPtr async, void* data, uint size, uint flags) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, uint, int>)Slot(context, D3D11Vtables.Context.GetData))(context, async, data, size, flags);

    public static void ClearState(IntPtr context)
    {
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, void>)Slot(context, D3D11Vtables.Context.ClearState))(context); }
    }

    public static void Flush(IntPtr context)
    {
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, void>)Slot(context, D3D11Vtables.Context.Flush))(context); }
    }

    // ---------------------------------------------------------------- IDXGISwapChain / DXGI

    public static int GetBuffer(IntPtr swapChain, uint buffer, ref Guid iid, out IntPtr surface)
    {
        Guid local = iid;
        IntPtr value;
        int hr = unsafe(((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)Slot(swapChain, D3D11Vtables.SwapChain.GetBuffer))(swapChain, buffer, &local, &value));
        surface = value;
        return hr;
    }

    public static int Present(IntPtr swapChain, uint syncInterval, uint flags) =>
        unsafe(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)Slot(swapChain, D3D11Vtables.SwapChain.Present))(swapChain, syncInterval, flags));

    public static int ResizeBuffers(IntPtr swapChain, uint bufferCount, uint width, uint height, int format, uint flags) =>
        unsafe(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, int, uint, int>)Slot(swapChain, D3D11Vtables.SwapChain.ResizeBuffers))(swapChain, bufferCount, width, height, format, flags));

    public static int GetParent(IntPtr obj, ref Guid iid, out IntPtr parent)
    {
        Guid local = iid;
        IntPtr value;
        int hr = unsafe(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(obj, D3D11Vtables.DxgiObject.GetParent))(obj, &local, &value));
        parent = value;
        return hr;
    }

    public static int DxgiGetAdapter(IntPtr dxgiDevice, out IntPtr adapter)
    {
        IntPtr value;
        int hr = unsafe(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(dxgiDevice, D3D11Vtables.DxgiDevice.GetAdapter))(dxgiDevice, &value));
        adapter = value;
        return hr;
    }

    public static void DxgiTrim(IntPtr dxgiDevice3)
    {
        unsafe { ((delegate* unmanaged[Stdcall]<IntPtr, void>)Slot(dxgiDevice3, D3D11Vtables.DxgiDevice3.Trim))(dxgiDevice3); }
    }

    public static unsafe int DxgiAdapterGetDesc(IntPtr adapter, DxgiAdapterDesc* desc) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, DxgiAdapterDesc*, int>)Slot(adapter, D3D11Vtables.DxgiAdapter.GetDesc))(adapter, desc);

    public static unsafe int CreateSwapChainForHwnd(IntPtr factory, IntPtr device, IntPtr hwnd, DxgiSwapChainDesc1* desc, IntPtr fullscreenDesc, IntPtr restrictToOutput, out IntPtr swapChain)
    {
        IntPtr value;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, DxgiSwapChainDesc1*, IntPtr, IntPtr, IntPtr*, int>)Slot(factory, D3D11Vtables.Factory2.CreateSwapChainForHwnd))(factory, device, hwnd, desc, fullscreenDesc, restrictToOutput, &value);
        swapChain = value;
        return hr;
    }

    public static unsafe int CreateSwapChainForComposition(IntPtr factory, IntPtr device, DxgiSwapChainDesc1* desc, IntPtr restrictToOutput, out IntPtr swapChain)
    {
        IntPtr value;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, DxgiSwapChainDesc1*, IntPtr, IntPtr*, int>)Slot(factory, D3D11Vtables.Factory2.CreateSwapChainForComposition))(factory, device, desc, restrictToOutput, &value);
        swapChain = value;
        return hr;
    }

    // ---------------------------------------------------------------- DirectComposition

    public static int DCompCommit(IntPtr dcompDevice) =>
        unsafe(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(dcompDevice, D3D11Vtables.DCompDevice.Commit))(dcompDevice));

    public static int DCompCreateTargetForHwnd(IntPtr dcompDevice, IntPtr hwnd, int topmost, out IntPtr target)
    {
        IntPtr value;
        int hr = unsafe(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)Slot(dcompDevice, D3D11Vtables.DCompDevice.CreateTargetForHwnd))(dcompDevice, hwnd, topmost, &value));
        target = value;
        return hr;
    }

    public static int DCompCreateVisual(IntPtr dcompDevice, out IntPtr visual)
    {
        IntPtr value;
        int hr = unsafe(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(dcompDevice, D3D11Vtables.DCompDevice.CreateVisual))(dcompDevice, &value));
        visual = value;
        return hr;
    }

    public static int DCompTargetSetRoot(IntPtr target, IntPtr visual) =>
        unsafe(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(target, D3D11Vtables.DCompTarget.SetRoot))(target, visual));

    public static int DCompVisualSetContent(IntPtr visual, IntPtr content) =>
        unsafe(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(visual, D3D11Vtables.DCompVisual.SetContent))(visual, content));

    public static int KeyedMutexAcquireSync(IntPtr keyedMutex, ulong key, uint milliseconds) =>
        unsafe(((delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, int>)Slot(keyedMutex, D3D11Vtables.DxgiKeyedMutex.AcquireSync))(keyedMutex, key, milliseconds));

    public static int KeyedMutexReleaseSync(IntPtr keyedMutex, ulong key) =>
        unsafe(((delegate* unmanaged[Stdcall]<IntPtr, ulong, int>)Slot(keyedMutex, D3D11Vtables.DxgiKeyedMutex.ReleaseSync))(keyedMutex, key));

    // ---------------------------------------------------------------- ID3DBlob

    public static IntPtr BlobGetBufferPointer(IntPtr blob) =>
        unsafe(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Slot(blob, D3D11Vtables.Blob.GetBufferPointer))(blob));

    public static UIntPtr BlobGetBufferSize(IntPtr blob) =>
        unsafe(((delegate* unmanaged[Stdcall]<IntPtr, UIntPtr>)Slot(blob, D3D11Vtables.Blob.GetBufferSize))(blob));
}
