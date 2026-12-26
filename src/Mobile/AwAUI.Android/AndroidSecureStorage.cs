using System;
using System.IO;
using Android.Content;
using Android.Security.Keystore;
using AwAUI.Mobile;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace AwAUI.Android;

/// <summary>密钥由 Android Keystore 管理，每项的随机 IV、密文与认证标签存入应用免备份目录。</summary>
internal sealed class AndroidSecureStorage(Context context) : MobileSecureStorage
{
    const string Provider = "AndroidKeyStore";
    const string Algorithm = "AES/GCM/NoPadding";
    const int IvSize = 12;
    const int TagBits = 128;

    readonly string _alias = context.PackageName + "." + StoreName;
    string StoreDirectory => Path.Combine(context.NoBackupFilesDir?.AbsolutePath
        ?? throw new IOException("Android no-backup directory is unavailable."), StoreName);

    IKey GetKey(bool create)
    {
        using var store = KeyStore.GetInstance(Provider) ?? throw new InvalidOperationException();
        store.Load(null);
        if (store.GetKey(_alias, null) is { } key) return key;
        if (!create) throw new InvalidDataException("Android Keystore key is missing.");

        using var builder = new KeyGenParameterSpec.Builder(_alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt);
        builder.SetKeySize(256);
        builder.SetBlockModes("GCM");
        builder.SetEncryptionPaddings("NoPadding");
        using var spec = builder.Build();
        using var generator = KeyGenerator.GetInstance("AES", Provider) ?? throw new InvalidOperationException();
        generator.Init(spec);
        return generator.GenerateKey() ?? throw new InvalidOperationException();
    }

    protected override byte[]? Read(string id)
    {
        byte[] data;
        try { data = File.ReadAllBytes(Path.Combine(StoreDirectory, id)); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }

        // 空字符串也有 IV 和认证标签。损坏或密钥失效不能当作“键不存在”。
        if (data.Length < IvSize + TagBits / 8) throw new InvalidDataException("Truncated secure storage item.");
        using var key = GetKey(create: false);
        using var parameters = new GCMParameterSpec(TagBits, data, 0, IvSize);
        using var cipher = Cipher.GetInstance(Algorithm) ?? throw new InvalidOperationException();
        cipher.Init(CipherMode.DecryptMode, key, parameters);
        cipher.UpdateAAD(Convert.FromHexString(id));
        return cipher.DoFinal(data, IvSize, data.Length - IvSize) ?? throw new InvalidDataException();
    }

    protected override void Write(string id, byte[] value)
    {
        using var key = GetKey(create: true);
        using var cipher = Cipher.GetInstance(Algorithm) ?? throw new InvalidOperationException();
        cipher.Init(CipherMode.EncryptMode, key);
        // 由 Keystore 生成新 IV。绑定键名，避免不同项的密文能被互换。
        cipher.UpdateAAD(Convert.FromHexString(id));
        byte[]? iv = cipher.GetIV();
        if (iv?.Length != IvSize) throw new InvalidOperationException("Unexpected AES-GCM IV length.");
        byte[] encrypted = cipher.DoFinal(value) ?? throw new InvalidOperationException();

        string directory = StoreDirectory;
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(iv);
                stream.Write(encrypted);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, Path.Combine(directory, id), overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    protected override bool Remove(string id)
    {
        string path = Path.Combine(StoreDirectory, id);
        // File.Exists 也会把权限和 I/O 错误报告为 false。
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        File.Delete(path);
        return true;
    }

    protected override void Clear()
    {
        try { Directory.Delete(StoreDirectory, recursive: true); }
        catch (DirectoryNotFoundException) { }

        using var store = KeyStore.GetInstance(Provider) ?? throw new InvalidOperationException();
        store.Load(null);
        if (store.ContainsAlias(_alias)) store.DeleteEntry(_alias);
    }
}
