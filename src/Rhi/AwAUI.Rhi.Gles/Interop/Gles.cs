using System;
using System.Runtime.InteropServices;

namespace AwAUI.Rhi.Gles.Interop;

/// <summary>OpenGL ES 3.0 常量（只列本实现用到的值）。</summary>
internal static class GlConstants
{
    public const uint GL_NO_ERROR = 0;
    public const uint GL_INVALID_ENUM = 0x0500;
    public const uint GL_INVALID_VALUE = 0x0501;
    public const uint GL_INVALID_OPERATION = 0x0502;
    public const uint GL_OUT_OF_MEMORY = 0x0505;
    public const uint GL_INVALID_FRAMEBUFFER_OPERATION = 0x0506;
    public const uint GL_CONTEXT_LOST = 0x0507;

    public const uint GL_COLOR_BUFFER_BIT = 0x00004000;

    public const uint GL_TRIANGLE_STRIP = 0x0005;

    public const uint GL_ZERO = 0;
    public const uint GL_ONE = 1;
    public const uint GL_ONE_MINUS_SRC_ALPHA = 0x0303;
    public const uint GL_FUNC_ADD = 0x8006;

    public const uint GL_BLEND = 0x0BE2;
    public const uint GL_SCISSOR_TEST = 0x0C11;
    public const uint GL_DEPTH_TEST = 0x0B71;
    public const uint GL_CULL_FACE = 0x0B44;
    public const uint GL_DITHER = 0x0BD0;
    public const uint GL_STENCIL_TEST = 0x0B90;

    public const uint GL_UNPACK_ALIGNMENT = 0x0CF5;
    public const uint GL_PACK_ALIGNMENT = 0x0D05;
    public const uint GL_UNPACK_ROW_LENGTH = 0x0CF2;
    public const uint GL_PACK_ROW_LENGTH = 0x0D02;
    public const uint GL_UNPACK_SKIP_ROWS = 0x0CF3;
    public const uint GL_UNPACK_SKIP_PIXELS = 0x0CF4;
    public const uint GL_PACK_SKIP_ROWS = 0x0D03;
    public const uint GL_PACK_SKIP_PIXELS = 0x0D04;

    public const uint GL_TEXTURE_2D = 0x0DE1;
    public const uint GL_TEXTURE0 = 0x84C0;
    public const uint GL_TEXTURE_MAG_FILTER = 0x2800;
    public const uint GL_TEXTURE_MIN_FILTER = 0x2801;
    public const uint GL_TEXTURE_WRAP_S = 0x2802;
    public const uint GL_TEXTURE_WRAP_T = 0x2803;
    public const uint GL_NEAREST = 0x2600;
    public const uint GL_LINEAR = 0x2601;
    public const uint GL_CLAMP_TO_EDGE = 0x812F;

    public const uint GL_RED = 0x1903;
    public const uint GL_RGBA = 0x1908;
    public const uint GL_BGRA_EXT = 0x80E1;
    public const uint GL_R8 = 0x8229;
    public const uint GL_RGBA8 = 0x8058;
    public const uint GL_RGBA16F = 0x881A;
    public const uint GL_RGBA32F = 0x8814;
    public const uint GL_UNSIGNED_BYTE = 0x1401;
    public const uint GL_UNSIGNED_INT = 0x1405;
    public const uint GL_FLOAT = 0x1406;
    public const uint GL_HALF_FLOAT = 0x140B;

    public const uint GL_VENDOR = 0x1F00;
    public const uint GL_RENDERER = 0x1F01;
    public const uint GL_VERSION = 0x1F02;
    public const uint GL_EXTENSIONS = 0x1F03;
    public const uint GL_SHADING_LANGUAGE_VERSION = 0x8B8C;
    public const uint GL_MAJOR_VERSION = 0x821B;
    public const uint GL_MINOR_VERSION = 0x821C;

    public const uint GL_MAX_TEXTURE_SIZE = 0x0D33;
    public const uint GL_MAX_VERTEX_ATTRIBS = 0x8869;
    public const uint GL_MAX_TEXTURE_IMAGE_UNITS = 0x8872;
    public const uint GL_MAX_UNIFORM_BLOCK_SIZE = 0x8A30;

    public const uint GL_ARRAY_BUFFER = 0x8892;
    public const uint GL_UNIFORM_BUFFER = 0x8A11;
    public const uint GL_STREAM_DRAW = 0x88E0;

    public const uint GL_FRAGMENT_SHADER = 0x8B30;
    public const uint GL_VERTEX_SHADER = 0x8B31;
    public const uint GL_COMPILE_STATUS = 0x8B81;
    public const uint GL_LINK_STATUS = 0x8B82;
    public const uint GL_INFO_LOG_LENGTH = 0x8B84;

    public const uint GL_FRAMEBUFFER = 0x8D40;
    public const uint GL_READ_FRAMEBUFFER = 0x8CA8;
    public const uint GL_DRAW_FRAMEBUFFER = 0x8CA9;
    public const uint GL_FRAMEBUFFER_BINDING = 0x8CA6;
    public const uint GL_READ_FRAMEBUFFER_BINDING = 0x8CAA;
    public const uint GL_COLOR_ATTACHMENT0 = 0x8CE0;
    public const uint GL_FRAMEBUFFER_COMPLETE = 0x8CD5;

    public const uint GL_IMPLEMENTATION_COLOR_READ_FORMAT = 0x8B9B;
    public const uint GL_IMPLEMENTATION_COLOR_READ_TYPE = 0x8B9A;

    public const uint GL_SYNC_GPU_COMMANDS_COMPLETE = 0x9117;
    public const uint GL_SYNC_FLUSH_COMMANDS_BIT = 0x0001;
    public const uint GL_ALREADY_SIGNALED = 0x911A;
    public const uint GL_TIMEOUT_EXPIRED = 0x911B;
    public const uint GL_CONDITION_SATISFIED = 0x911C;
    public const uint GL_WAIT_FAILED = 0x911D;
}

// ------------------------------------------------------------------ 函数指针签名
// 全部是 blittable 签名（IntPtr / 整数 / 浮点），netstandard2.0 上同样可用。

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate IntPtr GlGetStringDelegate(uint name);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate uint GlGetErrorDelegate();
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlGetIntegervDelegate(uint pname, out int data);

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlGenTexturesDelegate(int n, out int textures);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlDeleteTexturesDelegate(int n, ref int textures);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBindTextureDelegate(uint target, int texture);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlTexImage2DDelegate(uint target, int level, int internalFormat, int width, int height, int border, uint format, uint type, IntPtr pixels);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlTexSubImage2DDelegate(uint target, int level, int xoffset, int yoffset, int width, int height, uint format, uint type, IntPtr pixels);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlTexParameteriDelegate(uint target, uint pname, int param);

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlActiveTextureDelegate(uint texture);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlGenSamplersDelegate(int n, out int samplers);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlDeleteSamplersDelegate(int n, ref int samplers);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBindSamplerDelegate(uint unit, int sampler);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlSamplerParameteriDelegate(int sampler, uint pname, int param);

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlGenVertexArraysDelegate(int n, out int arrays);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBindVertexArrayDelegate(int array);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlDeleteVertexArraysDelegate(int n, ref int arrays);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlEnableVertexAttribArrayDelegate(uint index);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlVertexAttribPointerDelegate(uint index, int size, uint type, byte normalized, int stride, IntPtr pointer);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlVertexAttribIPointerDelegate(uint index, int size, uint type, int stride, IntPtr pointer);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlVertexAttribDivisorDelegate(uint index, uint divisor);

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlGenBuffersDelegate(int n, out int buffers);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlDeleteBuffersDelegate(int n, ref int buffers);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBindBufferDelegate(uint target, int buffer);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBufferDataDelegate(uint target, IntPtr size, IntPtr data, uint usage);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBufferSubDataDelegate(uint target, IntPtr offset, IntPtr size, IntPtr data);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBindBufferBaseDelegate(uint target, uint index, int buffer);

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate int GlCreateShaderDelegate(uint type);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlShaderSourceDelegate(int shader, int count, IntPtr strings, IntPtr lengths);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlCompileShaderDelegate(int shader);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlGetShaderivDelegate(int shader, uint pname, out int value);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlGetShaderInfoLogDelegate(int shader, int bufSize, out int length, IntPtr infoLog);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlDeleteShaderDelegate(int shader);

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate int GlCreateProgramDelegate();
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlAttachShaderDelegate(int program, int shader);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlLinkProgramDelegate(int program);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlGetProgramivDelegate(int program, uint pname, out int value);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlGetProgramInfoLogDelegate(int program, int bufSize, out int length, IntPtr infoLog);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlDeleteProgramDelegate(int program);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlUseProgramDelegate(int program);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate int GlGetUniformLocationDelegate(int program, [MarshalAs(UnmanagedType.LPStr)] string name);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate uint GlGetUniformBlockIndexDelegate(int program, [MarshalAs(UnmanagedType.LPStr)] string name);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlUniformBlockBindingDelegate(int program, uint blockIndex, uint blockBinding);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlUniform1iDelegate(int location, int value);

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlDrawArraysInstancedDelegate(uint mode, int first, int count, int instanceCount);

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlEnableDelegate(uint cap);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlDisableDelegate(uint cap);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBlendFuncSeparateDelegate(uint srcRgb, uint dstRgb, uint srcAlpha, uint dstAlpha);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBlendEquationDelegate(uint mode);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlViewportDelegate(int x, int y, int width, int height);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlScissorDelegate(int x, int y, int width, int height);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlClearColorDelegate(float r, float g, float b, float a);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlClearDelegate(uint mask);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlColorMaskDelegate(byte r, byte g, byte b, byte a);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlPixelStoreiDelegate(uint pname, int param);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlReadPixelsDelegate(int x, int y, int width, int height, uint format, uint type, IntPtr pixels);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBlitFramebufferDelegate(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, uint mask, uint filter);

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlGenFramebuffersDelegate(int n, out int framebuffers);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlDeleteFramebuffersDelegate(int n, ref int framebuffers);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBindFramebufferDelegate(uint target, int framebuffer);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlFramebufferTexture2DDelegate(uint target, uint attachment, uint textarget, int texture, int level);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate uint GlCheckFramebufferStatusDelegate(uint target);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlCopyTexSubImage2DDelegate(uint target, int level, int xoffset, int yoffset, int x, int y, int width, int height);

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate IntPtr GlFenceSyncDelegate(uint condition, uint flags);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate uint GlClientWaitSyncDelegate(IntPtr sync, uint flags, ulong timeout);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlDeleteSyncDelegate(IntPtr sync);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlFinishDelegate();
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlFlushDelegate();
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlEglImageTargetTexture2DOesDelegate(uint target, IntPtr image);

/// <summary>动态装载的 GLES 3.0 入口点。所有入口点都在 GL 上下文 current 时调用才有效。</summary>
internal sealed class GlesApi
{
    /// <summary>候选库名，按优先顺序（Linux / Android / ANGLE）。GL 入口点优先经 eglGetProcAddress 取得，库只作后备。</summary>
    internal static readonly string[] LibraryNames =
    {
        "libGLESv2.so.2", "libGLESv3.so", "libGLESv2.so", "libGLESv2.dylib", "libGLESv2.dll", "GLESv2",
    };

    public GlGetStringDelegate GetString { get; }
    public GlGetErrorDelegate GetError { get; }
    public GlGetIntegervDelegate GetIntegerv { get; }
    public GlGenTexturesDelegate GenTextures { get; }
    public GlDeleteTexturesDelegate DeleteTextures { get; }
    public GlBindTextureDelegate BindTexture { get; }
    public GlTexImage2DDelegate TexImage2D { get; }
    public GlTexSubImage2DDelegate TexSubImage2D { get; }
    public GlTexParameteriDelegate TexParameteri { get; }
    public GlActiveTextureDelegate ActiveTexture { get; }
    public GlGenSamplersDelegate GenSamplers { get; }
    public GlDeleteSamplersDelegate DeleteSamplers { get; }
    public GlBindSamplerDelegate BindSampler { get; }
    public GlSamplerParameteriDelegate SamplerParameteri { get; }
    public GlGenVertexArraysDelegate GenVertexArrays { get; }
    public GlBindVertexArrayDelegate BindVertexArray { get; }
    public GlDeleteVertexArraysDelegate DeleteVertexArrays { get; }
    public GlEnableVertexAttribArrayDelegate EnableVertexAttribArray { get; }
    public GlVertexAttribPointerDelegate VertexAttribPointer { get; }
    public GlVertexAttribIPointerDelegate VertexAttribIPointer { get; }
    public GlVertexAttribDivisorDelegate VertexAttribDivisor { get; }
    public GlGenBuffersDelegate GenBuffers { get; }
    public GlDeleteBuffersDelegate DeleteBuffers { get; }
    public GlBindBufferDelegate BindBuffer { get; }
    public GlBufferDataDelegate BufferData { get; }
    public GlBufferSubDataDelegate BufferSubData { get; }
    public GlBindBufferBaseDelegate BindBufferBase { get; }
    public GlCreateShaderDelegate CreateShader { get; }
    public GlShaderSourceDelegate ShaderSource { get; }
    public GlCompileShaderDelegate CompileShader { get; }
    public GlGetShaderivDelegate GetShaderiv { get; }
    public GlGetShaderInfoLogDelegate GetShaderInfoLog { get; }
    public GlDeleteShaderDelegate DeleteShader { get; }
    public GlCreateProgramDelegate CreateProgram { get; }
    public GlAttachShaderDelegate AttachShader { get; }
    public GlLinkProgramDelegate LinkProgram { get; }
    public GlGetProgramivDelegate GetProgramiv { get; }
    public GlGetProgramInfoLogDelegate GetProgramInfoLog { get; }
    public GlDeleteProgramDelegate DeleteProgram { get; }
    public GlUseProgramDelegate UseProgram { get; }
    public GlGetUniformLocationDelegate GetUniformLocation { get; }
    public GlGetUniformBlockIndexDelegate GetUniformBlockIndex { get; }
    public GlUniformBlockBindingDelegate UniformBlockBinding { get; }
    public GlUniform1iDelegate Uniform1i { get; }
    public GlDrawArraysInstancedDelegate DrawArraysInstanced { get; }
    public GlEnableDelegate Enable { get; }
    public GlDisableDelegate Disable { get; }
    public GlBlendFuncSeparateDelegate BlendFuncSeparate { get; }
    public GlBlendEquationDelegate BlendEquation { get; }
    public GlViewportDelegate Viewport { get; }
    public GlScissorDelegate Scissor { get; }
    public GlClearColorDelegate ClearColor { get; }
    public GlClearDelegate Clear { get; }
    public GlColorMaskDelegate ColorMask { get; }
    public GlPixelStoreiDelegate PixelStorei { get; }
    public GlReadPixelsDelegate ReadPixels { get; }
    public GlBlitFramebufferDelegate BlitFramebuffer { get; }
    public GlGenFramebuffersDelegate GenFramebuffers { get; }
    public GlDeleteFramebuffersDelegate DeleteFramebuffers { get; }
    public GlBindFramebufferDelegate BindFramebuffer { get; }
    public GlFramebufferTexture2DDelegate FramebufferTexture2D { get; }
    public GlCheckFramebufferStatusDelegate CheckFramebufferStatus { get; }
    public GlCopyTexSubImage2DDelegate CopyTexSubImage2D { get; }
    public GlFenceSyncDelegate FenceSync { get; }
    public GlClientWaitSyncDelegate ClientWaitSync { get; }
    public GlDeleteSyncDelegate DeleteSync { get; }
    public GlFinishDelegate Finish { get; }
    public GlFlushDelegate Flush { get; }
    public GlEglImageTargetTexture2DOesDelegate? EglImageTargetTexture2DOes { get; }

    GlesApi(Func<string, IntPtr>? resolvePtr, Func<string, Type, Delegate?>? resolveDelegate)
    {
        T Get<T>(string name) where T : Delegate
        {
            if (resolveDelegate is not null)
            {
                return (resolveDelegate(name, typeof(T)) as T)
                       ?? throw new MissingMemberException("GL function not found: " + name);
            }
            var p = resolvePtr!(name);
            return NativeLibraryLoader.TryGetDelegate<T>(p)
                   ?? throw new MissingMemberException("GL function not found: " + name);
        }

        T? GetOpt<T>(string name) where T : Delegate
        {
            if (resolveDelegate is not null)
                return resolveDelegate(name, typeof(T)) as T;
            var p = resolvePtr!(name);
            return NativeLibraryLoader.TryGetDelegate<T>(p);
        }

        GetString = Get<GlGetStringDelegate>("glGetString");
        GetError = Get<GlGetErrorDelegate>("glGetError");
        GetIntegerv = Get<GlGetIntegervDelegate>("glGetIntegerv");
        GenTextures = Get<GlGenTexturesDelegate>("glGenTextures");
        DeleteTextures = Get<GlDeleteTexturesDelegate>("glDeleteTextures");
        BindTexture = Get<GlBindTextureDelegate>("glBindTexture");
        TexImage2D = Get<GlTexImage2DDelegate>("glTexImage2D");
        TexSubImage2D = Get<GlTexSubImage2DDelegate>("glTexSubImage2D");
        TexParameteri = Get<GlTexParameteriDelegate>("glTexParameteri");
        ActiveTexture = Get<GlActiveTextureDelegate>("glActiveTexture");
        GenSamplers = Get<GlGenSamplersDelegate>("glGenSamplers");
        DeleteSamplers = Get<GlDeleteSamplersDelegate>("glDeleteSamplers");
        BindSampler = Get<GlBindSamplerDelegate>("glBindSampler");
        SamplerParameteri = Get<GlSamplerParameteriDelegate>("glSamplerParameteri");
        GenVertexArrays = Get<GlGenVertexArraysDelegate>("glGenVertexArrays");
        BindVertexArray = Get<GlBindVertexArrayDelegate>("glBindVertexArray");
        DeleteVertexArrays = Get<GlDeleteVertexArraysDelegate>("glDeleteVertexArrays");
        EnableVertexAttribArray = Get<GlEnableVertexAttribArrayDelegate>("glEnableVertexAttribArray");
        VertexAttribPointer = Get<GlVertexAttribPointerDelegate>("glVertexAttribPointer");
        VertexAttribIPointer = Get<GlVertexAttribIPointerDelegate>("glVertexAttribIPointer");
        VertexAttribDivisor = Get<GlVertexAttribDivisorDelegate>("glVertexAttribDivisor");
        GenBuffers = Get<GlGenBuffersDelegate>("glGenBuffers");
        DeleteBuffers = Get<GlDeleteBuffersDelegate>("glDeleteBuffers");
        BindBuffer = Get<GlBindBufferDelegate>("glBindBuffer");
        BufferData = Get<GlBufferDataDelegate>("glBufferData");
        BufferSubData = Get<GlBufferSubDataDelegate>("glBufferSubData");
        BindBufferBase = Get<GlBindBufferBaseDelegate>("glBindBufferBase");
        CreateShader = Get<GlCreateShaderDelegate>("glCreateShader");
        ShaderSource = Get<GlShaderSourceDelegate>("glShaderSource");
        CompileShader = Get<GlCompileShaderDelegate>("glCompileShader");
        GetShaderiv = Get<GlGetShaderivDelegate>("glGetShaderiv");
        GetShaderInfoLog = Get<GlGetShaderInfoLogDelegate>("glGetShaderInfoLog");
        DeleteShader = Get<GlDeleteShaderDelegate>("glDeleteShader");
        CreateProgram = Get<GlCreateProgramDelegate>("glCreateProgram");
        AttachShader = Get<GlAttachShaderDelegate>("glAttachShader");
        LinkProgram = Get<GlLinkProgramDelegate>("glLinkProgram");
        GetProgramiv = Get<GlGetProgramivDelegate>("glGetProgramiv");
        GetProgramInfoLog = Get<GlGetProgramInfoLogDelegate>("glGetProgramInfoLog");
        DeleteProgram = Get<GlDeleteProgramDelegate>("glDeleteProgram");
        UseProgram = Get<GlUseProgramDelegate>("glUseProgram");
        GetUniformLocation = Get<GlGetUniformLocationDelegate>("glGetUniformLocation");
        GetUniformBlockIndex = Get<GlGetUniformBlockIndexDelegate>("glGetUniformBlockIndex");
        UniformBlockBinding = Get<GlUniformBlockBindingDelegate>("glUniformBlockBinding");
        Uniform1i = Get<GlUniform1iDelegate>("glUniform1i");
        DrawArraysInstanced = Get<GlDrawArraysInstancedDelegate>("glDrawArraysInstanced");
        Enable = Get<GlEnableDelegate>("glEnable");
        Disable = Get<GlDisableDelegate>("glDisable");
        BlendFuncSeparate = Get<GlBlendFuncSeparateDelegate>("glBlendFuncSeparate");
        BlendEquation = Get<GlBlendEquationDelegate>("glBlendEquation");
        Viewport = Get<GlViewportDelegate>("glViewport");
        Scissor = Get<GlScissorDelegate>("glScissor");
        ClearColor = Get<GlClearColorDelegate>("glClearColor");
        Clear = Get<GlClearDelegate>("glClear");
        ColorMask = Get<GlColorMaskDelegate>("glColorMask");
        PixelStorei = Get<GlPixelStoreiDelegate>("glPixelStorei");
        ReadPixels = Get<GlReadPixelsDelegate>("glReadPixels");
        BlitFramebuffer = Get<GlBlitFramebufferDelegate>("glBlitFramebuffer");
        GenFramebuffers = Get<GlGenFramebuffersDelegate>("glGenFramebuffers");
        DeleteFramebuffers = Get<GlDeleteFramebuffersDelegate>("glDeleteFramebuffers");
        BindFramebuffer = Get<GlBindFramebufferDelegate>("glBindFramebuffer");
        FramebufferTexture2D = Get<GlFramebufferTexture2DDelegate>("glFramebufferTexture2D");
        CheckFramebufferStatus = Get<GlCheckFramebufferStatusDelegate>("glCheckFramebufferStatus");
        CopyTexSubImage2D = Get<GlCopyTexSubImage2DDelegate>("glCopyTexSubImage2D");
        FenceSync = Get<GlFenceSyncDelegate>("glFenceSync");
        ClientWaitSync = Get<GlClientWaitSyncDelegate>("glClientWaitSync");
        DeleteSync = Get<GlDeleteSyncDelegate>("glDeleteSync");
        Finish = Get<GlFinishDelegate>("glFinish");
        Flush = Get<GlFlushDelegate>("glFlush");
        EglImageTargetTexture2DOes = GetOpt<GlEglImageTargetTexture2DOesDelegate>("glEGLImageTargetTexture2DOES");
    }

    /// <summary>
    /// 装载全部入口点。GL 函数优先经 <c>eglGetProcAddress</c>（跨驱动最可靠），失败时再 <c>dlsym</c> 已装载的 GLES 库。
    /// 缺少任一必需入口点返回 null。
    /// </summary>
    public static GlesApi? TryLoad(EglApi egl, IntPtr module)
    {
        IntPtr Resolve(string name)
        {
            var p = egl.GetProcAddress(name);
            if (p == IntPtr.Zero) p = NativeLibraryLoader.TryGetExport(module, name);
            return p;
        }

        try { return new GlesApi(Resolve, null); }
        catch (MissingMemberException) { return null; }
        catch (ArgumentException) { return null; }
    }

    /// <summary>单元测试用工厂：由测试提供托管委托替代真实 GL 入口点。</summary>
    internal static GlesApi CreateForTests(Func<string, Type, Delegate?> resolve) => new GlesApi(null, resolve);

    /// <summary>读 C 字符串（<c>glGetString</c> 的返回值）。失败时为 null。</summary>
    public string? GetStringValue(uint name)
    {
        var p = GetString(name);
        return p == IntPtr.Zero ? null : Marshal.PtrToStringAnsi(p);
    }
}
