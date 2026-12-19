using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUIMvvmApp;

public static class Program
{
    public static int Main(string[] args) => AwAppBuilder.Create().Run<MvvmApp>(args);
}

public sealed class MvvmApp : Application
{
    // 主视图：桌面端放进主窗口，浏览器 / 移动端直接作为整个视图
    protected override Node CreateMainView() => new MainPage();

    // 只在桌面端生效；窗口默认居中
    protected override void ConfigureMainWindow(WindowOptions options)
    {
        options.Title = "AwAUIMvvmApp";
        options.Size = new Size(980, 680);
    }
}
