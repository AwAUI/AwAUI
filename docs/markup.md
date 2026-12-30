# AwAUI.Markup 编译器与构建集成

本文档记录 `.awaui` 标记编译器、源生成器与 MSBuild 构建集成中的关键特性与跨项目实践。

## 1. 组件实例 `@ref`（`Ref<T>`）

除了内建元素与元素包装类型（`Ref<Element>`）之外，`@ref` 也支持直接获取任意 `Component` 派生组件（含第三方控件）的存活实例：

```razor
@using ThirdParty

<Spreadsheet @ref="_sheet" Workbook="@_book" />

@code {
    readonly Ref<Spreadsheet> _sheet = new();

    protected override void OnMount()
    {
        _sheet.Current?.SelectCell("A1");
    }
}
```

- **类型安全**：编译器为没有自定义 `Ref` 属性的组件生成 `Component.SetRef(node, _sheet)`，支持目标组件类型、基类（如 `Ref<Component>`）、接口与泛型组件；若类型不匹配，会在编译期直接报错并映射回 `.awaui` 所在行。
- **生命周期**：存活实例在挂载时写入 `Current`（`OnMount` 与 `UseEffect` 中即可访问）；父组件重建仅更新 Props 载体时 `Current` 保持指向同一个存活实例；切换 `@ref` 目标时旧 `Ref<T>` 清空、新 `Ref<T>` 立即指向存活实例；卸载时先执行 `OnUnmount`，摘离后自动清空为 `null`。
- **与自带 `Ref<Element>` 属性的控件兼容**：对于如 `AwAUI.Controls.Control` 等自带 `public Ref<Element>? Ref { get; set; }` 的控件，传入 `Ref<Element>` 仍绑定到元素的 `Ref` 属性；传入 `Ref<Button>` 等组件类型引用时则自动绑定到组件实例。
- **纯 C# 写法**：在手写 `Component.Build()` 中可使用链式扩展 `new Spreadsheet { Workbook = _book }.WithRef(_sheet)`（或 `Component.SetRef(instance, _sheet)`）。

## 2. 将 C# `Node` 辅助方法作为容器标签使用

当存在返回 `Node` 的布局或包装辅助方法（例如 `params Node[]`、`NodeList`、`IEnumerable<Node>`、`IReadOnlyList<Node>`、`ReadOnlySpan<Node>`、单节点 `Node` 或 `Fragment`）时，可以直接以大写标签语法向它传入标记子节点，无需改写成完整组件或退回 `@(Helper(...))`：

```razor
<Column Gap="12">
    <text>第一行</text>
    <text>第二行</text>
</Column>

@code {
    static Node Column(int gap = 8, params Node[] children) =>
        new Div
        {
            Style = $"display: flex; flex-direction: column; gap: {gap}px",
            Children = new NodeList(children),
        };
}
```

- **查找顺序**：同名 `AwAUI.UI.Node` 派生类型始终优先于辅助方法，完全兼容既有组件标签；未匹配到类型时，依次查找本组件及基类方法、`@using static`（支持文件内、`_Imports.awaui` 与项目级 `global using static`）导入的静态方法，以及限定静态类写法（如 `<LayoutHelpers.Column Gap="8">…</LayoutHelpers.Column>`）。
- **参数与插槽映射**：支持方法重载选择、命名参数映射（大小写不敏感并兼容 kebab-case 与 `@onclick` 事件包装）、可选参数、泛型方法（`<Tagged<int> Tag="7">…</Tagged>`）、具名插槽/模板子标签以及循环中的 `@key`。
- 原有 `@(Helper(...))` 表达式写法继续完全兼容。

## 3. `internal` 与 `sealed` 组件（代码后置访问级别）

当组件存在代码后置 `partial` 声明（`*.awaui.cs` 或同程序集同命名空间下的 `partial class`）时，生成器省略类头上的 `public`，仅产出 `partial class <Name>`，从而完全尊重代码后置声明的访问级别与修饰符：

```csharp
// ChaptersScreen.awaui.cs
namespace MyApp.Screens;

internal sealed partial class ChaptersScreen : Component
{
    public ChapterModel Chapter { get; set; } = new();
}
```

- 代码后置可自由声明 `internal`、`internal sealed`、`public`、`public sealed` 等修饰符，不再触发 `CS0262`，也不必为迁移 `.awaui` 将内部类型和内部 Prop 类型暴露为 `public`。
- 若代码后置已经声明派生自 `Component` 的基类（如 `: Component` 或 `: MyBaseScreen`）且 `.awaui` 未写 `@inherits`，生成器同时省略默认基类 `: global::AwAUI.UI.Component`，避免 `CS0263`。
- 不含代码后置的独立 `.awaui` 文件仍默认生成 `public partial class`，保持组件库与既有行为兼容。

## 4. 跨项目链接 `.awaui` 与 `_Imports.awaui`

当浏览器头、移动端头或测试项目通过链接复用另一个项目的源码时（例如 `<Compile Include="..\..\src\AppHost\*.cs" Link="AppHost\%(Filename)%(Extension)" />`），`AwAUI.Markup` 的 MSBuild 目标（`AwAUI.Markup.targets`）提供以下构建集成能力：

1. **自动发现链接的伴生 `.awaui`**：凡通过 `<Compile>` 链接进来的 `*.awaui.cs`，自动将同目录存在的 `*.awaui`、`*.awaui.css` 与 `*.awaui.global.css` 纳入 `AdditionalFiles`。
2. **声明外部标记源目录（推荐包含独立 `.awaui` 时使用）**：通过 `AwAUIMarkupSourceDir` 一次性纳入另一个项目目录下的全部 `**/*.awaui`、`*.awaui.css`、`*.awaui.global.css`（自动排除 `bin` / `obj`）：

   ```xml
   <!-- 属性形式（支持分号分隔多个目录） -->
   <PropertyGroup>
     <AwAUIMarkupSourceDir>..\..\src\MyApp.Host</AwAUIMarkupSourceDir>
   </PropertyGroup>

   <!-- 或项形式：可额外指定 RootNamespace，按源目录相对路径推导子命名空间 -->
   <ItemGroup>
     <AwAUIMarkupSourceDir Include="..\..\src\MyApp.Host" RootNamespace="MyApp.Host" />
   </ItemGroup>
   ```

3. **自动发现磁盘祖先目录的 `_Imports.awaui`**：对于通过上述方式或手动 `<AdditionalFiles Include="..\MyApp.Host\Screens\*.awaui" />` 加入的 `.awaui` 文件，MSBuild 会在编译前沿每个 `.awaui` 文件所在的磁盘目录向上查找 `_Imports.awaui` 并自动加入 `AdditionalFiles`（同时生成器在解析路径时规范化 `..` 与路径分隔符）。这样既不需要手写 `_Imports.awaui` 项，又满足 Roslyn 增量缓存与 `RS1035` 约束。

### 排查与手动配置

- 若希望关闭自动发现并完全手动管理 `AdditionalFiles`，可设置 `<EnableAwAUILinkedMarkupDiscovery>false</EnableAwAUILinkedMarkupDiscovery>`。
- 手动指定链接文件时，若需覆盖默认命名空间，可在 `.awaui` 顶部显式声明 `@namespace`，或使用 `<AwAUIMarkupSourceDir Include="..." RootNamespace="..." />`。
- 手动关闭自动发现时，需同时将对应的 `.awaui` 与其所在目录及父目录的 `_Imports.awaui` 加入 `<AdditionalFiles>`：

  ```xml
  <ItemGroup>
    <AdditionalFiles Include="..\..\src\MyApp.Host\Screens\*.awaui" />
    <AdditionalFiles Include="..\..\src\MyApp.Host\_Imports.awaui" />
  </ItemGroup>
  ```
