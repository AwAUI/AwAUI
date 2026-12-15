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

---

## 6. High-Frequency Vector / P&ID / SCADA Canvas Rendering

Industrial desktop applications (P&ID process diagrams, SCADA mimics, CAD/floorplan editors) typically use Avalonia's `Canvas`, `StreamGeometry`, `DrawingContext`, and `InvalidateVisual()`. In AwAUI, the equivalent pattern uses **`DrawingSurface` / `PaintSurface`**, cached **`DisplayList`** layers, and zero-rebuild direct bindings (`Text.BindFormatted` / `BindVisual`).

### Concept Mapping

| Avalonia Pattern | AwAUI Equivalent | Why It Matters |
|---|---|---|
| `Control.Render(DrawingContext)` + `InvalidateVisual()` | `DrawingSurface` (`Draw` + `PaintVersion`, or `DrawingSurfaceElement.InvalidatePaint()`) | Separates static vs. animated layers so 30–60 fps overlays never re-record static geometry. |
| `StreamGeometry` / `PathGeometry` | `PathBuilder` → immutable `VectorPath` | Pre-build once and reuse across frames with zero per-frame allocations. |
| Cached static layer (`RenderTargetBitmap` / `VisualBrush`) | Pre-recorded `DisplayList` (via `DrawingContext`) replayed with `dc.DrawDisplayList(staticList)` | Vector-sharp at any zoom level without rasterizing huge offscreen bitmaps; GPU backends also cache retained layers automatically. |
| `Canvas` + `MatrixTransform` pan/zoom | `dc.Save(); dc.Transform(matrix); ... dc.Restore();` + inverse matrix for pointer hit-testing | Single transform stack for all vector layers; crisp strokes and hit-tests at arbitrary zoom. |
| Live readout `TextBlock` pills updating at 10–60 Hz | `Text.BindFormatted(() => sensor.Value, "F1")` + CSS `contain: layout size` | Updates `TextElement` in-place with zero string allocations, zero component rebuild, and zero ancestor re-layout. |
| `SkiaOptions.MaxGpuResourceSizeBytes` | `AwAppBuilder.UseRenderCacheOptions(...)` + `UIHost.TrimMemory(...)` | Caps GPU image/layer/glyph caches on low-spec industrial PCs and reclaims idle VRAM on demand. |

### 1. Split Static Background (`DisplayList`) from Dynamic 30–60 fps Overlays

Instead of redrawing hundreds of static pipes, tanks, and symbols every time a valve opens or a flow animation ticks, record the static schematic once into an immutable `DisplayList` and stack two `DrawingSurface` layers inside a `position: relative` container:

```csharp
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.UI;

public sealed class PidViewport : Component
{
    readonly DisplayList _staticSchematic; // Built once from P&ID topology
    readonly State<int> _overlayTick = new(0);
    readonly State<float> _zoom = new(1f);
    readonly State<Point> _pan = new(Point.Zero);
    readonly State<float> _pressureBar = new(4.2f);

    public PidViewport()
    {
        _staticSchematic = BuildStaticSchematic();
    }

    static DisplayList BuildStaticSchematic()
    {
        using var dc = new DrawingContext();
        var pipe = new PathBuilder()
            .MoveTo(40, 120).LineTo(260, 120).LineTo(260, 240).LineTo(520, 240)
            .ToPath();
        dc.StrokePath(pipe, Color.FromRgb(100, 116, 139), new Stroke(4f));
        // ... record hundreds of static vessels, manifolds, and symbols once
        return dc.Finish();
    }

    Matrix3x2 CurrentViewportMatrix() =>
        Matrix3x2.CreateScale(_zoom.Value) * Matrix3x2.CreateTranslation(_pan.Value.X, _pan.Value.Y);

    void PaintStaticLayer(DrawingSurfacePaintContext ctx)
    {
        var dc = ctx.DrawingContext;
        dc.Save();
        dc.Transform(CurrentViewportMatrix());
        dc.DrawDisplayList(_staticSchematic); // O(1) reference replay; zero path re-tessellation
        dc.Restore();
    }

    void PaintDynamicOverlay(DrawingSurfacePaintContext ctx)
    {
        var dc = ctx.DrawingContext;
        dc.Save();
        dc.Transform(CurrentViewportMatrix());
        // Only draw animated flow dashes, valve states, and hover/selection highlights
        float phase = (_overlayTick.Value % 32) * 0.5f;
        var activeFlow = new PathBuilder().MoveTo(40 + phase, 120).LineTo(240, 120).ToPath();
        dc.StrokePath(activeFlow, Color.FromRgb(14, 165, 233), new Stroke(3f));
        dc.Restore();
    }

    protected override Node Build()
    {
        // Zero-allocation live readout pill (does not rebuild PidViewport on updates)
        var pressureReadout = Text.BindFormatted(() => _pressureBar.Value, "F2");
        pressureReadout.Style = "position:absolute; left:220px; top:84px; width:72px; height:24px; contain:layout size;";

        return new Div
        {
            Style = "position:relative; width:100%; height:100%; overflow:hidden;",
            OnPointerDown = OnCanvasPointerDown,
            OnWheel = OnCanvasWheel,
            Children =
            [
                // Layer 1: Only re-records when pan/zoom changes (PaintVersion changes)
                new DrawingSurface
                {
                    Style = "position:absolute; inset:0; width:100%; height:100%;",
                    PaintVersion = HashCode.Combine(_zoom.Value, _pan.Value),
                    Draw = PaintStaticLayer,
                },
                // Layer 2: Re-records at 30-60 fps for animated valves/flow only
                // (For zero-rebuild ticks, hold Ref<Element> and call ((DrawingSurfaceElement)ref.Current!).InvalidatePaint())
                new DrawingSurface
                {
                    Style = "position:absolute; inset:0; width:100%; height:100%; pointer-events:none;",
                    PaintVersion = HashCode.Combine(_zoom.Value, _pan.Value, _overlayTick.Value),
                    Draw = PaintDynamicOverlay,
                },
                pressureReadout,
            ],
        };
    }

    // 2. Inverse-matrix hit-testing & cursor-anchored zoom
    void OnCanvasPointerDown(PointerEvent e)
    {
        if (!Matrix3x2.Invert(CurrentViewportMatrix(), out var inv)) return;
        var world = Vector2.Transform(new Vector2((float)e.Position.X, (float)e.Position.Y), inv);
        // Query spatial index (grid/R-tree/AABB list) in world coordinates
        _ = world;
    }

    void OnCanvasWheel(WheelEvent e)
    {
        float oldZoom = _zoom.Peek();
        float newZoom = Math.Clamp(oldZoom * (e.DeltaY < 0 ? 1.1f : 0.9f), 0.25f, 8f);
        var p = _pan.Peek();
        float sx = (float)e.Position.X, sy = (float)e.Position.Y;
        float ratio = newZoom / oldZoom;
        Reactive.Batch(() =>
        {
            _zoom.Value = newZoom;
            _pan.Value = new Point(sx - (sx - p.X) * ratio, sy - (sy - p.Y) * ratio);
        });
    }
}
```

### 2. Performance, Memory & GPU Cache Tips

- **Reuse immutable `VectorPath` & `DisplayList` instances**: Avoid rebuilding `PathBuilder` for unchanging pipes/symbols on every tick. For moving indicators (e.g., rotating pump impellers or sliding valve pointers), prefer `ElementNode.BindVisual` or a lightweight dynamic `DrawingSurface`.
- **Isolate live text readouts with `contain: layout size` + `Text.BindFormatted`**: Hundreds of live numeric pills updating per second will stay off the layout/reconcile hot path when given fixed dimensions and formatted direct bindings.
- **Cap GPU resource caches on low-VRAM industrial hardware**:
  ```csharp
  AwAppBuilder.Create()
      .UsePlatformDetect()
      .UseGpuRenderer()
      .UseRenderCacheOptions(cache =>
      {
          cache.MaxGpuResourceBytes = 32L << 20; // Cap total GPU image + retained layer caches (32 MiB)
          cache.MaxGlyphCacheBytes = 4L << 20;   // Cap glyph mask cache (4 MiB)
      })
      .Run<MyApp>(args);
  ```
- **Reclaim idle memory when switching schematics**: Call `host.TrimMemory(aggressive: true)` when unloading a large plant diagram or hiding a secondary screen, and inspect live GPU/glyph cache usage under DevTools (**F12 → Memory**, `Resources.getMemory`).
- **See also**: [WebView Interop & Custom Painted Controls](webview-and-custom-painting.md) for `AwAUI.Canvas2D` (HTML5 Canvas 2D API with `IsPointInPath`/`IsPointInStroke`) and `AwAUI.Charts` dual-layer telemetry patterns.
