# AwAUIApp

由 `awaui new` 生成的 AwAUI 桌面应用。

## 运行

```bash
dotnet run
```

项目按 `RuntimeIdentifier`（普通运行时按当前操作系统）引用 `AwAUI.Desktop.Windows`、
`AwAUI.Desktop.macOS` 或 `AwAUI.Desktop.Linux` 之一。平台元包会在应用启动时自动注册窗口后端，
`Program.cs` 中的 `UsePlatformDetect()` 无需手写平台工厂。

## 结构

- `Program.cs`：入口与组合根，用 `AwAppBuilder` 装配平台、渲染后端、文本引擎与 Fluent 主题。
- `MainPage.awaui`：主页面（标记、C# 逻辑与作用域样式在同一个文件里）。

在项目目录中可以用 `awaui compile MainPage.awaui` 查看编译出的 C#，用 `awaui format --check .` 检查格式。
