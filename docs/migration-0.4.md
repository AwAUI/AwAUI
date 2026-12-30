# 从 AwAUI 0.3 迁移到 0.4

本文汇总从 AwAUI `0.3.x` 升级到 `0.4.0` 的全部破坏性变更、前后代码对照与推荐同步采用的 0.4 新特性。完整变更列表见 [CHANGELOG.md](../CHANGELOG.md)。

## 1. 升级包与工具

将项目中的 AwAUI 包版本升级到 `0.4.0`，并更新本地模板与 CLI：

```sh
dotnet new install AwAUI.Templates@0.4.0
dotnet tool update -g AwAUI.Cli
```

> **提示**：0.4.0 合并了部分桌面构建器重载并移除了早期已弃用的兼容成员。如果项目引用了基于 0.3 编译的第三方组件库或内部二进制程序集，请同步针对 `0.4.0` 重新编译。

---

## 2. 标准控件（`AwAUI.Controls`）

### 2.1 `IsEnabled` 统一为 `Disabled`

以下控件移除了 `IsEnabled`，统一使用 `Disabled`：
`CheckBox`、`ComboBox`、`MaskedTextBox`、`NumericUpDown`、`RadioButton`、`Slider`、`TextBox`。

```razor
@* 0.3 *@
<TextBox Text="@Name" IsEnabled="@CanEdit" />
<CheckBox IsChecked="@Agree" IsEnabled="@(!IsBusy)" />

@* 0.4 *@
<TextBox Text="@Name" Disabled="@(!CanEdit)" />
<CheckBox IsChecked="@Agree" Disabled="@IsBusy" />
```

若原代码同时设置了 `Disabled` 与 `IsEnabled`，合并为：

```csharp
Disabled = disabled || !enabled
```

### 2.2 `IsReadOnly` → `ReadOnly`、`IsInvalid` → `Invalid`、`ValidationMessage` → `Error`

| 类型 | 0.3 | 0.4 | 说明 |
|---|---|---|---|
| `TextBox` | `IsReadOnly` | `ReadOnly` | 原先同时设置两者时改为 `readOnly \|\| isReadOnly` |
| `MaskedTextBox` | `IsReadOnly` | `ReadOnly` | 同上 |
| `NumericUpDown` | `IsReadOnly` | `ReadOnly` | 0.4 起只读状态同样阻止键盘方向键 / PageUp / PageDown 调值 |
| `TextBox` | `IsInvalid` | `Invalid` | 原先同时设置两者时改为 `invalid \|\| isInvalid` |
| `FormFieldState` | `ValidationMessage` | `Error` | 表单字段校验错误消息统一属性名 |

---

## 3. Shadcn 组件（`AwAUI.Shadcn`）

### 3.1 `Calendar` 与 `DatePicker`

| 组件 | 0.3 | 0.4 | 说明 |
|---|---|---|---|
| `Calendar`、`DatePicker` | `FromDate` / `ToDate` | `MinDate` / `MaxDate` | 日期可选范围边界 |
| `Calendar`、`DatePicker` | `IsDateDisabled` | `DisabledDates` | 多个禁用条件用 `\|\|` 合并 |
| `Calendar` | `Month` / `DefaultMonth` | `DisplayDate` / `DefaultDisplayDate` | 当前展示月份（受控 / 非受控） |
| `Calendar` | `MonthChanged` / `OnMonthChange` | `DisplayDateChanged` | 合并到统一回调 |
| `Calendar` | `ShowWeekNumber` | `ShowWeekNumbers` | 复数命名统一 |

```razor
@* 0.3 *@
<Calendar Month="@_month"
          OnMonthChange="m => _month = m"
          FromDate="@_min"
          ToDate="@_max"
          IsDateDisabled="@IsWeekend"
          ShowWeekNumber="true" />

@* 0.4 *@
<Calendar DisplayDate="@_month"
          DisplayDateChanged="m => _month = m"
          MinDate="@_min"
          MaxDate="@_max"
          DisabledDates="@IsWeekend"
          ShowWeekNumbers="true" />
```

### 3.2 `Combobox` 移除 `Command` 子组件兼容适配

`Combobox` 不再自动转换嵌套的 `CommandList` / `CommandItem` / `CommandGroup` / `CommandSeparator` / `CommandEmpty` 子组件，请直接使用 `Combobox*` 部件；`Combobox.ShowClear` 改用 `Clearable`。

```razor
@* 0.3 *@
<Combobox @bind-Value="_framework" ShowClear="true">
    <CommandList>
        <CommandEmpty>No results.</CommandEmpty>
        <CommandGroup Heading="Frameworks">
            <CommandItem Value="awaui">AwAUI</CommandItem>
        </CommandGroup>
        <CommandSeparator />
    </CommandList>
</Combobox>

@* 0.4 *@
<Combobox @bind-Value="_framework" Clearable="true">
    <ComboboxEmpty>No results.</ComboboxEmpty>
    <ComboboxGroup Label="Frameworks">
        <ComboboxItem Value="awaui">AwAUI</ComboboxItem>
    </ComboboxGroup>
    <ComboboxSeparator />
</Combobox>
```

> 独立的 `Command` 组件仍使用 `CommandInput` / `CommandList` / `CommandItem`，不受影响。

### 3.3 `DataTableColumn<T>`

| 0.3 | 0.4 |
|---|---|
| `DataTableColumn<T>.Sortable` | `DataTableColumn<T>.EnableSorting` |

### 3.4 `Trace` 系列组件

| 0.3 | 0.4 |
|---|---|
| `TraceLabel` | `TraceTitle` |
| `TraceItem` | `TraceCollapsible` |
| `TraceTrigger` | `TraceCollapsibleTrigger` |
| `TraceContent` | `TraceCollapsibleContent` |
| `TraceContent.ForceMount` | `TraceCollapsibleContent.KeepMounted` |

---

## 4. 应用入口、构建器与平台服务

### 4.1 已移除的弃用入口与快捷属性

| 0.3 | 0.4 |
|---|---|
| `AwAppBuilder.UsePlatformDetect()` | 删除调用（平台检测已是默认行为） |
| `AppBuilder.UseDefaultTextEngine()` | 删除调用；追加字体改用 `UseFont(...)` / `UseEmbeddedFont(...)` / `ConfigureFonts(...)` |
| `AwAppBuilder.Run(Node root)` | `Run<TRoot>(args)` 或 `Run(args, context => root)` |
| `AwApp.Run(...)` | `AwAppBuilder.Create().Run<TRoot>(args)`（或对应平台构建器）；无消息循环宿主用 `AwApp.CreateHost(...)` |
| `Window.StorageProvider` / `Launcher` / `Notifications` / `MenuBar` | `window.Platform.Files` / `Launcher` / `Notifications` / `MenuBar` |
| `UIRoot.StorageProvider` / `Launcher` | `root.Platform.Files` / `Launcher` |

平台服务不再用 `null` 表示不可用，调用前请检查 `IsSupported`（详见[平台服务参考](platform-services.md)）。

### 4.2 桌面构建器签名统一

- **`ConfigureHost` 上下文类型**：移除空子类 `DesktopHostContext`，统一使用 `AppHostContext`。
- **合并默认参数重载**：
  - `UseGpuRenderer(bool preferGpu = true)` 合并原无参重载；
  - `UseAppId(string appId, string? displayName = null, string? iconUri = null)` 合并原有重载。

普通调用写法无需修改；若代码中将上述方法作为委托方法组传递，改为显式 lambda 即可：

```csharp
// 0.3（方法组绑定旧重载）
Action<AwAppBuilder> enableGpu = b => b.UseGpuRenderer(); // 正常
Func<AwAppBuilder, AwAppBuilder> fn = AwAppBuilderExtensionsOrMethodGroup; // 若绑定旧无参签名需改为 lambda
```

---

## 5. 核心 UI、响应式、场景、诊断与编译器

| 模块 / 类型 | 0.3 | 0.4 | 说明 |
|---|---|---|---|
| `Resource<T>`、`AsyncResource<T>` | `Refresh()` | `Reload()` | 重新加载异步资源 |
| `NodeList.Add` | `Add(text: "hi")` | `Add(node: "hi")` 或 `Add("hi")` | 统一接收 `Node?`，字符串仍隐式转为文本节点，`null` 仍被忽略 |
| `ElementTreeObserver` | `OnChildMoved(Element parent, Element child)` | `OnChildMoved(Element parent, Element child, Element? before)` | 只保留三参数版本；`before == null` 表示移到末尾 |
| `Element` | `GetBoundingRect()` | `BoundingRect` | 直接读取属性 |
| `DamageRegion` | `Merge(rect)` | `Union(rect)` | 矩形并集命名统一 |
| `AwAUI.Diagnostics.Inspection.SourceLocation` | `FilePath` | `File` | 源码位置字段名统一 |
| `CSharpEmitOptions` | `EmitLineDirectives = false / true` | `LineDirectiveMode = LineDirectiveMode.None / Classic` | 默认为 `LineDirectiveMode.Classic`，另支持 `Enhanced` |
| `HotReloadFeature` | `LegacyEnvironmentVariableName` | `EnvironmentVariableName` | 常量不再公开；运行时仍兼容读取旧环境变量 `AwAUI_HOTRELOAD` |

---

## 6. 迁移后推荐同步采纳的 0.4 新特性

完成编译与回归测试后，可按需启用以下 0.4 新增能力：

- **`.awaui` 编译器能力**（见 [AwAUI.Markup 编译器与构建集成](markup.md)）：
  - 在任意 `Component` 派生控件上直接使用 `@ref="_field"`（`Ref<T>`）；
  - 将返回 `Node` 的辅助方法直接写成容器标签（`<Column Gap="12">…</Column>`）；
  - 在 `.awaui.cs` 代码后置保留 `internal` / `internal sealed` 访问级别；
  - 跨项目共享 `.awaui` 时通过 `<AwAUIMarkupSourceDir>` 与自动发现祖先 `_Imports.awaui` 简化项目文件。
- **macOS NativeAOT 低内存预设**：对小堆桌面应用可在发布时追加 `-p:AwAUILowMemory=true`（独立于 `SizeOptimized`，详见 [入门指南：发布](getting-started.md#8-发布)）。
- **文件上传、富文本粘贴与拖拽排序**：可直接使用 `AwAUI.Controls` 新增的 `<FileUpload>`、`<DropZone>`，以及 `ListBox` / `TabControl` / `TreeView` 的 `OnReorder` 与 Shadcn `DataTable` 的 `OnRowReorder` / `OnColumnReorder`。
- **代码格式化与 IDE 导航**：在 CI 中加入 `awaui format --check`，并在 VS Code / Rider / Visual Studio 中使用 F7 在 `.awaui` / 生成代码 / code-behind 之间切换。
