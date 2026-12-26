using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.Mobile;

/// <summary>Android / iOS 共用的凭据键映射、参数校验与异步调度。</summary>
internal abstract class MobileSecureStorage : SecureStorage
{
    protected const string StoreName = "AwAUI.SecureStorage.v1";

    // Activity 重建或多场景下，多个后端实例仍访问同一份凭据。
    static readonly SemaphoreSlim s_gate = new(1, 1);
    static readonly UTF8Encoding s_utf8 = new(false, true);

    // 不把调用方的键直接用作文件路径或 Keychain 的可见元数据。
    static string ItemId(string key) => Convert.ToHexString(SHA256.HashData(s_utf8.GetBytes(key)));

    public sealed override Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        return RunAsync(() =>
        {
            byte[]? value = Read(ItemId(key));
            if (value is null) return null;
            try { return s_utf8.GetString(value); }
            finally { CryptographicOperations.ZeroMemory(value); }
        }, cancellationToken);
    }

    public sealed override Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        return RunAsync(() =>
        {
            string id = ItemId(key);
            byte[] bytes = s_utf8.GetBytes(value);
            try { Write(id, bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            return true;
        }, cancellationToken);
    }

    public sealed override Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        return RunAsync(() => Remove(ItemId(key)), cancellationToken);
    }

    public sealed override Task ClearAsync(CancellationToken cancellationToken = default) =>
        RunAsync(() => { Clear(); return true; }, cancellationToken);

    // 系统存储调用可能阻塞。允许在排队时取消，已开始的原生写入必须返回真实结果。
    static async Task<T> RunAsync<T>(Func<T> operation, CancellationToken cancellationToken)
    {
        await s_gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(operation, cancellationToken).ConfigureAwait(false); }
        finally { s_gate.Release(); }
    }

    protected abstract byte[]? Read(string id);
    protected abstract void Write(string id, byte[] value);
    protected abstract bool Remove(string id);
    protected abstract void Clear();
}
