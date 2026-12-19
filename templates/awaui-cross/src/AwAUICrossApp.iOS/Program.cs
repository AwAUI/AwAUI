using AwAUI.iOS;
using AwAUI.Platform;

namespace AwAUICrossApp.iOS;

public static class Program
{
    // Metal 渲染、系统字体与主题都是默认值
    public static void Main(string[] args) =>
        IosAppBuilder.Create()
            .ConfigurePlatform(platform => platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.Default))
            .RunApplication(context => new App("iOS · " + context.Renderer.Name), args);
}
