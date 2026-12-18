// Run on the macOS main thread: dotnet run --project tests/AwAUI.WebView.MacOS.Smoke
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.MacOS;
using AwAUI.Platform;
using AwAUI.WebView;
using AwAUI.WebView.MacOS;

if (!OperatingSystem.IsMacOS()) return 0;

var platform = new MacPlatform();
using var window = platform.CreateWindow(new WindowOptions());
using var controller = new WebViewController();
using var view = new MacWebViewBackend().CreateInstanceAsync(window, new WebViewCreationOptions(),
    controller, default).GetAwaiter().GetResult();

var titles = new List<string>();
bool loaded = false;
bool updating = false;

// WebKit can report the initial title before or after didFinishNavigation.
void TryUpdate()
{
    if (!loaded || updating || controller.Title != "initial") return;
    updating = true;
    platform.Dispatcher.Post(() => _ = view.EvaluateScriptAsync("document.title = 'updated'", default));
}

controller.NavigationCompleted += result =>
{
    if (!result.IsSuccess) { platform.Exit(); return; }
    loaded = true;
    TryUpdate();
};
controller.TitleChanged += title =>
{
    titles.Add(title);
    TryUpdate();
    if (title == "updated")
        platform.Dispatcher.Post(() => _ = view.EvaluateScriptAsync("document.title = ''", default));
    if (title.Length == 0 && updating)
        platform.Dispatcher.Post(platform.Exit);
};

view.LoadHtml("<title>initial</title>", null);
_ = Task.Delay(TimeSpan.FromSeconds(8)).ContinueWith(_ => platform.Dispatcher.Post(platform.Exit));
platform.Run();
Console.WriteLine($"TitleChanged: ['{string.Join("', '", titles)}'], Title: '{controller.Title}'");
return titles is ["initial", "updated", ""] && controller.Title.Length == 0 ? 0 : 1;
