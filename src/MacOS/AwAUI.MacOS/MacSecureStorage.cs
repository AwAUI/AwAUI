using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.MacOS.Interop;
using AwAUI.Platform;

namespace AwAUI.MacOS;

/// <summary>
/// macOS 系统钥匙串（<c>Security.framework</c> Keychain）安全凭证存储（design/59，D96）。
/// 零第三方依赖、零反射、NativeAOT 安全。
/// </summary>
internal sealed unsafe class MacSecureStorage : SecureStorage
{
    const int ErrSecSuccess = 0;
    const int ErrSecItemNotFound = -25300;
    const int ErrSecDuplicateItem = -25299;

    readonly byte[] _serviceBytes;
    readonly object _gate = new();
    readonly HashSet<string> _knownKeys = new(StringComparer.Ordinal);

    internal MacSecureStorage(string serviceName)
    {
        string safe = string.IsNullOrWhiteSpace(serviceName) ? "AwAUI" : serviceName.Trim();
        _serviceBytes = Encoding.UTF8.GetBytes(safe);
    }

    public override bool IsSupported => OperatingSystem.IsMacOS();

    public override Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        byte[] account = Encoding.UTF8.GetBytes(key);
        fixed (byte* pSvc = _serviceBytes)
        fixed (byte* pAcc = account)
        {
            int status = Security.SecKeychainFindGenericPassword(
                IntPtr.Zero, (uint)_serviceBytes.Length, pSvc, (uint)account.Length, pAcc,
                out uint length, out byte* data, out IntPtr itemRef);
            if (itemRef != IntPtr.Zero) Security.CFRelease(itemRef);
            if (status == ErrSecItemNotFound) return Task.FromResult<string?>(null);
            if (status != ErrSecSuccess) return Task.FromResult<string?>(null);
            try
            {
                if (data == null || length == 0) return Task.FromResult<string?>(string.Empty);
                return Task.FromResult<string?>(Encoding.UTF8.GetString(data, (int)length));
            }
            finally
            {
                if (data != null) _ = Security.SecKeychainItemFreeContent(IntPtr.Zero, data);
            }
        }
    }

    public override Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        if (value is null) throw new ArgumentNullException(nameof(value));

        byte[] account = Encoding.UTF8.GetBytes(key);
        byte[] secret = Encoding.UTF8.GetBytes(value);
        fixed (byte* pSvc = _serviceBytes)
        fixed (byte* pAcc = account)
        fixed (byte* pSecret = secret)
        {
            int status = Security.SecKeychainAddGenericPassword(
                IntPtr.Zero, (uint)_serviceBytes.Length, pSvc, (uint)account.Length, pAcc,
                (uint)secret.Length, secret.Length > 0 ? pSecret : null, out IntPtr addedItem);
            if (addedItem != IntPtr.Zero) Security.CFRelease(addedItem);

            if (status == ErrSecDuplicateItem)
            {
                status = Security.SecKeychainFindGenericPassword(
                    IntPtr.Zero, (uint)_serviceBytes.Length, pSvc, (uint)account.Length, pAcc,
                    out _, out byte* existingData, out IntPtr existingItem);
                if (existingData != null) _ = Security.SecKeychainItemFreeContent(IntPtr.Zero, existingData);
                if (status == ErrSecSuccess && existingItem != IntPtr.Zero)
                {
                    try
                    {
                        status = Security.SecKeychainItemModifyAttributesAndData(
                            existingItem, IntPtr.Zero, (uint)secret.Length, secret.Length > 0 ? pSecret : null);
                    }
                    finally
                    {
                        Security.CFRelease(existingItem);
                    }
                }
            }

            if (status != ErrSecSuccess)
                throw new InvalidOperationException($"macOS Keychain write failed with OSStatus {status}.");
        }
        lock (_gate) _knownKeys.Add(key);
        return Task.CompletedTask;
    }

    public override Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        byte[] account = Encoding.UTF8.GetBytes(key);
        bool removed = false;
        fixed (byte* pSvc = _serviceBytes)
        fixed (byte* pAcc = account)
        {
            int status = Security.SecKeychainFindGenericPassword(
                IntPtr.Zero, (uint)_serviceBytes.Length, pSvc, (uint)account.Length, pAcc,
                out _, out byte* data, out IntPtr itemRef);
            if (data != null) _ = Security.SecKeychainItemFreeContent(IntPtr.Zero, data);
            if (status == ErrSecSuccess && itemRef != IntPtr.Zero)
            {
                try
                {
                    removed = Security.SecKeychainItemDelete(itemRef) == ErrSecSuccess;
                }
                finally
                {
                    Security.CFRelease(itemRef);
                }
            }
        }
        lock (_gate) _knownKeys.Remove(key);
        return Task.FromResult(removed);
    }

    public override Task ClearAsync(CancellationToken cancellationToken = default)
    {
        // SecItemDelete({ kSecClass: kSecClassGenericPassword, kSecAttrService: <service> }) 删除本服务名下的全部条目，
        // 包括之前进程写入的（不能只依赖本进程记住的键）。NSDictionary 与 CFDictionary 免费桥接。
        IntPtr secClass = CG.GetConstant(Security.SecLib, "kSecClass");
        IntPtr genericPassword = CG.GetConstant(Security.SecLib, "kSecClassGenericPassword");
        IntPtr attrService = CG.GetConstant(Security.SecLib, "kSecAttrService");
        if (secClass == IntPtr.Zero || genericPassword == IntPtr.Zero || attrService == IntPtr.Zero)
            throw new InvalidOperationException("Security.framework constants are unavailable.");

        IntPtr service = ObjC.NewString(Encoding.UTF8.GetString(_serviceBytes));
        IntPtr query = ObjC.Send(ObjC.Send(ObjC.Class("NSMutableDictionary"), ObjC.Sel("alloc")), ObjC.Sel("init"));
        try
        {
            ObjC.Send(query, ObjC.Sel("setObject:forKey:"), genericPassword, secClass);
            ObjC.Send(query, ObjC.Sel("setObject:forKey:"), service, attrService);
            // 旧版文件钥匙串上单次调用可能只删一项：循环到 errSecItemNotFound（带上限）
            for (int i = 0; i < 1024; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int status = Security.SecItemDelete(query);
                if (status == ErrSecItemNotFound) break;
                if (status != ErrSecSuccess)
                    throw new InvalidOperationException($"macOS Keychain clear failed with OSStatus {status}.");
            }
        }
        finally
        {
            ObjC.Send(query, ObjC.Sel("release"));
            ObjC.Send(service, ObjC.Sel("release"));
        }
        lock (_gate) _knownKeys.Clear();
        return Task.CompletedTask;
    }

    static class Security
    {
        public const string SecLib = "/System/Library/Frameworks/Security.framework/Security";
        const string CfLib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

        [DllImport(SecLib, ExactSpelling = true)]
        public static extern int SecKeychainFindGenericPassword(
            IntPtr keychainOrArray, uint serviceNameLength, byte* serviceName,
            uint accountNameLength, byte* accountName,
            out uint passwordLength, out byte* passwordData, out IntPtr itemRef);

        [DllImport(SecLib, ExactSpelling = true)]
        public static extern int SecKeychainAddGenericPassword(
            IntPtr keychain, uint serviceNameLength, byte* serviceName,
            uint accountNameLength, byte* accountName,
            uint passwordLength, byte* passwordData, out IntPtr itemRef);

        [DllImport(SecLib, ExactSpelling = true)]
        public static extern int SecKeychainItemModifyAttributesAndData(
            IntPtr itemRef, IntPtr attrList, uint length, byte* data);

        [DllImport(SecLib, ExactSpelling = true)]
        public static extern int SecKeychainItemDelete(IntPtr itemRef);

        [DllImport(SecLib, ExactSpelling = true)]
        public static extern int SecKeychainItemFreeContent(IntPtr attrList, byte* data);

        [DllImport(CfLib, ExactSpelling = true)]
        public static extern void CFRelease(IntPtr cf);

        [DllImport(SecLib, ExactSpelling = true)]
        public static extern int SecItemDelete(IntPtr query);
    }
}
