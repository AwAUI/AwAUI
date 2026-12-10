using System;
using System.Diagnostics.CodeAnalysis;

namespace AwAUI.UI.HotReload;

/// <summary>
/// 运行时热重载裁剪开关 <c>AwAUI.UI.HotReload.Enabled</c>。
/// 默认关闭：只有 <c>DOTNET_MODIFIABLE_ASSEMBLIES=debug</c>（dotnet watch 与 IDE 调试器会注入）
/// 或环境变量 <c>AwAUI_HOTRELOAD</c> 非空时才启用；Release / NativeAOT 发布中恒为 <c>false</c>，
/// ILLink / ILC 会把热重载注册表与元数据更新桥整体裁剪。
/// </summary>
public static class HotReloadFeature
{
    /// <summary>特性开关名（<see cref="AppContext"/> 开关，同时也是 MSBuild 的裁剪开关名）。</summary>
    public const string SwitchName = "AwAUI.UI.HotReload.Enabled";

    /// <summary>显式启用热重载的环境变量名（值非空即启用，<c>0</c> 视为关闭）。</summary>
    public const string EnvironmentVariableName = "AwAUI_HOTRELOAD";

    /// <summary>dotnet watch / 调试器启用程序集可修改性的环境变量名；只有值为 <c>debug</c> 时才启用热重载。</summary>
    public const string ModifiableAssembliesVariableName = "DOTNET_MODIFIABLE_ASSEMBLIES";

    /// <summary>
    /// 热重载功能是否启用。显式 <see cref="AppContext"/> 开关优先；否则由环境变量推断，
    /// 因此默认（普通测试进程 / Release / NativeAOT）为 <c>false</c>。
    /// </summary>
    /// <remarks>保持为计算属性而不是静态只读字段，测试与宿主可在进程内切换 <see cref="AppContext"/> 开关。</remarks>
    [FeatureSwitchDefinition(SwitchName)]
    public static bool IsEnabled =>
        AppContext.TryGetSwitch(SwitchName, out bool enabled) ? enabled : IsEnabledFromEnvironment();

    static bool IsEnabledFromEnvironment() =>
        IsEnvironmentFlagSet(EnvironmentVariableName) ||
        string.Equals(
            Environment.GetEnvironmentVariable(ModifiableAssembliesVariableName),
            "debug",
            StringComparison.OrdinalIgnoreCase);

    static bool IsEnvironmentFlagSet(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return !string.IsNullOrEmpty(value) && !string.Equals(value, "0", StringComparison.Ordinal);
    }
}
