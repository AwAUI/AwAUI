#if NET8_0_OR_GREATER
using System;
using System.Reflection.Metadata;

[assembly: MetadataUpdateHandler(typeof(AwAUI.UI.HotReload.AwAuiMetadataUpdateHandler))]

namespace AwAUI.UI.HotReload;

/// <summary>
/// .NET Hot Reload 元数据更新处理器：将 <see cref="ClearCache"/> 与 <see cref="UpdateApplication"/>
/// 转发至 <see cref="HotReloadManager.NotifyMetadataUpdated"/>。
/// </summary>
public static class AwAuiMetadataUpdateHandler
{
    public static void ClearCache(Type[]? updatedTypes)
    {
        HotReloadManager.NotifyMetadataUpdated(updatedTypes);
    }

    public static void UpdateApplication(Type[]? updatedTypes)
    {
        HotReloadManager.NotifyMetadataUpdated(updatedTypes);
    }
}
#endif
