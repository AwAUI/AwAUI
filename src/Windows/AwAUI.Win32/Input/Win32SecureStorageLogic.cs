using System;

namespace AwAUI.Win32;

/// <summary>凭据分段的纯逻辑（单条通用凭据的 CredentialBlob 上限为 5 × 512 字节）。</summary>
internal static class Win32SecureStorageLogic
{
    /// <summary>CRED_MAX_CREDENTIAL_BLOB_SIZE。</summary>
    public const int MaxBlobBytes = 5 * 512;

    /// <summary>单个值最多拆成的段数（约 160 KB），防止异常数据导致无界循环。</summary>
    public const int MaxChunks = 64;

    const string ChunkCommentPrefix = "awaui-chunks:";

    public static int ChunkCount(int byteLength)
    {
        int count = byteLength == 0 ? 1 : (byteLength + MaxBlobBytes - 1) / MaxBlobBytes;
        if (count > MaxChunks)
            throw new ArgumentException($"Secure storage values are limited to {MaxChunks * MaxBlobBytes} bytes on Windows.");
        return count;
    }

    public static (int Offset, int Length) ChunkRange(int byteLength, int index)
    {
        int offset = index * MaxBlobBytes;
        return (offset, Math.Min(MaxBlobBytes, byteLength - offset));
    }

    public static string ChunkTarget(string target, int index) => index == 0 ? target : target + "|awaui-chunk|" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static string FormatChunkComment(int count) => ChunkCommentPrefix + count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static int ParseChunkComment(string? comment)
    {
        if (comment is null || !comment.StartsWith(ChunkCommentPrefix, StringComparison.Ordinal)) return 1;
        return int.TryParse(comment.AsSpan(ChunkCommentPrefix.Length), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= MaxChunks ? n : 1;
    }
}
