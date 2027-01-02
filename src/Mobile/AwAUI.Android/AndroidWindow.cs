using System;
using System.Runtime.InteropServices;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Views.Accessibility;
using Android.Views.InputMethods;
using Android.Widget;
using AwAUI.Graphics;
using AwAUI.Platform;
using Bitmap = AwAUI.Graphics.Bitmap;
using PixelFormat = AwAUI.Graphics.PixelFormat;
using Rect = AwAUI.Rect;

namespace AwAUI.Android;

/// <summary>
/// Android 平台窗口：包装 <see cref="SurfaceView"/>、原生 <c>ANativeWindow</c>、软键盘/IME、安全区边距与帧钟。
/// </summary>
public sealed class AndroidWindow : WindowImpl, IAppearancePreference, IReducedMotionPreference, IWindowPresentationGate
{
    readonly AndroidPlatform _platform;
    readonly Activity _activity;
    readonly FrameLayout _rootContainer;
    readonly FrameLayout _nativeOverlay;
    readonly AwAUISurfaceView _view;
    readonly AndroidNativeViewHostManager _nativeViewHost;
    readonly AndroidSurface _surface;
    readonly AndroidFrameClock _frameClock;
    readonly AndroidTextInput _textInput;
    readonly AndroidAccessibilityBridge _accessibility;
    readonly AndroidDragSource _dragSource;
    readonly AndroidDragDropListener _dragListener;
    readonly AndroidTextContextMenuController _textMenu;
    readonly InputMethodManager? _imm;
    readonly int[] _locationOnScreen = new int[2];
    readonly bool _transparentBackground;
    global::Android.Graphics.Matrix? _cursorMatrix;
    global::Android.Graphics.Drawables.Drawable? _originalWindowBackground;
    bool _savedOriginalWindowBackground;
    bool _appliedTranslucentWindow;
    Size _clientSize;
    PixelSize _pixelSize;
    double _renderScale;
    Thickness _safeAreaInsets;
    WindowState _windowState = WindowState.Normal;
    WindowTheme _theme = WindowTheme.System;
    WindowBackdrop _backdrop = WindowBackdrop.None;
    bool _isActive = true;
    bool _background;
    bool _isSoftKeyboardVisible;
    bool _consumedTvImeActivationDown;
    bool _reportFullyDrawnPending;
    bool _reportedFullyDrawn;
    bool _disposed;

    internal AndroidWindow(AndroidPlatform platform, Activity activity, WindowOptions options)
    {
        _platform = platform;
        _activity = activity;
        _imm = activity.GetSystemService(Context.InputMethodService) as InputMethodManager;
        _transparentBackground = options.TransparentBackground;
        var metrics = activity.Resources?.DisplayMetrics;
        _renderScale = AndroidInputMapping.NormalizeScale(metrics?.Density ?? 1.0);
        if (metrics is { WidthPixels: > 0, HeightPixels: > 0 })
        {
            _pixelSize = new PixelSize(metrics.WidthPixels, metrics.HeightPixels);
            _clientSize = new Size((float)(metrics.WidthPixels / _renderScale), (float)(metrics.HeightPixels / _renderScale));
        }
        else if (options.Size.Width > 0 && options.Size.Height > 0)
        {
            _clientSize = options.Size;
            _pixelSize = PixelSize.FromSize(options.Size, _renderScale);
        }
        else
        {
            _pixelSize = new PixelSize(1080, 1920);
            _clientSize = new Size((float)(1080 / _renderScale), (float)(1920 / _renderScale));
        }

        _surface = new AndroidSurface(this);
        _frameClock = new AndroidFrameClock(this);
        _textInput = new AndroidTextInput(this);
        _accessibility = new AndroidAccessibilityBridge();
        _view = new AwAUISurfaceView(activity, this);
        _rootContainer = new FrameLayout(activity);
        _nativeOverlay = new FrameLayout(activity);
        _nativeOverlay.SetClipChildren(true);
        _rootContainer.AddView(_view, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _rootContainer.AddView(_nativeOverlay, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _nativeViewHost = new AndroidNativeViewHostManager(activity, _nativeOverlay, _view);
        _accessibility.AttachHost(_view);
        _dragSource = new AndroidDragSource(this);
        _dragListener = new AndroidDragDropListener(this, activity, _dragSource);
        _view.SetOnDragListener(_dragListener);
        _textMenu = new AndroidTextContextMenuController(this, _view);

        _platform.Appearance.PrefersDarkChanged += OnPrefersDarkChanged;
        _platform.ReducedMotion.PrefersReducedMotionChanged += OnPrefersReducedMotionChanged;

        if (_transparentBackground && _activity.Window is { } initWin)
            SetWindowTranslucency(initWin, translucent: true);
        if (options.Theme != WindowTheme.System)
            _ = SetTheme(options.Theme);
        if (options.Backdrop != WindowBackdrop.None)
            _ = SetBackdrop(options.Backdrop);
        if (options.State == WindowState.FullScreen)
            SetWindowState(WindowState.FullScreen);
    }

    void OnPrefersDarkChanged(bool value) => PrefersDarkChanged?.Invoke(value);
    void OnPrefersReducedMotionChanged(bool value) => PrefersReducedMotionChanged?.Invoke(value);

    public Activity Activity => _activity;
    public SurfaceView View => _view;
    public FrameLayout RootContainer => _rootContainer;
    public override NativeSurface Surface => _surface;
    public override Size ClientSize => _clientSize;
    internal PixelSize PixelSize => _pixelSize;
    public override double RenderScale => _renderScale;
    public override TextInputMethod? TextInput => _textInput;
    public override Clipboard? Clipboard => _platform.Clipboard;
    public override Screens? Screens => _platform.Screens;
    public override StorageProvider? StorageProvider => _platform.StorageProvider;
    public override Launcher? Launcher => _platform.Launcher;
    public override AccessibilityBridge? Accessibility => _accessibility;
    public override Thickness SafeAreaInsets => _safeAreaInsets;
    public override WindowState WindowState => _windowState;
    public override bool IsActive => _isActive;
    public override ScrollbarStyle PreferredScrollbarStyle => ScrollbarStyle.Overlay;
    public override ScrollEdgeEffect PreferredScrollEdgeEffect => ScrollEdgeEffect.Stretch;

    public override WindowCapabilities Capabilities =>
        WindowCapabilities.WindowThemeOverride
        | (SupportsBackgroundBlur ? WindowCapabilities.SystemBackdrop : WindowCapabilities.None);

    bool SupportsBackgroundBlur =>
        OperatingSystem.IsAndroidVersionAtLeast(31)
        && _activity.WindowManager?.IsCrossWindowBlurEnabled == true;

    public override WindowTheme Theme => _theme;

    public override bool SetTheme(WindowTheme theme)
    {
        if (_disposed) return false;
        _theme = theme;
        if (OperatingSystem.IsAndroidVersionAtLeast(31)
            && _activity.GetSystemService(Context.UiModeService) is UiModeManager uiModeManager)
        {
            uiModeManager.SetApplicationNightMode(AndroidInputMapping.ResolveApplicationNightMode(theme));
        }
        var barStyle = theme switch
        {
            WindowTheme.Dark => SystemBarStyle.LightContent,
            WindowTheme.Light => SystemBarStyle.DarkContent,
            _ => SystemBarStyle.Default,
        };
        _platform.SystemBarsService.SetStatusBarStyle(barStyle);
        _platform.SystemBarsService.SetNavigationBarStyle(barStyle);
        return true;
    }

    public override WindowBackdrop Backdrop => _backdrop;

    public override bool SetBackdrop(WindowBackdrop backdrop)
    {
        if (_disposed) return false;
        var win = _activity.Window;
        if (win is null || !OperatingSystem.IsAndroidVersionAtLeast(31))
            return backdrop == WindowBackdrop.None;
        if (backdrop != WindowBackdrop.None && !SupportsBackgroundBlur)
            return false;

        int radiusPx = AndroidInputMapping.ResolveBackgroundBlurRadiusPx(backdrop, _renderScale);
        bool enableBlur = backdrop != WindowBackdrop.None && radiusPx > 0;
        SetWindowTranslucency(win, translucent: enableBlur || _transparentBackground);
        if (enableBlur)
        {
            win.AddFlags(WindowManagerFlags.BlurBehind);
            win.SetBackgroundBlurRadius(radiusPx);
        }
        else
        {
            win.SetBackgroundBlurRadius(0);
            win.ClearFlags(WindowManagerFlags.BlurBehind);
        }
        _backdrop = backdrop;
        return true;
    }

    void SetWindowTranslucency(global::Android.Views.Window win, bool translucent)
    {
        if (translucent)
        {
            if (!_savedOriginalWindowBackground)
            {
                _originalWindowBackground = win.DecorView?.Background;
                _savedOriginalWindowBackground = true;
            }
            if (!_appliedTranslucentWindow)
            {
                win.SetFormat(global::Android.Graphics.Format.Translucent);
                win.SetBackgroundDrawable(new global::Android.Graphics.Drawables.ColorDrawable(global::Android.Graphics.Color.Transparent));
                _view.Holder?.SetFormat(global::Android.Graphics.Format.Translucent);
                _appliedTranslucentWindow = true;
            }
        }
        else if (_appliedTranslucentWindow)
        {
            win.SetFormat(global::Android.Graphics.Format.Opaque);
            win.SetBackgroundDrawable(_originalWindowBackground);
            _view.Holder?.SetFormat(global::Android.Graphics.Format.Rgba8888);
            _appliedTranslucentWindow = false;
        }
    }

    void RefreshBackdropBlurRadius()
    {
        if (_disposed || _backdrop == WindowBackdrop.None) return;
        var win = _activity.Window;
        if (win is null || !OperatingSystem.IsAndroidVersionAtLeast(31) || !SupportsBackgroundBlur) return;
        win.SetBackgroundBlurRadius(AndroidInputMapping.ResolveBackgroundBlurRadiusPx(_backdrop, _renderScale));
    }

    public bool PrefersDark => _platform.Appearance.PrefersDark;
    public event Action<bool>? PrefersDarkChanged;

    public bool PrefersReducedMotion => _platform.ReducedMotion.PrefersReducedMotion;
    public event Action<bool>? PrefersReducedMotionChanged;

    public override T? GetFeature<T>() where T : class
    {
        if (typeof(T) == typeof(IAppearancePreference)) return this as T;
        if (typeof(T) == typeof(IReducedMotionPreference)) return this as T;
        if (typeof(T) == typeof(IBackButtonService)) return _platform.BackButtonService as T;
        if (typeof(T) == typeof(IHapticsService)) return _platform.HapticsService as T;
        if (typeof(T) == typeof(IShareService)) return _platform.ShareService as T;
        if (typeof(T) == typeof(IAppActivationService)) return _platform.ActivationService as T;
        if (typeof(T) == typeof(ISystemBarsService)) return _platform.SystemBarsService as T;
        if (typeof(T) == typeof(DragSource)) return _dragSource as T;
        if (typeof(T) == typeof(NativeViewHostManager)) return _disposed ? null : _nativeViewHost as T;
        return base.GetFeature<T>();
    }

    public override void Show()
    {
        _activity.SetContentView(_rootContainer);
        _view.RequestFocus();
        _platform.SystemBarsService.Apply();
        if (_windowState == WindowState.FullScreen)
            ApplyWindowState(_windowState);
    }

    public override void Close()
    {
        if (_disposed) return;
        _disposed = true;
        _platform.Appearance.PrefersDarkChanged -= OnPrefersDarkChanged;
        _platform.ReducedMotion.PrefersReducedMotionChanged -= OnPrefersReducedMotionChanged;
        _frameClock.Cancel();
        _accessibility.DetachHost();
        _nativeViewHost.DisposeAll();
        Events?.OnClosed();
        _textMenu.Dispose();
        _view.SetOnDragListener(null);
        _dragListener.Dispose();
        _surface.Dispose();
        _frameClock.Dispose();
        _cursorMatrix?.Dispose();
        _cursorMatrix = null;
        _rootContainer.RemoveAllViews();
        _nativeOverlay.Dispose();
        _rootContainer.Dispose();
        _view.Dispose();
    }

    public override void SetTitle(string title) => _activity.Title = title;

    public override void SetWindowState(WindowState state)
    {
        WindowState target = state == WindowState.FullScreen ? WindowState.FullScreen : WindowState.Normal;
        if (target == _windowState) return;
        _windowState = target;
        ApplyWindowState(target);
        (Events as IWindowStateEvents)?.OnWindowStateChanged(_windowState);
    }

    void ApplyWindowState(WindowState state)
    {
        var window = _activity.Window;
        var decor = window?.DecorView;
        if (window is null || decor is null) return;
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var controller = window.InsetsController;
            if (controller is null) return;
            if (state == WindowState.FullScreen)
            {
                controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
                controller.Hide(WindowInsets.Type.SystemBars());
            }
            else
            {
                controller.Show(WindowInsets.Type.SystemBars());
            }
        }
        else
        {
#pragma warning disable CA1422 // API < 30 沉浸式全屏回退
            if (state == WindowState.FullScreen)
            {
                decor.SystemUiFlags = SystemUiFlags.ImmersiveSticky
                    | SystemUiFlags.LayoutStable
                    | SystemUiFlags.LayoutHideNavigation
                    | SystemUiFlags.LayoutFullscreen
                    | SystemUiFlags.HideNavigation
                    | SystemUiFlags.Fullscreen;
            }
            else
            {
                decor.SystemUiFlags = SystemUiFlags.LayoutStable
                    | SystemUiFlags.LayoutHideNavigation
                    | SystemUiFlags.LayoutFullscreen;
            }
#pragma warning restore CA1422
        }
    }

    /// <summary>
    /// 设置 Android 10+（API 29+）系统边缘手势排除区域（逻辑像素），避免边缘拖动控件与系统返回手势冲突。
    /// </summary>
    public void SetSystemGestureExclusionRects(System.Collections.Generic.IReadOnlyList<Rect> rects)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29)) return;
        if (rects is null || rects.Count == 0)
        {
            _view.SystemGestureExclusionRects = new System.Collections.Generic.List<global::Android.Graphics.Rect>();
            return;
        }
        double scale = _renderScale;
        var native = new System.Collections.Generic.List<global::Android.Graphics.Rect>(rects.Count);
        for (int i = 0; i < rects.Count; i++)
        {
            var r = rects[i];
            native.Add(new global::Android.Graphics.Rect(
                (int)Math.Floor(r.X * scale),
                (int)Math.Floor(r.Y * scale),
                (int)Math.Ceiling(r.Right * scale),
                (int)Math.Ceiling(r.Bottom * scale)));
        }
        _view.SystemGestureExclusionRects = native;
    }

    public override void RequestFrame()
    {
        if (!_disposed) _frameClock.Request();
    }

    public override void Invalidate(in Rect rect) => RequestFrame();

    /// <summary>
    /// 应用的初始内容已就绪，在下一次成功提交后向 Android 报告完全绘制。请在 UI 线程调用，
    /// 不要在启动占位页调用。重复请求会合并；Activity 未就绪或表面重建时保留请求。
    /// </summary>
    public void ReportFullyDrawnOnNextPresent()
    {
        if (_disposed || _reportedFullyDrawn || _reportFullyDrawnPending) return;
        _reportFullyDrawnPending = true;
        RequestFrame();
    }

    bool IWindowPresentationGate.CanPresent => true;
    bool IWindowPresentationGate.NeedsInitialPresent => _reportFullyDrawnPending;

    void IWindowPresentationGate.OnInitialPresent()
    {
        if (!_reportFullyDrawnPending || _disposed || _background || _surface.ANativeWindow == IntPtr.Zero
            || _activity.IsFinishing || _activity.IsDestroyed) return;
        _reportFullyDrawnPending = false;
        _reportedFullyDrawn = true;
        // 只有宿主确认真实提交后才能报告。支持启动 NoGCRegion 的 .NET Android 运行时
        // 在此结束启动保护，而不是等到超时后在滚动中结束。不要自行结束应用的 GC 区域。
        _activity.ReportFullyDrawn();
    }

    /// <summary>通知窗口系统内存压力（由宿主 Activity 在 <c>OnTrimMemory</c> / <c>OnLowMemory</c> 调用）。</summary>
    public void NotifyMemoryPressure() => (Events as IWindowMemoryPressureEvents)?.OnMemoryPressure();

    /// <summary>通知生命周期状态变化。</summary>
    public void NotifyLifecycle(AppLifecycle state)
    {
        if (state == AppLifecycle.Background)
        {
            _background = true;
            _isSoftKeyboardVisible = false;
            _consumedTvImeActivationDown = false;
            _frameClock.Cancel();
        }
        else if (state == AppLifecycle.Inactive)
        {
            _consumedTvImeActivationDown = false;
        }
        else if (state == AppLifecycle.Foreground)
        {
            _background = false;
            if (_surface.ANativeWindow != IntPtr.Zero) _frameClock.Resume();
        }
        (Events as IWindowLifecycleEvents)?.OnLifecycle(state);
    }

    /// <summary>通知窗口激活与焦点变化。</summary>
    public void NotifyActivated(bool activated)
    {
        _isActive = activated;
        (Events as IWindowLifecycleEvents)?.OnActivated(activated);
        Events?.OnFocusChanged(activated);
    }

    /// <summary>
    /// 处理系统返回键：先交给 UI 层（关闭最上层 <c>DismissableLayer</c> 或组件自定义 Escape 处理）；
    /// 未消费时若已挂载 <see cref="IBackButtonService"/> 订阅者（例如 <c>NavigationHost</c>），交给导航层处理；
    /// 否则触发 <see cref="IWindowEvents.OnCloseRequested"/>，允许关闭时结束 Activity。
    /// </summary>
    public bool HandleBackPressed()
    {
        if ((Events as IWindowLifecycleEvents)?.OnBackPressed() == true)
            return true;
        if (_platform.BackButtonService.RaiseBackRequested())
            return true;
        if (Events is not null && !Events.OnCloseRequested())
            return true;
        _platform.Exit();
        return true;
    }

    internal bool IsTelevision => _platform.SettingsInternal.FormFactor == DeviceFormFactor.Tv;

    internal bool IsSoftKeyboardVisible => _isSoftKeyboardVisible;

    internal void SetSoftKeyboardVisible(bool visible) => _isSoftKeyboardVisible = visible;

    internal bool TryConsumeTvImeActivationKey(int keyCode, bool isDown)
    {
        if (!IsTelevision || !AndroidInputMapping.IsDpadActivateKeyCode(keyCode))
            return false;
        if (!isDown)
        {
            if (_consumedTvImeActivationDown)
            {
                _consumedTvImeActivationDown = false;
                return true;
            }
            return false;
        }
        var client = _textInput.Client;
        if (client is null || client.Options.IsReadOnly || client.Options.InputMode == TextInputMode.None || _isSoftKeyboardVisible)
            return false;
        _consumedTvImeActivationDown = true;
        ShowSoftKeyboard();
        return true;
    }

    internal void OnSurfaceCreated(ISurfaceHolder holder)
    {
        var surface = holder.Surface;
        if (surface is not null && surface.IsValid)
        {
            IntPtr nativeWin = ANativeWindowInterop.FromSurface(JNIEnv.Handle, surface.Handle);
            _surface.SetNativeWindow(nativeWin);
            if (!_background && nativeWin != IntPtr.Zero) _frameClock.Resume();
            var frame = holder.SurfaceFrame;
            if (frame is not null && frame.Width() > 0 && frame.Height() > 0)
            {
                double previousScale = _renderScale;
                double density = AndroidInputMapping.NormalizeScale(_activity.Resources?.DisplayMetrics?.Density ?? 1.0);
                _renderScale = density;
                _pixelSize = new PixelSize(frame.Width(), frame.Height());
                _clientSize = new Size((float)(frame.Width() / density), (float)(frame.Height() / density));
                if (_backdrop != WindowBackdrop.None && Math.Abs(_renderScale - previousScale) > 1e-6)
                    RefreshBackdropBlurRadius();
                Events?.OnResized(_clientSize, _renderScale);
            }
            RequestFrame();
        }
    }

    internal void OnSurfaceChanged(int widthPx, int heightPx)
    {
        int w = Math.Max(1, widthPx);
        int h = Math.Max(1, heightPx);
        double previousScale = _renderScale;
        double density = AndroidInputMapping.NormalizeScale(_activity.Resources?.DisplayMetrics?.Density ?? 1.0);
        _renderScale = density;
        _pixelSize = new PixelSize(w, h);
        _clientSize = new Size((float)(w / density), (float)(h / density));
        if (_backdrop != WindowBackdrop.None && Math.Abs(_renderScale - previousScale) > 1e-6)
            RefreshBackdropBlurRadius();
        // 不要在这里无条件调用 ANativeWindow_setBuffersGeometry：EGL/GLES 路径由 SurfaceView 与 EGL 共同协商
        // 缓冲尺寸，强行覆写会在冷启动过渡尺寸变化时把 Adreno 等驱动的 BufferQueue / EGLSurface 尺寸锁死或错位。
        // 软件路径（ANativeWindow_lock）在 AndroidSurface.PresentSoftwareBitmap 中按需设置。
        Events?.OnResized(_clientSize, _renderScale);
        RequestFrame();
    }

    internal void OnSurfaceDestroyed()
    {
        _frameClock.Cancel();
        _frameClock.ResetFrameRateVote();
        _surface.ReleaseNativeWindow();
    }

    internal void UpdateSafeAreaInsets(Thickness next, Thickness systemBarsOnly)
    {
        _platform.ScreensInternal.UpdateSystemBarInsets(systemBarsOnly);
        if (next == _safeAreaInsets) return;
        _safeAreaInsets = next;
        (Events as IWindowLifecycleEvents)?.OnSafeAreaChanged(next);
    }

    internal void DispatchFrame(long frameTimeNanos) =>
        Events?.OnFrame(TimeSpan.FromTicks(frameTimeNanos / 100));

    /// <summary>
    /// 请求（或撤销请求）当前分辨率下的最高刷新率。SurfaceView 没有投票时由系统猜测，部分机型会把应用停在 60 Hz。
    /// </summary>
    internal void VoteHighFrameRate(bool raise)
    {
        if (_disposed || !OperatingSystem.IsAndroidVersionAtLeast(30)) return;
        if (_view.Holder?.Surface is not { IsValid: true } surface) return;
        float rate = 0;
        if (raise)
        {
            var display = _view.Display;
            using var current = display?.GetMode();
            if (display?.GetSupportedModes() is not { } modes || current is null) return;
            int w = current.PhysicalWidth, h = current.PhysicalHeight;
            for (int i = 0; i < modes.Length; i++)
            {
                using var mode = modes[i];
                if (mode.PhysicalWidth == w && mode.PhysicalHeight == h)
                    rate = Math.Max(rate, mode.RefreshRate);
            }
        }
        try
        {
            surface.SetFrameRate(rate, (int)SurfaceFrameRateCompatibility.Default);
        }
        catch (Java.Lang.IllegalStateException)
        {
            // 表面刚好被系统释放：随下一个表面重新投票
        }
    }

    internal void ShowSoftKeyboard()
    {
        if (_imm is not null)
        {
            _view.RequestFocus();
            _isSoftKeyboardVisible = true;
            _imm.ShowSoftInput(_view, ShowFlags.Implicit);
        }
    }

    internal void HideSoftKeyboard()
    {
        _isSoftKeyboardVisible = false;
        _consumedTvImeActivationDown = false;
        _imm?.HideSoftInputFromWindow(_view.WindowToken, HideSoftInputFlags.None);
    }

    internal void RestartInput()
    {
        _imm?.RestartInput(_view);
    }

    internal void NotifyTextInputStateChanged(bool forceCursorAnchorInfo = false)
    {
        var client = _textInput.Client;
        if (client is null || _imm is null)
            return;

        int length = client.Length;
        var selection = client.Selection.Clamp(length);
        var composition = client.Composition?.Clamp(length);
        _imm.UpdateSelection(
            _view,
            selection.Start,
            selection.End,
            composition?.Start ?? -1,
            composition?.End ?? -1);

        if (forceCursorAnchorInfo || _textInput.CursorUpdatesRequested)
            UpdateCursorAnchorInfo(_imm, client, selection, composition);
    }

    void UpdateCursorAnchorInfo(InputMethodManager imm, ITextInputClient client, TextInputRange selection, TextInputRange? composition)
    {
        double scale = RenderScale;
        using var builder = new CursorAnchorInfo.Builder();
        builder.SetSelectionRange(selection.Start, selection.End);
        var matrix = _cursorMatrix ??= new global::Android.Graphics.Matrix();
        matrix.Reset();
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            _view.TransformMatrixToGlobal(matrix);
        }
        else
        {
            matrix.Set(_view.Matrix);
            _view.GetLocationOnScreen(_locationOnScreen);
            matrix.PostTranslate(_locationOnScreen[0], _locationOnScreen[1]);
        }
        builder.SetMatrix(matrix);

        Java.Lang.String? composingJavaText = null;
        try
        {
            if (composition is { } comp && comp.End > comp.Start)
            {
                string text = client.GetText(comp);
                composingJavaText = new Java.Lang.String(text);
                builder.SetComposingText(comp.Start, composingJavaText);
                int count = Math.Min(text.Length, 256);
                for (int i = 0; i < count; i++)
                {
                    var bounds = client.GetTextBounds(new TextInputRange(comp.Start + i, comp.Start + i + 1));
                    if (!bounds.IsFinite) continue;
                    builder.AddCharacterBounds(
                        comp.Start + i,
                        (float)(bounds.X * scale),
                        (float)(bounds.Y * scale),
                        (float)(bounds.Right * scale),
                        (float)(bounds.Bottom * scale),
                        GetCursorAnchorVisibilityFlags(bounds));
                }
            }

            var caret = client.GetCaretRect();
            if (caret.IsFinite)
            {
                float x = (float)(caret.X * scale);
                float top = (float)(caret.Y * scale);
                float bottom = (float)(caret.Bottom * scale);
                builder.SetInsertionMarkerLocation(x, top, bottom, bottom, GetCursorAnchorVisibilityFlags(caret));
            }

            using var info = builder.Build();
            if (info is not null)
                imm.UpdateCursorAnchorInfo(_view, info);
        }
        finally
        {
            composingJavaText?.Dispose();
        }
    }

    CursorAnchorFlags GetCursorAnchorVisibilityFlags(Rect rect)
    {
        bool horizontal = rect.X >= 0 && rect.X <= (float)ClientSize.Width;
        bool topVisible = horizontal && rect.Y >= 0 && rect.Y <= (float)ClientSize.Height;
        bool bottomVisible = horizontal && rect.Bottom >= 0 && rect.Bottom <= (float)ClientSize.Height;
        CursorAnchorFlags flags = 0;
        if (topVisible || bottomVisible) flags |= CursorAnchorFlags.HasVisibleRegion;
        if (!topVisible || !bottomVisible) flags |= CursorAnchorFlags.HasInvisibleRegion;
        return flags;
    }

    internal AndroidAccessibilityBridge AccessibilityBridge => _accessibility;
    internal AndroidTextInput TextInputMethod => _textInput;
    internal AndroidTextContextMenuController TextContextMenu => _textMenu;

    internal bool HasClipboardText() => _platform.ClipboardInternal.HasText();

    internal string? ReadClipboardTextSync()
    {
        var task = _platform.Clipboard?.GetTextAsync();
        return task is { IsCompletedSuccessfully: true } ? task.Result : null;
    }

    internal bool WriteClipboardTextSync(string text)
    {
        var task = _platform.Clipboard?.SetTextAsync(text);
        return task is { IsCompletedSuccessfully: true } && task.Result;
    }

    internal void DispatchSyntheticEnterKey()
    {
        var events = Events;
        if (events is null) return;
        var ts = TimeSpan.FromMilliseconds(SystemClock.UptimeMillis());
        events.OnKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, isRepeat: false, nativeCode: (int)Keycode.Enter, ts, "Enter"));
        events.OnKey(new RawKeyEvent(RawKeyEventType.Up, PhysicalKey.Enter, KeyModifiers.None, isRepeat: false, nativeCode: (int)Keycode.Enter, ts, "Enter"));
    }

    internal void DispatchSyntheticTabKey(bool shift)
    {
        var events = Events;
        if (events is null) return;
        var mods = shift ? KeyModifiers.Shift : KeyModifiers.None;
        var ts = TimeSpan.FromMilliseconds(SystemClock.UptimeMillis());
        events.OnKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Tab, mods, isRepeat: false, nativeCode: (int)Keycode.Tab, ts, "Tab"));
        events.OnKey(new RawKeyEvent(RawKeyEventType.Up, PhysicalKey.Tab, mods, isRepeat: false, nativeCode: (int)Keycode.Tab, ts, "Tab"));
    }
}

/// <summary>Android 原生表面：同时支持软件持久位图提交与 EGL <see cref="IAndroidWindowSurface"/>。</summary>
internal sealed class AndroidSurface : NativeSurface, IFramebufferSurface, IAndroidWindowSurface, IDisposable
{
    readonly AndroidWindow _owner;
    IntPtr _nativeWindow;
    PixelSize _softwareGeometrySize;
    Bitmap? _framebuffer;

    public AndroidSurface(AndroidWindow owner) => _owner = owner;

    public override PixelSize Size => !_owner.PixelSize.IsEmpty ? _owner.PixelSize : PixelSize.FromSize(_owner.ClientSize, _owner.RenderScale);
    public override double Scale => _owner.RenderScale;
    public IntPtr ANativeWindow => _nativeWindow;

    internal void SetNativeWindow(IntPtr handle)
    {
        ReleaseNativeWindow();
        _nativeWindow = handle;
        _softwareGeometrySize = default;
    }

    internal void ReleaseNativeWindow()
    {
        if (_nativeWindow != IntPtr.Zero)
        {
            OnReleasing();
            ANativeWindowInterop.Release(_nativeWindow);
            _nativeWindow = IntPtr.Zero;
        }
        _softwareGeometrySize = default;
    }

    public ILockedFramebuffer Lock() => LockForUpdate(null);

    public ILockedFramebuffer LockForUpdate(PixelRect? damage)
    {
        var size = Size;
        if (size.IsEmpty) size = new PixelSize(1, 1);
        if (_framebuffer is null || _framebuffer.Size != size)
        {
            _framebuffer?.Dispose();
            _framebuffer = new Bitmap(size, PixelFormat.Rgba8888);
        }
        return new LockedFramebuffer(_framebuffer, damage is { IsEmpty: true } ? null : this);
    }

    internal unsafe void PresentSoftwareBitmap(Bitmap bitmap)
    {
        if (_nativeWindow == IntPtr.Zero) return;
        if (_softwareGeometrySize != bitmap.Size && !bitmap.Size.IsEmpty)
        {
            ANativeWindowInterop.SetBuffersGeometry(_nativeWindow, bitmap.Width, bitmap.Height, ANativeWindowInterop.WindowFormatRgba8888);
            _softwareGeometrySize = bitmap.Size;
        }
        ANativeWindowInterop.ANativeWindowBuffer buffer = default;
        if (ANativeWindowInterop.Lock(_nativeWindow, &buffer, IntPtr.Zero) != 0) return;
        try
        {
            if (buffer.Bits == IntPtr.Zero || buffer.Format is not
                (ANativeWindowInterop.WindowFormatRgba8888 or ANativeWindowInterop.WindowFormatRgbx8888)) return;
            int rows = Math.Min(bitmap.Height, buffer.Height);
            int width = Math.Min(bitmap.Width, Math.Min(buffer.Width, buffer.Stride));
            if (rows <= 0 || width <= 0) return;
            int copyBytes = width * 4;
            long dstStride = (long)buffer.Stride * 4;
            byte* dst = (byte*)buffer.Bits;
            // 整帧连续写入，无需 ANativeWindow_lock 为部分更新回读旧缓冲。
            if (copyBytes == bitmap.RowBytes && copyBytes == dstStride)
            {
                int bytes = checked(rows * copyBytes);
                FramebufferMemory.Move(new ReadOnlySpan<byte>((void*)bitmap.Address, bytes), new Span<byte>(dst, bytes));
            }
            else
            {
                for (int y = 0; y < rows; y++)
                    FramebufferMemory.Move(bitmap.GetRow(y)[..copyBytes], new Span<byte>(dst + y * dstStride, copyBytes));
            }
        }
        finally
        {
            ANativeWindowInterop.UnlockAndPost(_nativeWindow);
        }
    }

    public void Dispose()
    {
        ReleaseNativeWindow();
        _framebuffer?.Dispose();
        _framebuffer = null;
    }

    sealed class LockedFramebuffer : ILockedFramebuffer
    {
        readonly Bitmap _bitmap;
        readonly AndroidSurface? _surface;

        public LockedFramebuffer(Bitmap bitmap, AndroidSurface? surface)
        {
            _bitmap = bitmap;
            _surface = surface;
        }

        public IntPtr Address => _bitmap.Address;
        public PixelSize Size => _bitmap.Size;
        public int RowBytes => _bitmap.RowBytes;
        public PixelFormat Format => _bitmap.Format;
        public void Dispose() => _surface?.PresentSoftwareBitmap(_bitmap);
    }
}

/// <summary>承载渲染表面的 <see cref="SurfaceView"/>。</summary>
internal sealed class AwAUISurfaceView : SurfaceView, ISurfaceHolderCallback, View.IOnApplyWindowInsetsListener
{
    readonly AndroidWindow _owner;
    readonly AwAUIAccessibilityNodeProvider _accessibilityProvider;

    public AwAUISurfaceView(Context context, AndroidWindow owner) : base(context)
    {
        _owner = owner;
        _accessibilityProvider = new AwAUIAccessibilityNodeProvider(this, owner.AccessibilityBridge, () => _owner.RenderScale);
        // 保持 SurfaceView 自身参与无障碍树以承载虚拟子节点，同时保留键盘/IME 所需的 Focusable；
        // 宿主节点本身的无障碍焦点与可读性由 AwAUIAccessibilityNodeProvider(HostViewId) 显式屏蔽（#293）。
        ImportantForAccessibility = ImportantForAccessibility.Yes;
        Focusable = true;
        FocusableInTouchMode = true;
        Holder?.SetFormat(global::Android.Graphics.Format.Rgba8888);
        Holder?.AddCallback(this);
        SetOnApplyWindowInsetsListener(this);
    }

    public void SurfaceCreated(ISurfaceHolder holder) => _owner.OnSurfaceCreated(holder);

    public void SurfaceChanged(ISurfaceHolder holder, global::Android.Graphics.Format format, int width, int height) =>
        _owner.OnSurfaceChanged(width, height);

    public void SurfaceDestroyed(ISurfaceHolder holder) => _owner.OnSurfaceDestroyed();

    public WindowInsets OnApplyWindowInsets(View? v, WindowInsets? insets)
    {
        if (insets is null) return new WindowInsets(null);
        double density = _owner.RenderScale;
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            _owner.SetSoftKeyboardVisible(insets.IsVisible(WindowInsets.Type.Ime()));
            var all = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
            var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
            if (all is not null)
            {
                var safe = AndroidInputMapping.InsetsFromPixels(all.Left, all.Top, all.Right, all.Bottom, density);
                var sys = bars is not null
                    ? AndroidInputMapping.InsetsFromPixels(bars.Left, bars.Top, bars.Right, bars.Bottom, density)
                    : safe;
                _owner.UpdateSafeAreaInsets(safe, sys);
            }
        }
        else
        {
#pragma warning disable CA1422 // API < 30 回退
            var safe = AndroidInputMapping.InsetsFromPixels(
                insets.SystemWindowInsetLeft,
                insets.SystemWindowInsetTop,
                insets.SystemWindowInsetRight,
                insets.SystemWindowInsetBottom,
                density);
#pragma warning restore CA1422
            _owner.UpdateSafeAreaInsets(safe, safe);
        }
        return insets;
    }

    protected override bool DispatchHoverEvent(MotionEvent? e)
    {
        if (e is not null && _owner.AccessibilityBridge.DispatchExploreByTouchHover(e, _owner.RenderScale))
            return true;
        return base.DispatchHoverEvent(e);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is not null)
        {
            if (_owner.TextInputMethod.Client is not null || _owner.TextContextMenu.IsActive)
                _owner.TextContextMenu.OnTouchEvent(e);
            if (AndroidInput.DispatchMotionEvent(_owner, e))
                return true;
        }
        return base.OnTouchEvent(e);
    }

    public override bool OnGenericMotionEvent(MotionEvent? e) =>
        e is not null && AndroidInput.DispatchMotionEvent(_owner, e) || base.OnGenericMotionEvent(e);

    public override bool OnKeyDown(Keycode keyCode, KeyEvent? e) =>
        e is not null && AndroidInput.DispatchKeyEvent(_owner, e, isDown: true) || base.OnKeyDown(keyCode, e);

    public override bool OnKeyUp(Keycode keyCode, KeyEvent? e) =>
        e is not null && AndroidInput.DispatchKeyEvent(_owner, e, isDown: false) || base.OnKeyUp(keyCode, e);

    public override bool OnCheckIsTextEditor() => _owner.TextInputMethod.Client is not null;

    public override IInputConnection? OnCreateInputConnection(EditorInfo? outAttrs)
    {
        var client = _owner.TextInputMethod.Client;
        if (client is null || outAttrs is null) return null;
        AndroidTextInput.ConfigureEditorInfo(client, outAttrs);
        return new AwAUIInputConnection(this, client, _owner.TextInputMethod);
    }

    public override AccessibilityNodeProvider? AccessibilityNodeProvider => _accessibilityProvider;
}

/// <summary>基于 <see cref="Choreographer"/> 的垂直同步帧钟。</summary>
internal sealed class AndroidFrameClock : Java.Lang.Object, Choreographer.IFrameCallback
{
    readonly AndroidWindow _owner;
    readonly int _mainThreadId;
    readonly AwAUI.Mobile.MobileFrameDemand _demand = new();
    readonly Handler? _mainHandler;
    readonly Java.Lang.Runnable _requestRunnable;
    readonly Java.Lang.Runnable _cancelRunnable;
    readonly Java.Lang.Runnable _idleCheckRunnable;
    readonly AwAUI.Mobile.FrameRateVote _frameRate = new();
    readonly AwAUI.Mobile.IdleCollection _idleCollection = new();
    Choreographer? _choreographer;
    long _lastFrameNanos;
    bool _hasFrameTime;
    bool _idleCheckPending;
    bool _pending;
    volatile bool _disposed;

    public AndroidFrameClock(AndroidWindow owner)
    {
        _owner = owner;
        var mainLooper = Looper.MainLooper;
        if (Looper.MyLooper() == mainLooper) _mainThreadId = System.Environment.CurrentManagedThreadId;
        _mainHandler = mainLooper is not null ? new Handler(mainLooper) : null;
        _demand.Pause(); // 在首次 SurfaceCreated 之前不能提交。
        // 复用持久化 Java.Lang.Runnable：Handler.Post(Action) 每次会新建短命 RunnableImplementor GREF，
        // 在消息队列等待期间若触发 .NET GC 会连带触发 ART Explicit concurrent copying GC（15-22ms 停顿）。
        _requestRunnable = new Java.Lang.Runnable(RequestOnMain);
        _cancelRunnable = new Java.Lang.Runnable(CancelOnMain);
        _idleCheckRunnable = new Java.Lang.Runnable(CheckIdle);
    }

    public void Request()
    {
        if (_disposed || !_demand.TryRequest()) return;
        if (System.Environment.CurrentManagedThreadId == _mainThreadId) RequestOnMain();
        else if (_mainHandler?.Post(_requestRunnable) != true) _demand.TryConsume();
    }

    void RequestOnMain()
    {
        if (_disposed || _pending || !_demand.Requested) return;
        var choreographer = _choreographer ??= Choreographer.Instance;
        if (choreographer is null)
        {
            _demand.TryConsume();
            return;
        }
        _pending = true;
        try
        {
            choreographer.PostFrameCallback(this);
        }
        catch
        {
            _pending = false;
            _demand.TryConsume();
            throw;
        }
    }

    public void Resume()
    {
        _demand.Resume();
        Request();
    }

    public void Cancel()
    {
        _demand.Pause();
        if (System.Environment.CurrentManagedThreadId == _mainThreadId) CancelOnMain();
        else _mainHandler?.Post(_cancelRunnable);
    }

    void CancelOnMain()
    {
        if (_disposed || _demand.Requested) return;
        if (_hasFrameTime) ScheduleIdleCheck();
        _hasFrameTime = false;
        if (!_pending) return;
        _pending = false;
        (_choreographer ??= Choreographer.Instance)?.RemoveFrameCallback(this);
    }

    public void DoFrame(long frameTimeNanos)
    {
        _pending = false;
        if (_disposed) return;
        if (!_demand.TryConsumeFrame(frameTimeNanos, _hasFrameTime ? _lastFrameNanos : null))
        {
            // 仅重排尚未消费的请求；不提前预订下一帧，避免加深 BufferQueue。
            RequestOnMain();
            return;
        }
        _hasFrameTime = true;
        _lastFrameNanos = frameTimeNanos;
        if (_frameRate.OnFrame(frameTimeNanos)) _owner.VoteHighFrameRate(raise: true);
        _owner.DispatchFrame(frameTimeNanos);
        if (!_pending && !_demand.Requested) ScheduleIdleCheck();
    }

    // 连续滚动时下一帧已经排队，不必每秒通过 Handler 唤醒主线程。只在断流或暂停后检查。
    void ScheduleIdleCheck()
    {
        if (_disposed || _idleCheckPending || _mainHandler is null) return;
        _idleCheckPending = _mainHandler.PostDelayed(_idleCheckRunnable, AwAUI.Mobile.FrameRateVote.IdleNanos / 1_000_000);
    }

    void CheckIdle()
    {
        _idleCheckPending = false;
        // 上一段静止时投递的回调不能在新一轮滚动中撤销投票或触发同步回收。
        if (_disposed || _pending || _demand.Requested) return;
        long now = Java.Lang.JavaSystem.NanoTime();
        if (_frameRate.OnIdleCheck(now)) _owner.VoteHighFrameRate(raise: false);
        if (now - _lastFrameNanos < AwAUI.Mobile.FrameRateVote.IdleNanos)
        {
            ScheduleIdleCheck();
            return;
        }
        for (int i = _idleCollection.OnIdle(GC.GetTotalAllocatedBytes(precise: false)); i > 0; i--)
            GC.Collect(1, GCCollectionMode.Forced, blocking: true);
    }

    public void ResetFrameRateVote() => _frameRate.Reset();

    protected override void Dispose(bool disposing)
    {
        _disposed = true;
        if (disposing)
        {
            _mainHandler?.RemoveCallbacks(_requestRunnable);
            _mainHandler?.RemoveCallbacks(_cancelRunnable);
            _mainHandler?.RemoveCallbacks(_idleCheckRunnable);
            _choreographer = null;
            _mainHandler?.Dispose();
            _requestRunnable.Dispose();
            _cancelRunnable.Dispose();
            _idleCheckRunnable.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Android 输入法桥。</summary>
internal sealed class AndroidTextInput : TextInputMethod
{
    readonly AndroidWindow _owner;
    int _cursorUpdateMode;

    public AndroidTextInput(AndroidWindow owner) => _owner = owner;

    protected override void OnClientChanged(ITextInputClient? oldClient, ITextInputClient? newClient)
    {
        _owner.TextContextMenu.Dismiss();
        _owner.RestartInput();
        if (newClient is not null && !newClient.Options.IsReadOnly && newClient.Options.InputMode != TextInputMode.None)
        {
            // Android TV 上焦点经过表单输入框时不自动弹出软键盘，由遥控器 OK（DPAD_CENTER）显式唤出。
            if (_owner.IsTelevision)
                _owner.HideSoftKeyboard();
            else
                _owner.ShowSoftKeyboard();
        }
        else
        {
            _owner.HideSoftKeyboard();
        }
    }

    public override void ResetComposition()
    {
        _owner.TextContextMenu.Dismiss();
        _owner.RestartInput();
    }

    public override void NotifyStateChanged()
    {
        _owner.NotifyTextInputStateChanged();
        _owner.TextContextMenu.InvalidateRect();
    }

    internal void NotifyEditorStateChanged(bool forceCursorAnchorInfo = false) => _owner.NotifyTextInputStateChanged(forceCursorAnchorInfo);

    internal void DismissEditMenu() => _owner.TextContextMenu.Dismiss();

    internal bool HasClipboardText() => _owner.HasClipboardText();

    internal bool SelectAll()
    {
        if (Client is not { } client || !AwAUI.Mobile.MobileTextInputEditing.SelectAll(client))
            return false;
        NotifyEditorStateChanged(forceCursorAnchorInfo: true);
        return true;
    }

    internal bool CopySelection()
    {
        if (Client is not { } client || !AwAUI.Mobile.MobileTextInputEditing.TryCopySelection(client, out string text))
            return false;
        return _owner.WriteClipboardTextSync(text);
    }

    internal bool CutSelection()
    {
        if (Client is not { } client || !AwAUI.Mobile.MobileTextInputEditing.TryCutSelection(client, out string text))
            return false;
        _owner.WriteClipboardTextSync(text);
        NotifyEditorStateChanged(forceCursorAnchorInfo: true);
        return true;
    }

    internal bool PasteFromClipboard()
    {
        if (Client is not { } client) return false;
        string? text = _owner.ReadClipboardTextSync();
        if (!AwAUI.Mobile.MobileTextInputEditing.PasteText(client, text))
            return false;
        NotifyEditorStateChanged(forceCursorAnchorInfo: true);
        return true;
    }

    internal bool PerformEditorAction(ImeAction actionCode)
    {
        if (Client is null) return false;
        switch (actionCode)
        {
            case ImeAction.Done:
                _owner.DispatchSyntheticEnterKey();
                if (!Client.Options.Multiline)
                    _owner.HideSoftKeyboard();
                return true;

            case ImeAction.Next:
                if (_owner.IsTelevision) _owner.HideSoftKeyboard();
                _owner.DispatchSyntheticTabKey(shift: false);
                return true;

            case ImeAction.Previous:
                if (_owner.IsTelevision) _owner.HideSoftKeyboard();
                _owner.DispatchSyntheticTabKey(shift: true);
                return true;

            case ImeAction.Go:
            case ImeAction.Search:
            case ImeAction.Send:
            case ImeAction.Unspecified:
                _owner.DispatchSyntheticEnterKey();
                if (_owner.IsTelevision && !Client.Options.Multiline)
                    _owner.HideSoftKeyboard();
                return true;

            default:
                return false;
        }
    }

    internal void DispatchEnterKey() => _owner.DispatchSyntheticEnterKey();

    internal bool DispatchNavigationKey(KeyEvent e, bool isDown) =>
        AndroidInput.DispatchKeyEvent(_owner, e, isDown);

    internal bool CursorUpdatesRequested => (_cursorUpdateMode & (int)CursorUpdate.Monitor) != 0;

    internal void SetCursorUpdateRequest(int cursorUpdateMode) => _cursorUpdateMode = cursorUpdateMode;

    public override void Show() => _owner.ShowSoftKeyboard();
    public override void Hide() => _owner.HideSoftKeyboard();

    internal static void ConfigureEditorInfo(ITextInputClient client, EditorInfo outAttrs)
    {
        TextInputOptions options = client.Options;
        int length = client.Length;
        TextInputRange selection = client.Selection.Clamp(length);
        InputTypes inputType = options.ContentType switch
        {
            TextInputContentType.Password or TextInputContentType.NewPassword => InputTypes.ClassText | InputTypes.TextVariationPassword,
            TextInputContentType.Number or TextInputContentType.OneTimeCode => InputTypes.ClassNumber,
            TextInputContentType.Email => InputTypes.ClassText | InputTypes.TextVariationEmailAddress,
            TextInputContentType.Url => InputTypes.ClassText | InputTypes.TextVariationUri,
            TextInputContentType.Phone => InputTypes.ClassPhone,
            TextInputContentType.Username => InputTypes.ClassText | InputTypes.TextVariationVisiblePassword,
            _ => InputTypes.ClassText,
        };
        if (options.InputMode != TextInputMode.Default)
        {
            inputType = options.InputMode switch
            {
                TextInputMode.None => (InputTypes)0,
                TextInputMode.Decimal => InputTypes.ClassNumber | InputTypes.NumberFlagDecimal,
                TextInputMode.Numeric => InputTypes.ClassNumber,
                TextInputMode.Tel => InputTypes.ClassPhone,
                TextInputMode.Email => InputTypes.ClassText | InputTypes.TextVariationEmailAddress,
                TextInputMode.Url => InputTypes.ClassText | InputTypes.TextVariationUri,
                _ => InputTypes.ClassText,
            };
        }

        if (options.Multiline) inputType |= InputTypes.TextFlagMultiLine;
        if (options.IsPassword || options.IsSensitive || !options.ShowSuggestions)
            inputType |= InputTypes.TextFlagNoSuggestions;
        else if (options.AutoCorrect)
            inputType |= InputTypes.TextFlagAutoCorrect;

        inputType |= options.AutoCapitalization switch
        {
            TextInputAutoCapitalization.Sentences => InputTypes.TextFlagCapSentences,
            TextInputAutoCapitalization.Words => InputTypes.TextFlagCapWords,
            TextInputAutoCapitalization.Characters => InputTypes.TextFlagCapCharacters,
            _ => 0,
        };

        int capsStart = Math.Max(0, selection.End - 64);
        string textBeforeCursor = client.GetText(new TextInputRange(capsStart, selection.End));
        var capsMode = TextUtils.GetCapsMode(textBeforeCursor, textBeforeCursor.Length, CapitalizationMode.Sentences);
        ImeFlags imeOptions = ImeFlags.NoExtractUi | (ImeFlags)(options.ReturnKeyType switch
        {
            TextInputReturnKeyType.Done => ImeAction.Done,
            TextInputReturnKeyType.Go => ImeAction.Go,
            TextInputReturnKeyType.Next => ImeAction.Next,
            TextInputReturnKeyType.Previous => ImeAction.Previous,
            TextInputReturnKeyType.Search => ImeAction.Search,
            TextInputReturnKeyType.Send => ImeAction.Send,
            _ => ImeAction.None,
        });
        if ((options.IsPassword || options.IsSensitive) && OperatingSystem.IsAndroidVersionAtLeast(26))
            imeOptions |= ImeFlags.NoPersonalizedLearning;

        outAttrs.InputType = inputType;
        outAttrs.ImeOptions = imeOptions;
        outAttrs.InitialSelStart = selection.Start;
        outAttrs.InitialSelEnd = selection.End;
        outAttrs.InitialCapsMode = capsMode;

        if (!OperatingSystem.IsAndroidVersionAtLeast(30)) return;

        const int inlineDocumentLimit = 4096;
        if (length <= inlineDocumentLimit)
        {
            outAttrs.SetInitialSurroundingText(client.GetText(new TextInputRange(0, length)));
        }
        else
        {
            var surrounding = AwAUI.Mobile.MobileTextInputEditing.GetSurroundingText(client, beforeLength: 128, afterLength: 128);
            outAttrs.SetInitialSurroundingSubText(surrounding.Text, surrounding.Offset);
        }
    }
}

/// <summary>NDK <c>libandroid.so</c> 的 <c>ANativeWindow</c> P/Invoke。</summary>
internal static unsafe class ANativeWindowInterop
{
    const string LibAndroid = "android";
    public const int WindowFormatRgba8888 = 1;
    public const int WindowFormatRgbx8888 = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct ANativeWindowBuffer
    {
        public int Width;
        public int Height;
        public int Stride;
        public int Format;
        public IntPtr Bits;
        public fixed uint Reserved[6];
    }

    [DllImport(LibAndroid, EntryPoint = "ANativeWindow_fromSurface")]
    public static extern IntPtr FromSurface(IntPtr env, IntPtr surface);

    [DllImport(LibAndroid, EntryPoint = "ANativeWindow_release")]
    public static extern void Release(IntPtr window);

    [DllImport(LibAndroid, EntryPoint = "ANativeWindow_setBuffersGeometry")]
    public static extern int SetBuffersGeometry(IntPtr window, int width, int height, int format);

    [DllImport(LibAndroid, EntryPoint = "ANativeWindow_lock")]
    public static extern int Lock(IntPtr window, ANativeWindowBuffer* outBuffer, IntPtr inOutDirtyBounds);

    [DllImport(LibAndroid, EntryPoint = "ANativeWindow_unlockAndPost")]
    public static extern int UnlockAndPost(IntPtr window);
}
