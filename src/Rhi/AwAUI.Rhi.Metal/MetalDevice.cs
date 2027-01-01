using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Metal.Interop;
using static AwAUI.Rhi.Metal.Interop.ObjC;

namespace AwAUI.Rhi.Metal;

/// <summary>
/// Metal 实现的 <see cref="GpuDevice"/>：系统默认设备、一个命令队列、运行时编译的 MSL 固定管线。
/// 可在 macOS 与 iOS 上使用；用 <see cref="IsSupported"/> 或 <see cref="TryCreate"/> 探测。
/// </summary>
public sealed class MetalDevice : GpuDevice
{
    /// <summary>同时在 GPU 上执行的命令列表上限；超出时 <see cref="BeginCommands"/> 等待最早的一个。</summary>
    public const int MaxFramesInFlight = 3;

    public const string RuntimeShaderCompilationSwitchName = "AwAUI.Rhi.Metal.RuntimeShaderCompilation.Enabled";
    public const string GenericMetallibSwitchName = "AwAUI.Rhi.Metal.GenericMetallib.Enabled";
    public const string SharedTextureUploadEnvironmentVariable = "AWAUI_METAL_SHARED_UPLOAD";
    internal const string ComputeSolidVariable = "AWAUI_METAL_COMPUTE_SOLID";
    internal const string ComputeSolidSwitch = "AwAUI.Rhi.Metal.ComputeSolid.Enabled";

    // 低内存发布预设可以改变默认值。仍允许在单个进程上显式关闭或开启以排查驱动差异。
    [FeatureSwitchDefinition(ComputeSolidSwitch)]
    static bool ComputeSolidDefault => AppContext.TryGetSwitch(ComputeSolidSwitch, out bool enabled) && enabled;

    internal static bool ResolveComputeSolid(string? value, bool enabled) =>
        value switch { "0" => false, "1" => true, _ => enabled };

    /// <summary>
    /// 运行时 MSL 源码编译回退开关（默认 <c>true</c>）。
    /// 设为 <c>false</c> 时仅使用预编译 <c>.metallib</c>，可在 NativeAOT 发布中彻底裁剪内嵌 MSL 源码字符串（约 92 KiB）。
    /// </summary>
    [FeatureSwitchDefinition(RuntimeShaderCompilationSwitchName)]
    public static bool IsRuntimeShaderCompilationEnabled { get; } =
        !AppContext.TryGetSwitch(RuntimeShaderCompilationSwitchName, out bool enabled) || enabled;

    /// <summary>
    /// 通用 macOS（Intel / 非 Apple4 GPU）内嵌 <c>.metallib</c> 裁剪开关（默认 <c>true</c>）。
    /// 仅面向 Apple Silicon 的发布可设为 <c>false</c> 以裁剪通用着色器差量及其解包逻辑。
    /// </summary>
    [FeatureSwitchDefinition(GenericMetallibSwitchName)]
    public static bool IsGenericMetallibEnabled { get; } =
        !AppContext.TryGetSwitch(GenericMetallibSwitchName, out bool enabled) || enabled;

    // 普通窗口帧只需几十 KB。首块按 64 KB 起步，连续小上传溢出首块后仍使用 512 KB，避免碎片化。
    internal const int SmallUploadChunkSize = 64 << 10;
    internal const int UploadChunkSize = 512 << 10;

    /// <summary>
    /// 复用池中空闲上传块的总字节数上限。12 MB 足以容纳连续动画帧里的大实例/大掩码上传（如 8 MB 曲线或 4.5 MB 图表）
    /// 而不必每帧销毁重建触发缺页中断；超过 <see cref="IdleFreeUploadBytes"/> 且连续空闲超过 <see cref="UploadChunkIdleFrames"/>
    /// 次回收的大块会自动缩容归还系统。
    /// </summary>
    internal const long MaxFreeUploadBytes = 12L << 20;
    const long IdleFreeUploadBytes = 4L << 20;
    const long UploadChunkIdleFrames = 60;
    long _uploadSeq;

    static readonly ExternalGpuHandleKind[] s_interopHandleKinds = { ExternalGpuHandleKind.IOSurface };
    static readonly ExternalGpuSyncKind[] s_interopSyncKinds =
        { ExternalGpuSyncKind.MetalSharedEvent, ExternalGpuSyncKind.ImplicitSameQueue };
    static readonly object s_binaryArchiveLock = new();

    readonly IntPtr _device;
    readonly IntPtr _queue;
    readonly IntPtr _library;
    readonly IntPtr _vertexFunction;
    readonly IntPtr _circleVertex, _circleFragment;
    readonly IntPtr _capsuleVertex, _capsuleFragment;
    readonly IntPtr _fragmentFunction;
    readonly IntPtr _fragmentFastFunction;
    readonly IntPtr _fragmentSolidFunction;
    // 显式启用，在支持着色器写入的 Apple Silicon 窗口上尝试低内存合成。
    readonly IntPtr _computeSolidFunction;
    internal bool SupportsResidentRows { get; }
    IntPtr _computeSolidPipeline;
    bool _computeSolidAttempted;
    internal bool ComputeSolidEnabled => _computeSolidFunction != IntPtr.Zero;
    readonly IntPtr _fragmentFilterFunction;
    readonly IntPtr _fragmentGlassFunction;
    readonly IntPtr _fragmentFbFetchFunction;
    IntPtr _lcdLibrary;
    IntPtr _fragmentLcdFunction;
    readonly IntPtr _perspectiveVertexFunction;
    readonly IntPtr _perspectiveFragmentFunction;
    readonly IntPtr _triangleMeshVertexFunction;
    readonly IntPtr _triangleMeshFragmentFunction;
    readonly bool _hasUnifiedMemory;
    readonly bool _useSharedTextureUploads;
    readonly uint _shaderFingerprint;
    bool _archiveAttempted;
    IntPtr _binaryArchive;
    IntPtr _binaryArchiveArray;
    string? _binaryArchivePath;
    bool _binaryArchiveLoadedFromDisk;
    bool _binaryArchiveDirty;
    bool _binaryArchiveFlushQueued;
    readonly IntPtr[] _samplers = new IntPtr[2];
    readonly Dictionary<(GpuPipelineKind, GpuBlendState, GpuTextureFormat), IntPtr> _pipelines = new();
    const int CachedPipelineCount = (int)GpuPipelineKind.TriangleMesh + 1;
    readonly IntPtr[] _pipelineCache = new IntPtr[CachedPipelineCount * 16];
    readonly Queue<MetalSubmission> _inFlight = new();
    ulong _nextSubmissionSerial = 1;
    ulong _completedSubmissionSerial;
    readonly List<UploadChunk> _freeChunks = new();
    readonly List<MetalCommandList> _freeCommandLists = new();
    const int MaxFreeCommandLists = 4;
    long _freeChunkBytes;
    readonly string _name;
    bool _disposed;

    MetalDevice(IntPtr device, string? metallibPath, bool computeSolid)
    {
        _device = device;
        using (AutoreleasePool.Push())
            _name = GetString(Send(device, Sel("name"))) ?? "Metal";
        _queue = Send(device, Sel("newCommandQueue"));
        if (_queue == IntPtr.Zero) throw new GpuException("Could not create a Metal command queue.");

        // Apple Silicon（MTLGPUFamilyApple4 = 1004 及以上）支持 TBDR 片上帧缓冲直读 [[color(0)]]
        bool hwFbFetch = SendByte(device, Sel("respondsToSelector:"), (ulong)Sel("supportsFamily:")) != 0
            && SendByte(device, Sel("supportsFamily:"), 1004UL) != 0;
        _hasUnifiedMemory = SendByte(device, Sel("respondsToSelector:"), (ulong)Sel("hasUnifiedMemory")) != 0
            && SendByte(device, Sel("hasUnifiedMemory")) != 0;
        _useSharedTextureUploads = _hasUnifiedMemory
            && ResolveSharedTextureUploadEnabled(Environment.GetEnvironmentVariable(SharedTextureUploadEnvironmentVariable));

        using (AutoreleasePool.Push())
        {
            uint shaderFingerprint;
            if (TryLoadPrecompiledLibrary(device, metallibPath, hwFbFetch, out var precompiled, out var vf, out var ff, out var pvf, out var pff, out shaderFingerprint))
            {
                _library = precompiled;
                _vertexFunction = vf;
                _fragmentFunction = ff;
                _perspectiveVertexFunction = pvf;
                _perspectiveFragmentFunction = pff;
                UsedPrecompiledLibrary = true;
            }
            else if (IsRuntimeShaderCompilationEnabled)
            {
                var source = NewString(MetalShaders.GetSource(hwFbFetch));
                var options = New("MTLCompileOptions");
                IntPtr error = IntPtr.Zero;
                unsafe
                {
                    _library = Send(device, Sel("newLibraryWithSource:options:error:"), source, options, (IntPtr)(&error));
                }
                Release(options);
                Release(source);
                if (_library == IntPtr.Zero)
                    throw new GpuException("Metal shader compilation failed: " + (ErrorDescription(error) ?? "unknown error"));
                _vertexFunction = NewFunction(MetalShaders.VertexFunction);
                _fragmentFunction = NewFunction(MetalShaders.FragmentFunction);
                _perspectiveVertexFunction = NewFunction(MetalShaders.PerspectiveVertexFunction);
                _perspectiveFragmentFunction = NewFunction(MetalShaders.PerspectiveFragmentFunction);
                shaderFingerprint = Fnv1a(MetalShaders.Source);
                if (hwFbFetch) shaderFingerprint = Fnv1a(MetalShaders.FbFetchExtension, shaderFingerprint);
            }
            else
            {
                throw new GpuException("Metal precompiled library unavailable and runtime MSL compilation is disabled.");
            }
            _circleVertex = TryNewFunction(MetalShaders.CircleVertex);
            _circleFragment = TryNewFunction(MetalShaders.CircleFragment);
            _capsuleVertex = TryNewFunction(MetalShaders.CapsuleVertex);
            _capsuleFragment = TryNewFunction(MetalShaders.CapsuleFragment);
            _triangleMeshVertexFunction = TryNewFunction(MetalShaders.TriangleMeshVertexFunction);
            _triangleMeshFragmentFunction = TryNewFunction(MetalShaders.TriangleMeshFragmentFunction);
            _fragmentFastFunction = TryNewFunction(MetalShaders.FragmentFastFunction);
            _fragmentSolidFunction = TryNewFunction(MetalShaders.FragmentSolidFunction);
            if (OperatingSystem.IsMacOS() && _hasUnifiedMemory && hwFbFetch
                && _fragmentSolidFunction != IntPtr.Zero && computeSolid)
            {
                _computeSolidFunction = TryNewFunction("quad_solid_rows");
                SupportsResidentRows = _computeSolidFunction != IntPtr.Zero;
                if (!SupportsResidentRows) _computeSolidFunction = TryNewFunction("quad_solid_tiles");
            }
            _fragmentFilterFunction = TryNewFunction(MetalShaders.FragmentFilterFunction);
            _fragmentGlassFunction = TryNewFunction(MetalShaders.FragmentGlassFunction);
            _fragmentFbFetchFunction = hwFbFetch ? TryNewFunction(MetalShaders.FragmentFbFetchFunction) : IntPtr.Zero;
            _shaderFingerprint = shaderFingerprint;
            if (!ComputeSolidEnabled) EnsureRenderArchive();
        }

        _samplers[(int)GpuSamplerFilter.Nearest] = CreateSampler(Mtl.SamplerFilterNearest);
        _samplers[(int)GpuSamplerFilter.Linear] = CreateSampler(Mtl.SamplerFilterLinear);
        bool hasSpecialized = _fragmentFastFunction != IntPtr.Zero && _fragmentFilterFunction != IntPtr.Zero;
        bool hasPerspective = _perspectiveVertexFunction != IntPtr.Zero && _perspectiveFragmentFunction != IntPtr.Zero;
        Capabilities = new GpuCapabilities(
            maxTextureSize: 16384,
            supportsGpuTimestamps: true,
            supportsFramebufferFetch: _fragmentFbFetchFunction != IntPtr.Zero,
            supportsFusedFilterLayer: hasSpecialized,
            supportsSpecializedPipelines: hasSpecialized,
            supportsPerspectiveQuad: hasPerspective,
            supportsCapsuleQuad: true,
            supportsMaxBlend: true)
        {
            SupportsSolidQuads = hasSpecialized && _fragmentSolidFunction != IntPtr.Zero,
            SupportsCircleRuns = _circleVertex != IntPtr.Zero && _circleFragment != IntPtr.Zero,
            SupportsSegmentCapQuad = _capsuleVertex != IntPtr.Zero && _capsuleFragment != IntPtr.Zero,
            SupportsCapsuleRuns = _capsuleVertex != IntPtr.Zero && _capsuleFragment != IntPtr.Zero,
            SupportsTriangleMesh = _triangleMeshVertexFunction != IntPtr.Zero && _triangleMeshFragmentFunction != IntPtr.Zero,
            SupportsDualSourceBlend =
#if NET8_0_OR_GREATER
                !OperatingSystem.IsIOS() &&
#else
                !RuntimeInformation.IsOSPlatform(OSPlatform.Create("IOS")) &&
#endif
                IsRuntimeShaderCompilationEnabled,
        };
        // PerspectiveQuad 管线按需延迟构建（Pipeline() 首次访问时创建并写入归档），避免常规 2D 窗口冷启动编译 4 个 3D PSO。
        // 非阻塞后台预热常规 2D 首帧主路径。外部旧版 metallib 不含精简着色器时仍使用原管线。
        var primaryKind = Capabilities.SupportsSolidQuads ? GpuPipelineKind.QuadSolid
            : hasSpecialized ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad;
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                if (!ComputeSolidEnabled || GetComputeSolidPipeline() == IntPtr.Zero)
                {
                    _ = Pipeline(primaryKind, GpuBlendState.PremultipliedOver, GpuTextureFormat.Bgra8Unorm);
                    // iOS 120Hz 滚动与切页对首次 PSO 编译停顿（5–30ms）极其敏感：
                    // 在首帧主管线之后于后台线程预热常用 2D / 离屏层 / 滤镜 / 片上混合管线。
#if NET8_0_OR_GREATER
                    bool warmCommonIos = OperatingSystem.IsIOS();
#else
                    bool warmCommonIos = RuntimeInformation.IsOSPlatform(OSPlatform.Create("IOS"));
#endif
                    if (warmCommonIos)
                    {
                        if (hasSpecialized && primaryKind != GpuPipelineKind.QuadFast)
                            _ = Pipeline(GpuPipelineKind.QuadFast, GpuBlendState.PremultipliedOver, GpuTextureFormat.Bgra8Unorm);
                        if (hasSpecialized)
                        {
                            _ = Pipeline(GpuPipelineKind.QuadFast, GpuBlendState.Replace, GpuTextureFormat.Bgra8Unorm);
                            _ = Pipeline(GpuPipelineKind.QuadFast, GpuBlendState.PremultipliedOver, GpuTextureFormat.Rgba8Unorm);
                            _ = Pipeline(GpuPipelineKind.QuadFilter, GpuBlendState.Replace, GpuTextureFormat.Rgba8Unorm);
                        }
                        if (primaryKind != GpuPipelineKind.Quad)
                            _ = Pipeline(GpuPipelineKind.Quad, GpuBlendState.PremultipliedOver, GpuTextureFormat.Bgra8Unorm);
                        if (_fragmentFbFetchFunction != IntPtr.Zero)
                            _ = Pipeline(GpuPipelineKind.QuadFramebufferFetch, GpuBlendState.Replace, GpuTextureFormat.Bgra8Unorm);
                    }
                }
            }
            catch { }
        });
    }

    /// <summary>本设备是否直接加载了预编译的 <c>.metallib</c>（跳过启动期 MSL 源码编译）。</summary>
    public bool UsedPrecompiledLibrary { get; }

    static bool TryLoadPrecompiledLibrary(IntPtr device, string? metallibPath, bool hwFbFetch,
        out IntPtr library, out IntPtr vertexFn, out IntPtr fragmentFn, out IntPtr perspVertexFn, out IntPtr perspFragmentFn,
        out uint shaderFingerprint)
    {
        library = IntPtr.Zero;
        vertexFn = IntPtr.Zero;
        fragmentFn = IntPtr.Zero;
        perspVertexFn = IntPtr.Zero;
        perspFragmentFn = IntPtr.Zero;
        shaderFingerprint = 2166136261u;

        if (!string.IsNullOrEmpty(metallibPath))
        {
            var candidate = TryOpenMetallibFile(device, metallibPath!);
            uint fp = Fnv1a(metallibPath!, hwFbFetch ? 0x9E3779B9u : 2166136261u);
            return TryAcceptPrecompiledLibrary(candidate, fp, out library, out vertexFn, out fragmentFn, out perspVertexFn, out perspFragmentFn, out shaderFingerprint);
        }

        // iOS / macOS 应用包若随包提供含 AwAUI 着色器的 default.metallib，或可执行文件同目录存在 AwAUI.metallib，则直接零编译启动
        var defaultLib = Send(device, Sel("newDefaultLibrary"));
        if (TryAcceptPrecompiledLibrary(defaultLib, Fnv1a("default.metallib", hwFbFetch ? 0x9E3779B9u : 2166136261u),
                out library, out vertexFn, out fragmentFn, out perspVertexFn, out perspFragmentFn, out shaderFingerprint))
            return true;

        string? baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrEmpty(baseDir))
        {
            string p1 = Path.Combine(baseDir, "AwAUI.metallib");
            if (File.Exists(p1) && TryAcceptPrecompiledLibrary(
                    TryOpenMetallibFile(device, p1), Fnv1a(p1, hwFbFetch ? 0x9E3779B9u : 2166136261u),
                    out library, out vertexFn, out fragmentFn, out perspVertexFn, out perspFragmentFn, out shaderFingerprint))
                return true;

            string p2 = Path.Combine(baseDir, "default.metallib");
            if (File.Exists(p2) && TryAcceptPrecompiledLibrary(
                    TryOpenMetallibFile(device, p2), Fnv1a(p2, hwFbFetch ? 0x9E3779B9u : 2166136261u),
                    out library, out vertexFn, out fragmentFn, out perspVertexFn, out perspFragmentFn, out shaderFingerprint))
                return true;
        }

        var embeddedLib = TryOpenPlatformEmbeddedMetallib(device, hwFbFetch, out uint embeddedFp);
        return TryAcceptPrecompiledLibrary(embeddedLib, embeddedFp, out library, out vertexFn, out fragmentFn, out perspVertexFn, out perspFragmentFn, out shaderFingerprint);
    }

    static bool TryAcceptPrecompiledLibrary(IntPtr candidate, uint candidateFingerprint,
        out IntPtr library, out IntPtr vertexFn, out IntPtr fragmentFn, out IntPtr perspVertexFn, out IntPtr perspFragmentFn,
        out uint shaderFingerprint)
    {
        library = IntPtr.Zero;
        vertexFn = IntPtr.Zero;
        fragmentFn = IntPtr.Zero;
        perspVertexFn = IntPtr.Zero;
        perspFragmentFn = IntPtr.Zero;
        shaderFingerprint = 2166136261u;
        if (candidate == IntPtr.Zero) return false;

        var vName = NewString(MetalShaders.VertexFunction);
        var fName = NewString(MetalShaders.FragmentFunction);
        var pvName = NewString(MetalShaders.PerspectiveVertexFunction);
        var pfName = NewString(MetalShaders.PerspectiveFragmentFunction);
        var vf = Send(candidate, Sel("newFunctionWithName:"), vName);
        var ff = Send(candidate, Sel("newFunctionWithName:"), fName);
        var pvf = Send(candidate, Sel("newFunctionWithName:"), pvName);
        var pff = Send(candidate, Sel("newFunctionWithName:"), pfName);
        Release(vName);
        Release(fName);
        Release(pvName);
        Release(pfName);

        if (vf != IntPtr.Zero && ff != IntPtr.Zero && pvf != IntPtr.Zero && pff != IntPtr.Zero)
        {
            library = candidate;
            vertexFn = vf;
            fragmentFn = ff;
            perspVertexFn = pvf;
            perspFragmentFn = pff;
            shaderFingerprint = candidateFingerprint;
            return true;
        }

        if (vf != IntPtr.Zero) Release(vf);
        if (ff != IntPtr.Zero) Release(ff);
        if (pvf != IntPtr.Zero) Release(pvf);
        if (pff != IntPtr.Zero) Release(pff);
        Release(candidate);
        return false;
    }

    static IntPtr TryOpenPlatformEmbeddedMetallib(IntPtr device, bool hwFbFetch, out uint shaderFingerprint)
    {
        shaderFingerprint = 2166136261u;
#if NET8_0_OR_GREATER
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
        {
            return TryOpenMacEmbeddedMetallib(device, hwFbFetch, out shaderFingerprint);
        }
        if (OperatingSystem.IsIOS())
        {
            return TryOpenIosEmbeddedMetallib(device, hwFbFetch, out shaderFingerprint);
        }
#else
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) || RuntimeInformation.IsOSPlatform(OSPlatform.Create("MACCATALYST")))
        {
            return TryOpenMacEmbeddedMetallib(device, hwFbFetch, out shaderFingerprint);
        }
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Create("IOS")))
        {
            return TryOpenIosEmbeddedMetallib(device, hwFbFetch, out shaderFingerprint);
        }
#endif
        return IntPtr.Zero;
    }

    internal static IntPtr TryOpenMacEmbeddedMetallib(IntPtr device, bool hwFbFetch, out uint shaderFingerprint)
    {
        shaderFingerprint = 2166136261u;
        if (!hwFbFetch && !IsGenericMetallibEnabled) return IntPtr.Zero;
        var raw = hwFbFetch ? MetalShaders.UnpackApple() : MetalShaders.UnpackGeneric();
        if (raw is null) return IntPtr.Zero;
        var candidate = CreateMetalLibraryFromBytes(device, raw);
        if (candidate != IntPtr.Zero)
            shaderFingerprint = hwFbFetch ? MetalShaders.AppleFingerprint : MetalShaders.GenericFingerprint;
        return candidate;
    }

    static bool IsIosSimulator()
    {
        try
        {
            return Environment.GetEnvironmentVariable("SIMULATOR_DEVICE_NAME") is not null
                || Environment.GetEnvironmentVariable("SIMULATOR_UDID") is not null;
        }
        catch (System.Security.SecurityException)
        {
            return false;
        }
    }

    static IntPtr TryOpenIosEmbeddedMetallib(IntPtr device, bool hwFbFetch, out uint shaderFingerprint)
    {
        shaderFingerprint = 2166136261u;
        if (IsIosSimulator())
        {
            ReadOnlySpan<byte> sim = hwFbFetch
                ? MetalShaders.IosSimulatorAppleMetallib
                : (IsGenericMetallibEnabled ? MetalShaders.IosSimulatorMetallib : MetalShaders.IosSimulatorAppleMetallib);
            if (!sim.IsEmpty)
            {
                var candidate = TryOpenEmbeddedMetallib(device, sim);
                if (candidate != IntPtr.Zero)
                {
                    shaderFingerprint = Fnv1a(sim);
                    return candidate;
                }
            }
            if (hwFbFetch && IsGenericMetallibEnabled && !MetalShaders.IosSimulatorMetallib.IsEmpty)
            {
                var candidate = TryOpenEmbeddedMetallib(device, MetalShaders.IosSimulatorMetallib);
                if (candidate != IntPtr.Zero)
                {
                    shaderFingerprint = Fnv1a(MetalShaders.IosSimulatorMetallib);
                    return candidate;
                }
            }
        }

        ReadOnlySpan<byte> ios = MetalShaders.IosAppleMetallib;
        if (!ios.IsEmpty)
        {
            var candidate = TryOpenEmbeddedMetallib(device, ios);
            if (candidate != IntPtr.Zero)
            {
                shaderFingerprint = Fnv1a(ios);
                return candidate;
            }
        }
        return IntPtr.Zero;
    }

    static unsafe IntPtr TryOpenEmbeddedMetallib(IntPtr device, ReadOnlySpan<byte> bytecode)
    {
        if (bytecode.IsEmpty) return IntPtr.Zero;
        // 兼容未压缩的原始 MTLB 与带 4 字节小端原始长度前缀的 raw DEFLATE 字节码
        if (bytecode.Length >= 4 && bytecode[0] == 0x4D && bytecode[1] == 0x54 && bytecode[2] == 0x4C && bytecode[3] == 0x42)
            return CreateMetalLibraryFromBytes(device, bytecode);

        byte[]? inflated = TryDecompressMetallib(bytecode);
        return inflated is not null ? CreateMetalLibraryFromBytes(device, inflated) : IntPtr.Zero;
    }

    static unsafe byte[]? TryDecompressMetallib(ReadOnlySpan<byte> packed)
    {
        if (packed.Length <= 4) return null;
        int rawLength = packed[0] | (packed[1] << 8) | (packed[2] << 16) | (packed[3] << 24);
        if (rawLength <= 0 || rawLength > 16 << 20) return null;

        byte[] raw = new byte[rawLength];
        fixed (byte* ptr = packed)
        {
            using var input = new UnmanagedMemoryStream(ptr + 4, packed.Length - 4);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress, leaveOpen: true);
            int offset = 0;
            while (offset < rawLength)
            {
                int read = deflate.Read(raw, offset, rawLength - offset);
                if (read <= 0) return null;
                offset += read;
            }
        }
        return raw;
    }

    static unsafe IntPtr CreateMetalLibraryFromBytes(IntPtr device, ReadOnlySpan<byte> bytecode)
    {
        fixed (byte* ptr = bytecode)
        {
            var data = dispatch_data_create(ptr, (UIntPtr)bytecode.Length, IntPtr.Zero, IntPtr.Zero);
            if (data == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                IntPtr error = IntPtr.Zero;
                return Send(device, Sel("newLibraryWithData:error:"), data, (IntPtr)(&error));
            }
            finally
            {
                Release(data);
            }
        }
    }

    static unsafe IntPtr TryOpenMetallibFile(IntPtr device, string path)
    {
        var nsPath = NewString(path);
        var url = Send(Class("NSURL"), Sel("fileURLWithPath:"), nsPath);
        Release(nsPath);
        if (url == IntPtr.Zero) return IntPtr.Zero;
        IntPtr error = IntPtr.Zero;
        return Send(device, Sel("newLibraryWithURL:error:"), url, (IntPtr)(&error));
    }

    static uint Fnv1a(string s, uint seed = 2166136261u)
    {
        uint h = seed;
        for (int i = 0; i < s.Length; i++)
        {
            h ^= s[i];
            h *= 16777619u;
        }
        return h;
    }

    static uint Fnv1a(ReadOnlySpan<byte> bytes, uint seed = 2166136261u)
    {
        uint h = seed;
        for (int i = 0; i < bytes.Length; i++)
        {
            h ^= bytes[i];
            h *= 16777619u;
        }
        return h;
    }

    static string ResolveBinaryArchiveCacheDirectory()
    {
#if NET8_0_OR_GREATER
        if (OperatingSystem.IsIOS() && !OperatingSystem.IsMacCatalyst())
#else
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Create("IOS")) && !RuntimeInformation.IsOSPlatform(OSPlatform.Create("MACCATALYST")))
#endif
        {
            try
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (!string.IsNullOrEmpty(docs))
                    return Path.GetFullPath(Path.Combine(docs, "..", "Library", "Caches", "awaui-metal-cache"));
            }
            catch
            {
                // 回退到临时目录
            }
        }
        return Path.Combine(Path.GetTempPath(), "awaui-metal-cache");
    }

    // 分块合成只创建计算管线，不使用渲染管线归档。仅在首次请求光栅管线时
    // 查询磁盘，与管线缓存共享锁；非计算设备仍在构造阶段打开。
    void EnsureRenderArchive()
    {
        if (_archiveAttempted) return;
        _archiveAttempted = true;
        using (AutoreleasePool.Push())
            TryOpenBinaryArchive(_device, _name, _shaderFingerprint,
                out _binaryArchive, out _binaryArchiveArray, out _binaryArchivePath, out _binaryArchiveLoadedFromDisk);
    }

    static void TryOpenBinaryArchive(IntPtr device, string deviceName, uint shaderFingerprint,
        out IntPtr archive, out IntPtr archiveArray, out string? archivePath, out bool loadedFromDisk)
    {
        archive = IntPtr.Zero;
        archiveArray = IntPtr.Zero;
        archivePath = null;
        loadedFromDisk = false;
        // 模拟器的 Metal 设备没有目标架构，serializeToURL:error: 会触发断言并终止进程（"Target device architecture is nil"），
        // 不是可以捕获的错误；归档只用于真机的冷启动，模拟器上不使用
        if (IsIosSimulator()) return;
        try
        {
            var descCls = TryClass("MTLBinaryArchiveDescriptor");
            if (descCls == IntPtr.Zero) return;
            if (SendByte(device, Sel("respondsToSelector:"), (ulong)Sel("newBinaryArchiveWithDescriptor:error:")) == 0)
                return;

            uint hash = Fnv1a(deviceName, shaderFingerprint);
            string cacheDir = ResolveBinaryArchiveCacheDirectory();
            Directory.CreateDirectory(cacheDir);
            string path = Path.Combine(cacheDir, $"pso-{hash:x8}.bin");
            archivePath = path;

            if (File.Exists(path))
            {
                var desc = Send(Send(descCls, Sel("alloc")), Sel("init"));
                var nsPath = NewString(path);
                var url = Send(Class("NSURL"), Sel("fileURLWithPath:"), nsPath);
                Release(nsPath);
                SendVoid(desc, Sel("setUrl:"), url);
                IntPtr err = IntPtr.Zero;
                archive = Send(device, Sel("newBinaryArchiveWithDescriptor:error:"), desc, (IntPtr)(&err));
                Release(desc);
                if (archive != IntPtr.Zero) loadedFromDisk = true;
            }

            if (archive == IntPtr.Zero)
            {
                var desc = Send(Send(descCls, Sel("alloc")), Sel("init"));
                IntPtr err = IntPtr.Zero;
                archive = Send(device, Sel("newBinaryArchiveWithDescriptor:error:"), desc, (IntPtr)(&err));
                Release(desc);
            }

            if (archive != IntPtr.Zero)
            {
                archiveArray = Retain(Send(Class("NSArray"), Sel("arrayWithObject:"), archive));
            }
        }
        catch
        {
            if (archiveArray != IntPtr.Zero) { Release(archiveArray); archiveArray = IntPtr.Zero; }
            if (archive != IntPtr.Zero) { Release(archive); archive = IntPtr.Zero; }
            archivePath = null;
            loadedFromDisk = false;
        }
    }

    /// <summary>当前进程能否创建 Metal 设备（macOS / iOS 且有支持 Metal 的 GPU）。</summary>
    public static bool IsSupported => s_supported.Value;

    internal static bool IsApplePlatform()
    {
#if NET8_0_OR_GREATER
        return OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst();
#else
        return RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ||
               RuntimeInformation.IsOSPlatform(OSPlatform.Create("IOS")) ||
               RuntimeInformation.IsOSPlatform(OSPlatform.Create("MACCATALYST"));
#endif
    }

    static readonly Lazy<bool> s_supported = new(() =>
    {
        if (!IsApplePlatform()) return false;
        try
        {
            LoadFrameworks();
            var d = MTLCreateSystemDefaultDevice();
            if (d == IntPtr.Zero) return false;
            Release(d);
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    });

    /// <summary>创建系统默认 Metal 设备。不支持时抛出 <see cref="PlatformNotSupportedException"/>，着色器编译失败时抛出 <see cref="GpuException"/>。</summary>
    public static MetalDevice Create() => Create(metallibPath: null);

    /// <summary>
    /// 创建系统默认 Metal 设备，并优先从 <paramref name="metallibPath"/>（或应用包内 <c>default.metallib</c>）加载预编译着色器库；
    /// 找不到匹配着色器时自动回退到运行时 MSL 源码编译。
    /// </summary>
    public static MetalDevice Create(string? metallibPath) =>
        Create(metallibPath, ResolveComputeSolid(Environment.GetEnvironmentVariable(ComputeSolidVariable), ComputeSolidDefault));

    internal static MetalDevice Create(string? metallibPath, bool computeSolid)
    {
        if (!IsApplePlatform())
            throw new PlatformNotSupportedException("Metal is only available on Apple platforms.");
        LoadFrameworks();
        var device = MTLCreateSystemDefaultDevice();
        if (device == IntPtr.Zero) throw new PlatformNotSupportedException("No Metal device is available.");
        try
        {
            return new MetalDevice(device, metallibPath, computeSolid);
        }
        catch
        {
            Release(device);
            throw;
        }
    }

    /// <summary>
    /// 命令行进程中，CoreGraphics 未加载时 MTLCreateSystemDefaultDevice 可能返回 nil；QuartzCore 提供 CAMetalLayer。
    /// </summary>
    static void LoadFrameworks()
    {
        LoadFramework(CoreGraphicsFramework);
        LoadFramework(MetalFramework);
        LoadFramework(QuartzCoreFramework);
    }

    /// <summary>尝试创建设备；不支持 Metal 时返回 null。</summary>
    public static MetalDevice? TryCreate() => IsSupported ? Create() : null;

    /// <summary>尝试使用预编译 <c>.metallib</c> 路径创建设备；不支持 Metal 时返回 null。</summary>
    public static MetalDevice? TryCreate(string? metallibPath) => IsSupported ? Create(metallibPath) : null;

    public override string Name => _name;
    public override string Api => "Metal";
    public override GpuCapabilities Capabilities { get; }

    /// <summary>id&lt;MTLDevice&gt; 指针（给需要直接调用 Metal 的代码，例如逃生舱 DrawCustom）。</summary>
    public IntPtr Handle => _device;

    internal IntPtr Queue => _queue;

    public override GpuDeviceInteropInfo? GetInteropInfo()
    {
        if (_disposed) return null;
        return new GpuDeviceInteropInfo(
            supportedHandleKinds: s_interopHandleKinds,
            supportedSyncKinds: s_interopSyncKinds,
            nativeDeviceHandle: _device);
    }

    public override GpuTexture ImportExternalTexture(in ExternalGpuTextureDesc desc)
    {
        ThrowIfDisposed();
        if (desc.HandleKind != ExternalGpuHandleKind.IOSurface)
            throw new GpuInteropException($"Metal backend does not support external texture handle kind '{desc.HandleKind}'.");
        if (desc.Handle == 0)
            throw new GpuInteropException("External IOSurface handle must be non-zero.");
        int max = Capabilities.MaxTextureSize;
        if (desc.Width <= 0 || desc.Height <= 0 || desc.Width > max || desc.Height > max)
            throw new GpuInteropException($"External texture size {desc.Width}x{desc.Height} is invalid or exceeds device limit {max}.");

        GpuTextureFormat format = desc.Format switch
        {
            ExternalGpuPixelFormat.Rgba8Unorm => GpuTextureFormat.Rgba8Unorm,
            ExternalGpuPixelFormat.Bgra8Unorm => GpuTextureFormat.Bgra8Unorm,
            ExternalGpuPixelFormat.Rgba16Float => GpuTextureFormat.Rgba16Float,
            _ => throw new GpuInteropException($"Unsupported external pixel format '{desc.Format}'."),
        };

        IntPtr texture;
        using (AutoreleasePool.Push())
        {
            var d = Send(Class("MTLTextureDescriptor"), Sel("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
                Mtl.PixelFormat(format), (ulong)desc.Width, (ulong)desc.Height, (byte)0);
            SendVoid(d, Sel("setUsage:"), Mtl.TextureUsageShaderRead);
            SendVoid(d, Sel("setStorageMode:"), _hasUnifiedMemory ? Mtl.StorageModeShared : Mtl.StorageModeManaged);
            texture = Send(_device, Sel("newTextureWithDescriptor:iosurface:plane:"), d, (IntPtr)desc.Handle, 0UL);
        }
        if (texture == IntPtr.Zero)
            throw new GpuInteropException($"Metal failed to import {desc.Width}x{desc.Height} {desc.Format} IOSurface.");

        return new MetalTexture(
            texture, desc.Width, desc.Height, format, GpuTextureUsage.Sampled,
            owned: true,
            ownedIoSurface: desc.OwnsHandle ? (IntPtr)desc.Handle : IntPtr.Zero);
    }

    internal static bool ResolveSharedTextureUploadEnabled(string? value)
    {
        if (value is null) return true;
        string trimmed = value.Trim();
        return !string.Equals(trimmed, "0", StringComparison.Ordinal)
            && !string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase);
    }

    internal bool UseSharedTextureUploads => _useSharedTextureUploads;

    internal ulong NextSubmissionSerial() => _nextSubmissionSerial++;

    public override bool IsTextureInUse(GpuTexture texture) => texture is MetalTexture metalTexture && IsTextureInUse(metalTexture);

    internal bool IsTextureInUse(MetalTexture texture)
    {
        if (texture.LastGpuUseSerial == 0 || texture.LastGpuUseSerial <= _completedSubmissionSerial) return false;
        DrainCompletedFrames(waitForAll: false);
        return texture.LastGpuUseSerial > _completedSubmissionSerial;
    }

    internal void WaitForTextureIdle(MetalTexture texture)
    {
        while (!_disposed && texture.LastGpuUseSerial > _completedSubmissionSerial && _inFlight.Count > 0)
            Recycle(block: true);
    }

    public override GpuTexture CreateTexture(in GpuTextureDesc desc)
    {
        ThrowIfDisposed();
        int max = Capabilities.MaxTextureSize;
        if (desc.Width > max || desc.Height > max)
            throw new ArgumentOutOfRangeException(nameof(desc), $"Texture size {desc.Width}x{desc.Height} exceeds the device limit {max}.");
        IntPtr texture;
        bool directCpuUpload = _useSharedTextureUploads && desc.Usage == GpuTextureUsage.Sampled;
        using (AutoreleasePool.Push())
        {
            var d = Send(Class("MTLTextureDescriptor"), Sel("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
                Mtl.PixelFormat(desc.Format), (ulong)desc.Width, (ulong)desc.Height, (byte)0);
            ulong usage = Mtl.TextureUsageShaderRead;
            if ((desc.Usage & GpuTextureUsage.RenderTarget) != 0) usage |= Mtl.TextureUsageRenderTarget;
            SendVoid(d, Sel("setUsage:"), usage);
            SendVoid(d, Sel("setStorageMode:"), directCpuUpload ? Mtl.StorageModeShared : Mtl.StorageModePrivate);
            // 只采样的纹理由 CPU 逐块上传（遮罩图集、图片、渐变表）。默认的 GPU 压缩布局下，同一命令缓冲里先拷贝再采样，
            // 偶尔会读到个别压缩块（至多 16×16 像素）的旧内容（M5 上实测约 400 帧一次），图形因此缺一小块；关闭后没有再出现。
            if ((desc.Usage & GpuTextureUsage.RenderTarget) == 0) SendVoid(d, Sel("setAllowGPUOptimizedContents:"), (byte)0);
            texture = Send(_device, Sel("newTextureWithDescriptor:"), d);
        }
        if (texture == IntPtr.Zero) throw new GpuException($"Could not create a {desc.Width}x{desc.Height} {desc.Format} texture.");
        SetLabel(texture, desc.Label);
        return new MetalTexture(texture, desc.Width, desc.Height, desc.Format, desc.Usage, owned: true, directCpuUpload: directCpuUpload);
    }

    public override GpuSwapchain CreateSwapchain(NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        var layer = surface.GetFeature<IMetalLayerSurface>()
                    ?? throw new NotSupportedException("The Metal device requires a surface that provides IMetalLayerSurface (CAMetalLayer).");
        return CreateSwapchain(layer.MetalLayer, surface.Size);
    }

    /// <summary>直接用 CAMetalLayer 指针创建交换链（平台窗口尚未提供 <see cref="IMetalLayerSurface"/> 时使用）。</summary>
    public MetalSwapchain CreateSwapchain(IntPtr metalLayer, PixelSize size)
    {
        ThrowIfDisposed();
        if (metalLayer == IntPtr.Zero) throw new ArgumentNullException(nameof(metalLayer));
        return new MetalSwapchain(this, metalLayer, size);
    }

    public override GpuCommandList BeginCommands()
    {
        ThrowIfDisposed();
        Recycle(block: false);
        while (_inFlight.Count >= MaxFramesInFlight) Recycle(block: true);
        if (_freeCommandLists.Count > 0)
        {
            int last = _freeCommandLists.Count - 1;
            var cmd = _freeCommandLists[last];
            _freeCommandLists.RemoveAt(last);
            cmd.ResetForReuse();
            return cmd;
        }
        return new MetalCommandList(this);
    }

    internal bool TryReturnCommandList(MetalCommandList cmd)
    {
        if (_disposed || _freeCommandLists.Count >= MaxFreeCommandLists) return false;
        _freeCommandLists.Add(cmd);
        return true;
    }

    public override void WaitIdle() => DrainCompletedFrames(waitForAll: true);

    /// <summary>
    /// 回收已完成提交的命令缓冲与上传块；<paramref name="waitForAll"/> 为 true 时阻塞等待全部在途命令缓冲完成并回收。
    /// </summary>
    internal void DrainCompletedFrames(bool waitForAll = false)
    {
        if (_disposed) return;
        if (waitForAll)
        {
            while (_inFlight.Count > 0) Recycle(block: true);
        }
        else
        {
            Recycle(block: false);
        }
    }

    public override void TrimMemory(bool aggressive = false)
    {
        if (_disposed) return;
        // 进入后台或显式裁剪内存时总是排空在途 GPU 命令缓冲，防止 iOS 挂起期间在途命令被系统以 NotPermitted 终止。
        DrainCompletedFrames(waitForAll: true);
        if (aggressive)
        {
            if (_freeChunks.Count > 0)
            {
                for (int i = 0; i < _freeChunks.Count; i++)
                    ReleaseChunk(_freeChunks[i]);
                _freeChunks.Clear();
                _freeChunkBytes = 0;
            }
            if (_freeCommandLists.Count > 0)
            {
                for (int i = 0; i < _freeCommandLists.Count; i++)
                    _freeCommandLists[i].ReleasePooledResources();
                _freeCommandLists.Clear();
            }
        }
    }

    /// <summary>回收已完成提交的上传块；<paramref name="block"/> 时至少等待最早的一个完成。</summary>
    void Recycle(bool block)
    {
        while (_inFlight.Count > 0)
        {
            var s = _inFlight.Peek();
            if (!s.IsCompleted)
            {
                if (!block) return;
                s.WaitNoThrow();
                block = false;
            }
            _inFlight.Dequeue();
            if (s.Serial > _completedSubmissionSerial) _completedSubmissionSerial = s.Serial;
            s.ReturnChunksTo(this);
            if (s.Failed) OnDeviceLostIfNeeded(s);
        }
    }

    void OnDeviceLostIfNeeded(MetalSubmission s)
    {
        // 命令缓冲出错多半意味着 GPU 重置或设备移除：通知上层重建资源。
        // 但 iOS 切后台瞬间被系统拒绝的 MTLCommandBufferErrorNotPermitted 属于瞬时失败，GPU 设备本身仍健康，不应永久退回软件渲染。
        if (s.ErrorMessage is not null && !s.IsTransientFailure) OnDeviceLost();
    }

    internal void Track(MetalSubmission submission) => _inFlight.Enqueue(submission);

    /// <summary>
    /// 模拟设备丢失：触发 <see cref="GpuDevice.DeviceLost"/>，与命令缓冲出错时的路径相同（测试与诊断用，见 <see cref="MetalRenderBackend.SimulateDeviceLoss"/>）。
    /// 设备本身仍可用，只是订阅方会按丢失处理。
    /// </summary>
    internal void SimulateDeviceLoss() => OnDeviceLost();

    /// <summary>
    /// 测试用：向在途提交队列压入一条已完成且报错的提交，使下一次 <see cref="BeginCommands"/> 回收时同步触发 <see cref="GpuDevice.DeviceLost"/>（非瞬时失败）。
    /// </summary>
    internal void EnqueueFailedSubmissionForTest(string errorMessage = "Insufficient Memory (kIOGPUCommandBufferCallbackErrorOutOfMemory)", bool transient = false) =>
        _inFlight.Enqueue(MetalSubmission.CreateFailedForTest(_nextSubmissionSerial++, errorMessage, transient));

    /// <summary>
    /// 租用至少 <paramref name="minSize"/> 字节的上传块：复用能装下的最小空闲块，没有时新建
    /// （首块按 64 KB 至 512 KB 分档，更大的请求按需向上取整到 4 KB）。
    /// </summary>
    internal UploadChunk RentChunk(int minSize, bool first)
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
            var c = _freeChunks[best];
            _freeChunks[best] = _freeChunks[_freeChunks.Count - 1];
            _freeChunks.RemoveAt(_freeChunks.Count - 1);
            _freeChunkBytes -= c.Size;
            c.LastUsedSeq = seq;
            return c;
        }
        int alloc = first && minSize <= UploadChunkSize
            ? AlignUp(minSize, SmallUploadChunkSize)
            : Math.Max(UploadChunkSize, AlignUp(minSize, 4096));
        var buffer = Send(_device, Sel("newBufferWithLength:options:"), (ulong)alloc, Mtl.ResourceUploadOptions);
        if (buffer == IntPtr.Zero) throw new GpuException($"Could not allocate a {alloc}-byte upload buffer.");
        UploadChunkCount++;
        UploadChunkBytes += alloc;
        return new UploadChunk(buffer, alloc) { LastUsedSeq = seq };
    }

    /// <summary>归还没有被 GPU 使用过的上传块（命令列表未提交就被释放）。</summary>
    internal void ReturnChunkIfUnused(UploadChunk chunk) => ReturnChunk(chunk);

    /// <summary>把 GPU 已不再使用的上传块放回复用池；超出上限或大块长期空闲时释放最大的块。</summary>
    internal void ReturnChunk(UploadChunk chunk)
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
        // 空闲总字节高于稳态水位时，淘汰超过阈值未被复用的大块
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
        Release(chunk.Buffer);
        UploadChunkCount--;
        UploadChunkBytes -= chunk.Size;
    }

    /// <summary>当前存在的上传块数（在用 + 空闲，诊断与测试用）。</summary>
    internal int UploadChunkCount { get; private set; }

    /// <summary>当前存在的上传块总字节数（在用 + 空闲）。</summary>
    internal long UploadChunkBytes { get; private set; }

    internal IntPtr CreateReadbackBuffer(int size)
    {
        var buffer = Send(_device, Sel("newBufferWithLength:options:"), (ulong)Math.Max(16, size), Mtl.ResourceReadbackOptions);
        if (buffer == IntPtr.Zero) throw new GpuException($"Could not allocate a {size}-byte readback buffer.");
        return buffer;
    }

    internal static int AlignUp(int v, int a) => (v + a - 1) & ~(a - 1);

    internal IntPtr Sampler(GpuSamplerFilter f) => _samplers[(int)f];

    IntPtr EnsureFragmentLcdFunction()
    {
        if (_fragmentLcdFunction != IntPtr.Zero) return _fragmentLcdFunction;
        if (!IsRuntimeShaderCompilationEnabled)
            throw new GpuException("Metal LCD dual-source shader requires runtime MSL compilation.");
        using (AutoreleasePool.Push())
        {
            var source = NewString(string.Concat(MetalShaders.Source, MetalShaders.LcdExtension));
            var options = New("MTLCompileOptions");
            IntPtr error = IntPtr.Zero;
            unsafe
            {
                _lcdLibrary = Send(_device, Sel("newLibraryWithSource:options:error:"), source, options, (IntPtr)(&error));
            }
            Release(options);
            Release(source);
            if (_lcdLibrary == IntPtr.Zero)
                throw new GpuException("Metal LCD shader compilation failed: " + (ErrorDescription(error) ?? "unknown error"));
            var name = NewString(MetalShaders.FragmentLcdFunction);
            _fragmentLcdFunction = Send(_lcdLibrary, Sel("newFunctionWithName:"), name);
            Release(name);
            if (_fragmentLcdFunction == IntPtr.Zero)
                throw new GpuException($"Metal LCD shader function '{MetalShaders.FragmentLcdFunction}' was not found.");
        }
        return _fragmentLcdFunction;
    }

    internal static int TryGetPipelineCacheIndex(GpuPipelineKind kind, GpuBlendState blend, GpuTextureFormat format) =>
        (uint)kind < CachedPipelineCount && (uint)blend < 4u && (uint)format < 4u
            ? ((int)kind << 4) | ((int)blend << 2) | (int)format
            : -1;

    internal IntPtr Pipeline(GpuPipelineKind kind, GpuBlendState blend, GpuTextureFormat format)
    {
        if (kind == GpuPipelineKind.QuadGlass && _fragmentGlassFunction == IntPtr.Zero) kind = GpuPipelineKind.QuadFilter;
        int cacheIndex = TryGetPipelineCacheIndex(kind, blend, format);
        if ((uint)cacheIndex < (uint)_pipelineCache.Length)
        {
            var cached = Volatile.Read(ref _pipelineCache[cacheIndex]);
            if (cached != IntPtr.Zero) return cached;
        }
        lock (_pipelines)
        {
            if (_disposed) return IntPtr.Zero;
            if (_pipelines.TryGetValue((kind, blend, format), out var p))
            {
                if ((uint)cacheIndex < (uint)_pipelineCache.Length) Volatile.Write(ref _pipelineCache[cacheIndex], p);
                return p;
            }
            EnsureRenderArchive();
            var desc = New("MTLRenderPipelineDescriptor");
            try
            {
                bool isPerspective = kind == GpuPipelineKind.PerspectiveQuad;
                SendVoid(desc, Sel("setVertexFunction:"), isPerspective ? _perspectiveVertexFunction
                    : kind == GpuPipelineKind.TriangleMesh ? _triangleMeshVertexFunction
                    : kind == GpuPipelineKind.CircleRun ? _circleVertex
                    : kind == GpuPipelineKind.CapsuleRun ? _capsuleVertex : _vertexFunction);
                var frag = kind switch
                {
                    GpuPipelineKind.PerspectiveQuad => _perspectiveFragmentFunction,
                    GpuPipelineKind.TriangleMesh => _triangleMeshFragmentFunction,
                    GpuPipelineKind.CircleRun => _circleFragment,
                    GpuPipelineKind.CapsuleRun => _capsuleFragment,
                    GpuPipelineKind.QuadFast when _fragmentFastFunction != IntPtr.Zero => _fragmentFastFunction,
                    GpuPipelineKind.QuadSolid when _fragmentSolidFunction != IntPtr.Zero => _fragmentSolidFunction,
                    GpuPipelineKind.QuadFilter when _fragmentFilterFunction != IntPtr.Zero => _fragmentFilterFunction,
                    GpuPipelineKind.QuadGlass => _fragmentGlassFunction,
                    GpuPipelineKind.QuadLcd => EnsureFragmentLcdFunction(),
                    GpuPipelineKind.QuadFramebufferFetch when _fragmentFbFetchFunction != IntPtr.Zero => _fragmentFbFetchFunction,
                    _ => _fragmentFunction,
                };
                SendVoid(desc, Sel("setFragmentFunction:"), frag);
                var attachments = Send(desc, Sel("colorAttachments"));
                var a0 = Send(attachments, Sel("objectAtIndexedSubscript:"), 0UL);
                SendVoid(a0, Sel("setPixelFormat:"), Mtl.PixelFormat(format));
                if (blend == GpuBlendState.PremultipliedOver)
                {
                    SendBool(a0, Sel("setBlendingEnabled:"), 1);
                    SendVoid(a0, Sel("setSourceRGBBlendFactor:"), Mtl.BlendFactorOne);
                    SendVoid(a0, Sel("setSourceAlphaBlendFactor:"), Mtl.BlendFactorOne);
                    SendVoid(a0, Sel("setDestinationRGBBlendFactor:"), Mtl.BlendFactorOneMinusSourceAlpha);
                    SendVoid(a0, Sel("setDestinationAlphaBlendFactor:"), Mtl.BlendFactorOneMinusSourceAlpha);
                }
                else if (blend == GpuBlendState.Max)
                {
                    SendBool(a0, Sel("setBlendingEnabled:"), 1);
                    SendVoid(a0, Sel("setRgbBlendOperation:"), Mtl.BlendOperationMax);
                    SendVoid(a0, Sel("setAlphaBlendOperation:"), Mtl.BlendOperationMax);
                    SendVoid(a0, Sel("setSourceRGBBlendFactor:"), Mtl.BlendFactorOne);
                    SendVoid(a0, Sel("setSourceAlphaBlendFactor:"), Mtl.BlendFactorOne);
                    SendVoid(a0, Sel("setDestinationRGBBlendFactor:"), Mtl.BlendFactorOne);
                    SendVoid(a0, Sel("setDestinationAlphaBlendFactor:"), Mtl.BlendFactorOne);
                }
                else if (blend == GpuBlendState.LcdDualSource)
                {
                    SendBool(a0, Sel("setBlendingEnabled:"), 1);
                    SendVoid(a0, Sel("setSourceRGBBlendFactor:"), Mtl.BlendFactorOne);
                    SendVoid(a0, Sel("setSourceAlphaBlendFactor:"), Mtl.BlendFactorOne);
                    SendVoid(a0, Sel("setDestinationRGBBlendFactor:"), Mtl.BlendFactorOneMinusSource1Color);
                    SendVoid(a0, Sel("setDestinationAlphaBlendFactor:"), Mtl.BlendFactorOneMinusSource1Alpha);
                }
                IntPtr error = IntPtr.Zero;
                bool archiveHit = false;
                using (AutoreleasePool.Push())
                {
                    if (_binaryArchiveArray != IntPtr.Zero)
                    {
                        SendVoid(desc, Sel("setBinaryArchives:"), _binaryArchiveArray);
                        if (_binaryArchiveLoadedFromDisk)
                        {
                            // 先以 FailOnBinaryArchiveMiss 查盘上归档：命中时跳过后续归档追加与磁盘重写；
                            // 未命中则说明是后续版本/新页面首次遇到的 PSO，正常编译后后台增量写入归档，避免每次重启重复编译掉帧。
                            p = Send(_device, Sel("newRenderPipelineStateWithDescriptor:options:reflection:error:"),
                                desc, Mtl.PipelineOptionFailOnBinaryArchiveMiss, IntPtr.Zero, (IntPtr)(&error));
                            archiveHit = p != IntPtr.Zero;
                        }
                    }
                    if (p == IntPtr.Zero)
                    {
                        error = IntPtr.Zero;
                        p = Send(_device, Sel("newRenderPipelineStateWithDescriptor:error:"), desc, (IntPtr)(&error));
                    }
                    if (p == IntPtr.Zero && _binaryArchiveArray != IntPtr.Zero)
                    {
                        // 归档与驱动版本不兼容时回退无归档编译
                        SendVoid(desc, Sel("setBinaryArchives:"), IntPtr.Zero);
                        error = IntPtr.Zero;
                        p = Send(_device, Sel("newRenderPipelineStateWithDescriptor:error:"), desc, (IntPtr)(&error));
                    }
                    if (p == IntPtr.Zero)
                        throw new GpuException($"Could not create the {kind} pipeline: " + (ErrorDescription(error) ?? "unknown error"));
                    if (!archiveHit && _binaryArchive != IntPtr.Zero && _binaryArchivePath is not null)
                    {
                        TryPersistPipelineToArchive(desc);
                    }
                }
            }
            finally
            {
                Release(desc);
            }
            _pipelines[(kind, blend, format)] = p;
            if ((uint)cacheIndex < (uint)_pipelineCache.Length) Volatile.Write(ref _pipelineCache[cacheIndex], p);
            return p;
        }
    }

    void TryPersistPipelineToArchive(IntPtr desc)
    {
        string? archivePath = _binaryArchivePath;
        if (archivePath is null || _binaryArchive == IntPtr.Zero) return;

        // 复制描述符并在后台线程池完成 addRenderPipelineFunctionsWithDescriptor + serializeToURL，
        // 避免在主线程渲染通道内同步提取归档函数导致 120Hz 掉帧。
        IntPtr descCopy = Send(desc, Sel("copy"));
        if (descCopy == IntPtr.Zero) return;
        SendVoid(descCopy, Sel("setBinaryArchives:"), IntPtr.Zero);
        IntPtr retainedArchive = Retain(_binaryArchive);

        ThreadPool.UnsafeQueueUserWorkItem(static state =>
        {
            var (dev, archive, copy, path) = ((MetalDevice, IntPtr, IntPtr, string))state!;
            try
            {
                dev.AddAndFlushBinaryArchiveCore(archive, copy, path);
            }
            finally
            {
                using (AutoreleasePool.Push())
                {
                    Release(copy);
                    Release(archive);
                }
            }
        }, (this, retainedArchive, descCopy, archivePath));
    }

    void AddAndFlushBinaryArchiveCore(IntPtr archive, IntPtr descCopy, string archivePath)
    {
        bool shouldFlush = false;
        lock (s_binaryArchiveLock)
        {
            using (AutoreleasePool.Push())
            {
                try
                {
                    IntPtr err = IntPtr.Zero;
                    unsafe
                    {
                        if (SendByte(archive, Sel("addRenderPipelineFunctionsWithDescriptor:error:"), descCopy, (IntPtr)(&err)) == 0)
                            return;
                    }
                    _binaryArchiveDirty = true;
                    if (!_binaryArchiveFlushQueued)
                    {
                        _binaryArchiveFlushQueued = true;
                        shouldFlush = true;
                    }
                }
                catch
                {
                    return;
                }
            }
        }
        if (shouldFlush) FlushBinaryArchiveCore(archive, archivePath);
    }

    void FlushBinaryArchiveCore(IntPtr archive, string archivePath)
    {
        lock (s_binaryArchiveLock)
        {
            _binaryArchiveFlushQueued = false;
            if (!_binaryArchiveDirty) return;
            _binaryArchiveDirty = false;

            using (AutoreleasePool.Push())
            {
                string? tmpPath = null;
                try
                {
                    tmpPath = archivePath + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    var nsTmp = NewString(tmpPath);
                    var url = Send(Class("NSURL"), Sel("fileURLWithPath:"), nsTmp);
                    Release(nsTmp);
                    IntPtr err = IntPtr.Zero;
                    bool ok;
                    unsafe
                    {
                        ok = url != IntPtr.Zero && SendByte(archive, Sel("serializeToURL:error:"), url, (IntPtr)(&err)) != 0;
                    }
                    if (ok)
                    {
                        File.Move(tmpPath, archivePath, overwrite: true);
                    }
                    else if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch
                {
                    if (tmpPath is not null)
                    {
                        try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                    }
                }
            }
        }
    }

    internal IntPtr GetComputeSolidPipeline()
    {
        lock (_pipelines)
        {
            if (_disposed || !ComputeSolidEnabled) return IntPtr.Zero;
            if (_computeSolidAttempted) return _computeSolidPipeline;
            _computeSolidAttempted = true;
            using (AutoreleasePool.Push())
            {
                var p = Send(_device, Sel("newComputePipelineStateWithFunction:error:"), _computeSolidFunction, IntPtr.Zero);
                if (p != IntPtr.Zero && SendULong(p, Sel("maxTotalThreadsPerThreadgroup")) < 256)
                {
                    Release(p);
                    return IntPtr.Zero;
                }
                return _computeSolidPipeline = p;
            }
        }
    }

    IntPtr NewFunction(string name)
    {
        var f = TryNewFunction(name);
        if (f == IntPtr.Zero) throw new GpuException($"Metal function '{name}' not found.");
        return f;
    }

    IntPtr TryNewFunction(string name)
    {
        var s = NewString(name);
        var f = Send(_library, Sel("newFunctionWithName:"), s);
        Release(s);
        return f;
    }

    IntPtr CreateSampler(ulong filter)
    {
        var d = New("MTLSamplerDescriptor");
        SendVoid(d, Sel("setMinFilter:"), filter);
        SendVoid(d, Sel("setMagFilter:"), filter);
        SendVoid(d, Sel("setSAddressMode:"), Mtl.SamplerAddressClampToEdge);
        SendVoid(d, Sel("setTAddressMode:"), Mtl.SamplerAddressClampToEdge);
        var s = Send(_device, Sel("newSamplerStateWithDescriptor:"), d);
        Release(d);
        return s;
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(MetalDevice));
    }

    public override void Dispose()
    {
        lock (_pipelines)
        {
            if (_disposed) return;
            WaitIdle();
            _disposed = true;
            foreach (var p in _pipelines.Values) Release(p);
            _pipelines.Clear();
            Array.Clear(_pipelineCache, 0, _pipelineCache.Length);
        }
        for (int i = 0; i < _freeCommandLists.Count; i++) _freeCommandLists[i].ReleasePooledResources();
        _freeCommandLists.Clear();
        foreach (var c in _freeChunks) ReleaseChunk(c);
        _freeChunks.Clear();
        _freeChunkBytes = 0;
        foreach (var s in _samplers) Release(s);
        Release(_vertexFunction);
        if (_circleVertex != IntPtr.Zero) Release(_circleVertex);
        if (_circleFragment != IntPtr.Zero) Release(_circleFragment);
        if (_capsuleVertex != IntPtr.Zero) Release(_capsuleVertex);
        if (_capsuleFragment != IntPtr.Zero) Release(_capsuleFragment);
        Release(_fragmentFunction);
        if (_perspectiveVertexFunction != IntPtr.Zero) Release(_perspectiveVertexFunction);
        if (_perspectiveFragmentFunction != IntPtr.Zero) Release(_perspectiveFragmentFunction);
        if (_triangleMeshVertexFunction != IntPtr.Zero) Release(_triangleMeshVertexFunction);
        if (_triangleMeshFragmentFunction != IntPtr.Zero) Release(_triangleMeshFragmentFunction);
        if (_fragmentFastFunction != IntPtr.Zero) Release(_fragmentFastFunction);
        if (_fragmentSolidFunction != IntPtr.Zero) Release(_fragmentSolidFunction);
        if (_computeSolidPipeline != IntPtr.Zero) Release(_computeSolidPipeline);
        if (_computeSolidFunction != IntPtr.Zero) Release(_computeSolidFunction);
        if (_fragmentFilterFunction != IntPtr.Zero) Release(_fragmentFilterFunction);
        if (_fragmentGlassFunction != IntPtr.Zero) Release(_fragmentGlassFunction);
        if (_fragmentLcdFunction != IntPtr.Zero) Release(_fragmentLcdFunction);
        if (_fragmentFbFetchFunction != IntPtr.Zero) Release(_fragmentFbFetchFunction);
        if (_binaryArchive != IntPtr.Zero && _binaryArchivePath is not null)
            FlushBinaryArchiveCore(_binaryArchive, _binaryArchivePath);
        if (_binaryArchiveArray != IntPtr.Zero) Release(_binaryArchiveArray);
        if (_binaryArchive != IntPtr.Zero) Release(_binaryArchive);
        if (_lcdLibrary != IntPtr.Zero) Release(_lcdLibrary);
        Release(_library);
        Release(_queue);
        Release(_device);
    }
}

/// <summary>上传环中的一块共享内存缓冲。</summary>
internal sealed class UploadChunk
{
    public UploadChunk(IntPtr buffer, int size)
    {
        Buffer = buffer;
        Size = size;
        Contents = ObjC.Send(buffer, ObjC.Sel("contents"));
        Wrapper = new MetalBuffer(buffer, size);
    }

    public IntPtr Buffer { get; }
    public int Size { get; }
    public IntPtr Contents { get; }
    public MetalBuffer Wrapper { get; }
    public int Used;
    public long LastUsedSeq;
    // 随 MTLBuffer 一起归还；GPU 完成消费之前缓冲块不进入空闲池。
    internal MetalCommandList.RowStamp[]? Rows;
}

internal sealed class MetalBuffer : GpuBuffer
{
    public MetalBuffer(IntPtr handle, int length) : base(length) => Handle = handle;
    public IntPtr Handle { get; }

    // 上传块由设备的复用池持有并在设备释放时释放
    protected override void Release() { }
}

internal sealed class MetalTexture : GpuTexture
{
    readonly bool _owned;
    IntPtr _handle;
    IntPtr _ownedIoSurface;

    public MetalTexture(IntPtr handle, int width, int height, GpuTextureFormat format, GpuTextureUsage usage, bool owned, IntPtr ownedIoSurface = default, bool directCpuUpload = false)
        : base(width, height, format, usage)
    {
        _handle = handle;
        _owned = owned;
        _ownedIoSurface = ownedIoSurface;
        DirectCpuUpload = directCpuUpload;
    }

    public IntPtr Handle => Volatile.Read(ref _handle);

    internal IntPtr RequireHandle()
    {
        var handle = Volatile.Read(ref _handle);
        if (IsDisposed || handle == IntPtr.Zero)
            throw new GpuException("Attempted to use a disposed Metal texture.");
        return handle;
    }

    /// <summary>统一内存上用共享存储、由 replaceRegion 立即从 CPU 写入。</summary>
    public bool DirectCpuUpload { get; }

    internal bool WritableDrawable { get; init; }

    internal ulong LastGpuUseSerial;

    protected override void Release()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (_owned && handle != IntPtr.Zero) ObjC.Release(handle);
        var ioSurface = Interlocked.Exchange(ref _ownedIoSurface, IntPtr.Zero);
        if (ioSurface != IntPtr.Zero) ObjC.CFRelease(ioSurface);
    }
}
