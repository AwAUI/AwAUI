using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Mobile;
using AwAUI.Platform;
using Foundation;
using Security;

namespace AwAUI.iOS;

/// <summary>
/// iOS 原生安全凭证存储（基于 <c>Security.framework</c> Keychain <c>kSecClassGenericPassword</c>）。
/// <para>
/// 以应用专属 <c>kSecAttrService</c> 隔离命名空间：<see cref="ClearAsync"/> 仅删除本服务写入的条目；
/// 明确区分缺失键（<c>errSecItemNotFound</c> → null）、空字符串（0 字节 <c>NSData</c> → <c>""</c>）
/// 与 Keychain 访问或解码失败（抛出 <see cref="InvalidOperationException"/>）。
/// </para>
/// </summary>
public sealed class IosSecureStorage : SecureStorage
{
    static readonly object s_sharedGate = new();
    static readonly object s_keychainGate = new();
    static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    static IosSecureStorage? s_shared;

    readonly string _serviceName;

    public IosSecureStorage(string? serviceName = null)
    {
        _serviceName = string.IsNullOrWhiteSpace(serviceName)
            ? MobileStorageNaming.ResolveIosKeychainService(NSBundle.MainBundle.BundleIdentifier)
            : serviceName.Trim();
    }

    internal static IosSecureStorage Shared
    {
        get
        {
            lock (s_sharedGate)
                return s_shared ??= new IosSecureStorage();
        }
    }

    public override Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("Key must not be null or empty.", nameof(key));
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<string?>(cancellationToken);

        lock (s_keychainGate)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<string?>(cancellationToken);
            using var query = new SecRecord(SecKind.GenericPassword)
            {
                Service = _serviceName,
                Account = key,
            };

            using NSData? data = SecKeyChain.QueryAsData(query, wantPersistentReference: false, out SecStatusCode status);
            switch (IosKeychainStatus.ClassifyReadStatus((int)status))
            {
                case IosKeychainReadDisposition.NotFound:
                    return Task.FromResult<string?>(null);
                case IosKeychainReadDisposition.Found:
                    if (data is null || data.Length == 0)
                        return Task.FromResult<string?>(string.Empty);
                    return Task.FromResult<string?>(IosKeychainStatus.DecodeUtf8Secret(data.ToArray()));
                default:
                    throw IosKeychainStatus.CreateError("read", (int)status);
            }
        }
    }

    public override Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("Key must not be null or empty.", nameof(key));
        if (value is null)
            throw new ArgumentNullException(nameof(value));
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);

        byte[] bytes = s_strictUtf8.GetBytes(value);
        lock (s_keychainGate)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);
            using var valueData = NSData.FromArray(bytes);
            using var record = new SecRecord(SecKind.GenericPassword)
            {
                Service = _serviceName,
                Account = key,
                ValueData = valueData,
                Accessible = SecAccessible.AfterFirstUnlockThisDeviceOnly,
            };

            SecStatusCode status = SecKeyChain.Add(record);
            if (status == SecStatusCode.DuplicateItem)
            {
                using var query = new SecRecord(SecKind.GenericPassword)
                {
                    Service = _serviceName,
                    Account = key,
                };
                using var update = new SecRecord
                {
                    ValueData = valueData,
                    Accessible = SecAccessible.AfterFirstUnlockThisDeviceOnly,
                };
                status = SecKeyChain.Update(query, update);
                if (status == SecStatusCode.ItemNotFound)
                    status = SecKeyChain.Add(record);
            }

            IosKeychainStatus.EnsureWriteSucceeded((int)status);
        }

        return Task.CompletedTask;
    }

    public override Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("Key must not be null or empty.", nameof(key));
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<bool>(cancellationToken);

        lock (s_keychainGate)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<bool>(cancellationToken);
            using var query = new SecRecord(SecKind.GenericPassword)
            {
                Service = _serviceName,
                Account = key,
            };
            SecStatusCode status = SecKeyChain.Remove(query);
            return Task.FromResult(IosKeychainStatus.ClassifyRemoveStatus((int)status));
        }
    }

    public override Task ClearAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);
        lock (s_keychainGate)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);
            using var query = new SecRecord(SecKind.GenericPassword)
            {
                Service = _serviceName,
            };
            SecStatusCode status = SecKeyChain.Remove(query);
            IosKeychainStatus.EnsureClearSucceeded((int)status);
        }
        return Task.CompletedTask;
    }
}
