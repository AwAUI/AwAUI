using System;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.DevTools;
using AwAUI.Diagnostics;
using AwAUI.Platform;
using AwAUI.UI;
using MarkupCookbook;

bool startDark = Array.IndexOf(args, "--dark") >= 0;
string initialRecipe = "direct-binding";
int pageIndex = Array.IndexOf(args, "--page");
if (pageIndex >= 0 && pageIndex + 1 < args.Length)
    initialRecipe = args[pageIndex + 1];

var builder = AwAppBuilder.Create();

if (DiagnosticsFeature.IsEnabled)
{
    builder.ConfigureHost((host, ctx) =>
    {
        DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine);
    });
}

return builder.RunApplication(new MarkupCookbookApplication(initialRecipe, startDark), args);

namespace MarkupCookbook
{
    public sealed class MarkupCookbookApplication : Application
    {
        readonly string _initialRecipe;
        readonly bool _startDark;

        public MarkupCookbookApplication(string initialRecipe = "direct-binding", bool startDark = false)
        {
            _initialRecipe = initialRecipe;
            _startDark = startDark;
        }

        public override void OnFrameworkInitializationCompleted()
        {
            var app = new App
            {
                InitialRecipe = _initialRecipe,
                InitialDark = _startDark,
            };

            switch (Lifetime)
            {
                case DesktopApplicationLifetime desktop:
                    desktop.MainWindow = new Window(new WindowOptions
                    {
                        Title = "AwAUI · Markup Cookbook (10 Interactive Recipes)",
                        Size = new Size(1040, 720),
                    })
                    {
                        Content = app,
                    };
                    break;
                case SingleViewApplicationLifetime singleView:
                    singleView.MainView = app;
                    break;
            }
        }
    }
}
