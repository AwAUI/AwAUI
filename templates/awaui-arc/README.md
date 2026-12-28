# AwAUIArcApp

基于推荐组件库 **AwA.Arc**（`AwAUI.Arc`）与 `AwAUI.Tailwind` v4 的现代桌面应用模板，内置 OKLCH 色彩系统、弹簧动效与内置 Lucide 图标（`ArcIcons`）。

## 运行与热重载

```bash
dotnet run
# 强制软件渲染
dotnet run -- --software
# 热重载开发（需要安装 awaui CLI）
awaui dev
```
<!--#if (IncludeDevTools)-->

## DevTools（仅 Debug 构建）

`Program.cs` 在 `#if DEBUG` 里调用 `UseDevToolsPanel()`，项目文件只在 Debug 引用 `AwAUI.DevTools`，Release 构建与 `dotnet publish` 的输出里没有它。F12 进入元素拾取，`Ctrl+Shift+I`（macOS 为 `Cmd+Option+I`）开关面板，`dotnet run -- --devtools` 启动时打开面板。
<!--#endif-->

## 主题定制与扩展包

- 切换深浅色 / 强调色 / 紧凑密度 / 动效等级：调用 `ArcTheme.Apply(t => t.Dark().Accent(ArcAccentPreset.Violet).Compact())`。
- 按需添加更多 AwA.Arc 生态包：`AwAUI.Arc.Pro`、`AwAUI.Arc.DataGrid`、`AwAUI.Arc.Dock`、`AwAUI.Arc.Blocks`、`AwAUI.Arc.Special`、`AwAUI.Arc.Markdown`、`AwAUI.Arc.Mobile` 等。

## AI 辅助开发

```bash
awaui agent init
```

这会为项目安装 `awaui-debug` 实时调试技能，并将 AwAUI 编码与性能护栏写入 `AGENTS.md` / `CLAUDE.md`。
