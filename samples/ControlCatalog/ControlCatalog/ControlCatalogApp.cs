using AwAUI;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace ControlCatalog;

/// <summary>
/// ControlCatalog 跨端应用入口：桌面端创建顶层窗口，浏览器/无头端挂载单视图。
/// </summary>
public sealed class ControlCatalogApp : Application
{
    public ControlCatalogApp(string? initialPage = null, FluentThemeVariant initialTheme = FluentThemeVariant.System, bool compact = false)
    {
        InitialPage = initialPage;
        InitialTheme = initialTheme;
        Compact = compact;
    }

    public ControlCatalogApp() : this(null, FluentThemeVariant.System, false)
    {
    }

    public string? InitialPage { get; }
    public FluentThemeVariant InitialTheme { get; }
    public bool Compact { get; }

    public override void OnFrameworkInitializationCompleted()
    {
        var shell = new CatalogShell
        {
            InitialPage = InitialPage,
            InitialTheme = InitialTheme,
            InitialCompact = Compact,
        };

        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "AwAUI · Control Catalog (Fluent)",
                    Size = new Size(1180, 780),
                })
                {
                    Content = shell,
                };
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = shell;
                break;
        }
    }
}
