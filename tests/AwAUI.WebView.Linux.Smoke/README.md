# Linux WebView 冒烟测试

在独立的 Wayland 会话启动本地 `awaview://smoke/` 页面。页面不需要联网。测试检查宿主类型、原生句柄、预加载脚本、双向消息、页面标题和快照像素。默认在检查结束后退出，退出码 0 表示通过。

## 选择宿主

- 原生 Wayland 使用 WPE WebKit 2.0。安装包含 `libWPEWebKit-2.0.so.1`、WPEPlatform、headless 支持、辅助进程和 injected bundle 的运行时。本测试使用 WPE WebKit 2.54.5。仅有旧版 WPEBackend 或 WebKitGTK 时无法使用此路径。
- GTK 4 使用 WebKitGTK 6.0。X11 使用 GTK 3 和 WebKitGTK 4.1。用独立进程测试各端口，避免同名 GType 冲突。
- `UseWebView()` 保留默认的 Wayland 会话 GTK 偏好。应用可通过 `AWAUI_LINUX_BACKEND=wayland` 显式选择原生宿主，也可调用 `builder.UseWebView(web => web.PreferGtkHostOnWayland = false)` 配合 `UsePlatformDetect()`。如应用主动调用了 `UsePlatform(new GtkPlatform())`，应先取消该强制选择。

`AWAUI_RENDERER` 选择 AwAUI 窗口的渲染器。WPE 在单独的 Wayland 子表面呈现网页，优先复用可导入的 DMA-BUF，必要时使用共享内存。主窗口采用 Vulkan 时不要求 WebKit 也使用 Vulkan。原生宿主支持独立的临时网络会话，目前不提供内嵌开发者工具。

## 自动检查

```sh
export AWAUI_LINUX_BACKEND=wayland
export AWAUI_RENDERER=vulkan
dotnet run --project tests/AwAUI.WebView.Linux.Smoke -c Release -f net11.0 -- --expect-vulkan
AWAUI_RENDERER=software dotnet run --project tests/AwAUI.WebView.Linux.Smoke -c Release -f net11.0 -- --software
```

`--expect-vulkan` 会检查已创建设备且未回退。可在没有 WPE 的环境传入 `--expect-missing`，仅当收到 `LibraryLoadFailed` 时通过。`--wpe-library /absolute/path/libWPEWebKit-2.0.so.1` 演示在系统库缺失时从应用提供的路径加载，私有运行时仍需能找到同版本的依赖和辅助进程。

```sh
GDK_BACKEND=wayland dotnet run --project tests/AwAUI.WebView.Linux.Smoke -c Release -f net11.0 -- --gtk
AWAUI_LINUX_BACKEND=x11 GDK_BACKEND=x11 dotnet run --project tests/AwAUI.WebView.Linux.Smoke -c Release -f net11.0 -- --x11
```

加 `--interactive` 可保持窗口打开，检查点击、滚轮、焦点、输入法、剪贴板与跨屏缩放。窗口提供 `StorageProvider` 时可检查文件多选和取消。测试会将输入及文件名打印到终端，请使用测试数据。

## 应用私有运行时

`LinuxWebViewBackend.PrepareWpeRuntimeAsync` 是可选的异步回调。首次创建原生 Wayland WebView 时优先探测系统库。库未加载时才调用应用代码，多个视图串行准备并复用成功加载的库。返回绝对路径会从该路径加载，返回 `null` 会再次探测系统库。已加载的库缺少必要符号时初始化失败，同一进程不会混载其他版本。

```csharp
builder.UseWebView(options =>
{
    options.PreferGtkHostOnWayland = false;
    options.CustomBackend = new LinuxWebViewBackend
    {
        PrepareWpeRuntimeAsync = PrepareRuntimeAsync,
    };
});
```

由应用实现 `Task<string?> PrepareRuntimeAsync(CancellationToken cancellationToken)`。建议将与发行版及架构匹配的运行时随应用分发，在后台校验固定的文件清单、大小和哈希，在用户缓存目录内原子发布完整版本，并处理多进程竞争与取消。保留 WebKit 的进程沙箱，随运行时提供许可证和更新渠道。框架本身不下载运行库、不请求管理员权限，也不修改系统包。
