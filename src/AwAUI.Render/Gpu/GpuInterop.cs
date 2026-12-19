using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu;

/// <summary>
/// <see cref="GpuRenderBackend"/> 提供的零拷贝外部 GPU 纹理互操作实现（design/33 D64–D65）。
/// 校验尺寸与句柄后委托 <see cref="GpuDevice.ImportExternalTexture"/> 导入；设备丢失时自动置不可用并触发 <see cref="GpuInteropFeature.ContextLost"/>。
/// </summary>
internal sealed class BackendGpuInteropFeature : GpuInteropFeature
{
    readonly GpuRenderBackend _backend;
    readonly GpuDeviceInteropInfo _info;
    bool _contextLost;

    public BackendGpuInteropFeature(GpuRenderBackend backend, GpuDeviceInteropInfo info)
    {
        _backend = backend;
        _info = info;
    }

    public override string BackendApi => _backend.Device.Api;

    public override bool IsAvailable => !_contextLost && !_backend.IsDisposed;

    public override IReadOnlyList<ExternalGpuHandleKind> SupportedHandleKinds => _info.SupportedHandleKinds;

    public override IReadOnlyList<ExternalGpuSyncKind> SupportedSyncKinds => _info.SupportedSyncKinds;

    public override ReadOnlyMemory<byte> AdapterLuid => _info.AdapterLuid;

    public override ReadOnlyMemory<byte> DeviceUuid => _info.DeviceUuid;

    public override nint NativeDeviceHandle => _info.NativeDeviceHandle;

    public override ImportedGpuTexture ImportTexture(in ExternalGpuTextureDesc desc)
    {
        if (!IsAvailable)
            throw new GpuInteropException("GPU interop context is not available (device lost or disposed).");
        if (desc.HandleKind == ExternalGpuHandleKind.None)
            throw new GpuInteropException("External texture handle kind must not be None.");
        if (desc.Handle == 0)
            throw new GpuInteropException("External texture handle must be non-zero.");

        int maxSize = _backend.Device.Capabilities.MaxTextureSize;
        if (desc.Width < 1 || desc.Width > maxSize || desc.Height < 1 || desc.Height > maxSize)
            throw new GpuInteropException($"External texture dimensions {desc.Width}x{desc.Height} must be within [1, {maxSize}].");

        var texture = _backend.Device.ImportExternalTexture(in desc);
        if (texture is null)
            throw new GpuInteropException($"GPU device '{_backend.Device.Api}' returned null when importing external texture.");

        return new GpuImportedTexture(
            _backend,
            _backend.DeviceGeneration,
            texture,
            desc.Format,
            desc.TopLeftOrigin,
            desc.IsPremultiplied);
    }

    internal void NotifyContextLost()
    {
        if (_contextLost) return;
        _contextLost = true;
        OnContextLost();
    }

    internal void NotifyResourcesInvalidated()
    {
        if (_contextLost) return;
        OnResourcesInvalidated();
    }
}

/// <summary>
/// 已导入到特定 <see cref="GpuRenderBackend"/> 与设备代号的外部 GPU 纹理包装。
/// 当所属后端发生设备丢失（<see cref="GpuRenderBackend.InvalidateDeviceResources"/>）或自身被释放时，<see cref="IsValid"/> 立即变为 false。
/// </summary>
internal sealed class GpuImportedTexture : ImportedGpuTexture
{
    readonly GpuRenderBackend _backend;
    readonly int _generation;
    readonly GpuTexture _texture;
    readonly ExternalGpuPixelFormat _format;
    readonly bool _topLeftOrigin;
    readonly bool _isPremultiplied;
    bool _disposed;

    public GpuImportedTexture(
        GpuRenderBackend backend,
        int generation,
        GpuTexture texture,
        ExternalGpuPixelFormat format,
        bool topLeftOrigin,
        bool isPremultiplied)
    {
        _backend = backend;
        _generation = generation;
        _texture = texture;
        _format = format;
        _topLeftOrigin = topLeftOrigin;
        _isPremultiplied = isPremultiplied;
    }

    internal GpuRenderBackend Backend => _backend;
    internal int Generation => _generation;
    internal GpuTexture Texture => _texture;

    public override PixelSize Size => _texture.Size;
    public override ExternalGpuPixelFormat Format => _format;
    public override bool TopLeftOrigin => _topLeftOrigin;
    public override bool IsPremultiplied => _isPremultiplied;
    public override bool IsValid => !_disposed && !_texture.IsDisposed && _backend.IsCurrentGeneration(_generation);

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _texture.Dispose();
    }
}
