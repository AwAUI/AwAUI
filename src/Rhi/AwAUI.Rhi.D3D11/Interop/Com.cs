using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AwAUI.Rhi.D3D11.Interop;

/// <summary>
/// 手写 COM vtable 调用（design/11：netstandard2.0 没有 ComWrappers）。
/// net8+ 用非托管函数指针直接 calli；netstandard2.0 用 Marshal.GetDelegateForFunctionPointer，
/// 并按（函数指针, 槽位）缓存委托，避免每次调用都分配。
/// 调用约定统一为 Stdcall（x64 上忽略，x86 上 COM 使用 stdcall）。
/// </summary>
internal static unsafe class Com
{
    public static IntPtr Slot(IntPtr obj, int slot)
    {
        if (obj == IntPtr.Zero) throw new ArgumentNullException(nameof(obj));
        return ((IntPtr*)*(IntPtr*)obj)[slot];
    }

    public static void AddRef(IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, D3D11Vtables.IUnknown.AddRef))(obj);
#else
        Get<AddRefFn>(obj, D3D11Vtables.IUnknown.AddRef)(obj);
#endif
    }

    public static void Release(IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, D3D11Vtables.IUnknown.Release))(obj);
#else
        Get<ReleaseFn>(obj, D3D11Vtables.IUnknown.Release)(obj);
#endif
    }

    public static int QueryInterface(IntPtr obj, ref Guid iid, out IntPtr result)
    {
        Guid local = iid;
        IntPtr value;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(obj, D3D11Vtables.IUnknown.QueryInterface))(obj, &local, &value);
#else
        int hr = Get<QueryInterfaceFn>(obj, D3D11Vtables.IUnknown.QueryInterface)(obj, &local, &value);
#endif
        result = value;
        return hr;
    }

    // ---------------------------------------------------------------- ID3D11Device

    public static int CreateBuffer(IntPtr device, D3D11BufferDesc* desc, D3D11SubresourceData* initial, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11BufferDesc*, D3D11SubresourceData*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateBuffer))(device, desc, initial, &value);
#else
        int hr = Get<CreateBufferFn>(device, D3D11Vtables.Device.CreateBuffer)(device, desc, initial, &value);
#endif
        result = value;
        return hr;
    }

    public static int CreateTexture2D(IntPtr device, D3D11Texture2DDesc* desc, D3D11SubresourceData* initial, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11Texture2DDesc*, D3D11SubresourceData*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateTexture2D))(device, desc, initial, &value);
#else
        int hr = Get<CreateTexture2DFn>(device, D3D11Vtables.Device.CreateTexture2D)(device, desc, initial, &value);
#endif
        result = value;
        return hr;
    }

    public static int CreateShaderResourceView(IntPtr device, IntPtr resource, D3D11ShaderResourceViewDesc* desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D3D11ShaderResourceViewDesc*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateShaderResourceView))(device, resource, desc, &value);
#else
        int hr = Get<CreateShaderResourceViewFn>(device, D3D11Vtables.Device.CreateShaderResourceView)(device, resource, desc, &value);
#endif
        result = value;
        return hr;
    }

    public static int CreateRenderTargetView(IntPtr device, IntPtr resource, IntPtr desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateRenderTargetView))(device, resource, desc, &value);
#else
        int hr = Get<CreateRenderTargetViewFn>(device, D3D11Vtables.Device.CreateRenderTargetView)(device, resource, desc, &value);
#endif
        result = value;
        return hr;
    }

    public static int CreateVertexShader(IntPtr device, IntPtr bytecode, UIntPtr size, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, UIntPtr, IntPtr, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateVertexShader))(device, bytecode, size, IntPtr.Zero, &value);
#else
        int hr = Get<CreateShaderFn>(device, D3D11Vtables.Device.CreateVertexShader)(device, bytecode, size, IntPtr.Zero, &value);
#endif
        result = value;
        return hr;
    }

    public static int CreatePixelShader(IntPtr device, IntPtr bytecode, UIntPtr size, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, UIntPtr, IntPtr, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreatePixelShader))(device, bytecode, size, IntPtr.Zero, &value);
#else
        int hr = Get<CreateShaderFn>(device, D3D11Vtables.Device.CreatePixelShader)(device, bytecode, size, IntPtr.Zero, &value);
#endif
        result = value;
        return hr;
    }

    public static int CreateBlendState(IntPtr device, D3D11BlendDesc* desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11BlendDesc*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateBlendState))(device, desc, &value);
#else
        int hr = Get<CreateBlendStateFn>(device, D3D11Vtables.Device.CreateBlendState)(device, desc, &value);
#endif
        result = value;
        return hr;
    }

    public static int CreateRasterizerState(IntPtr device, D3D11RasterizerDesc* desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11RasterizerDesc*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateRasterizerState))(device, desc, &value);
#else
        int hr = Get<CreateRasterizerStateFn>(device, D3D11Vtables.Device.CreateRasterizerState)(device, desc, &value);
#endif
        result = value;
        return hr;
    }

    public static int CreateSamplerState(IntPtr device, D3D11SamplerDesc* desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11SamplerDesc*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateSamplerState))(device, desc, &value);
#else
        int hr = Get<CreateSamplerStateFn>(device, D3D11Vtables.Device.CreateSamplerState)(device, desc, &value);
#endif
        result = value;
        return hr;
    }

    public static int CreateQuery(IntPtr device, D3D11QueryDesc* desc, out IntPtr result)
    {
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11QueryDesc*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.CreateQuery))(device, desc, &value);
#else
        int hr = Get<CreateQueryFn>(device, D3D11Vtables.Device.CreateQuery)(device, desc, &value);
#endif
        result = value;
        return hr;
    }

    public static int GetDeviceRemovedReason(IntPtr device)
    {
#if NET8_0_OR_GREATER
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(device, D3D11Vtables.Device.GetDeviceRemovedReason))(device);
#else
        return Get<GetDeviceRemovedReasonFn>(device, D3D11Vtables.Device.GetDeviceRemovedReason)(device);
#endif
    }

    public static int OpenSharedResource(IntPtr device, IntPtr handle, ref Guid iid, out IntPtr result)
    {
        Guid local = iid;
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Slot(device, D3D11Vtables.Device.OpenSharedResource))(device, handle, &local, &value);
#else
        int hr = Get<OpenSharedResourceFn>(device, D3D11Vtables.Device.OpenSharedResource)(device, handle, &local, &value);
#endif
        result = value;
        return hr;
    }

    public static int OpenSharedResource1(IntPtr device1, IntPtr handle, ref Guid iid, out IntPtr result)
    {
        Guid local = iid;
        IntPtr value = IntPtr.Zero;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Slot(device1, D3D11Vtables.Device1.OpenSharedResource1))(device1, handle, &local, &value);
#else
        int hr = Get<OpenSharedResourceFn>(device1, D3D11Vtables.Device1.OpenSharedResource1)(device1, handle, &local, &value);
#endif
        result = value;
        return hr;
    }

    // ---------------------------------------------------------------- ID3D11DeviceContext

    public static int Map(IntPtr context, IntPtr resource, uint subresource, int mapType, uint flags, D3D11MappedSubresource* mapped)
    {
#if NET8_0_OR_GREATER
        return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, D3D11MappedSubresource*, int>)Slot(context, D3D11Vtables.Context.Map))(context, resource, subresource, mapType, flags, mapped);
#else
        return Get<MapFn>(context, D3D11Vtables.Context.Map)(context, resource, subresource, mapType, flags, mapped);
#endif
    }

    public static void Unmap(IntPtr context, IntPtr resource, uint subresource)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Slot(context, D3D11Vtables.Context.Unmap))(context, resource, subresource);
#else
        Get<UnmapFn>(context, D3D11Vtables.Context.Unmap)(context, resource, subresource);
#endif
    }

    public static void UpdateSubresource(IntPtr context, IntPtr resource, uint dstSubresource, D3D11Box* box, void* data, uint rowPitch, uint depthPitch)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, D3D11Box*, void*, uint, uint, void>)Slot(context, D3D11Vtables.Context.UpdateSubresource))(context, resource, dstSubresource, box, data, rowPitch, depthPitch);
#else
        Get<UpdateSubresourceFn>(context, D3D11Vtables.Context.UpdateSubresource)(context, resource, dstSubresource, box, data, rowPitch, depthPitch);
#endif
    }

    public static void CopySubresourceRegion(IntPtr context, IntPtr destination, uint dstSubresource, uint dstX, uint dstY, uint dstZ, IntPtr source, uint srcSubresource, D3D11Box* box)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11Box*, void>)Slot(context, D3D11Vtables.Context.CopySubresourceRegion))(context, destination, dstSubresource, dstX, dstY, dstZ, source, srcSubresource, box);
#else
        Get<CopySubresourceRegionFn>(context, D3D11Vtables.Context.CopySubresourceRegion)(context, destination, dstSubresource, dstX, dstY, dstZ, source, srcSubresource, box);
#endif
    }

    public static void OMSetRenderTargets(IntPtr context, uint count, IntPtr* views, IntPtr depthStencil)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Slot(context, D3D11Vtables.Context.OMSetRenderTargets))(context, count, views, depthStencil);
#else
        Get<OMSetRenderTargetsFn>(context, D3D11Vtables.Context.OMSetRenderTargets)(context, count, views, depthStencil);
#endif
    }

    public static void ClearRenderTargetView(IntPtr context, IntPtr view, float* color)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)Slot(context, D3D11Vtables.Context.ClearRenderTargetView))(context, view, color);
#else
        Get<ClearRenderTargetViewFn>(context, D3D11Vtables.Context.ClearRenderTargetView)(context, view, color);
#endif
    }

    public static void RSSetViewports(IntPtr context, uint count, D3D11Viewport* viewports)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11Viewport*, void>)Slot(context, D3D11Vtables.Context.RSSetViewports))(context, count, viewports);
#else
        Get<RSSetViewportsFn>(context, D3D11Vtables.Context.RSSetViewports)(context, count, viewports);
#endif
    }

    public static void RSSetScissorRects(IntPtr context, uint count, D3D11Rect* rects)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11Rect*, void>)Slot(context, D3D11Vtables.Context.RSSetScissorRects))(context, count, rects);
#else
        Get<RSSetScissorRectsFn>(context, D3D11Vtables.Context.RSSetScissorRects)(context, count, rects);
#endif
    }

    public static void RSSetState(IntPtr context, IntPtr state)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Slot(context, D3D11Vtables.Context.RSSetState))(context, state);
#else
        Get<RSSetStateFn>(context, D3D11Vtables.Context.RSSetState)(context, state);
#endif
    }

    public static void OMSetBlendState(IntPtr context, IntPtr state, float* blendFactor, uint sampleMask)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, uint, void>)Slot(context, D3D11Vtables.Context.OMSetBlendState))(context, state, blendFactor, sampleMask);
#else
        Get<OMSetBlendStateFn>(context, D3D11Vtables.Context.OMSetBlendState)(context, state, blendFactor, sampleMask);
#endif
    }

    public static void VSSetShader(IntPtr context, IntPtr shader)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Slot(context, D3D11Vtables.Context.VSSetShader))(context, shader, IntPtr.Zero, 0u);
#else
        Get<SetShaderFn>(context, D3D11Vtables.Context.VSSetShader)(context, shader, IntPtr.Zero, 0u);
#endif
    }

    public static void PSSetShader(IntPtr context, IntPtr shader)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Slot(context, D3D11Vtables.Context.PSSetShader))(context, shader, IntPtr.Zero, 0u);
#else
        Get<SetShaderFn>(context, D3D11Vtables.Context.PSSetShader)(context, shader, IntPtr.Zero, 0u);
#endif
    }

    public static void VSSetConstantBuffers(IntPtr context, uint start, uint count, IntPtr* buffers)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Slot(context, D3D11Vtables.Context.VSSetConstantBuffers))(context, start, count, buffers);
#else
        Get<SetBuffersFn>(context, D3D11Vtables.Context.VSSetConstantBuffers)(context, start, count, buffers);
#endif
    }

    public static void PSSetConstantBuffers(IntPtr context, uint start, uint count, IntPtr* buffers)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Slot(context, D3D11Vtables.Context.PSSetConstantBuffers))(context, start, count, buffers);
#else
        Get<SetBuffersFn>(context, D3D11Vtables.Context.PSSetConstantBuffers)(context, start, count, buffers);
#endif
    }

    public static void VSSetShaderResources(IntPtr context, uint start, uint count, IntPtr* views)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Slot(context, D3D11Vtables.Context.VSSetShaderResources))(context, start, count, views);
#else
        Get<SetBuffersFn>(context, D3D11Vtables.Context.VSSetShaderResources)(context, start, count, views);
#endif
    }

    public static void PSSetShaderResources(IntPtr context, uint start, uint count, IntPtr* views)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Slot(context, D3D11Vtables.Context.PSSetShaderResources))(context, start, count, views);
#else
        Get<SetBuffersFn>(context, D3D11Vtables.Context.PSSetShaderResources)(context, start, count, views);
#endif
    }

    public static void PSSetSamplers(IntPtr context, uint start, uint count, IntPtr* samplers)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Slot(context, D3D11Vtables.Context.PSSetSamplers))(context, start, count, samplers);
#else
        Get<SetBuffersFn>(context, D3D11Vtables.Context.PSSetSamplers)(context, start, count, samplers);
#endif
    }

    public static void IASetPrimitiveTopology(IntPtr context, int topology)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, int, void>)Slot(context, D3D11Vtables.Context.IASetPrimitiveTopology))(context, topology);
#else
        Get<IASetPrimitiveTopologyFn>(context, D3D11Vtables.Context.IASetPrimitiveTopology)(context, topology);
#endif
    }

    public static void DrawInstanced(IntPtr context, uint vertexCount, uint instanceCount, uint startVertex, uint startInstance)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, void>)Slot(context, D3D11Vtables.Context.DrawInstanced))(context, vertexCount, instanceCount, startVertex, startInstance);
#else
        Get<DrawInstancedFn>(context, D3D11Vtables.Context.DrawInstanced)(context, vertexCount, instanceCount, startVertex, startInstance);
#endif
    }

    public static void Begin(IntPtr context, IntPtr async)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Slot(context, D3D11Vtables.Context.Begin))(context, async);
#else
        Get<AsyncFn>(context, D3D11Vtables.Context.Begin)(context, async);
#endif
    }

    public static void End(IntPtr context, IntPtr async)
    {
#if NET8_0_OR_GREATER
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Slot(context, D3D11Vtables.Context.End))(context, async);
#else
        Get<AsyncFn>(context, D3D11Vtables.Context.End)(context, async);
#endif
    }

    public static int GetData(IntPtr context, IntPtr async, void* data, uint size, uint flags)
    {
#if NET8_0_OR_GREATER
        return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, uint, int>)Slot(context, D3D11Vtables.Context.GetData))(context, async, data, size, flags);
#else
        return Get<GetDataFn>(context, D3D11Vtables.Context.GetData)(context, async, data, size, flags);
#endif
    }

    // ---------------------------------------------------------------- IDXGISwapChain / DXGI

    public static int GetBuffer(IntPtr swapChain, uint buffer, ref Guid iid, out IntPtr surface)
    {
        Guid local = iid;
        IntPtr value;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)Slot(swapChain, D3D11Vtables.SwapChain.GetBuffer))(swapChain, buffer, &local, &value);
#else
        int hr = Get<GetBufferFn>(swapChain, D3D11Vtables.SwapChain.GetBuffer)(swapChain, buffer, &local, &value);
#endif
        surface = value;
        return hr;
    }

    public static int Present(IntPtr swapChain, uint syncInterval, uint flags)
    {
#if NET8_0_OR_GREATER
        return ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)Slot(swapChain, D3D11Vtables.SwapChain.Present))(swapChain, syncInterval, flags);
#else
        return Get<PresentFn>(swapChain, D3D11Vtables.SwapChain.Present)(swapChain, syncInterval, flags);
#endif
    }

    public static int ResizeBuffers(IntPtr swapChain, uint bufferCount, uint width, uint height, int format, uint flags)
    {
#if NET8_0_OR_GREATER
        return ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, int, uint, int>)Slot(swapChain, D3D11Vtables.SwapChain.ResizeBuffers))(swapChain, bufferCount, width, height, format, flags);
#else
        return Get<ResizeBuffersFn>(swapChain, D3D11Vtables.SwapChain.ResizeBuffers)(swapChain, bufferCount, width, height, format, flags);
#endif
    }

    public static int GetParent(IntPtr obj, ref Guid iid, out IntPtr parent)
    {
        Guid local = iid;
        IntPtr value;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(obj, D3D11Vtables.DxgiObject.GetParent))(obj, &local, &value);
#else
        int hr = Get<GetParentFn>(obj, D3D11Vtables.DxgiObject.GetParent)(obj, &local, &value);
#endif
        parent = value;
        return hr;
    }

    public static int DxgiGetAdapter(IntPtr dxgiDevice, out IntPtr adapter)
    {
        IntPtr value;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(dxgiDevice, D3D11Vtables.DxgiDevice.GetAdapter))(dxgiDevice, &value);
#else
        int hr = Get<GetAdapterFn>(dxgiDevice, D3D11Vtables.DxgiDevice.GetAdapter)(dxgiDevice, &value);
#endif
        adapter = value;
        return hr;
    }

    public static int DxgiAdapterGetDesc(IntPtr adapter, DxgiAdapterDesc* desc)
    {
#if NET8_0_OR_GREATER
        return ((delegate* unmanaged[Stdcall]<IntPtr, DxgiAdapterDesc*, int>)Slot(adapter, D3D11Vtables.DxgiAdapter.GetDesc))(adapter, desc);
#else
        return Get<GetAdapterDescFn>(adapter, D3D11Vtables.DxgiAdapter.GetDesc)(adapter, desc);
#endif
    }

    public static int CreateSwapChainForHwnd(IntPtr factory, IntPtr device, IntPtr hwnd, DxgiSwapChainDesc1* desc, IntPtr fullscreenDesc, IntPtr restrictToOutput, out IntPtr swapChain)
    {
        IntPtr value;
#if NET8_0_OR_GREATER
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, DxgiSwapChainDesc1*, IntPtr, IntPtr, IntPtr*, int>)Slot(factory, D3D11Vtables.Factory2.CreateSwapChainForHwnd))(factory, device, hwnd, desc, fullscreenDesc, restrictToOutput, &value);
#else
        int hr = Get<CreateSwapChainForHwndFn>(factory, D3D11Vtables.Factory2.CreateSwapChainForHwnd)(factory, device, hwnd, desc, fullscreenDesc, restrictToOutput, &value);
#endif
        swapChain = value;
        return hr;
    }

    public static int KeyedMutexAcquireSync(IntPtr keyedMutex, ulong key, uint milliseconds)
    {
#if NET8_0_OR_GREATER
        return ((delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, int>)Slot(keyedMutex, D3D11Vtables.DxgiKeyedMutex.AcquireSync))(keyedMutex, key, milliseconds);
#else
        return Get<KeyedMutexAcquireSyncFn>(keyedMutex, D3D11Vtables.DxgiKeyedMutex.AcquireSync)(keyedMutex, key, milliseconds);
#endif
    }

    public static int KeyedMutexReleaseSync(IntPtr keyedMutex, ulong key)
    {
#if NET8_0_OR_GREATER
        return ((delegate* unmanaged[Stdcall]<IntPtr, ulong, int>)Slot(keyedMutex, D3D11Vtables.DxgiKeyedMutex.ReleaseSync))(keyedMutex, key);
#else
        return Get<KeyedMutexReleaseSyncFn>(keyedMutex, D3D11Vtables.DxgiKeyedMutex.ReleaseSync)(keyedMutex, key);
#endif
    }

    // ---------------------------------------------------------------- ID3DBlob

    public static IntPtr BlobGetBufferPointer(IntPtr blob)
    {
#if NET8_0_OR_GREATER
        return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Slot(blob, D3D11Vtables.Blob.GetBufferPointer))(blob);
#else
        return Get<BlobGetPointerFn>(blob, D3D11Vtables.Blob.GetBufferPointer)(blob);
#endif
    }

    public static UIntPtr BlobGetBufferSize(IntPtr blob)
    {
#if NET8_0_OR_GREATER
        return ((delegate* unmanaged[Stdcall]<IntPtr, UIntPtr>)Slot(blob, D3D11Vtables.Blob.GetBufferSize))(blob);
#else
        return Get<BlobGetSizeFn>(blob, D3D11Vtables.Blob.GetBufferSize)(blob);
#endif
    }

#if !NET8_0_OR_GREATER
    // netstandard2.0：按（函数指针, 槽位）缓存委托。函数指针的签名由槽位唯一确定。
    static readonly Dictionary<(IntPtr Pointer, int Slot), Delegate> s_cache = new Dictionary<(IntPtr, int), Delegate>();

    static T Get<T>(IntPtr obj, int slot) where T : Delegate
    {
        IntPtr pointer = Slot(obj, slot);
        var key = (pointer, slot);
        lock (s_cache)
        {
            if (s_cache.TryGetValue(key, out var cached)) return (T)cached;
            var created = Marshal.GetDelegateForFunctionPointer(pointer, typeof(T));
            s_cache[key] = created;
            return (T)created;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint AddRefFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint ReleaseFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int QueryInterfaceFn(IntPtr self, Guid* iid, IntPtr* result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateBufferFn(IntPtr self, D3D11BufferDesc* desc, D3D11SubresourceData* initial, IntPtr* result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateTexture2DFn(IntPtr self, D3D11Texture2DDesc* desc, D3D11SubresourceData* initial, IntPtr* result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateShaderResourceViewFn(IntPtr self, IntPtr resource, D3D11ShaderResourceViewDesc* desc, IntPtr* result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateRenderTargetViewFn(IntPtr self, IntPtr resource, IntPtr desc, IntPtr* result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateShaderFn(IntPtr self, IntPtr bytecode, UIntPtr size, IntPtr classLinkage, IntPtr* result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateBlendStateFn(IntPtr self, D3D11BlendDesc* desc, IntPtr* result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateRasterizerStateFn(IntPtr self, D3D11RasterizerDesc* desc, IntPtr* result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateSamplerStateFn(IntPtr self, D3D11SamplerDesc* desc, IntPtr* result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateQueryFn(IntPtr self, D3D11QueryDesc* desc, IntPtr* result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDeviceRemovedReasonFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int OpenSharedResourceFn(IntPtr self, IntPtr handle, Guid* iid, IntPtr* result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int KeyedMutexAcquireSyncFn(IntPtr self, ulong key, uint milliseconds);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int KeyedMutexReleaseSyncFn(IntPtr self, ulong key);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int MapFn(IntPtr self, IntPtr resource, uint subresource, int mapType, uint flags, D3D11MappedSubresource* mapped);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UnmapFn(IntPtr self, IntPtr resource, uint subresource);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UpdateSubresourceFn(IntPtr self, IntPtr resource, uint dstSubresource, D3D11Box* box, void* data, uint rowPitch, uint depthPitch);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CopySubresourceRegionFn(IntPtr self, IntPtr destination, uint dstSubresource, uint dstX, uint dstY, uint dstZ, IntPtr source, uint srcSubresource, D3D11Box* box);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void OMSetRenderTargetsFn(IntPtr self, uint count, IntPtr* views, IntPtr depthStencil);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void ClearRenderTargetViewFn(IntPtr self, IntPtr view, float* color);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void RSSetViewportsFn(IntPtr self, uint count, D3D11Viewport* viewports);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void RSSetScissorRectsFn(IntPtr self, uint count, D3D11Rect* rects);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void RSSetStateFn(IntPtr self, IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void OMSetBlendStateFn(IntPtr self, IntPtr state, float* blendFactor, uint sampleMask);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetShaderFn(IntPtr self, IntPtr shader, IntPtr classInstances, uint count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void SetBuffersFn(IntPtr self, uint start, uint count, IntPtr* buffers);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void IASetPrimitiveTopologyFn(IntPtr self, int topology);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void DrawInstancedFn(IntPtr self, uint vertexCount, uint instanceCount, uint startVertex, uint startInstance);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void AsyncFn(IntPtr self, IntPtr async);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDataFn(IntPtr self, IntPtr async, void* data, uint size, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetBufferFn(IntPtr self, uint buffer, Guid* iid, IntPtr* surface);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int PresentFn(IntPtr self, uint syncInterval, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ResizeBuffersFn(IntPtr self, uint bufferCount, uint width, uint height, int format, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetParentFn(IntPtr self, Guid* iid, IntPtr* parent);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetAdapterFn(IntPtr self, IntPtr* adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetAdapterDescFn(IntPtr self, DxgiAdapterDesc* desc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateSwapChainForHwndFn(IntPtr self, IntPtr device, IntPtr hwnd, DxgiSwapChainDesc1* desc, IntPtr fullscreenDesc, IntPtr restrictToOutput, IntPtr* swapChain);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr BlobGetPointerFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate UIntPtr BlobGetSizeFn(IntPtr self);
#endif
}
