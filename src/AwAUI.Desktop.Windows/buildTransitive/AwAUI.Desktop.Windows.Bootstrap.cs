namespace AwAUI.Desktop.Windows;

// 编进应用程序集的启动钩子：通过静态调用强制加载平台元包，避免依赖 CLR 的懒加载行为。
internal static class WindowsDesktopBootstrap
{
#pragma warning disable CA2255 // 该文件由桌面平台包显式注入应用程序集，用模块初始化器完成后端登记
    [global::System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Initialize() => global::AwAUI.Desktop.Windows.WindowsDesktopBackend.Register();
#pragma warning restore CA2255
}
