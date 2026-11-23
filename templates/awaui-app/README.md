# AwAUIApp

由 `awaui new` 生成的 AwAUI 桌面应用。

## 运行

```bash
dotnet run
```

项目会按当前操作系统引用 `AwAUI.Win32`、`AwAUI.MacOS` 或 `AwAUI.X11` 之一；
`AwAUI` 与 `AwAUI.Markup` 来自 NuGet，无需引用仓库内的项目。

## 结构

- `Program.cs`：入口与组合根，创建平台窗口与 `UIHost`，挂载 `MainPage` 后运行消息循环。
- `PlatformFactory.cs`：按构建时的操作系统（csproj 定义的 `AWAUI_PLATFORM_*` 常量）创建平台后端。
- `MainPage.awaui`：主页面（标记、C# 逻辑与作用域样式在同一个文件里）。

在项目目录中可以用 `awaui compile MainPage.awaui` 查看编译出的 C#，用 `awaui format --check .` 检查格式。
