using System;
using System.Security.Cryptography;
using System.Text;

namespace AwAUI.Mobile;

/// <summary>
/// 移动端偏好存储与安全存储的命名、键隔离与 AAD 构造逻辑（Android / iOS 共用，纯逻辑、可直接在 net10.0 单元测试）。
/// </summary>
public static class MobileStorageNaming
{
    /// <summary>Android <c>SharedPreferences</c> 首选项文件名（位于应用私有沙盒目录）。</summary>
    public const string AndroidPreferencesName = "awaui.preferences";

    /// <summary>Android 安全存储专用的 <c>SharedPreferences</c> 文件名，与普通首选项隔离。</summary>
    public const string AndroidSecureStoragePreferencesName = "awaui.secure_storage";

    /// <summary>iOS <c>NSUserDefaults</c> 键前缀，确保 <c>Clear()</c> 只清理本框架写入的键而不触碰系统默认键。</summary>
    public const string IosPreferencesKeyPrefix = "awaui.pref:";

    const string DefaultAndroidKeyAlias = "awaui.secure_storage.v1";
    const string DefaultIosKeychainService = "AwAUI.secure_storage";

    /// <summary>解析 Android KeyStore 主密钥别名（绑定到当前应用包名）。</summary>
    public static string ResolveAndroidKeyAlias(string? packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            return DefaultAndroidKeyAlias;
        return packageName.Trim() + "." + DefaultAndroidKeyAlias;
    }

    /// <summary>解析 iOS Keychain 的 <c>kSecAttrService</c>（绑定到当前应用 Bundle Identifier）。</summary>
    public static string ResolveIosKeychainService(string? bundleIdentifier)
    {
        if (string.IsNullOrWhiteSpace(bundleIdentifier))
            return DefaultIosKeychainService;
        return bundleIdentifier.Trim() + ".awaui.secure_storage";
    }

    /// <summary>为 iOS <c>NSUserDefaults</c> 生成带命名空间前缀的存储键。</summary>
    public static string BuildIosPreferenceKey(string key, string keyPrefix = IosPreferencesKeyPrefix)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("Key must not be null or empty.", nameof(key));
        if (string.IsNullOrEmpty(keyPrefix))
            throw new ArgumentException("Key prefix must not be null or empty.", nameof(keyPrefix));
        return keyPrefix + key;
    }

    /// <summary>判断某个 <c>NSUserDefaults</c> 原始键是否属于当前 <c>IosPreferencesStore</c> 管理范围。</summary>
    public static bool IsManagedIosPreferenceKey(string? storageKey, string keyPrefix = IosPreferencesKeyPrefix)
    {
        if (string.IsNullOrEmpty(storageKey) || string.IsNullOrEmpty(keyPrefix))
            return false;
        return storageKey!.Length > keyPrefix.Length
            && storageKey.StartsWith(keyPrefix, StringComparison.Ordinal);
    }

    /// <summary>
    /// 把任意逻辑键映射为 XML 安全的固定长度 ASCII 存储键，避免控制字符或特殊字符破坏 Android SharedPreferences XML。
    /// </summary>
    public static string ComputeAndroidSecureStorageKey(string key)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("Key must not be null or empty.", nameof(key));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return "k_" + Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// 为 Android AES-GCM 构造附加认证数据（AAD），把密文绑定到密钥别名与逻辑键，防止密文在不同键之间被替换。
    /// </summary>
    public static byte[] ComputeAndroidSecureStorageAad(string keyAlias, string key)
    {
        if (string.IsNullOrWhiteSpace(keyAlias))
            throw new ArgumentException("Key alias must not be null or whitespace.", nameof(keyAlias));
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("Key must not be null or empty.", nameof(key));
        return Encoding.UTF8.GetBytes("v1:" + keyAlias.Trim() + "\0" + key);
    }
}

/// <summary>
/// Android 安全存储的 AES-GCM 密文封包与明文标记编解码（纯逻辑）：
/// <list type="bullet">
/// <item>明文前加 1 字节版本标记，确保空字符串 <c>""</c> 也有非空明文输入，避免部分 Keymaster HAL 对 0 字节 GCM 加密异常，同时明确区分空串与缺失键。</item>
/// <item>密文封包格式：<c>[version:1][ivLength:1][iv:ivLength][ciphertext+tag]</c>，以 Base64 落盘；任何截断、篡改或格式损坏都抛异常而非静默返回 null。</item>
/// </list>
/// </summary>
public static class MobileSecureEnvelope
{
    public const byte EnvelopeVersion = 1;
    public const byte PlaintextMarker = 1;
    public const int MinIvLength = 12;
    public const int MaxIvLength = 32;
    public const int GcmTagLengthBits = 128;
    public const int GcmTagLengthBytes = GcmTagLengthBits / 8;

    static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>把明文字符串编码为带 1 字节格式标记的 UTF-8 字节数组（空字符串返回 <c>[0x01]</c>）。</summary>
    public static byte[] EncodePlaintext(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        int byteCount = s_strictUtf8.GetByteCount(value);
        byte[] buffer = new byte[1 + byteCount];
        buffer[0] = PlaintextMarker;
        if (byteCount > 0)
            s_strictUtf8.GetBytes(value, 0, value.Length, buffer, 1);
        return buffer;
    }

    /// <summary>校验 1 字节格式标记并严格解码 UTF-8 明文；格式损坏或非法 UTF-8 抛出 <see cref="InvalidOperationException"/>。</summary>
    public static string DecodePlaintext(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 1 || payload[0] != PlaintextMarker)
            throw new InvalidOperationException("Android secure storage payload is corrupted (invalid marker).");
        if (payload.Length == 1)
            return string.Empty;
        try
        {
            return s_strictUtf8.GetString(payload.Slice(1));
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidOperationException("Android secure storage payload contains invalid UTF-8.", ex);
        }
    }

    /// <summary>把 IV 与 AES-GCM 密文（含 16 字节认证标签）打包为 Base64 字符串。</summary>
    public static string PackEncryptedPayload(ReadOnlySpan<byte> iv, ReadOnlySpan<byte> ciphertextWithTag)
    {
        if (iv.Length is < MinIvLength or > MaxIvLength)
            throw new InvalidOperationException($"Android secure storage generated an unexpected IV length: {iv.Length}.");
        if (ciphertextWithTag.Length < GcmTagLengthBytes + 1)
            throw new InvalidOperationException($"Android secure storage ciphertext is too short: {ciphertextWithTag.Length} bytes.");

        byte[] packet = new byte[2 + iv.Length + ciphertextWithTag.Length];
        packet[0] = EnvelopeVersion;
        packet[1] = (byte)iv.Length;
        iv.CopyTo(packet.AsSpan(2));
        ciphertextWithTag.CopyTo(packet.AsSpan(2 + iv.Length));
        return Convert.ToBase64String(packet);
    }

    /// <summary>解包 Base64 密文封包；损坏或版本不匹配时抛出 <see cref="InvalidOperationException"/>。</summary>
    public static void UnpackEncryptedPayload(string? encoded, out byte[] iv, out byte[] ciphertextWithTag)
    {
        if (string.IsNullOrWhiteSpace(encoded))
            throw new InvalidOperationException("Android secure storage entry is empty or corrupted.");

        byte[] packet;
        try
        {
            packet = Convert.FromBase64String(encoded);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("Android secure storage entry is not valid Base64.", ex);
        }

        if (packet.Length < 2 + MinIvLength + GcmTagLengthBytes + 1)
            throw new InvalidOperationException("Android secure storage entry is truncated.");

        if (packet[0] != EnvelopeVersion)
            throw new InvalidOperationException($"Unsupported Android secure storage envelope version: {packet[0]}.");

        int ivLength = packet[1];
        if (ivLength is < MinIvLength or > MaxIvLength)
            throw new InvalidOperationException($"Invalid Android secure storage IV length: {ivLength}.");

        int cipherOffset = 2 + ivLength;
        int cipherLength = packet.Length - cipherOffset;
        if (cipherLength < GcmTagLengthBytes + 1)
            throw new InvalidOperationException("Android secure storage ciphertext payload is truncated.");

        iv = packet.AsSpan(2, ivLength).ToArray();
        ciphertextWithTag = packet.AsSpan(cipherOffset, cipherLength).ToArray();
    }
}

/// <summary>iOS Keychain 读取结果的语义分类。</summary>
public enum IosKeychainReadDisposition
{
    Found,
    NotFound,
    Error,
}

/// <summary>
/// iOS Keychain <c>OSStatus</c> / <c>SecStatusCode</c> 语义映射与严格 UTF-8 解码（纯逻辑）：
/// 明确区分缺失键（<c>errSecItemNotFound</c> → null）、空字符串（0 字节 <c>NSData</c> → <c>""</c>）与系统/访问错误（抛出异常）。
/// </summary>
public static class IosKeychainStatus
{
    public const int Success = 0;
    public const int DuplicateItem = -25299;
    public const int ItemNotFound = -25300;
    public const int AuthFailed = -25293;
    public const int InteractionNotAllowed = -25308;
    public const int MissingEntitlement = -34018;

    static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static IosKeychainReadDisposition ClassifyReadStatus(int statusCode) => statusCode switch
    {
        Success => IosKeychainReadDisposition.Found,
        ItemNotFound => IosKeychainReadDisposition.NotFound,
        _ => IosKeychainReadDisposition.Error,
    };

    public static void EnsureWriteSucceeded(int statusCode)
    {
        if (statusCode != Success)
            throw CreateError("write", statusCode);
    }

    public static bool ClassifyRemoveStatus(int statusCode) => statusCode switch
    {
        Success => true,
        ItemNotFound => false,
        _ => throw CreateError("remove", statusCode),
    };

    public static void EnsureClearSucceeded(int statusCode)
    {
        if (statusCode is not (Success or ItemNotFound))
            throw CreateError("clear", statusCode);
    }

    public static string DecodeUtf8Secret(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
            return string.Empty;
        try
        {
            return s_strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidOperationException("iOS Keychain entry contains invalid UTF-8.", ex);
        }
    }

    public static InvalidOperationException CreateError(string operation, int statusCode) =>
        new($"iOS Keychain {operation} failed with OSStatus {statusCode}.");
}
