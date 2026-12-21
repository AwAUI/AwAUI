using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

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

    public const uint GL_COLOR = 0x1800;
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
    public const uint GL_UNIFORM_BUFFER_OFFSET_ALIGNMENT = 0x8A34;

    public const uint GL_ARRAY_BUFFER = 0x8892;
    public const uint GL_UNIFORM_BUFFER = 0x8A11;
    public const uint GL_STREAM_DRAW = 0x88E0;

    public const uint GL_FRAGMENT_SHADER = 0x8B30;
    public const uint GL_VERTEX_SHADER = 0x8B31;
    public const uint GL_COMPILE_STATUS = 0x8B81;
    public const uint GL_LINK_STATUS = 0x8B82;
    public const uint GL_INFO_LOG_LENGTH = 0x8B84;
    public const uint GL_PROGRAM_BINARY_RETRIEVABLE_HINT = 0x8257;
    public const uint GL_PROGRAM_BINARY_LENGTH = 0x8741;
    public const uint GL_NUM_PROGRAM_BINARY_FORMATS = 0x87FE;
    public const uint GL_PROGRAM_BINARY_FORMATS = 0x87FF;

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

// ------------------------------------------------------------------ 单元测试桩委托签名（仅 CreateForTests 使用）
// 生产路径直接使用 delegate* unmanaged[Stdcall] 原生函数指针 calli，零托管委托分配、零封送跳板。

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
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlBindBufferRangeDelegate(uint target, uint index, int buffer, IntPtr offset, IntPtr size);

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
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlProgramParameteriDelegate(int program, uint pname, int value);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlGetProgramBinaryDelegate(int program, int bufSize, out int length, out uint binaryFormat, IntPtr binary);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlProgramBinaryDelegate(int program, uint binaryFormat, IntPtr binary, int length);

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
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlInvalidateFramebufferDelegate(uint target, int numAttachments, IntPtr attachments);

[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate IntPtr GlFenceSyncDelegate(uint condition, uint flags);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate uint GlClientWaitSyncDelegate(IntPtr sync, uint flags, ulong timeout);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlDeleteSyncDelegate(IntPtr sync);
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlFinishDelegate();
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlFlushDelegate();
[UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void GlEglImageTargetTexture2DOesDelegate(uint target, IntPtr image);

/// <summary>
/// 动态装载的 GLES 3.0 非托管函数指针表（C# 15 内存安全 Discharge / Propagate 边界）。
/// 生产路径直接将 <c>eglGetProcAddress</c> 指针存入 <c>delegate* unmanaged[Stdcall]</c> 字段并以 <c>calli</c> 调用（零托管委托分配）；
/// 纯标量/单句柄入口在内部 Discharge，裸内存指针入口标记 <c>unsafe</c> 向调用方 Propagate 内存生命周期契约。
/// </summary>
internal sealed class GlesApi
{
    /// <summary>候选库名，按优先顺序（Linux / Android / ANGLE）。GL 入口点优先经 eglGetProcAddress 取得，库只作后备。</summary>
    internal static readonly string[] LibraryNames =
    {
        "libGLESv2.so.2", "libGLESv3.so", "libGLESv2.so", "libGLESv2.dylib", "libGLESv2.dll", "GLESv2",
    };

    // 仅在 CreateForTests 中持有被 Marshal.GetFunctionPointerForDelegate 暴露的测试委托，防止 GC 回收；生产路径为 null。
    readonly List<Delegate>? _pinnedTestDelegates;

    readonly delegate* unmanaged[Stdcall]<uint, IntPtr> _getString;
    readonly delegate* unmanaged[Stdcall]<uint> _getError;
    readonly delegate* unmanaged[Stdcall]<uint, int*, void> _getIntegerv;
    readonly delegate* unmanaged[Stdcall]<int, int*, void> _genTextures;
    readonly delegate* unmanaged[Stdcall]<int, int*, void> _deleteTextures;
    readonly delegate* unmanaged[Stdcall]<uint, int, void> _bindTexture;
    readonly delegate* unmanaged[Stdcall]<uint, int, int, int, int, int, uint, uint, IntPtr, void> _texImage2D;
    readonly delegate* unmanaged[Stdcall]<uint, int, int, int, int, int, uint, uint, IntPtr, void> _texSubImage2D;
    readonly delegate* unmanaged[Stdcall]<uint, uint, int, void> _texParameteri;
    readonly delegate* unmanaged[Stdcall]<uint, void> _activeTexture;
    readonly delegate* unmanaged[Stdcall]<int, int*, void> _genSamplers;
    readonly delegate* unmanaged[Stdcall]<int, int*, void> _deleteSamplers;
    readonly delegate* unmanaged[Stdcall]<uint, int, void> _bindSampler;
    readonly delegate* unmanaged[Stdcall]<int, uint, int, void> _samplerParameteri;
    readonly delegate* unmanaged[Stdcall]<int, int*, void> _genVertexArrays;
    readonly delegate* unmanaged[Stdcall]<int, void> _bindVertexArray;
    readonly delegate* unmanaged[Stdcall]<int, int*, void> _deleteVertexArrays;
    readonly delegate* unmanaged[Stdcall]<uint, void> _enableVertexAttribArray;
    readonly delegate* unmanaged[Stdcall]<uint, int, uint, byte, int, IntPtr, void> _vertexAttribPointer;
    readonly delegate* unmanaged[Stdcall]<uint, int, uint, int, IntPtr, void> _vertexAttribIPointer;
    readonly delegate* unmanaged[Stdcall]<uint, uint, void> _vertexAttribDivisor;
    readonly delegate* unmanaged[Stdcall]<int, int*, void> _genBuffers;
    readonly delegate* unmanaged[Stdcall]<int, int*, void> _deleteBuffers;
    readonly delegate* unmanaged[Stdcall]<uint, int, void> _bindBuffer;
    readonly delegate* unmanaged[Stdcall]<uint, IntPtr, IntPtr, uint, void> _bufferData;
    readonly delegate* unmanaged[Stdcall]<uint, IntPtr, IntPtr, IntPtr, void> _bufferSubData;
    readonly delegate* unmanaged[Stdcall]<uint, uint, int, void> _bindBufferBase;
    readonly delegate* unmanaged[Stdcall]<uint, uint, int, IntPtr, IntPtr, void> _bindBufferRange;
    readonly delegate* unmanaged[Stdcall]<uint, int> _createShader;
    readonly delegate* unmanaged[Stdcall]<int, int, IntPtr, IntPtr, void> _shaderSource;
    readonly delegate* unmanaged[Stdcall]<int, void> _compileShader;
    readonly delegate* unmanaged[Stdcall]<int, uint, int*, void> _getShaderiv;
    readonly delegate* unmanaged[Stdcall]<int, int, int*, IntPtr, void> _getShaderInfoLog;
    readonly delegate* unmanaged[Stdcall]<int, void> _deleteShader;
    readonly delegate* unmanaged[Stdcall]<int> _createProgram;
    readonly delegate* unmanaged[Stdcall]<int, int, void> _attachShader;
    readonly delegate* unmanaged[Stdcall]<int, void> _linkProgram;
    readonly delegate* unmanaged[Stdcall]<int, uint, int*, void> _getProgramiv;
    readonly delegate* unmanaged[Stdcall]<int, int, int*, IntPtr, void> _getProgramInfoLog;
    readonly delegate* unmanaged[Stdcall]<int, void> _deleteProgram;
    readonly delegate* unmanaged[Stdcall]<int, void> _useProgram;
    readonly delegate* unmanaged[Stdcall]<int, byte*, int> _getUniformLocation;
    readonly delegate* unmanaged[Stdcall]<int, byte*, uint> _getUniformBlockIndex;
    readonly delegate* unmanaged[Stdcall]<int, uint, uint, void> _uniformBlockBinding;
    readonly delegate* unmanaged[Stdcall]<int, int, void> _uniform1i;
    readonly delegate* unmanaged[Stdcall]<int, uint, int, void> _programParameteri;
    readonly delegate* unmanaged[Stdcall]<int, int, int*, uint*, IntPtr, void> _getProgramBinary;
    readonly delegate* unmanaged[Stdcall]<int, uint, IntPtr, int, void> _programBinary;
    readonly delegate* unmanaged[Stdcall]<uint, int, int, int, void> _drawArraysInstanced;
    readonly delegate* unmanaged[Stdcall]<uint, void> _enable;
    readonly delegate* unmanaged[Stdcall]<uint, void> _disable;
    readonly delegate* unmanaged[Stdcall]<uint, uint, uint, uint, void> _blendFuncSeparate;
    readonly delegate* unmanaged[Stdcall]<uint, void> _blendEquation;
    readonly delegate* unmanaged[Stdcall]<int, int, int, int, void> _viewport;
    readonly delegate* unmanaged[Stdcall]<int, int, int, int, void> _scissor;
    readonly delegate* unmanaged[Stdcall]<float, float, float, float, void> _clearColor;
    readonly delegate* unmanaged[Stdcall]<uint, void> _clear;
    readonly delegate* unmanaged[Stdcall]<byte, byte, byte, byte, void> _colorMask;
    readonly delegate* unmanaged[Stdcall]<uint, int, void> _pixelStorei;
    readonly delegate* unmanaged[Stdcall]<int, int, int, int, uint, uint, IntPtr, void> _readPixels;
    readonly delegate* unmanaged[Stdcall]<int, int, int, int, int, int, int, int, uint, uint, void> _blitFramebuffer;
    readonly delegate* unmanaged[Stdcall]<int, int*, void> _genFramebuffers;
    readonly delegate* unmanaged[Stdcall]<int, int*, void> _deleteFramebuffers;
    readonly delegate* unmanaged[Stdcall]<uint, int, void> _bindFramebuffer;
    readonly delegate* unmanaged[Stdcall]<uint, uint, uint, int, int, void> _framebufferTexture2D;
    readonly delegate* unmanaged[Stdcall]<uint, uint> _checkFramebufferStatus;
    readonly delegate* unmanaged[Stdcall]<uint, int, int, int, int, int, int, int, void> _copyTexSubImage2D;
    readonly delegate* unmanaged[Stdcall]<uint, int, uint*, void> _invalidateFramebuffer;
    readonly delegate* unmanaged[Stdcall]<uint, uint, IntPtr> _fenceSync;
    readonly delegate* unmanaged[Stdcall]<IntPtr, uint, ulong, uint> _clientWaitSync;
    readonly delegate* unmanaged[Stdcall]<IntPtr, void> _deleteSync;
    readonly delegate* unmanaged[Stdcall]<void> _finish;
    readonly delegate* unmanaged[Stdcall]<void> _flush;
    readonly delegate* unmanaged[Stdcall]<uint, IntPtr, void> _eglImageTargetTexture2DOes;

    GlesApi(Func<string, IntPtr>? resolvePtr, Func<string, Type, Delegate?>? resolveDelegate)
    {
        List<Delegate>? pinned = resolveDelegate is not null ? new List<Delegate>(60) : null;
        _pinnedTestDelegates = pinned;

        IntPtr GetPtr<T>(string name) where T : Delegate
        {
            if (resolveDelegate is not null)
            {
                var d = (resolveDelegate(name, typeof(T)) as T)
                        ?? throw new MissingMemberException("GL function not found: " + name);
                pinned!.Add(d);
                return Marshal.GetFunctionPointerForDelegate(d);
            }
            IntPtr p = resolvePtr!(name);
            if (p == IntPtr.Zero)
                throw new MissingMemberException("GL function not found: " + name);
            return p;
        }

        IntPtr GetOptPtr<T>(string name) where T : Delegate
        {
            if (resolveDelegate is not null)
            {
                if (resolveDelegate(name, typeof(T)) is not T d) return IntPtr.Zero;
                pinned!.Add(d);
                return Marshal.GetFunctionPointerForDelegate(d);
            }
            return resolvePtr!(name);
        }

        _getString = (delegate* unmanaged[Stdcall]<uint, IntPtr>)GetPtr<GlGetStringDelegate>("glGetString");
        _getError = (delegate* unmanaged[Stdcall]<uint>)GetPtr<GlGetErrorDelegate>("glGetError");
        _getIntegerv = (delegate* unmanaged[Stdcall]<uint, int*, void>)GetPtr<GlGetIntegervDelegate>("glGetIntegerv");
        _genTextures = (delegate* unmanaged[Stdcall]<int, int*, void>)GetPtr<GlGenTexturesDelegate>("glGenTextures");
        _deleteTextures = (delegate* unmanaged[Stdcall]<int, int*, void>)GetPtr<GlDeleteTexturesDelegate>("glDeleteTextures");
        _bindTexture = (delegate* unmanaged[Stdcall]<uint, int, void>)GetPtr<GlBindTextureDelegate>("glBindTexture");
        _texImage2D = (delegate* unmanaged[Stdcall]<uint, int, int, int, int, int, uint, uint, IntPtr, void>)GetPtr<GlTexImage2DDelegate>("glTexImage2D");
        _texSubImage2D = (delegate* unmanaged[Stdcall]<uint, int, int, int, int, int, uint, uint, IntPtr, void>)GetPtr<GlTexSubImage2DDelegate>("glTexSubImage2D");
        _texParameteri = (delegate* unmanaged[Stdcall]<uint, uint, int, void>)GetPtr<GlTexParameteriDelegate>("glTexParameteri");
        _activeTexture = (delegate* unmanaged[Stdcall]<uint, void>)GetPtr<GlActiveTextureDelegate>("glActiveTexture");
        _genSamplers = (delegate* unmanaged[Stdcall]<int, int*, void>)GetPtr<GlGenSamplersDelegate>("glGenSamplers");
        _deleteSamplers = (delegate* unmanaged[Stdcall]<int, int*, void>)GetPtr<GlDeleteSamplersDelegate>("glDeleteSamplers");
        _bindSampler = (delegate* unmanaged[Stdcall]<uint, int, void>)GetPtr<GlBindSamplerDelegate>("glBindSampler");
        _samplerParameteri = (delegate* unmanaged[Stdcall]<int, uint, int, void>)GetPtr<GlSamplerParameteriDelegate>("glSamplerParameteri");
        _genVertexArrays = (delegate* unmanaged[Stdcall]<int, int*, void>)GetPtr<GlGenVertexArraysDelegate>("glGenVertexArrays");
        _bindVertexArray = (delegate* unmanaged[Stdcall]<int, void>)GetPtr<GlBindVertexArrayDelegate>("glBindVertexArray");
        _deleteVertexArrays = (delegate* unmanaged[Stdcall]<int, int*, void>)GetPtr<GlDeleteVertexArraysDelegate>("glDeleteVertexArrays");
        _enableVertexAttribArray = (delegate* unmanaged[Stdcall]<uint, void>)GetPtr<GlEnableVertexAttribArrayDelegate>("glEnableVertexAttribArray");
        _vertexAttribPointer = (delegate* unmanaged[Stdcall]<uint, int, uint, byte, int, IntPtr, void>)GetPtr<GlVertexAttribPointerDelegate>("glVertexAttribPointer");
        _vertexAttribIPointer = (delegate* unmanaged[Stdcall]<uint, int, uint, int, IntPtr, void>)GetPtr<GlVertexAttribIPointerDelegate>("glVertexAttribIPointer");
        _vertexAttribDivisor = (delegate* unmanaged[Stdcall]<uint, uint, void>)GetPtr<GlVertexAttribDivisorDelegate>("glVertexAttribDivisor");
        _genBuffers = (delegate* unmanaged[Stdcall]<int, int*, void>)GetPtr<GlGenBuffersDelegate>("glGenBuffers");
        _deleteBuffers = (delegate* unmanaged[Stdcall]<int, int*, void>)GetPtr<GlDeleteBuffersDelegate>("glDeleteBuffers");
        _bindBuffer = (delegate* unmanaged[Stdcall]<uint, int, void>)GetPtr<GlBindBufferDelegate>("glBindBuffer");
        _bufferData = (delegate* unmanaged[Stdcall]<uint, IntPtr, IntPtr, uint, void>)GetPtr<GlBufferDataDelegate>("glBufferData");
        _bufferSubData = (delegate* unmanaged[Stdcall]<uint, IntPtr, IntPtr, IntPtr, void>)GetPtr<GlBufferSubDataDelegate>("glBufferSubData");
        _bindBufferBase = (delegate* unmanaged[Stdcall]<uint, uint, int, void>)GetPtr<GlBindBufferBaseDelegate>("glBindBufferBase");
        _bindBufferRange = (delegate* unmanaged[Stdcall]<uint, uint, int, IntPtr, IntPtr, void>)GetOptPtr<GlBindBufferRangeDelegate>("glBindBufferRange");
        _createShader = (delegate* unmanaged[Stdcall]<uint, int>)GetPtr<GlCreateShaderDelegate>("glCreateShader");
        _shaderSource = (delegate* unmanaged[Stdcall]<int, int, IntPtr, IntPtr, void>)GetPtr<GlShaderSourceDelegate>("glShaderSource");
        _compileShader = (delegate* unmanaged[Stdcall]<int, void>)GetPtr<GlCompileShaderDelegate>("glCompileShader");
        _getShaderiv = (delegate* unmanaged[Stdcall]<int, uint, int*, void>)GetPtr<GlGetShaderivDelegate>("glGetShaderiv");
        _getShaderInfoLog = (delegate* unmanaged[Stdcall]<int, int, int*, IntPtr, void>)GetPtr<GlGetShaderInfoLogDelegate>("glGetShaderInfoLog");
        _deleteShader = (delegate* unmanaged[Stdcall]<int, void>)GetPtr<GlDeleteShaderDelegate>("glDeleteShader");
        _createProgram = (delegate* unmanaged[Stdcall]<int>)GetPtr<GlCreateProgramDelegate>("glCreateProgram");
        _attachShader = (delegate* unmanaged[Stdcall]<int, int, void>)GetPtr<GlAttachShaderDelegate>("glAttachShader");
        _linkProgram = (delegate* unmanaged[Stdcall]<int, void>)GetPtr<GlLinkProgramDelegate>("glLinkProgram");
        _getProgramiv = (delegate* unmanaged[Stdcall]<int, uint, int*, void>)GetPtr<GlGetProgramivDelegate>("glGetProgramiv");
        _getProgramInfoLog = (delegate* unmanaged[Stdcall]<int, int, int*, IntPtr, void>)GetPtr<GlGetProgramInfoLogDelegate>("glGetProgramInfoLog");
        _deleteProgram = (delegate* unmanaged[Stdcall]<int, void>)GetPtr<GlDeleteProgramDelegate>("glDeleteProgram");
        _useProgram = (delegate* unmanaged[Stdcall]<int, void>)GetPtr<GlUseProgramDelegate>("glUseProgram");
        _getUniformLocation = (delegate* unmanaged[Stdcall]<int, byte*, int>)GetPtr<GlGetUniformLocationDelegate>("glGetUniformLocation");
        _getUniformBlockIndex = (delegate* unmanaged[Stdcall]<int, byte*, uint>)GetPtr<GlGetUniformBlockIndexDelegate>("glGetUniformBlockIndex");
        _uniformBlockBinding = (delegate* unmanaged[Stdcall]<int, uint, uint, void>)GetPtr<GlUniformBlockBindingDelegate>("glUniformBlockBinding");
        _uniform1i = (delegate* unmanaged[Stdcall]<int, int, void>)GetPtr<GlUniform1iDelegate>("glUniform1i");
        _programParameteri = (delegate* unmanaged[Stdcall]<int, uint, int, void>)GetOptPtr<GlProgramParameteriDelegate>("glProgramParameteri");
        _getProgramBinary = (delegate* unmanaged[Stdcall]<int, int, int*, uint*, IntPtr, void>)GetOptPtr<GlGetProgramBinaryDelegate>("glGetProgramBinary");
        _programBinary = (delegate* unmanaged[Stdcall]<int, uint, IntPtr, int, void>)GetOptPtr<GlProgramBinaryDelegate>("glProgramBinary");
        _drawArraysInstanced = (delegate* unmanaged[Stdcall]<uint, int, int, int, void>)GetPtr<GlDrawArraysInstancedDelegate>("glDrawArraysInstanced");
        _enable = (delegate* unmanaged[Stdcall]<uint, void>)GetPtr<GlEnableDelegate>("glEnable");
        _disable = (delegate* unmanaged[Stdcall]<uint, void>)GetPtr<GlDisableDelegate>("glDisable");
        _blendFuncSeparate = (delegate* unmanaged[Stdcall]<uint, uint, uint, uint, void>)GetPtr<GlBlendFuncSeparateDelegate>("glBlendFuncSeparate");
        _blendEquation = (delegate* unmanaged[Stdcall]<uint, void>)GetPtr<GlBlendEquationDelegate>("glBlendEquation");
        _viewport = (delegate* unmanaged[Stdcall]<int, int, int, int, void>)GetPtr<GlViewportDelegate>("glViewport");
        _scissor = (delegate* unmanaged[Stdcall]<int, int, int, int, void>)GetPtr<GlScissorDelegate>("glScissor");
        _clearColor = (delegate* unmanaged[Stdcall]<float, float, float, float, void>)GetPtr<GlClearColorDelegate>("glClearColor");
        _clear = (delegate* unmanaged[Stdcall]<uint, void>)GetPtr<GlClearDelegate>("glClear");
        _colorMask = (delegate* unmanaged[Stdcall]<byte, byte, byte, byte, void>)GetPtr<GlColorMaskDelegate>("glColorMask");
        _pixelStorei = (delegate* unmanaged[Stdcall]<uint, int, void>)GetPtr<GlPixelStoreiDelegate>("glPixelStorei");
        _readPixels = (delegate* unmanaged[Stdcall]<int, int, int, int, uint, uint, IntPtr, void>)GetPtr<GlReadPixelsDelegate>("glReadPixels");
        _blitFramebuffer = (delegate* unmanaged[Stdcall]<int, int, int, int, int, int, int, int, uint, uint, void>)GetPtr<GlBlitFramebufferDelegate>("glBlitFramebuffer");
        _genFramebuffers = (delegate* unmanaged[Stdcall]<int, int*, void>)GetPtr<GlGenFramebuffersDelegate>("glGenFramebuffers");
        _deleteFramebuffers = (delegate* unmanaged[Stdcall]<int, int*, void>)GetPtr<GlDeleteFramebuffersDelegate>("glDeleteFramebuffers");
        _bindFramebuffer = (delegate* unmanaged[Stdcall]<uint, int, void>)GetPtr<GlBindFramebufferDelegate>("glBindFramebuffer");
        _framebufferTexture2D = (delegate* unmanaged[Stdcall]<uint, uint, uint, int, int, void>)GetPtr<GlFramebufferTexture2DDelegate>("glFramebufferTexture2D");
        _checkFramebufferStatus = (delegate* unmanaged[Stdcall]<uint, uint>)GetPtr<GlCheckFramebufferStatusDelegate>("glCheckFramebufferStatus");
        _copyTexSubImage2D = (delegate* unmanaged[Stdcall]<uint, int, int, int, int, int, int, int, void>)GetPtr<GlCopyTexSubImage2DDelegate>("glCopyTexSubImage2D");
        _invalidateFramebuffer = (delegate* unmanaged[Stdcall]<uint, int, uint*, void>)GetOptPtr<GlInvalidateFramebufferDelegate>("glInvalidateFramebuffer");
        _fenceSync = (delegate* unmanaged[Stdcall]<uint, uint, IntPtr>)GetPtr<GlFenceSyncDelegate>("glFenceSync");
        _clientWaitSync = (delegate* unmanaged[Stdcall]<IntPtr, uint, ulong, uint>)GetPtr<GlClientWaitSyncDelegate>("glClientWaitSync");
        _deleteSync = (delegate* unmanaged[Stdcall]<IntPtr, void>)GetPtr<GlDeleteSyncDelegate>("glDeleteSync");
        _finish = (delegate* unmanaged[Stdcall]<void>)GetPtr<GlFinishDelegate>("glFinish");
        _flush = (delegate* unmanaged[Stdcall]<void>)GetPtr<GlFlushDelegate>("glFlush");
        _eglImageTargetTexture2DOes = (delegate* unmanaged[Stdcall]<uint, IntPtr, void>)GetOptPtr<GlEglImageTargetTexture2DOesDelegate>("glEGLImageTargetTexture2DOES");
    }

    public bool HasEglImageTargetTexture2DOes => _eglImageTargetTexture2DOes != null;
    public bool HasBindBufferRange => _bindBufferRange != null;
    public bool HasInvalidateFramebuffer => _invalidateFramebuffer != null;
    public bool HasProgramBinary => _programParameteri != null && _getProgramBinary != null && _programBinary != null;

    // ------------------------------------------------------------------ Safe Discharged Entry Points

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint GetError() => unsafe(_getError());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GetIntegerv(uint pname, out int data)
    {
        Span<int> buf = stackalloc int[4];
        buf[0] = 0;
        fixed (int* p = buf)
            unsafe { _getIntegerv(pname, p); }
        data = buf[0];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GenTextures(int n, out int textures)
    {
        if (n != 1) throw new ArgumentOutOfRangeException(nameof(n));
        int id = 0;
        unsafe { _genTextures(1, &id); }
        textures = id;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DeleteTextures(int n, ref int textures)
    {
        if (n != 1) throw new ArgumentOutOfRangeException(nameof(n));
        int id = textures;
        unsafe { _deleteTextures(1, &id); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BindTexture(uint target, int texture) { unsafe { _bindTexture(target, texture); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void TexParameteri(uint target, uint pname, int param) { unsafe { _texParameteri(target, pname, param); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ActiveTexture(uint texture) { unsafe { _activeTexture(texture); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GenSamplers(int n, out int samplers)
    {
        if (n != 1) throw new ArgumentOutOfRangeException(nameof(n));
        int id = 0;
        unsafe { _genSamplers(1, &id); }
        samplers = id;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DeleteSamplers(int n, ref int samplers)
    {
        if (n != 1) throw new ArgumentOutOfRangeException(nameof(n));
        int id = samplers;
        unsafe { _deleteSamplers(1, &id); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BindSampler(uint unit, int sampler) { unsafe { _bindSampler(unit, sampler); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SamplerParameteri(int sampler, uint pname, int param) { unsafe { _samplerParameteri(sampler, pname, param); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GenVertexArrays(int n, out int arrays)
    {
        if (n != 1) throw new ArgumentOutOfRangeException(nameof(n));
        int id = 0;
        unsafe { _genVertexArrays(1, &id); }
        arrays = id;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BindVertexArray(int array) { unsafe { _bindVertexArray(array); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DeleteVertexArrays(int n, ref int arrays)
    {
        if (n != 1) throw new ArgumentOutOfRangeException(nameof(n));
        int id = arrays;
        unsafe { _deleteVertexArrays(1, &id); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnableVertexAttribArray(uint index) { unsafe { _enableVertexAttribArray(index); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void VertexAttribDivisor(uint index, uint divisor) { unsafe { _vertexAttribDivisor(index, divisor); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GenBuffers(int n, out int buffers)
    {
        if (n != 1) throw new ArgumentOutOfRangeException(nameof(n));
        int id = 0;
        unsafe { _genBuffers(1, &id); }
        buffers = id;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DeleteBuffers(int n, ref int buffers)
    {
        if (n != 1) throw new ArgumentOutOfRangeException(nameof(n));
        int id = buffers;
        unsafe { _deleteBuffers(1, &id); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BindBuffer(uint target, int buffer) { unsafe { _bindBuffer(target, buffer); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BindBufferBase(uint target, uint index, int buffer) { unsafe { _bindBufferBase(target, index, buffer); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BindBufferRange(uint target, uint index, int buffer, IntPtr offset, IntPtr size)
    {
        if (_bindBufferRange != null) unsafe { _bindBufferRange(target, index, buffer, offset, size); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CreateShader(uint type) => unsafe(_createShader(type));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CompileShader(int shader) { unsafe { _compileShader(shader); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GetShaderiv(int shader, uint pname, out int value)
    {
        int v = 0;
        unsafe { _getShaderiv(shader, pname, &v); }
        value = v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DeleteShader(int shader) { unsafe { _deleteShader(shader); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CreateProgram() => unsafe(_createProgram());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AttachShader(int program, int shader) { unsafe { _attachShader(program, shader); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void LinkProgram(int program) { unsafe { _linkProgram(program); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GetProgramiv(int program, uint pname, out int value)
    {
        int v = 0;
        unsafe { _getProgramiv(program, pname, &v); }
        value = v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DeleteProgram(int program) { unsafe { _deleteProgram(program); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void UseProgram(int program) { unsafe { _useProgram(program); } }

    public int GetUniformLocation(int program, string name)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        int maxBytes = Encoding.UTF8.GetMaxByteCount(name.Length) + 1;
        Span<byte> utf8 = maxBytes <= 256 ? stackalloc byte[maxBytes] : new byte[maxBytes];
        int written = Encoding.UTF8.GetBytes(name.AsSpan(), utf8);
        utf8[written] = 0;
        fixed (byte* p = utf8)
            return unsafe(_getUniformLocation(program, p));
    }

    public uint GetUniformBlockIndex(int program, string name)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        int maxBytes = Encoding.UTF8.GetMaxByteCount(name.Length) + 1;
        Span<byte> utf8 = maxBytes <= 256 ? stackalloc byte[maxBytes] : new byte[maxBytes];
        int written = Encoding.UTF8.GetBytes(name.AsSpan(), utf8);
        utf8[written] = 0;
        fixed (byte* p = utf8)
            return unsafe(_getUniformBlockIndex(program, p));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void UniformBlockBinding(int program, uint blockIndex, uint blockBinding) { unsafe { _uniformBlockBinding(program, blockIndex, blockBinding); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Uniform1i(int location, int value) { unsafe { _uniform1i(location, value); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ProgramParameteri(int program, uint pname, int value)
    {
        if (_programParameteri != null) unsafe { _programParameteri(program, pname, value); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DrawArraysInstanced(uint mode, int first, int count, int instanceCount) { unsafe { _drawArraysInstanced(mode, first, count, instanceCount); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Enable(uint cap) { unsafe { _enable(cap); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Disable(uint cap) { unsafe { _disable(cap); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BlendFuncSeparate(uint srcRgb, uint dstRgb, uint srcAlpha, uint dstAlpha) { unsafe { _blendFuncSeparate(srcRgb, dstRgb, srcAlpha, dstAlpha); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BlendEquation(uint mode) { unsafe { _blendEquation(mode); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Viewport(int x, int y, int width, int height) { unsafe { _viewport(x, y, width, height); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Scissor(int x, int y, int width, int height) { unsafe { _scissor(x, y, width, height); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ClearColor(float r, float g, float b, float a) { unsafe { _clearColor(r, g, b, a); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear(uint mask) { unsafe { _clear(mask); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ColorMask(byte r, byte g, byte b, byte a) { unsafe { _colorMask(r, g, b, a); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PixelStorei(uint pname, int param) { unsafe { _pixelStorei(pname, param); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, uint mask, uint filter)
    {
        unsafe { _blitFramebuffer(srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1, mask, filter); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GenFramebuffers(int n, out int framebuffers)
    {
        if (n != 1) throw new ArgumentOutOfRangeException(nameof(n));
        int id = 0;
        unsafe { _genFramebuffers(1, &id); }
        framebuffers = id;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DeleteFramebuffers(int n, ref int framebuffers)
    {
        if (n != 1) throw new ArgumentOutOfRangeException(nameof(n));
        int id = framebuffers;
        unsafe { _deleteFramebuffers(1, &id); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BindFramebuffer(uint target, int framebuffer) { unsafe { _bindFramebuffer(target, framebuffer); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void FramebufferTexture2D(uint target, uint attachment, uint textarget, int texture, int level)
    {
        unsafe { _framebufferTexture2D(target, attachment, textarget, texture, level); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint CheckFramebufferStatus(uint target) => unsafe(_checkFramebufferStatus(target));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CopyTexSubImage2D(uint target, int level, int xoffset, int yoffset, int x, int y, int width, int height)
    {
        unsafe { _copyTexSubImage2D(target, level, xoffset, yoffset, x, y, width, height); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void InvalidateFramebuffer(uint target, uint attachment)
    {
        if (_invalidateFramebuffer == null) return;
        uint a = attachment;
        unsafe { _invalidateFramebuffer(target, 1, &a); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public IntPtr FenceSync(uint condition, uint flags) => unsafe(_fenceSync(condition, flags));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ClientWaitSync(IntPtr sync, uint flags, ulong timeout) => unsafe(_clientWaitSync(sync, flags, timeout));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DeleteSync(IntPtr sync) { unsafe { _deleteSync(sync); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Finish() { unsafe { _finish(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Flush() { unsafe { _flush(); } }

    /// <summary>读 C 字符串（<c>glGetString</c> 的返回值）。失败时为 null。</summary>
    public string? GetStringValue(uint name)
    {
        IntPtr p = unsafe(_getString(name));
        return p == IntPtr.Zero ? null : unsafe(Marshal.PtrToStringAnsi(p));
    }

    // ------------------------------------------------------------------ Unsafe Propagated Entry Points

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe IntPtr GetString(uint name) => unsafe(_getString(name));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void TexImage2D(uint target, int level, int internalFormat, int width, int height, int border, uint format, uint type, IntPtr pixels)
    {
        unsafe { _texImage2D(target, level, internalFormat, width, height, border, format, type, pixels); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void TexSubImage2D(uint target, int level, int xoffset, int yoffset, int width, int height, uint format, uint type, IntPtr pixels)
    {
        unsafe { _texSubImage2D(target, level, xoffset, yoffset, width, height, format, type, pixels); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void VertexAttribPointer(uint index, int size, uint type, byte normalized, int stride, IntPtr pointer)
    {
        unsafe { _vertexAttribPointer(index, size, type, normalized, stride, pointer); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void VertexAttribIPointer(uint index, int size, uint type, int stride, IntPtr pointer)
    {
        unsafe { _vertexAttribIPointer(index, size, type, stride, pointer); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void BufferData(uint target, IntPtr size, IntPtr data, uint usage)
    {
        unsafe { _bufferData(target, size, data, usage); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void BufferSubData(uint target, IntPtr offset, IntPtr size, IntPtr data)
    {
        unsafe { _bufferSubData(target, offset, size, data); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void ShaderSource(int shader, int count, IntPtr strings, IntPtr lengths)
    {
        unsafe { _shaderSource(shader, count, strings, lengths); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void GetShaderInfoLog(int shader, int bufSize, out int length, IntPtr infoLog)
    {
        int len = 0;
        unsafe { _getShaderInfoLog(shader, bufSize, &len, infoLog); }
        length = len;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void GetProgramInfoLog(int program, int bufSize, out int length, IntPtr infoLog)
    {
        int len = 0;
        unsafe { _getProgramInfoLog(program, bufSize, &len, infoLog); }
        length = len;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void ReadPixels(int x, int y, int width, int height, uint format, uint type, IntPtr pixels)
    {
        unsafe { _readPixels(x, y, width, height, format, type, pixels); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void GetProgramBinary(int program, int bufSize, out int length, out uint binaryFormat, IntPtr binary)
    {
        if (_getProgramBinary == null)
        {
            length = 0;
            binaryFormat = 0;
            return;
        }
        int len = 0;
        uint fmt = 0;
        unsafe { _getProgramBinary(program, bufSize, &len, &fmt, binary); }
        length = len;
        binaryFormat = fmt;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void ProgramBinary(int program, uint binaryFormat, IntPtr binary, int length)
    {
        if (_programBinary == null) return;
        unsafe { _programBinary(program, binaryFormat, binary, length); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public unsafe void EglImageTargetTexture2DOes(uint target, IntPtr image)
    {
        if (_eglImageTargetTexture2DOes == null)
            throw new MissingMemberException("GL function not found: glEGLImageTargetTexture2DOES");
        unsafe { _eglImageTargetTexture2DOes(target, image); }
    }

    // ------------------------------------------------------------------ Loaders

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
}
