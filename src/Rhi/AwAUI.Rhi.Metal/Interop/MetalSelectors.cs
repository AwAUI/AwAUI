using System;

namespace AwAUI.Rhi.Metal.Interop;

/// <summary>
/// 预解析的高频 Metal Objective-C 选择器表：避免每帧每个绘制调用 / 绑定操作重复走 <see cref="ObjC.Sel"/> 字典查找。
/// </summary>
internal static class MetalSelectors
{
    public static readonly IntPtr CommandBuffer = ObjC.Sel("commandBuffer");
    public static readonly IntPtr BlitCommandEncoder = ObjC.Sel("blitCommandEncoder");
    public static readonly IntPtr BlitCommandEncoderWithDescriptor = ObjC.Sel("blitCommandEncoderWithDescriptor:");
    public static readonly IntPtr BlitPassDescriptor = ObjC.Sel("blitPassDescriptor");
    public static readonly IntPtr RenderPassDescriptor = ObjC.Sel("renderPassDescriptor");
    public static readonly IntPtr ColorAttachments = ObjC.Sel("colorAttachments");
    public static readonly IntPtr ObjectAtIndexedSubscript = ObjC.Sel("objectAtIndexedSubscript:");
    public static readonly IntPtr SetTexture = ObjC.Sel("setTexture:");
    public static readonly IntPtr SetLoadAction = ObjC.Sel("setLoadAction:");
    public static readonly IntPtr SetStoreAction = ObjC.Sel("setStoreAction:");
    public static readonly IntPtr SetClearColor = ObjC.Sel("setClearColor:");
    public static readonly IntPtr RenderCommandEncoderWithDescriptor = ObjC.Sel("renderCommandEncoderWithDescriptor:");
    public static readonly IntPtr EndEncoding = ObjC.Sel("endEncoding");
    public static readonly IntPtr PresentDrawable = ObjC.Sel("presentDrawable:");
    public static readonly IntPtr Commit = ObjC.Sel("commit");
    public static readonly IntPtr WaitUntilScheduled = ObjC.Sel("waitUntilScheduled");
    public static readonly IntPtr WaitUntilCompleted = ObjC.Sel("waitUntilCompleted");
    public static readonly IntPtr Present = ObjC.Sel("present");
    public static readonly IntPtr Status = ObjC.Sel("status");
    public static readonly IntPtr Error = ObjC.Sel("error");
    public static readonly IntPtr Code = ObjC.Sel("code");
    public static readonly IntPtr Domain = ObjC.Sel("domain");
    public static readonly IntPtr GpuStartTime = ObjC.Sel("GPUStartTime");
    public static readonly IntPtr GpuEndTime = ObjC.Sel("GPUEndTime");
    public static readonly IntPtr Contents = ObjC.Sel("contents");
    public static readonly IntPtr EncodeWaitForEvent = ObjC.Sel("encodeWaitForEvent:value:");
    public static readonly IntPtr EncodeSignalEvent = ObjC.Sel("encodeSignalEvent:value:");

    public static readonly IntPtr CopyFromBufferToTexture = ObjC.Sel("copyFromBuffer:sourceOffset:sourceBytesPerRow:sourceBytesPerImage:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:");
    public static readonly IntPtr CopyFromTextureToTexture = ObjC.Sel("copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:");
    public static readonly IntPtr CopyFromTextureToBuffer = ObjC.Sel("copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toBuffer:destinationOffset:destinationBytesPerRow:destinationBytesPerImage:");
    public static readonly IntPtr ReplaceRegion = ObjC.Sel("replaceRegion:mipmapLevel:withBytes:bytesPerRow:");

    public static readonly IntPtr SetRenderPipelineState = ObjC.Sel("setRenderPipelineState:");
    public static readonly IntPtr SetScissorRect = ObjC.Sel("setScissorRect:");
    public static readonly IntPtr SetFragmentTextureAtIndex = ObjC.Sel("setFragmentTexture:atIndex:");
    public static readonly IntPtr SetFragmentSamplerStateAtIndex = ObjC.Sel("setFragmentSamplerState:atIndex:");
    public static readonly IntPtr SetVertexBufferOffsetAtIndex = ObjC.Sel("setVertexBuffer:offset:atIndex:");
    public static readonly IntPtr SetFragmentBufferOffsetAtIndex = ObjC.Sel("setFragmentBuffer:offset:atIndex:");
    public static readonly IntPtr SetVertexBytesLengthAtIndex = ObjC.Sel("setVertexBytes:length:atIndex:");
    public static readonly IntPtr SetFragmentBytesLengthAtIndex = ObjC.Sel("setFragmentBytes:length:atIndex:");
    public static readonly IntPtr DrawPrimitives = ObjC.Sel("drawPrimitives:vertexStart:vertexCount:instanceCount:baseInstance:");

    public static readonly IntPtr NextDrawable = ObjC.Sel("nextDrawable");
    public static readonly IntPtr Texture = ObjC.Sel("texture");
    public static readonly IntPtr Width = ObjC.Sel("width");
    public static readonly IntPtr Height = ObjC.Sel("height");
    public static readonly IntPtr PresentsWithTransaction = ObjC.Sel("presentsWithTransaction");
    public static readonly IntPtr SetDrawableSize = ObjC.Sel("setDrawableSize:");
    public static readonly IntPtr SetFramebufferOnly = ObjC.Sel("setFramebufferOnly:");
}
