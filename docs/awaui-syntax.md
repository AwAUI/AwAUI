# `.awaui` Component Syntax

An `.awaui` file is a single-file declarative component that compiles at build time (via `AwAUI.Markup`) into a C# `partial class` deriving from `AwAUI.UI.Component`.

Each `.awaui` file can contain:
1. **Directives** (`@using`, `@namespace`, `@inherits`, `@implements`, `@typeparam`, `@attribute`)
2. **Markup template** (HTML-like intrinsic elements + PascalCase AwAUI/custom components)
3. **C# logic** (`@code { ... }` and optional `.awaui.cs` code-behind)
4. **Component styles** (`<style>` scoped by default, or `<style global>`)

---

## Minimal Example

```razor
@using AwAUI.Themes.Fluent

<div class="card">
    <text class="title">Counter: @_count.Value</text>
    <Button IsAccent="true" @onclick="() => _count.Value++">Increment</Button>
</div>

@code {
    readonly State<int> _count = new(0);
}

<style>
    .card {
        display: flex;
        flex-direction: column;
        gap: 12px;
        padding: 20px;
    }

    .title {
        font-size: 20px;
        font-weight: 600;
    }
</style>
```

---

## Top-Level Directives

| Directive | Purpose | Example |
|---|---|---|
| `@using` | Import a C# namespace into the generated component | `@using AwAUI.Shadcn` |
| `@namespace` | Override the default namespace inferred from the folder path | `@namespace MyApp.Views` |
| `@inherits` | Specify a custom base class (must derive from `Component`) | `@inherits MyBaseComponent` |
| `@implements` | Implement one or more interfaces | `@implements IDisposable` |
| `@typeparam` | Declare a generic type parameter on the component | `@typeparam TItem where TItem : class` |
| `@attribute` | Apply an attribute to the generated class | `@attribute [Serializable]` |

> [!NOTE]
> Web/Blazor-specific directives (`@inject`, `@page`, `@layout`, `@model`, `@section`, `@functions`, etc.) are intentionally unsupported and report `AW4007`. See `samples/MarkupCookbook` for 10 executable recipes covering slots, scoped templates, generics, `@attributes`, `::deep`, inline `<svg>`, `_Imports.awaui`, and `AwAUIDirectBindings`.

Comments can use Razor-style `@* ... *@` (stripped during compilation) or XML/HTML `<!-- ... -->`.

---

## Intrinsic Elements vs. Components

Tag casing determines whether an element is a built-in DOM-like `Node` or a C# `Component` / `Control`:

- **Lowercase tags** map to built-in AwAUI elements:
  - `<div>`, `<span>`, `<text>`, `<img>`, `<input>`, `<textarea>`, `<canvas>`, `<svg>`, `<path>`
- **PascalCase tags** instantiate C# components and controls:
  - `<Button>`, `<TextBox>`, `<DataGrid>`, `<AwAUI.Shadcn.Dialog>`, or your own `<TodoRow>`

---

## Inline C# Expressions

Use `@identifier` or `@(expression)` anywhere in text content or attribute values:

```razor
<text>Total: @_items.Value.Count</text>
<Button @onclick="ToggleTheme">@(_dark.Value ? "Light" : "Dark")</Button>
<Button class="@(isActive ? "btn active" : "btn")">Filter</Button>
```

---

## Control Flow (`@if`, `@foreach`, `@for`, `@switch`)

Standard C# control flow statements work directly inside markup:

### Conditional Rendering (`@if` / `else`)

```razor
@if (_visibleItems.Value.Count == 0)
{
    <div class="empty">
        <text>No tasks in this view</text>
    </div>
}
else
{
    <div class="list">
        <text>@_visibleItems.Value.Count items</text>
    </div>
}
```

### Loops (`@foreach`, `@for`, `@while`) and `@key`

Use `@key` on repeated elements or components so AwAUI's reconciler preserves component instances, focus, and state when items are reordered, inserted, or removed:

```razor
@foreach (var item in _visibleItems.Value)
{
    <TodoRow @key="item.Id"
             Item="item"
             OnToggle="_toggleItemHandler"
             OnRemove="_removeItemHandler" />
}
```

> [!TIP]
> Always provide a stable, unique `@key` (such as an entity ID) inside `@foreach` loops. Avoid using the loop index if items can be added, removed, or sorted.

---

## Data Binding (`@bind` and `@bind-*`)

### Two-Way Binding on Intrinsic `<input>` / `<textarea>`

Bind a `State<T>` directly with `@bind`:

```razor
<input class="draft-input"
       @bind="_draft"
       placeholder="Add a task and press Enter..."
       @onsubmit="AddTask" />
```

### Two-Way Binding on Components (`@bind-Property`)

For components that expose a `Property` + `PropertyChanged` pair (such as `AwAUI.Shadcn.Input`, `Checkbox`, or `Switch`), use `@bind-<Property>`:

```razor
<AwAUI.Shadcn.Input Id="workspace" @bind-Value="workspaceName" />
<AwAUI.Shadcn.Checkbox @bind-Checked="acceptTerms" />
```

For `AwAUI.Controls` that expose explicit value/change callbacks (such as `TextBox`), you can either bind `Text` and `TextChanged` explicitly or use `@bind-Text`:

```razor
<TextBox Text="@_search.Value" TextChanged="v => _search.Value = v" Watermark="Search..." />
```

---

## Event Handling (`@on*`)

Attach event handlers to intrinsic elements or components using `@on<event>`:

- `@onclick` — Pointer click / button activation
- `@onsubmit` — Enter key / form submission on inputs
- `@oninput` / `@onchange` — Text or value changes
- `@onkeydown` / `@onkeyup` — Keyboard events
- `@onpointerdown` / `@onpointermove` / `@onpointerup` — Pointer events
- `@onwheel` / `@onscroll` — Mouse wheel, precision trackpad scroll, and scroll container events
- `@onpinch` / `@onrotate` / `@onswipe` / `@onsmartmagnify` — Touch gestures and OS-native trackpad gestures (`PinchEvent`, `RotateEvent`, `SwipeEvent`, `SmartMagnifyEvent`; trackpad gestures dispatch directly without attaching a recognizer)

Handlers can be method groups (`@onclick="AddTask"`) or lambdas (`@onclick="() => _count.Value++"`).

---

## Element & Component References (`@ref`)

Capture a reference to a built-in `Element` or `Component` using `Ref<T>` and `@ref`:

```razor
<AwAUI.UI.Button class="aw-button" @ref="_popupAnchor" @onclick="TogglePopup">
    Open Popup
</AwAUI.UI.Button>

<Popup Anchor="@_popupAnchor" IsOpen="@_popupOpen.Value" IsOpenChanged="v => _popupOpen.Value = v">
    <text>Anchored content</text>
</Popup>

@code {
    readonly Ref<Element> _popupAnchor = new();
    readonly State<bool> _popupOpen = new(false);

    void TogglePopup() => _popupOpen.Value = !_popupOpen.Value;
}
```

---

## `@code` Blocks and `.awaui.cs` Code-Behind

You can place fields, properties, `State<T>`, `Computed<T>`, and methods inside `@code { ... }`, or split them into a partial class in `<ComponentName>.awaui.cs`:

```csharp
// App.awaui.cs
namespace TodoApp;

public sealed partial class App
{
    readonly State<string> _draft = new("");
    readonly State<List<TodoItem>> _items = new([]);
    readonly Computed<int> _activeCount;

    public App()
    {
        _activeCount = new Computed<int>(() => _items.Value.Count(i => !i.Done));
    }

    void AddTask() { /* ... */ }
}
```

---

## Component Styles (`<style>`, `<style global>`)

`.awaui` supports embedded CSS blocks and adjacent `*.awaui.css` / `*.awaui.global.css` files:

- `<style>`: **Scoped to the component by default** (rewritten with `[aw-xxxxxxxx]`; use `::deep` to target child components). Do **not** write `<style scoped>` (`AW4010`).
- `<style global>`: Registers rules globally (for example `:root` CSS custom properties or app-wide defaults).

```razor
<style global>
    :root {
        background-color: var(--aw-bg);
        color: var(--aw-text);
        font-family: var(--aw-font-family);
    }
</style>

<style>
    .panel {
        padding: 24px;
        border-radius: 12px;
        background-color: var(--aw-surface);
    }
</style>
```

Build-time CSS emitted into generated C# code (`<style>`, `<style global>`, adjacent `*.awaui.css` / `*.awaui.global.css`, `<AwAUIGlobalStylesheet>`, and `<AwAUITailwindStylesheet>`) is automatically minified by default. Set `<AwAUICssMinify>false</AwAUICssMinify>` in your `.csproj` to keep the original formatting (or `<AwAUITailwindMinify>false</AwAUITailwindMinify>` to override Tailwind stylesheets only).

---

## Fine-Grained Direct Bindings (opt-in)

Set `<AwAUIDirectBindings>true</AwAUIDirectBindings>` in your `.csproj` to let the compiler turn these into fine-grained bindings when they read a `State<T>` / `Computed<T>` member of the component (`member.Value` or `this.member.Value`):

- `class="..."` → `BindClass`
- `style="..."` → `BindStyle`
- `<text>@expr</text>` (a single expression child) → `DirectBinding.Text`

When that state changes, only the bound element is updated. The component does not re-run `Build()` for it, so there are no new `Div` / `Text` descriptors and no reconciliation for that change. If an expression's static type may be a node (`Node`, `NodeList`, `object`, an interface or a non-sealed class), `<text>@expr</text>` falls back to a normal child.

The compiler does not generate bindings inside `@for` / `@while` bodies (the loop variable is shared across iterations), for `ref` iteration variables, or on elements that use `@attributes` (splatting merges `class` / `style`).

This is opt-in because it changes one pattern: a state that is read **only** in bound positions no longer triggers a component rebuild. Code that mutates a plain field and then bumps such a state to force a re-render will stop updating. Make that field a `State<T>` instead.

---

## Pure C# Component Interop

Because every `.awaui` file compiles to a standard `partial class` inheriting `Component`, `.awaui` templates and pure C# `Component` subclasses compose seamlessly in both directions. You can also skip markup entirely; `samples/PureCSharpTodo` is a complete interactive application written 100% in C# with `Component.Build()`, `State<T>`/`Computed<T>`, Context, `Ref<Element>`, standard CSS, Fluent controls, stable keys, and no `.awaui` files:

```csharp
// Components/SummaryBadge.cs
using AwAUI.UI;

namespace TodoApp.Components;

public sealed partial class SummaryBadge : Component
{
    public int ActiveCount { get; set; }
    public int TotalCount { get; set; }

    protected override Node Build() =>
        new Div
        {
            Class = "summary-badge",
            Children = [new Text($"{ActiveCount} / {TotalCount} active")],
        };
}
```

Use `<SummaryBadge>` directly inside any `.awaui` file:

```razor
@using TodoApp.Components

<SummaryBadge ActiveCount="@_activeCount.Value" TotalCount="@_items.Value.Count" />
```
