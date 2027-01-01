using System;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Mobile;
using AwAUI.Platform;
using CoreAnimation;
using CoreFoundation;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace AwAUI.iOS;

/// <summary>
/// iOS 平台窗口：管理 <see cref="UIWindow"/>、<see cref="UIView"/>、<see cref="CAMetalLayer"/>、
/// <see cref="CADisplayLink"/>、安全区与软键盘边距以及内存压力回调。
/// </summary>
public sealed class IosWindow : WindowImpl, IAppearancePreference, IReducedMotionPreference
{
    readonly IosPlatform _platform;
    readonly UIWindow _uiWindow;
    readonly AwAUIViewController _viewController;
    readonly AwAUIView _view;
    readonly IosSurface _surface;
    readonly IosFrameClock _frameClock;
    readonly IosTextInput _textInput;
    readonly IosAccessibilityBridge _accessibility;
    readonly IosDragSource _dragSource;
    readonly IosNativeViewHostManager _nativeViewHost;
    readonly NSObject _keyboardObserver;
    readonly bool _transparentBackground;
    double _keyboardOverlapHeight;
    Thickness _safeAreaInsets;
    Size _clientSize;
    PixelSize _pixelSize;
    double _renderScale = 1.0;
    WindowTheme _theme = WindowTheme.System;
    WindowBackdrop _backdrop = WindowBackdrop.None;
    UIVisualEffectView? _backdropView;
    bool _isActive = true;
    bool _disposed;

    internal IosWindow(IosPlatform platform, WindowOptions options, UIWindowScene? windowScene = null)
    {
        _platform = platform;
        _transparentBackground = options.TransparentBackground;
        CGRect bounds;
        if (windowScene is not null)
        {
            _uiWindow = new UIWindow(windowScene);
#pragma warning disable CA1422 // iOS 15-25 兼容读取 CoordinateSpace.Bounds
            bounds = windowScene.CoordinateSpace.Bounds;
#pragma warning restore CA1422
        }
        else
        {
#pragma warning disable CA1422 // 单场景初始化回退
            bounds = UIScreen.MainScreen.Bounds;
            _uiWindow = new UIWindow(bounds);
#pragma warning restore CA1422
        }
        _dragSource = new IosDragSource();
        _view = new AwAUIView(bounds, this, _dragSource);
        _viewController = new AwAUIViewController(this, _view);
        _uiWindow.RootViewController = _viewController;
        RefreshCachedMetrics();

        _surface = new IosSurface(this, _view);
        _frameClock = new IosFrameClock(this);
        _textInput = new IosTextInput(_view);
        _accessibility = new IosAccessibilityBridge(_view);
        _nativeViewHost = new IosNativeViewHostManager(_view);

        _keyboardObserver = NSNotificationCenter.DefaultCenter.AddObserver(
            UIKeyboard.WillChangeFrameNotification,
            OnKeyboardFrameChanged);

        _platform.Appearance.PrefersDarkChanged += OnPrefersDarkChanged;
        _platform.ReducedMotion.PrefersReducedMotionChanged += OnPrefersReducedMotionChanged;

        if (_transparentBackground)
        {
            _view.Opaque = false;
            _view.BackgroundColor = UIColor.Clear;
            _surface.SetOpaque(false);
        }
        if (options.Theme != WindowTheme.System)
            _ = SetTheme(options.Theme);
        if (options.Backdrop != WindowBackdrop.None)
            _ = SetBackdrop(options.Backdrop);
    }

    void OnPrefersDarkChanged(bool value) => PrefersDarkChanged?.Invoke(value);
    void OnPrefersReducedMotionChanged(bool value) => PrefersReducedMotionChanged?.Invoke(value);

    public UIWindow NativeWindow => _uiWindow;
    public UIView View => _view;
    public bool TransparentBackground => _transparentBackground;
    public override NativeSurface Surface => _surface;

    public override Size ClientSize => _clientSize;

    public override double RenderScale => _renderScale;

    internal PixelSize PixelSize => _pixelSize;

    void RefreshCachedMetrics()
    {
        var b = _view.Bounds;
        var clientSize = new Size((float)Math.Max(1, (double)b.Width), (float)Math.Max(1, (double)b.Height));
        double scale = (double)_view.ContentScaleFactor;
        if (scale <= 0) scale = 1.0;
        _clientSize = clientSize;
        _renderScale = scale;
        _pixelSize = PixelSize.FromSize(clientSize, scale);
    }

    public override TextInputMethod? TextInput => _textInput;
    public override Clipboard? Clipboard => _platform.Clipboard;
    public override Screens? Screens => _platform.Screens;
    public override StorageProvider? StorageProvider => _platform.StorageProvider;
    public override Launcher? Launcher => _platform.Launcher;
    public override AccessibilityBridge? Accessibility => _accessibility;
    public override Thickness SafeAreaInsets => _safeAreaInsets;
    public override bool IsActive => _isActive;
    public override ScrollbarStyle PreferredScrollbarStyle => ScrollbarStyle.Overlay;
    public override ScrollEdgeEffect PreferredScrollEdgeEffect => ScrollEdgeEffect.Elastic;

    public override WindowCapabilities Capabilities =>
        WindowCapabilities.WindowThemeOverride
        | WindowCapabilities.SystemBackdrop;

    public override WindowTheme Theme => _theme;

    public override bool SetTheme(WindowTheme theme)
    {
        if (_disposed) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetTheme(theme));
            return true;
        }
        _theme = theme;
        _uiWindow.OverrideUserInterfaceStyle = (UIUserInterfaceStyle)IosInputMapping.ResolveUserInterfaceStyle(theme);
        return true;
    }

    public override WindowBackdrop Backdrop => _backdrop;

    public override bool SetBackdrop(WindowBackdrop backdrop)
    {
        if (_disposed) return false;
        if (backdrop != WindowBackdrop.None && IosInputMapping.ResolveBlurEffectStyle(backdrop) < 0)
            return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetBackdrop(backdrop));
            return true;
        }
        if (backdrop == WindowBackdrop.None)
        {
            _backdrop = WindowBackdrop.None;
            if (_backdropView is not null)
            {
                _backdropView.RemoveFromSuperview();
                _backdropView.Dispose();
                _backdropView = null;
            }
            bool opaque = !_transparentBackground;
            _view.Opaque = opaque;
            _view.BackgroundColor = opaque ? UIColor.SystemBackground : UIColor.Clear;
            _surface.SetOpaque(opaque);
            return true;
        }

        int blurStyle = IosInputMapping.ResolveBlurEffectStyle(backdrop);
        if (blurStyle < 0) return false;

        UIVisualEffect? effect = TryCreateVisualEffect(backdrop, blurStyle);
        if (effect is null) return false;

        _backdrop = backdrop;
        _view.Opaque = false;
        _view.BackgroundColor = UIColor.Clear;
        _surface.SetOpaque(false);
        if (_backdropView is null)
        {
            var effectView = new UIVisualEffectView(effect)
            {
                Frame = _view.Bounds,
                AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
                UserInteractionEnabled = false,
            };
            _view.InsertSubview(effectView, 0);
            _backdropView = effectView;
        }
        else
        {
            _backdropView.Effect = effect;
        }
        return true;
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr ObjCMsgSend(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void ObjCMsgSendVoid(IntPtr receiver, IntPtr selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    internal static extern void ObjCMsgSendVoidPtr(IntPtr receiver, IntPtr selector, IntPtr arg);

    static UIVisualEffect? TryCreateVisualEffect(WindowBackdrop backdrop, int blurStyle)
    {
        if (IosInputMapping.PrefersLiquidGlass(backdrop))
        {
            IntPtr glassClass = Class.GetHandle("UIGlassEffect");
            if (glassClass != IntPtr.Zero)
            {
                IntPtr allocated = ObjCMsgSend(glassClass, Selector.GetHandle("alloc"));
                IntPtr instance = allocated != IntPtr.Zero ? ObjCMsgSend(allocated, Selector.GetHandle("init")) : IntPtr.Zero;
                if (instance != IntPtr.Zero)
                {
                    var glassObj = Runtime.GetNSObject<UIVisualEffect>(instance, owns: true);
                    if (glassObj is not null) return glassObj;
                    ObjCMsgSendVoid(instance, Selector.GetHandle("release"));
                }
            }
        }
        return UIBlurEffect.FromStyle((UIBlurEffectStyle)blurStyle);
    }

    public bool PrefersDark => _platform.Appearance.PrefersDark;
    public event Action<bool>? PrefersDarkChanged;

    public bool PrefersReducedMotion => _platform.ReducedMotion.PrefersReducedMotion;
    public event Action<bool>? PrefersReducedMotionChanged;

    public override T? GetFeature<T>() where T : class
    {
        if (typeof(T) == typeof(IAppearancePreference)) return this as T;
        if (typeof(T) == typeof(IReducedMotionPreference)) return this as T;
        if (typeof(T) == typeof(IHapticsService)) return _platform.HapticsService as T;
        if (typeof(T) == typeof(IShareService)) return _platform.ShareService as T;
        if (typeof(T) == typeof(IAppActivationService)) return _platform.ActivationService as T;
        if (typeof(T) == typeof(ISystemBarsService)) return _platform.SystemBarsService as T;
        if (typeof(T) == typeof(DragSource)) return _dragSource as T;
        if (typeof(T) == typeof(NativeViewHostManager)) return _disposed ? null : _nativeViewHost as T;
        return base.GetFeature<T>();
    }

    public override void Show() => _uiWindow.MakeKeyAndVisible();

    public override void Close()
    {
        if (_disposed) return;
        _disposed = true;
        _platform.Appearance.PrefersDarkChanged -= OnPrefersDarkChanged;
        _platform.ReducedMotion.PrefersReducedMotionChanged -= OnPrefersReducedMotionChanged;
        _frameClock.Stop();
        _nativeViewHost.DisposeAll();
        _view.DisposeDropResources();
        if (_backdropView is not null)
        {
            _backdropView.RemoveFromSuperview();
            _backdropView.Dispose();
            _backdropView = null;
        }
        NSNotificationCenter.DefaultCenter.RemoveObserver(_keyboardObserver);
        Events?.OnClosed();
        _surface.Dispose();
        _frameClock.Dispose();
        _uiWindow.Hidden = true;
    }

    public override void SetTitle(string title) { }

    public override void RequestFrame()
    {
        if (!_disposed) _frameClock.Request();
    }

    public override void Invalidate(in Rect rect) => RequestFrame();

    /// <summary>通知内存压力（由 <c>DidReceiveMemoryWarning</c> 转发）。</summary>
    public void NotifyMemoryPressure() => (Events as IWindowMemoryPressureEvents)?.OnMemoryPressure();

    /// <summary>通知前后台与激活状态。</summary>
    public void NotifyActivated(bool activated)
    {
        _isActive = activated;
        (Events as IWindowLifecycleEvents)?.OnActivated(activated);
        Events?.OnFocusChanged(activated);
    }

    /// <summary>通知进入后台或回到前台。</summary>
    public void NotifyLifecycle(AppLifecycle state)
    {
        if (state == AppLifecycle.Background)
        {
            _frameClock.Pause();
            (Events as IWindowLifecycleEvents)?.OnLifecycle(state);
        }
        else if (state == AppLifecycle.Foreground)
        {
            _frameClock.Resume();
            (Events as IWindowLifecycleEvents)?.OnLifecycle(state);
            UpdateSafeAreaInsets();
            RequestFrame();
        }
        else
        {
            (Events as IWindowLifecycleEvents)?.OnLifecycle(state);
        }
    }

    internal void StopFrameClock() => _frameClock.Pause();

    internal void OnLayoutChanged()
    {
        RefreshCachedMetrics();
        _surface.UpdateLayerFrame();
        Events?.OnResized(_clientSize, _renderScale);
        UpdateSafeAreaInsets();
        RequestFrame();
    }

    internal void UpdateSafeAreaInsets()
    {
        var insets = _view.SafeAreaInsets;
        var baseSafeArea = IosInputMapping.MergeSafeAreaWithKeyboard(
            (double)insets.Left,
            (double)insets.Top,
            (double)insets.Right,
            (double)insets.Bottom,
            keyboardOverlapHeight: 0);
        _platform.ScreensInternal.UpdateSafeAreaInsets(baseSafeArea);

        var next = IosInputMapping.MergeSafeAreaWithKeyboard(
            (double)insets.Left,
            (double)insets.Top,
            (double)insets.Right,
            (double)insets.Bottom,
            _keyboardOverlapHeight);
        if (next == _safeAreaInsets) return;
        _safeAreaInsets = next;
        (Events as IWindowLifecycleEvents)?.OnSafeAreaChanged(next);
    }

    void OnKeyboardFrameChanged(NSNotification notification)
    {
        if (notification.UserInfo is null) return;
        if (notification.UserInfo.ObjectForKey(UIKeyboard.FrameEndUserInfoKey) is NSValue rectVal)
        {
            var kbFrame = rectVal.CGRectValue;
            var viewInWindow = _view.ConvertRectToView(_view.Bounds, null);
            var intersection = CGRect.Intersect(viewInWindow, kbFrame);
            _keyboardOverlapHeight = intersection.IsEmpty ? 0 : Math.Max(0, (double)intersection.Height);
            UpdateSafeAreaInsets();
        }
    }

    internal int MaxScreenFramesPerSecond
    {
        get
        {
#pragma warning disable CA1422
            var screen = _uiWindow.WindowScene?.Screen ?? _uiWindow.Screen ?? UIScreen.MainScreen;
#pragma warning restore CA1422
            return screen is not null ? (int)Math.Clamp((long)screen.MaximumFramesPerSecond, 60, 240) : 60;
        }
    }

    internal void DispatchFrame(double timestampSeconds) =>
        Events?.OnFrame(TimeSpan.FromSeconds(timestampSeconds));

    internal void UpdateStatusBarAppearance() => _viewController.SetNeedsStatusBarAppearanceUpdate();

    internal UIStatusBarStyle PreferredStatusBarStyle => _platform.SystemBarsService.ToUIStatusBarStyle();

    internal void OnTraitCollectionChanged(UITraitCollection? traitCollection)
    {
        var prevSize = _clientSize;
        double prevScale = _renderScale;
        RefreshCachedMetrics();
        if (_clientSize != prevSize || !_renderScale.Equals(prevScale))
        {
            _surface.UpdateLayerFrame();
            Events?.OnResized(_clientSize, _renderScale);
        }
        _platform.Appearance.UpdateFromTraitCollection(traitCollection);
        _platform.SettingsInternal.Refresh();
    }
}

/// <summary>iOS 原生表面：提供 <see cref="IMetalLayerSurface"/>（<see cref="CAMetalLayer"/>）与软件回退 <see cref="IFramebufferSurface"/>。</summary>
internal sealed class IosSurface : NativeSurface, IFramebufferSurface, IMetalLayerSurface, IDisposable
{
    readonly IosWindow _owner;
    readonly UIView _view;
    readonly CAMetalLayer _metalLayer;
    CGColorSpace? _srgbColorSpace;
    Bitmap? _framebuffer;

    public IosSurface(IosWindow owner, UIView view)
    {
        _owner = owner;
        _view = view;
        _srgbColorSpace = CGColorSpace.CreateSrgb();
        _metalLayer = new CAMetalLayer
        {
            Frame = view.Bounds,
            ContentsScale = view.ContentScaleFactor,
            Opaque = !owner.TransparentBackground,
            AllowsNextDrawableTimeout = true,
        };
        // 与 macOS / 软件路径一致声明 sRGB，避免 Display P3 屏幕将 sRGB 内容过饱和解释
        if (_srgbColorSpace is not null)
            IosWindow.ObjCMsgSendVoidPtr(_metalLayer.Handle, Selector.GetHandle("setColorspace:"), _srgbColorSpace.Handle);
        view.Layer.AddSublayer(_metalLayer);
    }

    public override PixelSize Size => _owner.PixelSize;
    public override double Scale => _owner.RenderScale;
    public IntPtr MetalLayer => _metalLayer.Handle;

    internal void SetOpaque(bool opaque)
    {
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _metalLayer.Opaque = opaque;
        CATransaction.Commit();
    }

    internal void UpdateLayerFrame()
    {
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _metalLayer.Frame = _view.Bounds;
        _metalLayer.ContentsScale = (nfloat)_owner.RenderScale;
        CATransaction.Commit();
    }

    public ILockedFramebuffer Lock() => LockForUpdate(null);

    public ILockedFramebuffer LockForUpdate(PixelRect? damage)
    {
        var size = Size;
        if (size.IsEmpty) size = new PixelSize(1, 1);
        if (_framebuffer is null || _framebuffer.Size != size)
        {
            _framebuffer?.Dispose();
            _framebuffer = new Bitmap(size, PixelFormat.Bgra8888);
        }
        return new LockedFramebuffer(_framebuffer, damage is { IsEmpty: true } ? null : this);
    }

    internal unsafe void PresentSoftwareBitmap(Bitmap bitmap)
    {
        int byteCount = bitmap.RowBytes * bitmap.Size.Height;
        using var data = NSData.FromBytes(bitmap.Address, (nuint)byteCount);
        using var provider = new CGDataProvider(data);
        var colorSpace = _srgbColorSpace ??= CGColorSpace.CreateSrgb() ?? CGColorSpace.CreateDeviceRGB();
        using var image = new CGImage(
            bitmap.Size.Width,
            bitmap.Size.Height,
            8,
            32,
            bitmap.RowBytes,
            colorSpace,
            CGBitmapFlags.ByteOrder32Little | CGBitmapFlags.PremultipliedFirst,
            provider,
            decode: null,
            shouldInterpolate: false,
            CGColorRenderingIntent.Default);
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        _metalLayer.Contents = image;
        CATransaction.Commit();
    }

    public void Dispose()
    {
        _metalLayer.RemoveFromSuperLayer();
        _metalLayer.Dispose();
        _framebuffer?.Dispose();
        _framebuffer = null;
        _srgbColorSpace?.Dispose();
        _srgbColorSpace = null;
    }

    sealed class LockedFramebuffer : ILockedFramebuffer
    {
        readonly Bitmap _bitmap;
        readonly IosSurface? _surface;

        public LockedFramebuffer(Bitmap bitmap, IosSurface? surface)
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

internal sealed class AwAUIViewController : UIViewController
{
    readonly IosWindow _owner;
    readonly AwAUIView _rootView;

    public AwAUIViewController(IosWindow owner, AwAUIView rootView)
    {
        _owner = owner;
        _rootView = rootView;
    }

    public override void LoadView() => View = _rootView;

    public override UIStatusBarStyle PreferredStatusBarStyle() => _owner.PreferredStatusBarStyle;

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        _owner.OnLayoutChanged();
    }

    public override void DidReceiveMemoryWarning()
    {
        base.DidReceiveMemoryWarning();
        _owner.NotifyMemoryPressure();
    }
}

internal sealed partial class AwAUIView : UIView, IUIKeyInput, IUIAccessibilityContainer
{
    readonly IosWindow _owner;
    readonly IosTouchState _touchState = new();
    readonly UIHoverGestureRecognizer _hoverRecognizer;
    readonly UIPanGestureRecognizer _scrollRecognizer;
    readonly UIPinchGestureRecognizer _pinchRecognizer;
    readonly UIRotationGestureRecognizer _rotationRecognizer;
    readonly UILongPressGestureRecognizer _longPressRecognizer;
    readonly IosDragInteractionDelegate _dragDelegate;
    readonly IosDropInteractionDelegate _dropDelegate;
    readonly UIKeyCommand[] _keyCommands;
    CGPoint _lastScrollTranslation;
    double _lastPinchScale = 1.0;
    double _lastRotationRadians;

    public AwAUIView(CGRect frame, IosWindow owner, IosDragSource dragSource) : base(frame)
    {
        _owner = owner;
        MultipleTouchEnabled = true;
        UserInteractionEnabled = true;
#pragma warning disable CA1422
        ContentScaleFactor = UIScreen.MainScreen.Scale;
#pragma warning restore CA1422

        _hoverRecognizer = new UIHoverGestureRecognizer(OnHoverGesture);
        AddGestureRecognizer(_hoverRecognizer);

        _scrollRecognizer = new UIPanGestureRecognizer(OnTrackpadScrollGesture)
        {
            AllowedScrollTypesMask = UIScrollTypeMask.All,
            MaximumNumberOfTouches = 0,
        };
        AddGestureRecognizer(_scrollRecognizer);

        // 仅接收 iPadOS 触控板间接手势（IndirectPointer），避免与直接多点触摸的 Pinch/RotateGestureRecognizer 重复
        var indirectOnly = new NSNumber[] { NSNumber.FromNInt((nint)UITouchType.IndirectPointer) };
        _pinchRecognizer = new UIPinchGestureRecognizer(OnTrackpadPinchGesture)
        {
            AllowedTouchTypes = indirectOnly,
        };
        AddGestureRecognizer(_pinchRecognizer);

        _rotationRecognizer = new UIRotationGestureRecognizer(OnTrackpadRotationGesture)
        {
            AllowedTouchTypes = indirectOnly,
        };
        AddGestureRecognizer(_rotationRecognizer);

        _longPressRecognizer = new UILongPressGestureRecognizer(HandleTextLongPress);
        AddGestureRecognizer(_longPressRecognizer);

        // 识别器只旁听触摸：不取消、也不推迟交给 TouchesBegan / TouchesEnded 的事件
        foreach (var recognizer in new UIGestureRecognizer[] { _hoverRecognizer, _scrollRecognizer, _pinchRecognizer, _rotationRecognizer, _longPressRecognizer })
        {
            recognizer.CancelsTouchesInView = false;
            recognizer.DelaysTouchesBegan = false;
            recognizer.DelaysTouchesEnded = false;
        }

        InitializeTextInteractions();

        _dragDelegate = new IosDragInteractionDelegate(dragSource);
        AddInteraction(new UIDragInteraction(_dragDelegate));
        _dropDelegate = new IosDropInteractionDelegate(owner, this);
        AddInteraction(new UIDropInteraction(_dropDelegate));

        _keyCommands = CreateStandardKeyCommands();
    }

    internal void DisposeDropResources() => _dropDelegate.Dispose();

    public override bool CanBecomeFirstResponder => true;

    public override UIKeyCommand[] KeyCommands => _keyCommands;

    static UIKeyCommand[] CreateStandardKeyCommands()
    {
        var selector = new Selector("awauiHandleKeyCommand:");
        return new[]
        {
            UIKeyCommand.Create(new NSString("c"), UIKeyModifierFlags.Command, selector),
            UIKeyCommand.Create(new NSString("v"), UIKeyModifierFlags.Command, selector),
            UIKeyCommand.Create(new NSString("x"), UIKeyModifierFlags.Command, selector),
            UIKeyCommand.Create(new NSString("a"), UIKeyModifierFlags.Command, selector),
            UIKeyCommand.Create(new NSString("z"), UIKeyModifierFlags.Command, selector),
            UIKeyCommand.Create(new NSString("z"), UIKeyModifierFlags.Command | UIKeyModifierFlags.Shift, selector),
        };
    }

    [Export("awauiHandleKeyCommand:")]
    void HandleKeyCommand(UIKeyCommand command)
    {
        var events = _owner.Events;
        if (events is null || string.IsNullOrEmpty(command.Input)) return;
        string input = command.Input!;
        PhysicalKey key = input.ToLowerInvariant() switch
        {
            "a" => PhysicalKey.KeyA,
            "c" => PhysicalKey.KeyC,
            "v" => PhysicalKey.KeyV,
            "x" => PhysicalKey.KeyX,
            "z" => PhysicalKey.KeyZ,
            _ => PhysicalKey.Unknown,
        };
        if (key == PhysicalKey.Unknown) return;
        var mods = IosInputMapping.MapModifiers((long)command.ModifierFlags);
        var ts = TimeSpan.FromSeconds(NSProcessInfo.ProcessInfo.SystemUptime);
        events.OnKey(new RawKeyEvent(RawKeyEventType.Down, key, mods, isRepeat: false, nativeCode: 0, ts, input));
        events.OnKey(new RawKeyEvent(RawKeyEventType.Up, key, mods, isRepeat: false, nativeCode: 0, ts, input));
    }

    void OnHoverGesture(UIHoverGestureRecognizer recognizer)
    {
        var events = _owner.Events;
        if (events is null) return;
        var pt = recognizer.LocationInView(this);
        long mods = (long)recognizer.ModifierFlags;
        if (IosInputMapping.TryCreateHoverEvent(
            (int)recognizer.State,
            (double)pt.X,
            (double)pt.Y,
            mods,
            NSProcessInfo.ProcessInfo.SystemUptime,
            out var pe))
        {
            events.OnPointer(pe);
        }
    }

    void OnTrackpadScrollGesture(UIPanGestureRecognizer recognizer)
    {
        var events = _owner.Events;
        if (events is null) return;
        var translation = recognizer.TranslationInView(this);
        double dx;
        double dy;
        if (recognizer.State == UIGestureRecognizerState.Began)
        {
            dx = (double)translation.X;
            dy = (double)translation.Y;
        }
        else
        {
            dx = (double)(translation.X - _lastScrollTranslation.X);
            dy = (double)(translation.Y - _lastScrollTranslation.Y);
        }
        _lastScrollTranslation = recognizer.State is UIGestureRecognizerState.Ended or UIGestureRecognizerState.Cancelled
            ? CGPoint.Empty
            : translation;

        var pt = recognizer.LocationInView(this);
        long mods = (long)recognizer.ModifierFlags;
        if (IosInputMapping.TryCreateTrackpadScrollEvent(
            (int)recognizer.State,
            (double)pt.X,
            (double)pt.Y,
            dx,
            dy,
            mods,
            NSProcessInfo.ProcessInfo.SystemUptime,
            out var pe))
        {
            events.OnPointer(pe);
        }
    }

    void OnTrackpadPinchGesture(UIPinchGestureRecognizer recognizer)
    {
        if (_owner.Events is not IWindowGestureEvents gestureEvents) return;
        double scale = (double)recognizer.Scale;
        double prev = recognizer.State == UIGestureRecognizerState.Began ? 1.0 : _lastPinchScale;
        _lastPinchScale = recognizer.State is UIGestureRecognizerState.Ended or UIGestureRecognizerState.Cancelled ? 1.0 : scale;
        var pt = recognizer.LocationInView(this);
        if (IosInputMapping.TryCreateTrackpadPinchEvent(
            (int)recognizer.State,
            (double)pt.X,
            (double)pt.Y,
            scale,
            prev,
            (long)recognizer.ModifierFlags,
            NSProcessInfo.ProcessInfo.SystemUptime,
            out var ge))
        {
            gestureEvents.OnGesture(ge);
        }
    }

    void OnTrackpadRotationGesture(UIRotationGestureRecognizer recognizer)
    {
        if (_owner.Events is not IWindowGestureEvents gestureEvents) return;
        double rot = (double)recognizer.Rotation;
        double prev = recognizer.State == UIGestureRecognizerState.Began ? 0.0 : _lastRotationRadians;
        _lastRotationRadians = recognizer.State is UIGestureRecognizerState.Ended or UIGestureRecognizerState.Cancelled ? 0.0 : rot;
        var pt = recognizer.LocationInView(this);
        if (IosInputMapping.TryCreateTrackpadRotateEvent(
            (int)recognizer.State,
            (double)pt.X,
            (double)pt.Y,
            rot,
            prev,
            (long)recognizer.ModifierFlags,
            NSProcessInfo.ProcessInfo.SystemUptime,
            out var ge))
        {
            gestureEvents.OnGesture(ge);
        }
    }

    public override void SafeAreaInsetsDidChange()
    {
        base.SafeAreaInsetsDidChange();
        _owner.UpdateSafeAreaInsets();
    }

    public override void TraitCollectionDidChange(UITraitCollection? previousTraitCollection)
    {
#pragma warning disable CA1422
        base.TraitCollectionDidChange(previousTraitCollection);
#pragma warning restore CA1422
        _owner.OnTraitCollectionChanged(TraitCollection);
    }

    public override void TouchesBegan(NSSet touches, UIEvent? evt)
    {
        BeginTouchSelectionTracking();
        IosInput.DispatchTouches(_owner, this, _touchState, touches, evt);
    }

    public override void TouchesMoved(NSSet touches, UIEvent? evt) => IosInput.DispatchTouches(_owner, this, _touchState, touches, evt);

    public override void TouchesEnded(NSSet touches, UIEvent? evt)
    {
        IosInput.DispatchTouches(_owner, this, _touchState, touches, evt);
        EndTouchSelectionTracking();
    }

    public override void TouchesCancelled(NSSet touches, UIEvent? evt)
    {
        _selectionBeforeTouch = null;
        IosInput.DispatchTouches(_owner, this, _touchState, touches, evt);
    }

    public override void PressesBegan(NSSet<UIPress> presses, UIPressesEvent evt)
    {
        if (!IosInput.DispatchPresses(_owner, presses, isDown: true))
            base.PressesBegan(presses, evt);
    }

    public override void PressesChanged(NSSet<UIPress> presses, UIPressesEvent evt)
    {
        if (!IosInput.DispatchPresses(_owner, presses, isDown: true))
            base.PressesChanged(presses, evt);
    }

    public override void PressesEnded(NSSet<UIPress> presses, UIPressesEvent evt)
    {
        if (!IosInput.DispatchPresses(_owner, presses, isDown: false))
            base.PressesEnded(presses, evt);
    }

    public override void PressesCancelled(NSSet<UIPress> presses, UIPressesEvent evt)
    {
        if (!IosInput.DispatchPresses(_owner, presses, isDown: false))
            base.PressesCancelled(presses, evt);
    }

    // IUIKeyInput（软键盘基础文本输入）
    public bool HasText => (_owner.TextInput?.Client?.Length ?? 0) > 0;

    public void InsertText(string text)
    {
        if (_owner.TextInput?.Client is { } client)
        {
            if (client.Options.IsReadOnly) return;
            if (MobileTextInputEditing.IsSingleLineReturnText(client, text))
            {
                // 单行输入框软键盘回车/搜索/发送：先提交活动组合，再派发 Enter 触发 OnSubmit（与 Android 对齐）。
                if (client.Composition is { } comp)
                    PerformPlatformTextInputEdit(() => client.Commit(client.GetText(comp)));
                DismissTextEditMenu();
                var ts = TimeSpan.FromSeconds(NSProcessInfo.ProcessInfo.SystemUptime);
                _owner.Events?.OnKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, false, 0, ts, "Enter"));
                _owner.Events?.OnKey(new RawKeyEvent(RawKeyEventType.Up, PhysicalKey.Enter, KeyModifiers.None, false, 0, ts, "Enter"));
                return;
            }
            PerformPlatformTextInputEdit(() => client.Commit(text ?? string.Empty));
            DismissTextEditMenu();
        }
        else if (!string.IsNullOrEmpty(text))
        {
            _owner.Events?.OnTextInput(text);
        }
    }

    public void DeleteBackward()
    {
        if (_owner.TextInput?.Client is { } client)
        {
            if (client.Options.IsReadOnly) return;
            PerformPlatformTextInputEdit(() => MobileTextInputEditing.DeleteBackward(client));
            DismissTextEditMenu();
        }
        else
        {
            _owner.Events?.OnKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Backspace, KeyModifiers.None, false, 0, TimeSpan.Zero, "Backspace"));
            _owner.Events?.OnKey(new RawKeyEvent(RawKeyEventType.Up, PhysicalKey.Backspace, KeyModifiers.None, false, 0, TimeSpan.Zero, "Backspace"));
        }
    }
}

/// <summary>
/// 基于 <see cref="CADisplayLink"/> 的 iOS 帧钟：支持 ProMotion 120Hz 动态帧率投票（<see cref="FrameRateVote"/>）、
/// 目标呈现时间戳（<see cref="CADisplayLink.TargetTimestamp"/>）、静止期 GC 晋升（<see cref="IdleCollection"/>）与跨线程安全调用。
/// </summary>
internal sealed class IosFrameClock : NSObject
{
    readonly IosWindow _owner;
    readonly Action _requestAction;
    readonly Action _pauseAction;
    readonly Action _stopAction;
    readonly Action _idleCheckAction;
    readonly AwAUI.Mobile.MobileFrameDemand _demand = new();
    readonly AwAUI.Mobile.FrameRateVote _frameRate = new();
    readonly AwAUI.Mobile.IdleCollection _idleCollection = new();
    CADisplayLink? _displayLink;
    long _lastFrameNanos;
    double _minNextTargetTimestamp;
    bool _idleCheckPending;
    bool _running;
    volatile bool _stopped;
    int _idleFrames;

    public IosFrameClock(IosWindow owner)
    {
        _owner = owner;
        _requestAction = RequestOnMain;
        _pauseAction = PauseOnMain;
        _stopAction = StopOnMain;
        _idleCheckAction = CheckIdleOnMain;
    }

    public void Request()
    {
        if (_stopped || !_demand.TryRequest()) return;
        if (NSThread.IsMain)
            RequestOnMain();
        else
            NSRunLoop.Main.BeginInvokeOnMainThread(_requestAction);
    }

    void RequestOnMain()
    {
        if (_stopped || _running || !_demand.Requested) return;
        _idleFrames = 0;
        if (_displayLink is null)
        {
            _displayLink = CADisplayLink.Create(OnDisplayLink);
            ApplyFrameRateRange(_displayLink, highRefresh: _frameRate.Raised);
            _displayLink.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
        }
        else _displayLink.Paused = false;
        _running = true;
    }

    void ApplyFrameRateRange(CADisplayLink link, bool highRefresh)
    {
        if (!OperatingSystem.IsIOSVersionAtLeast(15)) return;
        var (min, max, preferred) = IosInputMapping.ResolvePreferredFrameRateRange(highRefresh, _owner.MaxScreenFramesPerSecond);
        link.PreferredFrameRateRange = new CAFrameRateRange
        {
            Minimum = min,
            Maximum = max,
            Preferred = preferred,
        };
    }

    public void Resume() => _demand.Resume();

    public void Pause()
    {
        _demand.Pause();
        if (NSThread.IsMain)
            PauseOnMain();
        else
            NSRunLoop.Main.BeginInvokeOnMainThread(_pauseAction);
    }

    void PauseOnMain()
    {
        if (_demand.Requested) return;
        _idleFrames = 0;
        _minNextTargetTimestamp = 0;
        if (_running && _displayLink is not null) _displayLink.Paused = true;
        _running = false;
    }

    public void Stop()
    {
        _stopped = true;
        _demand.Pause();
        if (NSThread.IsMain)
            StopOnMain();
        else
            NSRunLoop.Main.BeginInvokeOnMainThread(_stopAction);
    }

    void StopOnMain()
    {
        _running = false;
        _idleFrames = 0;
        _minNextTargetTimestamp = 0;
        _frameRate.Reset();
        _displayLink?.Invalidate();
        _displayLink?.Dispose();
        _displayLink = null;
    }

    void OnDisplayLink()
    {
        var link = _displayLink;
        if (link is null || _stopped) return;
        if (!_demand.Requested)
        {
            if (++_idleFrames >= 2) PauseOnMain();
            return;
        }
        double targetTs = link.TargetTimestamp;
        if (IosInputMapping.ShouldCoalesceDisplayLinkTick(targetTs, _minNextTargetTimestamp))
        {
            _idleFrames = 0;
            return;
        }
        if (_demand.TryConsume())
        {
            _idleFrames = 0;
            // 使用 TargetTimestamp（下一拍预计上屏时刻，与 macOS 一致），不可用时回退 Timestamp
            double ts = targetTs > 0 ? targetTs : link.Timestamp;
            long nowNanos = (long)(ts * 1_000_000_000.0);
            _lastFrameNanos = nowNanos;
            if (_frameRate.OnFrame(nowNanos))
                ApplyFrameRateRange(link, highRefresh: true);
            ScheduleIdleCheck();
            using var pool = new NSAutoreleasePool();
            _owner.DispatchFrame(ts);
            if (targetTs > 0)
                _minNextTargetTimestamp = IosInputMapping.ComputeMinNextTargetTimestamp(targetTs, link.Timestamp, CACurrentMediaTime());
            return;
        }
        if (++_idleFrames >= 2) PauseOnMain();
    }

    // 有帧时每秒至多检查一次，静止后撤销高刷投票并趁机晋升存活对象，避免滚动中途触发 Gen1/Gen2 GC 停顿；静止后无定时唤醒。
    void ScheduleIdleCheck()
    {
        if (_idleCheckPending || _stopped) return;
        _idleCheckPending = true;
        DispatchQueue.MainQueue.DispatchAfter(
            new DispatchTime(DispatchTime.Now, AwAUI.Mobile.FrameRateVote.IdleNanos),
            _idleCheckAction);
    }

    [DllImport("/System/Library/Frameworks/QuartzCore.framework/QuartzCore")]
    static extern double CACurrentMediaTime();

    void CheckIdleOnMain()
    {
        _idleCheckPending = false;
        if (_stopped) return;
        long nowNanos = (long)(CACurrentMediaTime() * 1_000_000_000.0);
        if (_frameRate.OnIdleCheck(nowNanos) && _displayLink is not null)
            ApplyFrameRateRange(_displayLink, highRefresh: false);
        if (nowNanos - _lastFrameNanos < AwAUI.Mobile.FrameRateVote.IdleNanos)
        {
            ScheduleIdleCheck();
            return;
        }
        for (int i = _idleCollection.OnIdle(GC.GetTotalAllocatedBytes(precise: false)); i > 0; i--)
            GC.Collect(1, GCCollectionMode.Forced, blocking: true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Stop();
        base.Dispose(disposing);
    }
}

/// <summary>iOS 输入法桥。</summary>
internal sealed partial class IosTextInput : TextInputMethod
{
    readonly UIView _view;

    public IosTextInput(UIView view) => _view = view;

    protected override void OnClientChanged(ITextInputClient? oldClient, ITextInputClient? newClient)
    {
        if (_view is AwAUIView view)
        {
            view.DismissTextEditMenu();
            view.ResetTextInputSyncState();
        }
        if (newClient is not null) Show();
        else Hide();
        _view.ReloadInputViews();
    }

    public override void Show() => _view.BecomeFirstResponder();
    public override void Hide() => _view.ResignFirstResponder();
}
