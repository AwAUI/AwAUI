using System.Security.Cryptography;
using System.Text;
using AwAUI.Mobile;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.Mobile.UnitTests;

public class MobileStorageTests
{
    [Fact]
    public void Mobile_storage_naming_scopes_android_and_ios_identifiers()
    {
        Assert.Equal("com.example.app.awaui.secure_storage.v1", MobileStorageNaming.ResolveAndroidKeyAlias("com.example.app"));
        Assert.Equal("com.example.app.awaui.secure_storage.v1", MobileStorageNaming.ResolveAndroidKeyAlias("  com.example.app  "));
        Assert.Equal("awaui.secure_storage.v1", MobileStorageNaming.ResolveAndroidKeyAlias(null));
        Assert.Equal("awaui.secure_storage.v1", MobileStorageNaming.ResolveAndroidKeyAlias("   "));

        Assert.Equal("com.example.app.awaui.secure_storage", MobileStorageNaming.ResolveIosKeychainService("com.example.app"));
        Assert.Equal("com.example.app.awaui.secure_storage", MobileStorageNaming.ResolveIosKeychainService("  com.example.app  "));
        Assert.Equal("AwAUI.secure_storage", MobileStorageNaming.ResolveIosKeychainService(null));
        Assert.Equal("AwAUI.secure_storage", MobileStorageNaming.ResolveIosKeychainService(""));

        Assert.NotEqual(MobileStorageNaming.AndroidPreferencesName, MobileStorageNaming.AndroidSecureStoragePreferencesName);
    }

    [Fact]
    public void Ios_preferences_key_scoping_isolates_managed_keys_from_system_defaults()
    {
        string managed = MobileStorageNaming.BuildIosPreferenceKey("theme");
        Assert.Equal("awaui.pref:theme", managed);
        Assert.True(MobileStorageNaming.IsManagedIosPreferenceKey(managed));
        Assert.True(MobileStorageNaming.IsManagedIosPreferenceKey("awaui.pref:nested:key"));

        // 系统默认键、宿主自有键与裸前缀都不会被 Clear() 误删
        Assert.False(MobileStorageNaming.IsManagedIosPreferenceKey("AppleLanguages"));
        Assert.False(MobileStorageNaming.IsManagedIosPreferenceKey("NSInterfaceStyle"));
        Assert.False(MobileStorageNaming.IsManagedIosPreferenceKey("WebKitDefaultTextEncodingName"));
        Assert.False(MobileStorageNaming.IsManagedIosPreferenceKey("awaui.pref:"));
        Assert.False(MobileStorageNaming.IsManagedIosPreferenceKey("awaui.pref"));
        Assert.False(MobileStorageNaming.IsManagedIosPreferenceKey("AWAUI.PREF:theme"));
        Assert.False(MobileStorageNaming.IsManagedIosPreferenceKey(""));
        Assert.False(MobileStorageNaming.IsManagedIosPreferenceKey(null));

        Assert.Throws<ArgumentException>(() => MobileStorageNaming.BuildIosPreferenceKey(""));
        Assert.Throws<ArgumentException>(() => MobileStorageNaming.BuildIosPreferenceKey("theme", ""));
    }

    [Fact]
    public void Android_secure_storage_keys_are_deterministic_and_xml_safe()
    {
        string k1 = MobileStorageNaming.ComputeAndroidSecureStorageKey("auth/token\0\u0001\uD83D\uDD11");
        string k2 = MobileStorageNaming.ComputeAndroidSecureStorageKey("auth/token\0\u0001\uD83D\uDD11");
        string k3 = MobileStorageNaming.ComputeAndroidSecureStorageKey("auth/token2");

        Assert.Equal(k1, k2);
        Assert.NotEqual(k1, k3);
        Assert.StartsWith("k_", k1, StringComparison.Ordinal);
        Assert.Equal(66, k1.Length);
        Assert.All(k1, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c == '_'));

        Assert.Throws<ArgumentException>(() => MobileStorageNaming.ComputeAndroidSecureStorageKey(""));
    }

    [Fact]
    public void Android_secure_storage_aad_binds_alias_and_logical_key()
    {
        byte[] a = MobileStorageNaming.ComputeAndroidSecureStorageAad("alias1", "token");
        byte[] b = MobileStorageNaming.ComputeAndroidSecureStorageAad("alias1", "refresh");
        byte[] c = MobileStorageNaming.ComputeAndroidSecureStorageAad("alias2", "token");

        Assert.False(a.AsSpan().SequenceEqual(b));
        Assert.False(a.AsSpan().SequenceEqual(c));
        Assert.Throws<ArgumentException>(() => MobileStorageNaming.ComputeAndroidSecureStorageAad(" ", "token"));
        Assert.Throws<ArgumentException>(() => MobileStorageNaming.ComputeAndroidSecureStorageAad("alias", ""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("simple-secret")]
    [InlineData("中文密码🔐with\nnewlines\tand\0nul")]
    public void Mobile_secure_envelope_round_trips_with_aes_gcm_including_empty_string(string secret)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] aad = MobileStorageNaming.ComputeAndroidSecureStorageAad("com.example.awaui.secure_storage.v1", "api_token");

        byte[] plaintext = MobileSecureEnvelope.EncodePlaintext(secret);
        Assert.True(plaintext.Length >= 1); // 空字符串也有 1 字节标记，避免 Keymaster 空明文兼容问题

        byte[] iv = RandomNumberGenerator.GetBytes(12);
        byte[] cipher = new byte[plaintext.Length];
        byte[] tag = new byte[MobileSecureEnvelope.GcmTagLengthBytes];
        using (var aes = new AesGcm(key, MobileSecureEnvelope.GcmTagLengthBytes))
            aes.Encrypt(iv, plaintext, cipher, tag, aad);

        byte[] combined = new byte[cipher.Length + tag.Length];
        cipher.CopyTo(combined, 0);
        tag.CopyTo(combined, cipher.Length);

        string packed = MobileSecureEnvelope.PackEncryptedPayload(iv, combined);
        MobileSecureEnvelope.UnpackEncryptedPayload(packed, out byte[] unpackedIv, out byte[] unpackedCombined);

        Assert.Equal(iv, unpackedIv);
        Assert.Equal(combined, unpackedCombined);

        int plainLen = unpackedCombined.Length - MobileSecureEnvelope.GcmTagLengthBytes;
        byte[] decrypted = new byte[plainLen];
        using (var aes = new AesGcm(key, MobileSecureEnvelope.GcmTagLengthBytes))
        {
            aes.Decrypt(
                unpackedIv,
                unpackedCombined.AsSpan(0, plainLen),
                unpackedCombined.AsSpan(plainLen, MobileSecureEnvelope.GcmTagLengthBytes),
                decrypted,
                aad);
        }

        Assert.Equal(secret, MobileSecureEnvelope.DecodePlaintext(decrypted));
    }

    [Fact]
    public void Mobile_secure_envelope_rejects_corrupted_truncated_and_swapped_payloads()
    {
        Assert.Throws<ArgumentNullException>(() => MobileSecureEnvelope.EncodePlaintext(null!));

        // 损坏/截断/非法版本/非法 Base64 都必须抛异常，不能静默回退为 null
        Assert.Throws<InvalidOperationException>(() => MobileSecureEnvelope.UnpackEncryptedPayload(null, out _, out _));
        Assert.Throws<InvalidOperationException>(() => MobileSecureEnvelope.UnpackEncryptedPayload("", out _, out _));
        Assert.Throws<InvalidOperationException>(() => MobileSecureEnvelope.UnpackEncryptedPayload("not-base64!!!", out _, out _));
        Assert.Throws<InvalidOperationException>(() => MobileSecureEnvelope.UnpackEncryptedPayload(Convert.ToBase64String(new byte[10]), out _, out _));

        // 错误封包版本
        byte[] badVersion = new byte[2 + 12 + 17];
        badVersion[0] = 99;
        badVersion[1] = 12;
        Assert.Throws<InvalidOperationException>(() => MobileSecureEnvelope.UnpackEncryptedPayload(Convert.ToBase64String(badVersion), out _, out _));

        // 非法 IV 长度
        byte[] badIvLen = new byte[2 + 12 + 17];
        badIvLen[0] = MobileSecureEnvelope.EnvelopeVersion;
        badIvLen[1] = 4;
        Assert.Throws<InvalidOperationException>(() => MobileSecureEnvelope.UnpackEncryptedPayload(Convert.ToBase64String(badIvLen), out _, out _));

        // 明文标记损坏或非法 UTF-8
        Assert.Throws<InvalidOperationException>(() => MobileSecureEnvelope.DecodePlaintext(ReadOnlySpan<byte>.Empty));
        Assert.Throws<InvalidOperationException>(() => MobileSecureEnvelope.DecodePlaintext(new byte[] { 0xFF, 0x41 }));
        Assert.Throws<InvalidOperationException>(() => MobileSecureEnvelope.DecodePlaintext(new byte[] { MobileSecureEnvelope.PlaintextMarker, 0xFF, 0xFE }));

        // AAD 绑定：把键 A 的密文换到键 B 上解密会触发认证失败
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] iv = RandomNumberGenerator.GetBytes(12);
        byte[] plaintext = MobileSecureEnvelope.EncodePlaintext("secret");
        byte[] cipher = new byte[plaintext.Length];
        byte[] tag = new byte[MobileSecureEnvelope.GcmTagLengthBytes];
        byte[] aadA = MobileStorageNaming.ComputeAndroidSecureStorageAad("alias", "keyA");
        byte[] aadB = MobileStorageNaming.ComputeAndroidSecureStorageAad("alias", "keyB");

        using (var aes = new AesGcm(key, MobileSecureEnvelope.GcmTagLengthBytes))
            aes.Encrypt(iv, plaintext, cipher, tag, aadA);

        using (var aes = new AesGcm(key, MobileSecureEnvelope.GcmTagLengthBytes))
        {
            Assert.ThrowsAny<CryptographicException>(() =>
            {
                byte[] outBuf = new byte[cipher.Length];
                aes.Decrypt(iv, cipher, tag, outBuf, aadB);
            });
        }
    }

    [Fact]
    public void Ios_keychain_status_distinguishes_not_found_empty_string_and_errors()
    {
        Assert.Equal(IosKeychainReadDisposition.Found, IosKeychainStatus.ClassifyReadStatus(IosKeychainStatus.Success));
        Assert.Equal(IosKeychainReadDisposition.NotFound, IosKeychainStatus.ClassifyReadStatus(IosKeychainStatus.ItemNotFound));
        Assert.Equal(IosKeychainReadDisposition.Error, IosKeychainStatus.ClassifyReadStatus(IosKeychainStatus.InteractionNotAllowed));
        Assert.Equal(IosKeychainReadDisposition.Error, IosKeychainStatus.ClassifyReadStatus(IosKeychainStatus.AuthFailed));
        Assert.Equal(IosKeychainReadDisposition.Error, IosKeychainStatus.ClassifyReadStatus(IosKeychainStatus.MissingEntitlement));

        // 0 字节 NSData 解码为空字符串，区别于 ItemNotFound 返回的 null
        Assert.Equal(string.Empty, IosKeychainStatus.DecodeUtf8Secret(ReadOnlySpan<byte>.Empty));
        Assert.Equal("hello 🔑", IosKeychainStatus.DecodeUtf8Secret(Encoding.UTF8.GetBytes("hello 🔑")));
        Assert.Throws<InvalidOperationException>(() => IosKeychainStatus.DecodeUtf8Secret(new byte[] { 0xC0, 0xAF }));

        IosKeychainStatus.EnsureWriteSucceeded(IosKeychainStatus.Success);
        var writeErr = Assert.Throws<InvalidOperationException>(() => IosKeychainStatus.EnsureWriteSucceeded(IosKeychainStatus.InteractionNotAllowed));
        Assert.Contains("-25308", writeErr.Message, StringComparison.Ordinal);

        Assert.True(IosKeychainStatus.ClassifyRemoveStatus(IosKeychainStatus.Success));
        Assert.False(IosKeychainStatus.ClassifyRemoveStatus(IosKeychainStatus.ItemNotFound));
        Assert.Throws<InvalidOperationException>(() => IosKeychainStatus.ClassifyRemoveStatus(IosKeychainStatus.MissingEntitlement));

        IosKeychainStatus.EnsureClearSucceeded(IosKeychainStatus.Success);
        IosKeychainStatus.EnsureClearSucceeded(IosKeychainStatus.ItemNotFound);
        Assert.Throws<InvalidOperationException>(() => IosKeychainStatus.EnsureClearSucceeded(IosKeychainStatus.AuthFailed));
    }

    [Fact]
    public async Task Platform_services_resolve_registered_preferences_and_secure_storage_as_supported()
    {
        var prefs = new MemoryPreferencesStore();
        var secure = new MemorySecureStorage();
        var backend = new StubMobilePlatform(prefs, secure);
        var services = new PlatformServices(backend);

        Assert.True(services.Preferences.IsSupported);
        Assert.Same(prefs, services.Preferences);
        Assert.True(services.SecureStorage.IsSupported);
        Assert.Same(secure, services.SecureStorage);

        var changedKeys = new List<string?>();
        services.Preferences.Changed += changedKeys.Add;
        services.Preferences.SetInt("count", 42);
        services.Preferences.SetDouble("ratio", 1.5);
        services.Preferences.SetBool("enabled", true);
        services.Preferences.Flush();

        Assert.Equal(42, services.Preferences.GetInt("count"));
        Assert.Equal(1.5, services.Preferences.GetDouble("ratio"));
        Assert.True(services.Preferences.GetBool("enabled"));
        Assert.True(services.Preferences.Remove("count"));
        Assert.False(services.Preferences.ContainsKey("count"));
        services.Preferences.Clear();
        Assert.Equal(new string?[] { "count", "ratio", "enabled", "count", null }, changedKeys);

        await services.SecureStorage.SetAsync("empty", string.Empty);
        Assert.Equal(string.Empty, await services.SecureStorage.GetAsync("empty"));
        Assert.Null(await services.SecureStorage.GetAsync("missing"));
        Assert.True(await services.SecureStorage.RemoveAsync("empty"));
        Assert.Null(await services.SecureStorage.GetAsync("empty"));
    }

    [Theory]
    [InlineData("src/Mobile/AwAUI.Android/AndroidPlatform.cs", "AndroidPreferencesStore", "AndroidSecureStorage")]
    [InlineData("src/Mobile/AwAUI.iOS/IosPlatform.cs", "IosPreferencesStore", "IosSecureStorage")]
    public void Android_and_ios_platforms_register_preferences_and_secure_storage(
        string relPath,
        string expectedPreferencesType,
        string expectedSecureStorageType)
    {
        string fullPath = Path.Combine(FindRepoRoot(), relPath);
        string source = File.ReadAllText(fullPath);

        Assert.Contains(expectedPreferencesType, source, StringComparison.Ordinal);
        Assert.Contains(expectedSecureStorageType, source, StringComparison.Ordinal);
        Assert.Contains("if (typeof(T) == typeof(PreferencesStore))", source, StringComparison.Ordinal);
        Assert.Contains("if (typeof(T) == typeof(SecureStorage))", source, StringComparison.Ordinal);
    }

    static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AwAUI.slnx")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Repository root (AwAUI.slnx) not found above " + AppContext.BaseDirectory);
    }

    sealed class StubMobilePlatform(PreferencesStore preferences, SecureStorage secureStorage) : PlatformBackend
    {
        public override string Name => "StubMobile";
        public override IDispatcher Dispatcher { get; } = new InlineDispatcher();
        public override WindowImpl CreateWindow(WindowOptions options) => throw new NotSupportedException();
        public override void Run() { }
        public override void Exit() { }

        public override T? GetService<T>() where T : class
        {
            if (typeof(T) == typeof(PreferencesStore)) return preferences as T;
            if (typeof(T) == typeof(SecureStorage)) return secureStorage as T;
            return null;
        }
    }

    sealed class InlineDispatcher : IDispatcher
    {
        public bool CheckAccess() => true;
        public void Post(Action action) => action();
    }
}
