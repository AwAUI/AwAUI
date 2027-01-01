# Android TV Guide

AwAUI supports Android TV (Leanback launcher, TV form-factor detection, D-pad 2D spatial focus navigation, TV IME entry, Back-button layer dismissal, and 10-foot focus styles).

## 1. Scaffolding an Android TV Project

Pass `--android-tv` with `awaui new` (or `--AndroidTv` with `dotnet new`) on either `awaui-android-app` or `awaui-cross`:

```bash
awaui new MyTvApp -t awaui-android-app --android-tv
# or cross-platform solution with Android TV enabled
awaui new MyCrossTv -t awaui-cross --platforms desktop,android --android-tv
# or dotnet new
dotnet new awaui-android-app -n MyTvApp --AndroidTv
```

This configures:

- `AndroidManifest.xml`:
  - `<uses-feature android:name="android.software.leanback" android:required="false" />`
  - `<uses-feature android:name="android.hardware.touchscreen" android:required="false" />`
  - `android:banner="@drawable/tv_banner"` (320×180dp vector drawable in `Resources/drawable/tv_banner.xml`)
- `MainActivity.cs`:
  - `[IntentFilter(new[] { Intent.ActionMain }, Categories = new[] { Intent.CategoryLeanbackLauncher })]`
  - `ConfigChanges.Navigation` alongside existing `ConfigChanges`.

> Use `android:required="false"` on `android.software.leanback` when shipping a single APK/AAB for phones, tablets, and TVs; change it to `android:required="true"` for TV-only distribution.

## 2. Detecting TV Form Factor & Pointer Capability

`PlatformSettings.FormFactor` exposes `DeviceFormFactor` (`Unknown`, `Desktop`, `Phone`, `Tablet`, `Tv`, `Watch`, `Automotive`).

On Android, `AndroidPlatformSettings` reads `UiModeManager.CurrentModeType` (falling back to `Configuration.UiMode` and `PackageManager.FeatureLeanback`) and updates on configuration changes. On touchless TVs without a mouse, `PrimaryPointerCapability` and `AnyPointerCapability` report `PointerCapability.None`, matching standard CSS `@media (pointer: none)`.

In C#:

```csharp
bool isTv = Platform.Settings?.FormFactor == DeviceFormFactor.Tv;
// or from UIRoot:
bool isTvRoot = Root.FormFactor == DeviceFormFactor.Tv;
```

In CSS:

```css
:root[data-aw-form-factor="tv"] {
  font-size: 1.25rem; /* 20px base at 10-foot viewing distance */
}

@media (pointer: none) {
  .card:focus-visible {
    outline: 3px solid var(--aw-focus);
    outline-offset: 4px;
    transform: scale(1.03);
  }
}
```

## 3. D-pad Input & Directional Focus Navigation

### Activation & Back Semantics

- `KEYCODE_DPAD_CENTER` (OK) and `KEYCODE_BUTTON_A` map to `PhysicalKey.Enter`.
- `KEYCODE_BUTTON_B` maps to `PhysicalKey.Escape`.
- System `Back` (`OnBackPressed` / predictive `OnBackInvokedCallback`) routes in priority order:
  1. Active UI overlays (`DismissableLayer` dialogs, popovers, dropdowns) or focused element `OnKeyDown` handling `Escape` with `PreventDefault()`.
  2. `IBackButtonService` subscribers (`NavigationHost` / `RouterView`).
  3. Window `OnCloseRequested()` → `Activity.Finish()`.

### Directional Navigation Mode

Directional 2D spatial focus navigation is cross-platform in `FocusManager` and controlled by `DirectionalFocusNavigationMode`:

- `Auto` (default): automatically enabled when `FormFactor == DeviceFormFactor.Tv` or `PrimaryPointerCapability == PointerCapability.None`; desktop and touch phones keep standard arrow-key scrolling.
- `Enabled`: opt in on desktop, kiosk, or headless tests (`builder.UseDirectionalFocusNavigation()` or `root.FocusManager.DirectionalNavigationMode = DirectionalFocusNavigationMode.Enabled`).
- `Disabled`: opt out even on TV (e.g., full-screen canvas/game).

### Arrow-Key Precedence

1. **Widget `OnKeyDown` (`PreventDefault`)**: controls like `Slider`, `ListBox`, `Tabs`, `Menu`, and `RovingFocusGroup` consume their own axis first.
2. **Text inputs (`InputElement`)**:
   - While IME composition is active, arrows stay inside the editor.
   - Single-line inputs release `ArrowUp` / `ArrowDown` to spatial navigation so D-pad can step across form fields.
   - `ArrowLeft` / `ArrowRight` move the caret inside text and release focus to adjacent controls once the caret hits the start/end boundary with no selection.
   - On Android TV, focusing an `InputElement` with D-pad does **not** automatically pop up the on-screen keyboard; pressing OK (`DPAD_CENTER` / `BUTTON_A`) opens the TV IME, and IME `Next`/`Previous` actions advance focus across form fields.
3. **Spatial focus (`FocusManager.MoveFocus`)**: selects the best visible candidate in the pressed direction (preferring remaining items inside the current scrollable container so lists scroll naturally via `RevealFocused`), respecting trapped `FocusScope` and modal `DismissableLayer` boundaries.
4. **Scroll fallback (`ScrollManager.OnKey`)**: when no focusable target exists in the pressed direction, falls back to scrolling the container.

### Initial Focus & Per-Container Focus Memory

- Pressing any D-pad arrow when nothing is focused establishes initial focus (`autofocus` attribute first, then top-left-most visible focusable element). You can also call `root.FocusManager.FocusInitial()` explicitly on page mount.
- Add `data-aw-focus-group` to a container (e.g., a left navigation rail or a horizontal media shelf) to enable per-container focus memory: when focus leaves the group and later re-enters from outside, AwAUI restores focus to the last focused descendant in that group.

```html
<div class="sidebar" data-aw-focus-group="nav">
  <button>Home</button>
  <button>Library</button>
  <button>Settings</button>
</div>
```

## 4. Overscan Safe Area & 10-Foot Typography Guidance

- **Overscan (5% safe margin)**: older TVs crop up to 5% along screen edges (48dp horizontal, 27dp vertical on 1080p/960×540dp). When `data-aw-form-factor="tv"` is active, `DefaultStyleSheet` and `AwAUI.Themes.Fluent` define `--aw-tv-overscan-x: 48px` and `--aw-tv-overscan-y: 27px`:
  ```css
  .tv-shell {
    padding: var(--aw-tv-overscan-y, 16px) var(--aw-tv-overscan-x, 16px);
  }
  ```
- **Typography**: aim for at least `18px–20px` body text, `24px–32px` section headings, and high-contrast foreground/background pairs suitable for 3 m (10 ft) viewing distance.
- **Focus rings**: `DefaultStyleSheet` and Fluent automatically widen `:focus-visible` outlines to `3px` (`outline-offset: 3px`) on TV / `pointer: none` devices, and provide a default focus ring on generic `[tabindex]` elements.

## 5. Android TV Emulator Smoke Test

Create an Android TV AVD (e.g., `Television (1080p)` API 30+), build and install:

```bash
dotnet build -f net10.0-android -c Debug -r android-x64 # or android-arm64 / android-arm
adb install -r bin/Debug/net10.0-android/android-x64/com.example.mytvapp-Signed.apk

# Launch via Leanback launcher category
adb shell monkey -p com.example.mytvapp -c android.intent.category.LEANBACK_LAUNCHER 1

# Drive D-pad navigation, OK activation, and Back
adb shell input keyevent KEYCODE_DPAD_DOWN
adb shell input keyevent KEYCODE_DPAD_RIGHT
adb shell input keyevent KEYCODE_DPAD_CENTER
adb shell input keyevent KEYCODE_BACK
```
