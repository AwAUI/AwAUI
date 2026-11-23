using AwAUI;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;

namespace AwAUIApp;

/// <summary>
/// 应用入口（组合根）：平台后端由 <see cref="PlatformFactory"/> 按构建时的操作系统选择，
/// 渲染后端使用软件渲染，文本引擎使用系统字体。窗口与 <see cref="UIHost"/> 由公开的
/// <see cref="AwApp.CreateHost"/> 组装，然后运行平台消息循环；关闭窗口即退出。
/// </summary>
/// <remarks>
/// 启动序列与桌面组合根包的构建器相同（创建平台窗口 → 挂载根组件 →
/// 运行消息循环 → 退出），但只依赖已发布的包，所以模板生成的项目可以直接 restore。
/// </remarks>
public static class Program
{
    public static int Main(string[] args)
    {
        PlatformBackend platform = PlatformFactory.Create();
        using var renderer = new SoftwareRenderBackend();
        var textEngine = new DefaultTextEngine(SystemFonts.CreateCollection());
        var options = new WindowOptions
        {
            Title = "AwAUIApp",
            Size = new Size(800, 600),
        };

        UIHost host = AwApp.CreateHost(platform, options, renderer, textEngine, new MainPage());
        host.Closed += _ => platform.Exit();
        platform.Run();
        return 0;
    }
}
