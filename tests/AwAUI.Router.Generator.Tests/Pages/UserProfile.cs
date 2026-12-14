using AwAUI.UI;

namespace AwAUI.Router.Generator.Tests.Pages;

[RouteMeta(Title = "User Profile")]
public sealed partial class UserProfile : Component
{
    protected override Node Build() => new Div { Id = "page-user-profile" };
}

[RouteIgnore]
public sealed partial class IgnoredHelperWidget : Component
{
    protected override Node Build() => new Div { Id = "ignored-widget" };
}
