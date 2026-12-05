# AwAUI 项目模板

`dotnet new` 模板包，包含：

| shortName | 内容 |
|---|---|
| `awaui-app` | 桌面应用：`AwAUI` + `AwAUI.Markup`，按操作系统引用 `AwAUI.Win32` / `AwAUI.MacOS` / `AwAUI.X11` 之一，主页面用 `.awaui` 编写 |
| `awaui-browser-app` | WebAssembly 浏览器应用：`AwAUI.Browser`，渲染到页面中的 canvas |
| `awaui-harmony-app`（别名 `awaui-harmony`） | HarmonyOS NEXT 原生应用（Phone / Tablet / 2-in-1）：`.NET NativeAOT` + `AwAUI.HarmonyOS` + `AwAUI.Rhi.Gles` + ArkTS `XComponent` 宿主壳 |

安装与使用：

```bash
dotnet pack templates/AwAUI.Templates.csproj -o artifacts/packages
dotnet new install artifacts/packages/AwAUI.Templates.0.1.0.nupkg
dotnet new awaui-app -n MyApp
dotnet new awaui-harmony-app -n MyHarmonyApp --BundleId com.example.myharmonyapp --IcuMode invariant
```

也可以不安装模板，直接用仓库自带的 CLI 生成：

```bash
awaui new MyApp --templates templates
awaui new MyWebApp --template awaui-browser-app --templates templates
awaui harmony new MyHarmonyApp --bundle-id com.example.myharmonyapp --icu invariant
```
