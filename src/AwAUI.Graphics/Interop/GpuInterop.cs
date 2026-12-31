using System;
using System.Collections.Generic;
using System.Threading;

namespace AwAUI.Graphics.Interop;

/// <summary>外部 GPU 纹理句柄类型（design/33 D64–D65）。</summary>
public enum ExternalGpuHandleKind : byte
{
    None = 0,
    /// <summary>Windows DXGI Shared NT Handle（<c>CreateSharedHandle</c> / <c>OpenSharedResource1</c>），兼容 D3D11 / D3D12 / Vulkan。</summary>
    DxgiNtHandle,
    /// <summary>Windows 传统全局共享句柄（<c>IDXGIResource.GetSharedHandle</c>）。</summary>
    DxgiGlobalHandle,
    /// <summary>macOS / iOS <c>IOSurfaceRef</c>，兼容 Metal / OpenGL / VideoToolbox / WebGPU。</summary>
    IOSurface,
    /// <summary>Linux / Android DMA-BUF 文件描述符（支持 Vulkan 与 EGL/GLES）。</summary>
    DmaBufFd,
    /// <summary>Linux / Android Vulkan Opaque FD（<c>VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT</c>）。</summary>
    VulkanOpaqueFd,
    /// <summary>Android / HarmonyOS <c>AHardwareBuffer*</c> / <c>OH_NativeBuffer*</c> 指针。</summary>
    HardwareBuffer,
    /// <summary>Web 平台同源 <c>OffscreenCanvas</c> / <c>HTMLCanvasElement</c> / <c>WebGLTexture</c> 注册句柄。</summary>
    WebCanvasHandle,
}

/// <summary>外部 GPU 纹理的跨队列 / 跨 API 同步机制。</summary>
public enum ExternalGpuSyncKind : byte
{
    None = 0,
    /// <summary>Windows <c>IDXGIKeyedMutex</c>（<see cref="ExternalGpuFrameSync.AcquireKey"/> / <see cref="ExternalGpuFrameSync.ReleaseKey"/>）。</summary>
    DxgiKeyedMutex,
    /// <summary>macOS / iOS <c>MTLSharedEvent</c>（递增信号值）。</summary>
    MetalSharedEvent,
    /// <summary>Vulkan / EGL 外部信号量或 Android Sync Fence FD。</summary>
    ExternalSemaphore,
    /// <summary>同设备同队列隐式有序（或调用方已完成 Flush / Wait）。</summary>
    ImplicitSameQueue,
}

/// <summary>外部 GPU 纹理像素格式。</summary>
public enum ExternalGpuPixelFormat : byte
{
    Rgba8Unorm = 0,
    Bgra8Unorm = 1,
    Rgba16Float = 2,
}

/// <summary>待导入的外部 GPU 纹理描述。导入时校验宽高与句柄合法性。</summary>
public readonly struct ExternalGpuTextureDesc
{
    public ExternalGpuHandleKind HandleKind { get; init; }

    /// <summary>原生平台句柄值（NT Handle、IOSurfaceRef、FD、AHardwareBuffer*、Web Canvas ID 等）。</summary>
    public nint Handle { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public ExternalGpuPixelFormat Format { get; init; }

    /// <summary>显存偏移（Vulkan Opaque FD / DMA-BUF 使用）。</summary>
    public long MemoryOffset { get; init; }

    /// <summary>显存分配总大小（Vulkan 外部内存导入使用）。</summary>
    public long MemorySize { get; init; }

    /// <summary>行步长（字节；DMA-BUF 可选，0 表示由平台推导）。</summary>
    public int RowPitch { get; init; }

    /// <summary>DRM 格式修饰符（Linux DMA-BUF 可选）。</summary>
    public ulong DrmFormatModifier { get; init; }

    /// <summary>纹理原点是否在左上角（D3D11 / Metal / Vulkan 为 true，OpenGL 默认 FBO 为 false，合成时自动翻转 V）。</summary>
    public bool TopLeftOrigin { get; init; }

    /// <summary>像素是否为预乘 Alpha；为 false 时合成着色器自动做直线转预乘。</summary>
    public bool IsPremultiplied { get; init; }

    /// <summary>是否在释放导入纹理时关闭底层句柄（默认 false，由外部创建方管理）。</summary>
    public bool OwnsHandle { get; init; }
}

/// <summary>单帧提交时携带的跨 API 同步参数。</summary>
public readonly struct ExternalGpuFrameSync
{
    /// <summary>默认防死锁超时（毫秒）。</summary>
    public const uint DefaultTimeoutMs = 16;

    /// <summary>允许的最大等待超时上限（毫秒），防止外部引擎卡死 UI 渲染线程。</summary>
    public const uint MaxTimeoutMs = 100;

    public ExternalGpuSyncKind Kind { get; init; }

    /// <summary>原生同步对象句柄（<c>MTLSharedEvent</c>、Vulkan 信号量 / FD、EGL Sync FD 等）。</summary>
    public nint SyncHandle { get; init; }

    /// <summary><c>IDXGIKeyedMutex::AcquireSync</c> 键或 <c>MTLSharedEvent</c> 等待值。</summary>
    public ulong AcquireKey { get; init; }

    /// <summary><c>IDXGIKeyedMutex::ReleaseSync</c> 键或 <c>MTLSharedEvent</c> 信号值。</summary>
    public ulong ReleaseKey { get; init; }

    /// <summary>等待超时（毫秒；0 表示使用 <see cref="DefaultTimeoutMs"/>，超出上限自动钳制到 <see cref="MaxTimeoutMs"/>）。</summary>
    public uint TimeoutMs { get; init; }

    public uint EffectiveTimeoutMs => TimeoutMs == 0 ? DefaultTimeoutMs : Math.Min(TimeoutMs, MaxTimeoutMs);
}

/// <summary>GPU 外部纹理互操作异常。</summary>
public sealed class GpuInteropException : Exception
{
    public GpuInteropException(string message) : base(message) { }
    public GpuInteropException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>已导入到当前 <see cref="RenderBackend"/> 的外部 GPU 纹理（抽象基类，遵守 D23）。</summary>
public abstract class ImportedGpuTexture : IDisposable
{
    public abstract PixelSize Size { get; }
    public abstract ExternalGpuPixelFormat Format { get; }
    public abstract bool TopLeftOrigin { get; }
    public abstract bool IsPremultiplied { get; }
    public abstract bool IsValid { get; }
    public abstract void Dispose();
}

/// <summary>
/// GPU 外部纹理互操作能力（经 <see cref="RenderBackend.GetFeature{T}"/> 查询）。
/// 软件渲染后端返回 null；设备丢失后 <see cref="IsAvailable"/> 变为 false 并触发 <see cref="ContextLost"/>。
/// 宿主重建设备资源（表面丢失 / 恢复、内存压力）时触发 <see cref="ResourcesInvalidated"/>：此前导入的纹理失效，能力本身仍可用。
/// </summary>
public abstract class GpuInteropFeature
{
    public abstract string BackendApi { get; }
    public abstract bool IsAvailable { get; }
    public abstract IReadOnlyList<ExternalGpuHandleKind> SupportedHandleKinds { get; }
    public abstract IReadOnlyList<ExternalGpuSyncKind> SupportedSyncKinds { get; }

    /// <summary>后端 GPU 适配器 LUID（Windows 8 字节），供外部引擎选择同一张物理显卡以避免跨 GPU 拷贝。</summary>
    public virtual ReadOnlyMemory<byte> AdapterLuid => default;

    /// <summary>后端 GPU 设备 UUID（Vulkan 16 字节）。</summary>
    public virtual ReadOnlyMemory<byte> DeviceUuid => default;

    /// <summary>只读原生设备句柄（如 <c>ID3D11Device*</c> / <c>id&lt;MTLDevice&gt;</c> / <c>VkDevice</c>）；不可用时为 0。</summary>
    public virtual nint NativeDeviceHandle => 0;

    public abstract ImportedGpuTexture ImportTexture(in ExternalGpuTextureDesc desc);

    public virtual GpuSurface CreateSurface() => new GpuSurface();

    /// <summary>设备丢失或后端释放：<see cref="IsAvailable"/> 已变为 false，之后不能再导入纹理。</summary>
    public event Action? ContextLost;

    /// <summary>
    /// 设备资源被重建（平台表面丢失 / 恢复、系统内存压力等）：此前导入的纹理 <see cref="ImportedGpuTexture.IsValid"/> 变为 false，
    /// 但 <see cref="IsAvailable"/> 保持不变，使用方应释放旧纹理并重新导入。可能在任意线程触发。
    /// </summary>
    public event Action? ResourcesInvalidated;

    protected void OnContextLost() => ContextLost?.Invoke();

    protected void OnResourcesInvalidated() => ResourcesInvalidated?.Invoke();
}

/// <summary>单帧提交给 <see cref="GpuSurface"/> 的不可变快照。</summary>
public sealed class GpuSurfaceFrame
{
    int _consumed;

    internal GpuSurfaceFrame(ImportedGpuTexture? texture, in ExternalGpuFrameSync sync, Bitmap? softwareFallback, Action? onConsumed, long serial)
    {
        Texture = texture;
        Sync = sync;
        SoftwareFallback = softwareFallback;
        OnConsumed = onConsumed;
        Serial = serial;
    }

    public ImportedGpuTexture? Texture { get; }
    public ExternalGpuFrameSync Sync { get; }
    public Bitmap? SoftwareFallback { get; }
    public Action? OnConsumed { get; }
    public long Serial { get; }

    /// <summary>标记该帧已被合成或被新帧覆盖（Mailbox 语义），至多触发一次 <see cref="OnConsumed"/>。</summary>
    public void NotifyConsumed()
    {
        if (Interlocked.Exchange(ref _consumed, 1) == 0)
            OnConsumed?.Invoke();
    }
}

/// <summary>
/// 可被 <see cref="DisplayList"/> 零拷贝绘制的外部 GPU 表面（类似 <see cref="Bitmap"/>，安全进入资源表）。
/// 线程安全：外部 3D 渲染线程可随时 <see cref="Present"/> 提交新帧（Mailbox 语义，覆盖未消费旧帧时立即通知回收），
/// UI / 渲染线程在绘制时原子读取最新帧。
/// </summary>
public class GpuSurface : IDisposable
{
    readonly object _gate = new();
    GpuSurfaceFrame? _current;
    long _serial;
    bool _disposed;

    public PixelSize Size
    {
        get
        {
            var f = Volatile.Read(ref _current);
            if (f is null) return default;
            if (f.Texture is { } t) return t.Size;
            if (f.SoftwareFallback is { } bmp) return new PixelSize(bmp.Width, bmp.Height);
            return default;
        }
    }

    public long FrameSerial => Volatile.Read(ref _serial);

    public bool IsDisposed => Volatile.Read(ref _disposed);

    /// <summary>新帧提交或清空时触发（可能来自外部渲染线程；UI 层应按需调度到主线程标脏）。</summary>
    public event Action? FramePresented;

    /// <summary>提交一张已导入的外部 GPU 纹理作为最新帧。</summary>
    public virtual void Present(ImportedGpuTexture texture, in ExternalGpuFrameSync sync = default, Action? onConsumed = null)
    {
        if (texture is null) throw new ArgumentNullException(nameof(texture));
        GpuSurfaceFrame? replaced;
        lock (_gate)
        {
            if (_disposed)
            {
                onConsumed?.Invoke();
                return;
            }
            long serial = ++_serial;
            replaced = _current;
            _current = new GpuSurfaceFrame(texture, sync, replaced?.SoftwareFallback, onConsumed, serial);
        }
        replaced?.NotifyConsumed();
        FramePresented?.Invoke();
    }

    /// <summary>软件后端或 GPU 不可用时的可选 CPU 位图兜底（保留既有 GPU 纹理引用，供混合模式回退）。</summary>
    public virtual void PresentSoftwareFallback(Bitmap bitmap)
    {
        if (bitmap is null) throw new ArgumentNullException(nameof(bitmap));
        lock (_gate)
        {
            if (_disposed) return;
            long serial = ++_serial;
            var prev = _current;
            _current = new GpuSurfaceFrame(prev?.Texture, prev?.Sync ?? default, bitmap, prev?.OnConsumed, serial);
        }
        FramePresented?.Invoke();
    }

    /// <summary>
    /// 提交一张 CPU 位图作为最新帧（清除旧 GPU 纹理并以 Mailbox 语义在被覆盖或消费后回调 <paramref name="onConsumed"/> 归还缓冲池），
    /// 同时兼容软件渲染后端与 GPU 渲染后端（#339）。
    /// </summary>
    public virtual void PresentSoftwareFrame(Bitmap bitmap, Action? onConsumed = null)
    {
        if (bitmap is null) throw new ArgumentNullException(nameof(bitmap));
        GpuSurfaceFrame? replaced;
        lock (_gate)
        {
            if (_disposed)
            {
                onConsumed?.Invoke();
                return;
            }
            long serial = ++_serial;
            replaced = _current;
            _current = new GpuSurfaceFrame(texture: null, sync: default, bitmap, onConsumed, serial);
        }
        replaced?.NotifyConsumed();
        FramePresented?.Invoke();
    }

    /// <summary>渲染后端读取当前最新帧快照。</summary>
    public GpuSurfaceFrame? AcquireLatestFrame() => Volatile.Read(ref _current);

    /// <summary>清空当前帧并通知旧帧可回收。</summary>
    public virtual void Clear()
    {
        GpuSurfaceFrame? prev;
        lock (_gate)
        {
            prev = _current;
            _current = null;
            _serial++;
        }
        prev?.NotifyConsumed();
        FramePresented?.Invoke();
    }

    public virtual void Dispose()
    {
        GpuSurfaceFrame? prev;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            prev = _current;
            _current = null;
        }
        prev?.NotifyConsumed();
    }
}
