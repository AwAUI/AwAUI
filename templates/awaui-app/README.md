# AwAUIApp

AwAUI 桌面应用（Windows / macOS / Linux），默认开启 GPU 渲染并在不支持的环境中自动回退到软件渲染。
<!--#if (UseArc)-->

本项目使用推荐组件库 **AwA.Arc**（`AwAUI.Arc` + `AwAUI.Tailwind` v4），内置 OKLCH 色彩系统、弹簧动效与内置 Lucide 图标（`ArcIcons`）。
<!--#endif-->
<!--#if (UseShadcn)-->

本项目使用 `AwAUI.Shadcn`（New York v4）+ `AwAUI.Tailwind` v4 + `AwAUI.Icons.Lucide`。
<!--#endif-->
<!--#if (UseFluent)-->

本项目使用 `AwAUI.Controls` + Fluent 主题。
<!--#endif-->

## 运行、格式化与发布

```bash
dotnet run
# 强制软件渲染
dotnet run -- --software
# 热重载开发与 .awaui 格式化（需要安装 awaui CLI）
awaui dev
awaui format

# NativeAOT 单文件发布（macOS 小堆应用可追加 -p:AwAUILowMemory=true）
dotnet publish -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true
```
<!--#if (IncludeDevTools)-->

## DevTools（仅 Debug 构建）

`Program.cs` 在 `#if DEBUG` 里调用 `UseDevToolsPanel()`，项目文件只在 Debug 引用 `AwAUI.DevTools`，Release 构建与 `dotnet publish` 的输出里没有它。F12 进入元素拾取，`Ctrl+Shift+I`（macOS 为 `Cmd+Option+I`）开关面板，`dotnet run -- --devtools` 启动时打开面板。
<!--#endif-->

## AI 辅助开发

```bash
awaui agent init
```

这会为项目安装 `awaui-debug` 实时调试技能，并将 AwAUI 编码与性能护栏写入 `AGENTS.md` / `CLAUDE.md`。
