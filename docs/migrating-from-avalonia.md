# Migrating from Avalonia to AwAUI

This guide helps Avalonia developers map familiar XAML, styling, control, and application startup concepts to AwAUI.

---

## Conceptual Overview

| Concept | Avalonia | AwAUI |
|---|---|---|
| **Markup** | `.axaml` (XML / XAML) | `.awaui` (Razor-style single-file components compiled to C#) |
| **Styling** | `Style`, `ControlTheme`, `Setter`, `Selector` | Standard CSS (`<style scoped>`, `<style global>`, `.css` files) or Tailwind v4 |
| **Layout** | `StackPanel`, `Grid`, `DockPanel` measure/arrange | CSS Flexbox, CSS Grid, Block/Inline, plus `StackPanel`/`Grid`/`DockPanel` wrappers |
| **State & Binding** | `INotifyPropertyChanged`, `{Binding ...}`, `x:DataType` | `State<T>` / `Computed<T>` with `@` expressions & `@bind`, or `AwAUI.Mvvm` |
| **Rendering** | Skia / Direct2D | Pure C# software renderer (`AwAUI.Render`) + native GPU backends (D3D11 / Metal / GLES / WebGL2) |
| **Startup** | `AppBuilder.Configure<App>()` | `AwAppBuilder.Create()...Run<App>(args)` |

---

## 1. Markup: XAML → `.awaui`

In Avalonia, UI is written in `.axaml` with XML namespaces and `{Binding}` syntax. In AwAUI, UI is written in `.awaui` with C# expressions, `@if`, `@foreach`, and `@code` (or `.awaui.cs`).

**Avalonia (`.axaml`)**

```xml
<UserControl xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             x:Class="MyApp.CounterView">
  <StackPanel Spacing="12" Margin="20">
    <TextBlock Text="{Binding CountText}" FontSize="20" FontWeight="SemiBold" />
    <Button Content="Increment" Command="{Binding IncrementCommand}" Classes="accent" />
  </StackPanel>
</UserControl>
```

**AwAUI (`.awaui`)**

```razor
@using AwAUI.Themes.Fluent

<div class="counter-panel">
    <text class="title">Count: @_count.Value</text>
    <Button IsAccent="true" @onclick="() => _count.Value++">Increment</Button>
</div>

@code {
    readonly State<int> _count = new(0);
}

<style scoped>
    .counter-panel {
        display: flex;
        flex-direction: column;
        gap: 12px;
        margin: 20px;
    }

    .title {
        font-size: 20px;
        font-weight: 600;
    }
</style>
```

### Key Syntax Differences

- **Conditionals**: Replace `IsVisible="{Binding ShowEmpty}"` with `@if (showEmpty) { ... }`.
- **Lists**: Replace `<ItemsControl ItemsSource="{Binding Items}">` with `@foreach (var item in items)` + `@key="item.Id"`, or use `<ItemsControl>` / `<ItemsRepeater>` when virtualization or control semantics are needed.
- **Two-way binding**: Replace `Text="{Binding Draft, Mode=TwoWay}"` with `@bind="_draft"` (on `<input>`) or `@bind-Value` / `@bind-Text` (on components).

---

## 2. Styles & Themes: Avalonia Styles → CSS

Avalonia uses `Style` selectors (`Button.accent:pointerover`), `Setter`, and `DynamicResource`. AwAUI uses standard CSS:

**Avalonia**

```xml
<Style Selector="Button.danger">
  <Setter Property="Background" Value="#DC2626" />
  <Setter Property="Foreground" Value="White" />
</Style>
<Style Selector="Button.danger:pointerover">
  <Setter Property="Background" Value="#B91C1C" />
</Style>
```

**AwAUI CSS**

```css
.danger {
    background-color: #dc2626;
    color: #ffffff;
}

.danger:hover {
    background-color: #b91c1c;
}
```

- Replace `DynamicResource` / `ThemeDictionaries` with CSS custom properties (`--aw-bg`, `--aw-surface`, `--aw-accent`) and `FluentTheme.SetVariant(root, ...)` or `ShadcnTheme.SetDark(root, ...)`.
- Replace `ControlTheme` template overrides by styling `aw-*` classes and `part` selectors, or overriding `Template` on structural controls.

---

## 3. Control Mapping

### `AwAUI.Controls` (Stack A — Fluent)

| Avalonia Control | AwAUI Equivalent | Notes |
|---|---|---|
| `Button`, `RepeatButton`, `HyperlinkButton` | `Button`, `RepeatButton`, `HyperlinkButton` | `Button` accepts `ICommand` + `CommandParameter` and `IsAccent`. `HyperlinkButton` raises `OnNavigate`. |
| `CheckBox`, `ToggleButton`, `ToggleSwitch`, `RadioButton` | `CheckBox`, `ToggleButton`, `ToggleSwitch`, `RadioButton` | Use `IsChecked` / `IsCheckedChanged` or `DefaultIsChecked`. `CheckBox` supports `IsThreeState`. |
| `Slider`, `ProgressBar`, `ProgressRing`, `NumericUpDown` | `Slider`, `ProgressBar`, `ProgressRing`, `NumericUpDown` | Same core properties (`Minimum`, `Maximum`, `Value`). |
| `TextBox`, `MaskedTextBox`, `AutoCompleteBox`, `SelectableTextBlock` | `TextBox`, `MaskedTextBox`, `AutoCompleteBox`, `SelectableTextBlock` | `TextBox` supports `AcceptsReturn`, `Text`/`TextChanged`, `DefaultText`. |
| `ComboBox`, `ListBox`, `TreeView`, `TabControl`, `TabStrip` | `ComboBox`, `ListBox`, `TreeView`, `TabControl`, `TabStrip` | `TabStrip` exposes selection without owning panels. |
| `ItemsControl`, `ItemsRepeater` | `ItemsControl`, `ItemsRepeater` | `ItemsRepeater` virtualizes visible items of an `IList` (`ItemHeight`/`ItemWidth`, `Lanes`, `ItemKey`). |
| `DataGrid` | `DataGrid` (`AwAUI.Controls.DataGrid`) | Supports sorting, selection, inline editing, and column sizing (`DataGridLength`). |
| `TreeDataGrid` | `TreeDataGrid` (`AwAUI.Controls.DataGrid`) | Hierarchical/flat tabular data via `TreeDataGridSource` / `FlatTreeDataGridSource<T>`. |
| `ColorPicker`, `ColorView` | `ColorPicker`, `ColorView` (`AwAUI.Controls`) | HSV spectrum, hue/alpha sliders, hex input, and preset swatches. |
| `Calendar`, `CalendarDatePicker`, `DatePicker`, `TimePicker` | `Calendar`, `CalendarDatePicker`, `DatePicker`, `TimePicker` | Built-in date/time pickers. |
| `Menu`, `MenuFlyout`, `ContextMenu`, `DropDownButton`, `SplitButton` | `Menu`, `MenuFlyout`, `ContextMenu`, `DropDownButton`, `SplitButton` | Keyboard-navigable menus and flyouts. |
| `Popup`, `ToolTip`, `Flyout`, `Expander`, `SplitView`, `InfoBar` | `Popup`, `ToolTip`, `Flyout`, `Expander`, `SplitView`, `InfoBar` | `Popup` attaches to a `Ref<Element>`. |
| `ContentControl`, `HeaderedContentControl`, `Border`, `ScrollViewer`, `Viewbox`, `Decorator`, `TransitioningContentControl` | Same names in `AwAUI.Controls` | `TransitioningContentControl` animates swaps when `ContentKey` changes. |
| `StackPanel`, `WrapPanel`, `Grid`, `UniformGrid`, `DockPanel`, `Canvas`, `RelativePanel`, `GridSplitter` | Same names in `AwAUI.Controls` | Backed by CSS layout. `DockPanel` uses `data-dock`; `Canvas` uses `data-canvas-left`/`top`/`right`/`bottom`. |

*(If you prefer modern web-style components, `AwAUI.Shadcn` provides an alternative New York v4 set including `Dialog`, `Sheet`, `Drawer`, `Command`, `Combobox`, `DataTable`, `Sonner`/`Toaster`, and `Sidebar`.)*

---

## 4. Application Startup: `AppBuilder` → `AwAppBuilder` & `UIHost`

**Avalonia (`Program.cs`)**

```csharp
AppBuilder.Configure<App>()
    .UsePlatformDetect()
    .LogToTrace()
    .StartWithClassicDesktopLifetime(args);
```

**AwAUI (`Program.cs`)**

```csharp
using AwAUI.Desktop;
using AwAUI.Themes.Fluent;

return AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer()
    .UseDefaultTextEngine()
    .ConfigureHost(host => host.UseFluentTheme())
    .Run<MyApplication>(args);
```

And in `MyApplication : Application`:

```csharp
public override void OnFrameworkInitializationCompleted()
{
    switch (Lifetime)
    {
        case DesktopApplicationLifetime desktop:
            desktop.MainWindow = new Window(new WindowOptions
            {
                Title = "My App",
                Size = new Size(960, 640),
            })
            {
                Content = new MainView(),
            };
            break;

        case SingleViewApplicationLifetime singleView:
            singleView.MainView = new MainView();
            break;
    }
}
```

- `UIHost` is AwAUI's host abstraction for a window/view surface: it manages the `UIRoot`, stylesheets (`host.AddStyleSheet(...)`), platform preferences, and DevTools (`host.EnableDevTools()`).
- `IClassicDesktopStyleApplicationLifetime` maps to `DesktopApplicationLifetime`; `ISingleViewApplicationLifetime` maps to `SingleViewApplicationLifetime`.

---

## 5. MVVM Migration

If your Avalonia app uses `CommunityToolkit.Mvvm` or `ReactiveUI`:
- `ObservableObject`, `RelayCommand`, `RelayCommand<T>`, and `AsyncRelayCommand` in `AwAUI.Mvvm` provide drop-in equivalents for `INotifyPropertyChanged` and `ICommand`.
- Replace Avalonia `IDataTemplate` / `ViewLocator` with `AwAUI.Mvvm.ViewLocator` (`DataTemplateViewLocator`) and `<ViewHost>`.
- Use `ObservableStateAdapter<T>` when you want `INotifyPropertyChanged` properties to drive fine-grained `.awaui` updates.
