using System;
using AwAUI.Mobile;
using Foundation;
using Security;

namespace AwAUI.iOS;

/// <summary>使用仅在本机解锁期间可用的通用密码项，按应用和服务隔离。</summary>
internal sealed class IosSecureStorage(string bundleId) : MobileSecureStorage
{
    readonly string _service = bundleId + "." + StoreName;

    SecRecord Query(string id) => new(SecKind.GenericPassword) { Service = _service, Account = id };

    protected override byte[]? Read(string id)
    {
        using var query = Query(id);
        using var data = SecKeyChain.QueryAsData(query, false, out var status);
        if (status == SecStatusCode.ItemNotFound) return null;
        Check(status);
        return data?.ToArray() ?? throw new InvalidOperationException("Keychain returned no data.");
    }

    protected override void Write(string id, byte[] value)
    {
        using var query = Query(id);
        using var data = NSData.FromArray(value);
        using var changes = new SecRecord
        {
            ValueData = data,
            Accessible = SecAccessible.WhenUnlockedThisDeviceOnly,
        };
        // 先更新，避免先删后写在设备锁定或写入失败时丢失旧值。
        var status = SecKeyChain.Update(query, changes);
        if (status == SecStatusCode.ItemNotFound)
        {
            query.ValueData = data;
            query.Accessible = SecAccessible.WhenUnlockedThisDeviceOnly;
            status = SecKeyChain.Add(query);
        }
        Check(status);
    }

    protected override bool Remove(string id)
    {
        using var query = Query(id);
        var status = SecKeyChain.Remove(query);
        if (status == SecStatusCode.ItemNotFound) return false;
        Check(status);
        return true;
    }

    protected override void Clear()
    {
        // 不带 Account，只删除本服务的所有项，包括之前进程写入的项。
        using var query = new SecRecord(SecKind.GenericPassword) { Service = _service };
        var status = SecKeyChain.Remove(query);
        if (status != SecStatusCode.ItemNotFound) Check(status);
    }

    static void Check(SecStatusCode status)
    {
        if (status != SecStatusCode.Success)
            throw new InvalidOperationException($"iOS Keychain operation failed with OSStatus {(int)status}.");
    }
}
