using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using AwAUI.Browser;

namespace WorkspaceApp.NetWasm;

public static partial class Program
{
    [JSExport("start")]
    public static Task Start()
    {
        string search = BrowserAppBuilder.LocationSearch;
        bool dark = search.IndexOf("dark=1", StringComparison.OrdinalIgnoreCase) >= 0
            || search.IndexOf("theme=dark", StringComparison.OrdinalIgnoreCase) >= 0;

        return BrowserAppBuilder.Create()
            .RunApplicationAsync(new WorkspaceApplication(dark: dark, customChrome: false));
    }

    [JSExport("stop")]
    public static void Stop() => BrowserAppBuilder.StopAll();
}
