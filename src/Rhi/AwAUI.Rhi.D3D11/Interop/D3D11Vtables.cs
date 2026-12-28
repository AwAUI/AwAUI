namespace AwAUI.Rhi.D3D11.Interop;

/// <summary>
/// 手写 COM vtable 的槽位索引（design/11：netstandard2.0 没有 ComWrappers）。
/// 索引是接口方法在 vtable 中的位置（IUnknown 的 QueryInterface/AddRef/Release 占 0..2），
/// 与 Windows SDK 头文件（d3d11.h / dxgi.h / dxgi1_2.h / d3dcommon.h）的声明顺序一致。
/// 这些常量单独成表，便于单元测试对照文档检查。
/// </summary>
internal static class D3D11Vtables
{
    internal static class IUnknown
    {
        public const int QueryInterface = 0;
        public const int AddRef = 1;
        public const int Release = 2;
    }

    /// <summary>ID3D11Device（ID3D11Device 直接继承 IUnknown）。</summary>
    internal static class Device
    {
        public const int CreateBuffer = 3;
        public const int CreateTexture1D = 4;
        public const int CreateTexture2D = 5;
        public const int CreateTexture3D = 6;
        public const int CreateShaderResourceView = 7;
        public const int CreateUnorderedAccessView = 8;
        public const int CreateRenderTargetView = 9;
        public const int CreateDepthStencilView = 10;
        public const int CreateInputLayout = 11;
        public const int CreateVertexShader = 12;
        public const int CreateGeometryShader = 13;
        public const int CreateGeometryShaderWithStreamOutput = 14;
        public const int CreatePixelShader = 15;
        public const int CreateHullShader = 16;
        public const int CreateDomainShader = 17;
        public const int CreateComputeShader = 18;
        public const int CreateClassLinkage = 19;
        public const int CreateBlendState = 20;
        public const int CreateDepthStencilState = 21;
        public const int CreateRasterizerState = 22;
        public const int CreateSamplerState = 23;
        public const int CreateQuery = 24;
        public const int CreatePredicate = 25;
        public const int CreateCounter = 26;
        public const int CreateDeferredContext = 27;
        public const int OpenSharedResource = 28;
        public const int CheckFormatSupport = 29;
        public const int CheckMultisampleQualityLevels = 30;
        public const int CheckCounterInfo = 31;
        public const int CheckCounter = 32;
        public const int CheckFeatureSupport = 33;
        public const int GetPrivateData = 34;
        public const int SetPrivateData = 35;
        public const int SetPrivateDataInterface = 36;
        public const int GetFeatureLevel = 37;
        public const int GetCreationFlags = 38;
        public const int GetDeviceRemovedReason = 39;
        public const int GetImmediateContext = 40;
        public const int SetExceptionMode = 41;
        public const int GetExceptionMode = 42;
    }

    /// <summary>ID3D11Device1（继承 ID3D11Device，d3d11_1.h）。</summary>
    internal static class Device1
    {
        public const int GetImmediateContext1 = 43;
        public const int CreateDeferredContext1 = 44;
        public const int CreateBlendState1 = 45;
        public const int CreateRasterizerState1 = 46;
        public const int CreateDeviceContextState = 47;
        public const int OpenSharedResource1 = 48;
        public const int OpenSharedResourceByName = 49;
    }

    /// <summary>ID3D10Multithread（继承 IUnknown，d3d10.h）：外部渲染器共享同一 D3D11 设备时启用多线程保护。</summary>
    internal static class Multithread
    {
        public const int Enter = 3;
        public const int Leave = 4;
        public const int SetMultithreadProtected = 5;
        public const int GetMultithreadProtected = 6;
    }

    /// <summary>ID3D11DeviceContext（继承 ID3D11DeviceChild，后者带 GetDevice/私有数据 4 个方法）。</summary>
    internal static class Context
    {
        public const int GetDevice = 3;
        public const int GetPrivateData = 4;
        public const int SetPrivateData = 5;
        public const int SetPrivateDataInterface = 6;
        public const int VSSetConstantBuffers = 7;
        public const int PSSetShaderResources = 8;
        public const int PSSetShader = 9;
        public const int PSSetSamplers = 10;
        public const int VSSetShader = 11;
        public const int DrawIndexed = 12;
        public const int Draw = 13;
        public const int Map = 14;
        public const int Unmap = 15;
        public const int PSSetConstantBuffers = 16;
        public const int IASetInputLayout = 17;
        public const int IASetVertexBuffers = 18;
        public const int IASetIndexBuffer = 19;
        public const int DrawIndexedInstanced = 20;
        public const int DrawInstanced = 21;
        public const int GSSetConstantBuffers = 22;
        public const int GSSetShader = 23;
        public const int IASetPrimitiveTopology = 24;
        public const int VSSetShaderResources = 25;
        public const int VSSetSamplers = 26;
        public const int Begin = 27;
        public const int End = 28;
        public const int GetData = 29;
        public const int SetPredication = 30;
        public const int GSSetShaderResources = 31;
        public const int GSSetSamplers = 32;
        public const int OMSetRenderTargets = 33;
        public const int OMSetRenderTargetsAndUnorderedAccessViews = 34;
        public const int OMSetBlendState = 35;
        public const int OMSetDepthStencilState = 36;
        public const int SOSetTargets = 37;
        public const int DrawAuto = 38;
        public const int DrawIndexedInstancedIndirect = 39;
        public const int DrawInstancedIndirect = 40;
        public const int Dispatch = 41;
        public const int DispatchIndirect = 42;
        public const int RSSetState = 43;
        public const int RSSetViewports = 44;
        public const int RSSetScissorRects = 45;
        public const int CopySubresourceRegion = 46;
        public const int CopyResource = 47;
        public const int UpdateSubresource = 48;
        public const int CopyStructureCount = 49;
        public const int ClearRenderTargetView = 50;
        public const int ClearUnorderedAccessViewUint = 51;
        public const int ClearUnorderedAccessViewFloat = 52;
        public const int ClearDepthStencilView = 53;
        public const int GenerateMips = 54;
        public const int SetResourceMinLOD = 55;
        public const int GetResourceMinLOD = 56;
        public const int ResolveSubresource = 57;
        public const int ExecuteCommandList = 58;
        // 59..109 为 HS/DS/CS 绑定与全阶段 Get* 方法；110..111 为 ClearState / Flush（后接 GetType/GetContextFlags/FinishCommandList）。
        public const int ClearState = 110;
        public const int Flush = 111;
    }

    /// <summary>IDXGISwapChain（继承 IDXGIDeviceSubObject 的 GetDevice 与 IDXGIObject 的 4 个方法）。</summary>
    internal static class SwapChain
    {
        public const int GetDevice = 7;
        public const int Present = 8;
        public const int GetBuffer = 9;
        public const int SetFullscreenState = 10;
        public const int GetFullscreenState = 11;
        public const int GetDesc = 12;
        public const int ResizeBuffers = 13;
        public const int ResizeTarget = 14;
        public const int GetContainingOutput = 15;
        public const int GetFrameStatistics = 16;
        public const int GetLastPresentCount = 17;
    }

    /// <summary>IDXGIObject（所有 DXGI 对象的公共前缀）。</summary>
    internal static class DxgiObject
    {
        public const int QueryInterface = 0;
        public const int AddRef = 1;
        public const int Release = 2;
        public const int SetPrivateData = 3;
        public const int SetPrivateDataInterface = 4;
        public const int GetPrivateData = 5;
        public const int GetParent = 6;
    }

    /// <summary>IDXGIDevice（继承 IDXGIObject）。</summary>
    internal static class DxgiDevice
    {
        public const int GetAdapter = 7;
        public const int CreateSurface = 8;
        public const int QueryResourceResidency = 9;
        public const int SetGPUThreadPriority = 10;
        public const int GetGPUThreadPriority = 11;
    }

    /// <summary>IDXGIDevice3（dxgi1_3.h，Windows 8.1+）：12..13 为 IDXGIDevice1、14..16 为 IDXGIDevice2 的方法。</summary>
    internal static class DxgiDevice3
    {
        public const int Trim = 17;
    }

    /// <summary>IDXGIAdapter（继承 IDXGIObject）。</summary>
    internal static class DxgiAdapter
    {
        public const int EnumOutputs = 7;
        public const int GetDesc = 8;
        public const int CheckInterfaceSupport = 9;
    }

    /// <summary>IDXGIFactory2（IDXGIFactory1 的 13 个方法之后是 IDXGIFactory2 的 11 个方法）。</summary>
    internal static class Factory2
    {
        public const int IsWindowedStereoEnabled = 14;
        public const int CreateSwapChainForHwnd = 15;
        public const int CreateSwapChainForCoreWindow = 16;
        public const int GetSharedResourceAdapterLuid = 17;
        public const int RegisterStereoStatusWindow = 18;
        public const int RegisterStereoStatusEvent = 19;
        public const int UnregisterStereoStatus = 20;
        public const int RegisterOcclusionStatusWindow = 21;
        public const int RegisterOcclusionStatusEvent = 22;
        public const int UnregisterOcclusionStatus = 23;
        public const int CreateSwapChainForComposition = 24;
    }

    /// <summary>IDXGIKeyedMutex（继承 IDXGIDeviceSubObject，dxgi.h）。</summary>
    internal static class DxgiKeyedMutex
    {
        public const int GetDevice = 7;
        public const int AcquireSync = 8;
        public const int ReleaseSync = 9;
    }

    /// <summary>ID3DBlob。</summary>
    internal static class Blob
    {
        public const int GetBufferPointer = 3;
        public const int GetBufferSize = 4;
    }

    /// <summary>ID3D11Asynchronous / ID3D11Query。</summary>
    internal static class Async
    {
        public const int GetDataSize = 7;
    }

    /// <summary>IDCompositionDevice（dcomp.h，继承 IUnknown）。</summary>
    internal static class DCompDevice
    {
        public const int Commit = 3;
        public const int CreateTargetForHwnd = 6;
        public const int CreateVisual = 7;
    }

    /// <summary>IDCompositionTarget（dcomp.h，继承 IUnknown）。</summary>
    internal static class DCompTarget
    {
        public const int SetRoot = 3;
    }

    /// <summary>IDCompositionVisual（dcomp.h，继承 IUnknown）。</summary>
    internal static class DCompVisual
    {
        public const int SetContent = 15;
    }
}
