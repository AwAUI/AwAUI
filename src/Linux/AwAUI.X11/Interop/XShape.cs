using System;
using System.Runtime.InteropServices;
using AwAUI.Platform;

namespace AwAUI.X11.Interop;

/// <summary>X Shape 1.1 的输入形状。与窗口的可见区域相互独立，库或扩展缺失时不声明支持。</summary>
internal static unsafe class XShape
{
    const string Lib = "libXext.so.6";
    const int ShapeInput = 2, ShapeSet = 0, ShapeUnion = 1, Unsorted = 0;

    [StructLayout(LayoutKind.Sequential)]
    struct XRectangle
    {
        public short x, y;
        public ushort width, height;
    }

    [DllImport(Lib, ExactSpelling = true)]
    static extern int XShapeQueryExtension(IntPtr display, int* eventBase, int* errorBase);
    [DllImport(Lib, ExactSpelling = true)]
    static extern int XShapeQueryVersion(IntPtr display, int* major, int* minor);
    [DllImport(Lib, ExactSpelling = true)]
    static extern void XShapeCombineMask(IntPtr display, ulong window, int kind, int x, int y, ulong pixmap, int op);
    [DllImport(Lib, ExactSpelling = true)]
    static extern void XShapeCombineRectangles(IntPtr display, ulong window, int kind, int x, int y,
        XRectangle* rects, int count, int op, int ordering);

    public static bool SupportsInput(IntPtr display)
    {
        try
        {
            int events, errors, major, minor;
            return XShapeQueryExtension(display, &events, &errors) != 0
                && XShapeQueryVersion(display, &major, &minor) != 0
                && (major > 1 || (major == 1 && minor >= 1));
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    public static void SetInput(IntPtr display, ulong window, WindowInputRegion? region, double scale)
    {
        if (region is null)
        {
            XShapeCombineMask(display, window, ShapeInput, 0, 0, 0, ShapeSet);
            return;
        }

        const int capacity = 64;
        var rectangles = stackalloc XRectangle[capacity];
        int count = 0, operation = ShapeSet;
        foreach (var rect in region.Rectangles)
        {
            if (rect.IsEmpty) continue;
            int left = Math.Max(0, (int)Math.Floor(rect.Left * scale));
            int top = Math.Max(0, (int)Math.Floor(rect.Top * scale));
            int right = Math.Min(ushort.MaxValue, (int)Math.Ceiling(rect.Right * scale));
            int bottom = Math.Min(ushort.MaxValue, (int)Math.Ceiling(rect.Bottom * scale));
            if (left > short.MaxValue || top > short.MaxValue || right <= left || bottom <= top) continue;
            rectangles[count++] = new XRectangle
            {
                x = (short)left,
                y = (short)top,
                width = (ushort)(right - left),
                height = (ushort)(bottom - top),
            };
            if (count == capacity)
            {
                XShapeCombineRectangles(display, window, ShapeInput, 0, 0, rectangles, count, operation, Unsorted);
                count = 0;
                operation = ShapeUnion;
            }
        }
        // ShapeSet + 零个矩形表示整窗穿透，不能当成清除自定义形状。
        if (count > 0 || operation == ShapeSet)
            XShapeCombineRectangles(display, window, ShapeInput, 0, 0, rectangles, count, operation, Unsorted);
    }
}
