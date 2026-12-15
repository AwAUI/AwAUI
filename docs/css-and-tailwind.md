# CSS, Layout & Tailwind v4

AwAUI styles every element and control with a **pure C# CSS engine** (`AwAUI.Css`) and **layout engine** (`AwAUI.Layout`), eliminating XAML `Style` / `ControlTheme` / `Setter` boilerplate. On top of this foundation, AwAUI offers two independent UI stacks:

- **Stack A (`AwAUI.Controls` + `AwAUI.Themes.Fluent`)**: Classic desktop controls with Fluent design tokens.
- **Stack B (`AwAUI.Shadcn` + `AwAUI.Tailwind`)**: New York v4 Shadcn components with Tailwind v4 utility classes.

---

## CSS Engine (`AwAUI.Css`)

`AwAUI.Css` parses standard CSS stylesheets, evaluates selectors and specificity, resolves cascade layers (`@layer`), inherits `Font` / `Text` / `Interaction` properties, and computes `ComputedStyle` values for every node.

### Supported Property Groups

Defined in `src/AwAUI.Css/Properties.json`:

| Group | Inherited | Examples |
|---|---|---|
| **Box** | No | `display`, `box-sizing`, `width`, `height`, `min-width`, `max-width`, `margin-*`, `padding-*`, `overflow` |
| **Position** | No | `position` (`static`, `relative`, `absolute`, `fixed`, `sticky`), `top`, `right`, `bottom`, `left`, `z-index` |
| **Flex & Grid** | No | `flex-direction`, `flex-wrap`, `justify-content`, `align-items`, `align-content`, `align-self`, `gap`, `grid-template-columns`, `grid-template-rows`, `justify-items`, `justify-self` |
| **Border** | No | `border-width`, `border-style`, `border-color`, `border-radius` |
| **Background** | No | `background-color`, `background-image` (gradients), `background-clip`, `background-origin` |
| **Effects** | No | `opacity`, `box-shadow`, `mix-blend-mode`, `isolation`, `mask-*`, `filter`, `backdrop-filter` |
| **Transform** | No | `transform`, `transform-origin`, `transform-box`, `backface-visibility`, `transform-style` |
| **Animation** | No | `transition-*`, `animation-*` |
| **Behavior** | No | `pointer-events`, `scroll-behavior`, `overscroll-behavior`, `scroll-snap-*`, `scrollbar-width` |
| **Font** | Yes | `font-family`, `font-size`, `font-weight`, `font-style`, `font-kerning` |
| **Text** | Yes | `color`, `text-align`, `text-decoration-*`, `text-overflow`, `white-space`, `word-break`, `overflow-wrap`, `text-transform` |
| **Interaction** | Yes | `cursor`, `user-select` |

CSS custom properties (`--var-name` / `var(--var-name)`), `@media`, `@keyframes`, and `@layer` are supported.

### Filters & Liquid Glass

`filter` and `backdrop-filter` accept the standard functions `blur()`, `brightness()`, `contrast()`, `grayscale()`, `hue-rotate()`, `invert()`, `opacity()`, `saturate()`, `sepia()` and `drop-shadow()`, plus two AwAUI extensions for liquid glass:

| Function | Syntax | Defaults | Effect |
|---|---|---|---|
| `refract()` | `refract([<bezel> [<displacement>]]? <dispersion>?)` | `16px`, displacement = bezel, `0` | Bends the content along the element's rounded edge like a glass lens. `<bezel>` is the width of the curved rim; inside it, pixels are displaced by up to `<displacement>` (positive values sample outward; negative values sample inward). `<dispersion>` (0–1) splits R/G/B for a chromatic fringe. The flat centre is left untouched. |
| `specular()` | `specular(<intensity>? <angle>? <width>?)` in any order | `0.5`, `-45deg`, `3px` | Adds a rim highlight lit from `<angle>` (0deg = top, clockwise). The lit side is brighter than the opposite side. |

```css
.glass {
    border-radius: 24px;
    backdrop-filter: blur(3px) saturate(160%) refract(24px 18px 0.15) specular(0.6 -45deg 2px);
}
```

- The glass shape is the element's border box including `border-radius`. With 2D transforms (scale, rotation, skew), the lens is evaluated in the element's local coordinates. For `backdrop-filter` under a 3D perspective transform, the shape is approximated by its projected bounds.
- In `backdrop-filter` the glass refracts what is behind the element. In `filter` it refracts the element's own rendering.
- Both functions animate with `transition` / `@keyframes`. Interpolating from `none` starts at zero displacement and zero intensity.
- The glass pass does the lens calculation only in the curved rim and copies the flat centre unchanged. Refraction takes one bilinear sample per rim pixel (three with dispersion). Background capture and any blur still have a cost; start with a small blur.
- Try **Glass Effects → Liquid Refract** in ShadcnGallery, or use `FilterOperation.Refract(...)` and `FilterOperation.Specular(...)` with `DrawingContext.DrawBackdrop(...)` in C#.

---

## Layout Engine (`AwAUI.Layout`)

`AwAUI.Layout` implements dedicated layout passes driven by `display` and `position`:

- **Flexbox** (`display: flex` / `inline-flex`) — `LayoutEngine.Flex.cs`
- **CSS Grid** (`display: grid` / `inline-grid`) — `LayoutEngine.Grid.cs` (supports `fr`, `auto`, `minmax()`, fixed tracks, gaps, alignment)
- **Block & Inline** (`display: block`, `inline`, `inline-block`, `flow-root`) — `LayoutEngine.Block.cs` & `LayoutEngine.Inline.cs`
- **Table** (`display: table`, `table-row`, `table-cell`, etc.) — `LayoutEngine.Table.cs`
- **Absolute / Fixed / Sticky** (`position: absolute | fixed | sticky`) — `LayoutEngine.Absolute.cs`

### Layout Panels in `AwAUI.Controls`

If you prefer XAML-style panel names, `AwAUI.Controls` provides thin wrappers over CSS layout:
- `StackPanel`, `WrapPanel`, `Grid` (accepts CSS tracks such as `1fr 2fr`), `UniformGrid`, `RelativePanel`
- `DockPanel` (reads `data-dock` on children; fills remaining area with the last child by default)
- `Canvas` (places children with `data-canvas-left`, `data-canvas-top`, `data-canvas-right`, or `data-canvas-bottom`)

---

## Stack A: `AwAUI.Themes.Fluent` + `AwAUI.Controls`

`AwAUI.Controls` renders semantic `aw-*` classes and named `part` attributes. To apply the bundled Fluent appearance, call `host.UseFluentTheme()` before mounting your root:

```csharp
AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer()
    .UseDefaultTextEngine()
    .ConfigureHost(host => host.UseFluentTheme())
    .Run<MyApplication>(args);
```

Switch between Light and Dark variants at runtime:

```csharp
FluentTheme.SetVariant(root, FluentThemeVariant.Dark);
```

Fluent exposes CSS tokens such as `--aw-bg`, `--aw-surface`, `--aw-text`, `--aw-text-muted`, `--aw-border`, `--aw-accent`, `--aw-accent-text`, `--aw-font-family`, and `--aw-font-size`. You can override `aw-*` rules in your own `<style>` or external CSS file loaded via `.UseStyleSheetFile("Styles/app.css")`.

---

## Stack B: `AwAUI.Shadcn` + `AwAUI.Tailwind` (v4)

`AwAUI.Shadcn` provides New York v4 components (dialogs, sheets, drawers, forms, command palettes, comboboxes, calendars, date pickers, data tables, carousels, sidebars, toasts via `Sonner` / `Toaster`).

### Registering Shadcn & Tailwind

`AwAUI.Shadcn` registers its pre-generated component CSS when loaded. If your application declares custom CSS cascade layers, call `ShadcnTheme.Register()` before mounting the root so the package stylesheet is ordered ahead of component stylesheets:

```csharp
ShadcnTheme.Register();
```

Toggle window-wide dark mode (including portaled dialogs/popups):

```csharp
ShadcnTheme.SetDark(root, true);  // Dark mode
ShadcnTheme.SetDark(root, false); // Light mode
```

*(Using the `.dark` CSS class on a regular element also scopes the dark palette to that element's subtree, though it does not cross portal boundaries.)*

### Using Tailwind v4 Utility Classes

Pass utility classes directly via `class` (on intrinsic elements) or `Class` (on components):

```razor
@using AwAUI.Shadcn

<div class="flex flex-col gap-4 p-6 rounded-xl border bg-card text-card-foreground">
    <AwAUI.Shadcn.Label Id="workspace-label" For="workspace">Workspace name</AwAUI.Shadcn.Label>
    <AwAUI.Shadcn.Input Id="workspace" @bind-Value="workspaceName" aria-labelledby="workspace-label" />
    <AwAUI.Shadcn.Button Variant="ButtonVariant.Outline" Class="self-end">Save</AwAUI.Shadcn.Button>
</div>
```

`AwAUI.Tailwind` includes a pure C# Tailwind v4 compiler (`TailwindCompiler`) that scans `.awaui` / `.cs` sources or compiles utility classes at runtime (demonstrated in `samples/ShadcnGallery`).

---

## Build-Time CSS Minification

When `AwAUI.Markup` bundles and embeds CSS into generated C# code during build and publish, **minification is enabled by default** across all build-time CSS pipelines:

- Component styles (`<style>`, `<style global>`, `*.awaui.css`, `*.awaui.global.css`, and inline `<svg><style>`)
- Project-level shared stylesheets (`<AwAUIGlobalStylesheet>`)
- Tailwind build-time stylesheets (`<AwAUITailwindStylesheet>`)

Minification strips comments (preserving `/*! ... */` license comments), redundant whitespace/newlines, and trailing semicolons while keeping CSS-significant tokens intact (descendant selectors, `calc()` operator spacing, media/supports queries, strings, unquoted `url(...)`, hex escapes, and custom property whitespace values such as `--x: ;` and `var(--x, )`).

To disable minification (globally, for `Debug` builds only, or specifically for Tailwind), set MSBuild properties in your `.csproj`:

```xml
<PropertyGroup>
  <!-- Disable minification for all build-time emitted CSS (default: true) -->
  <AwAUICssMinify>false</AwAUICssMinify>

  <!-- Or disable only in Debug builds: -->
  <!-- <AwAUICssMinify Condition="'$(Configuration)' == 'Debug'">false</AwAUICssMinify> -->

  <!-- Optional Tailwind-only override (inherits AwAUICssMinify when omitted): -->
  <!-- <AwAUITailwindMinify>false</AwAUITailwindMinify> -->
</PropertyGroup>
```

> [!NOTE]
> `AwAUI.Themes.Fluent` and `AwAUI.Shadcn` are designed as two clean, independent stacks. Avoid mixing Fluent and Shadcn theme stylesheets in the same `UIHost` unless you intentionally isolate them.
