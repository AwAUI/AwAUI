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
| `OVSX_PAT` | Open VSX Registry（Cursor / Windsurf / VSCodium 等） | 稳定版自动发布时未设置则警告并跳过；手动指定发布时必须配置 |
| `JETBRAINS_MARKETPLACE_TOKEN` | JetBrains Marketplace（Rider 插件 `com.awaui.rider`） | JetBrains Hub Permanent Token；**首次上架前需先在 [plugins.jetbrains.com/plugin/add](https://plugins.jetbrains.com/plugin/add) 手动提交一次 `.zip`**，后续版本即全自动上传（预发布版自动推送至 `eap` 频道） |

## 触发方式

1. **随版本发布**：创建并发布 GitHub Release（如 `v0.2.3`），所有已配置 Secret 的市场会自动发布。
2. **手动触发**：进入 GitHub Actions → **Package IDE Tooling (VS Code, Visual Studio & Rider)** → **Run workflow**，可选填 `version`，按需勾选 `publish_vscode`、`publish_openvsx`、`publish_vs`、`publish_rider`。`publish_vscode` 仅发布到 Microsoft VS Code Marketplace，不再同时触发 Open VSX。

## Open VSX 首次上架与补发（#354）

插件 ID 是 `awaui.vscode-awaui`。Open VSX 的命名空间与 Microsoft Marketplace 的 Publisher 相互独立，不能复用 `VSCE_PAT`。

1. 由维护者按照 [Open VSX 发布指南](https://github.com/eclipse-openvsx/openvsx/wiki/Publishing-Extensions) 登录，关联使用同一 GitHub 用户名的 Eclipse 账号，并阅读、签署 Publisher Agreement。
2. 在 [Access Tokens](https://open-vsx.org/user-settings/tokens) 创建专用令牌。先检查 [awaui 命名空间](https://open-vsx.org/api/awaui)：仅在确认尚不存在且有权代表项目时，使用 `npx --yes ovsx@1.5.1 create-namespace awaui` 创建一次。若已存在，向所有者申请发布权限。创建命名空间不等于获得[已验证所有者标识](https://github.com/eclipse-openvsx/openvsx/wiki/Namespace-Access)。
3. 在可信终端通过环境变量 `OVSX_PAT` 向 CLI 提供令牌，运行 `npx --yes ovsx@1.5.1 verify-pat awaui` 检查权限。在仓库 **Settings → Secrets and variables → Actions** 配置 `OVSX_PAT`，或使用 `gh secret set OVSX_PAT --repo AwAUI/AwAUI` 交互式录入。不要将令牌写进命令参数、日志或 Issue。
4. 新的稳定版 Release 自动发布。首次上架或单独补发时，选择可信的工作流分支，手动运行 `ide-tooling.yml`，仅勾选 `publish_openvsx`。**版本输入只设置版本号，不会检出该版本的源码**；请确认所选提交和版本匹配。发布任务只依赖共享后端与 VS Code 包，使用已验证的 VSIX，不依赖 Rider 或 Visual Studio 发布结果。
5. 检查 [公开插件 API](https://open-vsx.org/api/awaui/vscode-awaui) 的 `version`、`downloadable` 和下载链接，并在目标编辑器中安装验证。CLI 会跳过重复版本，不能覆盖已发布包；修订包请使用新版本号。权限、扫描或上传错误需根据任务日志处理。
