using AwAUI;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;

namespace WorkspaceApp;

/// <summary>
/// WorkspaceApp 跨端入口：
/// - 桌面端启用扩展客户区（<see cref="WindowDecorations.ExtendClientArea"/>）并由 <see cref="Components.TitleBar"/> 声明
///   <c>data-window-region</c> 接管原生拖动、拖顶最大化、贴边分屏与窗口按钮；
/// - 浏览器 / 无头单视图端自动挂载 <see cref="Shell"/>，隐藏桌面专属标题栏。
/// </summary>
public sealed class WorkspaceApplication : Application
{
    public WorkspaceApplication(string? initialPage = null, bool dark = false, bool customChrome = true)
    {
        InitialPage = initialPage;
        Dark = dark;
        CustomChrome = customChrome;
    }

    public WorkspaceApplication() : this(null, false, true)
    {
    }

    public string? InitialPage { get; }
    public bool Dark { get; }
    public bool CustomChrome { get; }

    public override void Initialize()
    {
        ShadcnTheme.Register();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "Northwind Workspace · AwAUI",
                    Size = new Size(1240, 820),
                    Decorations = CustomChrome ? WindowDecorations.ExtendClientArea : WindowDecorations.System,
                })
                {
                    Content = new Shell
                    {
                        InitialPage = InitialPage,
                        InitialDark = Dark,
                        ShowCustomChrome = CustomChrome,
                    },
                };
                break;

            case SingleViewApplicationLifetime singleView:
                singleView.MainView = new Shell
                {
                    InitialPage = InitialPage,
                    InitialDark = Dark,
                    ShowCustomChrome = false,
                };
                break;
        }
    }
}
