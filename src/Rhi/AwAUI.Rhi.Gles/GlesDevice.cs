using System;
using System.Collections.Generic;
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
/// <b>上下文丢失</b>：EGL 报 <c>EGL_CONTEXT_LOST</c> 或 GL 报 <c>GL_CONTEXT_LOST</c> 时触发 <see cref="GpuDevice.DeviceLost"/>，
/// 之后所有操作抛 <see cref="GpuException"/>，调用方应丢弃全部设备资源并重建设备（与 Metal 设备丢失相同）。
/// </para>
/// </summary>
public sealed class GlesDevice : GpuDevice
{
    /// <summary>同时在 GPU 上执行的命令列表上限；超出时 <see cref="BeginCommands"/> 等待最早的一个完成。</summary>
    internal const int MaxFramesInFlight = 3;

    /// <summary>quad 管线 Uniforms UBO 的大小（<see cref="GpuRenderPass.SetUniforms"/> 的上限是 4 KB）。</summary>
    internal const int UniformBufferSize = 4096;

    internal const uint GlInvalidIndex = 0xFFFFFFFF;

    readonly EglApi _egl;
    readonly GlesApi _gl;
    readonly IntPtr _display;
    readonly IntPtr _config;
    readonly IntPtr _context;
    readonly IntPtr _offscreenSurface;
    readonly Queue<GlesSubmission> _inFlight = new();
    readonly string _name;
    readonly string _glVendor;
    readonly string _glVersion;
    readonly bool _supportsDmaBufImport;
    readonly bool _supportsDmaBufModifiers;
    readonly bool _supportsHardwareBufferImport;
    readonly GpuDeviceInteropInfo _interopInfo;
    int _program;
    int _perspectiveProgram;
    int _uniformBuffer;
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
        _name = gl.GetStringValue(GL_RENDERER) ?? "OpenGL ES";
        _glVendor = gl.GetStringValue(GL_VENDOR) ?? string.Empty;
        _glVersion = gl.GetStringValue(GL_VERSION) ?? string.Empty;
        Capabilities = new GpuCapabilities(
            QueryMaxTextureSize(),
            supportsGpuTimestamps: false,
            supportsPerspectiveQuad: true);
        string glExtensions = gl.GetStringValue(GL_EXTENSIONS) ?? string.Empty;
        string eglExtensions = egl.QueryExtensions(display);
        SupportsBgraUpload = glExtensions.Contains("GL_EXT_texture_format_BGRA8888")
                             || glExtensions.Contains("GL_NV_texture_format_BGRA8888");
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

        _program = LinkProgram(GlesShaders.VertexSource, GlesShaders.FragmentSource);
        _gl.UseProgram(_program);
        // 采样器单元：0..3 与 Metal 的纹理槽位一一对应，4 是裁剪形状数组。
        SetSamplerUniform(_program, "coverageTex", GpuQuadUniforms.CoverageTextureSlot);
        SetSamplerUniform(_program, "lutTex", GpuQuadUniforms.GradientTextureSlot);
        SetSamplerUniform(_program, "clipTex", GpuQuadUniforms.ClipTextureSlot);
        SetSamplerUniform(_program, "dstTex", GpuQuadUniforms.DstTextureSlot);
        SetSamplerUniform(_program, "clipShapesTex", 4);
        BindQuadUniformsBlock(_program);

        _perspectiveProgram = LinkProgram(GlesShaders.PerspectiveVertexSource, GlesShaders.PerspectiveFragmentSource);
        _gl.UseProgram(_perspectiveProgram);
        SetSamplerUniform(_perspectiveProgram, "coverageTex", GpuQuadUniforms.CoverageTextureSlot);
        SetSamplerUniform(_perspectiveProgram, "clipTex", GpuQuadUniforms.ClipTextureSlot);
        SetSamplerUniform(_perspectiveProgram, "dstTex", GpuQuadUniforms.DstTextureSlot);
        SetSamplerUniform(_perspectiveProgram, "clipShapesTex", 4);
        BindQuadUniformsBlock(_perspectiveProgram);
        _gl.UseProgram(_program);

        _gl.GenBuffers(1, out _uniformBuffer);
        _gl.BindBuffer(GL_UNIFORM_BUFFER, _uniformBuffer);
        unsafe { _gl.BufferData(GL_UNIFORM_BUFFER, (IntPtr)UniformBufferSize, IntPtr.Zero, GL_STREAM_DRAW); }
        _gl.BindBufferBase(GL_UNIFORM_BUFFER, 0, _uniformBuffer);

        _samplerNearest = CreateSampler(GL_NEAREST);
        _samplerLinear = CreateSampler(GL_LINEAR);
        _clipPlaceholderTexture = CreateClipPlaceholderTexture();
        CheckGl("device initialization");
    }

    int LinkProgram(string vertexSource, string fragmentSource)
    {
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
            _gl.LinkProgram(program);
            _gl.GetProgramiv(program, GL_LINK_STATUS, out int linked);
            if (linked == 0)
            {
                string log = ProgramLog(program);
                _gl.DeleteProgram(program);
                throw new GpuException("GLSL link failed: " + log);
            }
            return program;
        }
        finally
        {
            _gl.DeleteShader(vertex);
            if (fragment != -1) _gl.DeleteShader(fragment);
        }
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

    /// <summary>是否支持 <c>GL_BGRA_EXT</c> 上传（否则 BGRA8 在 CPU 上换成 RGBA8）。</summary>
    internal bool SupportsBgraUpload { get; }

    /// <summary>上下文是否已丢失（设备不可再用）。</summary>
    public bool IsLost => _lost;

    internal EglApi Egl => _egl;
    internal GlesApi Gl => _gl;
    internal IntPtr EglDisplay => _display;

    /// <summary>创建上下文时使用的 EGL config（窗口交换链必须使用同一个，否则呈现时 <c>eglMakeCurrent</c> 报 BAD_MATCH）。</summary>
    internal IntPtr Config => _config;
    internal IntPtr Context => _context;
    internal int Program => _program;
    internal int PerspectiveProgram => _perspectiveProgram;
    internal int UniformBuffer => _uniformBuffer;
    internal int ClipPlaceholderTexture => _clipPlaceholderTexture;
    internal bool Disposed => _disposed;
    internal int Sampler(GpuSamplerFilter filter) =>
        filter == GpuSamplerFilter.Linear ? _samplerLinear : _samplerNearest;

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
        if (_egl.GetCurrentContext() != _context)
            throw new InvalidOperationException(
                "The GLES device must be used on the thread that created it (the EGL context is current only there).");
        Recycle(block: false);
        while (_inFlight.Count >= MaxFramesInFlight) Recycle(block: true);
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
        try { _gl.Finish(); }
        catch (Exception) { /* 设备丢失时等待可能失败 */ }
        while (_inFlight.Count > 0) _inFlight.Dequeue().Finish();
    }

    internal void Track(GlesSubmission submission) => _inFlight.Enqueue(submission);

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
            }
            _inFlight.Dequeue();
            submission.Finish();
        }
    }

    // ------------------------------------------------------------------ 上下文切换（呈现）

    /// <summary>临时把窗口表面设为当前 draw / read 表面（呈现用）。</summary>
    internal void MakeWindowCurrent(IntPtr eglSurface)
    {
        if (_egl.MakeCurrent(_display, eglSurface, eglSurface, _context) == 0)
        {
            int error = _egl.GetError();
            if (error == EglConstants.EGL_CONTEXT_LOST) MarkLost();
            throw new GpuException($"eglMakeCurrent(window) failed (0x{error:X4}).");
        }
    }

    /// <summary>切回设备的离屏表面（surfaceless 或 pbuffer）。</summary>
    internal void RestoreOffscreen() =>
        _egl.MakeCurrent(_display, _offscreenSurface, _offscreenSurface, _context);

    /// <summary>呈现窗口表面（eglSwapBuffers）；上下文丢失时触发 <see cref="GpuDevice.DeviceLost"/>。</summary>
    internal void SwapBuffers(IntPtr eglSurface)
    {
        if (_egl.SwapBuffers(_display, eglSurface) != 0) return;
        int error = _egl.GetError();
        if (error == EglConstants.EGL_CONTEXT_LOST) MarkLost();
        throw new GpuException($"eglSwapBuffers failed (0x{error:X4}).");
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
        if (_perspectiveProgram != 0) { _gl.DeleteProgram(_perspectiveProgram); _perspectiveProgram = 0; }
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
        if (_offscreenSurface != IntPtr.Zero) _egl.DestroySurface(_display, _offscreenSurface);
        _egl.DestroyContext(_display, _context);
        _egl.Terminate(_display);
        _egl.ReleaseThread?.Invoke();
    }
}
