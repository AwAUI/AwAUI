# AwAUIBrowserApp

由 `awaui new -t awaui-browser-app` 生成的 AwAUI 浏览器应用。

## 发布与运行

首次构建浏览器项目需先安装 WebAssembly 工作负载：`dotnet workload install wasm-tools`。

```bash
dotnet publish -c Release -o out
python3 -m http.server -b 127.0.0.1 -d out/wwwroot 8080
```

然后打开 <http://127.0.0.1:8080/>。

## 结构

- `Program.cs`：创建浏览器平台、附加 canvas、挂载主页。
- `MainPage.awaui`：主页面（标记、C# 逻辑与作用域样式在同一个文件里）。
- `wwwroot/`：页面与启动脚本。

在项目目录中可以用 `awaui compile MainPage.awaui` 查看编译出的 C#。
