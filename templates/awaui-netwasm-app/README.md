# AwAUINetWasmApp

使用 `NetWasm.Sdk`（`net10.0-netwasm`）编译的独立 AOT AwAUI 浏览器应用，不含 Mono 运行时与 `dotnet.js`，也无需安装 `wasm-tools` 工作负载。

## 前置要求

- .NET SDK **10.0.303+**（或 .NET 11 SDK）

## 运行与发布

```bash
# 本地开发运行（内置静态服务器，默认 http://localhost:5080/）
dotnet run

# 生产发布（启用 O2 优化，产物位于 bin/Release/net10.0-netwasm/publish/）
dotnet publish -c Release
```

## 常用查询参数

- `?renderer=software`：强制使用 2D Canvas 软件渲染回退
- `?devtools`：Debug 构建启用 DevTools 时自动展开面板
