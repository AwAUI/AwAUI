using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Samples.Browser;

namespace WorkspaceApp.Browser;

public static class Program
{
    // ?renderer=software 强制软件渲染，?dark=1 / ?theme=dark 深色主题
    public static Task<int> Main(string[] args) =>
        BrowserAppBuilder.Create()
            .RunApplicationAsync(new WorkspaceApplication(dark: BrowserSampleSupport.WantsDarkTheme(), customChrome: false), args);
}
