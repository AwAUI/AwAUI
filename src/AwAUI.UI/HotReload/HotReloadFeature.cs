using System;
using System.Diagnostics.CodeAnalysis;

namespace AwAUI.UI.HotReload;

/// <summary>
/// 运行时热重载裁剪开关 <c>AwAUI.UI.HotReload.Enabled</c>。
/// 在体积优先的 NativeAOT 发布中设为 <c>false</c> 时，ILLink / ILC 会将热重载注册表与元数据更新桥整体裁剪。
/// </summary>
public static class HotReloadFeature
{
    public const string SwitchName = "AwAUI.UI.HotReload.Enabled";

    [FeatureSwitchDefinition(SwitchName)]
    public static bool IsEnabled { get; } =
        !AppContext.TryGetSwitch(SwitchName, out bool enabled) || enabled;
}
