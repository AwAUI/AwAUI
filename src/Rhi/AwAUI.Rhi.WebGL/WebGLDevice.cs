using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.WebGL.Interop;

namespace AwAUI.Rhi.WebGL;

/// <summary>
/// WebGL2 实现的 <see cref="GpuDevice"/>：一台 canvas 一个 WebGL2 上下文。所有 GL 调用都在 JS 侧，
/// 因此 C# 只负责录制（<see cref="WebGLCommandList"/> 编码到命令缓冲），提交时一次 JSImport 交给解释器。
/// <para>
/// 用法（opt-in）：先附加 canvas 且不要取 2D 上下文（AwAUI.Browser 的 <c>BrowserWindowOptions.WebGL</c>），
/// 再 <see cref="TryCreateAsync"/>；返回 null 时继续使用现有的软件 / 2D 呈现路径。
/// 设备丢失（<c>webglcontextlost</c>）会触发 <see cref="GpuDevice.DeviceLost"/>；恢复后设备继续可用，
/// 全部纹理按需重建（内容未定义，调用方每帧重画）。
/// </para>
/// 线程模型与 <see cref="GpuDevice"/> 一致：只在浏览器主线程使用。提交是同步的，没有真正的并发帧。
/// </summary>
public sealed class WebGLDevice : GpuDevice
{
    readonly int _canvasHandle;
    readonly HashSet<WebGLTexture> _textures = new();
    readonly List<WebGLTexture> _pendingCreates = new();
    readonly List<int> _pendingDestroys = new();
    readonly WebGLEncoder _prologueEncoder = new();
    readonly WebGLEncoder _epilogueEncoder = new();
    WebGLEncoder? _reusableEncoder = new();
    byte[] _combinedCommands = Array.Empty<byte>();
    int _externalTextureCount;
    bool _needsTextureReconcile;
    int _nextTextureId = 1;
    int _nextBufferId = 1;
    GpuCapabilities _capabilities;
    bool _lost;
    bool _disposed;
    bool _imported;

    WebGLDevice(int canvasHandle, int maxTextureSize)
    {
        _canvasHandle = canvasHandle;
        _capabilities = new GpuCapabilities(
            maxTextureSize > 0 ? maxTextureSize : 4096,
            supportsGpuTimestamps: false,
            supportsPerspectiveQuad: true)
        {
            SupportsTriangleMesh = true,
        };
        WebGLCallbacks.Register(canvasHandle, this);
    }

    /// <summary>创建 WebGL2 设备；没有 canvas、没有 WebGL2 或固定管线链接失败时返回 null。</summary>
    /// <param name="canvasHandle">JS 侧 canvas 表中的编号（<see cref="IWebCanvasSurface.CanvasHandle"/>）。</param>
    /// <param name="moduleUrl">awaui-webgl.js 的 URL；默认指向本包的静态 Web 资产。</param>
    /// <param name="alpha">canvas 是否带 alpha（预乘 alpha 合成）。</param>
    /// <param name="antialias">是否请求 MSAA；自绘的命令都是抗锯齿的，通常关闭。</param>
    /// <param name="preserveDrawingBuffer">是否需要 <c>toDataURL</c> 之类的读取；关闭时性能更好。</param>
    public static async Task<WebGLDevice?> TryCreateAsync(int canvasHandle, string? moduleUrl = null,
        bool alpha = true, bool antialias = false, bool preserveDrawingBuffer = false)
    {
        if (canvasHandle <= 0) return null;
        var device = new WebGLDevice(canvasHandle, 0);
        try
        {
#if !NETWASM && !AWAUI_NETWASM
            await JSHost.ImportAsync(WebGLInterop.ModuleName, moduleUrl ?? WebGLInterop.DefaultModuleUrl).ConfigureAwait(true);
#endif
            await WebGLInterop.Init().ConfigureAwait(true);
            device._imported = true;
            if (WebGLInterop.Create(canvasHandle, WebGLShaderSources.VertexSource, WebGLShaderSources.FragmentSource,
                    alpha, antialias, preserveDrawingBuffer,
                    WebGLShaderSources.PerspectiveVertexSource, WebGLShaderSources.PerspectiveFragmentSource) == 0)
            {
                device.ReleaseWithoutContext();
                return null;
            }
            bool hasTriangleMesh = WebGLInterop.InitTriangleMesh(
                canvasHandle, WebGLShaderSources.TriangleMeshVertexSource, WebGLShaderSources.TriangleMeshFragmentSource) != 0;
            int max = WebGLInterop.MaxTextureSize(canvasHandle);
            device._capabilities = new GpuCapabilities(
                max > 0 ? max : 4096,
                supportsGpuTimestamps: false,
                supportsPerspectiveQuad: true)
            {
                SupportsTriangleMesh = hasTriangleMesh,
            };
            return device;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // JS 模块加载 / 互操作不可用：与「没有 WebGL2」同样处理，调用方回退到软件后端
            device.ReleaseWithoutContext();
            return null;
        }
    }

    /// <summary>与 <see cref="TryCreateAsync"/> 相同，但失败时抛出异常（诊断 / 明确要求 GPU 的场景）。</summary>
    public static async Task<WebGLDevice> CreateAsync(int canvasHandle, string? moduleUrl = null,
        bool alpha = true, bool antialias = false, bool preserveDrawingBuffer = false)
    {
        if (canvasHandle <= 0) throw new ArgumentOutOfRangeException(nameof(canvasHandle));
        var device = await TryCreateAsync(canvasHandle, moduleUrl, alpha, antialias, preserveDrawingBuffer).ConfigureAwait(true);
        return device ?? throw new PlatformNotSupportedException("WebGL2 is not available for this canvas.");
    }

    public override string Name => "WebGL2 (canvas " + _canvasHandle + ")";

    public override string Api => "WebGL2";

    public override GpuCapabilities Capabilities => _capabilities;

    /// <summary>canvas 句柄。</summary>
    public int CanvasHandle => _canvasHandle;

    /// <summary>上下文当前是否丢失（丢失期间交换链取不到图像，调用方跳过帧）。</summary>
    public bool IsContextLost => _lost;

    /// <summary>上下文恢复后触发（设备资源已失效，调用方应丢弃并重建缓存的纹理）。</summary>
    public event Action? DeviceRestored;

    public override GpuDeviceInteropInfo? GetInteropInfo()
    {
        ThrowIfDisposed();
        return new GpuDeviceInteropInfo(
            new[] { ExternalGpuHandleKind.WebCanvasHandle },
            new[] { ExternalGpuSyncKind.ImplicitSameQueue },
            nativeDeviceHandle: (nint)_canvasHandle);
    }

    internal static GpuTextureFormat ValidateExternalTextureDesc(in ExternalGpuTextureDesc desc, int maxTextureSize)
    {
        if (desc.HandleKind != ExternalGpuHandleKind.WebCanvasHandle)
            throw new GpuInteropException($"WebGL2 backend only supports ExternalGpuHandleKind.WebCanvasHandle (got '{desc.HandleKind}').");
        if (desc.Handle <= 0 || desc.Handle > int.MaxValue)
            throw new GpuInteropException($"WebGL2 external canvas handle must be a positive 32-bit handle (got {desc.Handle}).");
        if (desc.Width <= 0 || desc.Height <= 0)
            throw new GpuInteropException($"External texture dimensions must be positive (got {desc.Width}x{desc.Height}).");
        if (desc.Width > maxTextureSize || desc.Height > maxTextureSize)
            throw new GpuInteropException($"External texture size {desc.Width}x{desc.Height} exceeds MaxTextureSize ({maxTextureSize}).");
        return desc.Format switch
        {
            ExternalGpuPixelFormat.Rgba8Unorm => GpuTextureFormat.Rgba8Unorm,
            ExternalGpuPixelFormat.Bgra8Unorm => GpuTextureFormat.Bgra8Unorm,
            ExternalGpuPixelFormat.Rgba16Float => GpuTextureFormat.Rgba16Float,
            _ => throw new GpuInteropException($"Unsupported external pixel format '{desc.Format}'."),
        };
    }

    public override GpuTexture ImportExternalTexture(in ExternalGpuTextureDesc desc)
    {
        ThrowIfDisposed();
        if (_lost) throw new GpuInteropException("The WebGL context was lost.");
        GpuTextureFormat format = ValidateExternalTextureDesc(in desc, Capabilities.MaxTextureSize);
        var texture = new WebGLTexture(
            this,
            _nextTextureId++,
            desc.Width,
            desc.Height,
            format,
            GpuTextureUsage.Sampled,
            owned: true,
            externalCanvasHandle: (int)desc.Handle,
            externalFlipY: !desc.TopLeftOrigin,
            externalPremultiplyAlpha: false);
        _textures.Add(texture);
        _externalTextureCount++;
        return texture;
    }

    public override GpuTexture CreateTexture(in GpuTextureDesc desc)
    {
        ThrowIfDisposed();
        int max = Capabilities.MaxTextureSize;
        if (desc.Width > max || desc.Height > max)
            throw new ArgumentOutOfRangeException(nameof(desc), $"Texture size {desc.Width}x{desc.Height} exceeds the device limit {max}.");
        var texture = new WebGLTexture(this, _nextTextureId++, desc.Width, desc.Height, desc.Format, desc.Usage, owned: true);
        _textures.Add(texture);
        _pendingCreates.Add(texture);
        return texture;
    }

    public override GpuSwapchain CreateSwapchain(NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        ThrowIfDisposed();
        var canvas = surface.GetFeature<IWebCanvasSurface>()
                     ?? throw new NotSupportedException("The WebGL device requires a surface that provides IWebCanvasSurface.");
        if (canvas.CanvasHandle != _canvasHandle)
            throw new NotSupportedException("The surface belongs to a different WebGL canvas.");
        return new WebGLSwapchain(this, surface.Size);
    }

    public override GpuCommandList BeginCommands()
    {
        ThrowIfDisposed();
        var encoder = _reusableEncoder;
        if (encoder is not null)
        {
            _reusableEncoder = null;
            encoder.Reset();
        }
        else
        {
            encoder = new WebGLEncoder();
        }
        return new WebGLCommandList(this, encoder);
    }

    internal void ReturnEncoder(WebGLEncoder encoder)
    {
        if (_disposed) return;
        encoder.Reset();
        _reusableEncoder ??= encoder;
    }

    /// <summary>WebGL 提交是同步的：JSImport 返回时全部命令已经执行。</summary>
    public override void WaitIdle() { }

    internal int AllocateBufferId() => _nextBufferId++;

    internal void ReleaseTexture(WebGLTexture texture)
    {
        if (_textures.Remove(texture) && texture.IsExternal && _externalTextureCount > 0)
            _externalTextureCount--;
        // 即使纹理尚未提交（例如 MaskAtlas 临时页在 Submit 前就被 EndFrame 释放），仍需先由前导创建、
        // 待本帧命令执行完毕后再在尾声销毁，避免本帧命令引用不存在的纹理 ID。
        _pendingDestroys.Add(texture.Id);
    }

    /// <summary>提交一帧：前导创建纹理 → 执行帧命令 → 尾声销毁已释放纹理（保证本帧引用的临时纹理在绘制期间保持存活）。</summary>
    internal WebGLSubmission Submit(byte[] commands, int commandLength, byte[] data, int dataLength)
    {
        if (_disposed) return new WebGLSubmission("The WebGL device has been disposed.");
        if (!_imported) return new WebGLSubmission("The WebGL module is not loaded.");
        if (_lost) return new WebGLSubmission();

        byte[] combined;
        int combinedLength;
        if (_pendingCreates.Count == 0 && _pendingDestroys.Count == 0 && _externalTextureCount == 0 && !_needsTextureReconcile)
        {
            // 稳态热路径：零前导/尾声编码与零数组拷贝，直接提交本帧命令缓冲。
            combined = commands;
            combinedLength = commandLength;
        }
        else
        {
            BuildPrologue();
            BuildEpilogue();
            int prologueLength = _prologueEncoder.CommandLength;
            int epilogueLength = _epilogueEncoder.CommandLength;
            if (prologueLength == 0 && epilogueLength == 0)
            {
                combined = commands;
                combinedLength = commandLength;
            }
            else
            {
                combinedLength = prologueLength + commandLength + epilogueLength;
                if (_combinedCommands.Length < combinedLength)
                {
                    int cap = Math.Max(1024, _combinedCommands.Length);
                    while (cap < combinedLength) cap *= 2;
                    _combinedCommands = new byte[cap];
                }
                combined = _combinedCommands;
                if (prologueLength > 0) Array.Copy(_prologueEncoder.CommandBuffer, 0, combined, 0, prologueLength);
                if (commandLength > 0) Array.Copy(commands, 0, combined, prologueLength, commandLength);
                if (epilogueLength > 0) Array.Copy(_epilogueEncoder.CommandBuffer, 0, combined, prologueLength + commandLength, epilogueLength);
            }
        }

        int status;
        unsafe
        {
            fixed (byte* commandPtr = combined)
            fixed (byte* dataPtr = data)
            {
                status = WebGLInterop.Submit(_canvasHandle,
                    combinedLength == 0 ? IntPtr.Zero : (IntPtr)commandPtr, combinedLength,
                    dataLength == 0 ? IntPtr.Zero : (IntPtr)dataPtr, dataLength);
            }
        }

        switch (status)
        {
            case 0:
                return new WebGLSubmission();
            case 1:
                MarkLost();
                return new WebGLSubmission("The WebGL context was lost.");
            default:
                return new WebGLSubmission("The WebGL command interpreter failed.");
        }
    }

    void BuildPrologue()
    {
        var prologue = _prologueEncoder;
        prologue.Reset();
        // 先创建本帧新建的纹理（含在 Submit 前已 Dispose 的临时页纹理），保证后续帧命令引用的 ID 均有效。
        for (int i = 0; i < _pendingCreates.Count; i++)
        {
            var texture = _pendingCreates[i];
            if (texture.GpuCreated) continue;
            prologue.CreateTexture(texture.Id, texture.Width, texture.Height, texture.Format, texture.Usage);
            texture.GpuCreated = true;
        }
        _pendingCreates.Clear();

        if (_externalTextureCount > 0 || _needsTextureReconcile)
        {
            _needsTextureReconcile = false;
            foreach (var texture in _textures)
            {
                if (texture.IsDisposed) continue;
                if (texture.IsExternal)
                {
                    // 外部 Canvas 纹理每帧可能更新内容，在提交前导刷新/导入其最新像素
                    prologue.ImportExternalTexture(
                        texture.Id,
                        texture.ExternalCanvasHandle,
                        texture.Width,
                        texture.Height,
                        texture.Format,
                        texture.ExternalFlipY,
                        texture.ExternalPremultiplyAlpha);
                    texture.GpuCreated = true;
                    continue;
                }
                if (texture.GpuCreated) continue;
                prologue.CreateTexture(texture.Id, texture.Width, texture.Height, texture.Format, texture.Usage);
                texture.GpuCreated = true;
            }
        }
    }

    void BuildEpilogue()
    {
        var epilogue = _epilogueEncoder;
        epilogue.Reset();
        for (int i = 0; i < _pendingDestroys.Count; i++)
            epilogue.DestroyTexture(_pendingDestroys[i]);
        _pendingDestroys.Clear();
    }

    /// <summary>JS 报告 <c>webglcontextlost</c>：全部 GL 对象失效，等恢复后按需重建。</summary>
    internal void HandleContextLost()
    {
        if (_disposed || _lost) return;
        MarkLost();
    }

    /// <summary>JS 报告 <c>webglcontextrestored</c>：设备继续可用。</summary>
    internal void HandleContextRestored()
    {
        if (_disposed) return;
        _lost = false;
        foreach (var texture in _textures) texture.GpuCreated = false;
        _needsTextureReconcile = true;
        DeviceRestored?.Invoke();
    }

    void MarkLost()
    {
        if (_lost) return;
        _lost = true;
        _pendingCreates.Clear();
        _pendingDestroys.Clear();
        foreach (var texture in _textures) texture.GpuCreated = false;
        _needsTextureReconcile = true;
        OnDeviceLost();
    }

    void ReleaseWithoutContext()
    {
        _disposed = true;
        WebGLCallbacks.Unregister(_canvasHandle, this);
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(WebGLDevice));
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _textures.Clear();
        _pendingCreates.Clear();
        _pendingDestroys.Clear();
        _externalTextureCount = 0;
        _reusableEncoder = null;
        _combinedCommands = Array.Empty<byte>();
        WebGLCallbacks.Unregister(_canvasHandle, this);
        if (_imported)
        {
            try { WebGLInterop.Dispose(_canvasHandle); }
            catch (Exception e) when (e is not OutOfMemoryException) { /* 页面正在卸载：忽略 */ }
        }
    }
}
