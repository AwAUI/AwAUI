using System;
using AwAUI.X11.Interop;

namespace AwAUI.X11;

/// <summary>在当前连接上创建 XDND 用到的原子（只能从平台线程调用）。</summary>
internal static class X11XdndAtoms
{
    public static XdndAtoms Create(IntPtr display)
    {
        return new XdndAtoms
        {
            Selection = Xlib.InternAtom(display, "XdndSelection"),
            Aware = Xlib.InternAtom(display, "XdndAware"),
            TypeList = Xlib.InternAtom(display, "XdndTypeList"),
            ActionList = Xlib.InternAtom(display, "XdndActionList"),
            Enter = Xlib.InternAtom(display, "XdndEnter"),
            Position = Xlib.InternAtom(display, "XdndPosition"),
            Leave = Xlib.InternAtom(display, "XdndLeave"),
            Drop = Xlib.InternAtom(display, "XdndDrop"),
            Status = Xlib.InternAtom(display, "XdndStatus"),
            Finished = Xlib.InternAtom(display, "XdndFinished"),
            ActionCopy = Xlib.InternAtom(display, "XdndActionCopy"),
            ActionMove = Xlib.InternAtom(display, "XdndActionMove"),
            ActionLink = Xlib.InternAtom(display, "XdndActionLink"),
            ActionAsk = Xlib.InternAtom(display, "XdndActionAsk"),
            UriList = Xlib.InternAtom(display, "text/uri-list"),
            Utf8String = Xlib.InternAtom(display, "UTF8_STRING"),
            TextPlain = Xlib.InternAtom(display, "text/plain"),
            TextPlainUtf8 = Xlib.InternAtom(display, "text/plain;charset=utf-8"),
            Text = Xlib.InternAtom(display, "TEXT"),
            String = Xlib.InternAtom(display, "STRING"),
            Html = Xlib.InternAtom(display, "text/html"),
            Incr = Xlib.InternAtom(display, "INCR"),
            Property = Xlib.InternAtom(display, "AWAUI_XDND_SELECTION"),
        };
    }
}
