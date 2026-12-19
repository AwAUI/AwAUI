using System;

namespace AwAUI.UI;

/// <summary>
/// 应用级主题声明。
/// <para>
/// 桌面组合根（<c>AwAppBuilder</c>）创建窗口时，如果还没有主题声明接管应用外观，就自动套用默认主题（Fluent），
/// 应用因此不需要再写 <c>UseFluentTheme()</c>。自带全局外观的主题包（例如 <c>AwAUI.Shadcn</c>）在注册时调用
/// <see cref="Use"/> 声明接管；完全自绘、不需要任何主题的应用调用 <c>AppTheme.Use(AppTheme.None)</c>。
/// </para>
/// <para>声明需要在窗口创建之前完成，通常放在 <see cref="Application.Initialize"/> 里。</para>
/// </summary>
public static class AppTheme
{
    /// <summary>表示应用不使用任何内置主题。</summary>
    public const string None = "none";

    static volatile string? s_current;

    /// <summary>已接管应用外观的主题名；为 null 时组合根会套用默认主题。</summary>
    public static string? Current => s_current;

    /// <summary>声明由 <paramref name="name"/> 主题接管应用外观；传 null 恢复为默认主题。</summary>
    public static void Use(string? name)
    {
        if (name is not null && name.Trim().Length == 0)
            throw new ArgumentException("Theme name must not be empty.", nameof(name));
        s_current = name;
    }
}
