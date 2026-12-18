using System;

namespace AwAUI.Shadcn;

/// <summary>在应用构建器上启用 shadcn/ui 主题（桌面、浏览器、iOS、Android、HarmonyOS 通用）。</summary>
public static class ShadcnAppBuilderExtensions
{
    /// <summary>
    /// 注册 shadcn/ui 的 Tailwind 样式并把它声明为应用主题（<see cref="ShadcnTheme.Register"/>），
    /// 构建器因此不再套用默认的 Fluent 主题。与在 <c>Application.Initialize</c> 里调用 <see cref="ShadcnTheme.Register"/> 等价，
    /// 但不需要为此写 <c>Application</c> 子类：
    /// <code>
    /// AwAppBuilder.Create().UseShadcnTheme().Run&lt;MainPage&gt;(args);
    /// </code>
    /// </summary>
    public static TSelf UseShadcnTheme<TSelf>(this AppBuilder<TSelf> builder) where TSelf : AppBuilder<TSelf>
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        ShadcnTheme.Register();
        return (TSelf)builder;
    }
}
