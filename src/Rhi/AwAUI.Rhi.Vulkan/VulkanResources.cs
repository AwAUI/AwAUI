using System;
using System.Runtime.CompilerServices;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Vulkan.Interop;

namespace AwAUI.Rhi.Vulkan;

/// <summary>Vulkan 2D 纹理（封装 VkImage / VkDeviceMemory / VkImageView / VkFramebuffer 与当前布局追踪）。</summary>
internal sealed unsafe class VulkanTexture : GpuTexture
{
    readonly VulkanDevice _device;
    readonly bool _ownsImage;
    ulong _framebuffer;

    public VulkanTexture(
        VulkanDevice device,
        in GpuTextureDesc desc,
        ulong image,
        ulong memory,
        ulong imageView,
        bool ownsImage,
        uint initialLayout = VkConstants.VK_IMAGE_LAYOUT_UNDEFINED)
        : base(desc.Width, desc.Height, desc.Format, desc.Usage)
    {
        _device = device;
        Image = image;
        Memory = memory;
        ImageView = imageView;
        _ownsImage = ownsImage;
        CurrentLayout = initialLayout;
        VkFormat = VulkanFormats.ToVkFormat(desc.Format);
    }

    public ulong Image { get; }
    public ulong Memory { get; }
    public ulong ImageView { get; }
    public uint VkFormat { get; }
    public bool IsSwapchainImage => !_ownsImage;
    public uint CurrentLayout { get; set; }
    public uint AcquireWaitStage { get; set; } = VkConstants.VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT;

    public ulong GetOrCreateFramebuffer()
    {
        if (IsDisposed) throw new ObjectDisposedException(nameof(VulkanTexture));
        if (_framebuffer != 0) return _framebuffer;

        // Vulkan RenderPass 兼容性规则：单色附件只要格式与采样数相同，LoadOp/StoreOp/Layout 不同的 RenderPass 完全兼容同一个 Framebuffer。
        ulong renderPass = _device.GetOrCreateRenderPass(Format, GpuLoadAction.Clear);
        ulong attachment = ImageView;
        var fbInfo = new VkFramebufferCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO,
            renderPass = renderPass,
            attachmentCount = 1,
            pAttachments = &attachment,
            width = (uint)Size.Width,
            height = (uint)Size.Height,
            layers = 1,
        };
        ulong fb = 0;
        VulkanFormats.Check(_device.DeviceApi.CreateFramebuffer(_device.Handle, &fbInfo, null, &fb), "vkCreateFramebuffer", _device);
        _framebuffer = fb;
        return fb;
    }

    protected override void Release()
    {
        _device.UntrackTexture(this);
        _device.ScheduleDestroyTexture(
            _framebuffer,
            ImageView,
            _ownsImage ? Image : 0,
            _ownsImage ? Memory : 0);
        _framebuffer = 0;
    }
}

/// <summary>持久映射的 Host-Visible 线性上传缓冲区（每帧槽位按需扩容并复用）。</summary>
internal sealed unsafe class VulkanUploadBuffer : GpuBuffer
{
    readonly VulkanDevice _device;
    readonly void* _mapped;
    int _used;

    public VulkanUploadBuffer(VulkanDevice device, ulong buffer, ulong memory, void* mapped, int size)
        : base(size)
    {
        _device = device;
        Buffer = buffer;
        Memory = memory;
        _mapped = mapped;
    }

    public ulong Buffer { get; }
    public ulong Memory { get; }
    public byte* MappedPtr => (byte*)_mapped;
    public long LastUsedEpoch { get; set; }

    public void Reset() => _used = 0;

    public bool TryAllocate(int length, int alignment, out int offset)
    {
        int mask = alignment - 1;
        int aligned = (_used + mask) & ~mask;
        if (aligned < 0 || aligned + length > Length)
        {
            offset = 0;
            return false;
        }
        offset = aligned;
        _used = aligned + length;
        return true;
    }

    protected override void Release()
    {
        if (_mapped != null && Memory != 0 && !_device.IsDisposed)
            _device.DeviceApi.UnmapMemory(_device.Handle, Memory);
        _device.ScheduleDestroyBuffer(Buffer, Memory);
    }
}

/// <summary>一次纹理回读的 Host-Visible 暂存缓冲，在 <see cref="CopyTo"/> 时自动等待所属提交完成，释放时优先归还设备缓冲池。</summary>
internal sealed unsafe class VulkanReadback : GpuReadback
{
    readonly VulkanDevice _device;
    readonly ulong _buffer;
    readonly ulong _memory;
    readonly void* _mapped;
    readonly int _capacity;
    VulkanSubmission? _submission;
    bool _disposed;

    public VulkanReadback(VulkanDevice device, PixelSize size, GpuTextureFormat format, ulong buffer, ulong memory, void* mapped, int capacity)
        : base(size, format)
    {
        _device = device;
        _buffer = buffer;
        _memory = memory;
        _mapped = mapped;
        _capacity = capacity;
    }

    public ulong Buffer => _buffer;

    internal void AttachSubmission(VulkanSubmission submission) => _submission = submission;

    public override void CopyTo(Span<byte> destination, int destinationRowBytes)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(VulkanReadback));
        int srcRowBytes = RowBytes;
        int height = Size.Height;
        if (destinationRowBytes < srcRowBytes)
            throw new ArgumentOutOfRangeException(nameof(destinationRowBytes), "Destination row stride is smaller than readback row width.");
        if (destination.Length < destinationRowBytes * height)
            throw new ArgumentException("Destination span is too small.", nameof(destination));

        _submission?.Wait();

        byte* src = (byte*)_mapped;
        fixed (byte* dst = destination)
        {
            if (destinationRowBytes == srcRowBytes)
            {
                BufferCopy(src, dst, srcRowBytes * height);
            }
            else
            {
                for (int y = 0; y < height; y++)
                    BufferCopy(src + y * srcRowBytes, dst + y * destinationRowBytes, srcRowBytes);
            }
        }
    }

    static void BufferCopy(byte* src, byte* dst, int byteCount)
    {
        if (byteCount <= 0) return;
        Unsafe.CopyBlockUnaligned(dst, src, (uint)byteCount);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // 若提交已完成且设备存活，归还至只读暂存缓冲池以复用（避免频繁 vkAllocateMemory 系统调用）
        if (!_device.IsDisposed && (_submission is null || _submission.IsCompleted)
            && _device.TryRecycleReadbackBuffer(_buffer, _memory, _mapped, _capacity))
        {
            return;
        }
        if (_mapped != null && _memory != 0 && !_device.IsDisposed)
            _device.DeviceApi.UnmapMemory(_device.Handle, _memory);
        _device.ScheduleDestroyBuffer(_buffer, _memory);
    }
}
