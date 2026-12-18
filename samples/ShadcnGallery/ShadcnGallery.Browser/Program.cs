using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Samples.Browser;
using AwAUI.Shadcn;

namespace ShadcnGallery.Browser;

public static class Program
{
    // ?renderer=software 强制软件渲染，?dark=1 / ?theme=dark 深色主题
    public static Task<int> Main(string[] args)
    {
        // shadcn 声明为应用主题，构建器因此不再套用默认的 Fluent
        ShadcnTheme.Register();
        return BrowserAppBuilder.Create()
            .RunApplicationAsync(new ShadcnGalleryApp(dark: BrowserSampleSupport.WantsDarkTheme()), args);
    }
}
