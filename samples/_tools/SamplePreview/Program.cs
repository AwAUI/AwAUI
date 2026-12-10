using System;
using System.Globalization;
using System.IO;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using ControlCatalog;
using HelloWorld;
using PureCSharpTodo;
using ShadcnGallery;
using TodoApp;
using WorkspaceApp;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

string appName = Option("--app") ?? "ShadcnGallery";
string? page = Option("--page");
string output = Option("--out") ?? $"{appName.ToLowerInvariant()}.png";
bool dark = Has("--dark");
bool rtl = Has("--rtl");
bool compact = Has("--compact");
int width = Dimension("--width", 1280);
int height = Dimension("--height", 860);
double scale = Scale();
int frames = Dimension("--frames", 12);

var fluentTheme = Option("--theme") switch
{
    "light" => FluentThemeVariant.Light,
    "dark" => FluentThemeVariant.Dark,
    "high-contrast" => FluentThemeVariant.HighContrast,
    _ => dark ? FluentThemeVariant.Dark : FluentThemeVariant.Light,
};

bool usesFluent = appName.Equals("HelloWorld", StringComparison.OrdinalIgnoreCase)
    || appName.Equals("TodoApp", StringComparison.OrdinalIgnoreCase)
    || appName.Equals("PureCSharpTodo", StringComparison.OrdinalIgnoreCase)
    || appName.Equals("ControlCatalog", StringComparison.OrdinalIgnoreCase);

Application application = appName.ToLowerInvariant() switch
{
    "helloworld" => new HelloApplication(),
    "todoapp" => new TodoApplication(),
    "purecsharptodo" => new PureCSharpApplication(),
    "controlcatalog" => new ControlCatalogApp(page, fluentTheme, compact),
    "shadchengallery" or "shadcgngallery" or "shadcn" or "shadongallery" or "shadcn-gallery" or "shadcngallery" => new ShadcnGalleryApp(page, dark, rtl),
    "workspaceapp" or "workspace" => new WorkspaceApplication(page, dark, customChrome: false),
    _ => throw new ArgumentException($"Unknown --app '{appName}'. Valid values: HelloWorld, TodoApp, PureCSharpTodo, ControlCatalog, ShadcnGallery, WorkspaceApp."),
};

var platform = new HeadlessPlatform { DefaultScale = scale };
var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = appName, Size = new Size(width, height) });
using var renderer = new SoftwareRenderBackend();
var clock = new ManualUIClock();
int errorCount = 0;

var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, CreateTextEngine())
{
    HostConfiguring = host =>
    {
        host.Root.Clock = clock;
        host.Root.Diagnostic += d =>
        {
            Console.Error.WriteLine(d);
            if (d.Severity == DiagnosticSeverity.Error) errorCount++;
        };
        if (usesFluent) host.UseFluentTheme();
    },
};

using var session = lifetime.Attach(application, args);
for (int i = 0; i < frames; i++)
{
    clock.Advance(platform.FrameInterval);
    platform.RunFrame();
}

var framebuffer = window.Framebuffer ?? throw new InvalidOperationException("No frame was rendered.");
string fullOutput = Path.GetFullPath(output);
Directory.CreateDirectory(Path.GetDirectoryName(fullOutput)!);
PngCodec.Save(framebuffer, fullOutput);
Console.WriteLine($"Wrote {fullOutput} ({framebuffer.Width}x{framebuffer.Height} px, app={appName}, page={page ?? "default"}, errors={errorCount})");
return errorCount == 0 ? 0 : 1;

static TextEngine CreateTextEngine()
{
    var fonts = new FontCollection { SystemFonts = SystemFonts.Default };
    fonts.RegisterFile(Path.Combine(AppContext.BaseDirectory, "Fonts", "NotoSans-Regular.ttf"));
    foreach (string generic in new[] { "sans-serif", "system-ui", "ui-sans-serif", "serif", "monospace", "ui-monospace" })
        fonts.SetGenericFamily(generic, "Noto Sans");
    return new DefaultTextEngine(fonts);
}

bool Has(string flag) => Array.IndexOf(args, flag) >= 0;

string? Option(string flag)
{
    int i = Array.IndexOf(args, flag);
    return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : null;
}

int Dimension(string flag, int fallback) =>
    Option(flag) is { } text && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int v) && v is >= 1 and <= 4096
        ? v : fallback;

double Scale() =>
    Option("--scale") is { } text && double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double v) && v is >= 0.5 and <= 3
        ? v : 1;
