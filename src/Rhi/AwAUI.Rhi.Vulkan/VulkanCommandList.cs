using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Vulkan.Interop;

namespace AwAUI.Rhi.Vulkan;

/// <summary>
/// Vulkan 单帧命令录制器：
/// <list type="bullet">
/// <item>自动管理图像布局屏障，对同一图集的非重叠连续 <see cref="UploadTexture"/> 消除冗余 TRANSFER 屏障；</item>
/// <item>支持同纹理自拷贝（经上传环中转缓冲，兼容重叠区域且完全符合 Vulkan 布局规范）；</item>
/// <item>未提交即释放时自动回滚本命令列表期间记录的纹理布局状态；</item>
/// <item>复用单帧内 <see cref="VulkanRenderPass"/> 实例与描述符集缓存，热路径零托管堆分配。</item>
/// </list>
/// </summary>
internal sealed class VulkanCommandList : GpuCommandList
{
    readonly VulkanDevice _device;
    readonly VulkanDevice.FrameSlot _slot;
    readonly int _slotIndex;
    readonly IntPtr _cmd;
    readonly VulkanRenderPass _reusablePass;

    List<VulkanReadback>? _readbacks;
    VulkanSwapchain? _firstPresent;
    List<VulkanSwapchain>? _otherPresents;
    List<ulong>? _externalWaitSemaphores;
    List<ulong>? _externalSignalSemaphores;

    // 同一纹理连续非重叠 UploadTexture 的快速路径（例如字形图集批量上传）
    VulkanTexture? _lastUploadTex;
    PixelRect _lastUploadBounds;

    VulkanRenderPass? _activePass;
    bool _submitted;
    bool _disposed;

    public VulkanCommandList(VulkanDevice device, VulkanDevice.FrameSlot slot, int slotIndex)
    {
        _device = device;
        _slot = slot;
        _slotIndex = slotIndex;
        _cmd = slot.CommandBuffer;
        _reusablePass = new VulkanRenderPass(this);

        var beginInfo = new VkCommandBufferBeginInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
            flags = VkConstants.VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
        };
        unsafe
        {
            VulkanFormats.Check(_device.DeviceApi.BeginCommandBuffer(_cmd, &beginInfo), "vkBeginCommandBuffer", _device);

            if (_slot.QueryPool != 0)
            {
                _device.DeviceApi.CmdResetQueryPool(_cmd, _slot.QueryPool, 0, 2);
                _device.DeviceApi.CmdWriteTimestamp(_cmd, VkConstants.VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT, _slot.QueryPool, 0);
            }
        }
    }

    internal VulkanDevice Device => _device;
    internal VulkanDevice.FrameSlot Slot => _slot;
    internal IntPtr CommandBuffer => _cmd;

    public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256)
    {
        EnsureOpen();
        if (alignment < 16 || (alignment & (alignment - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(alignment), "Alignment must be a power of two >= 16.");
        int effectiveAlignment = Math.Max(alignment, _device.MinStorageBufferOffsetAlignment);
        return _slot.AllocateUpload(data, effectiveAlignment);
    }

    public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes)
    {
        EnsureNoActivePass();
        var tex = CastTexture(texture);
        if (region.Width <= 0 || region.Height <= 0) return;
        ValidateRegionInTexture(tex, region, nameof(region));

        int bpp = GpuTexture.BytesPerPixel(tex.Format);
        int tightRowBytes = region.Width * bpp;
        if (rowBytes < tightRowBytes)
            throw new ArgumentOutOfRangeException(nameof(rowBytes), "rowBytes is smaller than region width.");
        int requiredSourceBytes = checked((region.Height - 1) * rowBytes + tightRowBytes);
        if (data.Length < requiredSourceBytes)
            throw new ArgumentException("Upload data span is smaller than the specified region and rowBytes.", nameof(data));

        int totalBytes = checked(tightRowBytes * region.Height);
        int copyAlign = Math.Max(16, _device.OptimalBufferCopyOffsetAlignment);

        // 将行数据紧密打包并直接写入持久映射上传环（零临时堆分配）
        var range = _slot.AllocateUploadRaw(totalBytes, copyAlign, out var uploadBuf, out int offset);
        var dstSpan = unsafe(new Span<byte>(uploadBuf.MappedPtr + offset, totalBytes));
        if (rowBytes == tightRowBytes)
        {
            data.Slice(0, totalBytes).CopyTo(dstSpan);
        }
        else
        {
            for (int y = 0; y < region.Height; y++)
                data.Slice(y * rowBytes, tightRowBytes).CopyTo(dstSpan.Slice(y * tightRowBytes, tightRowBytes));
        }

        // 连续上传到同一纹理的非重叠区域时，跳过冗余 TRANSFER->TRANSFER 管线屏障
        bool needSameLayoutBarrier = true;
        if (ReferenceEquals(_lastUploadTex, tex) && tex.CurrentLayout == VkConstants.VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL)
        {
            if (!RectsIntersect(_lastUploadBounds, region))
            {
                needSameLayoutBarrier = false;
                _lastUploadBounds = UnionRect(_lastUploadBounds, region);
            }
            else
            {
                _lastUploadBounds = region;
            }
        }
        else
        {
            _lastUploadTex = tex;
            _lastUploadBounds = region;
        }

        TransitionImage(tex, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, preserveContents: true, forceBarrierIfSameLayout: needSameLayoutBarrier);

        var copy = new VkBufferImageCopy
        {
            bufferOffset = (ulong)range.Offset,
            bufferRowLength = 0,
            bufferImageHeight = 0,
            imageSubresource = new VkImageSubresourceLayers
            {
                aspectMask = VkConstants.VK_IMAGE_ASPECT_COLOR_BIT,
                mipLevel = 0,
                baseArrayLayer = 0,
                layerCount = 1,
            },
            imageOffset = new VkOffset3D { x = region.X, y = region.Y, z = 0 },
            imageExtent = new VkExtent3D { width = (uint)region.Width, height = (uint)region.Height, depth = 1 },
        };
        unsafe { _device.DeviceApi.CmdCopyBufferToImage(_cmd, uploadBuf.Buffer, tex.Image, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &copy); }
        _device.MarkTextureDirtyForShaderRead(tex);
    }

    public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY)
    {
        EnsureNoActivePass();
        var src = CastTexture(source);
        var dst = CastTexture(destination);
        if (src.Format != dst.Format)
            throw new ArgumentException("CopyTexture requires source and destination textures to have the same format.");
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0) return;

        ValidateRegionInTexture(src, sourceRect, nameof(sourceRect));
        ValidateRegionInTexture(dst, new PixelRect(destinationX, destinationY, sourceRect.Width, sourceRect.Height), nameof(destinationX));
        InvalidateUploadCoalescing(src, dst);

        if (ReferenceEquals(src, dst))
        {
            if (sourceRect.X == destinationX && sourceRect.Y == destinationY) return;
            CopySameTextureViaStaging(src, sourceRect, destinationX, destinationY);
            return;
        }

        TransitionImage(src, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, preserveContents: true);
        TransitionImage(dst, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, preserveContents: true, forceBarrierIfSameLayout: true);

        var region = new VkImageCopy
        {
            srcSubresource = new VkImageSubresourceLayers { aspectMask = VkConstants.VK_IMAGE_ASPECT_COLOR_BIT, mipLevel = 0, baseArrayLayer = 0, layerCount = 1 },
            srcOffset = new VkOffset3D { x = sourceRect.X, y = sourceRect.Y, z = 0 },
            dstSubresource = new VkImageSubresourceLayers { aspectMask = VkConstants.VK_IMAGE_ASPECT_COLOR_BIT, mipLevel = 0, baseArrayLayer = 0, layerCount = 1 },
            dstOffset = new VkOffset3D { x = destinationX, y = destinationY, z = 0 },
            extent = new VkExtent3D { width = (uint)sourceRect.Width, height = (uint)sourceRect.Height, depth = 1 },
        };
        unsafe
        {
            _device.DeviceApi.CmdCopyImage(
                _cmd,
                src.Image, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL,
                dst.Image, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
                1, &region);
        }

        _device.MarkTextureDirtyForShaderRead(src);
        _device.MarkTextureDirtyForShaderRead(dst);
    }

    void CopySameTextureViaStaging(VulkanTexture tex, PixelRect sourceRect, int destinationX, int destinationY)
    {
        int bpp = GpuTexture.BytesPerPixel(tex.Format);
        int totalBytes = checked(sourceRect.Width * sourceRect.Height * bpp);
        int copyAlign = Math.Max(16, _device.OptimalBufferCopyOffsetAlignment);
        var range = _slot.AllocateUploadRaw(totalBytes, copyAlign, out var stagingBuf, out _);

        TransitionImage(tex, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, preserveContents: true);
        var toBuf = new VkBufferImageCopy
        {
            bufferOffset = (ulong)range.Offset,
            imageSubresource = new VkImageSubresourceLayers { aspectMask = VkConstants.VK_IMAGE_ASPECT_COLOR_BIT, mipLevel = 0, baseArrayLayer = 0, layerCount = 1 },
            imageOffset = new VkOffset3D { x = sourceRect.X, y = sourceRect.Y, z = 0 },
            imageExtent = new VkExtent3D { width = (uint)sourceRect.Width, height = (uint)sourceRect.Height, depth = 1 },
        };
        unsafe { _device.DeviceApi.CmdCopyImageToBuffer(_cmd, tex.Image, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, stagingBuf.Buffer, 1, &toBuf); }

        TransitionImage(tex, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, preserveContents: true, forceBarrierIfSameLayout: true);
        var toImg = new VkBufferImageCopy
        {
            bufferOffset = (ulong)range.Offset,
            imageSubresource = new VkImageSubresourceLayers { aspectMask = VkConstants.VK_IMAGE_ASPECT_COLOR_BIT, mipLevel = 0, baseArrayLayer = 0, layerCount = 1 },
            imageOffset = new VkOffset3D { x = destinationX, y = destinationY, z = 0 },
            imageExtent = new VkExtent3D { width = (uint)sourceRect.Width, height = (uint)sourceRect.Height, depth = 1 },
        };
        unsafe { _device.DeviceApi.CmdCopyBufferToImage(_cmd, stagingBuf.Buffer, tex.Image, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &toImg); }
        _device.MarkTextureDirtyForShaderRead(tex);
    }

    public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc)
    {
        EnsureNoActivePass();
        var target = CastTexture(desc.Target);
        _lastUploadTex = null;

        // 1. 一次零分配批量屏障：把之前上传/渲染/新建的采样纹理全部转到 SHADER_READ_ONLY_OPTIMAL（排除当前渲染目标）
        _device.FlushTexturesForShaderRead(_cmd, target, _slot.InitialLayouts);

        // 2. 把渲染目标转到 COLOR_ATTACHMENT_OPTIMAL（Clear / DontCare 用 UNDEFINED 以允许移动 TBDR 丢弃旧 tile）
        bool preserve = desc.Load == GpuLoadAction.Load;
        TransitionImage(target, VkConstants.VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, preserveContents: preserve, forceBarrierIfSameLayout: preserve);
        _device.MarkTextureInitialized(target);

        ulong renderPass = _device.GetOrCreateRenderPass(target.Format, desc.Load);
        ulong framebuffer = target.GetOrCreateFramebuffer();
        var clearValue = VulkanFormats.ToPremultipliedClearColor(desc.ClearColor);

        var defaultScissor = new PixelRect(0, 0, target.Size.Width, target.Size.Height);
        var scissor = new VkRect2D
        {
            offset = new VkOffset2D { x = 0, y = 0 },
            extent = new VkExtent2D { width = (uint)target.Size.Width, height = (uint)target.Size.Height },
        };
        var viewport = new VkViewport
        {
            x = 0f,
            y = 0f,
            width = target.Size.Width,
            height = target.Size.Height,
            minDepth = 0f,
            maxDepth = 1f,
        };
        unsafe
        {
            var rpBegin = new VkRenderPassBeginInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO,
                renderPass = renderPass,
                framebuffer = framebuffer,
                renderArea = new VkRect2D
                {
                    offset = new VkOffset2D { x = 0, y = 0 },
                    extent = new VkExtent2D { width = (uint)target.Size.Width, height = (uint)target.Size.Height },
                },
                clearValueCount = desc.Load == GpuLoadAction.Clear ? 1u : 0u,
                pClearValues = desc.Load == GpuLoadAction.Clear ? &clearValue : null,
            };
            _device.DeviceApi.CmdBeginRenderPass(_cmd, &rpBegin, VkConstants.VK_SUBPASS_CONTENTS_INLINE);
            _device.DeviceApi.CmdSetViewport(_cmd, 0, 1, &viewport);
            _device.DeviceApi.CmdSetScissor(_cmd, 0, 1, &scissor);
        }

        _reusablePass.Reset(target, defaultScissor);
        _activePass = _reusablePass;
        return _reusablePass;
    }

    internal void EndRenderPass(VulkanRenderPass pass)
    {
        if (!ReferenceEquals(_activePass, pass))
            throw new InvalidOperationException("RenderPass is not active.");
        unsafe { _device.DeviceApi.CmdEndRenderPass(_cmd); }
        _device.MarkTextureDirtyForShaderRead((VulkanTexture)pass.Target);
        _activePass = null;
    }

    public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect)
    {
        EnsureNoActivePass();
        var tex = CastTexture(texture);
        if (rect.Width <= 0 || rect.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(rect), "Readback rect must be non-empty.");
        ValidateRegionInTexture(tex, rect, nameof(rect));
        InvalidateUploadCoalescing(tex, null);

        var readback = _device.CreateReadbackBuffer(new PixelSize(rect.Width, rect.Height), tex.Format);
        TransitionImage(tex, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, preserveContents: true);

        var copy = new VkBufferImageCopy
        {
            bufferOffset = 0,
            bufferRowLength = 0,
            bufferImageHeight = 0,
            imageSubresource = new VkImageSubresourceLayers
            {
                aspectMask = VkConstants.VK_IMAGE_ASPECT_COLOR_BIT,
                mipLevel = 0,
                baseArrayLayer = 0,
                layerCount = 1,
            },
            imageOffset = new VkOffset3D { x = rect.X, y = rect.Y, z = 0 },
            imageExtent = new VkExtent3D { width = (uint)rect.Width, height = (uint)rect.Height, depth = 1 },
        };
        unsafe { _device.DeviceApi.CmdCopyImageToBuffer(_cmd, tex.Image, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, readback.Buffer, 1, &copy); }
        _device.MarkTextureDirtyForShaderRead(tex);
        (_readbacks ??= new List<VulkanReadback>(2)).Add(readback);
        return readback;
    }

    public override void Present(GpuSwapchain swapchain)
    {
        EnsureNoActivePass();
        if (swapchain is not VulkanSwapchain vkSwapchain)
            throw new ArgumentException("Swapchain does not belong to VulkanDevice.", nameof(swapchain));
        if (ReferenceEquals(vkSwapchain, _firstPresent) || _otherPresents?.Contains(vkSwapchain) == true)
            throw new InvalidOperationException("A swapchain can be presented only once per submission.");
        if (vkSwapchain.PreparePresent(this))
        {
            if (_firstPresent is null) _firstPresent = vkSwapchain;
            else (_otherPresents ??= new List<VulkanSwapchain>(1)).Add(vkSwapchain);
        }
    }

    public override bool AcquireExternalSync(GpuTexture texture, in ExternalGpuFrameSync sync)
    {
        EnsureOpen();
        if (sync.Kind is ExternalGpuSyncKind.None or ExternalGpuSyncKind.ImplicitSameQueue)
            return true;
        if (sync.Kind == ExternalGpuSyncKind.ExternalSemaphore)
        {
            if (sync.SyncHandle != 0)
                (_externalWaitSemaphores ??= new List<ulong>(2)).Add((ulong)sync.SyncHandle);
            return true;
        }
        return false;
    }

    public override void ReleaseExternalSync(GpuTexture texture, in ExternalGpuFrameSync sync)
    {
        EnsureOpen();
        if (sync.Kind == ExternalGpuSyncKind.ExternalSemaphore && sync.SyncHandle != 0)
            (_externalSignalSemaphores ??= new List<ulong>(2)).Add((ulong)sync.SyncHandle);
    }

    public override GpuSubmission Submit()
    {
        EnsureNoActivePass();
        int presentCount = _firstPresent is null ? 0 : 1 + (_otherPresents?.Count ?? 0);
        int extWaitCount = _externalWaitSemaphores?.Count ?? 0;
        int extSignalCount = _externalSignalSemaphores?.Count ?? 0;
        int totalWaitCount = presentCount + extWaitCount;
        int totalSignalCount = presentCount + extSignalCount;

        Span<ulong> waitSemaphores = stackalloc ulong[Math.Max(1, totalWaitCount)];
        Span<uint> waitStages = stackalloc uint[Math.Max(1, totalWaitCount)];
        Span<ulong> signalSemaphores = stackalloc ulong[Math.Max(1, totalSignalCount)];

        for (int i = 0; i < presentCount; i++)
        {
            var swapchain = i == 0 ? _firstPresent! : _otherPresents![i - 1];
            waitSemaphores[i] = swapchain.CurrentImageAvailableSemaphore;
            waitStages[i] = swapchain.AcquireWaitStage;
            signalSemaphores[i] = swapchain.CurrentRenderFinishedSemaphore;
        }
        for (int i = 0; i < extWaitCount; i++)
        {
            waitSemaphores[presentCount + i] = _externalWaitSemaphores![i];
            waitStages[presentCount + i] = VkConstants.VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
        }
        for (int i = 0; i < extSignalCount; i++)
        {
            signalSemaphores[presentCount + i] = _externalSignalSemaphores![i];
        }

        ulong fence = _slot.Fence;
        IntPtr cb = _cmd;
        unsafe
        {
            if (_slot.QueryPool != 0)
                _device.DeviceApi.CmdWriteTimestamp(_cmd, VkConstants.VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT, _slot.QueryPool, 1);

            VulkanFormats.Check(_device.DeviceApi.EndCommandBuffer(_cmd), "vkEndCommandBuffer", _device);
            VulkanFormats.Check(_device.DeviceApi.ResetFences(_device.Handle, 1, &fence), "vkResetFences", _device);

            fixed (ulong* pWait = waitSemaphores)
            fixed (uint* pStages = waitStages)
            fixed (ulong* pSignal = signalSemaphores)
            {
                var submitInfo = new VkSubmitInfo
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_SUBMIT_INFO,
                    waitSemaphoreCount = (uint)totalWaitCount,
                    pWaitSemaphores = totalWaitCount > 0 ? pWait : null,
                    pWaitDstStageMask = totalWaitCount > 0 ? pStages : null,
                    commandBufferCount = 1,
                    pCommandBuffers = &cb,
                    signalSemaphoreCount = (uint)totalSignalCount,
                    pSignalSemaphores = totalSignalCount > 0 ? pSignal : null,
                };
                VulkanFormats.Check(_device.DeviceApi.QueueSubmit(_device.Queue, 1, &submitInfo, fence), "vkQueueSubmit", _device);
            }
        }

        var submission = new VulkanSubmission(_device, _slot);
        _slot.MarkSubmitted(submission);
        _device.NoteSlotSubmitted(_slotIndex);
        _submitted = true;
        _slot.InitialLayouts.Clear();
        for (int i = 0; i < presentCount; i++)
            (i == 0 ? _firstPresent! : _otherPresents![i - 1]).OnSubmitted(submission);

        if (_readbacks is not null)
        {
            for (int i = 0; i < _readbacks.Count; i++)
                _readbacks[i].AttachSubmission(submission);
        }

        for (int i = 0; i < presentCount; i++)
            (i == 0 ? _firstPresent! : _otherPresents![i - 1]).SubmitPresent();

        return submission;
    }

    internal void TransitionImage(VulkanTexture tex, uint newLayout, bool preserveContents, bool forceBarrierIfSameLayout = false)
    {
        uint oldLayout = preserveContents ? tex.CurrentLayout : VkConstants.VK_IMAGE_LAYOUT_UNDEFINED;
        if (oldLayout == newLayout && !forceBarrierIfSameLayout) return;

        _slot.InitialLayouts.TryAdd(tex, tex.CurrentLayout);
        // 即使 Clear 丢弃内容，先前的读写仍须完成，不能让布局转换提前执行。
        VulkanFormats.GetStageAndAccess(tex.CurrentLayout, out uint srcStage, out uint srcAccess);
        VulkanFormats.GetStageAndAccess(newLayout, out uint dstStage, out uint dstAccess);
        if (tex.IsSwapchainImage && tex.CurrentLayout is VkConstants.VK_IMAGE_LAYOUT_UNDEFINED or VkConstants.VK_IMAGE_LAYOUT_PRESENT_SRC_KHR)
        {
            // 第一次布局转换的源阶段必须与 acquire 信号量的等待阶段相交。
            // 直接绘制只等颜色输出，离屏复制只等传输，不阻塞更早的无关工作。
            tex.AcquireWaitStage = srcStage = dstStage;
        }

        var barrier = VulkanDevice.MakeBarrier(tex.Image, oldLayout, newLayout, srcAccess, dstAccess);
        unsafe { _device.DeviceApi.CmdPipelineBarrier(_cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier); }
        tex.CurrentLayout = newLayout;
    }

    void InvalidateUploadCoalescing(VulkanTexture a, VulkanTexture? b)
    {
        if (ReferenceEquals(_lastUploadTex, a) || (b is not null && ReferenceEquals(_lastUploadTex, b)))
            _lastUploadTex = null;
    }

    static bool RectsIntersect(PixelRect a, PixelRect b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    static PixelRect UnionRect(PixelRect a, PixelRect b)
    {
        int x0 = Math.Min(a.X, b.X);
        int y0 = Math.Min(a.Y, b.Y);
        int x1 = Math.Max(a.X + a.Width, b.X + b.Width);
        int y1 = Math.Max(a.Y + a.Height, b.Y + b.Height);
        return new PixelRect(x0, y0, x1 - x0, y1 - y0);
    }

    static void ValidateRegionInTexture(VulkanTexture tex, PixelRect rect, string paramName)
    {
        if (rect.X < 0 || rect.Y < 0 || rect.X + rect.Width > tex.Size.Width || rect.Y + rect.Height > tex.Size.Height)
            throw new ArgumentOutOfRangeException(paramName, $"Region ({rect.X},{rect.Y},{rect.Width}x{rect.Height}) is outside texture bounds ({tex.Size.Width}x{tex.Size.Height}).");
    }

    VulkanTexture CastTexture(GpuTexture texture)
    {
        if (texture is null) throw new ArgumentNullException(nameof(texture));
        if (texture is not VulkanTexture vkTex)
            throw new ArgumentException("Texture does not belong to VulkanDevice.", nameof(texture));
        if (vkTex.IsDisposed) throw new ObjectDisposedException(nameof(VulkanTexture));
        return vkTex;
    }

    void EnsureOpen()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(VulkanCommandList));
        if (_submitted) throw new InvalidOperationException("CommandList has already been submitted.");
    }

    void EnsureNoActivePass()
    {
        EnsureOpen();
        if (_activePass is not null)
            throw new InvalidOperationException("Cannot call this method while a RenderPass is open.");
    }

    public override void Dispose()
    {
        if (_disposed) return;
        if (!_submitted)
        {
            if (_activePass is not null)
            {
                unsafe { _device.DeviceApi.CmdEndRenderPass(_cmd); }
                _activePass = null;
            }
            // 未提交即丢弃：回滚本命令列表期间预判修改的纹理布局，保持 CPU 状态与 GPU 真实状态严格一致
            if (!_device.IsDisposed)
            {
                foreach (var kv in _slot.InitialLayouts)
                {
                    if (kv.Key.IsDisposed) continue;
                    kv.Key.CurrentLayout = kv.Value;
                    if (kv.Value != VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL)
                        _device.MarkTextureDirtyForShaderRead(kv.Key);
                }
            }
            _slot.InitialLayouts.Clear();
            _device.NoteSlotAborted(_slotIndex);
        }
        _disposed = true;
    }
}

/// <summary>
/// Vulkan 渲染通道（单帧内复用实例，零托管堆分配）：
/// 延迟绑定管线、去重 Scissor / Push Constants，并通过帧内描述符集缓存避免重复分配与更新。
/// </summary>
internal sealed class VulkanRenderPass : GpuRenderPass
{
    readonly VulkanCommandList _commands;
    readonly VulkanDevice _device;
    readonly IntPtr _cmd;

    VulkanTexture _target = null!;
    PixelRect _lastScissor;

    GpuPipelineKind _pipelineKind;
    GpuBlendState _blendState;
    bool _pipelineSet;
    ulong _boundPipeline;

    GpuBufferRange _instanceRange;
    GpuBufferRange _clipRange;
    VulkanTexture? _tex0;
    VulkanTexture? _tex1;
    VulkanTexture? _tex2;
    VulkanTexture? _tex3;
    ulong _boundDescriptorSet;
    bool _descriptorsDirty;

    UniformBlock32 _uniforms;
    bool _uniformsInitialized;
    bool _uniformsDirty;
    bool _ended = true;

    [StructLayout(LayoutKind.Sequential)]
    struct UniformBlock32
    {
        public ulong W0, W1, W2, W3;
        public bool Equals(in UniformBlock32 o) => W0 == o.W0 && W1 == o.W1 && W2 == o.W2 && W3 == o.W3;
    }

    public VulkanRenderPass(VulkanCommandList commands)
    {
        _commands = commands;
        _device = commands.Device;
        _cmd = commands.CommandBuffer;
    }

    public void Reset(VulkanTexture target, PixelRect defaultScissor)
    {
        _target = target;
        _lastScissor = defaultScissor;
        _pipelineKind = GpuPipelineKind.Quad;
        _blendState = GpuBlendState.PremultipliedOver;
        _pipelineSet = false;
        _boundPipeline = 0;
        _instanceRange = default;
        _clipRange = default;
        _tex0 = _tex1 = _tex2 = _tex3 = null;
        _boundDescriptorSet = 0;
        _descriptorsDirty = true;
        _uniforms = default;
        _uniformsInitialized = false;
        _uniformsDirty = false;
        _ended = false;
    }

    public override GpuTexture Target => _target;

    public override void SetPipeline(GpuPipelineKind kind, GpuBlendState blend)
    {
        EnsureOpen();
        _pipelineKind = kind;
        _blendState = blend;
        _pipelineSet = true;
    }

    public override void SetScissor(PixelRect rect)
    {
        EnsureOpen();
        int x0 = Math.Max(0, Math.Min(rect.X, _target.Size.Width));
        int y0 = Math.Max(0, Math.Min(rect.Y, _target.Size.Height));
        int x1 = Math.Max(x0, Math.Min(rect.X + rect.Width, _target.Size.Width));
        int y1 = Math.Max(y0, Math.Min(rect.Y + rect.Height, _target.Size.Height));
        var clamped = new PixelRect(x0, y0, x1 - x0, y1 - y0);
        if (clamped == _lastScissor) return;
        _lastScissor = clamped;

        var scissor = new VkRect2D
        {
            offset = new VkOffset2D { x = x0, y = y0 },
            extent = new VkExtent2D { width = (uint)clamped.Width, height = (uint)clamped.Height },
        };
        unsafe { _device.DeviceApi.CmdSetScissor(_cmd, 0, 1, &scissor); }
    }

    public override void SetTexture(int slot, GpuTexture texture, GpuSamplerFilter filter = GpuSamplerFilter.Nearest)
    {
        EnsureOpen();
        if (texture is not VulkanTexture vkTex)
            throw new ArgumentException("Texture does not belong to VulkanDevice.", nameof(texture));
        switch (slot)
        {
            case 0: if (!ReferenceEquals(_tex0, vkTex)) { _tex0 = vkTex; _descriptorsDirty = true; } break;
            case 1: if (!ReferenceEquals(_tex1, vkTex)) { _tex1 = vkTex; _descriptorsDirty = true; } break;
            case 2: if (!ReferenceEquals(_tex2, vkTex)) { _tex2 = vkTex; _descriptorsDirty = true; } break;
            case 3: if (!ReferenceEquals(_tex3, vkTex)) { _tex3 = vkTex; _descriptorsDirty = true; } break;
            default: throw new ArgumentOutOfRangeException(nameof(slot));
        }
    }

    public override void SetBuffer(int slot, in GpuBufferRange range)
    {
        EnsureOpen();
        if (slot == GpuQuadUniforms.InstanceSlot)
        {
            if (!RangeEquals(_instanceRange, range))
            {
                _instanceRange = range;
                _descriptorsDirty = true;
            }
        }
        else if (slot == GpuQuadUniforms.ClipShapeSlot)
        {
            if (!RangeEquals(_clipRange, range))
            {
                _clipRange = range;
                _descriptorsDirty = true;
            }
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(slot), $"Unsupported buffer slot {slot}.");
        }
    }

    public override void SetUniforms(int slot, ReadOnlySpan<byte> data)
    {
        EnsureOpen();
        if (slot != GpuQuadUniforms.Slot)
            throw new ArgumentOutOfRangeException(nameof(slot), $"Unsupported uniform slot {slot}.");
        if (data.Length > VulkanDevice.PushConstantSize)
            throw new ArgumentOutOfRangeException(nameof(data), $"Uniform payload exceeds {VulkanDevice.PushConstantSize} bytes.");

        UniformBlock32 next = default;
        if (data.Length > 0)
            data.CopyTo(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref next, 1)));

        if (!_uniformsInitialized || !_uniforms.Equals(in next))
        {
            _uniforms = next;
            _uniformsInitialized = true;
            _uniformsDirty = true;
        }
    }

    public override void DrawInstanced(int vertexCount, int instanceCount, int firstInstance)
    {
        EnsureOpen();
        if (!_pipelineSet) throw new InvalidOperationException("SetPipeline must be called before DrawInstanced.");
        if (vertexCount <= 0 || instanceCount <= 0) return;

        ulong pipeline = _device.GetOrCreatePipeline(_pipelineKind, _blendState, _target.Format);
        if (pipeline != _boundPipeline)
        {
            unsafe { _device.DeviceApi.CmdBindPipeline(_cmd, VkConstants.VK_PIPELINE_BIND_POINT_GRAPHICS, pipeline); }
            _boundPipeline = pipeline;
        }

        if (_uniformsDirty)
        {
            var copy = _uniforms;
            unsafe
            {
                _device.DeviceApi.CmdPushConstants(
                    _cmd,
                    _device.PipelineLayout,
                    VkConstants.VK_SHADER_STAGE_VERTEX_BIT | VkConstants.VK_SHADER_STAGE_FRAGMENT_BIT,
                    0,
                    VulkanDevice.PushConstantSize,
                    &copy);
            }
            _uniformsDirty = false;
        }

        if (_descriptorsDirty)
        {
            BindDescriptorSet();
            _descriptorsDirty = false;
        }

        unsafe { _device.DeviceApi.CmdDraw(_cmd, (uint)vertexCount, (uint)instanceCount, 0, (uint)firstInstance); }
    }

    void BindDescriptorSet()
    {
        var b0 = MakeBufferInfo(_instanceRange);
        var b1 = MakeBufferInfo(_clipRange);
        ulong v0 = (_tex0 ?? _device.DummyTexture).ImageView;
        ulong v1 = (_tex1 ?? _device.DummyTexture).ImageView;
        ulong v2 = (_tex2 ?? _device.DummyTexture).ImageView;
        ulong v3 = (_tex3 ?? _device.DummyTexture).ImageView;

        var key = new VulkanDevice.DescriptorSetKey(
            b0.buffer, b0.offset, b0.range,
            b1.buffer, b1.offset, b1.range,
            v0, v1, v2, v3);

        if (!_commands.Slot.TryGetCachedDescriptorSet(in key, out ulong set))
        {
            set = _commands.Slot.AllocateDescriptorSet();

            Span<VkDescriptorBufferInfo> bufInfos = [b0, b1];
            // 采样器已作为 Immutable Sampler 固化在 DescriptorSetLayout 中，sampler 字段按规范留 0
            Span<VkDescriptorImageInfo> imgInfos =
            [
                new VkDescriptorImageInfo { imageView = v0, imageLayout = VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL },
                new VkDescriptorImageInfo { imageView = v1, imageLayout = VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL },
                new VkDescriptorImageInfo { imageView = v2, imageLayout = VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL },
                new VkDescriptorImageInfo { imageView = v3, imageLayout = VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL },
            ];
            Span<VkWriteDescriptorSet> writes = stackalloc VkWriteDescriptorSet[6];
            unsafe
            {
                fixed (VkDescriptorBufferInfo* pBuf = bufInfos)
                fixed (VkDescriptorImageInfo* pImg = imgInfos)
                fixed (VkWriteDescriptorSet* pWrites = writes)
                {
                    writes[0] = new VkWriteDescriptorSet
                    {
                        sType = VkConstants.VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
                        dstSet = set,
                        dstBinding = 0,
                        descriptorCount = 1,
                        descriptorType = VkConstants.VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
                        pBufferInfo = pBuf,
                    };
                    writes[1] = new VkWriteDescriptorSet
                    {
                        sType = VkConstants.VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
                        dstSet = set,
                        dstBinding = 1,
                        descriptorCount = 1,
                        descriptorType = VkConstants.VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
                        pBufferInfo = pBuf + 1,
                    };
                    for (int i = 0; i < 4; i++)
                    {
                        writes[2 + i] = new VkWriteDescriptorSet
                        {
                            sType = VkConstants.VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
                            dstSet = set,
                            dstBinding = (uint)(2 + i),
                            descriptorCount = 1,
                            descriptorType = VkConstants.VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
                            pImageInfo = pImg + i,
                        };
                    }

                    _device.DeviceApi.UpdateDescriptorSets(_device.Handle, 6, pWrites, 0, null);
                }
            }
            _commands.Slot.CacheDescriptorSet(in key, set);
        }

        if (set != _boundDescriptorSet)
        {
            unsafe { _device.DeviceApi.CmdBindDescriptorSets(_cmd, VkConstants.VK_PIPELINE_BIND_POINT_GRAPHICS, _device.PipelineLayout, 0, 1, &set, 0, null); }
            _boundDescriptorSet = set;
        }
    }

    VkDescriptorBufferInfo MakeBufferInfo(in GpuBufferRange range)
    {
        if (range.Buffer is VulkanUploadBuffer buf && range.Length > 0)
        {
            return new VkDescriptorBufferInfo
            {
                buffer = buf.Buffer,
                offset = (ulong)range.Offset,
                range = (ulong)range.Length,
            };
        }
        return new VkDescriptorBufferInfo
        {
            buffer = _device.DummyBuffer.Buffer,
            offset = 0,
            range = VkConstants.VK_WHOLE_SIZE,
        };
    }

    static bool RangeEquals(in GpuBufferRange a, in GpuBufferRange b) =>
        ReferenceEquals(a.Buffer, b.Buffer) && a.Offset == b.Offset && a.Length == b.Length;

    public override void End()
    {
        if (_ended) return;
        _ended = true;
        _commands.EndRenderPass(this);
    }

    void EnsureOpen()
    {
        if (_ended) throw new InvalidOperationException("RenderPass has already ended.");
    }
}

/// <summary>一次 Vulkan 队列提交句柄：通过 Fence 查询/等待，并在支持时间戳的设备上读取 GPU 执行耗时。</summary>
internal sealed class VulkanSubmission : GpuSubmission
{
    readonly VulkanDevice _device;
    readonly VulkanDevice.FrameSlot _slot;
    readonly ulong _fence;
    readonly ulong _queryPool;
    bool _completed;
    TimeSpan? _gpuTime;

    public VulkanSubmission(VulkanDevice device, VulkanDevice.FrameSlot slot)
    {
        _device = device;
        _slot = slot;
        _fence = slot.Fence;
        _queryPool = slot.QueryPool;
    }

    public override bool IsCompleted
    {
        get
        {
            if (_completed) return true;
            if (_device.IsDisposed || _device.IsLost) return true;
            int status = unsafe(_device.DeviceApi.GetFenceStatus(_device.Handle, _fence));
            if (status == VkConstants.VK_SUCCESS)
            {
                CaptureGpuTimeAfterFence();
                if (ReferenceEquals(_slot.ActiveSubmission, this))
                    _slot.MarkCompleted();
                return true;
            }
            if (status == VkConstants.VK_ERROR_DEVICE_LOST)
                _device.MarkLost();
            return false;
        }
    }

    public override TimeSpan? GpuTime
    {
        get
        {
            if (!_completed) _ = IsCompleted;
            return _gpuTime;
        }
    }

    public override void Wait()
    {
        if (_completed) return;
        if (_device.IsDisposed) { _completed = true; return; }
        ulong f = _fence;
        VulkanFormats.Check(unsafe(_device.DeviceApi.WaitForFences(_device.Handle, 1, &f, VkConstants.VK_TRUE, ulong.MaxValue)), "vkWaitForFences", _device);
        CaptureGpuTimeAfterFence();
        if (ReferenceEquals(_slot.ActiveSubmission, this))
            _slot.MarkCompleted();
    }

    internal void CaptureGpuTimeAfterFence()
    {
        if (_completed) return;
        // 帧槽回收后 fence 会分配给下一次提交，旧提交的完成状态必须在复用前固定。
        _completed = true;
        if (_queryPool == 0 || _device.TimestampPeriod <= 0f || _device.IsDisposed || _device.IsLost) return;
        Span<ulong> timestamps = stackalloc ulong[2];
        int res;
        fixed (ulong* pTimestamps = timestamps)
        {
            res = unsafe(_device.DeviceApi.GetQueryPoolResults(
                _device.Handle,
                _queryPool,
                0,
                2,
                (UIntPtr)(2 * sizeof(ulong)),
                pTimestamps,
                (ulong)sizeof(ulong),
                VkConstants.VK_QUERY_RESULT_64_BIT));
        }
        if (res == VkConstants.VK_SUCCESS && timestamps[1] >= timestamps[0])
        {
            double ns = (timestamps[1] - timestamps[0]) * (double)_device.TimestampPeriod;
            _gpuTime = TimeSpan.FromTicks((long)Math.Round(ns / 100.0));
        }
    }
}
