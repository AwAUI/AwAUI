# AwAUI.Themes.Fluent

A CSS theme for `AwAUI.Controls`. The app builders (`AwAppBuilder` and the browser and mobile builders) apply it by default unless another theme claims the app through `AppTheme` (for example `UseShadcnTheme()`), so most apps only pick a variant:

```csharp
using AwAUI.Desktop;
using AwAUI.Themes.Fluent;

AwAppBuilder.Create()
    .ConfigureHost(host =>
    {
        FluentTheme.SetVariant(host.Root, FluentThemeVariant.Dark);
        FluentTheme.SetCompact(host.Root, compact: true);
    })
    .Run<MainPage>(args);
```

A `UIHost` you create yourself (without a builder) opts in with `host.UseFluentTheme()` before mounting. The call is idempotent.

The embedded stylesheet is parsed once per process. With `System`, CSS selects the palette using the host's media environment. The platform hosts do not currently feed native appearance changes into that environment. An explicit light, dark, or high contrast variant applies to regular content and portal overlays in that window.

Override `--aw-*` variables or add styles outside the theme's cascade layers to customize the appearance. See [ControlCatalog](../../samples/ControlCatalog) for an example.
