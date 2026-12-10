# Multi-Window & Modal Dialogs

AwAUI implements its cross-platform desktop windowing layer directly in pure C# (`AwAUI.Platform` + native Win32, macOS, X11, and Wayland backends) with zero third-party native dependencies. Every window in a process shares the UI thread, event loop, `TextEngine`, and `RenderBackend`, while each window owns an isolated `UIHost`, `UIRoot`, and swapchain/render target.

---

## 1. Secondary & Owned Windows

Create additional top-level windows via `Window` and `WindowOptions`. Pass an owner window to `Show(owner)` (or assign `Window.Owner` before showing) to establish type-safe parent-child ownership without touching platform `WindowImpl` handles:

```csharp
var inspector = new Window(new WindowOptions
{
    Title = "Inspector",
    Size = new Size(420, 560),
    StartupLocation = WindowStartupLocation.CenterOwner,
})
{
    Content = new InspectorView(),
};

inspector.Show(HostWindow!);
```

- `Window.Owner` and `Window.OwnedWindows` track the live ownership tree and guard against self-ownership, unshown/closed owners, and cycles.
- Closing an owner window cascades to `OwnedWindows` in reverse order (`WindowCloseReason.OwnerWindowClosing`) before closing the owner itself.

---

## 2. Async Modal Dialogs (`ShowDialogAsync`)

Present a modal dialog over an owner window and await a typed result:

```csharp
var dialog = new Window(new WindowOptions
{
    Title = "Unsaved Changes",
    Size = new Size(400, 200),
    Resizable = false,
    StartupLocation = WindowStartupLocation.CenterOwner,
})
{
    Content = new ConfirmSaveView(),
};

bool confirmed = await dialog.ShowDialogAsync<bool>(HostWindow!);
if (confirmed)
{
    await SaveDocumentAsync();
}
```

Inside the dialog component, return a result via `HostWindow`:

```csharp
void OnSaveClick() => HostWindow?.Close(true);
void OnDiscardClick() => HostWindow?.Close(false);
```

- **Nested & sibling modal stacks**: Per-owner reference counting keeps an owner blocked until all of its active modal children close, restoring input and focus to the next active modal or owner.
- **Managed input barrier**: `UIHost` blocks pointer, keyboard, and text input on modal-blocked owners and redirects clicks or accidental activation back to the topmost active modal window across all desktop platforms.
- **Cancellation & close guards**: `CancellationToken` triggers a cooperative `Close()`. If `ClosingRequested` or `Closing` cancels closing, the pending result is discarded and the `Task` remains pending.

---

## 3. Orchestration with `WindowManager`

`Application.WindowManager` (also exposed in components as `Component.WindowManager`) is an abstract base class with two built-in implementations:

- **`DesktopWindowManager`** (default on `DesktopApplicationLifetime`):
  - `OpenOrActivate(key, factory, owner?)` — named singleton window pattern (reuses & brings existing `Window.Key` to front, or creates a new one).
  - `Find(key)` / `FindAll(predicate)` / `TryActivate(key)` / `CloseByKey(key)` / `CloseSecondaryWindows()`.
  - `Show(window, owner?)` and `ShowDialogAsync<TResult>(window, owner?, ct)` (defaults `owner` to `ActiveWindow ?? MainWindow`).
  - `WindowOpened`, `WindowClosed`, and `ActiveWindowChanged` events.
- **`SingleViewWindowManager`** (default on `SingleViewApplicationLifetime` for Browser & Mobile):
  - Reports `SupportsMultipleWindows == false`.
  - Throws `PlatformNotSupportedException` by default, or delegates `ShowDialogAsync` to an optional `ModalFallbackHandler` for in-app overlay rendering.

Example (see `samples/WorkspaceApp/WorkspaceApp/Components/TitleBar.awaui`):

```csharp
WindowManager?.OpenOrActivate("workspace-about", () => new Window(new WindowOptions
{
    Title = "About Northwind Workspace",
    Size = new Size(420, 260),
    StartupLocation = WindowStartupLocation.CenterOwner,
})
{
    Content = new AboutDialogView(),
}, owner: HostWindow);
```

Override `WindowManager` for tests or subtrees with `Context.Provide<WindowManager>(customManager, child)`.

---

## 4. Close Reasons & Minimize-to-Tray (`ClosingRequested`)

Use `Window.ClosingRequested` when you need to distinguish **why** a window is closing (`WindowCloseReason.UserClosing`, `Programmatic`, `OwnerWindowClosing`, `ApplicationShutdown`):

```csharp
mainWindow.ClosingRequested += e =>
{
    if (e.Reason == WindowCloseReason.UserClosing)
    {
        e.Cancel = true;
        mainWindow.Hide(); // Hide to tray on X, but still allow ApplicationShutdown.
    }
};
```

Call `mainWindow.BringToFront()` to unhide, restore from minimized state, and activate the window.

---

## 5. Capabilities, Multi-Monitor Placement & User Attention

Check `Window.Capabilities` (`WindowCapabilities` flags) for platform-specific behavior (e.g., Wayland prohibits client-specified coordinates and `Topmost`):

- **Runtime geometry & constraints**: `Resize(Size)`, `MinWidth` / `MinHeight` / `MaxWidth` / `MaxHeight`, `Resizable`, `BeginDragResize(WindowResizeEdge)`.
- **Multi-monitor helpers**: `CurrentScreen`, `CenterOnScreen(Screen?)`, `CenterOnOwner()`, `EnsureOnScreen(Screen?)`.
- **Restore placement**: `GetPlacement()` returns a `WindowPlacement` capturing normal-state bounds even while maximized/minimized; `ApplyPlacement(placement, ensureOnScreen: true)` restores and clamps it into a visible monitor working area.
- **User attention**: `RequestAttention(WindowAttentionKind.Informational | Critical | None)` (Win32 `FlashWindowEx`, macOS Dock bounce, X11 `_NET_WM_STATE_DEMANDS_ATTENTION`, Wayland `xdg_activation_v1`).

---

## 6. Cross-Window State & Styles

- **Shared `State<T>` / `QueryClient`**: All windows share the UI thread; mutating a shared `State<T>` automatically schedules frames in every window that reads it.
- **Dynamic application stylesheets**: `Application.Current.AddStyleSheet(sheet)` and `RemoveStyleSheet(sheet)` immediately synchronize runtime stylesheets across all open windows.

---

## 7. Testing

All multi-window, modal stack, `ClosingRequested`, `WindowPlacement`, `RequestAttention`, and `WindowManager` behaviors are deterministically testable on `HeadlessPlatform` (including `HeadlessWindow.SimulatedCapabilities` to simulate restricted platforms like Wayland). See:

- `tests/AwAUI.UI.UnitTests/Hosting/MultiWindowAndModalTests.cs`
- `tests/AwAUI.UI.UnitTests/Hosting/WindowManagerTests.cs`
