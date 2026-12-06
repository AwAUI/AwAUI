using System;
using System.Diagnostics.CodeAnalysis;

namespace AwAUI.Diagnostics;

/// <summary>
/// 诊断总开关 <c>AwAUI.Diagnostics.Enabled</c>（design/06）。进程启动后只读取一次 <see cref="AppContext"/> 开关。
/// </summary>
public static class DiagnosticsFeature
{
    /// <summary>特性开关名。</summary>
    public const string SwitchName = "AwAUI.Diagnostics.Enabled";

    /// <summary>诊断功能是否被允许（静态只读，ILLink / NativeAOT 按 <see cref="FeatureSwitchDefinitionAttribute"/> 常量折叠）。</summary>
    [FeatureSwitchDefinition(SwitchName)]
    public static bool IsEnabled { get; } = AppContext.TryGetSwitch(SwitchName, out bool enabled) ? enabled : true;
}
