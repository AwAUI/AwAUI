using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace AwAUI.UI.HotReload;

/// <summary>
/// 运行时热重载裁剪开关 <c>AwAUI.UI.HotReload.Enabled</c>。
/// 默认关闭：只有 <c>DOTNET_MODIFIABLE_ASSEMBLIES=debug</c>（dotnet watch 与 IDE 调试器会注入）
/// 或环境变量 <c>AWAUI_HOTRELOAD</c> 非空时才启用；Release / NativeAOT 发布中恒为 <c>false</c>，
/// ILLink / ILC 会把热重载注册表与元数据更新桥整体裁剪。
/// </summary>
public static class HotReloadFeature
{
    /// <summary>特性开关名（<see cref="AppContext"/> 开关，同时也是 MSBuild 的裁剪开关名）。</summary>
    public const string SwitchName = "AwAUI.UI.HotReload.Enabled";

    /// <summary>显式启用热重载的环境变量名（值非空即启用，<c>0</c> 视为关闭）。</summary>
    public const string EnvironmentVariableName = "AWAUI_HOTRELOAD";

    /// <summary>旧的混合大小写写法。macOS / Linux 上环境变量区分大小写，为兼容已有脚本仍然读取。</summary>
    [Obsolete("Use AWAUI_HOTRELOAD (EnvironmentVariableName). The mixed-case name is still read for compatibility.")]
    public const string LegacyEnvironmentVariableName = "AwAUI_HOTRELOAD";

    /// <summary>dotnet watch / 调试器启用程序集可修改性的环境变量名；只有值为 <c>debug</c> 时才启用热重载。</summary>
    public const string ModifiableAssembliesVariableName = "DOTNET_MODIFIABLE_ASSEMBLIES";

    // 环境变量在进程生命周期内由启动器（dotnet watch / IDE 调试器）固定，缓存在静态字段中，
    // 避免每个 .awaui 组件的 Build() 热路径反复执行原生 getenv P/Invoke 与字符串分配。
    static readonly bool s_envEnabled = IsEnabledFromEnvironment();

    /// <summary>
    /// 热重载功能是否启用。显式 <see cref="AppContext"/> 开关优先；否则由启动期环境变量推断，
    /// 因此默认（普通测试进程 / Release / NativeAOT）为 <c>false</c>。
    /// </summary>
    /// <remarks>保持为计算属性而不是静态只读字段，测试与宿主可在进程内切换 <see cref="AppContext"/> 开关。</remarks>
    [FeatureSwitchDefinition(SwitchName)]
    public static bool IsEnabled
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => AppContext.TryGetSwitch(SwitchName, out bool enabled) ? enabled : s_envEnabled;
    }

    static bool IsEnabledFromEnvironment() =>
        IsEnvironmentFlagSet(EnvironmentVariableName) ||
#pragma warning disable CS0618 // 兼容旧的环境变量名
        IsEnvironmentFlagSet(LegacyEnvironmentVariableName) ||
#pragma warning restore CS0618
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
