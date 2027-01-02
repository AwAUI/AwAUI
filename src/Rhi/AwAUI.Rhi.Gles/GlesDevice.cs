using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Gles.Interop;
using static AwAUI.Rhi.Gles.Interop.GlConstants;

namespace AwAUI.Rhi.Gles;

/// <summary>创建 <see cref="GlesDevice"/> 时选择 EGL 原生显示的方式。</summary>
public enum GlesDisplayKind
{
    /// <summary><c>EGL_DEFAULT_DISPLAY</c>：Android、ANGLE，以及由 EGL 自己打开默认 X / Wayland 连接的桌面实现。</summary>
    Default,
    /// <summary>X11：<see cref="Create(IntPtr, GlesDisplayKind)"/> 的参数是 Xlib 的 <c>Display*</c>。</summary>
    X11,
    /// <summary>Wayland：参数是 <c>wl_display*</c>。</summary>
    Wayland,
}

/// <summary>
/// OpenGL ES 3.0（EGL）实现的 <see cref="GpuDevice"/>：一个 EGLDisplay、一个 ES 3.0 上下文、运行时编译的 GLSL 固定管线。
/// 用 <see cref="IsSupported"/> / <see cref="TryCreate"/> 探测；没有 EGL 或 ES3 时 <see cref="IsSupported"/> 为 false、
/// <see cref="Create()"/> 抛 <see cref="PlatformNotSupportedException"/>，组合根因此可以回退到软件后端。
/// <para>
/// <b>线程模型</b>：与 RHI 的约定相同，设备、它创建的纹理 / 交换链与命令列表只在一个线程（渲染线程）上使用。
/// 上下文在创建线程上被 make current 并一直保持；所有 GL 调用都要求上下文 current，交换链呈现期间临时切换到窗口表面，
/// 之后立即切回设备的离屏表面。从其他线程调用 <see cref="BeginCommands"/> 会抛 <see cref="InvalidOperationException"/>。
/// </para>
/// <para>
/// <b>显示</b>：上下文绑定在一个 EGLDisplay 上。渲染到 X11 / Wayland 窗口时，必须用窗口所属的原生显示创建设备
/// （<see cref="CreateForSurface"/> 或 <see cref="Create(IntPtr, GlesDisplayKind)"/>），否则 <see cref="CreateSwapchain"/>
/// 会抛 <see cref="NotSupportedException"/>（不同原生连接对应不同的 EGLDisplay，纹理与上下文不共享）。
/// </para>
/// <para>
/// <b>Android 窗口</b>：默认每帧独立同步。创建设备前可通过 AppContext 开关
/// <c>AwAUI.Rhi.Gles.BatchAndroidWindowFences</c> 允许相邻两帧共用完成点，以减少驱动调用；
/// 这可能使等待前一帧时也等待后一帧，建议先在目标设备验证长尾延迟。
/// </para>
/// <para>
/// <b>上下文丢失</b>：EGL 报 <c>EGL_CONTEXT_LOST</c> 或 GL 报 <c>GL_CONTEXT_LOST</c> 时触发 <see cref="GpuDevice.DeviceLost"/>，
/// 之后所有操作抛 <see cref="GpuException"/>，调用方应丢弃全部设备资源并重建设备（与 Metal 设备丢失相同）。
/// </para>
/// </summary>
public sealed class GlesDevice : GpuDevice
{
    /// <summary>同时在 GPU 上执行的命令列表上限；超出时 <see cref="BeginCommands"/> 等待最早的一个完成。</summary>
    internal const int MaxFramesInFlight = 3;
    const int AndroidWindowFramesInFlight = 2;
    internal EglWindowSync? WindowSync { get; }

    /// <summary>quad 管线单次 Uniforms 的上限（<see cref="GpuRenderPass.SetUniforms"/> 的上限是 4 KB）。</summary>
    internal const int UniformBufferSize = 4096;

    /// <summary>UBO 环形缓冲默认容量（64 KB = 256 个 256B 槽位，避免同帧多次 SetUniforms 触发驱动隐式同步停顿）。</summary>
    internal const int DefaultUniformBufferRingSize = 65536;

    internal const uint GlInvalidIndex = 0xFFFFFFFF;

    const uint ProgramBinaryCacheMagic = 0x41574742u; // 'AWGB'
    const uint ProgramBinaryCacheVersion = 1u;
    const int MaxProgramBinaryBytes = 16 * 1024 * 1024;

    readonly EglApi _egl;
    readonly GlesApi _gl;
    readonly IntPtr _display;
    readonly IntPtr _config;
    readonly IntPtr _context;
    readonly IntPtr _offscreenSurface;
    IntPtr _currentEglSurface;
    readonly Queue<GlesSubmission> _inFlight = new();
    readonly string _name;
    readonly string _glVendor;
    readonly string _glVersion;
    readonly bool _supportsDmaBufImport;
    readonly bool _supportsDmaBufModifiers;
    readonly bool _supportsHardwareBufferImport;
    readonly bool _supportsFramebufferFetchExt;
    readonly bool _supportsFramebufferFetchArm;
    readonly GpuDeviceInteropInfo _interopInfo;
    string? _programBinaryCacheDir;
    int _program;
    int _quadFastProgram;
    int _windowSolidProgram;
    bool _windowSolidUnavailable;
    int _quadFilterProgram;
    int _quadGlassProgram;
    int _framebufferFetchProgram;
    int _perspectiveProgram;
    int _triangleMeshProgram;
    int _uniformBuffer;
    int _uniformBufferAlignment = 256;
    int _uniformBufferCapacity = UniformBufferSize;
    int _uniformBufferOffset;
    int _samplerNearest;
    int _samplerLinear;
    int _clipPlaceholderTexture;
    GlesCommandList? _reusableCommandList;
    bool _disposed;
    bool _lost;

    GlesDevice(EglApi egl, GlesApi gl, IntPtr display, IntPtr config, IntPtr context, IntPtr offscreenSurface)
    {
        _egl = egl;
        _gl = gl;
        _display = display;
        _config = config;
        _context = context;
        _offscreenSurface = offscreenSurface;
        _currentEglSurface = offscreenSurface;
        _name = gl.GetStringValue(GL_RENDERER) ?? "OpenGL ES";
        _glVendor = gl.GetStringValue(GL_VENDOR) ?? string.Empty;
        _glVersion = gl.GetStringValue(GL_VERSION) ?? string.Empty;
        string glExtensions = gl.GetStringValue(GL_EXTENSIONS) ?? string.Empty;
        string eglExtensions = egl.QueryExtensions(display);
        if (OperatingSystem.IsAndroid() && HasExtensionToken(eglExtensions, "EGL_KHR_fence_sync")
            && HasExtensionToken(glExtensions, "GL_OES_EGL_sync"))
            WindowSync = EglWindowSync.TryLoad(egl, display);
        // 严格按空格边界匹配相干的 Framebuffer Fetch 扩展（避免误匹配 GL_EXT_shader_framebuffer_fetch_non_coherent）
        _supportsFramebufferFetchExt = HasExtensionToken(glExtensions, "GL_EXT_shader_framebuffer_fetch");
        _supportsFramebufferFetchArm = !_supportsFramebufferFetchExt && HasExtensionToken(glExtensions, "GL_ARM_shader_framebuffer_fetch");
        bool hasEglImageTarget = gl.HasEglImageTargetTexture2DOes
                                 && (glExtensions.Contains("GL_OES_EGL_image") || glExtensions.Contains("GL_OES_EGL_image_external"));
        bool hasEglImageBase = egl.CreateImageKhr is not null
                               && (eglExtensions.Contains("EGL_KHR_image_base") || eglExtensions.Contains("EGL_KHR_image"));
        _supportsDmaBufImport = hasEglImageTarget && hasEglImageBase && eglExtensions.Contains("EGL_EXT_image_dma_buf_import");
        _supportsDmaBufModifiers = _supportsDmaBufImport && eglExtensions.Contains("EGL_EXT_image_dma_buf_import_modifiers");
        _supportsHardwareBufferImport = hasEglImageTarget && hasEglImageBase && eglExtensions.Contains("EGL_ANDROID_image_native_buffer");
        _interopInfo = BuildInteropInfo(context, _supportsDmaBufImport, _supportsHardwareBufferImport);
        try
        {
            InitializeGl();
        }
        catch
        {
            ReleaseGlObjects();
            throw;
        }
        Capabilities = new GpuCapabilities(
            QueryMaxTextureSize(),
            supportsGpuTimestamps: false,
            supportsFramebufferFetch: _framebufferFetchProgram != 0,
            supportsFusedFilterLayer: true,
            supportsSpecializedPipelines: true,
            supportsPerspectiveQuad: true)
        {
            SupportsTriangleMesh = true,
        };
    }

    static bool HasExtensionToken(string extensions, string token)
    {
        if (string.IsNullOrEmpty(extensions)) return false;
        int start = 0;
        while (start < extensions.Length)
        {
            int idx = extensions.IndexOf(token, start, StringComparison.Ordinal);
            if (idx < 0) return false;
            bool leftOk = idx == 0 || extensions[idx - 1] == ' ';
            int end = idx + token.Length;
            bool rightOk = end == extensions.Length || extensions[end] == ' ';
            if (leftOk && rightOk) return true;
            start = idx + 1;
        }
        return false;
    }

    // ------------------------------------------------------------------ 探测与创建

    /// <summary>当前进程能否创建 OpenGL ES 3.0 设备（有 EGL 库且 EGL 默认显示可初始化）。</summary>
    public static bool IsSupported => s_supported.Value;

    static readonly Lazy<bool> s_supported = new(() =>
    {
        try
        {
            var egl = EglApi.TryLoad();
            if (egl is null) return false;
            var display = egl.GetDisplayFor(EglNativeDisplayKind.Default, IntPtr.Zero);
            if (display == IntPtr.Zero) return false;
            if (egl.Initialize(display, out _, out _) == 0)
            {
                egl.GetError();
                return false;
            }
            egl.Terminate(display);
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch (BadImageFormatException) { return false; }
    });

    /// <summary>创建使用 <c>EGL_DEFAULT_DISPLAY</c> 的设备；不支持时抛 <see cref="PlatformNotSupportedException"/>。</summary>
    public static GlesDevice Create() => Create(IntPtr.Zero, GlesDisplayKind.Default);

    /// <summary>用指定的原生显示创建 ES 3.0 设备（X11 传 <c>Display*</c>，Wayland 传 <c>wl_display*</c>）。</summary>
    public static GlesDevice Create(IntPtr nativeDisplay, GlesDisplayKind kind) =>
        CreateCore(nativeDisplay, kind, preferredConfigAttributes: null);

    /// <summary>
    /// 实现：<paramref name="preferredConfigAttributes"/> 非 null 时优先用它选择上下文配置。窗口呈现必须让
    /// 上下文与窗口表面的 EGL config 一致（EGL 对 config 不匹配的 <c>eglMakeCurrent</c> 报 <c>EGL_BAD_MATCH</c>），
    /// 因此 <see cref="CreateForSurface"/> 会把窗口的配置属性传进来。
    /// </summary>
    static GlesDevice CreateCore(IntPtr nativeDisplay, GlesDisplayKind kind, int[]? preferredConfigAttributes)
    {
        var egl = EglApi.TryLoad()
                  ?? throw new PlatformNotSupportedException("EGL is not available (libEGL.so.1 / libEGL.so / libEGL.dylib / libEGL.dll).");
        var glesModule = NativeLibraryLoader.TryLoad(GlesApi.LibraryNames);
        var gl = GlesApi.TryLoad(egl, glesModule)
                 ?? throw new PlatformNotSupportedException("The OpenGL ES 3.0 entry points are not available.");

        var eglKind = kind switch
        {
            GlesDisplayKind.X11 => EglNativeDisplayKind.X11,
            GlesDisplayKind.Wayland => EglNativeDisplayKind.Wayland,
            _ => EglNativeDisplayKind.Default,
        };
        var display = egl.GetDisplayFor(eglKind, nativeDisplay);
        if (display == IntPtr.Zero)
        {
            egl.GetError();
            throw new PlatformNotSupportedException("Could not obtain an EGL display for the requested native display.");
        }
        if (egl.Initialize(display, out _, out _) == 0)
        {
            int error = egl.GetError();
            throw new PlatformNotSupportedException($"Could not initialize EGL (0x{error:X4}).");
        }

        IntPtr config = IntPtr.Zero;
        IntPtr context = IntPtr.Zero;
        IntPtr offscreen = IntPtr.Zero;
        try
        {
            if (egl.BindApi(EglConstants.EGL_OPENGL_ES_API) == 0)
                throw new GpuException("eglBindAPI(EGL_OPENGL_ES_API) failed.");

            context = CreateContext(egl, display, preferredConfigAttributes, out config);
            if (context == IntPtr.Zero)
                throw new PlatformNotSupportedException("EGL does not offer an OpenGL ES 3.0 config.");

            if (!MakeCurrent(egl, display, context, config, out offscreen))
                throw new GpuException("Could not make the EGL context current (neither surfaceless nor a matching pbuffer works).");

            return new GlesDevice(egl, gl, display, config, context, offscreen);
        }
        catch
        {
            if (offscreen != IntPtr.Zero) egl.DestroySurface(display, offscreen);
            if (context != IntPtr.Zero) egl.DestroyContext(display, context);
            egl.Terminate(display);
            throw;
        }
    }

    /// <summary>
    /// 按表面的能力选择原生显示创建设备：Wayland → <c>wl_display</c>，X11 → <c>Display*</c>，
    /// Android / HarmonyOS / Win32（ANGLE）→ <c>EGL_DEFAULT_DISPLAY</c>。
    /// </summary>
    public static GlesDevice CreateForSurface(NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        if (surface.GetFeature<IWlEglSurface>() is { } wayland)
            return CreateCore(wayland.WlDisplay, GlesDisplayKind.Wayland, EglConfigAttributes.BuildWindow(IntPtr.Zero, alpha: true));
        if (surface.GetFeature<IX11WindowSurface>() is { } x11)
            // 用与 GlesSwapchain 相同的属性选择配置（带 VisualID 时只按视觉约束）
            return CreateCore(x11.Display, GlesDisplayKind.X11, EglConfigAttributes.BuildWindow(x11.VisualId, x11.VisualId == IntPtr.Zero));
        if (surface.GetFeature<IAndroidWindowSurface>() is not null
            || surface.GetFeature<IOhosWindowSurface>() is not null
            || surface.GetFeature<IWin32WindowSurface>() is not null)
            return CreateCore(IntPtr.Zero, GlesDisplayKind.Default, EglConfigAttributes.BuildWindow(IntPtr.Zero, alpha: true));
        throw new NotSupportedException(
            "The GLES device needs a surface that provides IWlEglSurface, IX11WindowSurface, IAndroidWindowSurface, IOhosWindowSurface or IWin32WindowSurface.");
    }

    /// <summary>尝试创建设备；不支持时返回 null。</summary>
    public static GlesDevice? TryCreate()
    {
        if (!IsSupported) return null;
        try { return Create(); }
        catch (PlatformNotSupportedException) { return null; }
        catch (GpuException) { return null; }
    }

    static IntPtr CreateContext(EglApi egl, IntPtr display, int[]? preferredAttributes, out IntPtr config)
    {
        config = IntPtr.Zero;
        var candidates = new List<int[]>(5);
        if (preferredAttributes is not null) candidates.Add(preferredAttributes);   // 窗口表面的配置：必须与交换链一致
        candidates.Add(EglConfigAttributes.BuildPbuffer(true));
        candidates.Add(EglConfigAttributes.BuildPbuffer(false));
        candidates.Add(EglConfigAttributes.BuildWindow(IntPtr.Zero, true));
        candidates.Add(EglConfigAttributes.BuildWindow(IntPtr.Zero, false));
        var contextAttributes = EglConfigAttributes.BuildContext();
        foreach (var attributes in candidates)
        {
            if (!TryChooseConfig(egl, display, attributes, out var candidate)) continue;
            var context = egl.CreateContext(display, candidate, EglConstants.EGL_NO_CONTEXT, contextAttributes);
            if (context != IntPtr.Zero)
            {
                config = candidate;
                return context;
            }
            ClearEglErrors(egl);
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// 让上下文 current：优先 surfaceless（不动窗口系统），不支持时建 1×1 pbuffer 作为离屏表面。
    /// pbuffer 必须使用与上下文**相同**的 EGL config，否则 <c>eglMakeCurrent</c> 报 <c>EGL_BAD_MATCH</c>
    /// （窗口表面路径因此用窗口配置创建上下文，见 <see cref="CreateForSurface"/>）。
    /// </summary>
    static bool MakeCurrent(EglApi egl, IntPtr display, IntPtr context, IntPtr config, out IntPtr offscreen)
    {
        offscreen = IntPtr.Zero;
        if (egl.MakeCurrent(display, EglConstants.EGL_NO_SURFACE, EglConstants.EGL_NO_SURFACE, context) != 0)
            return true;
        ClearEglErrors(egl);

        if (config != IntPtr.Zero && ConfigSupportsPbuffer(egl, display, config))
        {
            var pbuffer = egl.CreatePbufferSurface(display, config, EglConfigAttributes.BuildPbufferSurface(1, 1));
            if (pbuffer != IntPtr.Zero)
            {
                if (egl.MakeCurrent(display, pbuffer, pbuffer, context) != 0)
                {
                    offscreen = pbuffer;
                    return true;
                }
                egl.DestroySurface(display, pbuffer);
            }
        }
        ClearEglErrors(egl);
        return false;
    }

    static bool ConfigSupportsPbuffer(EglApi egl, IntPtr display, IntPtr config)
    {
        if (egl.GetConfigAttrib is null) return true;   // 无法查询时直接尝试
        if (egl.GetConfigAttrib(display, config, EglConstants.EGL_SURFACE_TYPE, out int surfaceType) == 0)
            return false;
        return (surfaceType & EglConstants.EGL_PBUFFER_BIT) != 0;
    }

    static bool TryChooseConfig(EglApi egl, IntPtr display, int[] attributes, out IntPtr config)
    {
        config = IntPtr.Zero;
        if (egl.ChooseConfig(display, attributes, IntPtr.Zero, 0, out int count) == 0 || count <= 0)
        {
            ClearEglErrors(egl);
            return false;
        }
        var configs = new IntPtr[count];
        fixed (IntPtr* p = configs)
        {
            if (egl.ChooseConfig(display, attributes, (IntPtr)p, count, out int written) == 0 || written <= 0)
            {
                ClearEglErrors(egl);
                return false;
            }
            config = configs[0];
            return true;
        }
    }

    static void ClearEglErrors(EglApi egl)
    {
        for (int i = 0; i < 8; i++)
            if (egl.GetError() == EglConstants.EGL_SUCCESS) return;
    }

    // ------------------------------------------------------------------ GL 初始化

    void InitializeGl()
    {
        _gl.GetIntegerv(GL_MAJOR_VERSION, out int major);
        if (major != 0 && major < 3)
            throw new PlatformNotSupportedException($"OpenGL ES {major}.x is not supported; AwAUI requires OpenGL ES 3.0.");

        if (_gl.HasProgramBinary)
        {
            _gl.GetIntegerv(GL_NUM_PROGRAM_BINARY_FORMATS, out int binaryFormats);
            if (binaryFormats > 0)
                _programBinaryCacheDir = ResolveProgramBinaryCacheDirectory();
        }

        // 仅在启动时预编译最轻量的 QuadFast（常规 UI 覆盖 >95% 绘制，且可验证驱动 GLSL 编译链路正常）；
        // 通用 Quad / QuadFilter / QuadGlass / PerspectiveQuad 按需惰性编译，配合程序二进制磁盘缓存大幅缩短移动端冷启动时间。
        _quadFastProgram = CreateProgramForKind(GpuPipelineKind.QuadFast);

        // 若驱动声明相干的 Framebuffer Fetch 扩展则尝试编译 FBF 管线；编译失败时优雅回退到 DstCopy，绝不影响设备启动。
        if (_supportsFramebufferFetchExt || _supportsFramebufferFetchArm)
        {
            try
            {
                _framebufferFetchProgram = CreateProgramForKind(GpuPipelineKind.QuadFramebufferFetch);
            }
            catch
            {
                _framebufferFetchProgram = 0;
                _gl.GetError();
            }
        }
        _gl.UseProgram(_quadFastProgram);

        _gl.GetIntegerv(GL_UNIFORM_BUFFER_OFFSET_ALIGNMENT, out int uboAlign);
        _uniformBufferAlignment = Math.Max(uboAlign > 0 ? NextPowerOfTwo(uboAlign) : 256, 256);
        _uniformBufferCapacity = _gl.HasBindBufferRange
            ? Math.Max(DefaultUniformBufferRingSize, _uniformBufferAlignment * 256)
            : UniformBufferSize;
        _uniformBufferOffset = 0;

        _gl.GenBuffers(1, out _uniformBuffer);
        _gl.BindBuffer(GL_UNIFORM_BUFFER, _uniformBuffer);
        unsafe { _gl.BufferData(GL_UNIFORM_BUFFER, (IntPtr)_uniformBufferCapacity, IntPtr.Zero, GL_STREAM_DRAW); }
        _gl.BindBufferBase(GL_UNIFORM_BUFFER, 0, _uniformBuffer);

        _samplerNearest = CreateSampler(GL_NEAREST);
        _samplerLinear = CreateSampler(GL_LINEAR);
        _clipPlaceholderTexture = CreateClipPlaceholderTexture();
        CheckGl("device initialization");
    }

    static int NextPowerOfTwo(int value)
    {
        if (value <= 1) return 1;
        value--;
        value |= value >> 1;
        value |= value >> 2;
        value |= value >> 4;
        value |= value >> 8;
        value |= value >> 16;
        return value + 1;
    }

    internal int GetOrCreateProgram(GpuPipelineKind kind, out bool changedCurrentProgram)
    {
        changedCurrentProgram = false;
        switch (kind)
        {
            case GpuPipelineKind.QuadSolid:
                if (_windowSolidProgram != 0) return _windowSolidProgram;
                if (_windowSolidUnavailable) return _quadFastProgram;
                try
                {
                    _windowSolidProgram = CreateProgramForKind(kind);
                    changedCurrentProgram = true;
                    return _windowSolidProgram;
                }
                catch (GpuException)
                {
                    // 不支持特化着色器的驱动继续使用已经编译的 QuadFast。
                    _windowSolidUnavailable = true;
                    if (_gl.GetError() == GL_CONTEXT_LOST) { MarkLost(); throw; }
                    return _quadFastProgram;
                }
            case GpuPipelineKind.QuadFast:
                if (_quadFastProgram != 0) return _quadFastProgram;
                _quadFastProgram = CreateProgramForKind(GpuPipelineKind.QuadFast);
                changedCurrentProgram = true;
                return _quadFastProgram;
            case GpuPipelineKind.Quad:
                if (_program != 0) return _program;
                _program = CreateProgramForKind(GpuPipelineKind.Quad);
                changedCurrentProgram = true;
                return _program;
            case GpuPipelineKind.QuadFilter:
                if (_quadFilterProgram != 0) return _quadFilterProgram;
                _quadFilterProgram = CreateProgramForKind(GpuPipelineKind.QuadFilter);
                changedCurrentProgram = true;
                return _quadFilterProgram;
            case GpuPipelineKind.QuadGlass:
                if (_quadGlassProgram != 0) return _quadGlassProgram;
                _quadGlassProgram = CreateProgramForKind(GpuPipelineKind.QuadGlass);
                changedCurrentProgram = true;
                return _quadGlassProgram;
            case GpuPipelineKind.QuadFramebufferFetch:
                if (_framebufferFetchProgram != 0) return _framebufferFetchProgram;
                if (_program == 0)
                {
                    _program = CreateProgramForKind(GpuPipelineKind.Quad);
                    changedCurrentProgram = true;
                }
                return _program;
            case GpuPipelineKind.PerspectiveQuad:
                if (_perspectiveProgram != 0) return _perspectiveProgram;
                _perspectiveProgram = CreateProgramForKind(GpuPipelineKind.PerspectiveQuad);
                changedCurrentProgram = true;
                return _perspectiveProgram;
            case GpuPipelineKind.TriangleMesh:
                if (_triangleMeshProgram != 0) return _triangleMeshProgram;
                _triangleMeshProgram = CreateProgramForKind(GpuPipelineKind.TriangleMesh);
                changedCurrentProgram = true;
                return _triangleMeshProgram;
            default:
                throw new NotSupportedException($"The GLES backend does not implement the {kind} pipeline.");
        }
    }

    int CreateProgramForKind(GpuPipelineKind kind)
    {
        string vertexSource;
        string fragmentSource;
        if (kind == GpuPipelineKind.QuadFramebufferFetch)
        {
            vertexSource = GlesShaders.VertexSource;
            fragmentSource = GlesShaders.BuildFramebufferFetchFragmentSource(useArmExtension: _supportsFramebufferFetchArm);
        }
        else if (!GlesShaders.TryGet(kind, out vertexSource, out fragmentSource))
        {
            throw new NotSupportedException($"The GLES backend does not implement the {kind} pipeline.");
        }

        int program = LinkProgram(vertexSource, fragmentSource);
        _gl.UseProgram(program);
        // 采样器单元：0..3 与 Metal 的纹理槽位一一对应，4 是裁剪形状数组。
        SetSamplerUniform(program, "coverageTex", GpuQuadUniforms.CoverageTextureSlot);
        SetSamplerUniform(program, "lutTex", GpuQuadUniforms.GradientTextureSlot);
        SetSamplerUniform(program, "clipTex", GpuQuadUniforms.ClipTextureSlot);
        SetSamplerUniform(program, "dstTex", GpuQuadUniforms.DstTextureSlot);
        SetSamplerUniform(program, "clipShapesTex", 4);
        BindQuadUniformsBlock(program);
        return program;
    }

    int LinkProgram(string vertexSource, string fragmentSource)
    {
        string? cachePath = _programBinaryCacheDir is not null
            ? Path.Combine(_programBinaryCacheDir, ComputeProgramCacheKey(vertexSource, fragmentSource) + ".bin")
            : null;
        if (cachePath is not null && TryLoadProgramBinary(cachePath, out int cachedProgram))
            return cachedProgram;

        int vertex = CompileShader(GL_VERTEX_SHADER, vertexSource);
        int fragment = -1;
        int program = 0;
        try
        {
            fragment = CompileShader(GL_FRAGMENT_SHADER, fragmentSource);
            program = _gl.CreateProgram();
            if (program == 0) throw new GpuException("glCreateProgram failed.");
            _gl.AttachShader(program, vertex);
            _gl.AttachShader(program, fragment);
            if (cachePath is not null)
                _gl.ProgramParameteri(program, GL_PROGRAM_BINARY_RETRIEVABLE_HINT, 1);
            _gl.LinkProgram(program);
            _gl.GetProgramiv(program, GL_LINK_STATUS, out int linked);
            if (linked == 0)
            {
                string log = ProgramLog(program);
                _gl.DeleteProgram(program);
                throw new GpuException("GLSL link failed: " + log);
            }
            if (cachePath is not null)
                TrySaveProgramBinary(program, cachePath);
            return program;
        }
        finally
        {
            _gl.DeleteShader(vertex);
            if (fragment != -1) _gl.DeleteShader(fragment);
        }
    }

    static string? ResolveProgramBinaryCacheDirectory()
    {
        try
        {
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(baseDir))
                baseDir = Path.GetTempPath();
            if (string.IsNullOrEmpty(baseDir)) return null;
            return Path.Combine(baseDir, "AwAUI", "gles-shader-cache");
        }
        catch
        {
            return null;
        }
    }

    string ComputeProgramCacheKey(string vertexSource, string fragmentSource)
    {
        // 双 64 位 FNV-1a（128 位指纹）覆盖驱动厂商/渲染器/版本及完整着色器源码，驱动升级或源码变更时自动失效。
        ulong h1 = 14695981039346656037UL;
        ulong h2 = 0x6C62272E07BB0142UL;
        HashString(ref h1, ref h2, _glVendor);
        HashString(ref h1, ref h2, _name);
        HashString(ref h1, ref h2, _glVersion);
        HashString(ref h1, ref h2, vertexSource);
        HashString(ref h1, ref h2, fragmentSource);
        return h1.ToString("x16", System.Globalization.CultureInfo.InvariantCulture)
             + h2.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
    }

    static void HashString(ref ulong h1, ref ulong h2, string value)
    {
        const ulong prime1 = 1099511628211UL;
        const ulong prime2 = 0x100000001B3UL;
        for (int i = 0; i < value.Length; i++)
        {
            uint ch = value[i];
            h1 ^= ch;
            h1 *= prime1;
            h2 ^= ch ^ 0x9E3779B9u;
            h2 *= prime2;
        }
        h1 ^= 0xFFu;
        h1 *= prime1;
        h2 ^= 0x5Au;
        h2 *= prime2;
    }

    bool TryLoadProgramBinary(string cachePath, out int program)
    {
        program = 0;
        byte[] fileBytes;
        try
        {
            if (!File.Exists(cachePath)) return false;
            var info = new FileInfo(cachePath);
            if (info.Length < 16 || info.Length > MaxProgramBinaryBytes + 16) return false;
            fileBytes = File.ReadAllBytes(cachePath);
        }
        catch
        {
            return false;
        }

        if (fileBytes.Length < 16) return false;
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.AsSpan(0, 4));
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.AsSpan(4, 4));
        uint binaryFormat = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.AsSpan(8, 4));
        int binaryLength = BinaryPrimitives.ReadInt32LittleEndian(fileBytes.AsSpan(12, 4));
        if (magic != ProgramBinaryCacheMagic || version != ProgramBinaryCacheVersion
            || binaryLength <= 0 || binaryLength != fileBytes.Length - 16)
        {
            TryDeleteFile(cachePath);
            return false;
        }

        int candidate = _gl.CreateProgram();
        if (candidate == 0) return false;
        _gl.GetError(); // 清掉先前无关错误
        fixed (byte* p = fileBytes)
            unsafe { _gl.ProgramBinary(candidate, binaryFormat, (IntPtr)(p + 16), binaryLength); }

        uint err = _gl.GetError();
        _gl.GetProgramiv(candidate, GL_LINK_STATUS, out int linked);
        if (err == GL_NO_ERROR && linked != 0)
        {
            program = candidate;
            return true;
        }

        _gl.DeleteProgram(candidate);
        _gl.GetError();
        TryDeleteFile(cachePath);
        return false;
    }

    void TrySaveProgramBinary(int program, string cachePath)
    {
        try
        {
            _gl.GetProgramiv(program, GL_PROGRAM_BINARY_LENGTH, out int binLen);
            if (binLen <= 0 || binLen > MaxProgramBinaryBytes) return;

            byte[] buf = ArrayPool<byte>.Shared.Rent(16 + binLen);
            try
            {
                int actualLen;
                uint binFormat;
                fixed (byte* p = buf)
                    unsafe { _gl.GetProgramBinary(program, binLen, out actualLen, out binFormat, (IntPtr)(p + 16)); }
                uint err = _gl.GetError();
                if (err != GL_NO_ERROR || actualLen <= 0 || actualLen > binLen) return;

                BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), ProgramBinaryCacheMagic);
                BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), ProgramBinaryCacheVersion);
                BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), binFormat);
                BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(12, 4), actualLen);

                string? dir = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmpPath = cachePath + ".tmp." + Guid.NewGuid().ToString("N");
                try
                {
                    using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        fs.Write(buf, 0, 16 + actualLen);
                    if (File.Exists(cachePath)) File.Delete(cachePath);
                    File.Move(tmpPath, cachePath);
                }
                catch
                {
                    TryDeleteFile(tmpPath);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }
        catch
        {
            _gl.GetError();
        }
    }

    static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* 缓存清理失败忽略 */ }
    }

    void BindQuadUniformsBlock(int program)
    {
        uint block = _gl.GetUniformBlockIndex(program, "QuadUniforms");
        if (block != GlInvalidIndex)
            _gl.UniformBlockBinding(program, block, 0);
    }

    void SetSamplerUniform(int program, string name, int unit)
    {
        int location = _gl.GetUniformLocation(program, name);
        if (location >= 0) _gl.Uniform1i(location, unit);
    }

    int CreateSampler(uint filter)
    {
        _gl.GenSamplers(1, out int sampler);
        _gl.SamplerParameteri(sampler, GL_TEXTURE_MIN_FILTER, (int)filter);
        _gl.SamplerParameteri(sampler, GL_TEXTURE_MAG_FILTER, (int)filter);
        _gl.SamplerParameteri(sampler, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
        _gl.SamplerParameteri(sampler, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
        return sampler;
    }

    int CreateClipPlaceholderTexture()
    {
        _gl.GenTextures(1, out int texture);
        _gl.BindTexture(GL_TEXTURE_2D, texture);
        unsafe { _gl.TexImage2D(GL_TEXTURE_2D, 0, (int)GL_RGBA32F, 1, 1, 0, GL_RGBA, GL_FLOAT, IntPtr.Zero); }
        _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_NEAREST);
        _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_NEAREST);
        _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
        _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
        _gl.BindTexture(GL_TEXTURE_2D, 0);
        return texture;
    }

    int CompileShader(uint type, string source)
    {
        int shader = _gl.CreateShader(type);
        if (shader == 0) throw new GpuException("glCreateShader failed.");
        byte[] utf8 = Encoding.UTF8.GetBytes(source);
        int byteLen = utf8.Length;
        fixed (byte* pText = utf8)
        {
            byte* strPtr = pText;
            unsafe { _gl.ShaderSource(shader, 1, (IntPtr)(&strPtr), (IntPtr)(&byteLen)); }
        }
        _gl.CompileShader(shader);
        _gl.GetShaderiv(shader, GL_COMPILE_STATUS, out int compiled);
        if (compiled == 0)
        {
            string log = ShaderLog(shader);
            _gl.DeleteShader(shader);
            throw new GpuException("GLSL compile failed: " + log);
        }
        return shader;
    }

    string ShaderLog(int shader)
    {
        _gl.GetShaderiv(shader, GL_INFO_LOG_LENGTH, out int length);
        if (length <= 1) return string.Empty;
        Span<byte> buf = length <= 512 ? stackalloc byte[length] : new byte[length];
        int actual;
        fixed (byte* p = buf)
            unsafe { _gl.GetShaderInfoLog(shader, length, out actual, (IntPtr)p); }
        int validLen = actual > 0 && actual <= buf.Length ? actual : buf.IndexOf((byte)0);
        if (validLen < 0) validLen = buf.Length;
        return Encoding.UTF8.GetString(buf[..validLen]);
    }

    string ProgramLog(int program)
    {
        _gl.GetProgramiv(program, GL_INFO_LOG_LENGTH, out int length);
        if (length <= 1) return string.Empty;
        Span<byte> buf = length <= 512 ? stackalloc byte[length] : new byte[length];
        int actual;
        fixed (byte* p = buf)
            unsafe { _gl.GetProgramInfoLog(program, length, out actual, (IntPtr)p); }
        int validLen = actual > 0 && actual <= buf.Length ? actual : buf.IndexOf((byte)0);
        if (validLen < 0) validLen = buf.Length;
        return Encoding.UTF8.GetString(buf[..validLen]);
    }

    int QueryMaxTextureSize()
    {
        _gl.GetIntegerv(GL_MAX_TEXTURE_SIZE, out int max);
        return max > 0 ? max : 2048;
    }

    // ------------------------------------------------------------------ GpuDevice

    public override string Name => _name;

    public override string Api => "OpenGL ES";

    /// <summary><c>GL_VENDOR</c> of the context (diagnostics); empty when the driver did not report it.</summary>
    public string GlVendor => _glVendor;

    /// <summary><c>GL_VERSION</c> of the context (diagnostics, e.g. <c>OpenGL ES 3.2 Mesa 24.0.5</c>); empty when not reported.</summary>
    public string GlVersion => _glVersion;

    public override GpuCapabilities Capabilities { get; }

    /// <summary>上下文是否已丢失（设备不可再用）。</summary>
    public bool IsLost => _lost;

    internal EglApi Egl => _egl;
    internal GlesApi Gl => _gl;
    internal IntPtr EglDisplay => _display;

    /// <summary>创建上下文时使用的 EGL config（窗口交换链必须使用同一个，否则呈现时 <c>eglMakeCurrent</c> 报 BAD_MATCH）。</summary>
    internal IntPtr Config => _config;
    internal IntPtr Context => _context;
    internal int Program => GetOrCreateProgram(GpuPipelineKind.Quad, out _);
    internal int PerspectiveProgram => GetOrCreateProgram(GpuPipelineKind.PerspectiveQuad, out _);
    internal int UniformBuffer => _uniformBuffer;
    internal int UniformBufferAlignment => _uniformBufferAlignment;
    internal int UniformBufferCapacity => _uniformBufferCapacity;
    internal int ClipPlaceholderTexture => _clipPlaceholderTexture;
    internal bool Disposed => _disposed;
    internal int Sampler(GpuSamplerFilter filter) =>
        filter == GpuSamplerFilter.Linear ? _samplerLinear : _samplerNearest;

    internal int AdvanceUniformRing(int alignedSize, out bool needsOrphan)
    {
        if (_uniformBufferOffset + alignedSize > _uniformBufferCapacity)
        {
            needsOrphan = true;
            _uniformBufferOffset = alignedSize;
            return 0;
        }
        needsOrphan = false;
        int offset = _uniformBufferOffset;
        _uniformBufferOffset = offset + alignedSize;
        return offset;
    }

    public override GpuDeviceInteropInfo? GetInteropInfo()
    {
        ThrowIfDisposed();
        return _interopInfo;
    }

    internal static GpuDeviceInteropInfo BuildInteropInfo(
        IntPtr nativeContextHandle,
        bool supportsDmaBufImport,
        bool supportsHardwareBufferImport)
    {
        var handles = new List<ExternalGpuHandleKind>(2);
        if (supportsDmaBufImport) handles.Add(ExternalGpuHandleKind.DmaBufFd);
        if (supportsHardwareBufferImport) handles.Add(ExternalGpuHandleKind.HardwareBuffer);

        return new GpuDeviceInteropInfo(
            handles,
            new[] { ExternalGpuSyncKind.ImplicitSameQueue },
            nativeDeviceHandle: nativeContextHandle);
    }

    internal static void ValidateExternalTextureDesc(in ExternalGpuTextureDesc desc, int maxTextureSize)
    {
        if (desc.HandleKind == ExternalGpuHandleKind.None)
            throw new GpuInteropException("External texture HandleKind cannot be None.");
        if (desc.Width <= 0 || desc.Height <= 0)
            throw new GpuInteropException($"External texture dimensions must be positive (got {desc.Width}x{desc.Height}).");
        if (desc.Width > maxTextureSize || desc.Height > maxTextureSize)
            throw new GpuInteropException($"External texture size {desc.Width}x{desc.Height} exceeds MaxTextureSize ({maxTextureSize}).");
        if (desc.MemoryOffset < 0)
            throw new GpuInteropException($"External texture MemoryOffset cannot be negative (got {desc.MemoryOffset}).");
        if (desc.RowPitch < 0)
            throw new GpuInteropException($"External texture RowPitch cannot be negative (got {desc.RowPitch}).");

        _ = GlesFormats.ToGpuTextureFormat(desc.Format);

        switch (desc.HandleKind)
        {
            case ExternalGpuHandleKind.DmaBufFd:
                if (desc.Handle <= 0)
                    throw new GpuInteropException("External texture handle for DmaBufFd must be a valid positive file descriptor.");
                break;
            case ExternalGpuHandleKind.HardwareBuffer:
                if (desc.Handle == 0)
                    throw new GpuInteropException("External texture handle for HardwareBuffer cannot be zero.");
                break;
            default:
                throw new GpuInteropException($"OpenGL ES / EGL backend does not support importing external texture handle kind '{desc.HandleKind}'.");
        }
    }

    public override GpuTexture ImportExternalTexture(in ExternalGpuTextureDesc desc)
    {
        ThrowIfDisposed();
        if (_lost) throw new GpuInteropException("The OpenGL ES context was lost.");
        ValidateExternalTextureDesc(in desc, Capabilities.MaxTextureSize);

        GpuTextureFormat gpuFormat = GlesFormats.ToGpuTextureFormat(desc.Format);
        IntPtr eglImage;
        int ownedFd = -1;

        if (desc.HandleKind == ExternalGpuHandleKind.DmaBufFd)
        {
            if (!_supportsDmaBufImport || _egl.CreateImageKhr is null || !_gl.HasEglImageTargetTexture2DOes)
                throw new GpuInteropException("EGL_EXT_image_dma_buf_import / GL_OES_EGL_image is not available on this OpenGL ES device.");

            int fourcc = GlesFormats.ToDrmFourcc(desc.Format);
            int fd = checked((int)desc.Handle);
            int pitch = desc.RowPitch > 0 ? desc.RowPitch : checked(desc.Width * GpuTexture.BytesPerPixel(gpuFormat));
            int offset = checked((int)desc.MemoryOffset);

            var attribs = new List<int>(18)
            {
                EglConstants.EGL_WIDTH, desc.Width,
                EglConstants.EGL_HEIGHT, desc.Height,
                EglConstants.EGL_LINUX_DRM_FOURCC_EXT, fourcc,
                EglConstants.EGL_DMA_BUF_PLANE0_FD_EXT, fd,
                EglConstants.EGL_DMA_BUF_PLANE0_OFFSET_EXT, offset,
                EglConstants.EGL_DMA_BUF_PLANE0_PITCH_EXT, pitch,
            };
            if (desc.DrmFormatModifier != 0 && _supportsDmaBufModifiers)
            {
                attribs.Add(EglConstants.EGL_DMA_BUF_PLANE0_MODIFIER_LO_EXT);
                attribs.Add(unchecked((int)(desc.DrmFormatModifier & 0xFFFFFFFFUL)));
                attribs.Add(EglConstants.EGL_DMA_BUF_PLANE0_MODIFIER_HI_EXT);
                attribs.Add(unchecked((int)(desc.DrmFormatModifier >> 32)));
            }
            attribs.Add(EglConstants.EGL_NONE);

            eglImage = _egl.CreateImageKhr(_display, EglConstants.EGL_NO_CONTEXT, EglConstants.EGL_LINUX_DMA_BUF_EXT, IntPtr.Zero, attribs.ToArray());
            if (eglImage == EglConstants.EGL_NO_IMAGE_KHR)
            {
                int err = _egl.GetError();
                throw new GpuInteropException($"eglCreateImageKHR(EGL_LINUX_DMA_BUF_EXT) failed (0x{err:X4}).");
            }
            if (desc.OwnsHandle) ownedFd = fd;
        }
        else
        {
            if (!_supportsHardwareBufferImport || _egl.CreateImageKhr is null || !_gl.HasEglImageTargetTexture2DOes)
                throw new GpuInteropException("EGL_ANDROID_image_native_buffer / GL_OES_EGL_image is not available on this OpenGL ES device.");

            IntPtr clientBuffer = _egl.GetNativeClientBufferAndroid is not null
                ? _egl.GetNativeClientBufferAndroid(desc.Handle)
                : desc.Handle;
            if (clientBuffer == IntPtr.Zero)
                throw new GpuInteropException("eglGetNativeClientBufferANDROID returned null for the HardwareBuffer handle.");

            int[] attribs = { EglConstants.EGL_IMAGE_PRESERVED_KHR, EglConstants.EGL_TRUE, EglConstants.EGL_NONE };
            eglImage = _egl.CreateImageKhr(_display, EglConstants.EGL_NO_CONTEXT, EglConstants.EGL_NATIVE_BUFFER_ANDROID, clientBuffer, attribs);
            if (eglImage == EglConstants.EGL_NO_IMAGE_KHR)
            {
                int err = _egl.GetError();
                throw new GpuInteropException($"eglCreateImageKHR(EGL_NATIVE_BUFFER_ANDROID) failed (0x{err:X4}).");
            }
        }

        int handle = 0;
        try
        {
            _gl.GetError();
            _gl.GenTextures(1, out handle);
            if (handle == 0)
                throw new GpuInteropException("glGenTextures failed for external texture import.");
            _gl.BindTexture(GL_TEXTURE_2D, handle);
            unsafe { _gl.EglImageTargetTexture2DOes(GL_TEXTURE_2D, eglImage); }
            _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_NEAREST);
            _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_NEAREST);
            _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
            _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
            _gl.BindTexture(GL_TEXTURE_2D, 0);

            uint glErr = _gl.GetError();
            if (glErr != GL_NO_ERROR)
                throw new GpuInteropException($"glEGLImageTargetTexture2DOES failed (GL error 0x{glErr:X4}).");

            return new GlesTexture(this, handle, desc.Width, desc.Height, gpuFormat, GpuTextureUsage.Sampled, eglImage, ownedFd);
        }
        catch
        {
            if (handle != 0) _gl.DeleteTextures(1, ref handle);
            DestroyEglImage(eglImage);
            throw;
        }
    }

    internal void DestroyEglImage(IntPtr eglImage)
    {
        if (_disposed || eglImage == IntPtr.Zero) return;
        _egl.DestroyImageKhr?.Invoke(_display, eglImage);
    }

    internal static void CloseOwnedFd(int fd)
    {
        if (fd < 0) return;
        try { unsafe { _ = PosixClose(fd); } }
        catch { /* ignore on non-POSIX hosts */ }
    }

    [DllImport("libc", EntryPoint = "close")]
    static unsafe extern int PosixClose(int fd);

    /// <summary>
    /// 驱动对每次 <c>glTexSubImage2D</c> 都要校验、复制，并处理纹理仍被上一帧使用的情况；
    /// 一屏新字形拆成几十个小矩形时，时间全花在调用次数上，而不是数据量上。
    /// </summary>
    public override int TextureUploadCallCost => 64 * 1024;

    public override GpuTexture CreateTexture(in GpuTextureDesc desc)
    {
        ThrowIfDisposed();
        ThrowIfLost();
        int max = Capabilities.MaxTextureSize;
        if (desc.Width > max || desc.Height > max)
            throw new ArgumentOutOfRangeException(nameof(desc), $"Texture size {desc.Width}x{desc.Height} exceeds the device limit {max}.");
        var format = GlesFormats.Storage(desc.Format);
        _gl.GenTextures(1, out int handle);
        if (handle == 0) throw new GpuException("glGenTextures failed.");
        _gl.BindTexture(GL_TEXTURE_2D, handle);
        unsafe { _gl.TexImage2D(GL_TEXTURE_2D, 0, format.InternalFormat, desc.Width, desc.Height, 0, format.Format, format.Type, IntPtr.Zero); }
        _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (int)GL_NEAREST);
        _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (int)GL_NEAREST);
        _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (int)GL_CLAMP_TO_EDGE);
        _gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (int)GL_CLAMP_TO_EDGE);
        _gl.BindTexture(GL_TEXTURE_2D, 0);
        CheckGl("texture creation");
        return new GlesTexture(this, handle, desc.Width, desc.Height, desc.Format, desc.Usage);
    }

    public override GpuSwapchain CreateSwapchain(NativeSurface surface)
    {
        ThrowIfDisposed();
        ThrowIfLost();
        return GlesSwapchain.Create(this, surface);
    }

    public override GpuCommandList BeginCommands()
    {
        ThrowIfDisposed();
        ThrowIfLost();
        EnsureCurrentContext();
        Recycle(_inFlight, reserveSlot: true);
        if (_reusableCommandList is null)
        {
            _reusableCommandList = new GlesCommandList(this, ownedByDevice: true);
            return _reusableCommandList;
        }
        if (_reusableCommandList.IsDone)
        {
            _reusableCommandList.BeginFrame();
            return _reusableCommandList;
        }
        return new GlesCommandList(this, ownedByDevice: false);
    }

    public override void WaitIdle()
    {
        if (_disposed) return;
        FinishSubmissions(_gl, _inFlight, forceFinish: true);
    }

    internal static void FinishSubmissions(GlesApi gl, Queue<GlesSubmission> inFlight, bool forceFinish)
    {
        // GpuRenderBackend 激进回收时先 WaitIdle，再销毁缓存并调用设备 TrimMemory。
        // 已经排空的队列不必再付一次 glFinish；显式 WaitIdle 仍要覆盖未提交的 GL 操作。
        if (!forceFinish && inFlight.Count == 0) return;
        try { gl.Finish(); }
        catch (Exception) { /* 设备丢失时等待可能失败 */ }
        while (inFlight.Count > 0) inFlight.Dequeue().Finish();
    }

    public override void TrimMemory(bool aggressive = false)
    {
        if (_disposed || _lost) return;
        if (aggressive)
        {
            FinishSubmissions(_gl, _inFlight, forceFinish: _reusableCommandList is { IsDone: false });
            if (_reusableCommandList is { IsDone: true } reusable)
                reusable.TrimStagingBuffer();
        }
        else
        {
            Recycle(_inFlight, reserveSlot: false);
        }
    }

    internal void EnsureCurrentContext()
    {
        if (_egl.GetCurrentContext() != _context)
            throw new InvalidOperationException(
                "The GLES device must be used on the thread that created it (the EGL context is current only there).");
    }

    internal GlesSubmission? PreviousWindowFrame(IntPtr surface) =>
        PreviousWindowFrame(_inFlight, surface);

    internal static GlesSubmission? PreviousWindowFrame(Queue<GlesSubmission> inFlight, IntPtr surface) =>
        surface != IntPtr.Zero && inFlight.Count == 1 && inFlight.Peek().BatchSurface == surface
            ? inFlight.Peek() : null;

    internal void Track(GlesSubmission submission) => _inFlight.Enqueue(submission);

    internal static void Recycle(Queue<GlesSubmission> inFlight, bool reserveSlot)
    {
        while (inFlight.Count > 0)
        {
            var oldest = inFlight.Peek();
            // Android 窗口保留两个提交槽，只在队满时等待队首。若两帧共用完成点，
            // 首次等待覆盖两帧，后一槽的 Wait 幂等；不再单独轮询刚提交的帧。
            // 这里只约束 GL 提交，绝不把 fence 完成当作 SurfaceFlinger 已经呈现。
            int limit = oldest.IsPacedAndroidWindow ? AndroidWindowFramesInFlight : MaxFramesInFlight;
            if (reserveSlot && inFlight.Count >= limit)
            {
                oldest.Wait();
            }
            else if ((reserveSlot && oldest.IsPacedAndroidWindow) || !oldest.IsCompleted)
            {
                return;
            }
            inFlight.Dequeue(); // Wait 和成功的 IsCompleted 已释放 fence。
        }
    }

    // ------------------------------------------------------------------ 上下文切换（呈现）

    /// <summary>把窗口表面设为当前 draw / read 表面；已是当前表面时零开销直接返回。</summary>
    internal void MakeWindowCurrent(IntPtr eglSurface)
    {
        if (_currentEglSurface == eglSurface) return;
        if (_egl.MakeCurrent(_display, eglSurface, eglSurface, _context) == 0)
        {
            int error = _egl.GetError();
            if (error == EglConstants.EGL_CONTEXT_LOST) MarkLost();
            _windowSurfaceFailed = true;
            throw new GpuException($"eglMakeCurrent(window) failed (0x{error:X4}).");
        }
        _currentEglSurface = eglSurface;
    }

    /// <summary>切回设备的离屏表面（surfaceless 或 pbuffer）；已在离屏表面时直接返回。</summary>
    internal void RestoreOffscreen()
    {
        if (_currentEglSurface == _offscreenSurface) return;
        if (_egl.MakeCurrent(_display, _offscreenSurface, _offscreenSurface, _context) != 0)
            _currentEglSurface = _offscreenSurface;
    }

    /// <summary>销毁窗口表面前，若该表面仍是当前绑定表面，先安全切回离屏表面。</summary>
    internal void DetachSurfaceIfCurrent(IntPtr eglSurface)
    {
        if (eglSurface != IntPtr.Zero && _currentEglSurface == eglSurface)
            RestoreOffscreen();
    }

    /// <summary>呈现窗口表面（eglSwapBuffers）；上下文丢失时触发 <see cref="GpuDevice.DeviceLost"/>。</summary>
    internal void SwapBuffers(IntPtr eglSurface)
    {
        if (_egl.SwapBuffers(_display, eglSurface) != 0) return;
        int error = _egl.GetError();
        if (error == EglConstants.EGL_CONTEXT_LOST) MarkLost();
        _windowSurfaceFailed = true;
        throw new GpuException($"eglSwapBuffers failed (0x{error:X4}).");
    }

    bool _windowSurfaceFailed;

    /// <summary>上次调用以来是否有窗口表面无法绑定或呈现；重画之前需要先重建它（读取后清零）。</summary>
    internal bool TakeWindowSurfaceFailure()
    {
        bool failed = _windowSurfaceFailed;
        _windowSurfaceFailed = false;
        return failed;
    }

    internal void SetSwapInterval(int interval)
    {
        if (_egl.SwapInterval(_display, interval) == 0)
        {
            int error = _egl.GetError();
            if (error == EglConstants.EGL_CONTEXT_LOST) MarkLost();
            throw new GpuException($"eglSwapInterval failed (0x{error:X4}).");
        }
    }

    // ------------------------------------------------------------------ 错误与丢失

    /// <summary>检查 <c>glGetError</c>；有错误时抛 <see cref="GpuException"/>，上下文丢失时先触发事件。</summary>
    internal void CheckGl(string operation)
    {
        uint error = _gl.GetError();
        if (error == GL_NO_ERROR) return;
        if (error == GL_CONTEXT_LOST)
        {
            MarkLost();
            throw new GpuException("The OpenGL ES context was lost during " + operation + ".");
        }
        throw new GpuException($"OpenGL ES error 0x{error:X4} during {operation}.");
    }

    /// <summary>标记设备丢失并触发一次 <see cref="GpuDevice.DeviceLost"/>（幂等）。</summary>
    internal void MarkLost()
    {
        if (_lost) return;
        _lost = true;
        OnDeviceLost();
    }

    /// <summary>模拟设备丢失（测试与诊断用，语义同 Metal 的 <c>SimulateDeviceLoss</c>）。</summary>
    internal void SimulateDeviceLoss() => MarkLost();

    internal void DeleteTexture(int handle)
    {
        if (_disposed || handle == 0) return;
        _gl.DeleteTextures(1, ref handle);
    }

    internal void DeleteFramebuffer(int handle)
    {
        if (_disposed || handle == 0) return;
        _gl.DeleteFramebuffers(1, ref handle);
    }

    internal void DeleteBuffer(int handle)
    {
        if (_disposed || handle == 0) return;
        _gl.DeleteBuffers(1, ref handle);
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GlesDevice));
    }

    void ThrowIfLost()
    {
        if (_lost) throw new GpuException("The OpenGL ES context was lost; recreate the device.");
    }

    void ReleaseGlObjects()
    {
        if (_reusableCommandList is not null)
        {
            _reusableCommandList.ReleaseGlObjects();
            _reusableCommandList = null;
        }
        if (_program != 0) { _gl.DeleteProgram(_program); _program = 0; }
        if (_windowSolidProgram != 0) { _gl.DeleteProgram(_windowSolidProgram); _windowSolidProgram = 0; }
        if (_quadFastProgram != 0) { _gl.DeleteProgram(_quadFastProgram); _quadFastProgram = 0; }
        if (_quadFilterProgram != 0) { _gl.DeleteProgram(_quadFilterProgram); _quadFilterProgram = 0; }
        if (_quadGlassProgram != 0) { _gl.DeleteProgram(_quadGlassProgram); _quadGlassProgram = 0; }
        if (_framebufferFetchProgram != 0) { _gl.DeleteProgram(_framebufferFetchProgram); _framebufferFetchProgram = 0; }
        if (_perspectiveProgram != 0) { _gl.DeleteProgram(_perspectiveProgram); _perspectiveProgram = 0; }
        if (_triangleMeshProgram != 0) { _gl.DeleteProgram(_triangleMeshProgram); _triangleMeshProgram = 0; }
        if (_uniformBuffer != 0) { int b = _uniformBuffer; _gl.DeleteBuffers(1, ref b); _uniformBuffer = 0; }
        if (_samplerNearest != 0) { int s = _samplerNearest; _gl.DeleteSamplers(1, ref s); _samplerNearest = 0; }
        if (_samplerLinear != 0) { int s = _samplerLinear; _gl.DeleteSamplers(1, ref s); _samplerLinear = 0; }
        if (_clipPlaceholderTexture != 0) { int t = _clipPlaceholderTexture; _gl.DeleteTextures(1, ref t); _clipPlaceholderTexture = 0; }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        WaitIdle();
        _disposed = true;
        ReleaseGlObjects();
        _egl.MakeCurrent(_display, EglConstants.EGL_NO_SURFACE, EglConstants.EGL_NO_SURFACE, EglConstants.EGL_NO_CONTEXT);
        _currentEglSurface = IntPtr.Zero;
        if (_offscreenSurface != IntPtr.Zero) _egl.DestroySurface(_display, _offscreenSurface);
        _egl.DestroyContext(_display, _context);
        _egl.Terminate(_display);
        _egl.ReleaseThread?.Invoke();
    }
}
