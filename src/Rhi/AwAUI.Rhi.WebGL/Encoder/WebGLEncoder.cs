using System;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.WebGL;

/// <summary>
/// 把一帧的命令编码成「命令缓冲 + 数据块」（design/02 接缝③ 的 WebGL 形态）。WebGL 的每次调用都要跨 JS 边界，
/// 所以这里只做纯数据编码；提交时一次 JSImport 把两块内存交给 <c>awaui-webgl.js</c> 的解释器执行。
/// <para>
/// 这个类是纯 C#（不引用 JSImport），tests/AwAUI.Browser.Tests 以源码链接的方式在普通 .NET 上测试它。
/// </para>
/// </summary>
internal sealed class WebGLEncoder
{
    readonly WebGLCommandWriter _commands = new(1024);
    readonly WebGLCommandWriter _data = new(4096);

    /// <summary>命令缓冲的底层数组（只用前 <see cref="CommandLength"/> 字节）。</summary>
    public byte[] CommandBuffer => _commands.Buffer;

    public int CommandLength => _commands.Length;

    public byte[] DataBuffer => _data.Buffer;

    public int DataLength => _data.Length;

    public ReadOnlySpan<byte> Commands => _commands.Span;

    public ReadOnlySpan<byte> Data => _data.Span;

    /// <summary>清空本帧已写入的命令与数据长度，保留底层数组供下一帧零分配复用。</summary>
    public void Reset()
    {
        _commands.Clear();
        _data.Clear();
    }

    /// <summary>把一段数据追加到数据块（对齐到 <paramref name="alignment"/>），返回偏移。</summary>
    public int AppendData(ReadOnlySpan<byte> data, int alignment = 4) => _data.Append(data, alignment);

    void Op(byte opcode) => _commands.WriteByte(opcode);

    public void CreateTexture(int textureId, int width, int height, GpuTextureFormat format, GpuTextureUsage usage)
    {
        Op(WebGLOpcode.CreateTexture);
        _commands.WriteInt32(textureId);
        _commands.WriteInt32(width);
        _commands.WriteInt32(height);
        _commands.WriteByte(WebGLPixelConverter.EncodeFormat(format));
        _commands.WriteByte((byte)usage);
        _commands.WriteByte((usage & GpuTextureUsage.RenderTarget) != 0 ? (byte)1 : (byte)0);
    }

    public void DestroyTexture(int textureId)
    {
        Op(WebGLOpcode.DestroyTexture);
        _commands.WriteInt32(textureId);
    }

    /// <summary>上传纹理区域：数据按紧密行距复制进数据块，BGRA 在此交换为 RGBA。</summary>
    public void UploadTexture(int textureId, PixelRect region, ReadOnlySpan<byte> data, int rowBytes, GpuTextureFormat format)
    {
        _data.Align(4);
        int offset = _data.Length;
        int length = WebGLPixelConverter.PackRows(format, data, rowBytes, region.Width, region.Height, _data);
        Op(WebGLOpcode.UploadTexture);
        _commands.WriteInt32(textureId);
        _commands.WriteInt32(region.X);
        _commands.WriteInt32(region.Y);
        _commands.WriteInt32(region.Width);
        _commands.WriteInt32(region.Height);
        _commands.WriteInt32(offset);
        _commands.WriteInt32(length);
    }

    public void CopyTexture(int sourceId, PixelRect sourceRect, int destinationId, int destinationX, int destinationY)
    {
        Op(WebGLOpcode.CopyTexture);
        _commands.WriteInt32(sourceId);
        _commands.WriteInt32(sourceRect.X);
        _commands.WriteInt32(sourceRect.Y);
        _commands.WriteInt32(sourceRect.Width);
        _commands.WriteInt32(sourceRect.Height);
        _commands.WriteInt32(destinationId);
        _commands.WriteInt32(destinationX);
        _commands.WriteInt32(destinationY);
    }

    public void BeginPass(int targetId, int width, int height, GpuLoadAction load, Color clear)
    {
        float a = Clamp01(clear.A);
        Op(WebGLOpcode.BeginPass);
        _commands.WriteInt32(targetId);
        _commands.WriteInt32(width);
        _commands.WriteInt32(height);
        _commands.WriteByte(load switch
        {
            GpuLoadAction.Clear => (byte)1,
            GpuLoadAction.DontCare => (byte)2,
            _ => (byte)0,
        });
        _commands.WriteFloat(Clamp01(clear.R) * a);
        _commands.WriteFloat(Clamp01(clear.G) * a);
        _commands.WriteFloat(Clamp01(clear.B) * a);
        _commands.WriteFloat(a);
    }

    static float Clamp01(float value) => value < 0 ? 0 : value > 1 ? 1 : value;

    public void EndPass() => Op(WebGLOpcode.EndPass);

    public void SetPipeline(GpuPipelineKind kind, GpuBlendState blend)
    {
        Op(WebGLOpcode.SetPipeline);
        _commands.WriteByte((byte)kind);
        _commands.WriteByte((byte)blend);
    }

    public void SetScissor(PixelRect rect)
    {
        Op(WebGLOpcode.SetScissor);
        _commands.WriteInt32(rect.X);
        _commands.WriteInt32(rect.Y);
        _commands.WriteInt32(rect.Width);
        _commands.WriteInt32(rect.Height);
    }

    public void SetTexture(int slot, int textureId, GpuSamplerFilter filter)
    {
        Op(WebGLOpcode.SetTexture);
        _commands.WriteByte((byte)slot);
        _commands.WriteInt32(textureId);
        _commands.WriteByte((byte)filter);
    }

    public void SetBuffer(int slot, int bufferId, int rangeOffset, int rangeLength, int dataOffset, int dataLength)
    {
        Op(WebGLOpcode.SetBuffer);
        _commands.WriteByte((byte)slot);
        _commands.WriteInt32(bufferId);
        _commands.WriteInt32(rangeOffset);
        _commands.WriteInt32(rangeLength);
        _commands.WriteInt32(dataOffset);
        _commands.WriteInt32(dataLength);
    }

    public void SetUniforms(int slot, int dataOffset, int dataLength)
    {
        Op(WebGLOpcode.SetUniforms);
        _commands.WriteByte((byte)slot);
        _commands.WriteInt32(dataOffset);
        _commands.WriteInt32(dataLength);
    }

    public void Draw(int vertexCount, int instanceCount, int firstInstance)
    {
        Op(WebGLOpcode.Draw);
        _commands.WriteInt32(vertexCount);
        _commands.WriteInt32(instanceCount);
        _commands.WriteInt32(firstInstance);
    }

    public void ReadPixels(int textureId, PixelRect rect, IntPtr destinationAddress)
    {
        Op(WebGLOpcode.ReadPixels);
        _commands.WriteInt32(textureId);
        _commands.WriteInt32(rect.X);
        _commands.WriteInt32(rect.Y);
        _commands.WriteInt32(rect.Width);
        _commands.WriteInt32(rect.Height);
        _commands.WriteInt32(checked((int)destinationAddress.ToInt64()));
    }

    public void Present() => Op(WebGLOpcode.Present);

    /// <summary>编码同源外部 Canvas 纹理导入命令（由 JS 侧经 <c>texImage2D(..., sourceCanvas)</c> 导入）。</summary>
    public void ImportExternalTexture(int textureId, int sourceCanvasHandle, int width, int height,
        GpuTextureFormat format, bool flipY, bool premultiplyAlpha)
    {
        Op(WebGLOpcode.ImportExternalTexture);
        _commands.WriteInt32(textureId);
        _commands.WriteInt32(sourceCanvasHandle);
        _commands.WriteInt32(width);
        _commands.WriteInt32(height);
        _commands.WriteByte(WebGLPixelConverter.EncodeFormat(format));
        _commands.WriteByte(flipY ? (byte)1 : (byte)0);
        _commands.WriteByte(premultiplyAlpha ? (byte)1 : (byte)0);
    }
}
