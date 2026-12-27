using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Wayland;
using static AwAUI.WebView.Linux.Interop.WebKitGtkNative;
using static AwAUI.WebView.Linux.Interop.WpeNative;

namespace AwAUI.WebView.Linux;

/// <summary>
/// WPEPlatform 的进程级显示适配器。借用 headless 的 DRM/EGL 设备，
/// 自行实现 WPEView.render_buffer，由合成器决定呈现和释放时机。
/// </summary>
internal static unsafe partial class WpeDisplay
{
    static readonly Dictionary<IntPtr, WpeView> s_views = new();
    static readonly object s_gate = new();
    static int s_thread;
    static uint s_parentSize;
    static nuint s_viewType;
    static nuint s_inputMethodType;
    static IntPtr s_device;
    // GType 注册不可撤销。初始化中断后保留原始失败，避免下一个标签页重复注册同名类型。
    static readonly Lazy<IntPtr> s_display = new(CreateDisplay);

    internal static bool IsBoundToOtherThread()
    {
        lock (s_gate) return s_thread != 0 && s_thread != Environment.CurrentManagedThreadId;
    }

    internal static void Initialize(WaylandWindow window)
    {
        if (!window.HostPlatform.Dispatcher.CheckAccess() || window.IsClosed)
            throw new WebViewInitializationException(WebViewFailureReason.NativeHostUnsupported,
                "Create the WPE view on the owning Wayland window thread.");
        if (window.HostPlatform.Subcompositor == IntPtr.Zero)
            throw new WebViewInitializationException(WebViewFailureReason.NativeHostUnsupported,
                "WPE embedding requires wl_subcompositor.");

        lock (s_gate)
        {
            // WebKit 的默认上下文、GType 与设备都具有进程生命周期，不能从第二条 UI 线程访问。
            if (s_thread != 0 && s_thread != Environment.CurrentManagedThreadId)
                throw new WebViewInitializationException(WebViewFailureReason.NativeHostUnsupported,
                    "WPE WebKit views must share the WebKit UI thread.");
            s_thread = Environment.CurrentManagedThreadId;
            window.HostPlatform.EnableGlibDispatch();
            _ = s_display.Value;
        }
    }

    static IntPtr CreateDisplay()
    {
        g_type_query(g_object_get_type(), out var parent);
        s_parentSize = parent.ClassSize;
        s_viewType = Register(wpe_view_get_type(), "AwAUIWpeView"u8, &InitView, sizeof(ViewClass));
        s_inputMethodType = Register(wpe_input_method_context_get_type(), "AwAUIWpeInputMethod"u8,
            &InitInputMethod, sizeof(WpeInputMethod.InputMethodClass));
        nuint displayType = Register(wpe_display_get_type(), "AwAUIWpeDisplay"u8, &InitDisplay, sizeof(DisplayClass));
        if (SupportsWpeScreenTiming) InitializeScreens();
        s_device = wpe_display_headless_new();
        if (s_device == IntPtr.Zero || wpe_display_connect(s_device, IntPtr.Zero) == 0)
            throw new WebViewInitializationException(WebViewFailureReason.InternalError, "WPE device initialization failed.");
        IntPtr display = g_object_new_with_properties(displayType, 0, null, null);
        if (display == IntPtr.Zero || wpe_display_connect(display, IntPtr.Zero) == 0)
        {
            if (display != IntPtr.Zero) g_object_unref(display);
            throw new WebViewInitializationException(WebViewFailureReason.InternalError, "WPE display initialization failed.");
        }
        wpe_display_set_primary(display);
        wpe_display_set_available_input_devices(display, 1 | 2 | 4); // mouse, keyboard, touch
        return display;
    }

    internal static IntPtr Clipboard => wpe_display_get_clipboard(s_display.Value);

    internal static IntPtr CreateWebView(bool incognito)
    {
        if (!incognito) return NewWithDisplay(webkit_web_view_get_type(), s_display.Value);
        IntPtr session = webkit_network_session_new_ephemeral();
        if (session == IntPtr.Zero)
            throw new WebViewInitializationException(WebViewFailureReason.InternalError, "WPE could not create a private session.");
        try { return NewWithDisplay(webkit_web_view_get_type(), s_display.Value, session); }
        finally { g_object_unref(session); }
    }

    internal static void Attach(IntPtr view, WpeView host) => s_views.Add(view, host);
    internal static void Detach(IntPtr view) => s_views.Remove(view);

    static IntPtr NewWithDisplay(nuint type, IntPtr display, IntPtr session = default)
    {
        // g_object_new 为可变参数函数，改用具有固定 ABI 的版本。
        fixed (byte* displayName = "display"u8, sessionName = "network-session"u8)
        {
            byte** names = stackalloc byte*[2] { displayName, sessionName };
            GValue* values = stackalloc GValue[2] { default, default };
            g_value_init(values, wpe_display_get_type());
            g_value_set_object(values, display);
            if (session != IntPtr.Zero)
            {
                g_value_init(values + 1, webkit_network_session_get_type());
                g_value_set_object(values + 1, session);
            }
            IntPtr instance = g_object_new_with_properties(type, session != IntPtr.Zero ? 2u : 1u, names, values);
            if (session != IntPtr.Zero) g_value_unset(values + 1);
            g_value_unset(values);
            return instance;
        }
    }

    static nuint Register(nuint parent, ReadOnlySpan<byte> name, delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> init, int required)
    {
        g_type_query(parent, out var info);
        if (s_parentSize == 0 || info.ClassSize < s_parentSize + required || info.InstanceSize == 0)
            throw new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed, "Incompatible WPEPlatform class layout.");
        fixed (byte* typeName = name)
        {
            nuint type = g_type_register_static_simple(parent, typeName, info.ClassSize, init, info.InstanceSize, IntPtr.Zero, 0);
            if (type == 0)
                throw new WebViewInitializationException(WebViewFailureReason.InternalError, "Could not register WPEPlatform type.");
            return type;
        }
    }

    // WPEDisplay.h / WPEView.h 的公开虚函数表。跳过 GObjectClass 的运行时大小，无需假定 GLib 私有布局。
    [StructLayout(LayoutKind.Sequential)]
    struct DisplayClass
    {
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> Connect;
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr> CreateView;
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> GetEglDisplay;
        public IntPtr GetKeymap, GetClipboard, GetPreferredBufferFormats;
        public delegate* unmanaged[Cdecl]<IntPtr, uint> GetScreenCount;
        public delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr> GetScreen;
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr> GetDrmDevice;
        public IntPtr UseExplicitSync;
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> CreateInputMethodContext;
        public delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr> CreateToplevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ViewClass
    {
        public IntPtr BuffersChanged;
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, Rectangle*, uint, IntPtr, int> RenderBuffer;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void InitDisplay(IntPtr type, IntPtr data)
    {
        var table = (DisplayClass*)((byte*)type + s_parentSize);
        table->GetScreenCount = &GetScreenCount;
        table->GetScreen = &GetScreen;
        table->Connect = &Connect;
        table->CreateView = &CreateView;
        table->CreateToplevel = &CreateToplevel;
        table->GetEglDisplay = &GetEglDisplay;
        table->GetDrmDevice = &GetDrmDevice;
        table->CreateInputMethodContext = &CreateInputMethodContext;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void InitView(IntPtr type, IntPtr data) => ((ViewClass*)((byte*)type + s_parentSize))->RenderBuffer = &RenderBuffer;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int Connect(IntPtr display, IntPtr error) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void InitInputMethod(IntPtr type, IntPtr data) =>
        WpeInputMethod.Initialize((WpeInputMethod.InputMethodClass*)((byte*)type + s_parentSize));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr CreateInputMethodContext(IntPtr display, IntPtr view)
    {
        fixed (byte* property = "view"u8)
        {
            byte* name = property;
            GValue value = default;
            g_value_init(&value, wpe_view_get_type());
            g_value_set_object(&value, view);
            IntPtr context = g_object_new_with_properties(s_inputMethodType, 1, &name, &value);
            g_value_unset(&value);
            return context;
        }
    }

    internal static WpeInputMethod? FindInputMethod(IntPtr context) =>
        s_views.TryGetValue(wpe_input_method_context_get_view(context), out var host) ? host.InputMethod : null;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr CreateView(IntPtr display) => NewWithDisplay(s_viewType, display);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr CreateToplevel(IntPtr display, uint count)
    {
        if (s_topType == 0) return NewWithDisplay(wpe_toplevel_headless_get_type(), display);
        IntPtr top = NewWithDisplay(s_topType, display);
        if (top != IntPtr.Zero) wpe_toplevel_state_changed(top, 4); // WPE_TOPLEVEL_STATE_ACTIVE
        return top;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr GetEglDisplay(IntPtr display, IntPtr error) => wpe_display_get_egl_display(s_device, error);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static IntPtr GetDrmDevice(IntPtr display) => wpe_display_get_drm_device(s_device);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int RenderBuffer(IntPtr view, IntPtr buffer, Rectangle* damage, uint count, IntPtr error)
    {
        try
        {
            if (s_views.TryGetValue(view, out var host) && host.Render(buffer, damage, count)) return 1;
        }
        catch (Exception ex)
        {
            WpeView.LogFailure(ex.Message);
        }
        // 未挂接、已隐藏或导入失败的帧也需完成握手，防止网页进程一直等待。
        wpe_view_buffer_released(view, buffer);
        wpe_view_buffer_rendered(view, buffer);
        return 1;
    }
}
