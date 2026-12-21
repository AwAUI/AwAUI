using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Media;

/// <summary>
/// 支持渐进式流式读取与按需随机访问的自定义媒体数据源抽象（Issue #143）：
/// 允许业务方对接边下载边缓存、边解密边播放或自定义分片缓存层，避免必须等待完整数据落盘后才能开始播放。
/// </summary>
public interface IMediaDataSource : IDisposable
{
    /// <summary>媒体内容的 MIME 类型（例如 <c>video/mp4</c>、<c>audio/mpeg</c>）。</summary>
    string MimeType { get; }

    /// <summary>已知时返回媒体总字节数；长度未知（如实时或未知长度流）时返回 <c>null</c>。</summary>
    long? Length { get; }

    /// <summary>是否支持按任意偏移量随机读取（决定是否启用 HTTP Range / Seek）。</summary>
    bool CanSeek { get; }

    /// <summary>
    /// 从绝对字节偏移 <paramref name="offset"/> 处异步读取最多 <paramref name="count"/> 字节至
    /// <paramref name="buffer"/>[<paramref name="bufferOffset"/>..]。
    /// <para>
    /// 语义约定：
    /// <list type="bullet">
    /// <item>当目标偏移数据尚未就绪时，实现应异步等待直至至少有 1 字节可用或 <paramref name="cancellationToken"/> 被取消；</item>
    /// <item>返回 <c>0</c> 明确表示已到达真实流末尾（EOF）或请求长度为 0；</item>
    /// <item>支持取消（客户端断开、切换媒体或释放播放器时会立即触发取消），并保证并发读取与重复 <see cref="IDisposable.Dispose"/> 安全。</item>
    /// </list>
    /// </para>
    /// </summary>
    Task<int> ReadAsync(long offset, byte[] buffer, int bufferOffset, int count, CancellationToken cancellationToken);
}

/// <summary><see cref="IMediaDataSource"/> 的便捷扩展方法。</summary>
public static class MediaDataSourceExtensions
{
#if !NETSTANDARD2_0
    /// <summary>从指定偏移异步读取至 <see cref="Memory{T}"/>，优先零拷贝直通底层数组。</summary>
    public static ValueTask<int> ReadAsync(
        this IMediaDataSource source,
        long offset,
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset), "Offset cannot be negative.");
        if (buffer.IsEmpty) return new ValueTask<int>(0);

        if (MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)buffer, out var segment) && segment.Array is not null)
        {
            return new ValueTask<int>(source.ReadAsync(offset, segment.Array, segment.Offset, segment.Count, cancellationToken));
        }

        return ReadWithPooledBufferAsync(source, offset, buffer, cancellationToken);
    }

    static async ValueTask<int> ReadWithPooledBufferAsync(
        IMediaDataSource source,
        long offset,
        Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(buffer.Length);
        try
        {
            int read = await source.ReadAsync(offset, rented, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
            if (read > 0)
            {
                rented.AsSpan(0, read).CopyTo(buffer.Span);
            }
            return read;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }
#endif
}
