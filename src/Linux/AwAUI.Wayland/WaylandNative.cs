using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AwAUI.Wayland;

/// <summary>
/// Pure C# P/Invoke bindings to <c>libwayland-client.so.0</c>, <c>libwayland-egl.so.1</c>,
/// <c>libxkbcommon.so.0</c>, and <c>libc.so.6</c>, plus Wayland wire protocol structs,
/// interface descriptors, and marshalling helpers. Zero third-party native binaries.
/// </summary>
internal static unsafe class WaylandNative
{
    public const string WaylandClientLib = "libwayland-client.so.0";
    public const string WaylandEglLib = "libwayland-egl.so.1";
    public const string XkbCommonLib = "libxkbcommon.so.0";
    public const string LibC = "libc.so.6";

    // ---------------------------------------------------------------- wl_display / wl_proxy

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern IntPtr wl_display_connect(byte* name);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern void wl_display_disconnect(IntPtr display);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern int wl_display_get_fd(IntPtr display);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern int wl_display_dispatch(IntPtr display);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern int wl_display_dispatch_pending(IntPtr display);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern int wl_display_prepare_read(IntPtr display);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern int wl_display_read_events(IntPtr display);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern void wl_display_cancel_read(IntPtr display);

    [DllImport(WaylandClientLib, ExactSpelling = true, SetLastError = true)]
    public static extern int wl_display_flush(IntPtr display);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern int wl_display_roundtrip(IntPtr display);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern int wl_display_get_error(IntPtr display);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern IntPtr wl_proxy_marshal_array_flags(
        IntPtr proxy,
        uint opcode,
        WlInterface* @interface,
        uint version,
        uint flags,
        WlArgument* args);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern int wl_proxy_add_listener(IntPtr proxy, IntPtr* implementation, IntPtr data);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern void wl_proxy_destroy(IntPtr proxy);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern uint wl_proxy_get_version(IntPtr proxy);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern uint wl_proxy_get_id(IntPtr proxy);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern void wl_proxy_set_user_data(IntPtr proxy, IntPtr userData);

    [DllImport(WaylandClientLib, ExactSpelling = true)]
    public static extern IntPtr wl_proxy_get_user_data(IntPtr proxy);

    public const uint WL_MARSHAL_FLAG_DESTROY = 1u << 0;

    // ---------------------------------------------------------------- wl_egl_window

    [DllImport(WaylandEglLib, ExactSpelling = true)]
    public static extern IntPtr wl_egl_window_create(IntPtr surface, int width, int height);

    [DllImport(WaylandEglLib, ExactSpelling = true)]
    public static extern void wl_egl_window_destroy(IntPtr eglWindow);

    [DllImport(WaylandEglLib, ExactSpelling = true)]
    public static extern void wl_egl_window_resize(IntPtr eglWindow, int width, int height, int dx, int dy);

    [DllImport(WaylandEglLib, ExactSpelling = true)]
    public static extern void wl_egl_window_get_attached_size(IntPtr eglWindow, int* width, int* height);

    // ---------------------------------------------------------------- libxkbcommon

    [DllImport(XkbCommonLib, ExactSpelling = true)]
    public static extern IntPtr xkb_context_new(uint flags);

    [DllImport(XkbCommonLib, ExactSpelling = true)]
    public static extern void xkb_context_unref(IntPtr context);

    [DllImport(XkbCommonLib, ExactSpelling = true)]
    public static extern IntPtr xkb_keymap_new_from_string(IntPtr context, byte* @string, uint format, uint flags);

    [DllImport(XkbCommonLib, ExactSpelling = true)]
    public static extern void xkb_keymap_unref(IntPtr keymap);

    [DllImport(XkbCommonLib, ExactSpelling = true)]
    public static extern uint xkb_keymap_mod_get_index(IntPtr keymap, byte* name);

    [DllImport(XkbCommonLib, ExactSpelling = true)]
    public static extern IntPtr xkb_state_new(IntPtr keymap);

    [DllImport(XkbCommonLib, ExactSpelling = true)]
    public static extern void xkb_state_unref(IntPtr state);

    [DllImport(XkbCommonLib, ExactSpelling = true)]
    public static extern uint xkb_state_update_mask(
        IntPtr state,
        uint depressedMods,
        uint latchedMods,
        uint lockedMods,
        uint depressedLayout,
        uint latchedLayout,
        uint lockedLayout);

    [DllImport(XkbCommonLib, ExactSpelling = true)]
    public static extern uint xkb_state_key_get_one_sym(IntPtr state, uint key);

    [DllImport(XkbCommonLib, ExactSpelling = true)]
    public static extern int xkb_state_key_get_utf8(IntPtr state, uint key, byte* buffer, UIntPtr size);

    [DllImport(XkbCommonLib, ExactSpelling = true)]
    public static extern int xkb_keymap_key_repeats(IntPtr keymap, uint key);

    public const uint XKB_KEYMAP_FORMAT_TEXT_V1 = 1;

    // ---------------------------------------------------------------- libc

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern int pipe2(int* fds, int flags);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern int poll(PollFd* fds, ulong nfds, int timeout);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern IntPtr read(int fd, void* buffer, UIntPtr count);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern IntPtr write(int fd, void* buffer, UIntPtr count);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern int close(int fd);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern int clock_gettime(int clockId, Timespec* ts);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern int memfd_create(byte* name, uint flags);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern int ftruncate(int fd, long length);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern IntPtr mmap(IntPtr addr, UIntPtr length, int prot, int flags, int fd, long offset);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern int munmap(IntPtr addr, UIntPtr length);

    [DllImport(LibC, ExactSpelling = true)]
    public static extern IntPtr dlopen(byte* filename, int flags);

    [DllImport(LibC, ExactSpelling = true)]
    public static extern int dlclose(IntPtr handle);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern int socket(int domain, int type, int protocol);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern int connect(int sockfd, byte* addr, uint addrlen);

    [DllImport(LibC, ExactSpelling = true, SetLastError = true)]
    public static extern int shutdown(int sockfd, int how);

    [DllImport(LibC, ExactSpelling = true)]
    public static extern uint getuid();

    public const int O_NONBLOCK = 0x800;
    public const int O_CLOEXEC = 0x80000;
    public const int AF_UNIX = 1;
    public const int SOCK_STREAM = 1;
    public const int SOCK_CLOEXEC = 0x80000;
    public const int SHUT_RDWR = 2;
    public const int EINTR = 4;
    public const int EAGAIN = 11;
    public const short POLLIN = 0x1;
    public const short POLLOUT = 0x4;
    public const short POLLERR = 0x8;
    public const short POLLHUP = 0x10;
    public const short POLLNVAL = 0x20;
    public const int CLOCK_MONOTONIC = 1;
    public const uint MFD_CLOEXEC = 0x0001;
    public const int PROT_READ = 0x1;
    public const int PROT_WRITE = 0x2;
    public const int MAP_SHARED = 0x01;
    public const int RTLD_LAZY = 0x00001;

    public static long MonotonicTicks()
    {
        Timespec ts;
        if (clock_gettime(CLOCK_MONOTONIC, &ts) != 0)
            return DateTime.UtcNow.Ticks;
        return ts.tv_sec * TimeSpan.TicksPerSecond + ts.tv_nsec / 100;
    }

    public static TimeSpan MonotonicTime() => TimeSpan.FromTicks(MonotonicTicks());

    public static bool CanLoadLibrary(string libraryName)
    {
        if (string.IsNullOrEmpty(libraryName)) return false;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(libraryName + "\0");
            fixed (byte* p = utf8)
            {
                IntPtr handle = dlopen(p, RTLD_LAZY);
                if (handle == IntPtr.Zero) return false;
                dlclose(handle);
                return true;
            }
        }
        return false;
    }

    // ---------------------------------------------------------------- Protocol constants

    public const uint WL_SHM_FORMAT_ARGB8888 = 0;
    public const uint WL_SHM_FORMAT_XRGB8888 = 1;

    public const uint WL_SEAT_CAPABILITY_POINTER = 1;
    public const uint WL_SEAT_CAPABILITY_KEYBOARD = 2;
    public const uint WL_SEAT_CAPABILITY_TOUCH = 4;

    public const uint WL_POINTER_BUTTON_STATE_RELEASED = 0;
    public const uint WL_POINTER_BUTTON_STATE_PRESSED = 1;

    public const uint WL_POINTER_AXIS_VERTICAL_SCROLL = 0;
    public const uint WL_POINTER_AXIS_HORIZONTAL_SCROLL = 1;

    public const uint WL_POINTER_AXIS_SOURCE_WHEEL = 0;
    public const uint WL_POINTER_AXIS_SOURCE_FINGER = 1;
    public const uint WL_POINTER_AXIS_SOURCE_CONTINUOUS = 2;
    public const uint WL_POINTER_AXIS_SOURCE_WHEEL_TILT = 3;

    public const uint WL_KEYBOARD_KEYMAP_FORMAT_NO_KEYMAP = 0;
    public const uint WL_KEYBOARD_KEYMAP_FORMAT_XKB_V1 = 1;

    public const uint WL_KEYBOARD_KEY_STATE_RELEASED = 0;
    public const uint WL_KEYBOARD_KEY_STATE_PRESSED = 1;

    public const uint XDG_TOPLEVEL_STATE_MAXIMIZED = 1;
    public const uint XDG_TOPLEVEL_STATE_FULLSCREEN = 2;
    public const uint XDG_TOPLEVEL_STATE_RESIZING = 3;
    public const uint XDG_TOPLEVEL_STATE_ACTIVATED = 4;

    public const uint ZXDG_TOPLEVEL_DECORATION_V1_MODE_CLIENT_SIDE = 1;
    public const uint ZXDG_TOPLEVEL_DECORATION_V1_MODE_SERVER_SIDE = 2;

    public const uint WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE = 0;
    public const uint WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY = 1;
    public const uint WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE = 2;
    public const uint WL_DATA_DEVICE_MANAGER_DND_ACTION_ASK = 4;

    // ---------------------------------------------------------------- Opcodes

    // wl_display
    public const uint WL_DISPLAY_SYNC = 0;
    public const uint WL_DISPLAY_GET_REGISTRY = 1;

    // wl_registry
    public const uint WL_REGISTRY_BIND = 0;

    // wl_compositor
    public const uint WL_COMPOSITOR_CREATE_SURFACE = 0;
    public const uint WL_COMPOSITOR_CREATE_REGION = 1;

    // wl_region
    public const uint WL_REGION_DESTROY = 0;
    public const uint WL_REGION_ADD = 1;
    public const uint WL_REGION_SUBTRACT = 2;

    // wl_subcompositor
    public const uint WL_SUBCOMPOSITOR_DESTROY = 0;
    public const uint WL_SUBCOMPOSITOR_GET_SUBSURFACE = 1;

    // wl_subsurface
    public const uint WL_SUBSURFACE_DESTROY = 0;
    public const uint WL_SUBSURFACE_SET_POSITION = 1;
    public const uint WL_SUBSURFACE_PLACE_ABOVE = 2;
    public const uint WL_SUBSURFACE_PLACE_BELOW = 3;
    public const uint WL_SUBSURFACE_SET_SYNC = 4;
    public const uint WL_SUBSURFACE_SET_DESYNC = 5;

    // wl_shm
    public const uint WL_SHM_CREATE_POOL = 0;

    // wl_shm_pool
    public const uint WL_SHM_POOL_CREATE_BUFFER = 0;
    public const uint WL_SHM_POOL_DESTROY = 1;
    public const uint WL_SHM_POOL_RESIZE = 2;

    // wl_buffer
    public const uint WL_BUFFER_DESTROY = 0;
    public const uint ZWP_LINUX_DMABUF_V1_DESTROY = 0;
    public const uint ZWP_LINUX_DMABUF_V1_CREATE_PARAMS = 1;
    public const uint ZWP_LINUX_BUFFER_PARAMS_V1_DESTROY = 0;
    public const uint ZWP_LINUX_BUFFER_PARAMS_V1_ADD = 1;
    public const uint ZWP_LINUX_BUFFER_PARAMS_V1_CREATE = 2;

    // wl_surface
    public const uint WL_SURFACE_DESTROY = 0;
    public const uint WL_SURFACE_ATTACH = 1;
    public const uint WL_SURFACE_DAMAGE = 2;
    public const uint WL_SURFACE_FRAME = 3;
    public const uint WL_SURFACE_SET_OPAQUE_REGION = 4;
    public const uint WL_SURFACE_SET_INPUT_REGION = 5;
    public const uint WL_SURFACE_COMMIT = 6;
    public const uint WL_SURFACE_SET_BUFFER_SCALE = 8;
    public const uint WL_SURFACE_DAMAGE_BUFFER = 9;

    // wl_seat
    public const uint WL_SEAT_GET_POINTER = 0;
    public const uint WL_SEAT_GET_KEYBOARD = 1;
    public const uint WL_SEAT_GET_TOUCH = 2;

    // wl_pointer
    public const uint WL_POINTER_SET_CURSOR = 0;
    public const uint WL_POINTER_RELEASE = 1;

    // wl_keyboard
    public const uint WL_KEYBOARD_RELEASE = 0;

    // wl_touch
    public const uint WL_TOUCH_RELEASE = 0;

    // wp_cursor_shape_manager_v1 / wp_cursor_shape_device_v1 (staging, protocol version 1)
    public const uint WP_CURSOR_SHAPE_MANAGER_V1_DESTROY = 0;
    public const uint WP_CURSOR_SHAPE_MANAGER_V1_GET_POINTER = 1;
    public const uint WP_CURSOR_SHAPE_DEVICE_V1_DESTROY = 0;
    public const uint WP_CURSOR_SHAPE_DEVICE_V1_SET_SHAPE = 1;

    // zwp_text_input_manager_v3 / zwp_text_input_v3 (protocol version 1)
    public const uint ZWP_TEXT_INPUT_MANAGER_V3_DESTROY = 0;
    public const uint ZWP_TEXT_INPUT_MANAGER_V3_GET_TEXT_INPUT = 1;
    public const uint ZWP_TEXT_INPUT_V3_DESTROY = 0;
    public const uint ZWP_TEXT_INPUT_V3_ENABLE = 1;
    public const uint ZWP_TEXT_INPUT_V3_DISABLE = 2;
    public const uint ZWP_TEXT_INPUT_V3_SET_SURROUNDING_TEXT = 3;
    public const uint ZWP_TEXT_INPUT_V3_SET_TEXT_CHANGE_CAUSE = 4;
    public const uint ZWP_TEXT_INPUT_V3_SET_CONTENT_TYPE = 5;
    public const uint ZWP_TEXT_INPUT_V3_SET_CURSOR_RECTANGLE = 6;
    public const uint ZWP_TEXT_INPUT_V3_COMMIT = 7;

    // wl_output
    public const uint WL_OUTPUT_RELEASE = 0;

    // wl_data_device_manager
    public const uint WL_DATA_DEVICE_MANAGER_CREATE_DATA_SOURCE = 0;
    public const uint WL_DATA_DEVICE_MANAGER_GET_DATA_DEVICE = 1;

    // wl_data_source
    public const uint WL_DATA_SOURCE_OFFER = 0;
    public const uint WL_DATA_SOURCE_DESTROY = 1;
    public const uint WL_DATA_SOURCE_SET_ACTIONS = 2;

    // wl_data_offer
    public const uint WL_DATA_OFFER_ACCEPT = 0;
    public const uint WL_DATA_OFFER_RECEIVE = 1;
    public const uint WL_DATA_OFFER_DESTROY = 2;
    public const uint WL_DATA_OFFER_FINISH = 3;
    public const uint WL_DATA_OFFER_SET_ACTIONS = 4;

    // wl_data_device
    public const uint WL_DATA_DEVICE_START_DRAG = 0;
    public const uint WL_DATA_DEVICE_SET_SELECTION = 1;
    public const uint WL_DATA_DEVICE_RELEASE = 2;

    // xdg_wm_base
    public const uint XDG_WM_BASE_DESTROY = 0;
    public const uint XDG_WM_BASE_GET_XDG_SURFACE = 2;
    public const uint XDG_WM_BASE_PONG = 3;

    // xdg_surface
    public const uint XDG_SURFACE_DESTROY = 0;
    public const uint XDG_SURFACE_GET_TOPLEVEL = 1;
    public const uint XDG_SURFACE_SET_WINDOW_GEOMETRY = 3;
    public const uint XDG_SURFACE_ACK_CONFIGURE = 4;

    // xdg_toplevel
    public const uint XDG_TOPLEVEL_DESTROY = 0;
    public const uint XDG_TOPLEVEL_SET_PARENT = 1;
    public const uint XDG_TOPLEVEL_SET_TITLE = 2;
    public const uint XDG_TOPLEVEL_SET_APP_ID = 3;
    public const uint XDG_TOPLEVEL_SHOW_WINDOW_MENU = 4;
    public const uint XDG_TOPLEVEL_MOVE = 5;
    public const uint XDG_TOPLEVEL_RESIZE = 6;
    public const uint XDG_TOPLEVEL_SET_MAX_SIZE = 7;
    public const uint XDG_TOPLEVEL_SET_MIN_SIZE = 8;
    public const uint XDG_TOPLEVEL_SET_MAXIMIZED = 9;
    public const uint XDG_TOPLEVEL_UNSET_MAXIMIZED = 10;
    public const uint XDG_TOPLEVEL_SET_FULLSCREEN = 11;
    public const uint XDG_TOPLEVEL_UNSET_FULLSCREEN = 12;
    public const uint XDG_TOPLEVEL_SET_MINIMIZED = 13;

    // zxdg_decoration_manager_v1
    public const uint ZXDG_DECORATION_MANAGER_V1_DESTROY = 0;
    public const uint ZXDG_DECORATION_MANAGER_V1_GET_TOPLEVEL_DECORATION = 1;

    // zxdg_toplevel_decoration_v1
    public const uint ZXDG_TOPLEVEL_DECORATION_V1_DESTROY = 0;
    public const uint ZXDG_TOPLEVEL_DECORATION_V1_SET_MODE = 1;

    // wp_fractional_scale_manager_v1
    public const uint WP_FRACTIONAL_SCALE_MANAGER_V1_DESTROY = 0;
    public const uint WP_FRACTIONAL_SCALE_MANAGER_V1_GET_FRACTIONAL_SCALE = 1;

    // wp_fractional_scale_v1
    public const uint WP_FRACTIONAL_SCALE_V1_DESTROY = 0;

    // wp_viewporter
    public const uint WP_VIEWPORTER_DESTROY = 0;
    public const uint WP_VIEWPORTER_GET_VIEWPORT = 1;

    // wp_viewport
    public const uint WP_VIEWPORT_DESTROY = 0;
    public const uint WP_VIEWPORT_SET_SOURCE = 1;
    public const uint WP_VIEWPORT_SET_DESTINATION = 2;

    // xdg-foreign-unstable-v2
    public const uint ZXDG_EXPORTER_V2_DESTROY = 0;
    public const uint ZXDG_EXPORTER_V2_EXPORT_TOPLEVEL = 1;
    public const uint ZXDG_EXPORTED_V2_DESTROY = 0;

    // xdg_activation_v1
    public const uint XDG_ACTIVATION_V1_DESTROY = 0;
    public const uint XDG_ACTIVATION_V1_GET_ACTIVATION_TOKEN = 1;
    public const uint XDG_ACTIVATION_V1_ACTIVATE = 2;

    // xdg_activation_token_v1
    public const uint XDG_ACTIVATION_TOKEN_V1_SET_SERIAL = 0;
    public const uint XDG_ACTIVATION_TOKEN_V1_SET_APP_ID = 1;
    public const uint XDG_ACTIVATION_TOKEN_V1_SET_SURFACE = 2;
    public const uint XDG_ACTIVATION_TOKEN_V1_COMMIT = 3;
    public const uint XDG_ACTIVATION_TOKEN_V1_DESTROY = 4;

    // zwp_pointer_gestures_v1 (protocol version 1..3)
    public const uint ZWP_POINTER_GESTURES_V1_GET_SWIPE_GESTURE = 0;
    public const uint ZWP_POINTER_GESTURES_V1_GET_PINCH_GESTURE = 1;
    public const uint ZWP_POINTER_GESTURES_V1_RELEASE = 2;
    public const uint ZWP_POINTER_GESTURES_V1_GET_HOLD_GESTURE = 3;

    // zwp_pointer_gesture_swipe_v1 / pinch_v1 / hold_v1
    public const uint ZWP_POINTER_GESTURE_DESTROY = 0;

    // ext_background_effect_manager_v1 / ext_background_effect_surface_v1 (wayland-protocols staging 2025)
    public const uint EXT_BACKGROUND_EFFECT_MANAGER_V1_DESTROY = 0;
    public const uint EXT_BACKGROUND_EFFECT_MANAGER_V1_GET_BACKGROUND_EFFECT = 1;
    public const uint EXT_BACKGROUND_EFFECT_SURFACE_V1_DESTROY = 0;
    public const uint EXT_BACKGROUND_EFFECT_SURFACE_V1_SET_BLUR_REGION = 1;

    // org_kde_kwin_blur_manager / org_kde_kwin_blur (KDE KWin fallback)
    public const uint ORG_KDE_KWIN_BLUR_MANAGER_CREATE = 0;
    public const uint ORG_KDE_KWIN_BLUR_MANAGER_UNSET = 1;
    public const uint ORG_KDE_KWIN_BLUR_COMMIT = 0;
    public const uint ORG_KDE_KWIN_BLUR_SET_REGION = 1;
    public const uint ORG_KDE_KWIN_BLUR_RELEASE = 2;

    // xdg_toplevel_icon_manager_v1 / xdg_toplevel_icon_v1
    public const uint XDG_TOPLEVEL_ICON_MANAGER_V1_DESTROY = 0;
    public const uint XDG_TOPLEVEL_ICON_MANAGER_V1_CREATE_ICON = 1;
    public const uint XDG_TOPLEVEL_ICON_MANAGER_V1_SET_ICON = 2;
    public const uint XDG_TOPLEVEL_ICON_V1_DESTROY = 0;
    public const uint XDG_TOPLEVEL_ICON_V1_SET_NAME = 1;
    public const uint XDG_TOPLEVEL_ICON_V1_ADD_BUFFER = 2;

    // wlr-layer-shell-unstable-v1 / xdg-output-unstable-v1
    public const uint ZWLR_LAYER_SHELL_V1_GET_LAYER_SURFACE = 0;
    public const uint ZWLR_LAYER_SHELL_V1_DESTROY = 1;
    public const uint ZWLR_LAYER_SURFACE_V1_SET_SIZE = 0;
    public const uint ZWLR_LAYER_SURFACE_V1_SET_ANCHOR = 1;
    public const uint ZWLR_LAYER_SURFACE_V1_SET_EXCLUSIVE_ZONE = 2;
    public const uint ZWLR_LAYER_SURFACE_V1_SET_MARGIN = 3;
    public const uint ZWLR_LAYER_SURFACE_V1_SET_KEYBOARD_INTERACTIVITY = 4;
    public const uint ZWLR_LAYER_SURFACE_V1_ACK_CONFIGURE = 6;
    public const uint ZWLR_LAYER_SURFACE_V1_DESTROY = 7;
    public const uint ZWLR_LAYER_SURFACE_V1_SET_LAYER = 8;
    public const uint ZXDG_OUTPUT_MANAGER_V1_DESTROY = 0;
    public const uint ZXDG_OUTPUT_MANAGER_V1_GET_XDG_OUTPUT = 1;
    public const uint ZXDG_OUTPUT_V1_DESTROY = 0;

    // ---------------------------------------------------------------- Marshal helpers

    public static IntPtr MarshalConstructor(IntPtr proxy, uint opcode, WlInterface* @interface, uint version)
    {
        WlArgument arg = default;
        return wl_proxy_marshal_array_flags(proxy, opcode, @interface, version, 0, &arg);
    }

    public static IntPtr MarshalConstructor(IntPtr proxy, uint opcode, WlInterface* @interface, uint version, params ReadOnlySpan<WlArgument> args)
    {
        fixed (WlArgument* p = args)
        {
            return wl_proxy_marshal_array_flags(proxy, opcode, @interface, version, 0, p);
        }
    }

    public static void MarshalVoid(IntPtr proxy, uint opcode, params ReadOnlySpan<WlArgument> args)
    {
        if (args.Length == 0)
        {
            wl_proxy_marshal_array_flags(proxy, opcode, null, wl_proxy_get_version(proxy), 0, null);
            return;
        }
        fixed (WlArgument* p = args)
        {
            wl_proxy_marshal_array_flags(proxy, opcode, null, wl_proxy_get_version(proxy), 0, p);
        }
    }

    public static void MarshalDestroy(IntPtr proxy, uint opcode)
    {
        if (proxy == IntPtr.Zero) return;
        wl_proxy_marshal_array_flags(proxy, opcode, null, wl_proxy_get_version(proxy), WL_MARSHAL_FLAG_DESTROY, null);
    }

    public static IntPtr RegistryBind(IntPtr registry, uint name, WlInterface* @interface, uint version)
    {
        var args = stackalloc WlArgument[4];
        args[0] = WlArgument.FromUint(name);
        args[1] = WlArgument.FromPointer((IntPtr)@interface->name);
        args[2] = WlArgument.FromUint(version);
        args[3] = default; // new_id placeholder
        return wl_proxy_marshal_array_flags(registry, WL_REGISTRY_BIND, @interface, version, 0, args);
    }

    public static double WlFixedToDouble(int wlFixed) => wlFixed / 256.0;

    public static int DoubleToWlFixed(double value) => (int)Math.Round(value * 256.0);

    public static string? PtrToStringUtf8(byte* ptr)
    {
        if (ptr == null) return null;
        int len = 0;
        while (ptr[len] != 0) len++;
        if (len == 0) return string.Empty;
        return Encoding.UTF8.GetString(ptr, len);
    }
}

[StructLayout(LayoutKind.Explicit, Size = 8)]
internal struct WlArgument
{
    [FieldOffset(0)] public int i;
    [FieldOffset(0)] public uint u;
    [FieldOffset(0)] public int f;
    [FieldOffset(0)] public IntPtr s;
    [FieldOffset(0)] public IntPtr o;
    [FieldOffset(0)] public uint n;
    [FieldOffset(0)] public IntPtr a;
    [FieldOffset(0)] public int h;

    public static WlArgument FromInt(int v) => new() { i = v };
    public static WlArgument FromUint(uint v) => new() { u = v };
    public static WlArgument FromFixed(int v) => new() { f = v };
    public static WlArgument FromPointer(IntPtr p) => new() { o = p };
    public static WlArgument FromFd(int fd) => new() { h = fd };
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlArray
{
    public UIntPtr size;
    public UIntPtr alloc;
    public IntPtr data;

    public readonly ReadOnlySpan<uint> AsUInt32Span()
    {
        if (data == IntPtr.Zero || size == UIntPtr.Zero) return ReadOnlySpan<uint>.Empty;
        int count = checked((int)((ulong)size / sizeof(uint)));
        return new ReadOnlySpan<uint>((void*)data, count);
    }
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlMessage
{
    public byte* name;
    public byte* signature;
    public WlInterface** types;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlInterface
{
    public byte* name;
    public int version;
    public int method_count;
    public WlMessage* methods;
    public int event_count;
    public WlMessage* events;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PollFd
{
    public int fd;
    public short events;
    public short revents;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Timespec
{
    public long tv_sec;
    public long tv_nsec;
}

/// <summary>
/// Unmanaged <c>wl_interface</c> descriptors for core Wayland, xdg-shell, decoration,
/// fractional-scale, and viewporter protocols. Allocated once in unmanaged memory.
/// </summary>
internal static unsafe class WlProtocols
{
    public static readonly WlInterface* WlRegistry;
    public static readonly WlInterface* WlCallback;
    public static readonly WlInterface* WlCompositor;
    public static readonly WlInterface* WlRegion;
    public static readonly WlInterface* WlSubcompositor;
    public static readonly WlInterface* WlSubsurface;
    public static readonly WlInterface* ZwpLinuxDmabufV1;
    public static readonly WlInterface* ZwpLinuxBufferParamsV1;
    public static readonly WlInterface* WlShmPool;
    public static readonly WlInterface* WlShm;
    public static readonly WlInterface* WlBuffer;
    public static readonly WlInterface* WlDataOffer;
    public static readonly WlInterface* WlDataSource;
    public static readonly WlInterface* WlDataDevice;
    public static readonly WlInterface* WlDataDeviceManager;
    public static readonly WlInterface* WlSurface;
    public static readonly WlInterface* WlSeat;
    public static readonly WlInterface* WlPointer;
    public static readonly WlInterface* WlKeyboard;
    public static readonly WlInterface* WlTouch;
    public static readonly WlInterface* WlOutput;
    public static readonly WlInterface* ZxdgOutputManagerV1;
    public static readonly WlInterface* ZxdgOutputV1;
    public static readonly WlInterface* ZwlrLayerShellV1;
    public static readonly WlInterface* ZwlrLayerSurfaceV1;
    public static readonly WlInterface* XdgWmBase;
    public static readonly WlInterface* XdgSurface;
    public static readonly WlInterface* XdgToplevel;
    public static readonly WlInterface* ZxdgDecorationManagerV1;
    public static readonly WlInterface* ZxdgToplevelDecorationV1;
    public static readonly WlInterface* WpFractionalScaleManagerV1;
    public static readonly WlInterface* WpFractionalScaleV1;
    public static readonly WlInterface* WpViewporter;
    public static readonly WlInterface* WpViewport;
    public static readonly WlInterface* WpCursorShapeManagerV1;
    public static readonly WlInterface* WpCursorShapeDeviceV1;
    public static readonly WlInterface* ZwpTextInputManagerV3;
    public static readonly WlInterface* ZwpTextInputV3;
    public static readonly WlInterface* ZxdgExporterV2;
    public static readonly WlInterface* ZxdgExportedV2;
    public static readonly WlInterface* XdgActivationV1;
    public static readonly WlInterface* XdgActivationTokenV1;
    public static readonly WlInterface* ZwpPointerGesturesV1;
    public static readonly WlInterface* ZwpPointerGestureSwipeV1;
    public static readonly WlInterface* ZwpPointerGesturePinchV1;
    public static readonly WlInterface* ZwpPointerGestureHoldV1;
    public static readonly WlInterface* ExtBackgroundEffectManagerV1;
    public static readonly WlInterface* ExtBackgroundEffectSurfaceV1;
    public static readonly WlInterface* OrgKdeKwinBlurManager;
    public static readonly WlInterface* OrgKdeKwinBlur;
    public static readonly WlInterface* XdgToplevelIconManagerV1;
    public static readonly WlInterface* XdgToplevelIconV1;

    static WlProtocols()
    {
        WlRegistry = AllocInterface("wl_registry", 1);
        WlCallback = AllocInterface("wl_callback", 1);
        WlCompositor = AllocInterface("wl_compositor", 6);
        WlRegion = AllocInterface("wl_region", 1);
        WlSubcompositor = AllocInterface("wl_subcompositor", 1);
        WlSubsurface = AllocInterface("wl_subsurface", 1);
        ZwpLinuxDmabufV1 = AllocInterface("zwp_linux_dmabuf_v1", 3);
        ZwpLinuxBufferParamsV1 = AllocInterface("zwp_linux_buffer_params_v1", 3);
        WlShmPool = AllocInterface("wl_shm_pool", 1);
        WlShm = AllocInterface("wl_shm", 1);
        WlBuffer = AllocInterface("wl_buffer", 1);
        WlDataOffer = AllocInterface("wl_data_offer", 3);
        WlDataSource = AllocInterface("wl_data_source", 3);
        WlDataDevice = AllocInterface("wl_data_device", 3);
        WlDataDeviceManager = AllocInterface("wl_data_device_manager", 3);
        WlSurface = AllocInterface("wl_surface", 6);
        WlSeat = AllocInterface("wl_seat", 7);
        WlPointer = AllocInterface("wl_pointer", 7);
        WlKeyboard = AllocInterface("wl_keyboard", 7);
        WlTouch = AllocInterface("wl_touch", 7);
        WlOutput = AllocInterface("wl_output", 4);
        ZxdgOutputManagerV1 = AllocInterface("zxdg_output_manager_v1", 3);
        ZxdgOutputV1 = AllocInterface("zxdg_output_v1", 3);
        ZwlrLayerShellV1 = AllocInterface("zwlr_layer_shell_v1", 4);
        ZwlrLayerSurfaceV1 = AllocInterface("zwlr_layer_surface_v1", 4);
        XdgWmBase = AllocInterface("xdg_wm_base", 5);
        XdgSurface = AllocInterface("xdg_surface", 5);
        XdgToplevel = AllocInterface("xdg_toplevel", 5);
        ZxdgDecorationManagerV1 = AllocInterface("zxdg_decoration_manager_v1", 1);
        ZxdgToplevelDecorationV1 = AllocInterface("zxdg_toplevel_decoration_v1", 1);
        WpFractionalScaleManagerV1 = AllocInterface("wp_fractional_scale_manager_v1", 1);
        WpFractionalScaleV1 = AllocInterface("wp_fractional_scale_v1", 1);
        WpViewporter = AllocInterface("wp_viewporter", 1);
        WpViewport = AllocInterface("wp_viewport", 1);
        WpCursorShapeManagerV1 = AllocInterface("wp_cursor_shape_manager_v1", 1);
        WpCursorShapeDeviceV1 = AllocInterface("wp_cursor_shape_device_v1", 1);
        ZwpTextInputManagerV3 = AllocInterface("zwp_text_input_manager_v3", 1);
        ZwpTextInputV3 = AllocInterface("zwp_text_input_v3", 1);
        ZxdgExporterV2 = AllocInterface("zxdg_exporter_v2", 1);
        ZxdgExportedV2 = AllocInterface("zxdg_exported_v2", 1);
        XdgActivationV1 = AllocInterface("xdg_activation_v1", 1);
        XdgActivationTokenV1 = AllocInterface("xdg_activation_token_v1", 1);
        ZwpPointerGesturesV1 = AllocInterface("zwp_pointer_gestures_v1", 3);
        ZwpPointerGestureSwipeV1 = AllocInterface("zwp_pointer_gesture_swipe_v1", 3);
        ZwpPointerGesturePinchV1 = AllocInterface("zwp_pointer_gesture_pinch_v1", 3);
        ZwpPointerGestureHoldV1 = AllocInterface("zwp_pointer_gesture_hold_v1", 3);
        ExtBackgroundEffectManagerV1 = AllocInterface("ext_background_effect_manager_v1", 1);
        ExtBackgroundEffectSurfaceV1 = AllocInterface("ext_background_effect_surface_v1", 1);
        OrgKdeKwinBlurManager = AllocInterface("org_kde_kwin_blur_manager", 1);
        OrgKdeKwinBlur = AllocInterface("org_kde_kwin_blur", 1);
        XdgToplevelIconManagerV1 = AllocInterface("xdg_toplevel_icon_manager_v1", 1);
        XdgToplevelIconV1 = AllocInterface("xdg_toplevel_icon_v1", 1);

        // Populate methods/events needed by libwayland-client for new_id & object signature verification.
        SetMethods(WlRegistry, ("bind", "usun", new[] { null, null, null, (WlInterface*)null }));
        SetEvents(WlRegistry, ("global", "usu", null), ("global_remove", "u", null));

        SetEvents(WlCallback, ("done", "u", null));

        SetMethods(WlCompositor, ("create_surface", "n", new[] { WlSurface }), ("create_region", "n", new[] { WlRegion }));
        SetMethods(WlRegion, ("destroy", "", null), ("add", "iiii", null), ("subtract", "iiii", null));
        SetMethods(WlSubcompositor,
            ("destroy", "", null),
            ("get_subsurface", "noo", new[] { WlSubsurface, WlSurface, WlSurface }));
        SetMethods(WlSubsurface,
            ("destroy", "", null),
            ("set_position", "ii", null),
            ("place_above", "o", new[] { WlSurface }),
            ("place_below", "o", new[] { WlSurface }),
            ("set_sync", "", null),
            ("set_desync", "", null));

        SetMethods(WlShm, ("create_pool", "nhi", new[] { WlShmPool, null, null }));
        SetEvents(WlShm, ("format", "u", null));

        SetMethods(WlShmPool,
            ("create_buffer", "niiiiu", new[] { WlBuffer, null, null, null, null, null }),
            ("destroy", "", null),
            ("resize", "i", null));

        SetMethods(ZwpLinuxDmabufV1,
            ("destroy", "", null),
            ("create_params", "n", new[] { ZwpLinuxBufferParamsV1 }));
        SetEvents(ZwpLinuxDmabufV1, ("format", "u", null), ("modifier", "3uuu", null));
        SetMethods(ZwpLinuxBufferParamsV1,
            ("destroy", "", null),
            ("add", "huuuuu", null),
            ("create", "iiuu", null),
            ("create_immed", "2niiuu", new[] { WlBuffer, null, null, null, null }));
        SetEvents(ZwpLinuxBufferParamsV1, ("created", "n", new[] { WlBuffer }), ("failed", "", null));

        SetMethods(WlBuffer, ("destroy", "", null));
        SetEvents(WlBuffer, ("release", "", null));

        SetMethods(WlSurface,
            ("destroy", "", null),
            ("attach", "?oii", new[] { WlBuffer, null, null }),
            ("damage", "iiii", null),
            ("frame", "n", new[] { WlCallback }),
            ("set_opaque_region", "?o", new[] { WlRegion }),
            ("set_input_region", "?o", new[] { WlRegion }),
            ("commit", "", null),
            ("set_buffer_transform", "i", null),
            ("set_buffer_scale", "i", null),
            ("damage_buffer", "iiii", null));
        SetEvents(WlSurface,
            ("enter", "o", new[] { WlOutput }),
            ("leave", "o", new[] { WlOutput }),
            ("preferred_buffer_scale", "i", null),
            ("preferred_buffer_transform", "u", null));

        SetMethods(WlSeat,
            ("get_pointer", "n", new[] { WlPointer }),
            ("get_keyboard", "n", new[] { WlKeyboard }),
            ("get_touch", "n", new[] { WlTouch }),
            ("release", "", null));
        SetEvents(WlSeat, ("capabilities", "u", null), ("name", "s", null));

        SetMethods(WlPointer,
            ("set_cursor", "u?oii", new[] { null, WlSurface, null, null }),
            ("release", "", null));
        SetEvents(WlPointer,
            ("enter", "uoff", new[] { null, WlSurface, null, null }),
            ("leave", "uo", new[] { null, WlSurface }),
            ("motion", "uff", null),
            ("button", "uuuu", null),
            ("axis", "uuf", null),
            ("frame", "", null),
            ("axis_source", "u", null),
            ("axis_stop", "uu", null),
            ("axis_discrete", "ui", null),
            ("axis_value120", "ui", null),
            ("axis_relative_direction", "uu", null));

        SetMethods(WlKeyboard, ("release", "", null));
        SetEvents(WlKeyboard,
            ("keymap", "uhu", null),
            ("enter", "uoa", new[] { null, WlSurface, null }),
            ("leave", "uo", new[] { null, WlSurface }),
            ("key", "uuuu", null),
            ("modifiers", "uuuuu", null),
            ("repeat_info", "ii", null));

        SetMethods(WlTouch, ("release", "", null));
        SetEvents(WlTouch,
            ("down", "uuoiff", new[] { null, null, WlSurface, null, null, null }),
            ("up", "uui", null),
            ("motion", "uiff", null),
            ("frame", "", null),
            ("cancel", "", null),
            ("shape", "iff", null),
            ("orientation", "if", null));

        SetMethods(WpCursorShapeManagerV1,
            ("destroy", "", null),
            ("get_pointer", "no", new[] { WpCursorShapeDeviceV1, WlPointer }),
            ("get_tablet_tool_v2", "no", new[] { WpCursorShapeDeviceV1, null }));
        SetMethods(WpCursorShapeDeviceV1,
            ("destroy", "", null),
            ("set_shape", "uu", null));

        SetMethods(ZwpTextInputManagerV3,
            ("destroy", "", null),
            ("get_text_input", "no", new[] { ZwpTextInputV3, WlSeat }));
        SetMethods(ZwpTextInputV3,
            ("destroy", "", null),
            ("enable", "", null),
            ("disable", "", null),
            ("set_surrounding_text", "sii", null),
            ("set_text_change_cause", "u", null),
            ("set_content_type", "uu", null),
            ("set_cursor_rectangle", "iiii", null),
            ("commit", "", null));
        SetEvents(ZwpTextInputV3,
            ("enter", "o", new[] { WlSurface }),
            ("leave", "o", new[] { WlSurface }),
            ("preedit_string", "?sii", null),
            ("commit_string", "?s", null),
            ("delete_surrounding_text", "uu", null),
            ("done", "u", null));

        SetMethods(ZxdgOutputManagerV1,
            ("destroy", "", null),
            ("get_xdg_output", "no", new[] { ZxdgOutputV1, WlOutput }));
        SetMethods(ZxdgOutputV1, ("destroy", "", null));
        SetEvents(ZxdgOutputV1,
            ("logical_position", "ii", null),
            ("logical_size", "ii", null),
            ("done", "", null),
            ("name", "2s", null),
            ("description", "2s", null));

        SetMethods(ZwlrLayerShellV1,
            ("get_layer_surface", "no?ous", new[] { ZwlrLayerSurfaceV1, WlSurface, WlOutput, null, null }),
            ("destroy", "3", null));
        SetMethods(ZwlrLayerSurfaceV1,
            ("set_size", "uu", null),
            ("set_anchor", "u", null),
            ("set_exclusive_zone", "i", null),
            ("set_margin", "iiii", null),
            ("set_keyboard_interactivity", "u", null),
            ("get_popup", "o", new[] { (WlInterface*)null }),
            ("ack_configure", "u", null),
            ("destroy", "", null),
            ("set_layer", "2u", null));
        SetEvents(ZwlrLayerSurfaceV1, ("configure", "uuu", null), ("closed", "", null));

        SetMethods(WlOutput, ("release", "", null));
        SetEvents(WlOutput,
            ("geometry", "iiiiissi", null),
            ("mode", "uiii", null),
            ("done", "", null),
            ("scale", "i", null),
            ("name", "s", null),
            ("description", "s", null));

        SetMethods(WlDataOffer,
            ("accept", "u?s", null),
            ("receive", "sh", null),
            ("destroy", "", null),
            ("finish", "", null),
            ("set_actions", "uu", null));
        SetEvents(WlDataOffer,
            ("offer", "s", null),
            ("source_actions", "u", null),
            ("action", "u", null));

        SetMethods(WlDataSource,
            ("offer", "s", null),
            ("destroy", "", null),
            ("set_actions", "u", null));
        SetEvents(WlDataSource,
            ("target", "?s", null),
            ("send", "sh", null),
            ("cancelled", "", null),
            ("dnd_drop_performed", "", null),
            ("dnd_finished", "", null),
            ("action", "u", null));

        SetMethods(WlDataDevice,
            ("start_drag", "?o?o?ou", new[] { WlDataSource, WlSurface, WlSurface, null }),
            ("set_selection", "?ou", new[] { WlDataSource, null }),
            ("release", "", null));
        SetEvents(WlDataDevice,
            ("data_offer", "n", new[] { WlDataOffer }),
            ("enter", "uoff?o", new[] { null, WlSurface, null, null, WlDataOffer }),
            ("leave", "", null),
            ("motion", "uff", null),
            ("drop", "", null),
            ("selection", "?o", new[] { WlDataOffer }));

        SetMethods(WlDataDeviceManager,
            ("create_data_source", "n", new[] { WlDataSource }),
            ("get_data_device", "no", new[] { WlDataDevice, WlSeat }));

        SetMethods(XdgWmBase,
            ("destroy", "", null),
            ("create_positioner", "n", new[] { (WlInterface*)null }),
            ("get_xdg_surface", "no", new[] { XdgSurface, WlSurface }),
            ("pong", "u", null));
        SetEvents(XdgWmBase, ("ping", "u", null));

        SetMethods(XdgSurface,
            ("destroy", "", null),
            ("get_toplevel", "n", new[] { XdgToplevel }),
            ("get_popup", "n?oo", null),
            ("set_window_geometry", "iiii", null),
            ("ack_configure", "u", null));
        SetEvents(XdgSurface, ("configure", "u", null));

        SetMethods(XdgToplevel,
            ("destroy", "", null),
            ("set_parent", "?o", new[] { XdgToplevel }),
            ("set_title", "s", null),
            ("set_app_id", "s", null),
            ("show_window_menu", "ouii", new[] { WlSeat, null, null, null }),
            ("move", "ou", new[] { WlSeat, null }),
            ("resize", "ouu", new[] { WlSeat, null, null }),
            ("set_max_size", "ii", null),
            ("set_min_size", "ii", null),
            ("set_maximized", "", null),
            ("unset_maximized", "", null),
            ("set_fullscreen", "?o", new[] { WlOutput }),
            ("unset_fullscreen", "", null),
            ("set_minimized", "", null));
        SetEvents(XdgToplevel,
            ("configure", "iia", null),
            ("close", "", null),
            ("configure_bounds", "ii", null),
            ("wm_capabilities", "a", null));

        SetMethods(ZxdgDecorationManagerV1,
            ("destroy", "", null),
            ("get_toplevel_decoration", "no", new[] { ZxdgToplevelDecorationV1, XdgToplevel }));
        SetMethods(ZxdgToplevelDecorationV1,
            ("destroy", "", null),
            ("set_mode", "u", null),
            ("unset_mode", "", null));
        SetEvents(ZxdgToplevelDecorationV1, ("configure", "u", null));

        SetMethods(WpFractionalScaleManagerV1,
            ("destroy", "", null),
            ("get_fractional_scale", "no", new[] { WpFractionalScaleV1, WlSurface }));
        SetMethods(WpFractionalScaleV1, ("destroy", "", null));
        SetEvents(WpFractionalScaleV1, ("preferred_scale", "u", null));

        SetMethods(WpViewporter,
            ("destroy", "", null),
            ("get_viewport", "no", new[] { WpViewport, WlSurface }));
        SetMethods(WpViewport,
            ("destroy", "", null),
            ("set_source", "ffff", null),
            ("set_destination", "ii", null));

        SetMethods(ZxdgExporterV2,
            ("destroy", "", null),
            ("export_toplevel", "no", new[] { ZxdgExportedV2, WlSurface }));
        SetMethods(ZxdgExportedV2, ("destroy", "", null));
        SetEvents(ZxdgExportedV2, ("handle", "s", null));

        SetMethods(XdgActivationV1,
            ("destroy", "", null),
            ("get_activation_token", "n", new[] { XdgActivationTokenV1 }),
            ("activate", "so", new[] { null, WlSurface }));

        SetMethods(ZwpPointerGesturesV1,
            ("get_swipe_gesture", "no", new[] { ZwpPointerGestureSwipeV1, WlPointer }),
            ("get_pinch_gesture", "no", new[] { ZwpPointerGesturePinchV1, WlPointer }),
            ("release", "", null),
            ("get_hold_gesture", "no", new[] { ZwpPointerGestureHoldV1, WlPointer }));

        SetMethods(ZwpPointerGestureSwipeV1, ("destroy", "", null));
        SetEvents(ZwpPointerGestureSwipeV1,
            ("begin", "uuou", new[] { null, null, WlSurface, null }),
            ("update", "uff", null),
            ("end", "uui", null));

        SetMethods(ZwpPointerGesturePinchV1, ("destroy", "", null));
        SetEvents(ZwpPointerGesturePinchV1,
            ("begin", "uuou", new[] { null, null, WlSurface, null }),
            ("update", "uffff", null),
            ("end", "uui", null));

        SetMethods(ZwpPointerGestureHoldV1, ("destroy", "", null));
        SetEvents(ZwpPointerGestureHoldV1,
            ("begin", "uuou", new[] { null, null, WlSurface, null }),
            ("end", "uui", null));

        SetMethods(ExtBackgroundEffectManagerV1,
            ("destroy", "", null),
            ("get_background_effect", "no", new[] { ExtBackgroundEffectSurfaceV1, WlSurface }));
        SetEvents(ExtBackgroundEffectManagerV1, ("capabilities", "u", null));
        SetMethods(ExtBackgroundEffectSurfaceV1,
            ("destroy", "", null),
            ("set_blur_region", "?o", new[] { WlRegion }));

        SetMethods(OrgKdeKwinBlurManager,
            ("create", "no", new[] { OrgKdeKwinBlur, WlSurface }),
            ("unset", "o", new[] { WlSurface }));
        SetMethods(OrgKdeKwinBlur,
            ("commit", "", null),
            ("set_region", "?o", new[] { WlRegion }),
            ("release", "", null));

        SetMethods(XdgToplevelIconManagerV1,
            ("destroy", "", null),
            ("create_icon", "n", new[] { XdgToplevelIconV1 }),
            ("set_icon", "o?o", new[] { XdgToplevel, XdgToplevelIconV1 }));
        SetEvents(XdgToplevelIconManagerV1, ("icon_size", "i", null), ("done", "", null));
        SetMethods(XdgToplevelIconV1,
            ("destroy", "", null),
            ("set_name", "s", null),
            ("add_buffer", "oi", new[] { WlBuffer, null }));
        SetMethods(XdgActivationTokenV1,
            ("set_serial", "uo", new[] { null, WlSeat }),
            ("set_app_id", "s", null),
            ("set_surface", "o", new[] { WlSurface }),
            ("commit", "", null),
            ("destroy", "", null));
        SetEvents(XdgActivationTokenV1, ("done", "s", null));
    }

    static WlInterface* AllocInterface(string name, int version)
    {
        var iface = (WlInterface*)Marshal.AllocHGlobal(sizeof(WlInterface));
        *iface = new WlInterface
        {
            name = AllocUtf8(name),
            version = version,
        };
        return iface;
    }

    static void SetMethods(WlInterface* iface, params (string name, string sig, WlInterface*[]? types)[] defs)
    {
        iface->method_count = defs.Length;
        iface->methods = AllocMessages(defs);
    }

    static void SetEvents(WlInterface* iface, params (string name, string sig, WlInterface*[]? types)[] defs)
    {
        iface->event_count = defs.Length;
        iface->events = AllocMessages(defs);
    }

    static WlMessage* AllocMessages((string name, string sig, WlInterface*[]? types)[] defs)
    {
        var msgs = (WlMessage*)Marshal.AllocHGlobal(sizeof(WlMessage) * defs.Length);
        for (int i = 0; i < defs.Length; i++)
        {
            WlInterface** typePtr = null;
            if (defs[i].types is { Length: > 0 } t)
            {
                typePtr = (WlInterface**)Marshal.AllocHGlobal(sizeof(IntPtr) * t.Length);
                for (int j = 0; j < t.Length; j++) typePtr[j] = t[j];
            }
            msgs[i] = new WlMessage
            {
                name = AllocUtf8(defs[i].name),
                signature = AllocUtf8(defs[i].sig),
                types = typePtr,
            };
        }
        return msgs;
    }

    static byte* AllocUtf8(string s)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(s);
        var ptr = (byte*)Marshal.AllocHGlobal(bytes.Length + 1);
        Marshal.Copy(bytes, 0, (IntPtr)ptr, bytes.Length);
        ptr[bytes.Length] = 0;
        return ptr;
    }
}
