using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.D3D11.Interop;

namespace AwAUI.Rhi.D3D11;

/// <summary>
/// Direct3D 11 实现的 <see cref="GpuDevice"/>：硬件设备（失败时回退 WARP）、一个立即上下文、
/// 运行时编译的 HLSL 固定管线与 DXGI 翻转模型交换链。
/// 只能在 Windows 上使用；用 <see cref="IsSupported"/> 或 <see cref="TryCreate"/> 探测。
/// <para>
/// 线程模型与 Metal 参考实现相同：一个设备同一时间只被一个渲染线程使用。
/// 命令在录制时直接进入立即上下文（D3D11 的队列本身是异步的）；<see cref="GpuCommandList.Submit"/> 结束时间戳查询、
/// 呈现交换链并返回一个可用 <see cref="GpuSubmission.Wait"/> 等待的句柄。
/// </para>
/// </summary>
public sealed unsafe class D3D11Device : GpuDevice
{
    /// <summary>同时在 GPU 上执行的命令列表上限；超出时 <see cref="BeginCommands"/> 等待最早的一个。</summary>
    public const int MaxFramesInFlight = 3;

    const int UploadChunkSize = 512 << 10;

    /// <summary>复用池中空闲上传块的总字节数上限；超过稳态水位且长期空闲的大块会自动释放。</summary>
    internal const long MaxFreeUploadBytes = 12L << 20;
    const long IdleFreeUploadBytes = 4L << 20;
    const long UploadChunkIdleFrames = 60;
    long _uploadSeq;

    static readonly ExternalGpuHandleKind[] s_interopHandleKinds =
        { ExternalGpuHandleKind.DxgiNtHandle, ExternalGpuHandleKind.DxgiGlobalHandle };
    static readonly ExternalGpuSyncKind[] s_interopSyncKinds =
        { ExternalGpuSyncKind.DxgiKeyedMutex, ExternalGpuSyncKind.ImplicitSameQueue };

    readonly IntPtr _device;
    readonly IntPtr _context;
    readonly IntPtr _factory;
    readonly IntPtr _vertexShader;
    readonly IntPtr _pixelShader;
    readonly IntPtr _pixelFastShader;
    IntPtr _pixelFilterShader;
    // 滤镜着色器可能同时被后台预建与渲染线程请求；释放设备也在此锁内进行
    readonly object _filterShaderLock = new();
    bool _filterShaderPrepared;
    /// <summary>运行后台工作的方式（测试替换为手动执行）。</summary>
    internal Action<Action> RunInBackground = static work => System.Threading.Tasks.Task.Run(work);
    IntPtr _pixelGlassShader;
    IntPtr _pixelLcdShader;
    IntPtr _perspectiveVertexShader;
    IntPtr _perspectivePixelShader;
    IntPtr _triangleMeshVertexShader;
    IntPtr _triangleMeshPixelShader;
    readonly IntPtr _rasterizerState;
    readonly IntPtr[] _blendStates = new IntPtr[4];
    readonly IntPtr[] _samplers = new IntPtr[2];
    readonly IntPtr _uniformBuffer;
    readonly IntPtr _bufferBasesBuffer;
    readonly Queue<D3D11Submission> _inFlight = new Queue<D3D11Submission>();
    int _activeSwapchainCount;
    bool _multithreadProtected;

    /// <summary>
    /// 当前设备生效的在途提交预算：单窗口为 <see cref="MaxFramesInFlight"/>（3），
    /// 打开多个共享同一设备的窗口（例如主窗口 + 独立 DevTools 窗口）时按活跃交换链数扩展（上限 9），
    /// 避免双窗口争抢 3 个槽位导致提前阻塞掉帧（#291）。
    /// </summary>
    internal int EffectiveMaxFramesInFlight => MaxFramesInFlight * Math.Clamp(_activeSwapchainCount, 1, 3);

    internal void RegisterSwapchain() => _activeSwapchainCount++;

    internal void UnregisterSwapchain()
    {
        if (_activeSwapchainCount > 0) _activeSwapchainCount--;
    }
    readonly List<UploadChunk> _freeChunks = new List<UploadChunk>();
    readonly List<StagingEntry> _freeStagingTextures = new List<StagingEntry>();
    readonly Stack<IntPtr> _freeEventQueries = new Stack<IntPtr>(MaxFramesInFlight + 1);
    readonly Stack<(IntPtr Disjoint, IntPtr Start, IntPtr End)> _freeTimestampQueries = new Stack<(IntPtr, IntPtr, IntPtr)>(MaxFramesInFlight + 1);
    D3D11RenderPass? _reusablePass;
    long _freeChunkBytes;
    long _freeStagingBytes;

    const int MaxFreeStagingTextures = 8;
    const long MaxFreeStagingBytes = 16L << 20;

    readonly struct StagingEntry
    {
        public StagingEntry(IntPtr texture, int width, int height, int dxgiFormat, long bytes)
        {
            Texture = texture;
            Width = width;
            Height = height;
            DxgiFormat = dxgiFormat;
            Bytes = bytes;
        }
        public readonly IntPtr Texture;
        public readonly int Width;
        public readonly int Height;
        public readonly int DxgiFormat;
        public readonly long Bytes;
    }
    readonly string _name;
    readonly byte[] _adapterLuid;
    readonly GpuCapabilities _capabilities;
    bool _disposed;
    bool _lostNotified;

    internal D3D11Device(IntPtr device, IntPtr context, IntPtr factory, string name, byte[] adapterLuid)
    {
        _device = device;
        _context = context;
        _factory = factory;
        _name = name;
        _adapterLuid = adapterLuid;
        try
        {
            _vertexShader = CreateShaderFromBytecode(device, D3D11Shaders.QuadVertexBytecode, D3D11Shaders.VertexProfile, vertex: true);
            _pixelShader = CreateShaderFromBytecode(device, D3D11Shaders.QuadFragmentBytecode, D3D11Shaders.FragmentProfile, vertex: false);
            _pixelFastShader = CreateShaderFromBytecode(device, D3D11Shaders.QuadFastFragmentBytecode, D3D11Shaders.FragmentProfile, vertex: false);
            // 滤镜与 3D 透视着色器按需惰性创建，减少冷启动期驱动 DXBC→ISA 编译开销。

            var blendReplace = D3D11Mappings.CreateBlendDesc(GpuBlendState.Replace);
            var blendOver = D3D11Mappings.CreateBlendDesc(GpuBlendState.PremultipliedOver);
            var blendMax = D3D11Mappings.CreateBlendDesc(GpuBlendState.Max);
            var blendLcd = D3D11Mappings.CreateBlendDesc(GpuBlendState.LcdDualSource);
            _blendStates[(int)GpuBlendState.Replace] = CreateBlendState(&blendReplace);
            _blendStates[(int)GpuBlendState.PremultipliedOver] = CreateBlendState(&blendOver);
            _blendStates[(int)GpuBlendState.Max] = CreateBlendState(&blendMax);
            _blendStates[(int)GpuBlendState.LcdDualSource] = CreateBlendState(&blendLcd);

            var rasterizer = D3D11Mappings.CreateRasterizerDesc();
            Check(Com.CreateRasterizerState(device, &rasterizer, out _rasterizerState), "create the rasterizer state");

            for (int i = 0; i < _samplers.Length; i++)
            {
                var sampler = D3D11Mappings.CreateSamplerDesc((GpuSamplerFilter)i);
                Check(Com.CreateSamplerState(device, &sampler, out _samplers[i]), "create a sampler state");
            }

            _uniformBuffer = CreateDynamicConstantBuffer(4096);
            _bufferBasesBuffer = CreateDynamicConstantBuffer(16);
            _capabilities = new GpuCapabilities(
                maxTextureSize: 16384,
                supportsGpuTimestamps: true,
                supportsFusedFilterLayer: true,
                supportsSpecializedPipelines: true,
                supportsPerspectiveQuad: true,
                supportsCapsuleQuad: true,
                supportsMaxBlend: true)
            {
                SupportsDualSourceBlend = true,
                SupportsTriangleMesh = true,
            };
        }
        catch
        {
            ReleaseState();
            throw;
        }
    }

    /// <summary>当前进程能否创建 Direct3D 11 设备（只在 Windows 上）。</summary>
    public static bool IsSupported
    {
        get
        {
            int state = System.Threading.Volatile.Read(ref s_supportedState);
            if (state != 0) return state == 2;
            bool supported = ProbeSupported();
            System.Threading.Volatile.Write(ref s_supportedState, supported ? 2 : 1);
            return supported;
        }
    }

    // 0 = 未探测，1 = 不支持，2 = 支持
    static int s_supportedState;

    static bool ProbeSupported()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;
        try
        {
            var created = TryCreateDevice(D3D11Constants.DriverTypeHardware);
            if (created.Device == IntPtr.Zero) created = TryCreateDevice(D3D11Constants.DriverTypeWarp);
            if (created.Device == IntPtr.Zero) return false;
            Com.Release(created.Context);
            Com.Release(created.Device);
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch (BadImageFormatException) { return false; }
    }

    /// <summary>创建设备（硬件优先，失败回退 WARP）。不支持时抛出 <see cref="PlatformNotSupportedException"/>。</summary>
    public static D3D11Device Create() =>
        CreateCore(D3D11Constants.DriverTypeHardware, allowWarpFallback: true);

    /// <summary>用指定的 <c>D3D11_DRIVER_TYPE</c> 创建设备（不回退；测试用来强制 WARP）。</summary>
    internal static D3D11Device CreateWithDriver(int driverType) =>
        CreateCore(driverType, allowWarpFallback: false);

    static D3D11Device CreateCore(int driverType, bool allowWarpFallback)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            throw new PlatformNotSupportedException("Direct3D 11 is only available on Windows.");

        var created = TryCreateDevice(driverType);
        bool warp = driverType == D3D11Constants.DriverTypeWarp;
        if (created.Device == IntPtr.Zero && allowWarpFallback)
        {
            created = TryCreateDevice(D3D11Constants.DriverTypeWarp);
            warp = true;
        }
        if (created.Device == IntPtr.Zero)
            throw new GpuException($"D3D11CreateDevice failed for driver type {driverType}" +
                (allowWarpFallback ? " and the WARP driver." : "."));

        IntPtr factory = IntPtr.Zero;
        try
        {
            string name = GetAdapterInfo(ref factory, created.Device, warp, out byte[] adapterLuid);
            return new D3D11Device(created.Device, created.Context, factory, name, adapterLuid);
        }
        catch
        {
            Com.Release(factory);
            Com.Release(created.Context);
            Com.Release(created.Device);
            throw;
        }
    }

    /// <summary>尝试创建设备；不支持 Direct3D 11 时返回 null。单次调用 <c>D3D11CreateDevice</c>，不再先探测再重建。</summary>
    public static D3D11Device? TryCreate()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return null;
        if (System.Threading.Volatile.Read(ref s_supportedState) == 1) return null;
        try
        {
            var device = Create();
            System.Threading.Volatile.Write(ref s_supportedState, 2);
            return device;
        }
        catch (GpuException)
        {
            System.Threading.Volatile.Write(ref s_supportedState, 1);
            return null;
        }
        catch (PlatformNotSupportedException)
        {
            System.Threading.Volatile.Write(ref s_supportedState, 1);
            return null;
        }
        catch (DllNotFoundException)
        {
            System.Threading.Volatile.Write(ref s_supportedState, 1);
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            System.Threading.Volatile.Write(ref s_supportedState, 1);
            return null;
        }
        catch (BadImageFormatException)
        {
            System.Threading.Volatile.Write(ref s_supportedState, 1);
            return null;
        }
    }

    readonly struct DeviceCreation
    {
        public DeviceCreation(IntPtr device, IntPtr context, int featureLevel)
        {
            Device = device;
            Context = context;
            FeatureLevel = featureLevel;
        }

        public IntPtr Device { get; }
        public IntPtr Context { get; }
        public int FeatureLevel { get; }
    }

    static DeviceCreation TryCreateDevice(int driverType)
    {
        int* levels = stackalloc int[1];
        levels[0] = D3D11Constants.FeatureLevel11_0;
        int hr = D3D11Native.D3D11CreateDevice(
            IntPtr.Zero, driverType, IntPtr.Zero, D3D11Constants.CreateDeviceBgraSupport,
            levels, 1, D3D11Constants.SDKVersion,
            out IntPtr device, out int featureLevel, out IntPtr context);
        if (hr < 0 || device == IntPtr.Zero || context == IntPtr.Zero)
        {
            Com.Release(context);
            Com.Release(device);
            return default;
        }
        return new DeviceCreation(device, context, featureLevel);
    }

    /// <summary>
    /// 通过 IDXGIDevice → IDXGIAdapter → GetParent 取得 IDXGIFactory2（交换链创建需要工厂），
    /// 顺便读取适配器描述与 8 字节 LUID（诊断与外部 GPU 互操作）。
    /// </summary>
    static string GetAdapterInfo(ref IntPtr factory, IntPtr device, bool warp, out byte[] adapterLuid)
    {
        adapterLuid = Array.Empty<byte>();
        Guid iidDevice = D3D11Iids.IdxgiDevice;
        if (Com.QueryInterface(device, ref iidDevice, out IntPtr dxgiDevice) < 0 || dxgiDevice == IntPtr.Zero)
            throw new GpuException("The D3D11 device does not expose IDXGIDevice; a DXGI swapchain cannot be created.");

        string name = warp ? "D3D11 WARP" : "D3D11";
        try
        {
            if (Com.DxgiGetAdapter(dxgiDevice, out IntPtr adapter) >= 0 && adapter != IntPtr.Zero)
            {
                try
                {
                    var desc = default(DxgiAdapterDesc);
                    if (Com.DxgiAdapterGetDesc(adapter, &desc) >= 0)
                    {
                        char* descriptionPtr = desc.Description;
                        string description = new string(descriptionPtr);
                        if (!string.IsNullOrEmpty(description)) name = description;
                        adapterLuid = D3D11Mappings.EncodeAdapterLuid(desc.AdapterLuidLow, desc.AdapterLuidHigh);
                    }

                    Guid iidFactory = D3D11Iids.IdxgiFactory2;
                    if (Com.GetParent(adapter, ref iidFactory, out factory) < 0 || factory == IntPtr.Zero)
                        throw new GpuException("The DXGI adapter does not expose IDXGIFactory2 (Windows 8 or newer is required).");
                }
                finally
                {
                    Com.Release(adapter);
                }
            }
            else
            {
                throw new GpuException("Could not get the DXGI adapter from the D3D11 device.");
            }
        }
        finally
        {
            Com.Release(dxgiDevice);
        }
        return name;
    }

    public override string Name => _name;
    public override string Api => "Direct3D 11";
    public override GpuCapabilities Capabilities => _capabilities;

    /// <summary>ID3D11Device* 指针（给需要直接调用 D3D11 的代码）。</summary>
    public IntPtr Handle => _device;

    internal IntPtr Context => _context;
    internal IntPtr Factory => _factory;
    internal IntPtr VertexShader => _vertexShader;
    internal IntPtr PixelShader => _pixelShader;
    internal IntPtr PixelFastShader => _pixelFastShader;
    internal IntPtr PixelFilterShader
    {
        get
        {
            lock (_filterShaderLock)
            {
                if (_pixelFilterShader == IntPtr.Zero)
                    _pixelFilterShader = CreateShaderFromBytecode(_device, D3D11Shaders.QuadFilterFragmentBytecode, D3D11Shaders.FragmentProfile, vertex: false);
                return _pixelFilterShader;
            }
        }
    }

    /// <summary>滤镜着色器是否已经创建（测试用）。</summary>
    internal bool HasFilterShader
    {
        get { lock (_filterShaderLock) return _pixelFilterShader != IntPtr.Zero; }
    }

    /// <summary>
    /// 首帧呈现之后在后台创建滤镜着色器。驱动在创建时才开始编译 ISA：若等到第一次画模糊才创建，
    /// 随后的 Present 会一直等到编译结束（NVIDIA 上约 30 ms），界面线程因此卡住一次。
    /// 放在首帧之后，不与冷启动争用驱动的编译线程。ID3D11Device 的创建方法可在任意线程调用。
    /// </summary>
    internal void PrepareFilterShader()
    {
        if (_filterShaderPrepared) return;
        _filterShaderPrepared = true;
        RunInBackground(() =>
        {
            lock (_filterShaderLock)
            {
                if (_disposed || _lostNotified) return;
                try { _ = PixelFilterShader; }
                catch (GpuException) { } // 真正用到时会再试，并按原有路径报告
            }
        });
    }
    internal IntPtr PixelGlassShader
    {
        get
        {
            // Only applications that draw glass pay for loading D3DCompiler and compiling the shader.
            if (_pixelGlassShader == IntPtr.Zero)
                _pixelGlassShader = CompileEntryShader(_device, D3D11Shaders.GlassSource, D3D11Shaders.GlassFragmentFunction, "liquid glass");
            return _pixelGlassShader;
        }
    }
    internal IntPtr PixelLcdShader
    {
        get
        {
            // Only windows that enable ClearType LCD text pay for compiling the dual-source pixel shader.
            if (_pixelLcdShader == IntPtr.Zero)
                _pixelLcdShader = CompileEntryShader(_device, D3D11Shaders.LcdSource, D3D11Shaders.LcdFragmentFunction, "LCD text");
            return _pixelLcdShader;
        }
    }
    internal IntPtr PerspectiveVertexShader
    {
        get
        {
            if (_perspectiveVertexShader == IntPtr.Zero)
                _perspectiveVertexShader = CreateShaderFromBytecode(_device, D3D11Shaders.PerspectiveQuadVertexBytecode, D3D11Shaders.VertexProfile, vertex: true);
            return _perspectiveVertexShader;
        }
    }
    internal IntPtr PerspectivePixelShader
    {
        get
        {
            if (_perspectivePixelShader == IntPtr.Zero)
                _perspectivePixelShader = CreateShaderFromBytecode(_device, D3D11Shaders.PerspectiveQuadFragmentBytecode, D3D11Shaders.FragmentProfile, vertex: false);
            return _perspectivePixelShader;
        }
    }
    internal IntPtr TriangleMeshVertexShader
    {
        get
        {
            if (_triangleMeshVertexShader == IntPtr.Zero)
                _triangleMeshVertexShader = CompileEntryShader(_device, D3D11Shaders.TriangleMeshSource, D3D11Shaders.TriangleMeshVertexFunction, "triangle mesh vertex", vertex: true);
            return _triangleMeshVertexShader;
        }
    }
    internal IntPtr TriangleMeshPixelShader
    {
        get
        {
            if (_triangleMeshPixelShader == IntPtr.Zero)
                _triangleMeshPixelShader = CompileEntryShader(_device, D3D11Shaders.TriangleMeshSource, D3D11Shaders.TriangleMeshFragmentFunction, "triangle mesh pixel", vertex: false);
            return _triangleMeshPixelShader;
        }
    }
    internal IntPtr RasterizerState => _rasterizerState;
    internal IntPtr UniformBuffer => _uniformBuffer;
    internal IntPtr BufferBasesBuffer => _bufferBasesBuffer;

    internal IntPtr BlendState(GpuBlendState state)
    {
        int index = (int)state;
        if ((uint)index >= (uint)_blendStates.Length) throw new ArgumentOutOfRangeException(nameof(state));
        return _blendStates[index];
    }

    internal IntPtr Sampler(GpuSamplerFilter filter)
    {
        int index = (int)filter;
        if ((uint)index >= (uint)_samplers.Length) throw new ArgumentOutOfRangeException(nameof(filter));
        return _samplers[index];
    }

    public override GpuDeviceInteropInfo? GetInteropInfo()
    {
        if (_disposed) return null;
        EnsureMultithreadProtected();
        return new GpuDeviceInteropInfo(
            supportedHandleKinds: s_interopHandleKinds,
            supportedSyncKinds: s_interopSyncKinds,
            adapterLuid: _adapterLuid,
            nativeDeviceHandle: _device);
    }

    /// <summary>
    /// 当外部渲染器（如 3D 控件或视频解码器）请求本机 D3D11 设备句柄或导入共享纹理时，
    /// 通过 <c>ID3D10Multithread::SetMultithreadProtected(TRUE)</c> 开启设备/上下文多线程保护（#290）。
    /// </summary>
    void EnsureMultithreadProtected()
    {
        if (_multithreadProtected || _disposed || _device == IntPtr.Zero) return;
        _multithreadProtected = true;
        Guid iidMultithread = D3D11Iids.Id3D10Multithread;
        IntPtr mt = IntPtr.Zero;
        int hr = Com.QueryInterface(_device, ref iidMultithread, out mt);
        if ((hr < 0 || mt == IntPtr.Zero) && _context != IntPtr.Zero)
            hr = Com.QueryInterface(_context, ref iidMultithread, out mt);
        if (hr >= 0 && mt != IntPtr.Zero)
        {
            try { _ = Com.SetMultithreadProtected(mt, true); }
            finally { Com.Release(mt); }
        }
    }

    public override GpuTexture ImportExternalTexture(in ExternalGpuTextureDesc desc)
    {
        ThrowIfDisposed();
        EnsureMultithreadProtected();
        if (desc.HandleKind != ExternalGpuHandleKind.DxgiNtHandle
            && desc.HandleKind != ExternalGpuHandleKind.DxgiGlobalHandle)
        {
            throw new GpuInteropException($"Direct3D 11 backend does not support external texture handle kind '{desc.HandleKind}'.");
        }
        if (desc.Handle == 0)
            throw new GpuInteropException("External DXGI shared handle must be non-zero.");
        int max = _capabilities.MaxTextureSize;
        if (desc.Width <= 0 || desc.Height <= 0 || desc.Width > max || desc.Height > max)
            throw new GpuInteropException($"External texture size {desc.Width}x{desc.Height} is invalid or exceeds device limit {max}.");

        GpuTextureFormat format = D3D11Mappings.ToGpuTextureFormat(desc.Format);
        Guid iidTex2D = D3D11Iids.Id3D11Texture2D;
        IntPtr texture;

        if (desc.HandleKind == ExternalGpuHandleKind.DxgiNtHandle)
        {
            Guid iidDevice1 = D3D11Iids.Id3D11Device1;
            int qiHr = Com.QueryInterface(_device, ref iidDevice1, out IntPtr device1);
            if (qiHr < 0 || device1 == IntPtr.Zero)
                throw new GpuInteropException($"The D3D11 device does not expose ID3D11Device1 for OpenSharedResource1 (HRESULT 0x{qiHr:X8}).");
            try
            {
                int openHr = Com.OpenSharedResource1(device1, (IntPtr)desc.Handle, ref iidTex2D, out texture);
                if (openHr < 0 || texture == IntPtr.Zero)
                    throw new GpuInteropException($"ID3D11Device1::OpenSharedResource1 failed (HRESULT 0x{openHr:X8}).");
            }
            finally
            {
                Com.Release(device1);
            }
        }
        else
        {
            int openHr = Com.OpenSharedResource(_device, (IntPtr)desc.Handle, ref iidTex2D, out texture);
            if (openHr < 0 || texture == IntPtr.Zero)
                throw new GpuInteropException($"ID3D11Device::OpenSharedResource failed (HRESULT 0x{openHr:X8}).");
        }

        IntPtr srv = IntPtr.Zero;
        IntPtr keyedMutex = IntPtr.Zero;
        int physicalFormat = D3D11Mappings.ToPhysicalDxgiFormat(format);
        try
        {
            // #290：外部 3D/媒体引擎常以 _TYPELESS DXGI 格式创建共享纹理（如 B8G8R8A8_TYPELESS），
            // 传 pDesc=null 会以 E_INVALIDARG 失败迫使调用方降级软渲染；先用显式 Texture2D SRV 描述创建，失败再回退 null。
            var srvDesc = new D3D11ShaderResourceViewDesc
            {
                Format = physicalFormat,
                ViewDimension = D3D11Constants.SrvDimensionTexture2D,
                MostDetailedMip = 0,
                MipLevels = uint.MaxValue,
            };
            int srvHr = Com.CreateShaderResourceView(_device, texture, &srvDesc, out srv);
            if (srvHr < 0 || srv == IntPtr.Zero)
                srvHr = Com.CreateShaderResourceView(_device, texture, null, out srv);
            if (srvHr < 0 || srv == IntPtr.Zero)
                throw new GpuInteropException($"Could not create a shader resource view for the imported shared texture (HRESULT 0x{srvHr:X8}).");

            Guid iidKeyedMutex = D3D11Iids.IdxgiKeyedMutex;
            if (Com.QueryInterface(texture, ref iidKeyedMutex, out IntPtr km) >= 0)
                keyedMutex = km;
        }
        catch
        {
            Com.Release(keyedMutex);
            Com.Release(srv);
            Com.Release(texture);
            throw;
        }

        IntPtr ownedNtHandle = desc.OwnsHandle && desc.HandleKind == ExternalGpuHandleKind.DxgiNtHandle
            ? (IntPtr)desc.Handle
            : IntPtr.Zero;
        return new D3D11Texture(
            texture, srv, IntPtr.Zero, desc.Width, desc.Height, format,
            physicalFormat, GpuTextureUsage.Sampled,
            keyedMutex, ownedNtHandle);
    }

    public override GpuTexture CreateTexture(in GpuTextureDesc desc)
    {
        ThrowIfDisposed();
        int max = _capabilities.MaxTextureSize;
        if (desc.Width > max || desc.Height > max)
            throw new ArgumentOutOfRangeException(nameof(desc), $"Texture size {desc.Width}x{desc.Height} exceeds the device limit {max}.");

        uint bind = 0;
        if ((desc.Usage & GpuTextureUsage.Sampled) != 0) bind |= D3D11Constants.BindShaderResource;
        if ((desc.Usage & GpuTextureUsage.RenderTarget) != 0) bind |= D3D11Constants.BindRenderTarget;

        var textureDesc = new D3D11Texture2DDesc
        {
            Width = (uint)desc.Width,
            Height = (uint)desc.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Mappings.ToPhysicalDxgiFormat(desc.Format),
            SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Constants.UsageDefault,
            BindFlags = bind,
            CPUAccessFlags = 0,
            MiscFlags = 0,
        };

        Check(Com.CreateTexture2D(_device, &textureDesc, null, out IntPtr handle),
            $"create a {desc.Width}x{desc.Height} {desc.Format} texture");
        IntPtr srv = IntPtr.Zero, rtv = IntPtr.Zero;
        try
        {
            if ((desc.Usage & GpuTextureUsage.Sampled) != 0)
            {
                // 完整资源视图（纹理以具体格式创建，null 描述即该格式的 SRV）。
                Check(Com.CreateShaderResourceView(_device, handle, null, out srv), "create a texture shader resource view");
            }
            if ((desc.Usage & GpuTextureUsage.RenderTarget) != 0)
                Check(Com.CreateRenderTargetView(_device, handle, IntPtr.Zero, out rtv), "create a texture render target view");
        }
        catch
        {
            Com.Release(rtv);
            Com.Release(srv);
            Com.Release(handle);
            throw;
        }
        return new D3D11Texture(handle, srv, rtv, desc.Width, desc.Height, desc.Format,
            D3D11Mappings.ToPhysicalDxgiFormat(desc.Format), desc.Usage);
    }

    public override GpuSwapchain CreateSwapchain(NativeSurface surface)
    {
        ThrowIfDisposed();
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        var window = surface.GetFeature<IWin32WindowSurface>()
                     ?? throw new NotSupportedException("The D3D11 device requires a surface that provides IWin32WindowSurface (HWND).");
        if (window.Hwnd == IntPtr.Zero)
            throw new NotSupportedException("The window handle is not available.");
        return new D3D11Swapchain(this, window, surface.Size);
    }

    public override GpuCommandList BeginCommands()
    {
        ThrowIfDisposed();
        Recycle(block: false);
        int limit = EffectiveMaxFramesInFlight;
        while (_inFlight.Count >= limit) Recycle(block: true);
        return new D3D11CommandList(this);
    }

    public override void WaitIdle()
    {
        while (_inFlight.Count > 0) Recycle(block: true);
    }

    /// <summary>
    /// 见 <see cref="GpuDevice.TrimMemory"/>。<paramref name="aggressive"/> 时还会请求驱动归还它为后续分配保留的内存
    /// （<c>IDXGIDevice3::Trim</c>）：仅 Release 纹理时，用户态驱动会继续持有这部分内存，进程占用不会下降。
    /// 因此应在释放纹理之后调用。
    /// </summary>
    public override void TrimMemory(bool aggressive = false)
    {
        if (_disposed || _lostNotified) return;
        if (!aggressive)
        {
            Recycle(block: false);
            return;
        }

        WaitIdle();
        // 等待期间可能发现设备丢失，订阅方会按丢失处理。
        if (_disposed || _lostNotified) return;
        ReleaseIdleResources();

        // 命令直接录制在立即上下文里，录制中途 ClearState 会清掉后续绘制依赖的绑定。
        if (RecordingCommandLists > 0) return;
        // 上下文仍绑定着上一帧的资源，解绑并 Flush 后它们才会真正销毁，Trim 才能归还其内存。
        UnbindContextState();
        FlushContext();
        TrimDriverMemory();
    }

    /// <summary>尚未提交或弃置的命令列表数。</summary>
    internal int RecordingCommandLists { get; set; }

    /// <summary>调用 <c>IDXGIDevice3::Trim</c>；Windows 8.1 之前没有该接口，直接跳过。</summary>
    void TrimDriverMemory()
    {
        Guid iid = D3D11Iids.IdxgiDevice3;
        if (Com.QueryInterface(_device, ref iid, out IntPtr dxgiDevice) < 0 || dxgiDevice == IntPtr.Zero) return;
        Com.DxgiTrim(dxgiDevice);
        Com.Release(dxgiDevice);
    }

    /// <summary>释放复用池中的上传块、回读纹理与查询。</summary>
    void ReleaseIdleResources()
    {
        foreach (var chunk in _freeChunks) ReleaseChunk(chunk);
        _freeChunks.Clear();
        _freeChunkBytes = 0;
        for (int i = 0; i < _freeStagingTextures.Count; i++)
            Com.Release(_freeStagingTextures[i].Texture);
        _freeStagingTextures.Clear();
        _freeStagingBytes = 0;
        while (_freeEventQueries.Count > 0) Com.Release(_freeEventQueries.Pop());
        while (_freeTimestampQueries.Count > 0)
        {
            var q = _freeTimestampQueries.Pop();
            Com.Release(q.Disjoint);
            Com.Release(q.Start);
            Com.Release(q.End);
        }
    }

    /// <summary>回收已完成提交的上传块；<paramref name="block"/> 时至少等待最早的一个完成。</summary>
    void Recycle(bool block)
    {
        while (_inFlight.Count > 0)
        {
            var submission = _inFlight.Peek();
            if (!submission.IsCompleted)
            {
                if (!block) return;
                submission.WaitNoThrow();
                block = false;
                if (!submission.IsCompleted) return;
            }
            _inFlight.Dequeue();
            foreach (var chunk in submission.TakeChunks()) ReturnChunk(chunk);
            if (submission.DeviceLost) NotifyDeviceLost("the Direct3D 11 device was removed");
        }
    }

    internal void Track(D3D11Submission submission) => _inFlight.Enqueue(submission);

    /// <summary>提交时观察到设备移除或 GPU 失败：通知上层重建资源（与 Metal 的 DeviceLost 相同路径）。</summary>
    internal void NotifyDeviceLost(string reason)
    {
        GC.KeepAlive(reason);
        if (_lostNotified || _disposed) return;
        _lostNotified = true;
        OnDeviceLost();
    }

    /// <summary>
    /// 模拟设备丢失：触发 <see cref="GpuDevice.DeviceLost"/>，与真实设备移除的路径相同（测试与诊断用）。
    /// 设备本身仍可用，只是订阅方会按丢失处理。
    /// </summary>
    internal void SimulateDeviceLoss() => NotifyDeviceLost("simulated device loss");

    /// <summary>ID3D11Device::GetDeviceRemovedReason 的返回值；0 表示设备正常。</summary>
    internal int GetDeviceRemovedReason()
    {
        try
        {
            return _lostNotified ? D3D11Constants.DxgiErrorDeviceRemoved : Com.GetDeviceRemovedReason(_device);
        }
        catch (Exception)
        {
            return D3D11Constants.DxgiErrorDeviceRemoved;
        }
    }

    internal bool IsLost => _lostNotified;

    internal bool IsDisposed => _disposed;

    internal int InFlightCount => _inFlight.Count;

    /// <summary>
    /// 解除立即上下文上的输出合并渲染目标/深度模板与全部管线绑定（<c>OMSetRenderTargets(0, null, null)</c> + <c>ClearState</c>）。
    /// 必须在释放交换链后备缓冲 RTV 与调用 <c>ResizeBuffers</c> 之前执行。
    /// </summary>
    internal void UnbindContextState()
    {
        if (_disposed || _context == IntPtr.Zero) return;
        Com.OMSetRenderTargets(_context, 0, null, IntPtr.Zero);
        Com.ClearState(_context);
    }

    /// <summary>
    /// 刷新立即上下文（<c>ID3D11DeviceContext::Flush</c>），强制 D3D11 执行延迟销毁队列，
    /// 确保已 Release 的后备缓冲与 RTV 内部引用在 <c>IDXGISwapChain::ResizeBuffers</c> 之前彻底清零。
    /// </summary>
    internal void FlushContext()
    {
        if (_disposed || _context == IntPtr.Zero) return;
        Com.Flush(_context);
    }

    internal bool RentEventQuery(out IntPtr query)
    {
        if (_freeEventQueries.Count > 0)
        {
            query = _freeEventQueries.Pop();
            return true;
        }
        return CreateQuery(D3D11Constants.QueryEvent, out query);
    }

    internal void ReturnEventQuery(IntPtr query)
    {
        if (query == IntPtr.Zero) return;
        if (_disposed || _freeEventQueries.Count >= MaxFramesInFlight + 2)
        {
            Com.Release(query);
            return;
        }
        _freeEventQueries.Push(query);
    }

    internal bool RentTimestampQueries(out IntPtr disjoint, out IntPtr start, out IntPtr end)
    {
        if (_freeTimestampQueries.Count > 0)
        {
            var set = _freeTimestampQueries.Pop();
            disjoint = set.Disjoint;
            start = set.Start;
            end = set.End;
            return true;
        }
        disjoint = start = end = IntPtr.Zero;
        if (CreateQuery(D3D11Constants.QueryTimestampDisjoint, out disjoint)
            && CreateQuery(D3D11Constants.QueryTimestamp, out start)
            && CreateQuery(D3D11Constants.QueryTimestamp, out end))
            return true;
        Com.Release(disjoint);
        Com.Release(start);
        Com.Release(end);
        disjoint = start = end = IntPtr.Zero;
        return false;
    }

    internal void ReturnTimestampQueries(IntPtr disjoint, IntPtr start, IntPtr end)
    {
        if (disjoint == IntPtr.Zero && start == IntPtr.Zero && end == IntPtr.Zero) return;
        if (_disposed || disjoint == IntPtr.Zero || start == IntPtr.Zero || end == IntPtr.Zero
            || _freeTimestampQueries.Count >= MaxFramesInFlight + 2)
        {
            Com.Release(disjoint);
            Com.Release(start);
            Com.Release(end);
            return;
        }
        _freeTimestampQueries.Push((disjoint, start, end));
    }

    internal D3D11RenderPass RentRenderPass(D3D11CommandList owner, D3D11Texture target)
    {
        var pass = _reusablePass;
        if (pass is not null)
        {
            _reusablePass = null;
            pass.Reset(owner, target);
            return pass;
        }
        return new D3D11RenderPass(owner, this, target);
    }

    internal void ReturnRenderPass(D3D11RenderPass pass)
    {
        if (!_disposed && _reusablePass is null) _reusablePass = pass;
    }

    internal bool CreateQuery(int type, out IntPtr query)
    {
        var desc = new D3D11QueryDesc { Query = type, MiscFlags = 0 };
        int hr = Com.CreateQuery(_device, &desc, out query);
        if (hr < 0) query = IntPtr.Zero;
        return hr >= 0;
    }

    internal UploadChunk RentChunk(int minSize)
    {
        long seq = ++_uploadSeq;
        int best = -1;
        int maxReuse = minSize <= UploadChunkSize ? UploadChunkSize * 2 : int.MaxValue;
        for (int i = 0; i < _freeChunks.Count; i++)
        {
            int size = _freeChunks[i].Size;
            if (size >= minSize && size <= maxReuse && (best < 0 || size < _freeChunks[best].Size)) best = i;
        }
        if (best >= 0)
        {
            var chunk = _freeChunks[best];
            _freeChunks[best] = _freeChunks[_freeChunks.Count - 1];
            _freeChunks.RemoveAt(_freeChunks.Count - 1);
            _freeChunkBytes -= chunk.Size;
            chunk.LastUsedSeq = seq;
            return chunk;
        }

        int alloc = Math.Max(UploadChunkSize, D3D11Mappings.AlignUp(minSize, 4096));
        var desc = new D3D11BufferDesc
        {
            ByteWidth = (uint)alloc,
            Usage = D3D11Constants.UsageDynamic,
            BindFlags = D3D11Constants.BindShaderResource,
            CPUAccessFlags = D3D11Constants.CpuAccessWrite,
            MiscFlags = 0,
            StructureByteStride = 0,
        };
        Check(Com.CreateBuffer(_device, &desc, null, out IntPtr buffer), $"allocate a {alloc}-byte upload buffer");

        // Buffer<float4> 视图：上传块大小总是 4096 的倍数，因此 NumElements = size / 16 是整数。
        var srvDesc = new D3D11ShaderResourceViewDesc
        {
            Format = D3D11Constants.DxgiFormatR32G32B32A32Float,
            ViewDimension = D3D11Constants.SrvDimensionBuffer,
            FirstElement = 0,
            NumElements = (uint)(alloc / 16),
        };
        IntPtr srv;
        int hr = Com.CreateShaderResourceView(_device, buffer, &srvDesc, out srv);
        if (hr < 0)
        {
            Com.Release(buffer);
            throw new GpuException($"Could not create the shader resource view for a {alloc}-byte upload buffer (HRESULT 0x{hr:X8}).");
        }

        UploadChunkCount++;
        UploadChunkBytes += alloc;
        return new UploadChunk(buffer, srv, alloc) { LastUsedSeq = seq };
    }

    internal void ReturnChunkIfUnused(UploadChunk chunk) => ReturnChunk(chunk);

    void ReturnChunk(UploadChunk chunk)
    {
        chunk.Used = 0;
        chunk.LastUsedSeq = _uploadSeq;
        _freeChunks.Add(chunk);
        _freeChunkBytes += chunk.Size;
        while (_freeChunkBytes > MaxFreeUploadBytes && _freeChunks.Count > 0)
        {
            int largest = 0;
            for (int i = 1; i < _freeChunks.Count; i++)
                if (_freeChunks[i].Size > _freeChunks[largest].Size) largest = i;
            var c = _freeChunks[largest];
            _freeChunks[largest] = _freeChunks[_freeChunks.Count - 1];
            _freeChunks.RemoveAt(_freeChunks.Count - 1);
            _freeChunkBytes -= c.Size;
            ReleaseChunk(c);
        }
        if (_freeChunkBytes > IdleFreeUploadBytes)
        {
            long cutoff = _uploadSeq - UploadChunkIdleFrames;
            for (int i = _freeChunks.Count - 1; i >= 0 && _freeChunkBytes > IdleFreeUploadBytes; i--)
            {
                if (_freeChunks[i].LastUsedSeq < cutoff)
                {
                    var c = _freeChunks[i];
                    _freeChunks[i] = _freeChunks[_freeChunks.Count - 1];
                    _freeChunks.RemoveAt(_freeChunks.Count - 1);
                    _freeChunkBytes -= c.Size;
                    ReleaseChunk(c);
                }
            }
        }
    }

    void ReleaseChunk(UploadChunk chunk)
    {
        Com.Release(chunk.Srv);
        Com.Release(chunk.Buffer);
        UploadChunkCount--;
        UploadChunkBytes -= chunk.Size;
    }

    /// <summary>当前存在的上传块数（在用 + 空闲，诊断与测试用）。</summary>
    internal int UploadChunkCount { get; private set; }

    /// <summary>当前存在的上传块总字节数（在用 + 空闲）。</summary>
    internal long UploadChunkBytes { get; private set; }

    internal IntPtr CreateStagingTexture(int width, int height, int dxgiFormat)
    {
        var desc = new D3D11Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = dxgiFormat,
            SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Constants.UsageStaging,
            BindFlags = 0,
            CPUAccessFlags = D3D11Constants.CpuAccessRead,
            MiscFlags = 0,
        };
        Check(Com.CreateTexture2D(_device, &desc, null, out IntPtr texture), "create a readback staging texture");
        return texture;
    }

    internal IntPtr RentStagingTexture(int width, int height, int dxgiFormat)
    {
        for (int i = _freeStagingTextures.Count - 1; i >= 0; i--)
        {
            var e = _freeStagingTextures[i];
            if (e.Width == width && e.Height == height && e.DxgiFormat == dxgiFormat)
            {
                _freeStagingTextures.RemoveAt(i);
                _freeStagingBytes -= e.Bytes;
                return e.Texture;
            }
        }
        return CreateStagingTexture(width, height, dxgiFormat);
    }

    internal void ReturnStagingTexture(IntPtr texture, int width, int height, int dxgiFormat)
    {
        if (texture == IntPtr.Zero) return;
        if (_disposed)
        {
            Com.Release(texture);
            return;
        }
        long bpp = dxgiFormat switch
        {
            D3D11Constants.DxgiFormatR8Unorm => 1,
            D3D11Constants.DxgiFormatR16G16B16A16Float => 8,
            _ => 4,
        };
        long bytes = (long)width * height * bpp;
        if (bytes > MaxFreeStagingBytes)
        {
            Com.Release(texture);
            return;
        }
        while (_freeStagingTextures.Count >= MaxFreeStagingTextures || _freeStagingBytes + bytes > MaxFreeStagingBytes)
        {
            if (_freeStagingTextures.Count == 0) break;
            var oldest = _freeStagingTextures[0];
            _freeStagingTextures.RemoveAt(0);
            _freeStagingBytes -= oldest.Bytes;
            Com.Release(oldest.Texture);
        }
        _freeStagingTextures.Add(new StagingEntry(texture, width, height, dxgiFormat, bytes));
        _freeStagingBytes += bytes;
    }

    /// <summary>把一次写入映射到动态常量缓冲（MAP_WRITE_DISCARD），返回的指针在 Unmap 前有效。</summary>
    internal int MapDynamic(IntPtr buffer, out IntPtr data)
    {
        var mapped = default(D3D11MappedSubresource);
        int hr = Com.Map(_context, buffer, 0, D3D11Constants.MapWriteDiscard, 0, &mapped);
        data = hr >= 0 ? mapped.Data : IntPtr.Zero;
        return hr;
    }

    internal void Unmap(IntPtr buffer) => Com.Unmap(_context, buffer, 0);

    IntPtr CreateDynamicConstantBuffer(int size)
    {
        var desc = new D3D11BufferDesc
        {
            ByteWidth = (uint)D3D11Mappings.AlignUp(size, 16),
            Usage = D3D11Constants.UsageDynamic,
            BindFlags = D3D11Constants.BindConstantBuffer,
            CPUAccessFlags = D3D11Constants.CpuAccessWrite,
            MiscFlags = 0,
            StructureByteStride = 0,
        };
        Check(Com.CreateBuffer(_device, &desc, null, out IntPtr buffer), $"create a {size}-byte constant buffer");
        return buffer;
    }

    IntPtr CreateBlendState(D3D11BlendDesc* desc)
    {
        Check(Com.CreateBlendState(_device, desc, out IntPtr state), "create a blend state");
        return state;
    }

    static IntPtr CompileEntryShader(IntPtr device, string extensionSource, string entryFunction, string label, bool vertex = false)
    {
        byte[] source = System.Text.Encoding.UTF8.GetBytes(string.Concat(D3D11Shaders.Source, "\n", extensionSource));
        IntPtr entry = Marshal.StringToHGlobalAnsi(entryFunction);
        IntPtr target = Marshal.StringToHGlobalAnsi(vertex ? D3D11Shaders.VertexProfile : D3D11Shaders.FragmentProfile);
        IntPtr code = IntPtr.Zero, errors = IntPtr.Zero;
        try
        {
            int hr;
            fixed (byte* data = source)
            {
                hr = D3D11Native.D3DCompile(
                    (IntPtr)data, (UIntPtr)source.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    entry, target,
                    D3D11Constants.CompileEnableStrictness | D3D11Constants.CompileOptimizationLevel3,
                    0, out code, out errors);
            }
            if (hr < 0 || code == IntPtr.Zero)
                throw new GpuException($"D3D11 {label} HLSL shader compilation failed: " + ReadBlob(errors));
            IntPtr shader;
            IntPtr bytes = Com.BlobGetBufferPointer(code);
            UIntPtr size = Com.BlobGetBufferSize(code);
            hr = vertex
                ? Com.CreateVertexShader(device, bytes, size, out shader)
                : Com.CreatePixelShader(device, bytes, size, out shader);
            if (hr < 0) throw new GpuException($"Could not create the {label} shader (HRESULT 0x{hr:X8}).");
            return shader;
        }
        finally
        {
            Com.Release(errors);
            Com.Release(code);
            Marshal.FreeHGlobal(target);
            Marshal.FreeHGlobal(entry);
        }
    }

    static string ReadBlob(IntPtr blob)
    {
        if (blob == IntPtr.Zero) return "unknown error";
        try
        {
            return Marshal.PtrToStringAnsi(Com.BlobGetBufferPointer(blob)) ?? "unknown error";
        }
        catch (Exception)
        {
            return "unknown error";
        }
    }

    static IntPtr CreateShaderFromBytecode(IntPtr device, ReadOnlySpan<byte> bytecode, string profile, bool vertex)
    {
        fixed (byte* ptr = bytecode)
        {
            IntPtr shader;
            int hr = vertex
                ? Com.CreateVertexShader(device, (IntPtr)ptr, (UIntPtr)bytecode.Length, out shader)
                : Com.CreatePixelShader(device, (IntPtr)ptr, (UIntPtr)bytecode.Length, out shader);
            if (hr < 0) throw new GpuException($"Could not create the {profile} shader (HRESULT 0x{hr:X8}).");
            return shader;
        }
    }

    static void Check(int hr, string operation)
    {
        if (hr < 0) throw new GpuException($"Could not {operation} (HRESULT 0x{hr:X8}).");
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(D3D11Device));
    }

    void ReleaseState()
    {
        for (int i = 0; i < _blendStates.Length; i++) Com.Release(_blendStates[i]);
        for (int i = 0; i < _samplers.Length; i++) Com.Release(_samplers[i]);
        Com.Release(_rasterizerState);
        Com.Release(_uniformBuffer);
        Com.Release(_bufferBasesBuffer);
        Com.Release(_perspectivePixelShader);
        Com.Release(_perspectiveVertexShader);
        Com.Release(_triangleMeshPixelShader);
        Com.Release(_triangleMeshVertexShader);
        Com.Release(_pixelFilterShader);
        Com.Release(_pixelGlassShader);
        Com.Release(_pixelLcdShader);
        Com.Release(_pixelFastShader);
        Com.Release(_pixelShader);
        Com.Release(_vertexShader);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        WaitIdle();
        UnbindContextState();
        // 等后台预建结束；此后它看到 _disposed 就不再使用设备
        lock (_filterShaderLock) _disposed = true;
        ReleaseIdleResources();
        _reusablePass = null;
        ReleaseState();
        if (_context != IntPtr.Zero) Com.Flush(_context);
        Com.Release(_factory);
        Com.Release(_context);
        Com.Release(_device);
    }
}

/// <summary>上传环中的一块动态缓冲与它的 <c>Buffer&lt;float4&gt;</c> 视图。</summary>
internal sealed class UploadChunk
{
    public UploadChunk(IntPtr buffer, IntPtr srv, int size)
    {
        Buffer = buffer;
        Srv = srv;
        Size = size;
        Wrapper = new D3D11Buffer(buffer, srv, size);
    }

    public IntPtr Buffer { get; }
    public IntPtr Srv { get; }
    public int Size { get; }
    public D3D11Buffer Wrapper { get; }
    public int Used;
    public long LastUsedSeq;
}

/// <summary>上传块对应的 <see cref="GpuBuffer"/>；块由设备的复用池持有并在设备释放时释放。</summary>
internal sealed class D3D11Buffer : GpuBuffer
{
    public D3D11Buffer(IntPtr buffer, IntPtr srv, int size) : base(size)
    {
        Handle = buffer;
        Srv = srv;
    }

    public IntPtr Handle { get; }
    public IntPtr Srv { get; }

    protected override void Release() { }
}

internal sealed class D3D11Texture : GpuTexture
{
    IntPtr _handle;
    IntPtr _srv;
    IntPtr _rtv;
    IntPtr _keyedMutex;
    IntPtr _ownedNtHandle;
    readonly long _backBufferGeneration;

    public D3D11Texture(IntPtr handle, IntPtr srv, IntPtr rtv, int width, int height,
        GpuTextureFormat format, int physicalFormat, GpuTextureUsage usage,
        IntPtr keyedMutex = default, IntPtr ownedNtHandle = default, long backBufferGeneration = 0)
        : base(width, height, format, usage)
    {
        _handle = handle;
        _srv = srv;
        _rtv = rtv;
        _backBufferGeneration = backBufferGeneration;
        PhysicalFormat = physicalFormat;
        _keyedMutex = keyedMutex;
        _ownedNtHandle = ownedNtHandle;
    }

    public IntPtr Handle => _handle;
    public IntPtr Srv => _srv;
    public IntPtr Rtv => _rtv;
    public IntPtr KeyedMutex => _keyedMutex;

    internal IntPtr GetLiveHandle()
    {
        ThrowIfReleased();
        return _handle;
    }

    internal IntPtr GetLiveShaderResourceView()
    {
        ThrowIfReleased();
        return _srv;
    }

    internal IntPtr GetLiveRenderTargetView()
    {
        ThrowIfReleased();
        return _rtv;
    }

    void ThrowIfReleased()
    {
        if (IsDisposed)
            throw new ObjectDisposedException(nameof(D3D11Texture), _backBufferGeneration == 0
                ? $"The D3D11 texture ({Width}x{Height}) has been released."
                : $"The D3D11 swapchain back buffer (generation {_backBufferGeneration}, {Width}x{Height}) has been released.");
    }

    /// <summary>实际 DXGI 格式（与 <see cref="D3D11Mappings.ToPhysicalDxgiFormat"/> 一致）。</summary>
    public int PhysicalFormat { get; }

    protected override void Release()
    {
        IntPtr keyedMutex = _keyedMutex;
        IntPtr rtv = _rtv;
        IntPtr srv = _srv;
        IntPtr handle = _handle;
        IntPtr ownedNtHandle = _ownedNtHandle;
        _keyedMutex = IntPtr.Zero;
        _rtv = IntPtr.Zero;
        _srv = IntPtr.Zero;
        _handle = IntPtr.Zero;
        _ownedNtHandle = IntPtr.Zero;

        Com.Release(keyedMutex);
        Com.Release(rtv);
        Com.Release(srv);
        Com.Release(handle);
        if (ownedNtHandle != IntPtr.Zero) D3D11Native.CloseHandle(ownedNtHandle);
    }
}
