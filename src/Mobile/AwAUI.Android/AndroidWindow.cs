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
using AwAUI.Graphics;
using AwAUI.Platform;
using Bitmap = AwAUI.Graphics.Bitmap;
using PixelFormat = AwAUI.Graphics.PixelFormat;
using Rect = AwAUI.Rect;

namespace AwAUI.Android;

/// <summary>
/// Android 平台窗口：包装 <see cref="SurfaceView"/>、原生 <c>ANativeWindow</c>、软键盘/IME、安全区边距与帧钟。
/// </summary>
public sealed class AndroidWindow : WindowImpl, IAppearancePreference, IReducedMotionPreference
{
    readonly AndroidPlatform _platform;
    readonly Activity _activity;
    readonly AwAUISurfaceView _view;
    readonly AndroidSurface _surface;
    readonly AndroidFrameClock _frameClock;
    readonly AndroidTextInput _textInput;
    readonly AndroidAccessibilityBridge _accessibility;
    Size _clientSize;
    double _renderScale;
    Thickness _safeAreaInsets;
    bool _isActive = true;
    bool _disposed;

    internal AndroidWindow(AndroidPlatform platform, Activity activity, WindowOptions options)
    {
        _platform = platform;
        _activity = activity;
        _renderScale = AndroidInputMapping.NormalizeScale(activity.Resources?.DisplayMetrics?.Density ?? 1.0);
        _clientSize = options.Size.Width > 0 && options.Size.Height > 0
            ? options.Size
            : new Size(
                (float)((activity.Resources?.DisplayMetrics?.WidthPixels ?? 1080) / _renderScale),
                (float)((activity.Resources?.DisplayMetrics?.HeightPixels ?? 1920) / _renderScale));

        _surface = new AndroidSurface(this);
        _frameClock = new AndroidFrameClock(this);
        _textInput = new AndroidTextInput(this);
        _accessibility = new AndroidAccessibilityBridge();
        _view = new AwAUISurfaceView(activity, this);

        _platform.Appearance.PrefersDarkChanged += v => PrefersDarkChanged?.Invoke(v);
        _platform.ReducedMotion.PrefersReducedMotionChanged += v => PrefersReducedMotionChanged?.Invoke(v);
    }

    public SurfaceView View => _view;
    public override NativeSurface Surface => _surface;
    public override Size ClientSize => _clientSize;
    public override double RenderScale => _renderScale;
    public override TextInputMethod? TextInput => _textInput;
    public override Clipboard? Clipboard => _platform.Clipboard;
    public override Screens? Screens => _platform.Screens;
    public override AccessibilityBridge? Accessibility => _accessibility;
    public override Thickness SafeAreaInsets => _safeAreaInsets;
    public override bool IsActive => _isActive;
    public override ScrollbarStyle PreferredScrollbarStyle => ScrollbarStyle.Overlay;

    public bool PrefersDark => _platform.Appearance.PrefersDark;
    public event Action<bool>? PrefersDarkChanged;

    public bool PrefersReducedMotion => _platform.ReducedMotion.PrefersReducedMotion;
    public event Action<bool>? PrefersReducedMotionChanged;

    public override T? GetFeature<T>() where T : class
    {
        if (typeof(T) == typeof(IAppearancePreference)) return this as T;
        if (typeof(T) == typeof(IReducedMotionPreference)) return this as T;
        return base.GetFeature<T>();
    }

    public override void Show()
    {
        _activity.SetContentView(_view);
        _view.RequestFocus();
    }

    public override void Close()
    {
        if (_disposed) return;
        _disposed = true;
        _frameClock.Cancel();
        Events?.OnClosed();
        _surface.Dispose();
        _frameClock.Dispose();
        _view.Dispose();
    }

    public override void SetTitle(string title) => _activity.Title = title;

    public override void RequestFrame()
    {
        if (!_disposed) _frameClock.Request();
    }

    public override void Invalidate(in Rect rect) => RequestFrame();

    /// <summary>通知窗口系统内存压力（由宿主 Activity 在 <c>OnTrimMemory</c> / <c>OnLowMemory</c> 调用）。</summary>
    public void NotifyMemoryPressure() => (Events as IWindowMemoryPressureEvents)?.OnMemoryPressure();

    /// <summary>通知生命周期状态变化。</summary>
    public void NotifyLifecycle(AppLifecycle state)
    {
        if (state == AppLifecycle.Background) _frameClock.Cancel();
        (Events as IWindowLifecycleEvents)?.OnLifecycle(state);
    }

    /// <summary>通知窗口激活与焦点变化。</summary>
    public void NotifyActivated(bool activated)
    {
        _isActive = activated;
        (Events as IWindowLifecycleEvents)?.OnActivated(activated);
        Events?.OnFocusChanged(activated);
    }

    /// <summary>处理系统返回键；若框架允许关闭则结束 Activity。</summary>
    public bool HandleBackPressed()
    {
        if (Events is not null && !Events.OnCloseRequested())
            return true;
        _platform.Exit();
        return true;
    }

    internal void OnSurfaceCreated(ISurfaceHolder holder)
    {
        var surface = holder.Surface;
        if (surface is not null && surface.IsValid)
        {
            IntPtr nativeWin = ANativeWindowInterop.FromSurface(JNIEnv.Handle, surface.Handle);
            _surface.SetNativeWindow(nativeWin);
            (Events as IWindowLifecycleEvents)?.OnSurfaceRestored();
            RequestFrame();
        }
    }

    internal void OnSurfaceChanged(int widthPx, int heightPx)
    {
        double density = AndroidInputMapping.NormalizeScale(_activity.Resources?.DisplayMetrics?.Density ?? 1.0);
        _renderScale = density;
        _clientSize = new Size((float)(Math.Max(1, widthPx) / density), (float)(Math.Max(1, heightPx) / density));
        if (_surface.ANativeWindow != IntPtr.Zero)
            ANativeWindowInterop.SetBuffersGeometry(_surface.ANativeWindow, Math.Max(1, widthPx), Math.Max(1, heightPx), ANativeWindowInterop.WindowFormatRgba8888);
        Events?.OnResized(_clientSize, _renderScale);
        RequestFrame();
    }

    internal void OnSurfaceDestroyed()
    {
        _frameClock.Cancel();
        (Events as IWindowLifecycleEvents)?.OnSurfaceLost();
        _surface.ReleaseNativeWindow();
    }

    internal void UpdateSafeAreaInsets(Thickness next)
    {
        if (next == _safeAreaInsets) return;
        _safeAreaInsets = next;
        (Events as IWindowLifecycleEvents)?.OnSafeAreaChanged(next);
    }

    internal void DispatchFrame(long frameTimeNanos) =>
        Events?.OnFrame(TimeSpan.FromTicks(frameTimeNanos / 100));

    internal void ShowSoftKeyboard()
    {
        if (_activity.GetSystemService(Context.InputMethodService) is InputMethodManager imm)
        {
            _view.RequestFocus();
            imm.ShowSoftInput(_view, ShowFlags.Implicit);
        }
    }

    internal void HideSoftKeyboard()
    {
        if (_activity.GetSystemService(Context.InputMethodService) is InputMethodManager imm)
            imm.HideSoftInputFromWindow(_view.WindowToken, HideSoftInputFlags.None);
    }

    internal void RestartInput()
    {
        if (_activity.GetSystemService(Context.InputMethodService) is InputMethodManager imm)
            imm.RestartInput(_view);
    }

    internal AndroidAccessibilityBridge AccessibilityBridge => _accessibility;
    internal AndroidTextInput TextInputMethod => _textInput;
}

/// <summary>Android 原生表面：同时支持软件持久位图提交与 EGL <see cref="IAndroidWindowSurface"/>。</summary>
internal sealed class AndroidSurface : NativeSurface, IFramebufferSurface, IAndroidWindowSurface, IDisposable
{
    readonly AndroidWindow _owner;
    IntPtr _nativeWindow;
    Bitmap? _framebuffer;

    public AndroidSurface(AndroidWindow owner) => _owner = owner;

    public override PixelSize Size => PixelSize.FromSize(_owner.ClientSize, _owner.RenderScale);
    public override double Scale => _owner.RenderScale;
    public IntPtr ANativeWindow => _nativeWindow;

    internal void SetNativeWindow(IntPtr handle)
    {
        ReleaseNativeWindow();
        _nativeWindow = handle;
    }

    internal void ReleaseNativeWindow()
    {
        if (_nativeWindow != IntPtr.Zero)
        {
            ANativeWindowInterop.Release(_nativeWindow);
            _nativeWindow = IntPtr.Zero;
        }
    }

    public ILockedFramebuffer Lock()
    {
        var size = Size;
        if (size.IsEmpty) size = new PixelSize(1, 1);
        if (_framebuffer is null || _framebuffer.Size != size)
        {
            _framebuffer?.Dispose();
            _framebuffer = new Bitmap(size, PixelFormat.Rgba8888);
        }
        return new LockedFramebuffer(_framebuffer, this);
    }

    internal unsafe void PresentSoftwareBitmap(Bitmap bitmap)
    {
        if (_nativeWindow == IntPtr.Zero) return;
        ANativeWindowInterop.ANativeWindowBuffer buffer = default;
        if (ANativeWindowInterop.Lock(_nativeWindow, &buffer, IntPtr.Zero) != 0)
            return;
        try
        {
            if (buffer.Bits == IntPtr.Zero) return;
            int rows = Math.Min(bitmap.Size.Height, buffer.Height);
            int copyBytes = Math.Min(bitmap.RowBytes, buffer.Stride * 4);
            byte* src = (byte*)bitmap.Address;
            byte* dst = (byte*)buffer.Bits;
            int dstStrideBytes = buffer.Stride * 4;
            for (int y = 0; y < rows; y++)
            {
                Buffer.MemoryCopy(src + (long)y * bitmap.RowBytes, dst + (long)y * dstStrideBytes, dstStrideBytes, copyBytes);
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
        readonly AndroidSurface _surface;

        public LockedFramebuffer(Bitmap bitmap, AndroidSurface surface)
        {
            _bitmap = bitmap;
            _surface = surface;
        }

        public IntPtr Address => _bitmap.Address;
        public PixelSize Size => _bitmap.Size;
        public int RowBytes => _bitmap.RowBytes;
        public PixelFormat Format => _bitmap.Format;
        public void Dispose() => _surface.PresentSoftwareBitmap(_bitmap);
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
        _accessibilityProvider = new AwAUIAccessibilityNodeProvider(this, owner.AccessibilityBridge);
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
            var i = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
            if (i is not null)
                _owner.UpdateSafeAreaInsets(AndroidInputMapping.InsetsFromPixels(i.Left, i.Top, i.Right, i.Bottom, density));
        }
        else
        {
#pragma warning disable CA1422 // API < 30 回退
            _owner.UpdateSafeAreaInsets(AndroidInputMapping.InsetsFromPixels(
                insets.SystemWindowInsetLeft,
                insets.SystemWindowInsetTop,
                insets.SystemWindowInsetRight,
                insets.SystemWindowInsetBottom,
                density));
#pragma warning restore CA1422
        }
        return insets;
    }

    public override bool OnTouchEvent(MotionEvent? e) =>
        e is not null && AndroidInput.DispatchMotionEvent(_owner, e) || base.OnTouchEvent(e);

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
        AndroidTextInput.ConfigureEditorInfo(client.Options, client.Selection, outAttrs);
        return new AwAUIInputConnection(this, client);
    }

    public override AccessibilityNodeProvider? AccessibilityNodeProvider => _accessibilityProvider;
}

/// <summary>基于 <see cref="Choreographer"/> 的垂直同步帧钟。</summary>
internal sealed class AndroidFrameClock : Java.Lang.Object, Choreographer.IFrameCallback
{
    readonly AndroidWindow _owner;
    bool _pending;

    public AndroidFrameClock(AndroidWindow owner) => _owner = owner;

    public void Request()
    {
        if (_pending) return;
        _pending = true;
        Choreographer.Instance?.PostFrameCallback(this);
    }

    public void Cancel()
    {
        if (!_pending) return;
        _pending = false;
        Choreographer.Instance?.RemoveFrameCallback(this);
    }

    public void DoFrame(long frameTimeNanos)
    {
        _pending = false;
        _owner.DispatchFrame(frameTimeNanos);
    }
}

/// <summary>Android 输入法桥。</summary>
internal sealed class AndroidTextInput : TextInputMethod
{
    readonly AndroidWindow _owner;

    public AndroidTextInput(AndroidWindow owner) => _owner = owner;

    protected override void OnClientChanged(ITextInputClient? oldClient, ITextInputClient? newClient)
    {
        _owner.RestartInput();
        if (newClient is not null) _owner.ShowSoftKeyboard();
        else _owner.HideSoftKeyboard();
    }

    public override void ResetComposition() => _owner.RestartInput();
    public override void Show() => _owner.ShowSoftKeyboard();
    public override void Hide() => _owner.HideSoftKeyboard();

    internal static void ConfigureEditorInfo(TextInputOptions options, TextInputRange selection, EditorInfo outAttrs)
    {
        InputTypes inputType = options.ContentType switch
        {
            TextInputContentType.Password => InputTypes.ClassText | InputTypes.TextVariationPassword,
            TextInputContentType.Number => InputTypes.ClassNumber,
            TextInputContentType.Email => InputTypes.ClassText | InputTypes.TextVariationEmailAddress,
            TextInputContentType.Url => InputTypes.ClassText | InputTypes.TextVariationUri,
            TextInputContentType.Phone => InputTypes.ClassPhone,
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

        outAttrs.InputType = inputType;
        outAttrs.ImeOptions = ImeFlags.NoExtractUi | (ImeFlags)(options.ReturnKeyType switch
        {
            TextInputReturnKeyType.Done => ImeAction.Done,
            TextInputReturnKeyType.Go => ImeAction.Go,
            TextInputReturnKeyType.Next => ImeAction.Next,
            TextInputReturnKeyType.Previous => ImeAction.Previous,
            TextInputReturnKeyType.Search => ImeAction.Search,
            TextInputReturnKeyType.Send => ImeAction.Send,
            _ => ImeAction.None,
        });
        outAttrs.InitialSelStart = selection.Start;
        outAttrs.InitialSelEnd = selection.End;
    }
}

/// <summary>Android <see cref="BaseInputConnection"/> 实现，把输入法操作转发到 <see cref="ITextInputClient"/>。</summary>
internal sealed class AwAUIInputConnection : BaseInputConnection
{
    readonly ITextInputClient _client;

    public AwAUIInputConnection(View targetView, ITextInputClient client) : base(targetView, true)
    {
        _client = client;
    }

    public override bool CommitText(Java.Lang.ICharSequence? text, int newCursorPosition)
    {
        _client.Commit(text?.ToString() ?? string.Empty);
        return true;
    }

    public override bool SetComposingText(Java.Lang.ICharSequence? text, int newCursorPosition)
    {
        string value = text?.ToString() ?? string.Empty;
        if (_client.Options.IsPassword)
        {
            _client.Commit(value);
            return true;
        }
        int caret = newCursorPosition > 0 ? value.Length : 0;
        _client.SetComposition(value, TextInputRange.Caret(caret));
        return true;
    }

    public override bool FinishComposingText()
    {
        if (_client.Composition is { } comp)
            _client.Commit(_client.GetText(comp));
        return true;
    }

    public override bool DeleteSurroundingText(int beforeLength, int afterLength)
    {
        var sel = _client.Selection;
        int start = Math.Max(0, sel.Start - Math.Max(0, beforeLength));
        int end = Math.Min(_client.Length, sel.End + Math.Max(0, afterLength));
        if (end > start)
            _client.ReplaceRange(new TextInputRange(start, end), string.Empty);
        return true;
    }

    public override bool SetSelection(int start, int end)
    {
        _client.Selection = new TextInputRange(start, end);
        return true;
    }
}

/// <summary>NDK <c>libandroid.so</c> 的 <c>ANativeWindow</c> P/Invoke。</summary>
internal static unsafe class ANativeWindowInterop
{
    const string LibAndroid = "android";
    public const int WindowFormatRgba8888 = 1;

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
