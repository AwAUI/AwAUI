# PureCSharpTodo —— 100% 纯 C# 构建 UI

这个示例**没有任何 `.awaui`、XAML 或样式标记文件**：窗口内容、组件树、状态、事件、样式全部写在 C# 里，同时保留了声明式模型（`UI = f(state)` + 协调器 diff）。

```sh
dotnet run --project samples/PureCSharpTodo            # 默认 GPU，失败自动回退软件渲染
dotnet run --project samples/PureCSharpTodo -- --software
```

## 文件结构

| 文件 | 作用 |
|---|---|
| `Program.cs` | `AwAppBuilder` 启动桌面应用，`MainWindow.Content = new App()` |
| `App.cs` | 根组件：实现 `Build()`，用 `Provide` 注入 `TodoStore`，挂载全局 CSS |
| `AppStyles.cs` | 标准 CSS 字符串（`GlobalStyleSheet`），颜色取 Fluent 主题变量 |
| `TodoStore.cs` | 纯 C# 状态对象：`State<List<TodoItem>>`、`State<string>`、`Computed<int>`、`Computed<IReadOnlyList<TodoItem>>` |
| `Models.cs` | 记录类型与种子数据 |
| `Components/AppHeader.cs` | 标题 + 统计，`Use<TodoStore>()` 读取上下文 |
| `Components/SummaryBadge.cs` | 带 Props 的纯 C# 组件（`PropsEqual` / `AdoptProps` 由源生成器产出） |
| `Components/Composer.cs` | 受控 `TextBox` + 按钮；`Ref<Element>` 在添加后恢复焦点 |
| `Components/FilterBar.cs` | 过滤按钮、批量操作；`Cx` 条件类名、`null` 条件节点 |
| `Components/TodoList.cs` | 读取 `Computed` 可见项，循环创建子组件并设置 `Key` |
| `Components/TodoRow.cs` | 单行任务：受控 `CheckBox`、删除按钮、`data-todo-id` |
| `Components/EmptyState.cs` | 空状态组件 |
| `Components/AppFooter.cs` | 主题切换：`State<bool>` + `FluentTheme.SetVariant` |

## 与 SwiftUI 的对应关系

| SwiftUI | 本示例 |
|---|---|
| `struct View { var body: some View }` | `class App : Component { protected override Node Build() }` |
| `VStack { ... }` / 尾随闭包 | `new Div { Children = [ ... ] }`（集合表达式） |
| `@State var count` | 字段 `readonly State<int> _count = new(0)`，在 `Build()` 中读 `.Value` 即自动订阅 |
| 计算属性 / 派生视图 | `Computed<T>`，惰性求值、依赖变化才重算 |
| `@EnvironmentObject` / Environment | `Provide(store, node)` + `Use<TodoStore>()` |
| `@FocusState` / `scrollTo` | `Ref<Element>` + `element.Focus()` |
| `.padding()` / `.background()` 修饰符链 | 标准 CSS：`Class` / `Style` / `GlobalStyleSheet` |
| `ForEach(items, id: \.id)` | `for (...)` 中创建子组件并设置 `Key = item.Id` |

注意：C# 没有 result builder，因此没有 SwiftUI 那种尾随闭包 DSL；组件树用对象初始化器和集合表达式描述，类型检查完全在编译期完成。

## 关键点

- **声明树是临时的**：每次 `Build()` 都 new 一棵新的 `Node` 树，协调器把它 diff 到保留的 `Element` 树上；不要缓存或修改已经返回的节点。
- **状态放 `State<T>`**：集合整体替换（`Items.Update(list => newList)`），原地 `Add` 不会触发更新。
- **上下文避免逐层传参**：`App` 只 `Provide` 一次，任意深度的子组件都能 `Use<TodoStore>()`。
- **Props 胶水需要源生成器**：`.csproj` 里以 analyzer 方式引用 `AwAUI.Generators`（本项目关闭了 `.awaui` 编译器，只保留这一项）。
- **样式仍走 CSS 引擎**：本示例用 `GlobalStyleSheet`；也可以给单个 `Control` 设 `Class` / `Style`，或接入 Tailwind。
