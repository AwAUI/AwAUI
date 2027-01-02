# 版本日志

本文件记录 AwAUI 的已发布版本变更。版本号遵循语义化版本。

## [0.4.4] - 2027-01-02

### 修复

- **WebGL 离屏渲染与混合状态（#367）**：移除 `awaui-webgl.js` 中 `OP_BEGIN_PASS` 与 `OP_SET_PIPELINE` 混合模式分支里误插的 `PIPELINE_TRIANGLE_MESH` 判枝，修复切换到离屏纹理时抛出 `ReferenceError: kind is not defined` 及三角形管线启用混合被跳过的问题，并补充连续画布 ↔ 离屏纹理提交与混合模式回归测试。
- **MenuItem 未勾选状态显示（#364）**：为未勾选的 `MenuItem`（`aria-checked="false"`）通过 `visibility: hidden` 隐藏 `data-indicator="check"` 勾选标记并保留占位对齐，修复 `IsChecked = false` 仍绘制对勾的问题（同时覆盖复选与单选菜单项）。
- **深色模式与 Arc 模板滚动条样式（#365）**：渲染引擎默认经典与覆盖式滚动条在 `scrollbar-color: auto` 时按元素 `color-scheme` / `prefers-color-scheme` 自动切换深浅色配色，透明轨道跳过无意义绘制；Fluent 主题补充 `color-scheme` 声明；`awaui-arc`、`awaui-app` 与 `awaui-cross` 模板的 Arc 样式表接入 `--arc-scrollbar-*` 令牌与暗色 `color-scheme`。

### 性能与移动端优化

- **iOS 与 Metal 120Hz 帧调度**：在共享纹理仍处于在途渲染时通过暂存 blit 避免 `UploadTextureImmediate` 的 CPU-GPU 阻塞等待；妥善处理偶发后台 `MTLCommandBufferErrorNotPermitted` 而不永久降级软件渲染，并在 `TrimMemory` 时排空在途 GPU 工作；修正 `MTLBinaryArchive` 查找/序列化与后台 PSO 预热；合并重复 `CADisplayLink` 回调与排空过期 drawable，接入 `FrameRateVote` 动态刷新率、sRGB 色彩空间、单指/Pencil 合并触控分发及零分配 CoreText 字形路径提取。
- **Android、GLES 与渲染管线**：通过 `MobileDispatchQueue` 分批派发主线程消息、复用 `Java.Lang.Runnable` 并释放临时 JNI 包装减少 ART GC 停顿；按 `IsTouchExplorationEnabled` 门控主动无障碍树同步并支持首帧 `ReportFullyDrawnOnNextPresent`；优化 GLES 流式缓冲上传与 EGL 同步、`DisplayList` 借用复用、纯滚动偏移快速更新、帧模板版本追踪与连续 VSync 时钟锚定。

## [0.4.3] - 2027-01-01

### 新特性

- **Android TV 支持（#361）**：
  - `PlatformSettings` 新增 `DeviceFormFactor`（`Tv` / `Phone` / `Tablet` / `Desktop` 等），Android 端结合 `UiModeManager` 与 Leanback 特性检测 TV 形态，在无触屏/无鼠标的 TV 上上报 `PointerCapability.None`（匹配 `@media (pointer: none)`），并在根元素同步 `data-aw-form-factor`。
  - 跨平台 `FocusManager` 新增 2D 方向键空间焦点导航（默认 `Auto` 在 TV 与无指针设备上自动激活，可通过 `AppBuilder.UseDirectionalFocusNavigation` 显式开关），支持初始焦点、`data-aw-focus-group` 容器焦点记忆、同滚动容器未入屏项优先步进与 `FocusScope` 陷阱隔离；Android 映射 `DPAD_CENTER` / `BUTTON_A` 确认键与 `BUTTON_B` / `Back` 弹层优先关闭，并优化 TV IME 显式唤出。
  - `awaui-android-app`、`awaui-cross` 模板及 `awaui new` CLI 新增 `--android-tv` / `--AndroidTv` 选项（`LEANBACK_LAUNCHER`、矢量 TV Banner 与非必需触屏声明），配套新增 `docs/android-tv.md`。
- **HarmonyOS 平台服务增强（#314、#349）**：系统文件与目录选择器结果完整回传 C# 并区分选中、取消、不支持与失败；支持通过系统应用打开本地文件与目录（含开鸿 PC 目录适配）；接通剪贴板 HTML 读写与清空，按请求号隔离读写回调并在平台销毁时取消排队中的文件选择请求。
- **DevTools 截图胶片灯箱**：Performance 面板截图时间轴支持灯箱放大查看、原始尺寸切换与键盘方向键逐帧步进。

### 修复

- **热重载、实时预览、Android 无障碍与 Win32 媒体路径（#353、#355、#356、#357、#358）**：稳定热重载友元程序集标识、恢复嵌套类型查找并保留属性更新语义；私有类型阻碍补丁时回退重挂预览；编辑器语法与打包校验覆盖 `@inject`；Android 无障碍桥暴露虚拟后代节点并支持子树文本搜索；Win32 两个 Media Foundation 后端正确传递原生 Unicode 文件路径。
- **GPU 设备丢失保护（#348）**：在表面准备、延迟获取及 Metal `BeginCommands` 阶段检测并安全中止设备丢失帧，同时压缩嵌入的 Metal 着色器。
- **缓存帧平移绘制（#352）**：复用缓存帧的命中遍历不再清空屏幕上仍在引用的平移槽位，修复过渡落稳后的 `translate` 回到未变换位置的问题。
- **标记格式化与 Markdown（#360）**：修复 `.awaui` 嵌套 C# 集合的缩进计算；Markdown 上下文菜单使用不变区域设置格式化 CSS，选区快捷键改用物理键位。
- **IDE 打包与 Open VSX 发布（#354、#355）**：隔离 Open VSX 发布流程并校验最终 VSIX 身份、内置 LSP 版本与 `@inject` 诊断。

### 性能与体积优化

- 优化增量 CSS / Tailwind 解析与工具类索引、CSS 过渡/动画路径、行级 GPU 录制及 Metal / GLES 绘制，改进移动端帧调度与高刷基准测试。
- 压缩 Unicode 查找表与 CSS / 主题元数据，进一步缩减 NativeAOT 产物体积。

## [0.4.2] - 2026-12-31

### 修复

- **表单重置（#344）**：`FormContext.Reset()` 取消进行中的校验。即使校验器忽略取消信号，重置前的提交也不会写回旧错误、抢回焦点或触发提交回调。
- **Windows 最大化窗口（#346）**：切换 `ExcludeFromCapture` 时，根据当前显示器的工作区尺寸调整窗口，并确认客户区尺寸确实发生过变化，避免渲染内容向左上方偏移。

### 新特性

- **DevTools 帧慢放与截图（#347）**：在 Performance 面板选择 0.5x、0.25x、0.1x 或 1 FPS，或暂停后逐帧步进。录制前开启 Screenshots，停止后即可在截图时间轴中查看、回放并定位对应的帧耗时。截图默认关闭。
- **Markdown 与 Mermaid**：新增 `AwAUI.Markdown` 和 `AwAUI.Markdown.Mermaid` 包，支持流式 Markdown 与 Mermaid 图表。Shadcn 新增 Markdown、MessageResponse 组件和响应式主题状态 `ShadcnThemeState`。

### 性能与体积优化

- 调整彩色字形位图缓存的并发读取策略，精简布局、样式、场景和渲染内部类型的字符串格式化代码。
- 桌面端极限体积预设下直接向标准错误输出宿主诊断信息，减少 NativeAOT 对 `System.Console` 的依赖。macOS 清理虚拟文件临时目录时直接读取 UTC 修改时间，避免引入本地时区转换代码。

## [0.4.1] - 2026-12-31

### 修复

- **窗口启动闪白**：`AwApp.CreateHost` 和 `AwAppBuilder.CreateHost` 在显示窗口前完成根组件挂载，避免同步绘制时只显示白色背景。macOS Metal 在首次显示前收到尺寸或缩放变化时仍更新视口，但保留首帧请求，等窗口显示时再绘制内容。
- **Windows 无边框窗口缩放（#341）**：恢复通过非客户区鼠标按下和系统缩放命令调整窗口大小的能力。
- **DataGrid / TreeDataGrid（#342、#343）**：按比例分配列宽时为经典垂直滚动条留出空间，避免出现多余的水平滚动条。

### 新特性

- **浏览器与模板（#316）**：浏览器包支持 `net10.0-netwasm`，新增 NetWasm 项目模板和 CLI 交互式创建选项。
- **图形绘制（#324）**：软件渲染和五个 GPU 后端支持 `DrawingContext.DrawVertices`。
- **视频合成（#339）**：新增可选的 `MediaPresentationMode.Composited`，支持将视频帧与应用界面一起绘制；默认仍使用原生覆盖模式。

## [0.4.0] - 2026-12-31

AwAUI 0.4.0 正式版发布。本版本清理并统一了一批早期兼容属性与已弃用入口（详见下方破坏性变更与 [0.3 → 0.4 迁移指南](docs/migration-0.4.md)），带来文件选择/富文本粘贴与拖拽排序、`.awaui` 标记语言增强（`@ref` 组件引用、容器辅助标签、链接文件与祖先 `_Imports.awaui` 自动发现）、IDE F7 视图切换与 Rider 原生格式化、Win32 DirectComposition 透明 WebView2 托管，以及覆盖 macOS/Metal 启动内存与绘制批处理、CSS/Flex 布局、文本、响应式绑定、DataGrid 与 Browser/WebGL 滚动的全栈性能优化。

### 破坏性变更

- Controls 的 `CheckBox`、`ComboBox`、`MaskedTextBox`、`NumericUpDown`、`RadioButton`、`Slider`、`TextBox` 统一使用 `Disabled`。将 `IsEnabled = enabled` 改为 `Disabled = !enabled`；原来同时设置两者时用 `Disabled = disabled || !enabled`。`NumericUpDown.IsReadOnly` 改用 `ReadOnly`，只读状态也阻止键盘调值。
- Shadcn `Calendar` 与 `DatePicker`：`FromDate` / `ToDate` 改用 `MinDate` / `MaxDate`，`IsDateDisabled` 改用 `DisabledDates`（多个条件用 `||` 合并）。仅 `Calendar`：`Month` / `DefaultMonth` 改用 `DisplayDate` / `DefaultDisplayDate`，`MonthChanged` 与 `OnMonthChange` 请合并到 `DisplayDateChanged`，`ShowWeekNumber` 改用 `ShowWeekNumbers`。
- Shadcn `Combobox` 不再转换 `Command` 子组件。请直接传入 `ComboboxItem`、`ComboboxGroup`（`Heading` 改为 `Label`）、`ComboboxSeparator`、`ComboboxEmpty`，移除 `CommandList` 外层。`Combobox.ShowClear` 改用 `Clearable`。`DataTableColumn<T>.Sortable` 改用 `EnableSorting`。
- `TextBox`、`MaskedTextBox` 的 `IsReadOnly` 改用 `ReadOnly`，`TextBox.IsInvalid` 改用 `Invalid`。原先同时设置新旧属性时，请将两个条件用 `||` 合并。`FormFieldState.ValidationMessage` 改用 `Error`。
- Shadcn 的 `TraceLabel`、`TraceItem`、`TraceTrigger`、`TraceContent` 分别改用 `TraceTitle`、`TraceCollapsible`、`TraceCollapsibleTrigger`、`TraceCollapsibleContent`；`TraceContent.ForceMount` 改用 `TraceCollapsibleContent.KeepMounted`。
- `Resource<T>` 和 `AsyncResource<T>` 的 `Refresh()` 改用 `Reload()`。
- 桌面端 `ConfigureHost` 统一使用 `AppHostContext`，移除空子类 `DesktopHostContext`。`UseGpuRenderer(bool preferGpu = true)` 与 `UseAppId(string appId, string? displayName = null, string? iconUri = null)` 分别合并原有重载。普通调用方式不变；引用旧签名的程序集需重新编译，绑定旧签名的方法组请改用 lambda。
- `NodeList.Add` 统一接收 `Node?`，字符串仍隐式转换为文本节点，`null` 仍被忽略。使用命名参数的调用请将 `text:` 改为 `node:`。
- `ElementTreeObserver.OnChildMoved` 只保留三参数版本。重写时请添加 `Element? before`，为 `null` 表示移到末尾。
- 移除 `CSharpEmitOptions.EmitLineDirectives`，请设置 `LineDirectiveMode`：`false` 对应 `None`，`true` 对应 `Classic`（默认）。
- `Element.GetBoundingRect()` 改用 `BoundingRect` 属性。
- `DamageRegion.Merge(rect)` 改用 `Union(rect)`；`AwAUI.Diagnostics.Inspection.SourceLocation.FilePath` 改用 `File`。
- 移除已弃用的 `UsePlatformDetect()`、`UseDefaultTextEngine()`、`AwAppBuilder.Run(Node)` 和 `AwApp.Run(...)`，以及 `Window` 和 `UIRoot` 上的六个平台服务快捷属性。请参阅[迁移表](docs/getting-started.md#10-从旧写法迁移)。
- `HotReloadFeature.LegacyEnvironmentVariableName` 不再公开，请使用 `HotReloadFeature.EnvironmentVariableName`。运行时仍读取旧环境变量 `AwAUI_HOTRELOAD`。

### 新特性

- **`.awaui` 标记语言与组件能力增强（#307、#308、#309、#330）**：
  - 支持在继承自 `Component` 的自定义控件上使用 `@ref` 获取组件实例引用（#330）；
  - 允许 `Node` 辅助方法作为带子节点的标记容器标签使用（#309）；
  - 为 `internal` 等非公开组件保留 code-behind 可访问性与基类声明（#308）；
  - 自动发现链接的 `.awaui` 文件、`AwAUIMarkupSourceDir` 与祖先目录 `_Imports.awaui`（#307），并在文档与 `MarkupCookbook` 中补充示例。
- **文件选择、富文本粘贴与拖拽排序**：统一文件选择、拖放与粘贴校验，新增文件输入控件、递归目录读取、虚拟附件、声明式拖拽源、插入指示反馈与边缘自动滚动（覆盖各支持后端与 `ControlCatalog` 示例）。
- **Win32 WebView2 DirectComposition 与透明背景支持**：在 Win32 / D3D11 下支持通过 DirectComposition 托管 `WebView2` 并正确合成透明背景。
- **IDE 工具链与格式化增强（#311、#323、#335）**：
  - 新增 F7 快捷键在 `.awaui` 标记、生成代码与 code-behind 之间切换，补齐符号映射与行号精确的检查跳转（#323）；
  - JetBrains Rider 插件支持对 `.awaui` 文件执行原生 Reformat Code（#335）；
  - 完善 `awaui format` 参数、目录过滤、LSP 选项与配套文档（#311）。
- **Shadcn 组件库与文档**：扩展 `ShadcnGallery` 组件与 AI 示例、源码查看、搜索导航并统一菜单样式与交互；新增中文教程《使用 CSS 构建原生应用》。

### 性能优化

- **macOS / Metal 启动内存与渲染管线快路径**：新增 `-p:AwAUILowMemory=true` macOS NativeAOT 低内存预设、Metal 纯色计算管线快路径、字形与图集工作集缓存、`ObjCNameCache` 以及启动呈现与帧时钟初始化优化；同步压缩 `ElementBinding` / `ReactiveCell` / `State` 响应式绑定存储与传播开销，优化滚动命中/文本几何缓存、直接 ASCII 重排与单叶 Flex / CSS 声明快路径。
- **Browser / WebGL 滚动与无障碍优化（#338）**：降低滚动与 ARIA 无障碍同步开销，复用平移裁剪遮罩与阴影覆盖，特化 WebGL 常见批次以减少首次绘制停顿。
- **CSS / 布局 / 光栅渲染优化（#312）**：优化兄弟选择器批处理与嵌套暂停/恢复、关系型样式失效、嵌套 ink 边界及 `ComputedStyle.DiffGroups`；小尺寸多段描边优先走 `PathMaskCache`（#312）。
- **`DataGrid` 与 DevTools 性能提升（#317、#332）**：复用行滚动期间通过快速内联样式、缓存单元格属性与命中缓冲区复用大幅削减分配（#317）；选择变更时跳过未变化行重建与单元格重读（#332）；加固 DevTools 多客户端 WebSocket 传输并改为延迟布局追踪。

### 修复与改进

- **Win32 与 macOS 平台修复（#289、#315、#319、#320、#337）**：Win11 `ExtendClientArea` 常规态保留顶部 1px 内边距以兼容 Snap Layouts（#289）；修复跨显示器首次摆放双重 DPI 缩放（#320）、切换 `ExcludeFromCapture` 后客户区几何刷新（#315）以及非打包应用 Toast 通知的 AUMID、生命周期与激活回调（#319）；macOS 通知权限回调块改为持久化存储防止提前回收（#337）。
- **HarmonyOS 平台与媒体修复（#318、#327、#328）**：支持 GLES 有效呈现区域与诊断（#318）；本地媒体改用 `OH_AVPlayer_SetFDSource` 并防止延迟初始化回调回退状态（#327、#328）；修复 IME 线程安全、物理屏幕光标矩形、焦点返回重连以及右键原生文本编辑菜单与 `ContextMenu` 光标保留；可选化 NAPI 分享处理器并暴露 `IShareService.IsSupported`。
- **控件、`DataGrid` 与文本排版修复（#321、#325、#326、#331、#332、#333）**：可变字体将 `FontWeight` 映射至 `wght` 轴并基于有效变体判断伪粗体（#333）；`DataGrid` 保留单元格实时状态与几何（#332）、保持组件表头与列绑定（#331）、支持最后一格按 Tab 移出（#325）并通过 `aria-activedescendant` 与 `RowAriaLabel` 暴露行焦点无障碍信息（#321）；日历与日期选择器保留 `null` 日期（#326）；聚焦元素禁用时清除焦点并停止按键路由。
- **LSP / 标记编译器 / DevTools 修复（#310、#334、#336、#340）**：LSP 跨文件合成 `.cs` 中的 `[State]`/`[Motion]`/`[Computed]` 成员（#340）、组件属性补全限定枚举成员（#334）、共享声明解析并保留链接文件与响应式导航；简写片段支持 `AW4008` 检查并引导带键 `<Fragment>`（#310）；DevTools 样式面板保留已禁用声明以便随时重新勾选（#336）；Rider 本地构建纳入调试器 API。

## [0.3.32] - 2026-12-29

`0.3` 系列的第 32 个补丁版，新增基于 `UseRemoteDevTools()` 通道的 Android / 移动端及远程设备热重载支持，无需 `DOTNET_STARTUP_HOOKS` 即可在非 AOT CoreCLR Debug 构建上热替换 `.awaui`、`.css` 与纯 C# 组件并保留组件状态。

### 新特性

- **Android / 移动端及远程设备热重载（#306）**：
  - **DevTools `HotReload` 协议域与 UI 运行时桥接**：在 `AwAUI.Diagnostics` 新增 `HotReloadInspector` 与 `HotReloadDevToolsDomain`（`HotReload.getStatus`、`applyStylePatch`、`applyComponentPatch`、`notifyMetadataUpdate`），在 `AwAUI.UI` 实现 `ElementHotReloadInspector`（基于可回收 `AssemblyLoadContext` 加载纯 IL + Portable PDB 补丁，受 `RuntimeFeature.IsDynamicCodeSupported` 保护，Release / NativeAOT 下零开销裁剪）；`UseRemoteDevTools()` 默认开启 `UIDevToolsOptions.EnableHotReload`，在非 AOT Debug 进程内自动激活 `HotReloadFeature` 并挂接当前 `UIRoot`。
  - **宿主机远程热重载客户端与独立终端监视模式**：在 `AwAUI.LanguageServer` 新增 `RemoteDevToolsHotReloadClient`（支持 `App.hello` 配对令牌与单连接瞬态 `503` 重试）、`awaui/hotReload/connectRemote` / `disconnectRemote` LSP 能力以及 `awaui-lsp --hot-reload --project <路径> --remote <WS_URL>` 独立文件监视模式。
  - **CLI 与 VS Code 扩展集成**：`awaui dev` 新增 `--remote <WS_URL>` / `--pairing-token <令牌>` 选项并在直接对 Android 项目运行 `awaui dev` 时输出 `adb forward` 引导提示；VS Code 扩展新增 `AwAUI: Connect Remote Hot Reload (Android / Mobile)` 与 `Disconnect Remote Hot Reload` 命令，连接后无需桌面 F5 会话即可在保存 `.awaui` / `.css` / `.cs` 时自动热更新设备界面。

## [0.3.31] - 2026-12-29

`0.3` 系列的第 31 个补丁版，修复无头平台 `HeadlessPlatform` 下 CSS 过渡、动画与定时回调未跟随 `RunFrame()` 虚拟时间推进的问题。

### 修复与改进

- **让 `HeadlessPlatform.RunFrame()` 默认驱动 `UIRoot.Clock`（#305）**：新增平台时钟接口 `IPlatformClock` 与 `UIClock.FromPlatform`，在 `HeadlessPlatform` 实现随 `RunFrame()` 同步推进并按序触发到期回调的确定性时钟（通过 `HeadlessPlatform.Clock`、`GetService<IPlatformClock>()` 与 `HeadlessWindow.GetFeature<IPlatformClock>()` 暴露）；`UIRoot.Clock` 默认优先使用窗口的 `IPlatformClock`（套 `FrameUIClock` 对齐 `ScheduleFrame`），无需手动配置 `ManualUIClock` 即可消除 CSS 过渡与定时器受墙上时钟与机器卡顿影响导致的测试抖动。

## [0.3.30] - 2026-12-29

`0.3` 系列的第 30 个补丁版，新增纯 C# 代码优先组件热重载、拖拽自定义视觉图与锚点支持、OpenType `GPOS`/`GDEF` 变体增量支持、`DataGrid`/`TreeDataGrid`/`ItemsRepeater` 滚动行槽位复用与表头缓存，以及 VS Code `.awaui` 上下文感知注释切换；同时修复了 `ProgressBar` Flex 布局、首次挂载 `DataGrid` 星号列首帧错位、`sealed` 组件 `@inject` 与语言服务 NuGet 传递依赖解析、HarmonyOS `OhBufferHandle` 布局与 release fence 同步、macOS `NSAlert` sheet 生命周期以及文本拖选边缘自动滚动等多项问题。

### 新特性

- **纯 C# 代码优先组件热重载（#300）**：在 `Component.InvokeBuild()` 中接入 `HotReloadRegistry` 热路径钩子（Release / NativeAOT 下零开销裁剪）；`HotPatchCompiler.CompileCSharpPatch`、`HotReloadCoordinator` 与 VS Code 扩展支持对纯 `.cs` `Component` 子类（含块体与表达式体 `Build()`、`this.` 成员重写、`[UnsafeAccessor]` 状态保留、新增字段 `HotReloadBox<T>`、字面量样式覆写与 `#line` Portable PDB）自动编译并热替换，非组件 `.cs` 文件无缝回退 `enc-notify`。
- **拖拽自定义视觉图与锚点 `DragVisual`（#287）**：在 `AwAUI.Platform` 新增 `DragVisual`（`Bitmap Image`、`Point Anchor`）与 3 参 `StartDragAsync` 重载，覆盖 `AwAUI.UI` 应用内覆盖层预览、`AwAUI.MacOS`（`NSImage` + `NSDraggingItem`）、`AwAUI.Win32`（`Win32DragDataObject.SetData`、`IDragSourceHelper::InitializeFromBitmap` 与 `IDropTargetHelper`）及 `AwAUI.Headless`。
- **OpenType `GPOS` / `GDEF` 变体字体增量支持（#195）**：`GdefTable.Parse` 解析 GDEF 1.3 `ItemVariationStore` 并在 `VariationInstance` 缓存区域标量（默认实例零开销），在 `OtApply.ApplyValue`、`OtApply.ReadAnchor`、`TryGetPairAdjustment`、`GdefTable.TryGetLigatureCarets` 与 `TextLayout.TryApplyLigatureCarets` 中完整应用 `VariationIndex`（`deltaFormat == 0x8000`）增量。
- **VS Code `.awaui` 上下文感知注释切换（#280）**：移除导致标记区误插 `//` 的 `lineComment` 配置，新增 `awaui.toggleComment`（`Ctrl+/` / macOS `Cmd+/`），按光标所在区块自动切换标记区 `@* ... *@`、`@code` 区 `// ` 与 `<style>` 区 `/* ... */`。
- **Linux ARM32 Framebuffer Buildroot 冒烟测试与工作流（#281）**：新增 Buildroot ARM32 framebuffer 冒烟测试、回放边界加固与独立路径过滤 CI 工作流。

### 性能优化

- **`DataGrid` / `TreeDataGrid` / `ItemsRepeater` 滚动行槽位复用与表头缓存（#295）**：新增 `VirtualizerSlotPool` 支持带交互/焦点固定索引的 LIFO 槽位复用，为 `DataGrid` / `TreeDataGrid` 增加 `RecycleRows` 与纯纵向滚动表头子树缓存，为 `ItemsRepeater` 增加 `RecycleItems`，避免滚动时逐行新建 DOM 与单元格元素。

### 修复与改进

- **拖选到边缘时自动滚动与坐标/生命周期加固（#284）**：只读文本与输入框在按住指针拖到滚动容器边缘或容器外时，沿拖动方向滚动并继续扩展选区；指针停在边缘时持续滚动，抬起或取消拖选后停止，并加固横纵轴判定、变换坐标与会话清理。
- **修复 `TryRelayoutCleanParent` 未向上传播 `_subtreeNeedsRound` 导致的 `ProgressBar` Flex 布局停滞（#304）**：修正祖先脏标循环起点，避免嵌套 Flex 子树在干净父级重排时漏标。
- **修复布局驱动重建阶段 prop 更新子组件延迟一帧重建（#301）**：在 `UIRoot` 与 `Reconciler` 增加布局重建轮次追踪，确保新建 `DataGrid` 星号列宽度下发到 `DataGridRow` / `DataGridCell` 后在同一帧完成重绘。
- **修复 `sealed` 组件 `@inject` 触发 `CS0628` 与 `.awaui` 语言服务缺失传递包引用（#303）**：`CSharpEmitter` 为 `sealed` 组件生成 `private` `@inject` 属性；`ProjectContext` 补充解析 `obj/project.assets.json` 与依赖变更自动重载，修复 `ObservableObject` 等 NuGet 传递基类接口无法识别的问题。
- **修复 HarmonyOS `OhBufferHandle` 缺失 `Key` 字段与软件路径未等待 release fence（#299、#298）**：按原生 SDK 补齐 `OhBufferHandle.Key` 对齐 64 位内存布局，并在 `OhosSurface.BlitShadowToNativeWindowCore` 写入前通过 `poll` 等待 release fence 就绪。
- **修复 macOS `NSAlert` sheet 回调块、窗口生命周期与取消竞态（#297）**：在 `MacDialogService` 延迟释放 `NSAlert` 与 completion block，并加固窗口关闭、取消与原生回调生命周期。

## [0.3.29] - 2026-12-28

`0.3` 系列的第 29 个补丁版，整理默认项目模板并将 **AwA.Arc**（`AwAUI.Arc`）正式纳入默认模板且设为推荐组件库（新增独立 `awaui-arc` 模板并统一占位符版本管理），优化 DevTools 性能面板与 CSS 域开销，同时集中修复 Win32 / D3D11 窗口与互操作、Android 无障碍、文本 ZWJ 连字、滚动捕获与 NativeAOT `PublishAot` 传播等多项问题。

### 新特性

- **项目模板整理与默认推荐组件库 AwA.Arc（`AwAUI.Templates`、`AwAUI.Cli`）**：
  - 新增独立桌面模板 `awaui-arc`（别名 `awaui-arc-app`），开箱集成 `AwAUI.Arc` + `AwAUI.Tailwind` v4、OKLCH 深浅色与强调色预设切换、`ArcIcons` 与仅 Debug 的 F12 DevTools；
  - 默认桌面模板 `awaui-app` 与跨平台多端模板 `awaui-cross` 的默认组件栈切换为 `arc`（推荐，仍支持 `--ui shadcn` / `--ui fluent`）；
  - 引入统一的 `__AWAUI_ARC_VERSION__` 占位符（由根目录 `Directory.Build.props` 的 `AwAUIArcVersion` 单点维护，打包与 `awaui new` 自动替换），消除模板内硬编码的旧版本；同步修复 `awaui-shadcn` 深色切换改用 `ShadcnTheme.SetDark` 以及 `awaui-android-app` / `awaui-ios-app` 最低版本参数替换冲突隐患。

### 性能优化

- **DevTools 性能面板与 CSS 域按需启用及零逐帧分配（#291）**：`InspectorModel` 延迟启用 `Css` 域，仅在样式检查需要时开启；对高频性能指标 UI 重建增加节流，并消除 `PerfDevToolsDomain` 与面板刷新中的逐帧托管分配。

### 修复与改进

- **修复 D3D11 共享纹理 `_TYPELESS` SRV 视图与跨线程互操作锁（#290）**：`D3D11Device` 为 `_TYPELESS` DXGI 格式的共享纹理自动映射兼容的着色器资源视图格式，并在外部纹理互操作路径启用 `ID3D10Multithread` 线程安全保护。
- **修复 Win32 无边框窗口顶部缩放边缘覆盖标题栏按钮命中测试（#289）**：`Win32WindowChromeLogic` 在顶部调整大小热区优先保留最小化 / 最大化 / 关闭等标题栏按钮的命中测试，避免鼠标靠近顶边时无法点击窗口按钮。
- **修复 Win32 / D3D11 最大化 DPI 缝隙、`ExcludeFromCapture` 交换链重建、IME 恢复与多窗口在途帧预算（#229、#296、#285、#291）**：修正无边框最大化窗口跨 DPI 时的边缘缝隙；切换 `ExcludeFromCapture` 后按需重建交换链避免残留；修复失焦 / 重聚焦后的 Win32 IME 恢复逻辑；为多窗口 D3D11 场景补齐在途帧预算与生命周期同步。
- **对齐 `Win32ComObject` 原生生命周期与 COM 引用计数（#294）**：修正 Win32 拖放对象（`Win32DragDataObject`、`Win32DropTarget`、`Win32FormatEnumerator`）的 COM `AddRef`/`Release` 与托管 `GCHandle` 生命周期一致性，避免外部持有 COM 指针期间提前回收。
- **修复 Android 宿主 `SurfaceView` 无障碍聚焦干扰与表现层子节点重复（#293、#292）**：隐藏宿主 `SurfaceView` 的默认无障碍焦点并修复 `AccessibilityTree` 中表现层（presentational）子节点的重复暴露。
- **限定 NativeAOT `PublishAot` 开关作用范围并拦截全局 `PublishAot` 传播（#288）**：将模板与 `AwAUI.Desktop.props` 中的 `-p:NativeAot=true` → `PublishAot=true` 映射严格限定在桌面头项目内，防止传播到 Browser / 移动端 / `netstandard2.0` 源生成器项目触发 `NETSDK1207`。
- **修复 OpenType 整形误隐藏或跳过已替换的默认可忽略 ZWJ 字形（#283）**：`OtApply` 与 `GlyphBuffer` 不再将已通过 GSUB 替换产出的 ZWJ 相关字形误判为可忽略空白而跳过。
- **修复模态层拦截指针事件时丢失滚动捕获元素（#282）**：`InputManager`、`ScrollManager` 与 `TextSelection` 在模态指针拦截期间保留当前滚动捕获状态，避免关闭或经过模态层后滚动与文本选区状态异常。

## [0.3.28] - 2026-12-28

`0.3` 系列的第 28 个补丁版，修复非中文操作系统下中文字体回退顺序未尊重 CSS 显式字体列表以及系统回退语言缓存未随 `CultureInfo.CurrentUICulture` 动态更新导致的中文混排字号与字形不一致问题。

### 修复与改进

- **修复字体回退忽略 CSS 显式声明的系统字体家族问题**：`FontCollection.Fallback` 在进入平台默认回退（`SystemFallback`）之前，优先遍历调用方 `font-family` 列表中的非通用字体族并通过系统字体提供器按需解析与注册（如 `PingFang SC`、`Microsoft YaHei UI`、`Noto Sans CJK SC`），避免英文系统下中文字形越过显式 CJK 字体直接命中日文或杂项回退字体。
- **修复 `TextParagraph` 静态缓存 `CurrentUICulture` 导致运行期切换语言不生效的问题**：`TextParagraph` 改为动态读取 `CultureInfo.CurrentUICulture` 以决定系统字体回退脚本提示，不再在类型首次初始化时永久锁定启动期区域设置。

## [0.3.27] - 2026-12-27

`0.3` 系列的第 27 个补丁版，新增触屏与触控板横纵双向越界回弹（含平台原生风格默认策略与按容器覆盖），带来稳态帧编译模板、动态文本槽零重录快路径、高频内联样式零词法器解析以及 macOS 冷启动并行预热四项性能优化；同时修复 macOS 关闭窗口后原生窗口与 Metal IOSurface 泄漏，以及 CSS 变换祖先内滚动条点击翻页与拖动偏移问题。

### 新特性

- **触屏与触控板横纵双向越界回弹、平台默认策略与按容器覆盖（PR #272）**：新增应用级 `AppBuilder<TSelf>.UseScrollPhysics(...)`、容器级 `ScrollController.Physics`（支持 `Overpan` / `Elastic` / `Stretch` / `None` 及 `null` 恢复继承）与按设备配置（`RenderPipeline.TouchScrollPhysics` / `TrackpadScrollPhysics`）；为各平台提供原生风格默认策略（Windows / Linux X11、Wayland、GTK、fbdev 默认 `Overpan`，macOS / iOS / HarmonyOS 默认 `Elastic`，Android 默认 `Stretch`），区分 Win32 DirectManipulation 接触与惯性、XInput2 / GTK 触控板识别及 Wayland `wl_pointer.frame` 横纵合并相位，并同步加固视口缩放渐近线、拉伸层合成/损伤映射、解绑状态清理与 X11/GTK 边界防护。

### 性能优化

- **稳态帧编译模板（`FrameRecorder.Template`）**：同一份不可变根 `DisplayList` 连续多帧仅合成槽矩阵与动态文本字形发生变化时，首帧录制静态实例段与动态槽位步骤，后续帧以单次内存拷贝复用静态 GPU 实例并原地刷新动态槽位与字形，跳过 `DisplayList` 递归解释与样式/裁剪重复求值，任意条件变化时无损回退标准路径。
- **动态文本槽零重录快路径（`DrawLiveTextSlot` / `LiveTextSlotData` / `TextLayout.LiveText`）**：在 `RenderPipeline.VisualSlots` 纯合成旁路快路径中纳入单行定宽动态文本槽，高频更新文本时跳过 Style / Layout / Paint 重录与整页命中表重建，按 O(K) 原地更新字形与损伤区域；文本换行、溢出或尺寸变化时自动回退标准管线。
- **内联 CSS 零词法器快路径与样式/布局热路径优化**：`CssInlineStyle.Parse` 对 1–4 条常见定位/尺寸/不透明度声明直接从 `ReadOnlySpan<char>` 解析，跳过 `CssTokenizer` 与临时容器分配；同步优化 `StyleEngine`、`LayoutEngine` 与 `RenderPipeline` 热路径。
- **macOS 冷启动并行预热与 Metal 着色器部署目标**：`AwAppBuilder` 在启动期将 macOS Metal 设备与核心 2D PSO 预热、`DefaultStyleSheet` / `FluentTheme` 样式表解析以及系统 UI 字体匹配拆分为后台并行任务与窗口创建重叠，缩短冷启动至首帧耗时；`build/compile-metal-shaders.py` 为 macOS Metal 3.0 / 2.0 预编译字节码显式指定 `-mmacosx-version-min` 部署目标。

### 修复与改进

- **修复 macOS 关闭窗口后泄漏 `NSWindow`、`AwAUIView`、delegate 及 `CAMetalLayer` / IOSurface（#277）**：在 `MacWindow.OnWillClose()` 中捕获原生句柄并经主线程 dispatcher（`MacWindowChromeLogic.ScheduleDeferredRelease` + autorelease pool）推迟到下一轮事件循环释放；补齐 `_nativeViewHost?.DisposeAll()`，在禁动画 `CATransaction` 内摘除 `_metalLayer` 并解除 `firstResponder`、拖拽注册、子视图及 `glassEffectView` / `window` 内容视图引用，同时为 `ClientSize`、`RenderScale`、`SetClientSize`、`SetTitle` 补齐关闭后访问守卫。
- **修复 CSS 变换祖先内滚动条点击翻页锁死与拖动偏移（#279）**：`HitsEntry` 与 `ScrollbarHit.LocalPoint` 透出经 `PassesSpaces` 逆变换后的元素未变换局部坐标，`TryScrollbarDown`（含覆盖式滚动条回退）、`DragThumb` 与 `UpdateHover` 统一在元素布局坐标系中完成翻页方向判断、滑块命中与拖动换算，并补齐空轨道与空滑块尺寸守卫。

## [0.3.26] - 2026-12-27

`0.3` 系列的第 26 个补丁版，新增 Android / iOS 原生持久化 `Platform.Preferences` 与 `Platform.SecureStorage`、WebView 创建前窗口与运行时可用性预检、可配置的滚轮平滑滚动时长与缓动、跨平台窗口防录屏能力 `ExcludeFromCapture` 以及 CSS / Tailwind 扫描与索引性能优化；同时修复 `AwAUI.UI` 未随包分发 `AwAUI.Generators` 导致手写 C# 组件子树冻结、Shadcn `Command` / `Combobox` 父级重渲染丢失活动项、Linux X11 开启 XInput2 时拖拽启动即返回 `None`，以及 macOS 上被消费按键仍投递字符等问题。

### 新特性

- **Android 与 iOS 原生持久化 `Platform.Preferences` 与 `Platform.SecureStorage`（#267、#265）**：为 `AndroidPlatform`（`SharedPreferences` + Android KeyStore AES-256-GCM 加密存储，密钥永久失效时自动重建密钥重试恢复）与 `IosPlatform`（`NSUserDefaults` + Keychain `SecRecord` 并发安全存取）注册原生实现，不再回退到进程内存实现或未支持占位实现，并统一键校验与严格 UTF-8 编码约束。
- **WebView 创建前窗口与运行时可用性预检（#269）**：新增 `WebViewRegistry.CheckAvailability` 与 `WebViewController.CheckAvailability`（支持 `WindowImpl`、`Window`、`UIHost`、`UIRoot`）及三态结果 `WebViewAvailabilityResult`（`Available` / `Unavailable` 附结构化 `WebViewFailureReason` / `Indeterminate`）；沿用显式后端 → 窗口特性 → 默认后端解析顺序，在不创建实例、不发起导航、不触发运行时下载的前提下探测目标窗口与系统浏览器运行时，覆盖 Win32、macOS、Linux、Android、iOS、Browser、HarmonyOS 与 Headless。
- **可配置的滚轮平滑滚动时长与缓动（#273）**：解封 `DesktopPhysics` 并在 `ScrollPhysics` 暴露 `GetWheelAnimation` / `GetPreciseWheelAnimation` 虚方法与 `ScrollAnimation.DefaultWheel`；在 `ScrollController` 与 `RenderPipeline` 新增 `WheelAnimation` / `PreciseWheelAnimation` 配置（容器级优先于窗口级），`SmoothScrolling == false` 与带相位触控板滚动行为保持不变。
- **窗口防录屏 / 截屏能力 `ExcludeFromCapture`（#274）**：新增 `WindowCapabilities.ExcludeFromCapture`、`WindowOptions.ExcludeFromCapture`、`WindowImpl.ExcludeFromCapture` / `SetExcludeFromCapture(bool)` 与 `Window.ExcludeFromCapture`，支持显示前配置及运行期动态切换，覆盖 Win32（Win10 2004+ `WDA_EXCLUDEFROMCAPTURE`）、macOS（`NSWindow.sharingType`）与 Headless。

### 性能优化

- **CSS 祖先属性布隆过滤与 CSS / Tailwind 扫描索引优化**：为 `AncestorBloomFilter` 增加祖先属性哈希过滤与 `SelectorIndex` 候选剪枝，并优化 `CssParser`、`CssTokenizer`、`CandidateScanner`、`CandidateCompiler` 与 `TailwindCompiler` 的扫描与索引热路径。

### 修复与改进

- **`AwAUI.UI` 随包分发 `AwAUI.Generators` 并新增 `AW1016` 诊断（#275）**：`AwAUI.UI` 随包内置 `AwAUI.Generators` 分析器及 `buildTransitive/AwAUI.UI.targets`（支持去重、含空格/括号路径、IDE 设计时发现与 `AwAUIEnableGenerators` 开关），确保仅引用 `AwAUI.Desktop.App` / `AwAUI.UI` 时手写 C# `partial class : Component` 自动生成 `PropsEqual` / `AdoptProps` 胶水；新增开发期 AOT/裁剪安全的运行时防线 `MissingPropsGlueDetector`，当组件漏写 props 胶水时向诊断管道发出 `AW1016` 警告。
- **修复 Shadcn `Command` / `Combobox` 父级重渲染后丢失活动项与回车失效（#271）**：稳定 `CommandItem` / `ComboboxItem` 与分隔线标识以跨父级重渲染保持活动项与 `↑/↓`、`Enter` 交互；引入上下文树版本（`CommandTreeRevision` / `ComboboxTreeRevision`）保证 `Query` 不变时动态增删条目或切换 `ShouldFilter` 仍能及时刷新空态与分隔线，关闭态不再额外订阅 `Query`。
- **修复 Linux X11 开启 XInput2 时 `StartDragAsync` 抓取失败直接返回 `None`（#276）**：启用 XI2 时 `X11DragSource` / `X11DragSourceSession` 改用 `XIGrabDevice` / `XIUngrabDevice` 沿用按下时的主指针抓取（保留 `AWAUI_X11_XI2=0` 核心路径），并完善 `XIGrabInvalidTime` 重试、`Esc` 取消消费、窗口隐藏/销毁与 XI2 设备热插拔清理。
- **修复 macOS 上被消费按键仍投递字符的问题**：`IWindowEvents` 新增带默认实现的 `OnKeyHandled(in RawKeyEvent)`，`MacWindow` 在按键已被框架消费（如调用 `PreventDefault` 或被模态/DevTools 截获）时不再继续把该键产生的字符作为文本提交（例如终端消费 `Option+A` 后不再注入 `å`）。

## [0.3.25] - 2026-12-27

`0.3` 系列的第 25 个补丁版，新增 Linux 无桌面环境 `fbdev` 全屏后端与窗口显示后动态切换 `Window.Content` 能力，带来 Metal 统一内存采样纹理直写、X11 主循环 GLib 单次 `poll` 合并与 Win32 / Linux `PostWebMessage` 零分配直投三项性能优化；同时修复密码框跨平台无障碍脱敏、`DataGrid` NativeAOT 裁剪警告、GPU 折线抗锯齿接头变粗、Browser 键盘无障碍聚焦、Linux WebKitGTK 自定义协议流生命周期以及 Win32 裸 Alt 触发隐藏菜单循环等问题。

### 新特性

- **Linux 无桌面环境 `fbdev` 全屏后端（#221，PR #256）**：新增 `AwAUI.Framebuffer` 后端，设置 `AWAUI_LINUX_BACKEND=fbdev` 或 `framebuffer` 后无需 X11 / Wayland 即可通过 `/dev/fb*` 软件渲染全屏显示；支持 32bpp `BGRA8888` / `XRGB8888` `Buffer.MemoryCopy` 直拷快路径与 `RGB565` 等像素布局、可选 VSync 等待、evdev 相对鼠标与软光标、Legacy / Type B 单指触摸、`SYN_DROPPED` 重同步与热插拔重探测，默认桌面后端选择保持不变。
- **支持 `Window.Show()` / `Hide()` 后切换 `Window.Content` 与 `UIHost.Unmount()`（#237）**：允许窗口在显示或隐藏后重新赋值 `Window.Content`（含赋 `null` 卸载），新增 `UIHost.Unmount()` 并将帧内挂载 / 卸载操作延迟到当前帧结束后执行，避免渲染期间同步销毁活动节点树。

### 性能优化

- **Metal 统一内存采样纹理直写上传（PR #260）**：在 Apple Silicon 等统一内存设备上为 `MaskAtlas`、`GradientLuts`、`ImageTextures` 等采样纹理启用 `MTLStorageModeShared` 与 `GpuCommandList.UploadTextureImmediate`，绕过临时 staging buffer 与 blit 拷贝；内置命令列表内 `_gpuUsedTextures` 冒险回退、单调提交序号在途追踪、`MaskAtlas` 在途纹理退休机制及 `AWAUI_METAL_SHARED_UPLOAD=0` 回退开关。
- **X11 主循环合并 GLib 默认主上下文单次 `poll`（#258）**：在 `AwAUI.X11` 新增 `X11PollSource` 抽象基类与 `X11PollCoordinator`，将 Linux WebKitGTK 的 GLib 主上下文文件描述符与超时合并进 X11 主循环单次 `poll`，替代原先 12ms 定时轮询，消除空闲唤醒与交互延迟。
- **Win32 / Linux `PostWebMessage` 零分配无回调直投（#259）**：`WebViewBridgeProtocol` 新增单趟转义写入 `TryWriteDispatchCall` / `WriteDispatchCall`，Win32（WebView2 `ExecuteScript(..., IntPtr.Zero)`）与 Linux（WebKitGTK `callback = NULL`）单向消息直接投递脚本，消除每条消息的 `TaskCompletionSource`、回调追踪字典与托管字符串分配。

### 修复与改进

- **跨平台密码框无障碍值脱敏与密码状态暴露（#264）**：`AccessibilityTree` 对密码输入框脱敏为等长掩码圆点并暴露 `"password"` 状态；同步适配 Win32（`IsPassword`）、macOS（`AXSecureTextField`）、Linux AT-SPI2（`PasswordText`）、Android / HarmonyOS 与 Browser 无障碍代理（密码代理不再开启 `contenteditable`，避免掩码回写覆盖密码）。
- **消除 `AwAUI.Controls.DataGrid` 的 NativeAOT 裁剪警告（#263）**：将反射绑定隔离至 `ReflectionBindingAccessor` 并显式标注 `[RequiresUnreferencedCode]`，改为手动 `AdoptProps` 并修复受控 `SelectedItem` 重建保留，重新启用 `IsAotCompatible` 与 `IsTrimmable`，纯委托列在 NativeAOT 发布下零裁剪警告。
- **修复 GPU `DrawPolyline` 抗锯齿圆帽接头叠色与变粗（#257）**：`FrameRecorder` 对折线先做共线点折叠，并将抗锯齿多段圆帽折线改为通过 `R8Unorm` 掩码配合 `GpuBlendState.Max`（含 Metal `CapsuleRun` 路径）合并覆盖度后再整体着色，消除线段接头半透明过曝与变粗。
- **修复 Browser 宿主无障碍键盘聚焦与 IME 代理暴露（#261）**：Browser 无障碍代理改为 roving `tabindex="0"` 管理、`Tab` 键转发回 `OnKey`，并移除隐藏 IME `<textarea>` 的 `aria-hidden="true"`。
- **修复 Linux WebKitGTK 自定义协议请求正文引用泄漏与取消流式响应竞态（#251）**：移除对 `webkit_uri_scheme_request_get_http_body` 的多余 `g_object_ref`，在构造期缓存流长度并通过 `CancellationToken.UnsafeRegister` 解耦取消时的托管流释放，补齐读取重入保护与异常兜底。
- **修复 Win32 无原生菜单栏时单按 Alt 触发 `SC_KEYMENU` 阻塞（#262）**：在无原生菜单栏的窗口上拦截 `WM_SYSCOMMAND` 中裸 Alt 触发的 `SC_KEYMENU`（`lParam == 0`），避免窗口进入隐藏系统菜单循环导致后续按键失焦。

## [0.3.24] - 2026-12-26

`0.3` 系列的第 24 个补丁版，完成 WebView 自定义协议第二阶段（多值头、请求正文与有限长度流式响应），新增纯 C# `[AwAuiPreview]` 跨 IDE 实时预览、`dotnet new` / Visual Studio 添加新项模板，以及可选 UI 线程 `SynchronizationContext`、`[AlwaysRebuild]`/`[PropIgnore]` 等一批生产 DX 特性；同时修复 `DrawingSurface` 越界绘制局部重绘拖影、Android 无障碍视口外零尺寸节点、`overflow: hidden` 焦点误滚动及 iOS 文本输入同步与长按误触发问题。

### 新特性

- **WebView 自定义协议多值头、请求正文与有限长度流式响应（#251 第二阶段）**：`WebResourceRequest` 新增 `GetHeaderValues(string)`（大小写不敏感且保留同名多值顺序）、`Content`（`Stream?`）与 `ContentLength`（`long?`）；`WebResourceResponse` 新增 `AppendHeader(string, string)`、`ContentLength` 与 `FromStream(Stream, long, ...)`，并新增 `WebViewCapabilities.CustomSchemeRequestBody` 与 `CustomSchemeStreamingResponse` 能力位。覆盖 Win32（WebView2 `get_Content` 与托管 COM `IStream` 按需流式读取）、macOS / iOS（`HTTPBody`/`HTTPBodyStream` 与背压分块转发）、Linux（WebKitGTK `GInputStream` 与动态符号检测）、Android / HarmonyOS / Headless，并完善请求取消与迟到响应自动单次释放。
- **纯 C# `[AwAuiPreview]` 跨 IDE 实时预览（#202）**：在 `AwAUI.LanguageServer`、VS Code、Visual Studio 与 JetBrains Rider 中全面支持纯 `.cs` 文件里标注 `[AwAuiPreview]` 的组件与静态工厂方法实时可视化预览与热更新。
- **`dotnet new` 与 Visual Studio「添加新项」模板（#201）**：新增 `awaui-component`、`awaui-page`、`awaui-cscomponent` 三类项模板，同时集成到 `AwAUI.Templates`（`dotnet new` / `awaui new`）与 Visual Studio 扩展「添加新项」对话框。
- **可选 UI 线程 `SynchronizationContext`（#237）**：在 `AwAUI.Foundation` 新增 `DispatcherSynchronizationContext`，并在 `UIHost` 与 `AppBuilder` 提供按需启用开关，使事件处理器与 MVVM 中的 `async`/`await` 可安全恢复到 UI 线程执行，默认行为保持不变。
- **`AwAUI.Generators` 的 `[AlwaysRebuild]` 与 `[PropIgnore]` 特性（#237）**：支持在组件类或属性/字段上标注 `[AlwaysRebuild]` 与 `[PropIgnore]`，由源码生成器与 `.awaui` 编译器生成对应的 `PropsEqual` 逻辑，避免可变 ViewModel 属性被引用相等比较跳过重建。
- **内容哈希 `ImageSource.FromBytes(ReadOnlySpan<byte>)` 与 `HeadlessWindow` Classic 滚动条预设（#237）**：新增自动按内容哈希生成缓存键的 `ImageSource.FromBytes(ReadOnlySpan<byte>)` 重载，以及 `HeadlessWindowOptions` 的 Windows Classic（8px 滚动条槽）预设，便于在无头测试中捕获桌面布局回归。

### 修复与改进

- **修复 `DrawingSurface(ClipToBounds = false)` 越界绘制在 `PartialRaster` 下的残影并修正 CSS `box-shadow` 脏区外扩（#254）**：将 `RenderPipeline.OwnInk` 与 `InlineDecorations` 中外阴影的模糊外扩半径对齐 `ShadowRasterizer` 的 `ceil(1.5 * blur) + 1`；新增 `DrawingSurface.PaintOverflow`（`Thickness`）显式溢出边距声明，以及零分配 `DrawingContext.BeginBoundsCapture()`/`EndBoundsCapture()` 自动包围盒捕获，使未裁剪自绘表面的越界投影与绘制内容在局部重绘移动或隐藏时不再残留拖影，且不影响 `ClipToBounds = true` 的缓存路径。
- **修复 Android 及跨平台无障碍树中视口外/折叠节点保持可聚焦与可点击（#204）**：`AccessibilityTree.Visibility` 在单次遍历中同时计算裁剪后 `VisibleBounds` 与可达性 `IsOffscreen`（未布局新元素按离屏处理）；`AccessibilityTree.Build` 剥离不可达/离屏节点的交互动作，同时为可滚动溢出容器暴露 `ScrollForward` / `ScrollBackward` 动作；Android / iOS / HarmonyOS / Win32 / Linux 无障碍桥接据此对折叠/零尺寸及视口外节点报告 `VisibleToUser = false`、`Focusable = false`、`Clickable = false`（消除 Android `[0,0][0,0]` 可聚焦/可点击项）并保留 `ActionShowOnScreen`。
- **修复 `FocusManager.RevealFocused` 误滚动 `overflow: hidden` 容器（#237）**：焦点自动揭示（`ScrollManager.ProcessReveals`）改为仅滚动具备 `UserScrollX` / `UserScrollY` 的轴，聚焦 `overflow: hidden` 表格单元格内按钮不再触发意外横向偏移；显式调用 `ScrollController.ScrollIntoView` / `ScrollTo` 仍保留 CSS 可编程滚动语义。
- **改进 iOS / Mobile 文本输入同步、IME 退格、单行回车提交与长按命中过滤**：存在活动 IME 组合时退格直接缩短预编辑文本而不强行提交；单行输入框软键盘回车/搜索/发送先提交活动组合再派发 `Enter` 触发 `OnSubmit`；修正 `positionFromPosition:offset:` 的 UTF-16 码元逆运算，按状态指纹去重 `UITextInputDelegate` 通知，并过滤远离当前聚焦输入框的长按选词误触发。

## [0.3.23] - 2026-12-25

`0.3` 系列的第 23 个补丁版，新增跨平台开机自启服务、`Window.Icon`、启动期字体注册、图表自定义格式化与点击事件、WebView 自定义协议请求头和 100 个常用 Lucide 图标，修复韩文输入法吞字符、混合 BiDi 光标死循环与 Windows 裸 Emoji 单色回退问题，并带来一批 GPU、软件光栅与局部呈现性能优化。

### 新特性

- **跨平台开机自启服务 `Platform.AutoStart`（#215）**：新增 `AutoStartService`、`AutoStartOptions` 与 `DesktopAutoStartService`（NativeAOT 安全、零外部依赖），支持 Windows `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 注册表、macOS `~/Library/LaunchAgents/<appId>.plist` 与 Linux `$XDG_CONFIG_HOME/autostart/<appId>.desktop`；`HeadlessPlatform.AutoStart` 提供基于 `MemoryAutoStartService` 的测试替身，非桌面平台返回 `IsSupported == false` 的占位实现。
- **窗口与任务栏图标属性 `Window.Icon`（#230）**：在 `AwAUI.UI.Window` 暴露 `Icon` 属性，并在 `WindowImpl` 新增运行期 `SetIcon(Bitmap?)`（传 `null` 恢复平台默认），覆盖 Win32（`WM_SETICON`）、macOS（`setMiniwindowImage:` / `setApplicationIconImage:`）、X11（`_NET_WM_ICON`）、Wayland（`xdg_toplevel_icon_v1`）与 Headless，显示前后均可设置与更新。
- **首帧前自定义字体注册与单参 `Register` 重载（#217）**：`AppBuilder<TSelf>` 新增 `UseFont(FontSource, setAsDefaultSans)`、`UseFontFile(path, setAsDefaultSans)` 与 `UseEmbeddedFont(assembly, resourceName, setAsDefaultSans)`，`setAsDefaultSans: true` 时在首帧布局前将其映射为默认 `sans-serif` / `system-ui` 族且保留系统字体回退；`FontManager` 补齐单参重载 `Register(FontSource)`。
- **图表自定义格式化与点击事件（#214）**：`AwAUI.Charts.ChartBase` 新增 `YAxisLabelFormatter`、`TooltipFormatter` 与 `ItemClicked`，覆盖柱状图、折线图、饼图、散点图、流式折线图与 K 线图，支持动态单位格式化及指针点击 / 键盘回车与空格下钻交互。
- **WebView 自定义协议请求头（#251 第一阶段）**：Win32（WebView2）、Linux（WebKitGTK 2.36+ / WebKit 6.0 / WPE）、macOS / iOS（WKWebView）与 Android 在自定义协议拦截时将原生请求头填充到 `WebResourceRequest.Headers`（统一大小写不敏感，便于处理 `Range`、`If-None-Match` 等），并新增 `WebViewCapabilities.CustomSchemeRequestHeaders` 能力位。
- **扩充 `AwAUI.Icons.Lucide` 内置图标集（#212）**：从官方 Lucide `1.56.0` 新增 100 个高频桌面与仪表盘图标，扩展至 133 个独立图标 + 8 个常用别名（共 141 个静态属性，含 `ArrowUp`、`Download`、`Upload`、`Trash`/`Trash2`、`Globe`、`Shield`、`FileText`、`SlidersHorizontal`/`Sliders`、`ExternalLink`、`Activity`、`Funnel`/`Filter`、`Save`、`CircleQuestionMark`/`HelpCircle` 等），并在包 `README.md` 列出完整清单。

### 修复与改进

- **修复 Windows 上韩文输入法组合期间输入 ASCII 字符被吞（#246）**：用按结果串逐码元匹配的 `ImeCharFilter` 替换原先覆盖到 `WM_KEYUP` 的全局 `_ignoreWmChar` 标记，不再丢弃在韩文组合期间按下数字、反引号、引号等触发提交的字符，同时继续抑制 IMM32 可能重复投递的同名 `WM_CHAR`。
- **修复混合 BiDi 文本行尾按右键死循环（#247，PR #249）**：`TextLayout.MoveVisual` 在到达行视觉边缘且无相邻行时改为停在当前视觉边缘，跨行时落到目标行的对应视觉边缘，并修正软换行接 RTL 行时的上游亲和性折叠。
- **修复 Windows DirectWrite 回退下 `< U+1F000` 的裸 `Emoji_Presentation=Yes` 渲染成单色（#248，PR #250）**：按 UTS #51 对裸默认彩色 Emoji（如 ⭐ `U+2B50`、⭕ `U+2B55`）与肤色修饰序列默认选用彩色字体，在原生回退返回单色字体（如 `Segoe UI Symbol`）时改走彩色 Emoji 族，显式 `U+FE0E` 仍强制单色。
- **消除 `State<T>(null)` 构造歧义与 `.awaui` 重复 `using` 警告（#211）**：为 `State<T>(T)` 构造函数添加 `[OverloadResolutionPriority(1)]` 解决 `CS0121`；`CSharpEmitter` 与 `MarkupSourceGenerator` 将 `DefaultUsings` 预填进去重集合，避免 `_Imports.awaui` 或组件内 `@using` 与默认导入重叠时触发 `CS0105`。
- **同步文档与调试诊断改进（#213）**：补充 `ShadcnTheme.SetDark(Root, dark)` 对 Portal 浮层生效、`IAppearancePreference.PrefersDarkChanged` 与 `DesktopApplicationLifetime.Shutdown` 文档；`UseSingleInstance` 副实例转发参数退出时向 `stderr` 输出一行提示；`UIHost.CurrentDebugTheme`（`awaui debug metrics` 的 `theme` 字段）优先反映根元素 `data-aw-theme` 覆写。
- **GPU、软件光栅与窗口局部呈现性能优化**：GPU（Metal / D3D11 / `FrameRecorder`）新增解析平头/方头线帽（`SupportsSegmentCapQuad`）与紧凑胶囊线段实例流（`SupportsCapsuleRuns`）；NativeAOT x64 默认启用 `IlcInstructionSet=x86-64-v3` 释放 256-bit SIMD 光栅吞吐，并优化软件光栅、滤镜、文字/图片光栅化、`DisplayList`、UI 绘制热路径及 macOS / Win32 局部呈现路径。

## [0.3.22] - 2026-12-25

`0.3` 系列的第 22 个补丁版，修复 Windows 10 上扩展标题栏的窗口多出一条原生标题栏的问题。

### 修复与改进

- **修复 Windows 10 上扩展标题栏的窗口上方多出一条原生标题栏（#206）**：`ExtendClientArea` 窗口上方会显示系统的标题栏和最小化 / 最大化 / 关闭按钮，点击却会穿透到后面的窗口。Windows Server 2016 等 Windows 11 之前的系统同样受影响。修复后，这些系统上窗口顶边不再显示 1 像素的系统边线。

## [0.3.21] - 2026-12-25

`0.3` 系列的第 21 个补丁版，修复 Windows 10 上无边框窗口与任务栏的配合问题。

### 修复与改进

- **修复 Windows 10 上点击任务栏图标无法最小化无边框窗口**：0.3.15 的修复只在 Windows 11 上有效。窗口最小化后，系统菜单里的「还原」也不再被误置灰。（AIDotNet/Octopus#483）

## [0.3.20] - 2026-12-24

`0.3` 系列的第 20 个补丁版，消除 Windows 上第一次显示模糊效果时的卡顿，并减少切换页面时的内存分配。

### 修复与改进

- **Windows 上第一次出现模糊效果时不再卡顿**：Direct3D 11 后端原先在第一次绘制模糊（`filter`、`backdrop-filter` 等）时才创建所需的着色器，随后的呈现要等驱动编译完成，在 NVIDIA 显卡上约 30 毫秒。现在窗口显示首帧之后就在后台创建，不影响启动速度。
- **减少切换页面时的内存分配**：`Popover`、`Dialog` 等浮层的内容、标题与描述 id 改为第一次用到时才生成，从未打开的浮层不再分配；重新录制不含图层的绘制内容时，也不再分配临时集合。

## [0.3.19] - 2026-12-24

`0.3` 系列的第 19 个补丁版，代码与 0.3.18 相同，用于补发 NuGet 包。0.3.17 与 0.3.18 因 iOS 打包没有分到构建机器，没有发布到 nuget.org；从 0.3.16 或更早版本升级时，请同时阅读这两个版本的说明，其中 0.3.18 含有不兼容变更（`AwAUI.Shadcn.ChartSeries` 改名为 `ChartDataSeries`）。

### 修复与改进

- **iOS 包单独发布**：其他平台的包打好后立即推送到 nuget.org，不再等待 iOS 打包；`AwAUI.iOS`、`AwAUI.iOS.App`、`AwAUI.Media.iOS` 与 `AwAUI.WebView.iOS` 可能稍晚才能下载到新版本。

## [0.3.18] - 2026-12-24

`0.3` 系列的第 18 个补丁版，修复 Linux 上 GPU 渲染的内容错位、Windows 上 GPU 渲染时 ClearType 不生效，以及图表和合成层的多处显示问题；Windows 与 macOS 的 GPU 窗口改为只重画变化的部分。`AwAUI.Shadcn.ChartSeries` 改名为 `ChartDataSeries`，升级时需要修改引用处。

### 不兼容变更

- **`AwAUI.Shadcn.ChartSeries` 改名为 `ChartDataSeries`（#209）**：它与 `AwAUI.Charts.ChartSeries` 同名但签名不同，在 `_Imports.awaui` 或同一文件中同时引入两个命名空间时，引用处会报 CS0104。构造参数与成员不变，`Chart` 组件的用法也不变；把代码里 Shadcn 的 `ChartSeries` 换成 `ChartDataSeries` 即可，省略类型名的写法（`Series="@([new("A", [1, 2])])"`）无需修改。`AwAUI.Charts.ChartSeries` 不受影响。

### 修复与改进

- **修复 Linux 上 GPU 渲染的内容镜像、碎裂或消失（#193、#226、#227）**：OpenGL ES 后端直接渲染到窗口时，只要同一帧先画了离屏图层（如 `opacity`、滤镜、3D 变换），或窗口高度发生变化，Mesa 驱动上的内容就会上下错位。Wayland 与 X11 都受影响，0.3.4 起出现。着色器现在不再依赖驱动提供的窗口纵坐标。
- **修复 Windows 上 GPU 渲染时 ClearType 不生效（#228）**：窗口设置 `TextAntialiasing = TextAntialiasingMode.Auto` 后，Direct3D 11 后端没有读取系统的子像素排列，文字始终是灰度抗锯齿；现在与软件渲染一致。同时修复滚动时新露出的文字退回灰度的问题，窗口截图也会包含 LCD 文字。默认值仍为灰度，合成斜体仍使用灰度。
- **合成粗体与圆角容器内的文字支持 ClearType（#228）**：开启 LCD 文字后，没有粗体字重的字体所用的合成粗体不再退回灰度。软件渲染下圆角裁剪（`border-radius` 加 `overflow: hidden`）内的文字，以及 GPU 渲染下嵌套圆角与路径裁剪内的文字，也保持 LCD，包括被圆角切到的字形。
- **`SizeOptimized` 发布版不再把本地时区变成 UTC（#210）**：预设不再默认设置 `InvariantTimezone=true`，`TimeZoneInfo.Local` 与 `DateTimeOffset.Now` 恢复使用系统时区；用到时区数据的应用体积约增加 100 KB。预设仍默认设置 `InvariantGlobalization=true` 与 `StackTraceSupport=false`，发布时会在输出中提示，影响与关闭方法见入门文档。已用 `awaui-cross` 模板创建的项目需要自行删除 `Directory.Build.props` 中的 `InvariantTimezone` 一行。
- **饼图悬停不再出现重影（#224）**：`PieChart` 的 `HoverOffset` 大于 0（默认为 6）时，悬停的扇区移开后，原位置还留着一份未移动的扇区。现在只绘制移动后的扇区，为此悬停变化时会重画整个饼图；`HoverOffset` 为 0 时仍只更新高亮层。
- **柱状图的 0 值不再画出 1 像素的柱子（#225）**：`BarChart` 中值为 0 的数据原先会在基线下方，或堆叠柱的顶端多出一条线。现在不再绘制，但数据点仍可通过键盘和读屏访问；`ComputeBars` 为 0 值返回高度为 0 的矩形，堆叠模式不再显示 0 值的数值标签。很小的正负值仍至少显示 1 像素，但不会越过基线。
- **GPU 渲染的窗口只重画变化的部分**：Windows（Direct3D 11）与 macOS（Metal）的窗口会保留上一帧的画面，每帧只重画受损区域，降低局部更新（流式输出、光标闪烁、小动画）时的 GPU 与界面线程开销；为此每个窗口多占一份画面大小的显存。`display: none` 子树内的变化不再触发窗口重绘。
- **修复 macOS 上 GPU 渲染偶尔缺一小块图形**：Metal 后端把新的路径遮罩上传到图集后，同一帧绘制时偶尔会读到其中一小块（至多 16×16 像素）的旧内容，图形因此缺角，下一次重绘才恢复。字形、图片与渐变使用同样的上传方式，一并修复。
- **合成层透明度不再裁掉元素的阴影**：通过 `SetVisualOverride` 或 `BindVisual` 把 `Opacity` 设为小于 1 时，画在边框盒之外的内容（`box-shadow`、`outline`、`drop-shadow` 与溢出的子元素）会消失，回到 1 时又突然出现。现在离屏图层按元素实际绘制的范围分配，与 CSS `opacity` 的结果一致；子元素在纯合成帧中移动时，范围也会随之更新。
- **合成层子元素移出原位置后不再被裁掉或漏画**：子元素用 `SetVisualOverride` 或 `BindVisual` 移动时，如果祖先设置了 `opacity`、`filter`、`mix-blend-mode`、`mask` 或 3D 变换，移出祖先原先绘制范围的部分会被裁掉。现在超出范围的那一帧会按新范围重新录制，之后仍走纯合成帧。另外，只重画局部时，整个移出原范围的子元素会漏画，现已修复；`DisplayList` 为此新增 `HasVisualSlot`。
- **合成层动画经过磨砂背景时不再留下色带**：窗口只重画局部时，用 `SetVisualOverride` 或 `BindVisual` 移动的元素经过 `backdrop-filter` 或 `DrawBackdrop` 的区域，磨砂里会混入元素自己的颜色。现在纯合成帧也会整片重画受影响的磨砂区域，包括磨砂元素自身随合成层移动的情况。
- **合成层滑入视口的内容不再缺失**：用 `SetVisualOverride` 或 `BindVisual` 移动的元素，如果有子元素原先位于视口之外，滑进来后会一直空白，也无法点击，直到下一次普通重绘。现在会在内容露出时重新录制；录制时还会在四周多留一个视口的内容，常见的滑入动画仍只走纯合成帧。
- **图表的响应式宽度、高度与横轴标签（#208）**：
  - `Responsive` 图表不再被默认的 `Width`（480）限制宽度，会铺满父容器；把 `Width` 设为其他值时仍作为最大宽度。`ChartAdapterControl` 相同。依赖默认 480 上限的页面请设置 `Style="max-width:480px"`。
  - 新增 `FitHeight`：设为 `true` 时 `Height` 包含标题和图例，绘图区使用剩余高度，适合放进固定高度的容器。默认仍为 `false`，`Height` 只表示绘图区高度。
  - `BarChart` 与 `LineChart` 的横轴标签放不下时自动等间隔抽取，不再互相重叠；留空的标签不参与计算。

## [0.3.17] - 2026-12-24

`0.3` 系列的第 17 个补丁版，新增 `AriaHidden` 与 `AriaDisabled` 强类型属性，修复隐藏和不可达控件仍被读屏访问的问题，并调整 Windows 上 WebView 的透明背景能力声明。

### 新特性

- **`aria-hidden` 与 `aria-disabled` 的强类型属性（#205）**：所有元素新增 `AriaHidden` 与 `AriaDisabled`（`bool?`），与 `Attributes["aria-hidden"]`、`Attributes["aria-disabled"]` 是同一个值，原有写法不受影响。`AriaDisabled` 只影响辅助技术读到的状态，不阻止点击与键盘输入。`Attributes` 的 API 注释同时列出无障碍树会读取的全部 `aria-*` 属性。

### 修复与改进

- **隐藏的控件不再被读屏访问（#204）**：`visibility` 不为 `visible` 的元素不再进入无障碍语义树，其中改回 `visible` 的后代仍会保留。零尺寸、被折叠的容器裁掉或位于窗口之外、用户滚动也无法露出的节点仍在树中，但会通过新增的 `AccessibilityNodeSnapshot.IsOffscreen` 报告为不可见：Android 设置 `VisibleToUser = false`，Linux 去掉 `SHOWING` 状态，Windows 报告 `IsOffscreen`，iOS 不再把它们作为可聚焦的无障碍元素；触摸探索与命中测试也会跳过它们。仅仅滚出视口的列表内容不受影响。
- **Windows 上的 WebView 不再声明支持透明背景（#199）**：WebView2 的宿主窗口不透明，`DefaultBackgroundColor` 设为透明时，透出的是系统底色而不是 AwAUI 内容，因此 `WebViewController.Capabilities` 不再包含 `TransparentBackground`。实际显示效果不变，其他平台不受影响；真正的透明合成仍在 #199 跟踪。

## [0.3.16] - 2026-12-24

`0.3` 系列的第 16 个补丁版，系统字体和字符回退改由各平台原生接口解析，修复 Windows 上 `TrimMemory(aggressive: true)` 不归还纹理内存的问题，并减少 Android 上 Vulkan 交换链占用的图像数。

### 新特性

- **系统字体与字符回退使用平台原生接口（#177）**：`SystemFontProvider` 新增 `TryMatchFont` / `TryMatchFallbackFont`，由各平台后端提供原生实现；原生接口没有结果或调用失败时，仍回退到原来的目录扫描。
  - macOS 使用 CoreText：界面字体为 San Francisco，serif 与 monospace 分别对应 New York 与 SF Mono，缺字时按语言做字符回退；可变系统字体由 CoreText 按字重实例化，轮廓与字宽保持一致。
  - Windows 使用 DirectWrite 解析字体族与字符回退。
  - Linux 使用 fontconfig 解析系统字体与按语言本地化的回退字体。

### 修复与改进

- **修复 Windows 上 `TrimMemory(aggressive: true)` 不归还纹理内存（#192）**：Direct3D 11 后端现在会释放空闲的上传缓冲、回读纹理与查询，并通过 `IDXGIDevice3::Trim`（Windows 8.1 及以上）请求驱动归还已释放纹理占用的内存，适合常驻托盘的应用。核显上体现为进程内存下降，独立显卡上主要体现为显存下降。所有 GPU 后端都改为先释放缓存纹理再回收设备资源。
- **Android 上 Vulkan 请求更少的交换链图像（#183）**：由请求 `minImageCount + 1` 张改为请求 `max(3, minImageCount)` 张，并以 `maxImageCount` 为上限；每个交换链最多同时持有一张已获取的图像，因此无限期的获取超时在 `minImageCount` 张时依然成立。其他平台不变。创建设备与创建、重建交换链时，会把适配器、驱动与 API 版本、图像数量、尺寸、格式和呈现模式写入 logcat，自行创建后端的宿主同样适用。此改动尚未在 Android 真机上验证。

## [0.3.15] - 2026-12-23

`0.3` 系列的第 15 个补丁版，修复触摸拖动被父容器抢占、Linux 全屏窗口尺寸异常和 Windows 窗口显示问题，改进可变字体与小图标的渲染，并新增行级排版 API 和托盘图标右键事件。

### 新特性

- **行级排版 API（#184）**：用 `TextEngine.CreateFormatter` 或 `ParagraphBuilder.BuildFormatter` 创建 `TextFormatter`，再调用 `FormatLine` 逐行指定宽度。返回的 `TextLine` 可独立绘制、命中测试并查询光标与选区矩形，适合图文绕排。首版使用完整文本输入，不支持省略号、两端对齐、最大行数与均衡换行。
- **小图标边缘补偿（#57）**：为 `Icon` 和 SVG 提供可选的 `EdgeCompensation`。深色图标在浅底上显得过粗，或浅色图标在深底上显得过细时，可尝试 `EdgeCompensation.Auto`。软件与 GPU 后端均支持，默认关闭。
- **托盘图标右键事件（#180）**：新增 `TrayIcon.ContextRequested`，在 `Menu` 为 `null` 时由右键（macOS 上还有 Control + 点击）触发，应用可以显示自绘的菜单或浮层；设置了 `Menu` 时行为不变。支持 Windows、macOS、X11 与 KDE Plasma 等面板；GNOME 的 AppIndicator 扩展不把右键通知给应用，在那里不会触发。`HeadlessTrayIcon` 增加对应的 `RaiseContextRequested()`。

### 修复与改进

- **触摸滚动遵守 `touch-action`（#188）**：在 `touch-action: none` 的元素上拖动时，父容器不再接管滚动并触发 `pointercancel`。`pan-x` / `pan-y` 的方向限制同时适用于拖动和惯性滚动。
- **改进 OpenType 可变字体排版（#176）**：水平步进与行度量随轴值变化（`HVAR`、`gvar`、`MVAR`），支持 CFF2 的 `blend` / `vsindex` 以及 GSUB / GPOS 的 `FeatureVariations`，包括条件覆盖默认轴值时的字形替换与字距调整。
- **修复分数缩放下 SVG 图标发虚（#57）**：`Icon` 和 `<svg>` 在 125%、150% 等缩放比例下将 `viewBox` 原点对齐到设备像素。此项修复默认生效，与边缘补偿开关无关。
- **改进 Linux 全屏窗口（#39）**：X11 在窗口管理器不支持全屏时自行铺满显示器，在无窗口管理器的会话中处理键盘焦点；Wayland 退出全屏或最大化时，若合成器未指定尺寸，则恢复原窗口大小。新增 [Ubuntu kiosk 部署说明](https://github.com/AwAUI/AwAUI/blob/v0.3.15/docs/linux-kiosk.md)。
- **修复 iOS 源码构建（#174）**：补齐 Emoji 字体回退所需的 `AwAUI.Unicode` 项目引用。
- **修复 Windows 无边框窗口无法点击任务栏图标最小化**：`WindowDecorations.None` 的窗口处于前台时，点击任务栏图标现在会最小化，与普通窗口一致。
- **修复 Windows 透明或 Mica / Acrylic 窗口截图时出现白色背景（#189）**：这类窗口收到擦除消息时把客户区擦成透明；普通不透明窗口仍跳过擦除，缩放时不会闪烁。
- **Windows 上合成斜体与可变字体改用 DirectWrite 绘制（#185）**：与普通文字使用同一光栅器，同一页面内混排时清晰度与笔画粗细保持一致；可变字体的非默认轴值需要较新的 Windows 10，系统不支持时仍走轮廓光栅化。合成粗体暂不变。

## [0.3.14] - 2026-12-23

`0.3` 系列的第 14 个补丁版，修复双向文本中的光标移动、组合字符与连字的编辑和显示、Emoji 字体回退等文本问题，以及 Windows 上扩展标题栏的原生按钮重影和托盘图标无法更新，并支持 OpenType `rtlm` 与关闭系统原生字形光栅化。

### 新特性

- **可关闭系统原生字形光栅化（#175）**：`RenderCacheOptions.UseNativeGlyphRasterization = false`（经 `UseRenderCacheOptions` 设置）对软件与 GPU 后端都生效，Windows 也改用与其他平台相同的轮廓光栅化，适合跨平台截图比对；`GpuRenderBackend` 增加同名属性。
- **支持 OpenType `rtlm`（#178）**：从右到左的文字中，Unicode 没有镜像码位的字符（如 `∑`、`√`）使用字体提供的镜像字形。

### 修复与改进

- **修复 Windows 扩展标题栏启用背景效果后原生标题栏按钮重影**：`ExtendClientArea` 搭配 Mica / Acrylic 或透明背景时，不再显示系统绘制的最小化 / 最大化 / 关闭按钮。此时任务栏缩略图的右键窗口菜单可能不可用。
- **修复双向文本中方向键与光标位置错乱（#172）**：输入框的左右键按屏幕方向移动；软换行处与方向边界上，光标停在点击或移动到的一侧（例如在折行的第二行按 `Home` 不再跳到上一行行尾）；按词移动与折叠选区在从右到左的段落中也按屏幕方向。只读文本的触摸选择手柄放在选区逻辑上的首尾。
- **修复输入框切开组合字符与按词移动不准（#171）**：光标移动、删除、双击选词与密码掩码改用与排版相同的 Unicode 字素簇与分词规则。
- **修复连字被切开时显示错误（#173）**：连字内的光标位置优先取字体 GDEF 表给出的位置；紧急断行不再拆开连字；分段绘制与文字遮罩按范围裁剪连字。
- **修复 Emoji 回退字体选择（#174）**：按 Unicode 属性判断表情字符，并遵循变体选择符 VS15（文本样式）与 VS16（彩色样式）。
- **修复双向排版的若干边角情形（#178）**：非 BMP 字符的镜像、行尾与制表符前空白的方向层级；省略号截断阿拉伯文或连字时重新整形，末尾字母使用正确的字形。
- **减少 Windows 字形光栅化的开销（#175）**：所有字体共用一个 DirectWrite 工厂，并缓存每个字体的 `gasp` / `maxp` 信息。
- **修复 Windows 主显示器缩放变化后托盘图标无法更新或移除（#179）**：系统在 DPI 变化时也会广播 `TaskbarCreated`，此时旧图标仍在，重新添加会失败，之后的 `Icon`、`ToolTip`、`IsVisible` 与 `Dispose()` 都不再生效；现在先移除旧图标再重新添加。

## [0.3.13] - 2026-12-23

`0.3` 系列的第 13 个补丁版，修复带变换的容器（如居中的 `Dialog`）内输入框与文本选择的点击定位，以及 `ItemsRepeater` 长行展开时的滚动跳动，并支持在 Android 上显式选用 Vulkan。

### 新特性

- **Android 可显式选用 Vulkan（#161，#150）**：在 `AwAUIActivity.Configure` 中调用 `builder.UseVulkanRenderer()`，或设置 `AWAUI_RENDERER=vulkan`；默认仍为 OpenGL ES 3，调用方传入的 `UseRenderer(...)` 始终优先。旋转屏幕后按窗口回报的新尺寸重建交换链，画面不再被拉伸。

### 修复与改进

- **修复 `Dialog` 内 `Input` 点击后光标总停在最前面（#168）**：祖先带 `transform` / `translate` 等变换时，指针坐标现在先逆变换到输入框自身的坐标再定位光标；输入法候选窗位置与只读文本的拖动选择一并按变换后的位置计算。
- **修复 `ItemsRepeater` 中部分可见的长行展开或收起时滚动位置跳动（#169）**：已测量过的行跨过视口顶部时，尺寸变化不再补偿滚动偏移；完全位于视口之上的行，以及首次测量的行仍保持锚定。

## [0.3.12] - 2026-12-23

`0.3` 系列的第 12 个补丁版，让合成层动画在页面上留有已播完的 CSS 动画时仍然走纯合成帧。

### 修复与改进

- **已结束的 CSS 动画不再挡住纯合成帧**：元素带着 `animation` 声明时，它的动画记录会一直保留（包括已经播完的入场动画）。此前只要窗口里有任何这样的记录，`SetVisualOverride` / `BindVisual` 的变化就退回标准帧，每帧重录显示列表；现在只有本帧到期、需要采样的动画或过渡才要求标准帧，延迟阶段结束时仍会按时回到标准帧采样。

## [0.3.11] - 2026-12-23

`0.3` 系列的第 11 个补丁版，修复软件渲染下合成层透明度丢失的问题，并加快半透明图片的合成。

### 修复与改进

- **修复软件渲染下合成层透明度丢失**：合成槽（`SetVisualOverride` / `BindVisual`）里只有一个纯色图元、且图元外面有 `Save`、裁剪或平移时，透明度会被忽略、按不透明绘制；现在 `Save` 会继承折算后的透明度。GPU 后端不受影响。
- **软件渲染的半透明图片更快**：合成槽里只有一张图片时不再开离屏图层（与 GPU 后端一致）；图片的半透明合成改为每次处理 4 个像素，1:1 绘制时跳过插值，这一步的输出逐字节不变。

## [0.3.10] - 2026-12-23

`0.3` 系列的第 10 个补丁版，增强 `ItemsRepeater` 的变高估计、按索引滚动与 Fluent 无框选项，新增 Linux 自绘标题栏保留原生 Wayland 配置，并修复 `StyleSharing` 影响 `ToggleGroup` 样式、`Sidebar` 图标收起态文字残留、`Tooltip` 箭头偏移、指针进入重复派发 `pointermove` 等问题。

### 新特性

- **`ItemsRepeater.EstimateItemSize`**：变尺寸模式下可按数据项给出估计尺寸，未测量的长短不一的项滚入视口时，总高度与滚动条不再大幅跳动；未设置时仍使用 `EstimatedItemHeight` / `EstimatedItemWidth`。
- **`ItemsRepeater` 按索引滚动公开 API（#154）**：新增 `GetOffsetForIndex`、`JumpToIndex`、`ScrollToIndex` 与 `Virtualizer`，支持挂载前同步定位首帧以及挂载后平滑/立即滚动到任意未实现索引。
- **`ItemsRepeater.Plain` 与 Fluent 无框 opt-out（#164）**：设置 `Plain = true`（输出 `data-aw-repeater="plain"`）或类名 `.aw-items-repeater--plain` 时，Fluent 主题不再为 `ItemsRepeater` 添加外框、焦点外框及 `[part="item"]` 内边距与底部分隔线。
- **Linux 自绘标题栏优先保留原生 Wayland（#162）**：新增 `AwAppBuilder.UseClientSideWindowDecorations()`（对应 `DesktopPlatform.PreferWaylandWithoutServerDecorations`），在 GNOME / Mutter 等无服务端装饰协议的 Wayland 合成器下不再强制回退 X11，同时保留 `AWAUI_LINUX_BACKEND` 环境变量的最高优先级。

### 修复与改进

- **修复拖动滚动条滑块时内容尺寸变化导致滑块跳动**：拖动经过未测量的变高列表项时，起始偏移现在按比例换算到新的滚动范围，滑块始终跟随指针。虚拟化列表测量后的锚定校正改用新增的 `ScrollController.AdjustForContentChange`，拖动滑块期间不会把滑块从指针下移开。
- **修复指针进入客户区重复派发 `pointermove`（#165）**：拆分 `InputManager` 中 `RawPointerEventType.Enter` 与 `RawPointerEventType.Move`，进入窗口时只更新 `:hover` 并触发 `pointerenter`，不再重复派发一次 `pointermove`。
- **修复预匹配样式共享（`StyleSharing`）忽略带属性选择器的结构伪类导致 `ToggleGroup` 尾项圆角与边框错乱（#156）**：`SelectorIndex.IsSharingBreaker` 现正确覆盖带属性选择器的 `:first-child` / `:last-child` / 兄弟组合器等规则，且属性桶按属性名位图记录破坏者，不影响无属性元素的样式共享。
- **修复 `AwAUI.Shadcn` `Sidebar` 收起为图标态时文字未隐藏干净（#157）**：`[data-collapsible=icon]` 下的 `SidebarMenuButton` 现隐藏除首个图标/头像外的文字子节点并居中图标，避免小尺寸图标或 `Size="Lg"` 下文字边缘露出。
- **修复 `AwAUI.Shadcn` `Tooltip` 箭头偏移约 2px（#155）**：将 `TooltipContent` 中旋转 45° 菱形箭头的边缘偏移由 `3px` 调整为 `5px`，使箭头与气泡边缘无缝齐平。
- **将实验性的 `WorkspaceApp.NetWasm` 移出默认解决方案 `AwAUI.slnx`（#152）**：与 `ShadcnGallery.NetWasm` 保持一致，避免默认整解构建耗时过长或因部分 Windows 环境下 `NetWasm.Runtime.Pack` 校验失败阻塞全解决方案编译。

## [0.3.9] - 2026-12-22

`0.3` 系列的第 9 个补丁版，修复 Android 应用使用背景模糊后整体退回软件渲染的问题，大幅降低切换大块界面显隐时的样式重算开销，并为 `awaui debug` 新增无窗口托管、交互命令与内置 MCP 服务。

### 修复与改进

- **修复 Android / GLES 上使用 `backdrop-filter` 后整个应用退回软件渲染**：`0.3.4` 起，首次从窗口帧缓冲拷贝时会在绑定 READ 与 DRAW 之间创建目标 FBO，导致纹理拷贝到自身；Adreno 以 `GL_INVALID_OPERATION` 拒绝，而一次 GL 错误就会永久停用 GPU。现在 `GlesCommandList.CopyTexture` 先解析两个帧缓冲再绑定；失败的帧先在 GPU 上重画，连续多次失败才退回软件渲染，窗口表面丢失时先重建。渲染降级会写入 logcat。
- **修复 GLES 上 BGRA 图像丢失**：上传到 `GL_RGBA8` 纹理的 BGRA 数据现在一律先转换为 RGBA。

### 性能优化

- **切换祖先元素的 `display: none` 不再重算整棵子树的样式**：只重算声明了动画或正在运行动画 / 过渡的后代（含 `::before` / `::after`），其余后代的计算样式不受影响。
- **`div[data-slot="x"]` 形式的选择器改按属性值分桶**：此前留在标签桶中，每个带属性的 `div` 都要逐条试匹配组件库的全部规则。
- **降低移动端动态毛玻璃的开销**：背景模糊与大面积阴影在帧间保留，GLES 上最后一步滤镜并入图层合成，零散的图集上传按调用成本合并；新增 `UIClock.ScheduleFrame`，供每个显示帧只推进一次的动画使用。
- **Android 帧率与回收时机**：播放动画时请求显示器的高刷新率，画面静止后才触发垃圾回收。

### 工具链

- **`awaui debug mcp`**：内置 stdio MCP 服务，可附加到已有的开发会话，也可自行托管无窗口实例。
- **新增调试命令**：`click`、`hover`、`type`、`key`、`scroll`、`resize`、`theme`、`wait-frames` 与 `a11y`。
- **桌面应用支持无窗口运行**：使用 `--headless` 或 `AWAUI_PLATFORM=headless`；设置 `AwAUIHeadless=false` 可在裁剪时移除。

## [0.3.8] - 2026-12-22

`0.3` 系列的第 8 个补丁版，修复 `0.3.7` 引入的 `Fiber` 单子节点内联存储扩展至哈希匹配路径时的空引用崩溃问题。

### 修复与改进

- **修复 `Reconciler.MatchHashed` 在单子节点扩展至超过 `LinearMatchLimit` 时抛出 `NullReferenceException`**：`0.3.7` 将单子节点改为内联存储（`oldSingle` 非空、`oldList == null`），当旧子节点数为 `1` 而新子节点数超过 `LinearMatchLimit`（如表格/工作表从单行切换到多行视图）时，`ReconcileChildren` 跳过了 `MatchLinear` 并把空的 `oldList` 传入 `MatchHashed`。现改为向 `MatchHashed` 同时传递 `oldSingle` 与 `oldList`，在保持 $O(n)$ 哈希匹配的同时正确索引单旧节点，并补充无 Key 与带 Key 的单子↔多子往返回归测试。

## [0.3.7] - 2026-12-22

`0.3` 系列的第 7 个补丁版，对 CSS、布局、文本/OpenType/Unicode、UI 协调与命中测试、图形录制、软件/GPU 光栅化及 Metal RHI 等 8 个底层引擎进行了全链路极限性能与常驻内存优化（13 页视觉回归逐像素 SHA-256 一致、零功能裁减），并同步更新项目模板依赖版本。

### 性能优化

- **CSS 引擎与样式表内存大幅优化**：
  - 选择器匹配新增无排序候选收集、`class[]` 256×2-way 候选缓存、64 位属性名指纹桶跳过与冻结属性桶；级联收集改用固定槽缓冲 + 64 位打包键索引排序，并移除动画/过渡纯无状态路径的临时分配；`MatchedCache` / `StyleSharing` 升级为继承元组缓存，静态长度/半径值直接预计算。
  - CSS 规则 `Prelude` 惰性解析、声明解析完成后按需释放原始记号对象（访问 `Value` 时透明重建），`CustomPropertyMap` 改用零/单/小数组紧凑存储：`fluent.css` / `shadcn.css` `add-to-engine` 耗时与分配下降 **92%–95%**，样式表常驻内存分别下降 **32.2%** / **21.8%**。
  - UI 元素新增现成提示位掩码与 `SyncHost` 批处理结构失效合并；ShadcnGallery 端到端基准 `resize` 指令数下降 **51.1%**（分配 **-38.7%**），`mount` 下降 **28.5%**（分配 **-22.1%**），`restyle` 下降 **29.2%**，`hover` 下降 **27.4%**。
- **布局引擎与 Layout↔Text 边界提速瘦身**：
  - 新增 `LayoutMeasure.SupportsFastWidthMeasure` 与 `TextParagraph.MeasureWidth`，`WidthOnly` 固有宽度测量直取 `Min/MaxIntrinsicWidth`，避免触发 `tl.Layout` 反复重建或清空文本绘制缓存；端到端 `relayout-text` 分配下降 **16.6%–20.1%**，指令数下降 **12.8%–12.9%**。
  - 精简 `LayoutInput`（28B→24B）与 `LayoutNode`（移除冗余 `_finalOutput` 20B，新增 `FlagHasOwnSize` 规范化）；Grid 轨道尺寸计算按 `DemandMask` 跳过未消费的贡献遍历；Absolute 定位改用零拷贝有效子列表：`deep-flex` 构建+布局指令数下降 **19.4%**，`flex-10k` / `block-10k` 布局树常驻内存各减少 **236.7 KB**。
- **文本、OpenType 整形与 Unicode 极限提速**：
  - `FontCollection` 引入版本号使 `TextLayout.SharedStyles` 在命中时彻底跳过全局字体锁与 `FontQuery` 哈希；单样式 ASCII 快路径扩展支持安全 ASCII 标点（按 UAX #14 精确断行）与 `letter-spacing != 0`；CJK 文本按最多 64 字符软断点分块统一整形并兼容增量尾更新拆分：`cjk layout-cold` 指令数下降 **53.3%**、分配骤降 **85.0%**，`cjk layout-warm` 指令数下降 **57.4%**、分配下降 **28.8%**。
  - OpenType 整形池化 `OtApplyContext`、启用 `BitOperations.PopCount` 与 `CollectionsMarshal.AsSpan`、新增带特性 `ShapePlan` 线程单槽缓存、优化 `BigEndian` 单次边界检查与非对齐读取：`latin` / `latin-sf` / `code` / `emoji` / `arabic` / `hindi` `shape-run` 指令数全面下降 **10.6%–25.7%**（`latin` 与 `emoji` 整形指令数已低于 HarfBuzz）。
  - `BidiAlgorithm` 新增 128B ASCII RVA 查表并消除首遍计数扫描；`GraphemeEnumerator` 增加可打印 ASCII 快路径；`UnicodeTables` 改用小端原语读取。
- **UI 协调、命中测试、图形录制与渲染/Metal 底层优化**：
  - `Fiber` 单子节点改用 C# 15 `union` 内联存储（免分配单元素 `List<Fiber>`）并清理死字段；`HitEntry` 从 136B 精简至 48B（裁剪/圆角按帧去重索引 + `ref readonly` Span 命中测试）；`DrawingContext.State` 从 168B 精简至 48B；`DisplayList.ComputeHash` 改用 64 位分块哈希：`sg:data` 常驻页面堆内存总计下降 **674.8 KB（-13.6%）**。
  - Metal 渲染通道移除冗余采样器分发与片元专用 `ClipShapeSlot` 顶点绑定；`FrameRecorder` 支持 `PushVisualSlot` 内单图元 `DrawImage` 透明度折叠与路径并行光栅化面积阈值；软件 LCD 文本增加零/满覆盖快路径；`FilterExecutor` 启用免清零缓冲分配、`BlurY` 行指针外提消除内循环取模并实现 `BlurX` / `BlurY` / `DropShadow` 条带并行；`GlyphCache` 高字形快表按需倍增与复用；`SoftwareCompositor` 池化临时隔离位图。

### 模板与工具链

- **更新项目模板包依赖**：所有模板中的 `AwAUI.Arc` 从 `0.1.11` 更新至 `0.3.3`；跨端测试模板 `Microsoft.NET.Test.Sdk` 更新至 `18.13.0`、`xunit.runner.visualstudio` 更新至 `4.0.2`；其余 `AwAUI.*` 包继续通过 `__AWAUI_VERSION__` 自动对齐发版版本。
- **同步 Agent 护栏文档**：更新 CLI 与模板中的内建标签清单及 `awaui-debug` 技能说明。

## [0.3.6] - 2026-12-22

`0.3` 系列的第 6 个补丁版，重点带来 CSS/渲染/绑定热路径性能优化、NativeAOT 体积缩减，并修复 Windows 高回报率鼠标晃动导致动画掉帧、macOS 异常后 UI 调度器停摆、Vulkan Win32 交换链呈现同步、X11 最大化、Linux WebView 释放挂起与桌面发布渲染后端保留等问题。

### 性能优化

- **消除绑定更新的逐元素闭包分配（0.3.3 引入的回归）**：`UIRoot.ScheduleRebuild` / `ScheduleBinding` / `ScheduleVisualBinding` / `ScheduleComposite` 里跨线程封送用的 lambda 捕获了参数，闭包在方法入口就会分配，UI 线程上的每次调用也要付出这笔开销；逐帧 `BindVisual` 时每个元素每帧多分配 64 字节。`State<T>.Update` 与 `ImageCache` 的绘制通知有同样的问题，一并修复。跨线程封送的行为不变。
- **含 `@container` 规则的页面缩放窗口快约 20 倍**：以前样式表里只要有容器查询，每次尺寸变化都会重算全部元素的样式；现在只重算依赖视口或容器的元素。Shadcn / Tailwind 页面拖拽缩放时每帧样式耗时从 3–6 ms 降到 0.1–0.3 ms。
- **嵌套 `&::before` / `&::after` 规则不再让每个元素都解析伪元素**：按父选择器预筛，Tailwind v4 页面整页重算样式快约 1.3–1.4 倍。
- **属性选择器按名称与值索引**：`[data-slot=…]`、`[part=…]` 及 `:is([x=a], [x=b])` 不再对每个元素逐条检查，整页重算样式快约 1.1–1.4 倍。
- **设置样式属性不再清零约 3.5 KB 栈**：生成的 `Apply` / `CopyFrom` / `DiffGroups` 按属性或分组拆成独立方法，整页重算样式快约 1.1–1.3 倍。
- **软件渲染的图片与文字更快，输出逐字节不变**：图片原尺寸绘制快约 28 倍，放大 10 倍，缩小 6 倍，位图 emoji 10 倍，不透明颜色的文字 3 倍（Apple M4，单线程）。
- **GPU 渲染不再每帧重新上传不变的大路径**：超过 1024 像素的路径与图表曲线，内容连续几帧不变后保留在显存中，与大裁剪蒙版共用 24 MB 上限。Shadcn 图表页每帧上传从 1.13 MB 降到 0.24 MB，CPU 耗时从 0.37 ms 降到 0.14 ms。

### 体积优化

`SizeOptimized` 预设下的 HelloWorld（osx-arm64）从 9.40 MB 降到 8.97 MB。

- **单实例支持按需链接**：没有调用 `UseSingleInstance()` 的应用，NativeAOT 发布时不再带上 `SingleInstanceGuard` 及其依赖的套接字与命名管道。
- **macOS 后端不再强制链接 `System.Console`**：新增裁剪开关 `AwAUI.MacOS.ConsoleError.Enabled`，默认开启，行为不变；`SizeOptimized` 预设将其关闭，后端内部错误改为直接写标准错误，此时 `Console.SetError` 收不到这些错误，需要时可在项目文件中把它改回 `true`。
- **修复 `AwAUI.UI.DesignMode` 裁剪开关从未生效**：体积预设与 `awaui-cross` 模板把它误写成 `AwAUI.UI.DesignMode.Enabled`。用旧模板创建的项目需要自行改名。
- **`awaui package --dmg` 改用 LZMA 压缩（`ULMO`）**：体积减少约 30%，打开镜像需要 macOS 10.15 或更高版本。

### 修复与改进

- **修复 Windows 上在窗口内移动鼠标导致连续动画掉帧**：以前连续动画依赖低优先级 `WM_TIMER` 与 `WM_PAINT`，高回报率鼠标移动产生的 `WM_MOUSEMOVE` 会反复抢占消息队列并将定时推过 15.625 ms 系统时钟边界，导致 60 fps 动画掉至 17–50 fps。现在主循环改用高分辨率 `WaitableTimer` + `MsgWaitForMultipleObjectsEx` 按显示器刷新率锁相节拍，并在帧到期时优先出帧，同时保留模态循环下的 `WM_TIMER` 兜底。
- **修复 macOS 上一次异常后 UI 线程不再执行任何投递**：投递到 UI 线程的某个操作抛出异常后，调度器不再安排执行，之后的跨线程更新、定时器回调与图片加载通知全部停止。现在异常照常报告，其余操作继续执行。
- **修复发布桌面应用时显式引用的渲染后端被裁剪/丢弃（#160）**：`AwAUI.Desktop.App.targets` 在打包发布时保留项目显式引用的渲染后端。
- **修复 Vulkan Win32 交换链未同步呈现状态（#159）**：同步 `IWin32WindowSurface` 的 GPU 呈现状态，避免与软件回退状态不同步。
- **修复 X11 窗口最大化请求拆分导致的部分窗口管理器异常（#158）**：合并横向与纵向 `_NET_WM_STATE_MAXIMIZED_*` 请求为单次消息发送。
- **修复 Linux WebView 释放时未决异步操作悬挂（#153）**：释放 `LinuxWebViewBackend` 时取消进行中的截图与脚本求值、收尾未决任务并正确释放原生 `GError` 与 JS 结果。

### 测试与 CI

- CI 新增 HelloWorld 的 NativeAOT 体积上限检查；新增测试，校验 MSBuild 里的裁剪开关名都能在代码中找到。

## [0.3.5] - 2026-12-22

`0.3` 系列的第 5 个补丁版，修复 iOS 18+ 中文与 emoji 无法显示、iOS 点击失效与模拟器启动崩溃，以及 Android 默认字体在运行中变成其他字体的问题。

### 修复与改进

- **修复 iOS 18+ 中文与 emoji 显示为空白或 `[?]`**：系统的 `PingFangUI.ttc` 只有 `hvgl` 轮廓，`AppleColorEmoji` 使用 `emjc` 位图，引擎都不能解析。新增平台扩展点 `PlatformGlyphSource` 与 `SystemFontProvider.TryCreateGlyphSource`：字符映射、整形与度量仍由 `OpenTypeFace` 读取字体文件，轮廓、边界、前进量与彩色位图由 iOS 的 CoreText 提供，字重按 `wght` 轴生效。平台也画不出内容的字型不再被选中，改用下一个回退字体；占位字体 `LastResort` 不再参与回退。
- **修复 iOS 系统字体的枚举与选面**：`IosSystemFontProvider` 改用 `GetAttribute(Url)` 取得字体文件路径；注音符号与 BMP 区的 emoji（❤️ ⭐ ⌚ 等）使用正确的回退字体；集合文件中的正体与斜体按请求的样式选择。
- **修复 iOS 点击失效**：根视图不再挂载 `UITextInteraction`，它的文本手势会取消视图的原始触摸，使按钮只收到 `PointerCancel`；根视图上的识别器统一不取消、不推迟触摸。软键盘、输入法组字、长按选词与编辑菜单不受影响，但不再有 UIKit 的选区手柄与放大镜。
- **修复 iOS 模拟器启动崩溃**：模拟器的 Metal 设备不支持序列化 `MTLBinaryArchive`，不再创建管线归档。
- **修复 Android 默认字体在运行中变成其他字体**：由 `fonts.xml` 建立的索引只有别名，不含 Roboto 等真实族名；索引建立后仍先直探字体文件，并保留按文件名的查找，之后首次用到的字重、斜体与 `monospace` 不再落到无关字体。`fonts.xml` 解析支持 API 31+ 带 `<axis/>` 子元素的可变字体。

## [0.3.4] - 2026-12-21

`0.3` 系列的第 4 个补丁版，对 Android 与 iOS 平台后端、Metal / OpenGL ES / Vulkan 渲染管线、系统字体冷启动、高频触控/输入法/无障碍与前后台内存管理进行了全链路极限性能优化。

### 性能优化

- **iOS Metal 零编译冷启动与 Apple TBDR 帧缓冲压缩**：
  - `build/compile-metal-shaders.py` 与 `AwAUI.Rhi.Metal` 新增预编译 `IosAppleMetallib`、`IosSimulatorAppleMetallib` 与 `IosSimulatorMetallib`，按平台分支裁剪并直接加载对应 `.metallib`，消除 iOS 冷启动 150–400 ms 的运行时 MSL 源码编译；`MTLBinaryArchive` 在 iOS 上持久化至 `Library/Caches/awaui-metal-cache` 并关闭无用的 LCD 双源混合能力位。
  - 新增 `GpuSwapchain.PrepareForFrame(bool needsFramebufferRead)`，`MetalSwapchain` 在支持片上 Framebuffer Fetch 且无 `backdrop-filter`/截帧的常规帧启用 `CAMetalLayer.framebufferOnly = YES`，打开 Apple GPU 无损帧缓冲压缩与片上 Tile Memory 优化。
- **Android OpenGL ES 直绘默认帧缓冲、特化管线与着色器二进制缓存**：
  - `AwAUI.Rhi.Gles` 新增默认帧缓冲（FBO 0）直绘快路径，消除每帧离屏 RGBA8 FBO 分配与全屏 `glBlitFramebuffer` 拷贝，大幅降低 Adreno / Mali TBDR 显存带宽；追踪当前绑定的 `EGLSurface` 消除每帧双 `eglMakeCurrent`，缓存表面尺寸消除稳态每帧 4 次 `eglQuerySurface` IPC，并跳过 `eglSwapBuffers` 后的冗余 `glFlush()`。
  - 新增轻量 `QuadFast` / `QuadFilter` / `QuadGlass` 与按需惰性编译、支持 `GL_EXT_shader_framebuffer_fetch` / `GL_ARM_shader_framebuffer_fetch`、接入 ES 3.0 `glProgramBinary` 磁盘缓存与 `glInvalidateFramebuffer`；升级 UBO 为 64 KB 对齐 Ring + `glBindBufferRange`，`UploadTexture` 改用 `ArrayPool<byte>.Shared`，并实现 `GlesDevice.TrimMemory`。
- **Vulkan 管线缓存落盘与显存回收**：`VulkanDevice` 接入 `VkPipelineCache` 磁盘持久化（按设备 UUID 与 SPIR-V 指纹校验）与 `TrimMemory` 空闲上传块/回读池回收；`VulkanSwapchain` 缓存窗口表面特性查询。
- **iOS ProMotion 120Hz 帧钟、窗口缓存与零分配交互**：
  - `IosFrameClock` 改为 2 帧空闲宽限后才暂停 `CADisplayLink` 并补齐跨线程安全，消除连续滚动/动画期间每帧切换 `Paused` 导致的 ProMotion 120Hz 降档抖动；`IosWindow` 缓存 `ClientSize`/`RenderScale` 与软件回退 `CGColorSpace`。
  - `IosInput` 用 16 槽位内联值类型表替代 `ConditionalWeakTable<UITouch, StrongBox<long>>`，限制 `GetPredictedTouches` 仅用于 Apple Pencil、`GetCoalescedTouches` 仅用于 `Moved`；`IosAccessibilityBridge` 改为按 `node.Id` 增量复用与属性 diff；`IosNativeViewSlot` 增量缓存几何状态；`IosHapticsService` 池化复用触觉反馈生成器。
- **Android 帧钟、触控 JNI 削减、硬件层原生视图平移与无障碍内存收敛**：
  - `AndroidWindow` 缓存 `Choreographer`、`Action` 委托、`InputMethodManager`、`ClipboardManager` 与 `CursorAnchorInfo` 临时对象；无输入框聚焦时跳过 `AndroidTextMenu` 的 Java `GestureDetector`；软件提交在连续步幅下合并为单次 `Buffer.MemoryCopy`。
  - `AndroidInput` 将 `GetPointerId`/`GetToolType` 提升出 `ACTION_MOVE` 历史循环并放入栈上 `Span<int>`，大幅削减 120Hz/240Hz 触控 JNI 调用；`AndroidNativeViewSlot` 尺寸不变时改用硬件层 `TranslationX`/`TranslationY` 消除滚动期间 `ViewGroup` 重排；`AndroidAccessibilityBridge` 剪枝失效节点 ID 并及时释放临时 JNI `Rect`/`CollectionItemInfo` 包装对象。
- **双端字体 O(1) 冷启动、局部窗零分配文本编辑与生命周期保活**：
  - `SystemFontProvider` 新增 `TryFindFontFile` 与 `TryBuildFamilyIndex` 扩展点：`IosSystemFontProvider` 支持单族 CoreText 直查与静态回退族名数组（跳过冷启动 300+ 字面全枚举与 5 目录递归）；Android 支持常用系统字体直探与 `/system/etc/fonts.xml` 快速建表。
  - `MobileTextInputEditing` 改用 `StringInfo.GetNextTextElementLength(ReadOnlySpan<char>)` 消除字素枚举子串分配与 $O(N^2)$ 退化，并新增 `ITextInputClient` 局部窗口重载接入 Android/iOS 输入法，长文档编辑避免整篇文档拷贝。
  - 前后台切换不再对存活的 Metal / EGL 上下文双倍清空 GPU 缓存：`IosWindow` 后台保留 Metal 纹理，`AndroidSurface` 先经 `OnReleasing()` 销毁 `EGLSurface` 而保活 `EGLContext` 与图集；`UIHost.OnLifecycle(Background)` 温和回收空闲缓冲，`UIHost.OnMemoryPressure()` 联动 `TrimMemory(aggressive: true)` 一并释放 GPU 缓存、文本缓存与 32 MiB CPU 解码图片池。

## [0.3.3] - 2026-12-21

`0.3` 系列的第 3 个补丁版，修复 Android 端与跨线程重建场景下可能导致的帧时钟永久锁死问题。

### 修复与改进

- **修复 Android 帧时钟跨线程调用或异常时永久卡死**：`AndroidFrameClock.Request()` / `Cancel()` 在非主线程调用时自动封送回主 `Looper` 的 `Handler`，避免直接访问 `ThreadLocal` 的 `Choreographer.Instance` 抛出 `IllegalStateException`；并在 `PostFrameCallback` 抛出异常时复位 `_pending`，防止后续帧请求被永久短路。
- **加固 `UIRoot` 跨线程调度与帧请求恢复**：`ScheduleRebuild`、`ScheduleBinding`、`ScheduleVisualBinding`、`ScheduleComposite` 在非 UI 线程调用时自动封送到 `_dispatcher`；`RaiseFrameRequested()` 在订阅回调抛出异常时复位 `_frameRequested`，防止渲染循环被永久锁死。

## [0.3.2] - 2026-12-21

`0.3` 系列的第 2 个补丁版，新增零反射、NativeAOT 安全的 `.awaui` `@inject` 指令与纯 C# 只读 `partial` 属性 `[Inject]` 依赖注入支持，并深度优化服务解析热路径与内置容器性能。

### 新特性

- **`.awaui` `@inject` 指令（#54）**：
  - 标记编译器与源生成器新增 `@inject <Type> <PropertyName>` 文件级指令，支持泛型（如 `ILogger<Home>`）、嵌套泛型、元组、数组、可选服务（`T?`）、逐字标识符与可选尾部分号，并对非法语法与重复属性名报告 `AW4007`。
  - 生成 `protected` 只读 `[MethodImpl(AggressiveInlining)]` 属性（带 `#line` 映射与 `SourceMapping`，不作为组件 Props 参与 `PropsEqual`/`AdoptProps`，零静态字段不影响热重载），并在组件骨架中自动投影以支持 `@bind="Store.Prop"` 识别 `State<T>`。
  - `AwAUI.LanguageServer` 与 Rider 插件（`AwAuiLexer`）同步补齐 `@inject` 指令补全、骨架投影、语义高亮与词法着色。
- **纯 C# `[Inject]` 只读 `partial` 属性源生成（#54）**：
  - `AwAUI.UI` 新增 `[Inject]` 特性（零外部依赖）；`AwAUI.Generators` 新增 `ComponentInjectGenerator`，严格面向 C# 13+ 只读 `partial` 属性（如 `[Inject] protected partial ILogger Logger { get; }`、`[Inject] protected partial IAnalytics? Analytics { get; }`，含可空值类型、泛型嵌套类及 `.awaui.cs` 代码后置）生成零反射、零载体字段的内联实现；对非 `partial`、可写（含 `set`/`init`）、静态、索引器或非组件类型目标明确报告 `AW1015` 编译错误。
- **自动 `Context.Provide<T>` 回落与完整生命周期语义（#54）**：
  - 服务查找顺序为「最近祖先 `ServiceProviderBoundary` / `ServiceScopeBoundary` → `UIHost` → `Application.Current`」，未命中时自动回落到祖先 `Context.Provide<T>` 并登记响应式订阅。
  - 同一组件生命期内 `Transient` 服务保持实例稳定，支持 `OnMount` / `OnUnmount` 期间读取，未挂载（如构造函数）提前访问抛出清晰异常。

### 性能优化

- **零 Props 载体开销与 O(1) 代次校验快路径（#54）**：注入缓存全部挂接在懒分配的 `ComponentObserver` 上，未挂载 Props 载体零新增字段；单服务走零数组分配直通快路径，多服务走槽位数组；以泛型 `NullSentinel<T>` 缓存可选服务的 `null` 结果；通过 `UIRoot` 边界/上下文计数在无祖先边界时跳过祖先链遍历，并在局部状态重建后经 `BuildSeq` 自动重登记祖先边界响应式依赖。
- **移除 `ServiceProviderContext` 热路径弱表与优化 `AwAuiServiceProvider`（#54）**：`UIHost` 与 `Application` 直接持有内部容器字段取代 `ConditionalWeakTable`；`AwAuiServiceProvider` 内部注册表改用 `FrozenDictionary<Type, ServiceEntry>` 直接命中主条目，实例槽改用直接 `object?[]` + `Volatile.Read` 无锁快路径（消除每服务 `InstanceSlot` 堆分配）。

## [0.3.1] - 2026-12-21

`0.3` 系列的第 1 个补丁版，补齐只读文本编程式选区、持久高亮与触摸选择体验，修复 `Popup` 零面积锚点被误隐藏并新增矩形锚定能力，并完善 Windows 扩展标题栏拖动坐标与示例文档指引。

### 新特性

- **只读文本选择 API、持久高亮与触摸选择（#147）**：
  - `TextSelection` 新增编程式选区 `Select(Element, int start, int end)`、跨段落 `Select(Element anchorElement, int anchorOffset, Element focusElement, int focusOffset)`、`ExtendToPoint(Point viewportPoint, bool moveStart = false)`、`SelectionChanged` 事件、`AnchorElement` / `AnchorOffset` / `FocusElement` / `FocusOffset` 属性，以及视口坐标系几何查询 `TryGetSelectionRects(Element, List<Rect>)`、`GetSelectionBounds()` 与 `TryGetSelectionEndpoints(out Rect startCaret, out Rect endCaret)`。
  - 新增只读文本持久高亮 `TextHighlightSpan`（支持底色与可选文字色），提供命令式（`TextSelection.SetHighlights` / `GetHighlights` / `ClearHighlights` / `ClearAllHighlights`）与声明式（`Text.HighlightSpans` / `TextBlock.HighlightSpans` / `Paragraph` / `SelectableTextBlock`）两套入口，独立于活动选区绘制且仅标脏覆盖层（零布局、零段落重建）。
  - 支持触摸长按选词（`EnableTouchSelection`，默认开启）、长按后直接拖动按词扩选、轻点清除已有选区，并内置可拖拽起止选择手柄（`ShowTouchHandles`，默认开启；应用亦可关闭内置手柄并基于 `TryGetSelectionEndpoints` + `ExtendToPoint` 自绘）。
- **`Popup` 支持矩形与虚拟锚点定位（#148）**：`AwAUI.Controls.Popup` 新增 `AnchorRect`（`Rect?`）与 `VirtualAnchor`（`Func<Rect>?`），优先级为 `VirtualAnchor > AnchorRect > Anchor`，无需创建临时占位元素即可直接按窗口坐标矩形（如文本选区包围盒或光标矩形）定位弹出层。

### 修复与改进

- **修复 `Popup` 零面积锚点被静默隐藏（#148）**：将 `Popup.TryReadAnchor` 从严格面积交集（`!rect.Intersect(clip).IsEmpty`）改为分轴裁剪判定（正尺寸轴保持开区间、零尺寸轴使用闭区间，并校验非空有限裁剪区与非负有限锚点矩形），`0×0`、`0×H`（光标）、`W×0` 锚点在可视区域内可正常打开弹出层，滚动出裁剪区外仍按预期隐藏。
- **修复只读文本拖选与手势竞技场并发冲突（#147）**：为 `SwipeGestureRecognizer`、`PanGestureRecognizer`、`EdgeSwipeGestureRecognizer` 与 `LongPressGestureRecognizer` 接入选区抑制协作，调整 `InputManager` 中手势与文本选择的移动/抬起及滚动接管顺序，防止水平滑动/拖动翻页与文本拖选同时触发。
- **完善 Win32 拖动坐标与扩展标题栏示例（#149）**：
  - `Win32Window.BeginDragMove()` 与 `BeginDragResize()` 发送 `WM_NCLBUTTONDOWN` 时改由 `GetCursorPos` 打包真实屏幕物理坐标（`Win32WindowChromeLogic.PackScreenPointLParam`），兼容多屏负坐标与最大化下拉还原。
  - 将 `samples/WorkspaceApp` 迁移至 `WindowDecorations.ExtendClientArea` + `data-window-region` 推荐写法（移除会降级 `caption` 命中的 `@onpointerdown`），补齐 `samples/TitleBarDemo` 的 Win11 拖顶自动最大化/贴边分屏验收项，并明确 `WindowDecorations.ExtendClientArea` 与 `WindowDecorations.None` 的 API 注释说明。

## [0.3.0] - 2026-12-21

AwAUI 0.3.0 正式版发布。本版本整合了 `0.3.0-preview.1` 与 `0.3.0-preview.2` 的全部新特性与平台补齐，包括零配置 `AwAppBuilder` 与各平台单包入口、统一 `Platform` 服务层、跨桌面/浏览器/移动端的内嵌与远程 DevTools、Wayland 分层窗口与 WPE WebKit、OpenType `COLRv1` 彩色字形、自定义渐进式 `IMediaDataSource` 媒体数据源以及文本编辑/剪贴板/输入法组合事件，并修复首帧前配置阶段的停靠 DevTools 包装与发布流程问题。

### 核心亮点（相对 0.2.27）

- **零配置构建器与各平台单入口包（#117–#119）**：`AwAppBuilder.Create().Run<MainPage>(args)` 一行即可启动应用，默认自动选择平台后端、GPU 渲染（自动回退软件渲染）、系统字体与 Fluent 主题；新增 `AwAUI.Desktop.App`、`AwAUI.Browser.App`、`AwAUI.iOS.App`、`AwAUI.Android.App`、`AwAUI.HarmonyOS.App` 统一入口包与共享 `AppBuilder<TSelf>`。
- **统一平台服务入口 `Platform` 与跨端能力补齐（#113、#121、#124、#140、#144）**：组件、窗口与宿主统一暴露永不为 null 的 `Platform`（对话框、文件选择器、剪贴板自定义格式、文件管理器定位、分享、通知、托盘、全局快捷键、触觉反馈等），补齐 Linux Flatpak / Snap 沙箱托盘与邮件分享附件、AT-SPI 文本导航、Windows/macOS/Android/iOS/HarmonyOS 原生能力。
- **全端 DevTools（#118、#121、#124）**：支持桌面独立窗口与浏览器/移动端内嵌停靠面板（`UseDevToolsPanel()`）、移动端回环远程调试（`UseRemoteDevTools()`），Release 构建默认裁剪诊断程序集。
- **渲染、文本与媒体能力增强（#114–#116、#123、#133、#141–#143、#145）**：支持 Wayland 桌面分层窗口与 Vulkan 呈现、原生 Wayland WPE WebKit、OpenType `COLRv1` 彩色字形渲染、自定义渐进式媒体数据源 `IMediaDataSource` 无落盘 Seek 播放、Windows WebView2 `UserAgent`、文本编辑/剪贴板/输入法组合与双击事件，以及软件渲染 `clip-path` 遮罩复用与首帧前宿主配置优化。

### 本版最终修复（相对 `0.3.0-preview.2`）

- **首帧前配置回调中的 `DevToolsDockHost` 包装修复**：`UIRoot` 暴露内部 `PendingRoot`，`UIHost.Mount` 在首帧前配置阶段支持无提前建帧地替换待挂载根，`DevToolsDockHost.TryAttach` / `Attach` 同步识别 `PendingRoot`，修复桌面构建器请求停靠模式（`DevToolsPanelMode.Docked`）时未能包装根节点的问题。
- **架构测试与回归验证**：将 `AwAUI.Media.IMediaDataSource` 加入架构接口白名单，补充 `ItemsRepeater` 多列虚拟网格（`Lanes=10/8/6/4`、缩放、Fluent 主题、滚轮滚动）回归测试矩阵。
- **IDE 插件商店发布工作流修复**：预发布版本不再向 VS Code / Open VSX / Visual Studio 商店抢占正式版 `X.Y.Z` 版本号，并在目标版本已存在时降级告警而非阻断后续商店发布。
- **文档更新**：移除 README 与入门指南中的 0.3 预览版 `--prerelease` 提示。

> 完整的预览阶段细项、行为变更、旧 API 迁移表与验证范围请参见下方 `0.3.0-preview.2` 与 `0.3.0-preview.1` 章节。

## [0.3.0-preview.2] - 2026-12-21

`0.3.0-preview` 系列的第 2 个预览补丁版，新增 OpenType `COLRv1` 彩色字形渲染、自定义渐进式媒体数据源（`IMediaDataSource`）无落盘播放与 Seek、以及文本编辑/剪贴板/输入法组合事件，并修复 Windows WebView2 `UserAgent`、Linux Flatpak/Snap 沙箱托盘与分享及多处渲染稳定性与性能问题。

### 新特性

- **COLRv1 彩色字形（#142）**：支持 OpenType `COLR` v1 绘制图（BaseGlyphList、LayerList、ClipList 与全部 32 种绘制格式：纯色、线性 / 径向 / 扫掠渐变及其 pad / repeat / reflect 延伸、PaintGlyph、PaintColrGlyph、平移 / 缩放 / 旋转 / 错切 / 仿射变换与全部 28 种合成模式），Fedora 等发行版自带的 COLRv1 版 Noto Color Emoji 不再显示为空白。软件与 GPU 后端都能绘制：字形按设备字号与 1/4 像素子像素位置光栅化成预乘 RGBA 位图后缓存，再走已有的彩色位图路径，没有新增着色器。来源优先级为 COLRv1 → COLRv0 → 位图（sbix / CBDT）→ 轮廓；尊重 ClipBox、CPAL 调色板与前景色（调色板索引 0xFFFF 取文字颜色），只有引用前景色的字形才按文字颜色分别缓存。成环、过深或指数级展开的绘制图与损坏的偏移不会抛异常，绘制图无效时回退到下一个来源。可变字体的 Var* 格式目前按默认实例求值（字形轮廓本身仍按当前变体取）；插值与合成在 sRGB 空间进行（与 Skia、FreeType 一致）。COLR / CPAL 解析由文本栈与渲染器共用一份实现。
- **自定义渐进式媒体数据源与无落盘 Seek 播放（#143）**：
  - `AwAUI.Media` 新增 `IMediaDataSource` 异步随机/渐进读取契约、`MediaSource.FromDataSource(...)`（支持 `ownsDataSource` 所有权释放语义）与 `MediaCapabilities.CustomDataSource` 能力位，明确区分“等待数据就绪”与真实 EOF（返回 `0`），并保持既有 `FromStream` / `FromFile` / `FromUri` API 100% 兼容。
  - 新增零外部依赖、Native AOT 安全的本地回环（`127.0.0.1:0`）HTTP/1.1 Range 桥接（`LoopbackMediaDataSourceHost` / `MediaDataSourceSession`），使用 128-bit 加密随机路径 token、64 KB `ArrayPool<byte>` 有界分块，支持 `HEAD` / `GET` / `200` / `206 Partial Content` / `416` 及未知长度分块传输，并在客户端断连、切源或销毁时立即取消进行中的 `ReadAsync`。
  - 统一接入 Windows / macOS / Linux / Android / iOS / HarmonyOS 与 Headless 后端；Browser 后端遇到 `DataSource` 时返回明确的不支持错误，绝不静默退回完整落盘。
- **文本编辑、剪贴板、输入法组合与双击事件**：`AwAUI.UI` 与 `.awaui` 标记编译器新增 `DoubleClick`（`PointerEvent.ClickCount`）、`SelectionChange`（`TextSelectionEvent`）、`Copy` / `Cut` / `Paste`（`ClipboardEvent`）与 `CompositionStart` / `CompositionUpdate` / `CompositionEnd`（`CompositionEvent`、`KeyEvent.IsComposing`）事件支持。

### 修复与改进

- **Windows 端 WebView2 支持设置 `UserAgent`（#145）**：在 `AwAUI.WebView.Win32` 中补充 `ICoreWebView2Settings2`（IID `EE9A0F68-F46C-4E32-AC23-EF8CAC224D2A`，vtable slot 21/22），在初始化设置阶段应用 `WebViewCreationOptions.UserAgent`，并在旧版运行时不支持该接口时安全降级。
- **渲染器稳定性与性能改进（#123、#133、#141）**：
  - 嵌套显示列表回放加入深度上限保护，防止异常深层嵌套导致栈溢出（#141）。
  - GPU 设备资源失效时不再永久关闭外部互操作，正确发出重导入信号并恢复 teardown 通知（#123、#133）。
  - 软件渲染器跨帧复用 `clip-path` 遮罩缓冲；桌面端将宿主配置提前至首帧挂载前执行，降低首帧构建开销。
- **Linux 托盘在 Flatpak 沙箱里不显示（#140）**：沙箱没有 `--own-name` 权限时申请不到 `org.kde.StatusNotifierItem-<pid>-<n>`，之前仍以这个名字向 watcher 注册，面板找不到条目；现在改用连接的唯一名注册，只需要 `--talk-name=org.kde.StatusNotifierWatcher`。
- **Linux 分享在 Snap 沙箱里带不出附件（#144）**：snap 的 `/tmp` 是私有的，临时目录下的附件 fd 被 Email portal 以 `InvalidArgument` 拒绝（"Invalid attachment fd passed: stat /tmp/…: No such file or directory"）；之前只有 Flatpak 会复制后重试，snap 里改走基础快照里的 `xdg-email`（`snapctl user-open` 的垫片，不认 `--subject` 等选项）同样失败，`ShareAsync` 返回 false。现在 snap 里（有 `$SNAP`）把附件复制到 `$SNAP_USER_COMMON/awaui-share/`（`~/snap/<快照名>/common`，沙箱内外路径相同）后再经 portal 发送一次。
- **Linux 分享在 Flatpak 沙箱里带不出附件（#140）**：沙箱私有路径（例如 `/tmp`）下的附件 fd 被 Email portal 以 `InvalidArgument` 拒绝，之前改走沙箱里的 `xdg-email` 后同样失败，`ShareAsync` 返回 false；现在把附件复制到应用缓存目录（`~/.var/app/<应用 id>/cache/awaui-share/`）后再经 portal 发送一次。
- **CLI 版本号输出（#138）**：`awaui --version` 现输出包含预发布后缀的完整包版本号。

### 测试与 CI

- 新增 Win32 WebView2 裸 COM vtable mock 回归测试（#145）、慢速渐进式 `IMediaDataSource` 播放/Seek/取消测试（#143）及文本编辑/剪贴板/输入法事件测试。
- CI 冒烟流程支持安装 `--prerelease` CLI 构建（#132）；补充真实 KDE/GNOME 托盘与邮件分享以及 Android API 24–29 运行验证记录（#139），并修复多处并行测试与超时稳定性问题（#131、#134–#137）。

## [0.3.0-preview.1] - 2026-12-19

0.3 的第一个预览版。主线是简化上手：应用构建器默认零配置，每个平台一个入口包，平台能力统一收到 `Platform` 一个入口下，DevTools 覆盖到浏览器与移动端。旧入口仍可使用，但已标记 `[Obsolete]`，迁移方式见下文。预览期间 API 仍可能调整。

### 新特性

- **零配置的 `AwAppBuilder`（#117）**：组合根只需 `AwAppBuilder.Create().Run<App>(args)`。默认按当前 OS 选择平台、使用 GPU 渲染（不可用时自动回退软件渲染）、系统字体与默认整形器，没有其他主题通过 `AppTheme` 声明接管时套用 Fluent。框架统一解析 `--software` / `AWAUI_RENDERER=software` 与 `--devtools` / `AWAUI_DEVTOOLS=open`（新增 `AppTheme`、`AppLaunchOptions`）。`-p:AwAUIGpuRenderer=false` 可在只需软件渲染的发布中裁掉 GPU 后端。
- **`Run<TRoot>()` 单窗口入口（#118）**：`AwAppBuilder.Create().Run<MainPage>(args)` 不再需要 `Application` 子类；根组件在平台初始化后于 UI 线程构造，标题默认取入口程序集名，窗口居中，可选的 `Action<WindowOptions>` 最后执行。需要构造参数时用 `Run(args, context => new MainPage(...))`。
- **`AwAUI.Desktop.App` 桌面入口包（#118）**：一个包引用带上 AwAUI 运行时与 Windows / macOS / Linux 三个后端；构建、`deps.json`、发布与 NativeAOT 输出只保留目标平台（有 RID 按 RID，否则按构建机 OS），`-p:AwAUIDesktopTargetOS=All` 保留全部后端。单独引用 `AwAUI.Desktop.Windows / macOS / Linux` 的写法不变。
- **共享的 `AppBuilder<TSelf>` 与各平台入口包（#119）**：样式表、字体、渲染器、DevTools、`ConfigureHost`、`ConfigurePlatform` 与默认 Fluent 主题由 `AwAUI.Hosting` 中的 `AppBuilder<TSelf>` 统一提供，`AwAppBuilder` 公开 API 不变。新增 `AwAUI.Browser.App`（`BrowserAppBuilder.Create().RunAsync<MainPage>(args)`，WebGL2，内置 Noto Sans，`UseFallbackFont(...)` 追加回退字体）、`AwAUI.iOS.App`（`IosAppBuilder`，Metal）、`AwAUI.Android.App`（`AwAUIActivity` / `AndroidAppBuilder`，OpenGL ES 3）与 `AwAUI.HarmonyOS.App`（`OhosAppBuilder.Init(...)`，OpenGL ES 3）。新增 `UseShadcnTheme()`（`AwAUI.Shadcn`，各平台构建器通用）。`Application` 新增 `CreateMainView()` / `ConfigureMainWindow(...)`：桌面端放进主窗口，浏览器与移动端作为整个视图，跨端 `App` 不再需要 `switch (Lifetime)`。
- **统一平台服务入口 `Platform`（#121）**：组件、`Window`、`UIRoot`、`Application` 与 `UIHost` 上的 `Platform` 属性返回 `PlatformServices`。服务属性永不为 `null`，平台没有实现时返回 `IsSupported == false` 的占位实现；从窗口或组件取得的文件选择器与消息框自动以该窗口为 owner。新增 `DialogService`（`Platform.Dialogs`，消息框 / 确认框）、`AppPaths`（`Platform.Paths`）、`Launcher.RevealAsync`、`StorageProvider.PickFilesAsync` / `PickSaveFileAsync` / `PickFolderAsync`（返回区分完成 / 取消 / 不支持 / 失败的 `PickerResult<T>`）与 `Capabilities`、剪贴板 `SupportedFormats` 与自定义格式（`GetDataAsync` / `SetDataAsync`）。`Platform.Get<T>()` 取代 `GetService` / `GetFeature` 两条查询通道。`UseHosting` / `UseServiceProvider` 可用于所有平台构建器，内置容器默认注册平台服务（`AddPlatformServices`）。
- **平台能力补齐（#121、#124）**：
  - 消息框：Windows `MessageBoxW`、macOS `NSAlert`（有窗口时为 sheet）、Linux zenity / kdialog、浏览器 `alert` / `confirm`、iOS `UIAlertController`、Android `AlertDialog`、HarmonyOS ArkTS `showDialog`（经宿主回调表 `OhosHostCallbacks`）。
  - 在文件管理器中显示：Explorer、Finder、FileManager1（退回打开父目录）。
  - 自定义剪贴板格式：Win32 注册格式、macOS pasteboard 类型、X11 任意目标（含 INCR）、Wayland MIME 类型。
  - Wayland 与 X11 对齐：HTML / 自定义 MIME 剪贴板、`xdg-open` 与 portal `OpenURI`、`wp_cursor_shape_v1` 光标、portal Settings（含变更事件）、portal GlobalShortcuts（GTK 宿主同样使用）。
  - 分享：Windows 10+ `DataTransferManager`（文本与链接）、macOS `NSSharingServicePicker`、浏览器 Web Share；Linux（X11 / Wayland / GTK 宿主）映射为撰写邮件，优先 xdg-desktop-portal `org.freedesktop.portal.Email`（附件以只读 fd 传递），退回 `xdg-email`；Android 普通文件路径经内置的只读 `AwAUIFileProvider` 分享，不需要 AndroidX。
  - Linux AT-SPI：两个桥共用一份内省与属性实现，Wayland 桥实现全部已声明的方法；新增按字符、词、句、行的文本导航（`GetTextAtOffset` 等）；增加真正的 AT-SPI 应用对象，窗口框架的 Active 状态跟随窗口激活；辅助技术写入的值（SetValue、插入 / 删除）按用户编辑处理。
  - Linux 托盘菜单改由 `LinuxDBusMenuModel` 提供（与原生菜单栏同一模型），条目 ID 稳定，只改属性时发送 `ItemsPropertiesUpdated`。
  - 消息框的是 / 否按钮在 Android、iOS、macOS 上按界面语言本地化（共享表 `MessageBoxButtonLabels`）；macOS 的默认按钮文字取 AppKit 自身的字符串表。
  - `awaui-harmony-app` 模板带上与 `HostShell` 相同的 NAPI / ArkTS 宿主代码并把 `OhosHostCallbacks*` 交给 `OhosAppBuilder`，模板应用因此可以使用消息框、剪贴板、分享、`Launcher`、触觉反馈、通知等宿主服务。
- **DevTools（#118、#121、#124）**：
  - `UseDevToolsPanel()`（`AwAUI.DevTools` 包，入口放在各构建器自己的命名空间里）：桌面默认打开独立面板窗口；浏览器与移动端停靠在应用视图内，宽屏横向停靠右侧、否则停靠底部，并显示浮动按钮。移动端三指轻触开关面板；浏览器用 `Alt+Shift+D` 开关，页面地址带 `?devtools` 时随页面打开。
  - `UseRemoteDevTools()`：移动端应用在设备回环地址（默认端口 9230）上开放 DevTools 协议，电脑经 `adb forward` / `hdc fport` / `iproxy` 转发后连接；新增桌面连接工具 `samples/_tools/RemoteDevTools`。浏览器不能监听端口，只能使用页面内面板。
  - 开发会话在回环 WebSocket 上开放窗口的完整 DevTools 协议，新增 `awaui debug devtools` 与 `awaui debug call <方法> [--params JSON]`；IDE 中 F5 启动的热重载调试会话也会登记，`awaui debug` 可以检查。
  - 带 DevTools 的项目模板只在 Debug 构建引用 `AwAUI.DevTools`（`#if DEBUG` 包住 `UseDevToolsPanel()`），Release 构建与 `dotnet publish` 输出里没有 DevTools 程序集。
- **打包（#121）**：`AwAUI.Media.Desktop` 与 `AwAUI.WebView.Desktop` 不再在构建时绑定 OS，改为运行时选择后端；Android 与 iOS 的 Media / WebView 包加入发布流程。
- **示例**：新增 `samples/MobileServices`（iOS / Android 平台服务验收页：消息框、分享、剪贴板、触觉反馈、打开链接）与 `samples/_tools/RemoteDevTools`。
- **Wayland 桌面分层窗口与 Vulkan 呈现（#114）**：可选的 layer-shell 角色与输出选择、背景区域与按帧节奏提交、合并表面状态、复用已释放的共享内存缓冲；Linux 组合根可选 Vulkan，RHI 跟踪表面生命周期、损伤区域与呈现完成，处理交换链退役与设备丢失；窗口可声明原生输入区域（GTK / X11 同步）。
- **原生 Wayland 窗口内嵌 WPE WebKit（#116）**：Wayland 上的 WebView 改用 WPE WebKit（GTK 与 X11 仍用 WebKitGTK），支持临时会话、脚本消息、文件输入、快照与按刷新率呈现；新增 Linux WebView 冒烟测试。
- **CSS `cursor: move`（#115）**：映射到各平台原生的移动光标（Win32 `IDC_SIZEALL`、X11 `XC_fleur`、macOS HIServices move 光标、浏览器 `move`、HarmonyOS `PointerStyle.MOVE`），之前会回退为箭头。
- **`.awaui` 语义高亮**：语言服务器为标记、内嵌 C# 与 CSS 提供更完整的语义着色。

### 行为变更

- 从未调用 `UseGpuRenderer()` 的应用现在默认使用 GPU 渲染；没有主题的应用现在套用 Fluent（`AppTheme.Use(AppTheme.None)` 关闭）。
- 所有入口包在 Debug 以外的配置中默认 `AwAUI.Diagnostics.Enabled=false`：DevTools、Agent 与 `UseDevToolsPanel()` 直接跳过，NativeAOT 会裁掉面板。之前浏览器与移动端的 Release 构建仍保留诊断。需要时用 `-p:AwAUIDiagnostics=true` 保留。
- Linux AT-SPI 的文本偏移改为 Unicode 码点（AT-SPI 规范的约定），影响 Text、EditableText 接口与 `text-changed`、`text-caret-moved` 事件；之前为 UTF-16 码元。文本变更改为发送 `text-changed:insert` / `delete`，X11 的 `Text.GetText(start, -1)` 返回到末尾的文本。
- GTK 后端定位为嵌入宿主（在 Wayland 上承载 WebKitGTK 等 GTK 原生控件），不作为第三个通用 Linux 后端。

### 修复与改进

- **Linux 系统文件选择器（#113）**：Wayland、GTK 与 X11 优先使用带父窗口的 desktop portal，区分“取消”与“服务不可用”，对话框随所属窗口关闭，必要时退回桌面辅助程序。
- **单实例转发**：Windows 上主实例的命名管道改为在 `TryAcquire` 返回前同步创建；之前线程池繁忙时紧接着启动的第二实例可能连不上，参数丢失。
- **NetWasm 构建恢复（#120）**：补上 NetWasm 桥缺失的 `SetColorScheme` / `SetThemeColor` / `WindowControlsOverlay`；NetWasm 示例只在 `dotnet publish` 时使用 O2，Release 构建不再耗时 25 分钟以上。
- **GLES**：`GlesFormats.Blend` 对设备不支持的 `Max` 与 `LcdDualSource` 混合状态明确抛出 `NotSupportedException`（渲染器不会请求它们）。
- **Linux 拖放与剪贴板的 `text/uri-list`**：编解码不再依赖宿主 OS 的路径规则。
- **Windows 系统字体目录**：只有真正的 `%WINDIR%\Fonts` 走注册表快速路径，之前任何名为 `Fonts` 的目录都会被当作系统字体目录。
- **热重载**：语言服务器的回退项目上下文补上 BCL 引用（之前热补丁编译报 CS0246）；热重载中的内联 SVG 图像恢复显示。
- **IDE 插件**：VS Code、Rider 与 Visual Studio 改为设置 `AWAUI_HOTRELOAD`。
- **示例**：`WebViewDemo` 不再以不同的全局属性重复构建引用树（Windows 上并行构建会争用同一输出文件）。

### 测试与 CI

- CI 重新跑通三个 OS 的完整测试；修复多处只在繁忙 runner 上出现的不稳定测试（并行测试共享的全局状态、计时精度与时间上限、一次性分配尖峰、CRLF 检出），均按原因修复，没有加重试。
- CI 测试步骤加 `--blame-hang-timeout 20m`：测试挂起时报出测试名并失败，不再等满作业 6 小时上限。
- GPU 一致性测试的输出按目标框架分目录（`tests/TestFiles/Output/Gpu/net10`、`net11`）。
- 新增 Linux 运行时检查 `build/linux-runtime/run.sh`（Docker：AT-SPI 注册表、Xvfb、无头 sway、Orca 与托盘 watcher）。

### 迁移（已标记 `[Obsolete]` 的 API）

| 旧写法 | 改为 |
|---|---|
| `AppBuilder.UseDefaultTextEngine()` | 删除调用（默认文本引擎自动生效）；追加字体用 `ConfigureFonts(...)` |
| `AwAppBuilder.UsePlatformDetect()` | 删除调用（平台检测是默认行为） |
| `AwAppBuilder.Run(Node root)` | `Run<TRoot>(args)`，或 `Run(args, context => root)` |
| `AwApp.Run(...)` | `AwAppBuilder.Create().Run<TRoot>(args)`（或其他平台的构建器）；没有消息循环时用 `AwApp.CreateHost(...)` |
| `Window.StorageProvider` / `Launcher` / `Notifications` / `MenuBar` | `Platform.Files` / `Platform.Launcher` / `Platform.Notifications` / `Platform.MenuBar` |
| `UIRoot.StorageProvider` / `UIRoot.Launcher` | `Platform.Files` / `Platform.Launcher` |
| 环境变量 `AwAUI_HOTRELOAD` | `AWAUI_HOTRELOAD`（旧名仍会读取） |

模板与示例已去掉 `UsePlatformDetect()`、`UseDefaultTextEngine()`、`UseGpuRenderer(preferGpu)`、`UseFluentTheme()` 与手写的 `--software` / `--devtools` 解析。桌面应用可以把三个条件引用的 `AwAUI.Desktop.*` 包换成一个 `AwAUI.Desktop.App`。

### 验证范围

Linux AT-SPI 与托盘（SNI + DBusMenu）在 `build/linux-runtime/` 的 Docker 环境中验证（X11 与 Wayland）。真实桌面宿主在容器里验证（`run.sh --desktop "kde gnome kde-fedora"`）：Debian 13 的 KDE Plasma 6.3 系统托盘与 GNOME Shell 48 + AppIndicator 扩展、Fedora 43 的 KDE Plasma 6.7，各自的 X11 会话与嵌套 Wayland 会话，X11、Wayland 与 GTK 宿主后端（`--probe-backend gtk`，GTK 4；Debian 的 KDE 上另测 GTK 3，GNOME 上用 `--probe-backend gtk3` 只让探针进程用 GTK 3）的托盘图标显示、Activate、菜单标签 / 勾选 / 不可用状态与菜单项回调经真实输入检查；分享经 xdg-desktop-portal（-kde 6.3 / 6.7、-gtk）与 xdg-email 打开 Thunderbird（153 ESR / 158）与 Evolution（3.56 / 3.58）的撰写窗口，KDE 上另以 KMail（24.12 / 26.04，`--kmail`）为 mailto 默认程序经 portal-kde 与 xdg-email 打开撰写窗口，核对主题、正文与附件，portal-kde 6.7 在成功时回应 0，`ShareAsync` 返回 true。Flatpak 沙箱（`--flatpak`，org.freedesktop.Platform 26.08，不开放文件系统、不给 `--own-name`）里在上述三个桌面的 X11 与 Wayland 会话中验证托盘与经 Email portal 以 fd 传附件的分享，验证中发现并修复了托盘注册与附件被拒两个问题（见 Unreleased）。Snap 沙箱（`--snap`，容器以 systemd 为 PID 1，snapd 2.78，core24 上的严格约束 snap）里在 Debian 13 的 GNOME 48 与 Plasma 6.3 的 X11 与 Wayland 会话中验证托盘与经 Email portal 的分享，发现并修复了 snap 私有 `/tmp` 下附件被拒的问题（见 Unreleased）；容器内核没有 AppArmor，snapd 为 partial 约束。观察到的第三方限制：portal-gtk 与 KDE 上没有邮件配置的 xdg-email 经 `mailto:` 传附件，Thunderbird 会忽略；portal-kde 6.3 及更早版本在成功时回应“取消”，`ShareAsync` 返回 false；Flatpak 运行时自带的 `xdg-email`（flatpak-xdg-utils）拒绝非 ASCII 参数；core24 里的 `xdg-email` 是 `snapctl user-open` 垫片，不认 xdg-email 的选项；没有桌面文件的 snap 被 portal 以 AccessDenied 拒绝；KMail 先解码整个 `mailto:` 再拆参数，正文里链接的 `&b=2` 被截掉。iOS 与 Android 的消息框、分享、剪贴板、触觉反馈与打开链接在模拟器上验证，Android 覆盖 API 24、26、28、29 与 35（arm64 Google APIs 模拟器，含经 `AwAUIFileProvider` 分享文件）。以下尚未在真实环境中运行验证：HarmonyOS 真机、真实硬件上的 KDE / GNOME 会话、启用 AppArmor 的系统（例如 Ubuntu 主机）上的 Snap 约束、Fedora 上的 Snap、以 snap 安装的邮件程序、Thunderbird / Evolution / KMail 以外的邮件客户端。

### 文档

- 新增 `docs/getting-started.md`（入门、默认值、各平台入口、DevTools）与 `docs/platform-services.md`（统一入口、各平台支持矩阵），中英文 README 增加快速开始与入口包说明。

## [0.2.27] - 2026-12-18

### 新特性

- **跨平台窗口背景材质与自定义边框/标题栏**：新增 `WindowFrameStyle`、`WindowBackdrop`（含 `WindowBackdropKind`）、`WindowCapabilities` 与窗口扩展属性，并在 Windows（Win32 DWM Mica / Acrylic / Tabbed 与自定义标题栏命中）、macOS（`NSVisualEffectView` 与自定义标题栏交通灯适配）、Linux（Wayland 与 X11）、iOS、Android、HarmonyOS、Browser 与 Headless 平台提供统一实现、能力探测与跨平台回归测试。
- **DevTools 停靠/远程调试打磨与编译期组件诊断（#62）**：完善 `DevToolsDockHost`、`DevToolsPanel`、`RemoteDevToolsSession` 与 `InspectorModel`（新增画面采集与 Network/Console 视图），引入 `ComponentDiagnosticsGenerator` 编译期诊断源生成器；支持按 `Escape` 退出元素拾取、`Inspector` 属性筛选/一键清空，并修正 `Window.Content` 挂载顺序。
- **MVVM 与 DataGrid AOT 零反射绑定 API（#61）**：在 `AwAUI.Mvvm.Binding` 与 `AwAUI.Controls.DataGrid` 中补充基于强类型 getter/setter 委托的 NativeAOT / Trimming 安全绑定重载，消除运行时属性反射依赖。

### 性能与内存

- **Metal RHI 命令编码与资源池化优化**：优化 `AwAUI.Rhi.Metal`（`MetalDevice`、`MetalCommandList`、`MetalSwapchain`）与 `AwAUI.Render`（`FrameEncoder`、`FrameGraph`、`FrameRecorder`、`GpuRenderTargets`）中的渲染描述符与缓冲复用，降低每帧托管与 ObjC 临时对象分配，并补充 `MetalDeviceTests`。
- **CSS 动画与样式失效路径优化**：精简 `CssAnimator`、`RenderPipeline.Animation` 与 `StyleInvalidation` 的脏标记传播范围，避免无关属性触发多余布局或重绘。

### 修复与改进

- **GTK 3 / GTK 4 自绘窗口输入事件转发（#109）**：将指针、滚轮、键盘、焦点与输入法文本事件按绘制区坐标系转发至 `IWindowEvents`，同时保留原生子控件自身的 GTK 事件通道，并在 GTK 3 中以实际分配的内容区尺寸进行布局与命中测试。
- **WebKitGTK 6 截图回读改用 `GdkTexture`（#110）**：按实际加载的 WebKitGTK 版本选择快照 API 与原生对象释放策略，将预乘像素写入目标位图并在正常完成或取消请求时正确回收资源。
- **macOS `WKWebView` 导航后标题变更监听（#60）**：监听 `WKWebView` 的标题属性变更，确保页面导航完成后及时同步最新标题。
- **自定义标题栏交互命中修复（#78）**：修复 `InputManager` 与 `WorkspaceApp` 自定义标题栏中控制按钮点击与拖拽区域冲突的问题。
- **浏览器项目模板内置默认字体（#58）**：在 `awaui-browser-app` 与 `awaui-cross` 浏览器模板中内置 `NotoSans-Regular.ttf` 并修正启动加载逻辑，解决新建浏览器应用首次运行无默认字体的问题。

## [0.2.26] - 2026-12-18

### 新特性

- **GPU 双源混合 LCD 子像素文字渲染（#42）**：新增 `GpuPipelineKind.QuadLcd` 管线、`GpuBlendState.LcdDualSource`（`ONE` / `INV_SRC1_COLOR`）与 `GpuCapabilities.SupportsDualSourceBlend`，`MaskAtlas` 支持按需创建的 RGBA8 LCD 字形图集，D3D11 与 Metal 后端均接入双源混合片元着色器。Windows 上开启 `WindowOptions.TextAntialiasing = TextAntialiasingMode.Auto` 后，D3D11 GPU 窗口现可与软件渲染一致地跟随系统 ClearType 设置与显示器 RGB/BGR 排列；透明窗口、系统背景材质、离屏图层及含透明挖空的区域自动回退灰度。

### 修复与改进

- **DirectWrite 灰度网格对齐按字体 `gasp` 表决定（#56）**：灰度模式下将 `CreateGlyphRunAnalysis` 的网格对齐参数由 `DWRITE_GRID_FIT_MODE_ENABLED` 调整为 `DWRITE_GRID_FIT_MODE_DEFAULT`（ClearType 保持 `ENABLED`），修复 Windows 150% 缩放下 12 px 及以上粗体微软雅黑横画被强行吸附到同一像素行导致发灰粘连的问题。

### 文档

- **中英文 README 补充界面展示截图（#48）**：在 `README.md` 与 `README.zh-CN.md` 中新增 `ShadcnGallery`、`WorkspaceApp`（深色主题）与 `ControlCatalog`（DataGrid）的原生渲染预览截图。

## [0.2.25] - 2026-12-18

### 性能与内存

- **字形缓存快速桶扩容与 O(1) LRU 复用**：`GlyphCache` 快速字面桶上限由 `8` 提升至 `64`，改为 `Dictionary` + 双向链表 LRU 与数组就地复用（`Reuse`），消除多字号/多字重界面下每帧反复驱逐重建桶、O(8,192) 全表扫描及大量 16~48 KB 临时数组分配；引入 `BucketGeneration` 与 `TryGet` 命中时的 O(1) 回填，GPU/软件字形录制热点大幅下降。
- **延后交换链帧缓冲获取**：`GpuRenderBackend` / `GpuRenderTargets` 新增 `TryRenderSurfaceFrame`，将 `swapchain.AcquireNextTexture()` 延后到 `FrameRecorder.Record(...)` 之后，让 CPU 录制与 GPU 呈现并行，不再在帧首提前阻塞于 `CAMetalLayer.nextDrawable`；丢帧时完整保留待上传的图集/LUT/图像脏标记并在尺寸变化时安全重录。
- **Metal 默认三缓冲**：`MetalSwapchain` 默认 `maximumDrawableCount` 由 `2` 调整为 `3`（仍支持通过 `AWAUI_METAL_MAX_DRAWABLES` 环境变量覆盖），消除高刷滚动下的同步等待与掉帧。
- **胶囊描边展平缓存与帧图重排批拷贝**：`FrameRecorder.TryEmitCapsuleStroke` 增加有界 256 项折线展平缓存，避免 Lucide 等矢量图标每帧重复 `FlattenToPolylines`；`FrameGraph.ReorderTarget` 对连续索引段改用 `Array.Copy` 批量搬运。

### 修复与改进

- **DirectWrite 按字体 `gasp` 表选择渲染模式（#56）**：遵循 Skia `SkScalerContext_DW` 行为，依据字体 version 1 `gasp` 表决定是否启用对称抗锯齿（无表时仅在 >20 px 或无 TrueType 指令字体上启用），改善 Windows 150% 缩放下 14 px 及以上 CJK 文本横向笔画糊连与高度不一致问题。

## [0.2.24] - 2026-12-17

### 性能与内存

- **散点圆批量整帧复用**：实心 `FillCircles` / `FillCircleInstances` 批次加入 `RetainedPrimitives` 相同帧复用；`ScatterChart` 改用可复用的圆实例缓冲（最多 1024 个/批）替代每批 128 个的栈分配，使交替色散点也能命中复用。M4 上静态散点单线程帧耗时由约 3.0 ms 降至约 45 µs。
- **小遮罩直写光栅化**：新增 `Rasterizer.FillMask`，圆角柱、小圆遮罩与条带填充直接写入覆盖率缓冲，省去稀疏块位图维护、虚调用与中间行拷贝；`DrawLine` 通过 `static abstract` 接口成员按稀疏/稠密行跟踪特化。动画散点帧耗时降低约 7%，高负载自动调度下降低约 32%。
- **窄柱单线程批量合成**：相邻窄柱在所有调度计划下优先走共享区间整行复用（`TryColumnBlock`），没有共享区间时改为按扫描线横扫并复用每根柱子的上次混合结果。M4 单线程直角柱帧耗时降低 26~27%（默认 JIT 下降低约 55%）。
- **长段常量混合缓存**：`SrcOverSolidConst` 对 32 像素以上的长段缓存相同输入的 8 像素混合结果（`Vector128` / `Vector256`），面积图帧耗时降低 6~14%。
- 以上优化输出逐字节一致；新增 `SmallMaskAndCircleReuseTests`，并补充 M4 复测记录 `ChartCircleSweepM4Results.md`。

## [0.2.23] - 2026-12-17

### 性能与内存

- **折线/平滑曲线保留与共享轮廓**：新增 `DrawingContext` 曲线批量录制与 `RetainedCurve` / `RetainedPrimitives` 共享轮廓缓存，`LineChart`、GPU `FrameRecorder` 与软件光栅共享轮廓几何、联合标记边索引并复用本地采样容量，消除预热后稳态帧的托管分配。
- **直角柱按列索引、ARM64 窄柱 SIMD 与自适应条带调度**：软件光栅新增直角柱列索引、扫描行重复像素复用、ARM64 `AdvSimd` 窄柱连续扫描行批量比较复制（`RepeatArmRows`）及基于耗时的自适应并行条带调度，大幅降低密集柱图与多标记场景的帧耗时并避免线程池锁竞争与重复裁剪分配。
- **尾部双端动态分担、线程 CPU 采样与通道公平准入**：新增 `StripRates` / `StripQueue` 无锁双端区间领取、`StripTime` 线程级 CPU 执行耗时采样与 `BandLane` 通道公平准入反馈，按调用线程与辅助通道实测 CPU 速率动态控制领取上限并在辅助通道受阻或抢占脱核时就地回收未绘制区间，消除多并发图表高负载下的帧尾停顿、速率污染与 P99 抖动（补充 `ParallelBandTests` 与 M4 / M5 图表基准记录）。

### 修复与改进

- **项目模板版本占位符自动替换（#55）**：模板项目中的 `AwAUI.*` 包引用统一切换为 `__AWAUI_VERSION__` 占位符，由 `AwAUI.Templates` 打包阶段与 `awaui new` 脚手架按当前发布版本自动替换，避免模板版本与发布包漂移并补充防硬编码回归测试。
- **WebView 弹出层闪烁修复**：调整 `UIHost` 帧渲染与原生子视图同步时序，确保弹出层出现或消失首帧先完成新画面提交再同步原生视图显隐/截图冻结，避免原生 WebView 周边右键弹出菜单时的 1 帧白闪或画面跳动；补充 `OverlayAirspaceTests` 对透明 `pointer-events: none` 背景与局部重叠菜单的回归测试。
- **macOS WKWebView 不透明背景与滚动合成优化**：在 `MacWebViewBackend` / `WebKitObjC` 中设置原生 `underPageBackgroundColor` 并在不透明背景时启用 `drawsBackground = YES`，改善 macOS 上复杂网页与扩展 WebView 的滚动流畅度与超滚背景一致性。

## [0.2.22] - 2026-12-17

### 新增

- **标记拖拽事件**：`.awaui` 标记支持 `dragenter`、`dragover`、`dragleave` 和 `drop` 事件，并映射到强类型 `DragEvent` 事件参数。
- **源生成器包**：新增 `AwAUI.Generators` NuGet 分析器包，分发 C# 组件属性和响应式成员的 Roslyn 源生成器与分析器。
- **中文 README**：新增 `README.zh-CN.md`，并重新组织英文 README 的高频自绘与批处理文档。

### 性能与内存

- **图表基元批处理**：柱图、折线图、散点图和流式折线图直接记录批量矩形、线段和圆形，不再展开为逐基元路径，降低密集图表保留绘制列表体积和后端重放成本。
- **图表重放热路径**：复用池化描边数据与复合圆形几何，消除图表重放期间的临时路径，同时校验亚像素掩码条带边界并保留有效标记。
- **图表基准**：新增图表录制 BenchmarkDotNet 基准和批量绘制回归测试，用于跟踪录制耗时、分配和帧重放行为。

### 修复与改进

- 统一项目模板目标框架和依赖版本，补充显式 iOS 版本、Arc `UiStack` 用法及跨平台模板测试，并将 CLI 移动模板逻辑同步到 `0.2.21` 包结构。
- 发布流程现在包含 `AwAUI.Generators` 分析器包。

## [0.2.21] - 2026-12-17

### 新增

- **WebView 自定义协议**：Win32 WebView2 与 Linux WebKitGTK 支持自定义 scheme 请求和响应流，便于应用托管本地资源与嵌入式内容。

### 性能与内存

- **基元批量绘制**：`DrawingContext` 识别连续矩形、圆角矩形和圆形等基元批次，GPU 帧录制与软件光栅共享批处理路径，减少绘制命令拆分、实例写入和重复状态设置。
- **圆形批次与 DrawingSurface**：新增紧凑圆形实例流、Metal `CircleRun` 管线、软件圆形掩码模板复用和 `DrawingSurface` 分块失效，降低大量重复圆形、粒子和图表点绘制时的 CPU/GPU 开销。
- **几何与路径**：优化 `Rect`、`RoundRect`、`VectorPath` / `PathBuilder` 和绘制列表读取，降低高频矢量场景的几何计算与命令读取开销。

### 修复与改进

- 修复 Win32 `ExtendClientArea` 的 Snap Layouts 与交互式调整大小呈现，延迟重入式目标尺寸调整并保护 D3D11 渲染目标视图；`ResizeBuffers` 前解绑并刷新，优先使用 `DXGI_SCALING_NONE`（#38、#43、#49）。
- 修复 Wayland 首帧在等待 frame callback 前未提交已配置缓冲区的问题，并修复 X11 XI2 输入投递，补充 Linux 诊断日志（#45）。
- 修正 Windows MFPlay 异步打开与播放事件映射，补充对角 CSS resize 光标的平台映射（#44、#47）。
- 修复 Markup 条件链跨 HTML / Razor 注释时的保留问题，并修正语言服务器与 Visual Studio 对普通 `.cs` 文件和构建输出的监听过滤（#40、#46）。
- 更新 Roslyn、测试 SDK、NetWasm SDK 和 VS Code 工具链依赖。

## [0.2.20] - 2026-12-16

### 新增

- **CLI 自更新**：使用 `awaui update` 更新全局或本地工具，可通过 `--version` 指定版本，或用 `--prerelease` 安装预览版。在 Windows 上更新正在运行的全局工具时，更新程序会等当前进程退出后再替换文件。

### 性能与内存

- **CSS 动画**：新增 `CssAnimator.TickValues`，直接采样尺寸、透明度、背景色和变换矩阵。简单二维动画叶子元素的布局和绘制可直接使用采样值，读取 `ComputedStyle` 时再生成不可变快照。
- **布局与绘制**：复用动画节点的布局样式、根绘制列表和软件光栅化的并行任务。200 个元素同时改变宽度、位移、缩放、透明度和背景色时，预热后的动画采样、布局及绘制命令录制在调用线程上测得 **0 B/帧**。在 macOS Arm64 上使用 .NET 10 和 .NET 11，加入单线程软件光栅化后，同步和错相场景共 4,800 帧仍为 0 B；默认并行光栅化下，调用线程偶有少量分配。
- **渲染与合成**：优化保留图层合成、场景差异计算、位图失效处理和字形光栅化，减少不透明内容的中间图层及重复统计分配。

### 修复与改进

- 修复内容缩放后的指针坐标与滚轮增量，并校准非客户区命中测试、输入法光标位置和辅助功能边界。
- 修正 `flex` 简写的默认基准尺寸和弹性布局的尺寸计算，使省略 `flex-basis` 时的 `0%` 与显式零长度得到正确区分。
- 父绘制列表保存借用帧时会固定命令快照，避免缓冲区复用改变已保存的画面，补充动画像素、命中区域、事件冒泡和 Flex 兄弟元素重排的回归测试。

## [0.2.19] - 2026-12-16

### 新增

- **液态玻璃滤镜**：`filter` 与 `backdrop-filter` 新增 `refract()` / `specular()`，支持圆角折射、色散与可调边缘高光，覆盖软件渲染及 D3D11、Metal、Vulkan、GLES、WebGL 五个 GPU 后端，并支持变换、插值与 ShadcnGallery 实机示例。
- **Windows LCD 子像素文字**：Windows 软件渲染窗口可通过 `WindowOptions.TextAntialiasing = TextAntialiasingMode.Auto` 显式启用 LCD 子像素抗锯齿，按系统字体平滑设置和显示器 RGB/BGR 排列工作；透明窗口、系统背景材质、离屏图层和不适用场景自动回退到灰度。
- **打包体积预设**：`awaui package` 新增 `--size-optimized`，NativeAOT 体积预设统一进入 `AwAUI.Desktop/buildTransitive` 和桌面模板；新增 `TitleBarDemo` 自定义标题栏示例。
- **诊断与基准**：新增 Windows 软件光栅 / BitBlt 分段 CSV 计时、显示器无损对齐测试和 Metal GPU pass 时间戳，用于定位局部重绘、液态玻璃和字形缓存热路径。

### 性能与内存

- **WebView**：自定义协议大文件改为有界流式传输，并把资源读取、`NSData` 创建与快照栅格化移出 UI 线程；C#→JS 字符串编码改为自适应 SIMD 分类与单次分配包装，大 JSON、纯文本和短消息均降低分配与停顿。32 MiB 资源读取场景的托管分配由约 288 MiB 降至接近零。
- **液态玻璃**：软件后端对平坦区域按行批量复制，背景合成不再分配整块覆盖率蒙版；只捕获面板可见区域，透镜掩码按形状与变换缓存，GPU 实例把正/逆变换和光照方向提前到 CPU，D3D11 专用着色器仅在首次绘制玻璃时编译。
- **字形与 Win32**：冷字形路径复用轮廓、覆盖率和 TrueType 解码缓冲，LCD 半透明回退改为单遍行扫描；拉丁与中日韩冷掩码分配分别下降约 76% 和 85%。

### 修复与改进

- 修复 `awaui package --aot` 把 `PublishAot` 作为全局属性传给 `netstandard2.0` 源生成器而触发 `NETSDK1207` 的问题，改为项目级 `NativeAot` 开关。
- 分发包默认不再复制 `.pdb`、`.dbg` 和 `.dSYM`，macOS 优化 AOT `.app` 从约 11.12 MiB 降至 8.95 MiB。
- 桌面平台元包和项目模板补齐共享 NativeAOT 裁剪属性，避免外部项目仅引用平台包时遗漏诊断裁剪、资源键精简和符号剥离配置。

## [0.2.18] - 2026-12-15

### 新增

- **桌面应用服务**：新增应用激活、单实例协调、偏好存储、安全存储和全局热键 API；按平台能力接入窗口背景材质和自定义标题栏，并改进 X11 多显示器检测和 Linux 原生菜单集成。
- **应用托管与本地化**：`AwAUI.Extensions.Hosting` 提供依赖注入、托管服务和桌面生命周期集成；`AwAUI.Localization` 支持混合使用 JSON、XML、GNU gettext PO 资源，以及区域回退、复数格式和响应式文本更新。
- **浏览器媒体与 WebView**：新增浏览器后端，支持 HTML 媒体播放与 iframe WebView，并接入原生视图覆盖层的布局和裁剪。
- **CLI 与 DevTools**：新增 `awaui package`，可生成 macOS `.app`、Linux AppDir 和 Windows 安装脚本；DevTools 增加诊断分析和捕获功能，`awaui debug replay` 可回放并比较测试场景，输入操作需显式启用 `--allow-input`。

### 修复与改进

- **Shadcn 组件**：更新组件样式和 Gallery 示例，改进表单、菜单、弹层、布局和 AI 组件的交互，并补充回归测试。
- **渲染与文本**：改善字形抗锯齿和 macOS 苹方字体发现；在分数缩放下优先使用解析式裁剪交集，减少弹窗裁剪和阴影的内存峰值，并使临时缓冲区可按预算回收。
- **平台与诊断**：改进 D3D11 互操作、窗口行为、滚动，以及 DevTools 的性能和网络观测。

## [0.2.17] - 2026-12-15

### 新增

- **DevTools 独立视觉体系重构、Console 面板与 .NET 全量懒拦截 Network 面板**：
  - `AwAUI.Diagnostics` 新增 `NetworkDevToolsDomain`、`NetworkCaptureGate`、`DotNetNetworkListener`（基于 NativeAOT 安全、零反射的 `ActivityListener` + `EventListener`）与可选 `DevToolsHttpHandler`，支持拦截进程内全部 .NET `HttpClient` 请求并采集 DNS / TCP / TLS / Send / TTFB / Download 瀑布流耗时及完整 Headers / Body。
  - 严格懒拦截保证：仅当用户切换到 DevTools 的 `Network` 页签时才调用 `Network.enable` 激活拦截，未进入该页签或切出/关闭时零订阅、零缓冲、零性能开销。
  - `AwAUI.DevTools` 重构独立 Design Tokens 样式体系，内置浅色与现代暗色（Dark Mode）一键切换、可拖拽元素树分栏、可折叠 Box Model、内联 SVG 图标与真实复选框、虚拟化 Network 查询表（支持 Headers / Payload / Preview / Response / Timing 详情抽屉）以及接入 `Console` 协议域的日志流与交互命令面板。
- **跨平台窗口原生句柄与非激活弹出窗口支持（#35）**：
  - 新增 `PlatformHandle` 与 `Window` / `WindowImpl.TryGetPlatformHandle()`（覆盖 Win32、X11、macOS、Wayland、GTK 与 Headless），并在 macOS 与 X11 接入 `ShowActivated` / `CanActivate` 非激活窗口能力。
- **渲染缓存预算配置与 DevTools 内存观测（#37）**：
  - 新增 `RenderCacheOptions` 与 `AwAppBuilder.UseRenderCacheOptions`（覆盖 GPU 与软件渲染后端），并在 `Resources.getMemory` 与 DevTools Memory 面板暴露缓存占用与预算明细。
- **Win32 / X11 窗口圆角偏好与透明背景能力**：
  - `AwAUI.Win32` 与 `AwAUI.X11` 支持窗口圆角偏好与透明背景能力配置。
- **文档与迁移指南（#36）**：
  - 新增 Avalonia 高频矢量 / P&ID 画布迁移指南，并更新多窗口、高性能组件与 DevTools 文档。

### 修复

- **C# 模板编译修复（#34）**：
  - 修复 `awaui-csharp` 模板 `MainView.cs` 中 `GlobalStyleSheet` 覆写与 `Text.BindFormatted` 调用导致的编译错误，并补充端到端编译回归测试。
- **X11 严格窗口管理器全屏切换修复（#37）**：
  - 在 X11 全屏切换期间放宽 `WM_NORMAL_HINTS` 固定尺寸锁定，兼容 Kylin UKUI / `ukwm` 等严格窗口管理器。

### 性能

- **DevTools Network / Console 全链路性能优化**：
  - 诊断热路径采用 `ReadOnlySpan<char>` 零分配分类、`Activity.TagObjects` 单遍扫描、`ConcurrentDictionary` 无锁查询、`Queue` O(1) 环形淘汰、`ThreadPool.UnsafeQueueUserWorkItem` 零分配派发与大响应体预算截断；前端 Network 列表升级为 O(可见行数) 虚拟化渲染并按版本缓存过滤视图、Waterfall 汇总与 JSON 格式化结果。

## [0.2.16] - 2026-12-15

### 新增

- **Win32 现代文件/文件夹选择器（#31）**：
  - `AwAUI.Win32` 将 `OpenFiles` / `SaveFile` 升级为现代 COM `IFileOpenDialog` / `IFileSaveDialog`（配合 STA 线程安全回退与文件夹选择器 `PickFolder`），取代传统 Win32 对话框，支持多选、过滤器、默认文件名/扩展名与现代资源管理器样式。
- **WebView 原生截图能力（#32）**：
  - `AwAUI.WebView` 在 Win32（WebView2 `CapturePreview` + 精确 `IStream` 长度读取）与 Linux（WebKitGTK `webkit_web_view_get_snapshot`）上新增原生页面快照捕获能力，并确保取消令牌注册及时释放。

### 修复

- **Linux Wayland 缺失服务端装饰（SSD）自动回退（#30）**：
  - 当 Wayland 合成器（如 GNOME/Mutter）未宣告 `zxdg_decoration_manager_v1` 服务端标题栏装饰协议时，自动回退至 X11/XWayland 后端（保留 `AWAUI_LINUX_BACKEND=wayland` 强制指定入口），修复桌面窗口缺失标题栏与最小化/最大化/关闭按钮的问题。
- **触控板边界橡皮筋微弱原生手感（#24 / #25）**：
  - 优化桌面滚动容器在触控板到达边缘时的柔和阻尼与回弹反馈，同时保留 `AWAUI_WIN32_DIRECTMANIPULATION` 环境变量开关。
- **Win32 WebView 消息来源归一化（#33）**：
  - 规范化 WebView2 `WebMessageReceived` 的 `Source` origin，统一与跨平台消息事件契约一致。
- **Win32 窗口、IME 与 UIA 健壮性**：
  - 改进 Win32 窗口生命周期、输入法组合与 UI Automation 处理逻辑。
- **NetWasm 浏览器历史桥接补齐**：
  - 在 `ShadcnGallery.NetWasm` 补齐 `AwAUI.Browser` 所需的 5 个 `History*` JSImport 声明，修复 NetWasm 构建。

### 性能

- **内存回收与 GPU 缓存预算收紧**：
  - 在渲染管线与 `UIHost` 新增 `TrimMemory` 主动内存回收机制，并收紧 GPU 纹理/掩码缓存预算，降低长时间运行与应用退至后台后的常驻内存占用。

## [0.2.15] - 2026-12-14

### 优化与体积裁剪

- **移除核心库中两处非必要的重型 BCL 依赖（NativeAOT 单文件零功能损失直接瘦身约 226 KiB）**：
  - `AwAUI.UI`（`ImageSource`）新增轻量级百分号解码与 `file://` 本地路径解析（兼容 RFC 8089 `file://localhost/` 与 UTF-8 编码），不再因单处路径/data URI 解码将整个 `System.Private.Uri` 拖入发布包。
  - `AwAUI.Css`（`CssSerializer`）改用栈分配 `10^9` 进制整数格式化输出大整数，彻底消除 `System.Numerics.BigInteger` 对 `System.Runtime.Numerics` 的依赖。
- **Metal 预编译着色器与裁剪开关优化**：
  - `AwAUI.Rhi.Metal`（`MetalDevice`）改用已加载的 `.metallib` 字节计算管线二进制归档指纹，避免启动期遍历并固定引用 92 KiB 的 `MetalShaders.Source` 字符串。
  - 新增 `AwAUI.Rhi.Metal.RuntimeShaderCompilation.Enabled` 与 `AwAUI.Rhi.Metal.GenericMetallib.Enabled` 裁剪开关；在 `samples/Directory.Build.props` 的 `SizeOptimized=true` 预设下默认关闭 `AwAUI.UI.DesignMode.Enabled` 与 `AwAUI.Rhi.Metal.RuntimeShaderCompilation.Enabled`。
- **完善子系统 NativeAOT 按需裁剪能力（全功能默认开启，零压缩单文件可按需进一步压缩至 6.3–6.9 MiB）**：
  - 修复 `AwAUI.UI.Svg.Enabled=false` 时 `RenderPipeline.MarkerImages`、`ReplacedElement`、`BackgroundImageSet` 与 `SvgDocumentCache` 仍持有 `AwAUI.Svg` 根引用的裁剪泄漏。
  - 新增 `AwAUI.Css.Animation.Enabled`（`CssAnimationFeatures`）裁剪开关，允许无 CSS 动画/过渡的应用完整裁剪 `CssAnimator` 与 `AnimationDispatch`。
  - 新增 `AwAUI.UI.Accessibility.Enabled`（`AccessibilityFeatures`）与 `AwAUI.MacOS.Accessibility.Enabled` 裁剪开关，与现有 Win32 无障碍裁剪开关保持一致。

## [0.2.14] - 2026-12-14

### 新增

- **响应式全局/作用域共享状态方案 `ReactiveStore`（#28）**：
  - 新增 `ReactiveStore` 基类，支持按业务模块拆分多个独立 Store，直接复用 `[State]` / `[Computed]` 与 `State<T>` / `Computed<T>` 细粒度依赖图，同时兼容直接写属性与 `RunAction` / `RunActionAsync`（内置 `Reactive.Batch` 合并刷新与耗时/异常追踪）两种修改风格，并与现有 `AwAUI.Mvvm` 及组件局部响应式完全共存。
  - 新增 `Stores` / `StoreRegistry` 实现 Pinia / Zustand 风格免顶层 Provider 全局访问（支持零反射工厂注册），并新增 `StoreProvider<TStore>`、`Component.ProvideStore(...)`、`UseStore<T>()` 与 `TryUseStore<T>(out _)` 实现跨层级 Provide / Inject 作用域隔离与卸载自动销毁（含 `AddEffect`、`TrackDisposable`、`OnCleanup` 生命周期清理）。
  - 新增 `Subscribe(selector, listener)` 细粒度切片订阅、`Reactive.Untrack(Action)`、源生成器编译期自动生成的零反射快照 `GetSnapshot()` / `CollectSnapshot` 以及轻量级 `StoreDevTools` 观测钩子；同步更新 `docs/mvvm-and-state.md` 与 `ReactiveStoreTests` 回归测试。
- **Visual Studio 专用 `AwAUI` 输出窗口日志面板（#15）**：
  - 在 `tooling/vs-awaui` 新增线程安全的 `AwAuiOutputLog`，向 VS「输出 → 显示输出源 → `AwAUI`」持续输出带时间戳的 LSP 启动/stderr、预览 RPC/帧耗时/错误、构建同步与 F5 热重载日志，便于定位与反馈问题。

### 修复

- **Visual Studio 17.12+ / VS 2026 `.awaui` 实时预览报错修复（#15）**：
  - 修复 VS 原生 `ILanguageClient` `StreamJsonRpc` 通道改用 `SystemTextJsonFormatter` 后，直接传入 `Newtonsoft.Json.Linq.JObject` 导致 `JValue` 被序列化为空数组 `[]` 并引发 `awaui/preview/open` 报错（`requires an element of type 'String', but the target element has type 'Array'`）的问题：`AwAuiRpcService` 现将请求参数统一转换为纯 CLR 对象并兼容解析 `System.Text.Json.JsonElement` 响应。
  - 加固 `awaui-lsp` 中 `PreviewOrchestrator`（`open` / `update`）与 `HotReloadCoordinator`（`applyFile`）的 `uri` 字符串类型校验，补充回归单测。
- **合成加粗文字边缘发虚修复**：
  - 修复 `GlyphRasterizer` 将 4 份合成加粗偏移轮廓直接合并到同一 `NonZero` 多边形导致边缘半透明抗锯齿覆盖率被绕数叠加放大 2–4 倍的问题，改为各偏移轮廓独立光栅化后逐像素取 `max` 合并（对软件与全部 GPU/WebGL 后端生效），显著提升小字号粗体清晰度。
- **滚动条层叠顺序与 Sticky 卸载泄漏修复**：
  - `RenderPipeline` 沿包含块裁剪链同时为 `ctx.Zero` 与 `ctx.Positive` 层叠项延迟滚动容器的滚动条绘制，修复被滚动容器裁剪的正 `z-index` 卡片压在滚动条上方的问题，同时保持 `position: fixed` 等逃逸弹层绘制在滚动条之上。
  - 子树卸载时同步清理 `_stickyElements` 登记，避免虚拟滚动列表反复卸载旧行后滞留已脱离元素树的节点引用。

### 性能与渲染底层

- **GPU 渲染管线与 RHI 优化**：
  - 修复 D3D11 `WaitForGpu` / `GpuTime` `S_FALSE` 轮询与 Vulkan 活跃录制期间的资源延迟销毁同步问题。
  - D3D11 掩码/字形纹理切换为原生 `DXGI_FORMAT_R8_UNORM`，新增 `QuadFast` / `QuadFilter` / 融合滤镜层、线性采样器与暂存纹理池；在 D3D11、Vulkan、Metal 着色器中补充顶点直传零加载片元快路径（`Rect`、`Mask`、`RoundRect`、`Capsule`、`Ring`）。
  - 新增 GPU `QuadShape.Capsule` 胶囊描边与硬件 `GpuBlendState.Max` `R8Unorm` 覆盖层、新增 `MaskAtlas` 临时页池与并行延迟 CPU 路径光栅化、补充 Vulkan 上传块 TTL 复用并修复 `TexturePool` 窄矩形复用。

## [0.2.13] - 2026-12-14

### 修复

- **Win32 UI Automation（Win11 / .NET 10）崩溃修复（#9）**：
  - 修复 `IRawElementProviderFragment::Navigate`、`get_FragmentRoot`、`IRawElementProviderFragmentRoot::ElementProviderFromPoint` 与 `GetFocus` 误返回 `IRawElementProviderSimple` vtable（仅 7 槽位）导致 Win11 UIA 跨槽位误调或越界访问触发 `STATUS_ACCESS_VIOLATION` 的问题，改为严格返回匹配的 `IRawElementProviderFragment` / `IRawElementProviderFragmentRoot` 接口块。
  - 修复 `Win32UiaNative.CreateUnknownArray` 向 `SafeArrayPutElement` 传入 `IUnknown**` 而非 `IUnknown*` 导致的 `VT_UNKNOWN` SAFEARRAY 崩溃，并过滤空指针项。
  - 加固手写 COM 对象 `Win32ComProvider` 生命周期：修复 `readonly GCHandle` 调用 `Free()` 无法清零原字段的问题、消除 0→1 引用计数复活竞态、在所有原生 UIA 调用期间持有临时引用、避免在 `WM_GETOBJECT` 内重入触发 `UiaRaise*`，并在窗口销毁时断开全部已暴露 provider 与清空 HWND UIA 事件映射。
  - 规范 `UiaRaiseStructureChangedEvent` 的单/多节点增删与重排参数，并修正 `Win32UiaVariant.FromBool` / `FromInt` 的精确位宽写入。
  - 新增跨平台原始 COM vtable 二进制派发回归测试并扩展 `AwAUI.Win32.Smoke` 冒烟覆盖（`GetParent`、`SelectionPattern.GetSelection`、`AutomationElement.FromPoint`）。

### 新增

- **双模式导航路由框架 `AwAUI.Router`（#27）**：
  - 新增可选、零运行时反射且兼容 NativeAOT 的路由包 `AwAUI.Router` 及内嵌编译期源生成器 `AwAUI.Router.Generator`（诊断规则 `AWR001`–`AWR004`），同时支持 `go_router` 风格配置式路由与符合 C# 文件命名规范的文件式路由（`Index`、`_Id`、`__Slug`、`_Tabs_`、`_Layout`、`_NotFound`、`_Loading`、`_Error`），并支持通过 `AppRoutes.CreateBuilder()` 混合定制。
  - 支持动态参数与类型约束（`:id(int)` / `{id:int}`）、通配符、嵌套 `ShellRoute`、有状态多分支标签页（`StatefulShellRoute`）、全局/局部路由守卫与重定向、异步懒加载、`RouterView` / `RouterOutlet` / `RouterLink` 组件与强类型路径辅助类。
  - 在 `AwAUI.Platform` 新增 `LocationHistoryService` 并在 `AwAUI.Browser` 接入浏览器 History API（`pushState` / `replaceState` / `popstate` / `hashchange`），附带文档 `docs/router.md` 与 `samples/RouterDemo` 示例。

## [0.2.12] - 2026-12-14

### 修复

- 修复默认桌面模板点击后计数和摘要不更新的问题（#26），以及浏览器模板中的同类问题。
- 修复跨端和 Shadcn 模板中待办列表、输入框与主题切换未随状态刷新的问题。
- 修复跨端桌面入口传参错误、页面命名空间和可选 MVVM 导入问题，补齐默认主题的运行时依赖。

### 编译期诊断

- 扩展 `AW1010`：在 C# 组件和 `.awaui` 中直接读写 `[State]` 后备字段时，提示使用生成的响应式属性。

### 升级提示

更新模板不会改写已有项目。请保留 `[State] int _count;` 声明，把绑定、计算属性和事件处理中的 `_count` 改为 `Count`，例如 `Count++` 和 `Count = 0`。

## [0.2.11] - 2026-12-14

### 新增

- **DevTools 性能、CPU、内存与内存泄漏追踪面板（#21）**：
  - `AwAUI.Diagnostics` 与 `AwAUI.UI` 协议/采集层新增 1s 滑动窗口 FPS、平均 / P95 / 最大帧耗时、进程 CPU 占用率采样（`ProcessCpuSampler`，Browser/WASI 及受限环境优雅降级为 `null`）、工作集与私有内存、GC Gen0/1/2 回收次数与分配速率、存活 `Element` / `Component` / `Bitmap` 统计，以及轻量级快照捕获、两次快照 Diff、连续 3+ 次单调增长泄漏趋势告警与手动触发 GC。
  - 新增协议方法 `Perf.getMetrics`、`Perf.clearHistory`、`Resources.takeMemorySnapshot`、`Resources.diffMemorySnapshots`、`Resources.forceGc`，并扩展 `Perf.frame` / `Perf.stopRecording` / `Resources.getMemory()` 输出。
  - 内置 `AwAUI.DevTools`（F12）新增 **Performance（性能）** 与 **Memory（内存）** 面板，支持实时帧率与阶段耗时可视化、录制与快照对比泄漏排查。

### 修复

- **嵌套 `DisplayList` 亚像素抗锯齿裁剪一致性（#23）**：
  - 在 `DrawingContext` 引入尺度无关的保守裁剪交集（`IntersectConservative`），当裁剪框与图元在浮点空间相接或不相交但存在亚像素抗锯齿/取整共同像素覆盖时，保留贴近临界边界、严格位于 `clip` 内侧的非空细带，避免 `DisplayList.Bounds` 坍缩丢失边缘（同时保持重叠区间的紧致边界不变，并对 `scale < 1`、`antiAlias: false` 与 `PushLayer`/`PopLayer` 均成立）。
  - 在软件光栅器 `RasterContext.IntersectsChildBounds` 与 GPU `FrameRecorder.IntersectsChildBounds` 中补充 `localBounds.IsEmpty` 守卫，消除空包围盒 `Inflate(1f)` 导致的剔除误判。
- **WebView2 Profile 环境复用与生命周期加固（#18）**：
  - 按 `(UI 线程, UserDataFolder)` 复用 `ICoreWebView2Environment` 并支持通过 `ICoreWebView2Environment10` + `ICoreWebView2ControllerOptions` 配置 InPrivate 模式。
  - 移除异步回调失败分支对借用 COM 指针的误释放；失败缓存项改用身份校验立即移除避免阻塞并发重试；空白 `ProfileDirectory` 统一归一化为默认目录。
- **WebView 导航结果元数据规范化（#19）**：
  - 将 `WebNavigationCompletedEventArgs.HttpStatusCode` 改为可空 `int?` 并与 `IsSuccess` 解耦；Win32 后端通过 `ICoreWebView2NavigationCompletedEventArgs2::get_HttpStatusCode` 读取主文档 HTTP 状态码，并在 Windows、Linux、macOS、iOS、Android 与 HarmonyOS 后端暴露可选平台原生错误码 `PlatformErrorCode`。
- **WebView 启动诊断与 `[STAThread]` 检测（#20）**：
  - 在 Win32 WebView2 初始化前检测非 STA UI 线程并上报结构化 `WebViewFailureReason.ThreadingModelUnsupported`；在 `WebViewController.FailureMessage` 及后续 `EvaluateScriptAsync` 失败中保留详细错误信息；将 `samples/WebViewDemo` 更新为显式 `[STAThread] Main`。

## [0.2.10] - 2026-12-14

### 新增

- **跨平台触控板手势与回弹滚动**：新增跨平台触控板捏合缩放（`@onpinch`）、旋转（`@onrotate`）、智能缩放（`@onsmartmagnify`）与触控板滑动手势支持，接入 macOS 橡皮筋越界回弹、Win32 `DirectManipulation`、Wayland、Browser、iOS 与 HarmonyOS 平台输入映射。
- **全面升级与扩展项目模板（共 10 套）**：
  - 将既有 `awaui-app`、`awaui-browser-app`、`awaui-android-app`、`awaui-ios-app`、`awaui-harmony-app` 全部升级至 `0.2.10` 与最新 API（GPU 优先渲染、`Application` 跨端生命周期、`[State]` / `[Computed]`、`_Imports.awaui`）。
  - 新增 5 套官方模板：`awaui-cross`（支持通过 `--desktop` / `--browser` / `--ios` / `--android` / `--harmony` 与 `--ui` / `--mvvm` / `--tests` 按需选择任意平台头项目的跨端方案）、`awaui-shadcn`、`awaui-mvvm`、`awaui-csharp`、`awaui-lib`。
  - 新增统一模板条件处理器 `TemplateProcessor`，使 `awaui new` 与 `dotnet new` 共用同一份 `template.json` 条件符号与 `#if` 裁剪逻辑。
- **AI 代理与文档性能护栏**：在 `awaui agent init` 生成的 `AGENTS.md` 与站点 `/llms/rules.txt` 中补齐基础使用性能护栏（`[State]`/`[Motion]`、`ItemsRepeater` 虚拟化与样式共享约束、`ObservableStateAdapter.For`、跨端模板选择）。

### 性能

- **CSS 级联与样式共享**：
  - 新增自定义属性增量失效与规则/主题热切换稀疏脏路径优化；新增零副作用短路的 `ComputedStyle.ValueEquals`；`MatchedCache` 扩容改为重哈希而非清空；`StyleSharing` 保留 `_parentEquivIds` 至 8192 容量复用；`CustomPropertyMap` 改为父链直接拍平与写时复制 `Substitute`；`SelectorIndex` 将 `isRoot` / `isPlain` 提出内层循环。
- **布局引擎与映射**：
  - `LayoutEngine` 新增 `GetEffectiveChildren` 零拷贝快路径（跳过无 `display: none/contents` 与无非零 `order` 时的临时列表租借与二次排序扫描）、延迟分配的 2 次幂分桶 Flex/Grid 数组池（消除 `NoWrap` 大列表 LOH 分配）、3 槽内联叶子测量缓存与缓存 `GridTrackList.FlattenedAuto`（10,101 节点全量重排降至 ~1.17 ms、1 B 分配）。
  - `LayoutMapper.Map` 改为单次分配构造 `LayoutStyle`（消除 2–4 次 ~600B `with` 复制），`RenderPipeline` 布局样式共享表扩容至 512×2 并按 4 个布局分组键复用。
- **响应式、协调器与元素树**：
  - macOS `MacDispatcher` 缓存托管主线程 ID 避免每次 `objc_msgSend` P/Invoke；响应式 `State<T>` / `Computed<T>` / `ReactiveSlots` 新增 TLS `VerifiedDispatcher` 指针快路径与默认比较器去虚化。
  - `TrackingFrame` 升级为就地游标依赖追踪（支持连续重复读去重与 `GlobalVersion` 未变 O(1) 完成），`FlushEffects` 改用双缓冲消除 `.ToArray()`，`ElementBinding` 格式化改用 `stackalloc char[128]`。
  - `CSharpEmitter` 缓存未匹配事件委托包装；`Fiber.Lis.Compute` 零堆分配；`Reconciler.SyncHost` 新增单调序列快路径与批量插槽脏标；`UIRoot` 脏批改为 O(1) 交换；`Element` 改为 `[ThreadStatic]` 两代无锁类切分缓存并增量追踪 `_stickyElements`。
- **光栅化、SIMD、GPU 缓存与控件**：
  - 4 档 SIMD/标量混合内核（`Scalar` / `Vector<T>` / `Vector128` / `Vector256`）与 `Blender` 统一 `kInv = ToFloat * inv` 预乘（每像素省 3 次乘法且保持全档逐位一致）；A8 字形混合改为向量 `WidenLower + ConvertToSingle` 消除标量 LUT gather；`AccumulateCoverage` 改为 `ref float acc` 消除重复标量前缀和；`Rasterizer.AddLine` 新增未裁剪快速路径；`RasterContext.RectCoverage` 内段直发 `sink.Run`；新增 `RasterContext.FillRun` 实心矩形与平移动画直通合成槽优化。
  - `GlyphCache` 新增逐帧 `NextEpoch()` 命中去重与 `FaceFastBucket` / `ColorGlyphTables` MRU 缓存；`ShadowRasterizer.CacheKey` 预计算哈希；`VectorPath` 惰性缓存几何哈希加速 GPU `PathMaskCache`；`DrawingContext` 池化保留 ≤4KB 缓冲并批量回放命中项；`TextLayout` 消除行重排与省略号整形分配。
  - `UIHost` / `ImageCache` 新增 32 MiB LRU 驻留池；`AutoCompleteBox` 复用单次过滤结果；`CollectionView.BuildGroups` 改为字典 O(N) 分组；`Label.Diff` 无 `For` 时零分配；`TextEditHistory` 增加 200 万字符上限守卫。

## [0.2.9] - 2026-12-13

### 新增

- **CLI 代理调试工作流**：新增 `awaui agent init`，可为 Codex / Claude Code 安装项目级 `awaui-debug` 技能与路由提示；新增 `awaui dev --agent` 本地调试会话，以及 `awaui debug status / snapshot / inspect / screenshot / verify / logs` 命令，可查看元素快照、截取 PNG、等待同一窗口热更新后的新帧，并校验文本、尺寸或计算样式。
- **WorkspaceApp 示例**：新增 `WorkspaceApp.NetWasm` 浏览器宿主，并为窄屏项目行与指标卡片补充响应式布局。
- **辅助功能树**：完善静态文本规范化、名称优先级、引用解析、角色/状态推断、关系与 live region、虚拟化位置、输入选区和组合文本信息，并支持按需构建与元素变更失效。

### 修复

- **DataGrid**：重做选择/排序/视图热路径，重复引用、`null` 与值相等行在排序、反转、替换和删除后仍保持独立选中状态、主选择项与当前行；批量选择增量按显示顺序发出，全选/清空不再无谓展开范围。
- **DataGrid**：排序键每列只读取一次，编辑排序键时仅重排一次；集合变更只失效活动数据源，自动宽度在视口更新间缓存并在格式或数据变化时正确失效。
- **文本与渲染**：尾部文本编辑可走增量布局并与完整排版结果一致；共享或复杂布局安全拒绝增量复用。修复离屏编辑后再编辑可见区域时的尾部 damage 复用，避免错误像素复用。
- **Rider / LSP / 热更新**：加强 Rider LSP server support、热更新服务与 Split Editor 预览集成，修复语言服务高级场景回归。
- **LSP 属性值补全**：新增组件 `enum` / `bool`（含 `bool?`）属性值补全、本地 `<style>` `.class` 选择器补全以及更多 HTML / ARIA 属性值补全，修复普通属性引号内误回落提示属性名的问题（#17）。

### 性能

- DataGrid 视口与选择路径避免重复读取、重复排序和逐行搜索，降低大范围选择重映射成本。
- 文本尾部编辑与渲染 damage 增量复用减少整段排版及整棵树重绘开销。
- CSS 动画生成分发代码精简，降低生成输出体积。

## [0.2.8] - 2026-12-12

### 修复

- Rider 插件补齐 HTML 标签、CSS 选择器与嵌入 C# 的语法高亮。
- 强化 LSP Go-to-Definition 在复杂项目与多目标场景中的稳定性。
- 修复 Visual Studio 扩展发布流程的退出码处理问题。

## [0.2.7] - 2026-12-12

### 修复

- 修复 Live Preview 引用程序集加载失败的问题。
- 修复 Visual Studio XML 编辑器劫持 `.awaui` 文件的问题。
- 修复 Rider 插件在 .NET 10 / .NET 11 环境中的兼容性问题。

## [0.2.6] - 2026-12-12

### 性能

- 消除 GPU 嵌套圆角裁剪造成的大型对象堆分配抖动，并减少大卡片阴影渲染浪费。
- 根 `DisplayList` 改为双缓冲，并新增实心不透明矩形快速路径。

### 修复

- 修复图表悬停偏移、DevTools 元素选择图标、Rider 折叠/导航、Visual Studio 预览与 Canvas2D 规范兼容缺口。

## [0.2.5] - 2026-12-12

### 新增

- **响应式状态与高频视觉管线（design/39）**：
  - 新增 `ReactiveMembersGenerator` 源生成器与 `[State]` / `[Motion]` 特性：`[State]` 同时支持 C# 13/14 `partial` 属性与传统字段，Props 载体仅存储原生值字段（0 堆分配），依赖追踪槽位惰性分配；`[State]` 成员即使为 `public` 也不会被 `ComponentGlueGenerator` 误判为 Props。
  - `[Motion]` 声明 60–120Hz 高频视觉状态：写入走极轻直连通道标脏 `VisualSlotTable`，绝不触发组件 `Build()`、CSS 级联与布局；生成零分配伴生值类型控制器（如 `OffsetXMotion`），由帧管线内置 VSync `MotionEngine` 驱动弹簧（临界/欠阻尼）/衰减/缓动动画，预置 `SpringConfig.Snappy / Smooth / Bouncy / Stiff / Gentle`。
  - 新增 `VisualSlotTable` 间接合成槽（56 字节 blittable 紧凑槽位，L1 Cache 友好）：UI 管线原地更新变换/裁剪/不透明度，渲染后端回放 `DrawOp.PushVisualSlot` 时按槽位下标 O(1) 读取；GPU `FrameRecorder` 与 SIMD 光栅 `RasterContext` 均已接入槽位回放与字形批次直通。
  - 新增 `VirtualizerRecyclingPool` 虚拟化复用池：滚动换页时以 `SlotKey` 复用既有元素/组件实例，仅更新行数据与视觉偏移。
  - 新增分析器规则 AW1010 / AW1011 / AW1013 / AW1014（`ReactiveMembersGenerator`）与 AW1001 / AW1004 / AW1006 / AW1007 / AW1009（`ComponentGlueGenerator`）。

### 性能

- 渲染管线全链路零分配改造：`DrawingContext`、`RenderPipeline`（布局/绘制/特效/滚动/动画）、`Element`、`UIRoot` 与 `Reconciler` 热路径减少分配；`TextLayout` 排版/重着色/重样式/命中测试与 `GlyphRun` 字形缓存优化；`ScrollController`、`ScrollArea`、`Drawer` 滚动与惯性路径优化。
- `ElementBinding` 响应式绑定与 `ItemsRepeater` 虚拟化宿主支持槽位复用，极高频更新场景新增 `ExtremeHighFrequencyPipelineTests` / `VisualSlotTests` / `VisualSlotRenderTests` / `ReactiveAndHoistingTests` 回归覆盖。

## [0.2.0] - 2026-12-11

### 新增

- **VS Code 与 JetBrains Rider IDE 完整工具生态**：
  - 统一语言服务器 `AwAUI.LanguageServer`（LSP 3.17）：集成 Roslyn C# 语义分析、CSS4 完整属性/颜色/选择器智能感知、Tailwind v4 类名补全与悬停预览、语义高亮（Semantic Tokens）、双向重命名、链接标签编辑、文档颜色选择器、代码格式化、大纲与折叠范围。
  - **无头交互式实时预览（Live Preview）**：新增 `AwAUI.PreviewWorker`（纯 C# SIMD `HeadlessPlatform` + `SoftwareRenderBackend` + 系统/项目字体自动加载）与 `[AwAuiPreview]` 多变体特性；支持未保存缓冲即时热渲染、真实鼠键/滚轮交互、Dark / High Contrast / RTL / DPR 切换、Inspect 盒模型溯源跳转以及 Live Props 实时调参。
  - **F5 调试期热更新（Debug Hot Reload）**：新增 `HotReloadRegistry`（含 `HotReloadBox<T>` 调试期新增可变字段槽位）、零依赖版本无关的 `AwAUI.HotReload.Agent`（`DOTNET_STARTUP_HOOKS` 自动注入）、`HotPatchCompiler`（`[UnsafeAccessor]` 私有成员访问 + 可回收 `AssemblyLoadContext` + Portable PDB 增强 `#line` 断点映射）与 `HotReloadCoordinator` 双通道推送（纯 CSS ~10ms 热替换、`.awaui` 组件热态 ~70ms 状态零丢失热替换）；Release / NativeAOT 下受 `HotReloadFeature.IsEnabled` 门控可完整裁剪。
  - 全面升级 VS Code 插件（`tooling/vscode-awaui`，publisher `awaui`）并新增 JetBrains Rider 插件（`tooling/rider-awaui`，含原生词法高亮、LSP 集成、Split Editor 实时预览与 F5 热更新）。
  - 新增 GitHub Actions IDE 插件自动打包与发布工作流 `.github/workflows/ide-tooling.yml`（统一发布跨平台 `ide-server` 并产出 `.vsix` 与 Rider `.zip`）。
- **1:1 shadcn/ui v4 组件体系与多主题展示**：
  - 实现完整的 shadcn/ui v4 对齐组件库、多主题切换体系与 Blocks 演示，新增独立 `ShadcnGallery.NetWasm` 浏览器宿主项目。
- **可执行文档示例**：
  - 新增 `MarkupCookbook`（覆盖控件流、`@key`、`@attributes`、泛型模板、作用域样式、SVG 与表单绑定）与代码优先 UI 示例。

### 修复

- 修复 `AwAUI.LanguageServer` 中 `JsonRpcTransport` 归还 `ArrayPool` 缓冲区后 `JsonDocument` 内存被覆写的问题，并为消息分发增加统一异常防护。
- 修复 `HotPatchCompiler` 对 `const` 字段（`__StyleScope` 及后置代码常量）、父命名空间类型与隐式 `using` 解析的问题；修复侧车 `.awaui.css` 覆写误清另一侧组件样式的问题。
- 修复增强 `#line` 结束列偏移 1 位、Tailwind `FindConflicts` 传递分组、`color-mix` 加权混合、暗色主题选择器与表达式双点守卫等问题。
- 修复 WebGL 临时纹理生命周期、`NavigationMenu` 关闭状态、面积图曲线基线与 `Kbd` 字形显示问题。
- 各项目模板中的 AwAUI 包版本更新到 0.2.0。

### 性能

- 针对 WASM / WebGL 场景实施全 AOT SIMD 渲染优化，进一步降低 `ShadcnGallery.NetWasm` 帧耗与内存分配。

## [0.1.6] - 2026-12-10

### 新增

- 多窗口与异步模态对话框完整 API（#8）：
  - 平台层（`AwAUI.Platform` / `AwAUI.Headless`）新增 `[Flags] WindowCapabilities`、`WindowResizeEdge`、`WindowAttentionKind` 及 `WindowImpl` 虚成员（`Capabilities`、`SetSizeConstraints`、`SetResizable`、`BeginDragResize`、`SetModalBlocked`、`RequestAttention`），支持显式能力探测与 Headless 模拟断言。
  - 托管层（`AwAUI.UI`）新增类型安全父子窗口与异步模态对话框 API：`Window.Owner` / `OwnedWindows`、`Show(Window owner)`、`ShowDialogAsync` / `ShowDialogAsync<TResult>`、`Close(object? dialogResult)`、`ModalStackCoordinator` 嵌套/兄弟模态栈与 `UIHost.IsModalBlocked` 托管输入屏障。
  - 新增带关闭原因的关闭拦截事件（`WindowCloseReason` / `WindowClosingEventArgs` / `Window.ClosingRequested`），支持“点关闭最小化到托盘但不阻断应用退出”；新增多显示器与布局快照辅助（`CurrentScreen`、`CenterOnScreen`、`CenterOnOwner`、`EnsureOnScreen`、`WindowPlacement` / `GetPlacement` / `ApplyPlacement`、`BringToFront`、`RequestAttention`）。
  - `DesktopApplicationLifetime` 新增 `ActiveWindow`、`WindowOpened`、`WindowClosed`、`ActiveWindowChanged`，退出时改为逆序关闭（叶子/模态窗优先）；`Window` 新增 `Deactivated` 与 `IsActiveChanged`。
  - 新增抽象基类 `WindowManager` 及默认实现 `DesktopWindowManager`（命名单例窗 `OpenOrActivate`、`Find` / `FindAll` / `TryActivate` / `CloseByKey` / `CloseSecondaryWindows`、生命周期事件）与 `SingleViewWindowManager`（显式单视图能力边界与可选 `ModalFallbackHandler` 弹层降级），并接入 `Application.WindowManager`、`Application.AddStyleSheet` / `RemoveStyleSheet` 跨窗动态样式同步与 `Component.WindowManager`。
  - 新增多窗口指南文档 `docs/multi-window.md`，升级 `WorkspaceApp` 示例并补齐 `MultiWindowAndModalTests` / `WindowManagerTests`。
- 跨平台系统通知服务与响应式绑定增强：新增 `NotificationService`（覆盖 Win32、macOS、Linux D-Bus、Android、iOS、HarmonyOS 与 Headless）并改进响应式元素绑定。

### 修复

- 修复在 Visual Studio 中启动示例（ControlCatalog.Desktop、TodoApp 等）时抛 `PlatformNotSupportedException`（“AwAUI.Desktop 没有为目标平台引用窗口后端”），而 `dotnet run` 正常的问题（#7）。示例与冒烟测试改为直接引用 `AwAUI.Desktop.Windows / macOS / Linux` 平台元包，`AwAUI.Desktop` 在仓库内始终保持平台中立。
- 修复虚拟化列表滚动时嵌套圆角裁剪导致的内存暴涨问题（#6）。
- 对齐四大桌面后端多窗口语义并修复细节缺陷：Win32 补齐模态引用计数、销毁前先释放模态锁防 Z-order 闪烁、无边框 `WS_POPUP` 8 方向 `BeginDragResize` 与 `FlashWindowEx`；macOS 修正 `addChildWindow:ordered:` 接收者反转并延后至 `Show()` 挂接、`Hide()`/关闭时 `removeChildWindow:` 与 `requestUserAttention:`；X11 补齐 `_NET_WM_MOVERESIZE` 8 方向缩放与 `_NET_WM_STATE_DEMANDS_ATTENTION`；Wayland 接入 `xdg_toplevel.set_parent`（含父窗关闭清理）、`xdg_activation_v1`、`xdg_toplevel.resize` 与能力位声明。
- 加固 Win32 UIA 手写 COM vtable 互操作并新增 `Win32UiaInteropTests` 架构约束测试（#9）。
- 以 `DiagnosticsFeature.IsEnabled` 守卫 DevTools 挂载，确保 NativeAOT 裁剪关闭诊断特性时零残留。
- 各项目模板中的 AwAUI 包版本更新到 0.1.6。

### 性能

- 优化 NativeAOT 冷启动、预编译 GPU 着色器，以及 D3D11、Metal、核心布局、文本排版、字形缓存、滚动、命中测试回放与页面切换样式热路径。

## [0.1.5] - 2026-12-09

### 新增

- Canvas2D 兼容层与双层图表生态（#1）：新增独立可选包 `AwAUI.Canvas2D`（纯 C#、零第三方依赖、NativeAOT 兼容的 HTML5 `CanvasRenderingContext2D` 适配器）及 `AwAUI.Charts` 双层图表体系（声明式组件层 + 高密度 Canvas2D / 场景绘制层）。
- 响应式异步数据与查询缓存层（#4）：新增 `AsyncResource`、`QueryClient`、`InfiniteQuery` 与 `Mutation`，支持声明式异步加载、键控缓存失效、无限分页与变更状态追踪。
- 自定义绘制表面、IME 扩展与 SVG 增强：新增 `DrawingSurface` 即时绘制元素与 `IImeClient` 自定义输入法客户端协议；`AwAUI.Svg` 支持 `<text>` / `<tspan>` 文本排版与 `<marker>` 路径端点标记渲染。
- C# 15 集合构造与二维像素安全索引 API：为 `Filter`、`FontVariation`、`DamageRegion` 增加 `[CollectionBuilder]` 集合表达式与 `ReadOnlySpan<T>` 构造函数，为 `GradientBrush` 系列增加 `ReadOnlySpan<GradientStop>` 构造重载，并为 `Bitmap`、`GlyphMask`、`AtlasPage`、`Edges<T>` / `BoxEdges` 提供零拷贝 `safe ref` 扩展索引器。

### 修复

- 修正渐变色标全不透明判定（完整检查全部色标 alpha）以及 `DrawingSurface.ClipToBounds` 裁剪边界行为。
- 修复 Android / OpenGL ES 冷启动交换链尺寸同步、尺寸过渡期旧帧残留像素与非整数 DPI 窗口缩放抖动问题（#5）。
- Win32 窗口后端将 `WindowOptions.Icon` 同步应用到原生标题栏与任务栏图标（#2）。
- 各项目模板中的 AwAUI 包版本更新到 0.1.5。

### 性能

- 软件光栅化与画笔零分配化：将 `Paint`、`PaintSource`、`GradientShape` 升级为 C# 15 零装箱 `[Union] readonly struct`，在 `RasterContext` 复用单命令 `Shader` 实例并预计算 `GradientBrush` 色标哈希，`GradientsFrame` 与 `DashboardFrame` 每帧 56 KB 托管分配降至约 0 B，`GradientsFrame` 渲染提速 14.7%。
- CSS 动画与属性解析零装箱化：以 4 字段寄存器友好型 `[Union] AnimatedValue` 与 16 属性分块跳转表消除 `AnimationDispatch` 全链路 `object` 装箱，预计算 `@keyframes` 属性采样轨道并短路零时长过渡（`KeyframeRecalc` 提速 5.47×、分配减少 79.1%，`TransitionToggle` 提速 39.0%，`KeyframeTick` 提速 31.9%）；`CssList<T>` 单元素内联与 `ValueReader` 单 Token 通道消除列表和速记属性临时数组；`CssValue` 封闭为 `closed class` 以在编译期穷尽校验视口依赖。
- 布局、UI 虚拟树与编译器工具链加速：CSS Grid（`auto-fit`、`fr` 轨道与跨格项）与 Table（`ColumnSpan` / `RowSpan`）改用 `stackalloc` 与 64 位打包无闭包排序，消除全部内部临时数组与委托分配（`GridAndTableRelayout` 总分配下降 78.2%、`Gen0` 归零）；UI 节点引入单事件内联联合体 `HandlerStore` 并补齐多根/插槽 `.awaui` 模板的 `StaticChildCapacity`；Roslyn 源生成器通过 `netstandard2.0` C# 15 接口静态成员共享符号分析并以 `GlueOutcome` 联合体短路增量管线；CLI 与语言服务器在 `.NET 11` 下启用 `System.Text.Json` 原生联合体源生成反序列化。
- RHI 内存安全硬化与 GLES 函数指针直调：`AwAUI.Rhi.Gles` 开启 C# 15 `updated-memory-safety-rules` 并把 57 个 GL 入口点从托管委托升级为零分配 `delegate* unmanaged[Stdcall]` 原生 `calli` 调用；剥离 `MetalDevice`、`VulkanCommandList`、`D3D11CommandList` 整类 `unsafe` 建立 Discharge / Propagate 安全边界，并用 `BinaryPrimitives` 加速 `WebGLCommandWriter`。

## [0.1.4] - 2026-12-08

### 修复

- 移动平台后端 `AwAUI.Android` 与 `AwAUI.iOS` 首次发布到 NuGet：两者面向 `net10.0-android` / `net10.0-ios` 且需要平台 workload（iOS 还只能在 macOS 上构建），因此故意不加入 `AwAUI.slnx`，改由发布工作流单独打包（ubuntu + android workload 打 Android，macOS runner + ios workload 打 iOS）。此前 `awaui-android-app` / `awaui-ios-app` 模板引用的包在 NuGet 上不存在，模板项目无法还原。
- 各模板中的 AwAUI 包版本更新到 0.1.4。

## [0.1.3] - 2026-12-08

### 修复

- 桌面平台元包 `AwAUI.Desktop.Windows` / `AwAUI.Desktop.macOS` / `AwAUI.Desktop.Linux` 通过 NuGet `buildTransitive` 在应用程序集注入启动注册钩子，修复仅使用 `PackageReference` 时 `UsePlatformDetect()` 仍报“没有为目标平台引用窗口后端”的问题；注册调用是静态硬引用，保持裁剪与 NativeAOT 兼容。
- `awaui-app` 桌面模板改用 `AwAUI.Desktop.*` 平台元包与 `AwAppBuilder`，不再要求手写平台工厂；各模板中的 AwAUI 包版本更新到 0.1.3。
- NuGet 发布流程只打包实际发布项目，避免浏览器示例宿主强制要求 `wasm-tools` workload，并把 `AwAUI.Templates` 纳入发布产物。

### 文档

- 入门文档补充桌面平台元包的 `PackageReference` 配置、跨平台引用方式与按 `RuntimeIdentifier` 裁剪依赖图的示例。

## [0.1.2] - 2026-12-08

### 新增

- Shadcn 组件库新增 AI Elements 与 Typography 组件，ShadcnGallery 扩充文档与示例。
- 新增 AwAUI 介绍博客文章与可视化资源。

### 修复

- NuGet 元包不再包含 symbols，依赖版本不再硬编码。
- CI 打包时跳过示例 AOT 编译。

### 性能

- 降低内存占用，优化 CSS、布局、文本、光栅化与 Metal 热路径。
- 缩小 CSS 匹配缓存键体积，索引父类桶，限制 GPU 阴影缓存上限，并支持批量样式覆盖。
- 优化浏览器 WASM 启动速度。

## [0.1.1] - 2026-12-07

### 新增

- 帧快照 API：`UIHost.CaptureSnapshot(...)` 可捕获当前窗口已呈现帧；`UIRoot.CaptureSnapshot(...)` 统一窗口与无窗口宿主入口，并新增 `UIRoot.SnapshotProvider` 供无头测试和自定义渲染集成注入。
- CSS 3D 透视变换、`preserve-3d`、背面剔除与 3D 命中测试。
- 3D 透视层与零拷贝外部 GPU 纹理互操作；Metal、Direct3D 11、Vulkan、OpenGL ES 3 和 WebGL2 后端支持 `PerspectiveQuad`、未预乘图片与外部纹理集成。
- `GpuViewport` 声明式元素、宿主互操作连接与无头 GPU 互操作能力。
- 原生视图宿主、WebView 后端、Vulkan RHI、HarmonyOS 平台与移动端平台后端。
- 导航栈与导航宿主、产品化热重载开发循环、CLI 工具、`dotnet new` 模板与语言服务器。
- 图表、TreeDataGrid、ColorPicker、复杂文本 shaping，以及控件表单上下文和验证契约。
- CSS Grid subgrid、Box Alignment safe/unsafe 与 baseline 修饰符、`interpolate-size`、`calc-size()` 内在尺寸动画、mask shorthand、`@container style()` 查询、内联格式与表格布局、`caret-color`、`background-blend-mode` 和 `background-attachment`。
- Windows、macOS、Linux、浏览器与无头平台的拖放、菜单、托盘、平台设置、输入、IME、无障碍和精确滚动能力。

### 修复

- 渲染后端回退路径中的 `GetFeature<T>()` 防护，并修正 `UIHost` 在创建渲染目标后的 GPU 互操作连接时机。
- Flex stretch 中无法解析的百分比或 `calc()` 交叉尺寸现在按 `auto` 处理。
- 窗口宿主光栅化使用规范化 DisplayList，避免不一致的呈现结果。
- 渲染与图片编码契约及缺失输出细节。
- HarmonyOS 真机 seccomp 导致 `syscall()` 触发 SIGSYS 的问题。
- 编辑器指令一致性、伪元素动画、输入提示和图表在实时 UI 树中的矢量几何渲染。

### 性能

- 优化 3D 透视剔除、GPU pass 提升、SWAR 软件光栅化、Metal/Direct3D 11 shader、`preserve-3d` 分配和 `GpuViewport` 零重绘呈现。
- 优化 CSS 选择器匹配、缓存、自定义属性存储与 Bloom 过滤。
- 采用 C# 15/preview 能力、SIMD 与指针优化，并移除 `netstandard2.0` 目标。
- 避免无障碍语义树在每个布局帧重建；优化不透明填充快速路径、阴影 mask 缓存、滚动 framebuffer blit、内存占用与整体流畅度。

## [0.1.0] - 2026-11-22

### 新增

- 首个公开发布：纯 C# 跨平台自绘 UI 引擎，包含声明式 `.awaui` 组件、标准 CSS、布局、渲染、文本、平台抽象与内建 DevTools。
- 核心运行时包、桌面与无头后端、浏览器支持、标准控件、DataGrid、MVVM、Fluent 主题、Shadcn 组件、Lucide 图标与标记编译器。
- NuGet Trusted Publishing 发布流程与包元数据。

[0.1.5]: https://github.com/AwAUI/AwAUI/compare/v0.1.4...v0.1.5
[0.1.4]: https://github.com/AwAUI/AwAUI/compare/v0.1.3...v0.1.4
[0.1.3]: https://github.com/AwAUI/AwAUI/compare/v0.1.2...v0.1.3
[0.1.2]: https://github.com/AwAUI/AwAUI/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/AwAUI/AwAUI/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/AwAUI/AwAUI/releases/tag/v0.1.0
