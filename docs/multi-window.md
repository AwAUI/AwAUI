# Multi-Window & Modal Dialogs

AwAUI implements its cross-platform desktop windowing layer directly in pure C# (`AwAUI.Platform` + native Win32, macOS, X11, and Wayland backends) with zero third-party native dependencies. By default, every window in a process shares the primary UI thread, event loop, `TextEngine`, and `RenderBackend`, while each window owns an isolated `UIHost`, `UIRoot`, and swapchain/render target. For specialized Windows scenarios (on-screen keyboards, BCI/accessibility tools, secure keypads, non-blocking splash screens), AwAUI also supports **non-activating windows** and **independent UI-thread windows**.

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

- **Runtime geometry & constraints**: `Resize(Size)`, `MinWidth` / `MinHeight` / `MaxWidth` / `MaxHeight`, `Resizable`, `BeginDragResize(WindowResizeEdge)`. On Linux X11, entering `WindowState.FullScreen` automatically relaxes `WM_NORMAL_HINTS` fixed-size locks (`Resizable = false`) before requesting `_NET_WM_STATE_FULLSCREEN` (ensuring compatibility with strict reparenting WMs such as Kylin UKUI / `ukwm`) and restores the pre-fullscreen fixed size on exit.
- **Multi-monitor helpers**: `CurrentScreen`, `CenterOnScreen(Screen?)`, `CenterOnOwner()`, `EnsureOnScreen(Screen?)`.
- **Restore placement**: `GetPlacement()` returns a `WindowPlacement` capturing normal-state bounds even while maximized/minimized; `ApplyPlacement(placement, ensureOnScreen: true)` restores and clamps it into a visible monitor working area.
- **User attention**: `RequestAttention(WindowAttentionKind.Informational | Critical | None)` (Win32 `FlashWindowEx`, macOS Dock bounce, X11 `_NET_WM_STATE_DEMANDS_ATTENTION`, Wayland `xdg_activation_v1`).
- **Non-activating windows (`WindowCapabilities.NoActivate`)**: Set `WindowOptions.ShowActivated = false` to show without stealing focus on open, or `WindowOptions.CanActivate = false` so pointer/touch clicks interact with the window without activating it:
  - **Win32**: `WS_EX_NOACTIVATE` + `WM_MOUSEACTIVATE` returning `MA_NOACTIVATE` + `SW_SHOWNOACTIVATE`.
  - **macOS**: `NSPanel` with `NSWindowStyleMaskNonactivatingPanel`, `canBecomeKeyWindow`/`canBecomeMainWindow = NO`, and `orderFrontRegardless`.
  - **Linux X11**: ICCCM `WM_HINTS` (`InputHint`, `input = 0`) + EWMH `_NET_WM_USER_TIME = 0` before mapping.
- **Native platform handle interop (`TryGetPlatformHandle()`)**: Call `window.TryGetPlatformHandle()` (or `WindowImpl.TryGetPlatformHandle()`) after the window is shown to retrieve a `PlatformHandle` (`Handle`, `HandleDescriptor`, and optional `DisplayHandle`) for OS interop (e.g., tablet/touch keyboard queries, COM/Win32 styling, or native hardware surfaces):
  - **Win32**: `HWND`
  - **X11**: `XID` + `Display*` (`DisplayHandle`)
  - **macOS**: `NSWindow`
  - **Wayland**: `wl_surface` + `wl_display` (`DisplayHandle`)
  - **GTK**: `GtkWindow`

```csharp
if (mainWindow.TryGetPlatformHandle() is { IsValid: true } platformHandle)
{
    Console.WriteLine($"{platformHandle.HandleDescriptor}: 0x{platformHandle.Handle:X}");
}
```

---

## 6. Independent UI-Thread Windows (Windows)

Most desktop apps should stay on the single primary UI thread. However, on Windows, windows on the same thread share a Win32 input queue (`THREADINFO`): if the main window enters a native modal loop (dragging borders, `OpenFileDialog`, system menus) or stalls during heavy layout, auxiliary windows such as an on-screen keyboard or secure keypad would freeze.

Check `WindowManager.SupportsIndependentWindowThreads` (or `PlatformBackend.SupportsMultipleUiThreads`) and open an isolated STA UI-thread window via `WindowManager.OpenOnNewThreadAsync`:

```csharp
var osk = await WindowManager!.OpenOnNewThreadAsync(
    () => new OnScreenKeyboardView(key => mainDispatcher.Post(() => HandleKey(key))),
    new IndependentWindowOptions
    {
        ThreadName = "AwAUI.OSK",
        Renderer = IndependentWindowRendererMode.Software, // Inherit | Software | Gpu (per-thread D3D11Device)
        FallbackToMainThreadIfUnsupported = true,          // Optional fallback on macOS / single-thread platforms
        Window = new WindowOptions
        {
            Title = "On-Screen Keyboard",
            Size = new Size(720, 260),
            Decorations = WindowDecorations.None,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            CanActivate = false,
        },
    });

// Marshal work to the independent window's UI thread safely:
osk.Post(host => host.Window.SetTitle("OSK (Active)"));
var backend = await osk.InvokeAsync(host => host.BackendName);

// Close gracefully (or automatically on application shutdown when CloseOnApplicationShutdown == true):
await osk.CloseAsync();
```

Key thread-affinity rules & guarantees:

- **Factory runs on the new UI thread**: `contentFactory` executes inside the newly spawned STA thread so `Component` instances and `State<T>` created inside it bind to that thread's `ReactiveRuntime` and `IDispatcher`.
- **Per-thread rendering, shared text/styles**: Each independent thread gets its own `Win32Platform` message loop and `RenderBackend` (`Software` or an isolated `D3D11RenderBackend` with zero VSync contention against the main window), while sharing the thread-safe `TextEngine`, `AppStyleSheets`, and synced `Application.AddStyleSheet` / `RemoveStyleSheet` updates.
- **No cross-thread `State<T>` observation**: Observing a `State<T>` belonging to another UI thread throws `InvalidOperationException` immediately. Marshal cross-window updates via `IndependentWindowHandle.Dispatcher.Post`, `Post`, `InvokeAsync`, or a thread-safe channel.
- **No cross-thread `Owner` or `IsModal`**: Win32 implicitly calls `AttachThreadInput` across owned cross-thread windows, which would re-couple input queues and risk deadlocks. Use `Topmost = true`, `ShowInTaskbar = false`, and `CanActivate = false` instead.
- **Platform boundaries**: Supported natively on Windows (`Win32Platform`) and `HeadlessPlatform` for deterministic testing. macOS (AppKit mandates the main thread), mobile, and WebAssembly report `SupportsIndependentWindowThreads == false` and either throw `PlatformNotSupportedException` or fall back to the main thread when `FallbackToMainThreadIfUnsupported = true`.

---

## 7. Cross-Window State & Styles

- **Shared `State<T>` / `QueryClient` (same UI thread)**: Regular multi-window screens share the primary UI thread; mutating a shared `State<T>` automatically schedules frames in every window on that thread that reads it.
- **Dynamic application stylesheets**: `Application.Current.AddStyleSheet(sheet)` and `RemoveStyleSheet(sheet)` immediately synchronize runtime stylesheets across all open main-thread and independent-thread windows.

---

## 8. Testing

All multi-window, modal stack, `ClosingRequested`, `WindowPlacement`, `RequestAttention`, `NoActivate`, independent UI-thread windows (`OpenOnNewThreadAsync` / `IndependentWindowHandle`), and `WindowManager` behaviors are deterministically testable on `HeadlessPlatform` (including `HeadlessWindow.SimulatedCapabilities` and `HeadlessPlatform.SimulateMultipleUiThreads`). See:

- `tests/AwAUI.UI.UnitTests/Hosting/MultiWindowAndModalTests.cs`
- `tests/AwAUI.UI.UnitTests/Hosting/WindowManagerTests.cs`
- `tests/AwAUI.UI.UnitTests/Hosting/IndependentWindowThreadTests.cs`
