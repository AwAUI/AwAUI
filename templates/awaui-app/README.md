# AwAUIApp

AwAUI 桌面应用（Windows / macOS / Linux），默认开启 GPU 渲染并在不支持的环境中自动回退到软件渲染。

## 运行与热重载

```bash
dotnet run
# 强制软件渲染
dotnet run -- --software
# 热重载开发（需要安装 awaui CLI）
awaui dev
```

## AI 辅助开发

```bash
awaui agent init
```

这会为项目安装 `awaui-debug` 实时调试技能，并将 AwAUI 编码与性能护栏写入 `AGENTS.md` / `CLAUDE.md`。
