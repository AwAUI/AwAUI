# AwAUIShadcnApp

现代 SaaS / AI 应用模板：内置 `AwAUI.Shadcn`（New York v4）、`AwAUI.Tailwind` v4、`AwAUI.Icons.Lucide` 与 `awaui.json`。

```bash
dotnet run
# 热重载开发与 .awaui 格式化
awaui dev
awaui format
# 安装更多 Shadcn 组件
awaui add dialog sheet tabs
# NativeAOT 单文件发布（macOS 小堆应用可追加 -p:AwAUILowMemory=true）
dotnet publish -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true
```
<!--#if (IncludeDevTools)-->

## DevTools（仅 Debug 构建）

`Program.cs` 在 `#if DEBUG` 里调用 `UseDevToolsPanel()`，项目文件只在 Debug 引用 `AwAUI.DevTools`，Release 构建与 `dotnet publish` 的输出里没有它。F12 进入元素拾取，`Ctrl+Shift+I`（macOS 为 `Cmd+Option+I`）开关面板，`dotnet run -- --devtools` 启动时打开面板。
<!--#endif-->
