using System;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.Security.Keystore;
using AwAUI.Mobile;
using AwAUI.Platform;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace AwAUI.Android;

/// <summary>
/// Android 原生安全凭证存储（Android KeyStore AES-256/GCM/NoPadding + 专用 <see cref="ISharedPreferences"/>）。
/// <para>
/// 每个值在加密前附加版本标记字节，并以逻辑键与密钥别名作为 GCM AAD，明确区分缺失键（null）、空字符串（<c>""</c>）
/// 以及密文损坏 / KeyStore 访问失败（抛出 <see cref="InvalidOperationException"/>）。
/// <see cref="ClearAsync"/> 仅清空本服务专用的 <c>SharedPreferences</c> 文件，不影响普通首选项。
/// </para>
/// </summary>
public sealed class AndroidSecureStorage : SecureStorage
{
    const string AndroidKeyStoreProvider = "AndroidKeyStore";
    const string CipherTransformation = "AES/GCM/NoPadding";

    static readonly object s_sharedGate = new();
    static readonly object s_keyStoreGate = new();
    static AndroidSecureStorage? s_shared;

    readonly object _gate = new();
    readonly ISharedPreferences _preferences;
    readonly string _keyAlias;

    public AndroidSecureStorage(
        Context context,
        string preferencesName = MobileStorageNaming.AndroidSecureStoragePreferencesName,
        string? keyAlias = null)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        if (string.IsNullOrWhiteSpace(preferencesName))
            throw new ArgumentException("Preferences name must not be null or whitespace.", nameof(preferencesName));

        Context appContext = context.ApplicationContext ?? context;
        _preferences = appContext.GetSharedPreferences(preferencesName.Trim(), FileCreationMode.Private)
            ?? throw new InvalidOperationException($"Android SharedPreferences '{preferencesName}' is unavailable.");
        _keyAlias = string.IsNullOrWhiteSpace(keyAlias)
            ? MobileStorageNaming.ResolveAndroidKeyAlias(appContext.PackageName)
            : keyAlias.Trim();
    }

    internal static AndroidSecureStorage GetShared(Context context)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        lock (s_sharedGate)
            return s_shared ??= new AndroidSecureStorage(context);
    }

    public override Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("Key must not be null or empty.", nameof(key));
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<string?>(cancellationToken);

        string storageKey = MobileStorageNaming.ComputeAndroidSecureStorageKey(key);
        lock (_gate)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<string?>(cancellationToken);
            if (!_preferences.Contains(storageKey))
                return Task.FromResult<string?>(null);

            string? encoded;
            try
            {
                encoded = _preferences.GetString(storageKey, null);
            }
            catch (Java.Lang.Exception ex)
            {
                throw new InvalidOperationException("Android secure storage entry could not be read.", ex);
            }

            MobileSecureEnvelope.UnpackEncryptedPayload(encoded, out byte[] iv, out byte[] ciphertextWithTag);
            byte[] aad = MobileStorageNaming.ComputeAndroidSecureStorageAad(_keyAlias, key);

            try
            {
                using ISecretKey secretKey = GetExistingSecretKey();
                using var cipher = Cipher.GetInstance(CipherTransformation)
                    ?? throw new InvalidOperationException("Android AES/GCM cipher is unavailable.");
                using var gcmSpec = new GCMParameterSpec(MobileSecureEnvelope.GcmTagLengthBits, iv);
                cipher.Init(CipherMode.DecryptMode, secretKey, gcmSpec);
                cipher.UpdateAAD(aad);
                byte[]? plaintext = cipher.DoFinal(ciphertextWithTag);
                if (plaintext is null)
                    throw new InvalidOperationException("Android secure storage decryption returned no data.");
                return Task.FromResult<string?>(MobileSecureEnvelope.DecodePlaintext(plaintext));
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Android secure storage failed to decrypt entry.", ex);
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

        string storageKey = MobileStorageNaming.ComputeAndroidSecureStorageKey(key);
        byte[] plaintext = MobileSecureEnvelope.EncodePlaintext(value);
        byte[] aad = MobileStorageNaming.ComputeAndroidSecureStorageAad(_keyAlias, key);

        lock (_gate)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);

            string encoded;
            try
            {
                encoded = EncryptWithKeyRecoveryLocked(plaintext, aad);
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Android secure storage failed to encrypt entry.", ex);
            }

            using var editor = _preferences.Edit()
                ?? throw new InvalidOperationException("Android SharedPreferences editor is unavailable.");
            editor.PutString(storageKey, encoded);
            if (!editor.Commit())
                throw new InvalidOperationException("Android secure storage failed to persist entry.");
        }

        return Task.CompletedTask;
    }

    public override Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("Key must not be null or empty.", nameof(key));
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<bool>(cancellationToken);

        string storageKey = MobileStorageNaming.ComputeAndroidSecureStorageKey(key);
        lock (_gate)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<bool>(cancellationToken);
            if (!_preferences.Contains(storageKey))
                return Task.FromResult(false);

            using var editor = _preferences.Edit()
                ?? throw new InvalidOperationException("Android SharedPreferences editor is unavailable.");
            editor.Remove(storageKey);
            if (!editor.Commit())
                throw new InvalidOperationException("Android secure storage failed to remove entry.");
            return Task.FromResult(true);
        }
    }

    public override Task ClearAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);
        lock (_gate)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);
            using var editor = _preferences.Edit()
                ?? throw new InvalidOperationException("Android SharedPreferences editor is unavailable.");
            editor.Clear();
            if (!editor.Commit())
                throw new InvalidOperationException("Android secure storage failed to clear entries.");
        }
        return Task.CompletedTask;
    }

    string EncryptWithKeyRecoveryLocked(byte[] plaintext, byte[] aad)
    {
        try
        {
            return EncryptOnce(plaintext, aad, recreateKey: false);
        }
        catch (KeyPermanentlyInvalidatedException)
        {
            return EncryptOnce(plaintext, aad, recreateKey: true);
        }
        catch (UnrecoverableKeyException)
        {
            return EncryptOnce(plaintext, aad, recreateKey: true);
        }
    }

    string EncryptOnce(byte[] plaintext, byte[] aad, bool recreateKey)
    {
        using ISecretKey secretKey = recreateKey ? RecreateSecretKey() : GetOrCreateSecretKey();
        using var cipher = Cipher.GetInstance(CipherTransformation)
            ?? throw new InvalidOperationException("Android AES/GCM cipher is unavailable.");
        cipher.Init(CipherMode.EncryptMode, secretKey);
        cipher.UpdateAAD(aad);
        byte[]? ciphertextWithTag = cipher.DoFinal(plaintext);
        byte[]? iv = cipher.GetIV();
        if (iv is null || ciphertextWithTag is null)
            throw new InvalidOperationException("Android secure storage encryption produced empty output.");
        return MobileSecureEnvelope.PackEncryptedPayload(iv, ciphertextWithTag);
    }

    ISecretKey GetExistingSecretKey()
    {
        lock (s_keyStoreGate)
        {
            using var keyStore = LoadKeyStoreLocked();
            if (!keyStore.ContainsAlias(_keyAlias))
                throw new InvalidOperationException($"Android KeyStore key '{_keyAlias}' is missing.");
            var key = keyStore.GetKey(_keyAlias, null) as ISecretKey;
            return key ?? throw new InvalidOperationException($"Android KeyStore entry '{_keyAlias}' is not a valid secret key.");
        }
    }

    ISecretKey GetOrCreateSecretKey()
    {
        lock (s_keyStoreGate)
        {
            using var keyStore = LoadKeyStoreLocked();
            if (keyStore.ContainsAlias(_keyAlias))
            {
                var existing = keyStore.GetKey(_keyAlias, null) as ISecretKey;
                if (existing is not null)
                    return existing;
                throw new InvalidOperationException($"Android KeyStore entry '{_keyAlias}' is not a valid secret key.");
            }
            return GenerateSecretKeyLocked();
        }
    }

    ISecretKey RecreateSecretKey()
    {
        lock (s_keyStoreGate)
        {
            using var keyStore = LoadKeyStoreLocked();
            if (keyStore.ContainsAlias(_keyAlias))
                keyStore.DeleteEntry(_keyAlias);
            return GenerateSecretKeyLocked();
        }
    }

    ISecretKey GenerateSecretKeyLocked()
    {
        using var keyGenerator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, AndroidKeyStoreProvider)
            ?? throw new InvalidOperationException("Android KeyStore AES key generator is unavailable.");
        using var specBuilder = new KeyGenParameterSpec.Builder(
            _keyAlias,
            KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt);
        specBuilder
            .SetBlockModes(KeyProperties.BlockModeGcm)
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
            .SetKeySize(256)
            .SetRandomizedEncryptionRequired(true);
        using var spec = specBuilder.Build();
        keyGenerator.Init(spec);
        return keyGenerator.GenerateKey()
            ?? throw new InvalidOperationException("Android KeyStore failed to generate AES key.");
    }

    static KeyStore LoadKeyStoreLocked()
    {
        var keyStore = KeyStore.GetInstance(AndroidKeyStoreProvider)
            ?? throw new InvalidOperationException("Android KeyStore is unavailable.");
        keyStore.Load(null);
        return keyStore;
    }
}
