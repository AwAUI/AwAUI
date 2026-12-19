# AwAUIBrowserApp

由 `awaui new -t awaui-browser-app` 生成的 AwAUI 浏览器应用。

## 发布与运行

首次构建浏览器项目需先安装 WebAssembly 工作负载：`dotnet workload install wasm-tools`。

```bash
dotnet publish -c Release -o out
python3 -m http.server -b 127.0.0.1 -d out/wwwroot 8080
```

然后打开 <http://127.0.0.1:8080/>。在地址后加 `?renderer=software` 可强制软件渲染。

内置的 Noto Sans 只覆盖拉丁、希腊和西里尔文字。显示中日韩文字时，把字体放进 `wwwroot/fonts/`，并在 `Program.cs` 里取消 `UseFallbackFont(...)` 那一行的注释。

## 结构

- `Program.cs`：一行入口 `BrowserAppBuilder.Create().RunAsync<MainPage>(args)`，挂到 id 为 `app` 的 canvas（WebGL2 渲染、内置字体、Fluent 主题都是默认值）。
- `MainPage.awaui`：主页面（标记、C# 逻辑与作用域样式在同一个文件里）。
- `wwwroot/`：页面与启动脚本。

在项目目录中可以用 `awaui compile MainPage.awaui` 查看编译出的 C#。
<!--#if (IncludeDevTools)-->

## DevTools

Debug 构建带 DevTools 面板（Release 与 `dotnet publish` 默认的 Release 输出里没有）：

```bash
dotnet publish -c Debug -o out-debug
python3 -m http.server -b 127.0.0.1 -d out-debug/wwwroot 8080
```

面板停靠在页面画布里，点右下角按钮或按 `Alt+Shift+D` 开关（F12 和 `Ctrl+Shift+I` 留给浏览器自己的开发者工具）。地址加 `?devtools`（<http://127.0.0.1:8080/?devtools>）让面板随页面打开。
<!--#endif-->
