using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.Win32;

/// <summary>
/// Windows Credential Manager 安全凭证存储（<c>advapi32.dll</c> <c>CredWriteW</c> / <c>CredReadW</c> / <c>CredDeleteW</c>，design/59，D96）。
/// 零第三方依赖、零反射、NativeAOT 安全。
/// </summary>
internal sealed unsafe class Win32SecureStorage : SecureStorage
{
    const uint CredTypeGeneric = 1;
    const uint CredPersistLocalMachine = 2;

    readonly string _prefix;
    readonly object _gate = new();
    readonly HashSet<string> _knownKeys = new(StringComparer.Ordinal);

    internal Win32SecureStorage(string appId)
    {
        string safe = string.IsNullOrWhiteSpace(appId) ? "AwAUI" : appId.Trim();
        _prefix = $"AwAUI:{safe}:";
    }

    public override bool IsSupported => OperatingSystem.IsWindows();

    public override Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        string target = _prefix + key;
        if (!TryRead(target, out byte[]? head, out int chunkCount))
            return Task.FromResult<string?>(null);
        if (chunkCount <= 1)
            return Task.FromResult<string?>(Encoding.UTF8.GetString(head!));

        // 超过单条凭据上限的值被拆成多段：首段的 Comment 记录总段数
        var buffer = new List<byte>(head!.Length * chunkCount);
        buffer.AddRange(head);
        for (int i = 1; i < chunkCount; i++)
        {
            if (!TryRead(ChunkTarget(target, i), out byte[]? part, out _))
                return Task.FromResult<string?>(null);
            buffer.AddRange(part!);
        }
        return Task.FromResult<string?>(Encoding.UTF8.GetString(buffer.ToArray()));
    }

    public override Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        if (value is null) throw new ArgumentNullException(nameof(value));

        string target = _prefix + key;
        byte[] blob = Encoding.UTF8.GetBytes(value);
        int chunkCount = Win32SecureStorageLogic.ChunkCount(blob.Length);

        // 先删掉旧值多出来的分段，再写新值
        DeleteChunks(target, fromIndex: chunkCount);
        for (int i = chunkCount - 1; i >= 0; i--)
        {
            var (offset, length) = Win32SecureStorageLogic.ChunkRange(blob.Length, i);
            string comment = i == 0 && chunkCount > 1 ? Win32SecureStorageLogic.FormatChunkComment(chunkCount) : string.Empty;
            Write(i == 0 ? target : ChunkTarget(target, i), new ReadOnlySpan<byte>(blob, offset, length), comment);
        }
        lock (_gate) _knownKeys.Add(key);
        return Task.CompletedTask;
    }

    public override Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        string target = _prefix + key;
        bool removed;
        fixed (char* pTarget = target)
            removed = CredApi.CredDeleteW(pTarget, CredTypeGeneric, 0) != 0;
        DeleteChunks(target, fromIndex: 1);
        lock (_gate) _knownKeys.Remove(key);
        return Task.FromResult(removed);
    }

    static string ChunkTarget(string target, int index) => Win32SecureStorageLogic.ChunkTarget(target, index);

    static bool TryRead(string target, out byte[]? data, out int chunkCount)
    {
        data = null;
        chunkCount = 1;
        fixed (char* pTarget = target)
        {
            if (CredApi.CredReadW(pTarget, CredTypeGeneric, 0, out CREDENTIALW* cred) == 0 || cred == null)
                return false;
            try
            {
                data = cred->CredentialBlob == null || cred->CredentialBlobSize == 0
                    ? Array.Empty<byte>()
                    : new ReadOnlySpan<byte>(cred->CredentialBlob, (int)cred->CredentialBlobSize).ToArray();
                if (cred->Comment != null)
                    chunkCount = Win32SecureStorageLogic.ParseChunkComment(new string(cred->Comment));
                return true;
            }
            finally
            {
                CredApi.CredFree(cred);
            }
        }
    }

    static void Write(string target, ReadOnlySpan<byte> blob, string comment)
    {
        fixed (char* pTarget = target)
        fixed (char* pComment = comment)
        fixed (char* pUser = Environment.UserName)
        fixed (byte* pBlob = blob)
        {
            var cred = new CREDENTIALW
            {
                Flags = 0,
                Type = CredTypeGeneric,
                TargetName = pTarget,
                Comment = comment.Length > 0 ? pComment : null,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = blob.Length > 0 ? pBlob : null,
                Persist = CredPersistLocalMachine,
                UserName = pUser,
            };
            if (CredApi.CredWriteW(&cred, 0) == 0)
                throw new InvalidOperationException($"CredWriteW failed with Win32 error {Marshal.GetLastWin32Error()}.");
        }
    }

    static void DeleteChunks(string target, int fromIndex)
    {
        for (int i = Math.Max(1, fromIndex); i < Win32SecureStorageLogic.MaxChunks; i++)
        {
            string chunk = ChunkTarget(target, i);
            fixed (char* pChunk = chunk)
            {
                if (CredApi.CredDeleteW(pChunk, CredTypeGeneric, 0) == 0) break;
            }
        }
    }

    public override Task ClearAsync(CancellationToken cancellationToken = default)
    {
        string filter = _prefix + "*";
        fixed (char* pFilter = filter)
        {
            if (CredApi.CredEnumerateW(pFilter, 0, out uint count, out CREDENTIALW** creds) != 0 && creds != null)
            {
                try
                {
                    for (uint i = 0; i < count; i++)
                    {
                        if (creds[i] != null && creds[i]->TargetName != null)
                            _ = CredApi.CredDeleteW(creds[i]->TargetName, CredTypeGeneric, 0);
                    }
                }
                finally
                {
                    CredApi.CredFree(creds);
                }
            }
        }
        lock (_gate) _knownKeys.Clear();
        return Task.CompletedTask;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FILETIME { public uint Low; public uint High; }

    [StructLayout(LayoutKind.Sequential)]
    struct CREDENTIALW
    {
        public uint Flags;
        public uint Type;
        public char* TargetName;
        public char* Comment;
        public FILETIME LastWritten;
        public uint CredentialBlobSize;
        public byte* CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public char* TargetAlias;
        public char* UserName;
    }

    static class CredApi
    {
        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern int CredWriteW(CREDENTIALW* credential, uint flags);

        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern int CredReadW(char* targetName, uint type, uint flags, out CREDENTIALW* credential);

        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern int CredDeleteW(char* targetName, uint type, uint flags);

        [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern int CredEnumerateW(char* filter, uint flags, out uint count, out CREDENTIALW** credentials);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        public static extern void CredFree(void* buffer);
    }
}
