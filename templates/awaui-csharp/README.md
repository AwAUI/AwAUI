# AwAUICSharpApp

纯 C# 代码优先（无 `.awaui` 文件）模板，示范 `Text.BindFormatted`、`contain: layout size` 与 `BindVisual` 零重建合成更新。

```bash
dotnet run
# 热重载开发（纯 C# 组件同样支持 Debug 热重载）
awaui dev
# NativeAOT 单文件发布（macOS 小堆应用可追加 -p:AwAUILowMemory=true）
dotnet publish -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true
```
