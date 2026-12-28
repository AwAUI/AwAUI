using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// 从窗口发起 OLE 拖动（design/04「拖放」）：用最小的 <c>IDataObject</c>（文本 / HTML / 文件 / URL / 自定义格式）与
/// <c>IDropSource</c> 调用 DoDragDrop，返回目标最终执行的效果。若调用方提供 <see cref="DragVisual"/>，
/// 通过 Shell <c>IDragSourceHelper::InitializeFromBitmap</c> 把自定义位图与光标锚点附着到系统拖动图标。
/// <para>
/// 平台未能完成这次拖动时（OLE 未初始化、DoDragDrop 返回失败 HRESULT、原生调用抛错）让任务出错，而不是返回 None：
/// 框架（<c>InputManager.StartDrag</c>）据此退回应用内拖放。返回 None 只表示一次真实拖动被用户取消 / 目标拒绝。
/// </para>
/// </summary>
internal sealed unsafe class Win32DragSource : DragSource
{
    static readonly Guid s_clsidDragDropHelper = new("4657278A-411B-11d2-839A-00C04FD918D0");
    static readonly Guid s_iidDragSourceHelper = new("DE5BF786-477A-11d2-839D-00C04FD918D0");

    readonly Win32Window _window;

    internal Win32DragSource(Win32Window window) => _window = window;

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects) =>
        StartDragAsync(data, allowedEffects, null);

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (_window.Platform.Dispatcher.CheckAccess()) return Task.FromResult(Run(data, allowedEffects, visual));
        // 正常路径是在指针事件处理中（UI 线程）调用；从其他线程调用时投递到 UI 线程再等待。
        var tcs = new TaskCompletionSource<DragDropEffects>(TaskCreationOptions.RunContinuationsAsynchronously);
        _window.Platform.Dispatcher.Post(() =>
        {
            try { tcs.TrySetResult(Run(data, allowedEffects, visual)); }
            catch (Exception e) { tcs.TrySetException(e); }
        });
        return tcs.Task;
    }

    DragDropEffects Run(DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual)
    {
        if (!_window.Platform.OleAvailable)
            throw new InvalidOperationException("OLE drag-and-drop is not initialized.");
        uint allowed = Win32DragDropLogic.ToOleEffects(allowedEffects);
        if (allowed == Win32OleConstants.DROPEFFECT_NONE) return DragDropEffects.None;

        using var dataObject = new Win32DragDataObject(data);
        if (visual?.Image is { Width: > 0, Height: > 0 } bmp)
            TryAttachDragVisual(dataObject.InterfacePointer, bmp, visual.Anchor);
        using var dropSource = new Win32DropSource();
        int hr = Ole32.DoDragDrop(dataObject.InterfacePointer, dropSource.InterfacePointer, allowed, out uint effect);
        if (hr < 0)
        {
            // 失败 HRESULT = 拖动没有正常结束（原生调用失败）。向上抛出，让框架退回应用内拖动。
            Marshal.ThrowExceptionForHR(hr);
        }
        return Win32DragDropLogic.ToEffects(effect) & allowedEffects;
    }

    static void TryAttachDragVisual(IntPtr dataObjectPtr, Bitmap bitmap, Point anchor)
    {
        if (dataObjectPtr == IntPtr.Zero) return;
        IntPtr hbmp = CreatePremultipliedBgraDib(bitmap);
        if (hbmp == IntPtr.Zero) return;

        Guid clsid = s_clsidDragDropHelper;
        Guid iid = s_iidDragSourceHelper;
        int hr = Ole32.CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out IntPtr helper);
        if (hr < 0 || helper == IntPtr.Zero)
        {
            Gdi32.DeleteObject(hbmp);
            return;
        }

        try
        {
            var shdi = new SHDRAGIMAGE
            {
                cx = bitmap.Width,
                cy = bitmap.Height,
                ptOffsetX = (int)Math.Round(anchor.X),
                ptOffsetY = (int)Math.Round(anchor.Y),
                hbmpDragImage = hbmp,
                crColorKey = 0xFFFFFFFFu,
            };

            IntPtr vtable = Marshal.ReadIntPtr(helper);
            IntPtr initFromBitmapPtr = Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size);
            var initFromBitmap = (delegate* unmanaged[Stdcall]<IntPtr, SHDRAGIMAGE*, IntPtr, int>)initFromBitmapPtr;
            int initHr = initFromBitmap(helper, &shdi, dataObjectPtr);
            // Per MSDN: IDragSourceHelper takes ownership of hbmpDragImage on success; caller frees it on failure.
            if (initHr < 0)
                Gdi32.DeleteObject(hbmp);
        }
        catch
        {
            Gdi32.DeleteObject(hbmp);
        }
        finally
        {
            IntPtr vtable = Marshal.ReadIntPtr(helper);
            IntPtr releasePtr = Marshal.ReadIntPtr(vtable, 2 * IntPtr.Size);
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)releasePtr;
            release(helper);
        }
    }

    static IntPtr CreatePremultipliedBgraDib(Bitmap bitmap)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        if (width <= 0 || height <= 0) return IntPtr.Zero;

        byte[] rgba;
        try { rgba = bitmap.ToRgbaUnpremultiplied(); }
        catch (Exception e) when (e is not OutOfMemoryException) { return IntPtr.Zero; }

        var info = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(BITMAPINFOHEADER),
                biWidth = width,
                biHeight = height, // bottom-up 32bpp DIB expected by Shell drag image helper
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB,
                biSizeImage = (uint)(width * height * 4),
            },
        };

        void* bits;
        IntPtr hbmp = Gdi32.CreateDIBSection(IntPtr.Zero, &info, DIB_RGB_COLORS, &bits, IntPtr.Zero, 0);
        if (hbmp == IntPtr.Zero || bits == null) return IntPtr.Zero;

        byte* dst = (byte*)bits;
        for (int row = 0; row < height; row++)
        {
            int srcRow = (height - 1 - row) * width * 4;
            for (int x = 0; x < width; x++)
            {
                int s = srcRow + x * 4;
                byte a = rgba[s + 3];
                *dst++ = (byte)((rgba[s + 2] * a + 127) / 255); // B (premultiplied)
                *dst++ = (byte)((rgba[s + 1] * a + 127) / 255); // G
                *dst++ = (byte)((rgba[s] * a + 127) / 255);     // R
                *dst++ = a;                                     // A
            }
        }
        return hbmp;
    }
}
