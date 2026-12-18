using AwAUI;
using AwAUI.Desktop;

namespace AwAUICSharpApp;

public static class Program
{
    // 单窗口应用不需要 Application 子类：MainView 直接作为主窗口内容，标题默认取程序集名，窗口居中。
    // 需要多窗口、托盘或自定义生命周期时改为 Run<MyApp>(args)，MyApp 继承 Application。
    public static int Main(string[] args) => AwAppBuilder.Create()
        .Run<MainView>(args, window => window.Size = new Size(760, 520));
}
