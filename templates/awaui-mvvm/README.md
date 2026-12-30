# AwAUIMvvmApp

企业桌面 MVVM 模板：演示 `ObservableObject`、零反射无泄漏的 `ObservableStateAdapter.For`（在 `OnUnmount()` 释放）以及固定行高、缓存委托的虚拟化 `ItemsRepeater`。

```bash
dotnet run
# 热重载开发与 .awaui 格式化
awaui dev
awaui format
# NativeAOT 单文件发布（macOS 小堆应用可追加 -p:AwAUILowMemory=true）
dotnet publish -c Release -r osx-arm64 -p:NativeAot=true -p:SizeOptimized=true
```
