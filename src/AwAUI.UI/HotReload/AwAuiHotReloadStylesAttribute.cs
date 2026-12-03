using System;

namespace AwAUI.UI.HotReload;

/// <summary>
/// 标记由 AwAUI.Markup 生成的样式登记表类型。.NET Hot Reload 应用元数据更新后，
/// <c>AwAuiMetadataUpdateHandler</c> 会重新调用该类型无参数的 <c>Register()</c>，
/// 使新的生成 CSS 通过 <see cref="AppStyleSheets.RegisterOrUpdate"/> 替换已登记的样式表。
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AwAuiHotReloadStylesAttribute : Attribute
{
}
