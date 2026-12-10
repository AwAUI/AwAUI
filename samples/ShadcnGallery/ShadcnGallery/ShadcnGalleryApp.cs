using AwAUI;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;

namespace ShadcnGallery;

/// <summary>
/// ShadcnGallery 跨端应用入口：桌面端打开原生窗口，浏览器/无头端挂载单视图。
/// </summary>
public sealed class ShadcnGalleryApp : Application
{
    public ShadcnGalleryApp(string? initialPage = null, bool dark = false, bool rtl = false)
    {
        InitialPage = initialPage;
        Dark = dark;
        Rtl = rtl;
    }

    public ShadcnGalleryApp() : this(null, false, false)
    {
    }

    public string? InitialPage { get; }
    public bool Dark { get; }
    public bool Rtl { get; }

    public override void Initialize()
    {
        ShadcnTheme.Register();
        Examples.TailwindPlayground.EnsureRegistered();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var shell = new GalleryShell
        {
            InitialPage = InitialPage,
            InitialDark = Dark,
            InitialRtl = Rtl,
        };

        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "AwAUI · Shadcn Gallery (new-york-v4)",
                    Size = new Size(1240, 820),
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
