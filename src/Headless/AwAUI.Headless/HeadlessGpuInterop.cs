using System;
using System.Collections.Generic;
using System.Threading;
using AwAUI.Graphics.Interop;

namespace AwAUI.Headless;

/// <summary>
/// 无头 GPU 外部纹理互操作模拟实现（design/33 D64–D65，遵守 D23 仅派生 <see cref="GpuInteropFeature"/> 抽象基类）：
/// 可在无物理 GPU 环境下完整测试零拷贝 <see cref="GpuSurface"/> 与 <c>&lt;GpuViewport&gt;</c> 的导入校验、纹理生命周期与设备丢失恢复。
/// </summary>
public sealed class HeadlessGpuInteropFeature : GpuInteropFeature
{
    static readonly ExternalGpuHandleKind[] DefaultHandleKinds =
    [
        ExternalGpuHandleKind.DxgiNtHandle,
        ExternalGpuHandleKind.DxgiGlobalHandle,
        ExternalGpuHandleKind.IOSurface,
        ExternalGpuHandleKind.DmaBufFd,
        ExternalGpuHandleKind.VulkanOpaqueFd,
        ExternalGpuHandleKind.HardwareBuffer,
        ExternalGpuHandleKind.WebCanvasHandle,
    ];

    static readonly ExternalGpuSyncKind[] DefaultSyncKinds =
    [
        ExternalGpuSyncKind.None,
        ExternalGpuSyncKind.DxgiKeyedMutex,
        ExternalGpuSyncKind.MetalSharedEvent,
        ExternalGpuSyncKind.ExternalSemaphore,
        ExternalGpuSyncKind.ImplicitSameQueue,
    ];

    readonly object _gate = new();
    readonly List<HeadlessImportedGpuTexture> _importedTextures = new();
    readonly List<GpuSurface> _createdSurfaces = new();
    readonly string _backendApi;
    readonly IReadOnlyList<ExternalGpuHandleKind> _supportedHandleKinds;
    readonly IReadOnlyList<ExternalGpuSyncKind> _supportedSyncKinds;
    readonly byte[] _adapterLuid;
    readonly byte[] _deviceUuid;
    readonly nint _nativeDeviceHandle;
    bool _available = true;
    int _contextLostCount;

    public HeadlessGpuInteropFeature(
        string backendApi = "Headless",
        IReadOnlyList<ExternalGpuHandleKind>? supportedHandleKinds = null,
        IReadOnlyList<ExternalGpuSyncKind>? supportedSyncKinds = null,
        byte[]? adapterLuid = null,
        byte[]? deviceUuid = null,
        nint nativeDeviceHandle = 0x48454144)
    {
        if (string.IsNullOrWhiteSpace(backendApi))
            throw new ArgumentException("Backend API name cannot be null or whitespace.", nameof(backendApi));
        _backendApi = backendApi;
        _supportedHandleKinds = supportedHandleKinds ?? DefaultHandleKinds;
        _supportedSyncKinds = supportedSyncKinds ?? DefaultSyncKinds;
        _adapterLuid = adapterLuid ?? [0x41, 0x77, 0x41, 0x00, 0x00, 0x00, 0x00, 0x01];
        _deviceUuid = deviceUuid ?? [0x41, 0x77, 0x41, 0x55, 0x49, 0x48, 0x65, 0x61, 0x64, 0x6C, 0x65, 0x73, 0x73, 0x47, 0x50, 0x55];
        _nativeDeviceHandle = nativeDeviceHandle;
    }

    public override string BackendApi => _backendApi;

    public override bool IsAvailable => Volatile.Read(ref _available);

    public override IReadOnlyList<ExternalGpuHandleKind> SupportedHandleKinds => _supportedHandleKinds;

    public override IReadOnlyList<ExternalGpuSyncKind> SupportedSyncKinds => _supportedSyncKinds;

    public override ReadOnlyMemory<byte> AdapterLuid => _adapterLuid;

    public override ReadOnlyMemory<byte> DeviceUuid => _deviceUuid;

    public override nint NativeDeviceHandle => _nativeDeviceHandle;

    /// <summary>允许导入的最大单边像素尺寸；超过时 <see cref="ImportTexture"/> 抛出 <see cref="GpuInteropException"/>。</summary>
    public int MaxTextureDimension { get; set; } = 16384;

    /// <summary>所有曾经成功导入的外部纹理快照（含已释放或因设备丢失而失效的项）。</summary>
    public IReadOnlyList<HeadlessImportedGpuTexture> ImportedTextures
    {
        get
        {
            lock (_gate) return _importedTextures.ToArray();
        }
    }

    /// <summary>当前仍然有效（未释放且未因设备丢失失效）的已导入纹理快照。</summary>
    public IReadOnlyList<HeadlessImportedGpuTexture> ActiveTextures
    {
        get
        {
            lock (_gate)
            {
                var list = new List<HeadlessImportedGpuTexture>();
                for (int i = 0; i < _importedTextures.Count; i++)
                {
                    if (_importedTextures[i].IsValid) list.Add(_importedTextures[i]);
                }
                return list;
            }
        }
    }

    /// <summary>通过 <see cref="CreateSurface"/> 创建的 <see cref="GpuSurface"/> 列表快照。</summary>
    public IReadOnlyList<GpuSurface> CreatedSurfaces
    {
        get
        {
            lock (_gate) return _createdSurfaces.ToArray();
        }
    }

    /// <summary>成功导入纹理的累计次数。</summary>
    public int ImportCount
    {
        get
        {
            lock (_gate) return _importedTextures.Count;
        }
    }

    /// <summary>已触发 <see cref="SimulateContextLost"/> 的累计次数。</summary>
    public int ContextLostCount => Volatile.Read(ref _contextLostCount);

    public override ImportedGpuTexture ImportTexture(in ExternalGpuTextureDesc desc)
    {
        if (!IsAvailable)
            throw new GpuInteropException($"{BackendApi}: GPU interop context is unavailable (context lost).");

        if (desc.HandleKind == ExternalGpuHandleKind.None)
            throw new GpuInteropException($"{BackendApi}: External GPU handle kind must not be None.");

        if (!IsHandleKindSupported(desc.HandleKind))
            throw new GpuInteropException($"{BackendApi}: External GPU handle kind '{desc.HandleKind}' is not supported.");

        if (desc.Handle == 0 || (IsFdHandle(desc.HandleKind) && desc.Handle < 0))
            throw new GpuInteropException($"{BackendApi}: External GPU handle must be non-zero (and positive for file descriptors).");

        int maxDim = Math.Max(1, MaxTextureDimension);
        if (desc.Width <= 0 || desc.Height <= 0)
            throw new GpuInteropException($"{BackendApi}: External GPU texture size must be positive (got {desc.Width}x{desc.Height}).");

        if (desc.Width > maxDim || desc.Height > maxDim)
            throw new GpuInteropException($"{BackendApi}: External GPU texture size {desc.Width}x{desc.Height} exceeds limit {maxDim}.");

        if (desc.MemoryOffset < 0 || desc.MemorySize < 0 || desc.RowPitch < 0)
            throw new GpuInteropException($"{BackendApi}: MemoryOffset, MemorySize, and RowPitch must be non-negative.");

        var texture = new HeadlessImportedGpuTexture(in desc);
        lock (_gate)
        {
            if (!_available)
            {
                texture.Invalidate();
                throw new GpuInteropException($"{BackendApi}: GPU interop context became unavailable during import.");
            }
            _importedTextures.Add(texture);
        }
        return texture;
    }

    public override GpuSurface CreateSurface()
    {
        var surface = new GpuSurface();
        lock (_gate) _createdSurfaces.Add(surface);
        return surface;
    }

    /// <summary>
    /// 模拟 GPU 设备丢失：将 <see cref="IsAvailable"/> 置为 false，使全部已导入纹理的 <see cref="ImportedGpuTexture.IsValid"/>
    /// 失效，随后触发 <see cref="GpuInteropFeature.ContextLost"/> 事件。
    /// </summary>
    public void SimulateContextLost()
    {
        HeadlessImportedGpuTexture[] snapshot;
        lock (_gate)
        {
            Volatile.Write(ref _available, false);
            Interlocked.Increment(ref _contextLostCount);
            snapshot = _importedTextures.ToArray();
        }
        for (int i = 0; i < snapshot.Length; i++)
            snapshot[i].Invalidate();
        OnContextLost();
    }

    /// <summary>
    /// 模拟宿主重建设备资源（表面丢失 / 恢复、内存压力）：全部已导入纹理失效，<see cref="IsAvailable"/> 不变，
    /// 随后触发 <see cref="GpuInteropFeature.ResourcesInvalidated"/>。
    /// </summary>
    public void SimulateResourcesInvalidated()
    {
        HeadlessImportedGpuTexture[] snapshot;
        lock (_gate) snapshot = _importedTextures.ToArray();
        for (int i = 0; i < snapshot.Length; i++)
            snapshot[i].Invalidate();
        OnResourcesInvalidated();
    }

    /// <summary>模拟 GPU 设备恢复：重新允许导入新纹理（此前失效的旧纹理保持无效状态）。</summary>
    public void SimulateContextRestored()
    {
        lock (_gate) Volatile.Write(ref _available, true);
    }

    bool IsHandleKindSupported(ExternalGpuHandleKind kind)
    {
        for (int i = 0; i < _supportedHandleKinds.Count; i++)
            if (_supportedHandleKinds[i] == kind) return true;
        return false;
    }

    static bool IsFdHandle(ExternalGpuHandleKind kind) =>
        kind is ExternalGpuHandleKind.DmaBufFd or ExternalGpuHandleKind.VulkanOpaqueFd;
}

/// <summary>无头环境下由 <see cref="HeadlessGpuInteropFeature"/> 导入的外部 GPU 纹理记录（遵守 D23 派生抽象基类）。</summary>
public sealed class HeadlessImportedGpuTexture : ImportedGpuTexture
{
    int _disposed;
    int _invalidated;

    internal HeadlessImportedGpuTexture(in ExternalGpuTextureDesc desc)
    {
        Desc = desc;
        Size = new PixelSize(desc.Width, desc.Height);
    }

    /// <summary>导入时的完整纹理描述。</summary>
    public ExternalGpuTextureDesc Desc { get; }

    public ExternalGpuHandleKind HandleKind => Desc.HandleKind;

    public nint Handle => Desc.Handle;

    public bool OwnsHandle => Desc.OwnsHandle;

    public override PixelSize Size { get; }

    public override ExternalGpuPixelFormat Format => Desc.Format;

    public override bool TopLeftOrigin => Desc.TopLeftOrigin;

    public override bool IsPremultiplied => Desc.IsPremultiplied;

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public bool IsInvalidated => Volatile.Read(ref _invalidated) != 0;

    public override bool IsValid => Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _invalidated) == 0;

    internal void Invalidate() => Volatile.Write(ref _invalidated, 1);

    public override void Dispose() => Interlocked.Exchange(ref _disposed, 1);
}
