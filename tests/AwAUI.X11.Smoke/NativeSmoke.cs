using System;
using System.Runtime.InteropServices;

namespace AwAUI.X11.Smoke;

/// <summary>
/// 冒烟测试自己用的最薄 Xlib / XTest 绑定：模拟输入、卷起/缩放窗口，以及用独立连接读回像素。
/// 这些调用不经过 <see cref="AwAUI.X11.X11Platform"/>，因此读回验证的是服务器上真实的内容。
/// </summary>
internal static unsafe class NativeSmoke
{
    const string Xlib = "libX11.so.6";
    const string Xtst = "libXtst.so.6";

    public const ulong AllPlanes = ~0UL;
    public const int ZPixmap = 2;
    public const int RevertToParent = 2;
    public const int ClientMessage = 33;
    public const long SubstructureNotifyMask = 1L << 19;

    // LP64 的 XEvent 占 24 个 long。只读取 XClientMessageEvent 的消息类型和前三个数据项。
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    public struct ClientMessageEvent
    {
        [FieldOffset(40)] public ulong MessageType;
        [FieldOffset(48)] public int Format;
        [FieldOffset(56)] public long Action;
        [FieldOffset(64)] public ulong First;
        [FieldOffset(72)] public ulong Second;
    }

    [DllImport(Xlib)]
    public static extern IntPtr XOpenDisplay(string? name);

    [DllImport(Xlib)]
    public static extern int XCloseDisplay(IntPtr display);

    [DllImport(Xlib)]
    public static extern int XSync(IntPtr display, int discard);

    [DllImport(Xlib)]
    public static extern int XFlush(IntPtr display);

    [DllImport(Xlib)]
    public static extern ulong XDefaultRootWindow(IntPtr display);

    [DllImport(Xlib)]
    public static extern ulong XInternAtom(IntPtr display, string name, int onlyIfExists);

    [DllImport(Xlib)]
    public static extern int XSelectInput(IntPtr display, ulong window, long mask);

    [DllImport(Xlib)]
    public static extern int XCheckTypedWindowEvent(IntPtr display, ulong window, int type, out ClientMessageEvent xevent);

    [DllImport(Xlib)]
    public static extern IntPtr XGetImage(IntPtr display, ulong drawable, int x, int y, uint width, uint height, ulong planeMask, int format);

    [DllImport(Xlib)]
    public static extern ulong XGetPixel(IntPtr image, int x, int y);

    [DllImport(Xlib)]
    public static extern int XDestroyImage(IntPtr image);

    [DllImport(Xlib)]
    public static extern int XSetInputFocus(IntPtr display, ulong focus, int revertTo, ulong time);

    [DllImport(Xlib)]
    public static extern byte XKeysymToKeycode(IntPtr display, ulong keysym);

    [DllImport(Xlib)]
    public static extern int XResizeWindow(IntPtr display, ulong window, uint width, uint height);

    [DllImport(Xlib)]
    public static extern int XTranslateCoordinates(IntPtr display, ulong srcWindow, ulong destWindow,
        int srcX, int srcY, out int destX, out int destY, out ulong child);

    [DllImport(Xtst)]
    public static extern int XTestFakeMotionEvent(IntPtr display, int screen, int x, int y, ulong delay);

    [DllImport(Xtst)]
    public static extern int XTestFakeButtonEvent(IntPtr display, uint button, int isPress, ulong delay);

    [DllImport(Xtst)]
    public static extern int XTestFakeKeyEvent(IntPtr display, uint keycode, int isPress, ulong delay);
}
