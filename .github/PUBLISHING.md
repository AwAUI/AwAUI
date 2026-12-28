# 发布 NuGet

仓库使用 **NuGet.org Trusted Publishing**（GitHub OIDC）发布，不再保存长期 API key。
工作流：[`publish.yml`](workflows/publish.yml)。

## 一次性配置

### 1. 在 nuget.org 添加 Trusted Publishing 策略

登录 nuget.org → 右上角用户名 → **Trusted Publishing** → **Add a new policy**，填写：

| 字段 | 值 |
|---|---|
| Policy Owner | 拥有这些包的账号或组织（必须与包的 owner 一致） |
| Repository Owner | `AwAUI` |
| Repository | `AwAUI` |
| Workflow File | `publish.yml`（只写文件名，不带 `.github/workflows/`） |
| Environment | 留空 |

如果策略里可以配置 scope / 包匹配模式，请设为 `*` 或至少包含 `AwAUI.*`，否则首次发布新包会被拒绝。
工作流不使用 GitHub Environment，因此策略里的 Environment 必须留空。

### 2. 设置仓库变量

```sh
gh variable set NUGET_USER --repo AwAUI/AwAUI --body "<你的 nuget.org 用户名>"
```

`NUGET_USER` 是 nuget.org 的**账号名（profile name）**，不是邮箱。
工作流运行时 `NuGet/login@v1` 会把 GitHub OIDC token 换成 1 小时有效的临时 API key；
仓库里不需要、也不应该添加 `NUGET_API_KEY` secret。

## 发布

推荐通过 GitHub Release：

1. 打 tag，例如 `v0.1.0` 或 `v0.2.0-preview.1`；
2. 以该 tag 创建并发布 Release；
3. `Publish NuGet` 工作流会打包并推送到 nuget.org。

推送分两步：普通包打好后立即推送；4 个 iOS 包在普通包推送成功、`Pack iOS` 完成后单独推送。
`Pack iOS` 在自有 macOS runner（`self-hosted, macOS, ARM64`）上运行；runner 离线时只有 iOS 包会缺，恢复后在该次运行里选 **Re-run failed jobs** 补发即可，不需要重建 Release。

也可以手动触发：

- Actions → **Publish NuGet** → Run workflow，填写 `version`；
- 勾选 `dry_run` 只打包并上传 artifact，不推送。

版本号会覆盖 `Directory.Build.props` 里的默认 `Version`，所以 tag/输入必须是
`MAJOR.MINOR.PATCH`（可带 `-preview.1` 之类的预发布后缀）。

## 包清单

发布工作流从 `AwAUI.slnx` 筛出库项目、CLI 和项目模板逐个打包，不构建示例或测试。包括：

- 运行时：`AwAUI.Foundation`、`AwAUI.Graphics`、`AwAUI.Imaging`、`AwAUI.Svg`、
  `AwAUI.Platform`、`AwAUI.Css`、`AwAUI.Layout`、`AwAUI.Text`、`AwAUI.Unicode`、
  `AwAUI.Diagnostics`、`AwAUI.UI`、`AwAUI.Render`、`AwAUI.Tailwind`
- 应用入口包：`AwAUI.Hosting`（各平台构建器共用的 `AppBuilder<TSelf>`）、`AwAUI.Desktop.App`、
  `AwAUI.Browser.App`、`AwAUI.HarmonyOS.App`（`AwAUI.iOS.App` 与 `AwAUI.Android.App` 见下方移动平台）
- 桌面组合根与平台元包：`AwAUI.Desktop`、`AwAUI.Desktop.Windows`、
  `AwAUI.Desktop.macOS`、`AwAUI.Desktop.Linux`
- 桌面与图形后端：`AwAUI.MacOS`、`AwAUI.Win32`、`AwAUI.X11`、`AwAUI.Headless`、
  `AwAUI.Rhi.Metal`
- 浏览器：`AwAUI.Browser`（`net10.0-browser`）
- 组件与工具：`AwAUI.Controls`、`AwAUI.Controls.DataGrid`、`AwAUI.Mvvm`、
  `AwAUI.Themes.Fluent`、`AwAUI.Shadcn`、`AwAUI.Icons.Lucide`、`AwAUI.Markup`、
  `AwAUI.Generators`
- 开发工具：`AwAUI.DevTools`、`AwAUI.Cli`（.NET 10 / 11 全局工具，命令名 `awaui`）
- 项目模板：`AwAUI.Templates`（打包时 `__AWAUI_VERSION__` 自动替换为当次发布 `Version`，推荐组件库 `__AWAUI_ARC_VERSION__` 取根目录 `Directory.Build.props` 中的 `AwAUIArcVersion`，`AwAUI.Cli` 同步写入程序集元数据；AwA.Arc 升级新版本时更新 `Directory.Build.props` 的 `AwAUIArcVersion` 即可）

移动平台后端单独打包：

- Android（`net10.0-android`）：`AwAUI.Android`、入口包 `AwAUI.Android.App`、`AwAUI.Media.Android`、`AwAUI.WebView.Android`，
  在 ubuntu 打包作业中安装 android workload 后随其余包一起构建；
- iOS（`net10.0-ios`）：`AwAUI.iOS`、入口包 `AwAUI.iOS.App`、`AwAUI.Media.iOS`、`AwAUI.WebView.iOS`，
  只能在 macOS + Xcode 上构建，由独立的 `pack-ios` 作业（自有 macOS runner + ios workload）打包。

这些项目**故意不加入 `AwAUI.slnx`**：否则全解决方案还原会强制所有开发机与 CI 安装移动 workload，
且 `net10.0-ios` 在 Linux/Windows 上连还原都无法完成。发布工作流在枚举 slnx 之外显式追加这些项目。

暂不发布：

- `AwAUI.Markup.Compiler`：源码以链接方式编入 `AwAUI.Markup` 分析器包；
- 除 `AwAUI.Cli`、`AwAUI.Generators` 外的 `src/tools/*`、`tests/*`、`samples/*`。

首次上线 CLI 时，先在 NuGet.org 确认 `AwAUI.Cli` 由官方账号持有，发布稳定版本并从干净目录测试 `dotnet tool update --global AwAUI.Cli --source https://api.nuget.org/v3/index.json` 和 `awaui --version`。通过后再部署官网的 `/install.sh` 和 `/install.ps1`。

## 包元数据

公共元数据在 [`build/Packaging.props`](../build/Packaging.props)：

- 图标：仓库根 `favicon.png` 的 128×128 版本 `build/package-icon.png`；
- README：项目自带 `README.md` 时打包它，否则打包仓库根 `README.md`；
- 符号包：`.snupkg` 与 `.nupkg` 一起推送；
- 仓库地址、项目地址、标签、输出目录 `artifacts/packages`。

本地验证：

```sh
dotnet pack src/AwAUI.Foundation/AwAUI.Foundation.csproj -c Release
unzip -l artifacts/packages/AwAUI.Foundation.0.1.0.nupkg
```

## 待办

当前除 `AwAUI.Icons.Lucide` 外，包没有声明项目许可证（`PackageLicenseExpression` / `PackageLicenseFile`）。
正式发布前应确定仓库许可证并补上，否则 nuget.org 会显示 “License: not specified”。

---

# 发布 IDE 插件至官方市场

工作流：[`ide-tooling.yml`](workflows/ide-tooling.yml)。

发布 GitHub Release 时，工作流会自动构建共享后端（`awaui-lsp` + `awaui-preview` + `net10.0` `AwAUI.HotReload.Agent`），打包 VS Code `.vsix`、Visual Studio `.vsix`、JetBrains Rider `.zip` 与独立 server 压缩包，上传至 GitHub Release，并在对应密钥存在时自动推送至各官方扩展市场。

## 密钥配置（Repository Secrets）

| Secret | 用途 | 备注 |
|---|---|---|
| `VSCE_PAT` | VS Code Marketplace（并作为 Visual Studio Marketplace 的默认回退） | Azure DevOps PAT，需勾选 **Marketplace → Manage / Publish**，且 Publisher 为 `awaui` |
| `VS_MARKETPLACE_PAT` | Visual Studio Marketplace（可选独立 PAT） | 不设置时自动回退使用 `VSCE_PAT` |
| `OVSX_PAT` | Open VSX Registry（Cursor / Windsurf / VSCodium 等） | 可选；未设置时自动跳过 |
| `JETBRAINS_MARKETPLACE_TOKEN` | JetBrains Marketplace（Rider 插件 `com.awaui.rider`） | JetBrains Hub Permanent Token；**首次上架前需先在 [plugins.jetbrains.com/plugin/add](https://plugins.jetbrains.com/plugin/add) 手动提交一次 `.zip`**，后续版本即全自动上传（预发布版自动推送至 `eap` 频道） |

## 触发方式

1. **随版本发布**：创建并发布 GitHub Release（如 `v0.2.3`），所有已配置 Secret 的市场会自动发布。
2. **手动触发**：进入 GitHub Actions → **Package IDE Tooling (VS Code, Visual Studio & Rider)** → **Run workflow**，可选填 `version`，勾选 `publish_vscode`、`publish_vs`、`publish_rider`。
