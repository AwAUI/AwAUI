using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.MacOS.Interop;
using static AwAUI.MacOS.Interop.ObjC;

namespace AwAUI.MacOS;

/// <summary>
/// macOS 系统分享（<c>NSSharingServicePicker</c>）：文本、链接与文件作为分享项，弹出位置在当前 key 窗口（没有时依次为主窗口、最前面的可见窗口）
/// 内容区顶部中央。返回 true 表示面板已弹出；用户之后选了哪个服务不回报（与 iOS / Android 的行为一致）。
/// </summary>
internal sealed unsafe class MacShareService : IShareService
{
    const ulong MinYEdge = 1; // NSRectEdgeMinY：在锚点矩形下方弹出（翻转坐标系的视图里也朝内容区）

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void SendShowRelative(IntPtr self, IntPtr sel, NSRect rect, IntPtr view, ulong edge);

    readonly MacPlatform _platform;
    IntPtr _picker; // 弹出期间保持引用；下次分享时释放上一个

    public MacShareService(MacPlatform platform) => _platform = platform;

    public Task<bool> ShareAsync(ShareRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.IsEmpty) return Task.FromResult(false);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Show()
        {
            try { tcs.TrySetResult(ShowPicker(request)); }
            catch (Exception e) when (e is not OutOfMemoryException) { tcs.TrySetException(e); }
        }
        if (_platform.Dispatcher.CheckAccess()) Show();
        else _platform.Dispatcher.Post(Show);
        return tcs.Task;
    }

    /// <summary>把请求展开为分享项（顺序：文本、链接、文件）；测试与平台代码共用。</summary>
    internal static List<(string Kind, string Value)> Items(ShareRequest request)
    {
        var items = new List<(string, string)>(2 + request.Files.Count);
        string? text = request.Text;
        if (!string.IsNullOrEmpty(request.Title) && !string.IsNullOrEmpty(text) && !text.StartsWith(request.Title, StringComparison.Ordinal))
            text = request.Title + "\n" + text;
        if (!string.IsNullOrEmpty(text)) items.Add(("text", text));
        if (request.Uri is { } uri) items.Add(uri.IsFile ? ("file", uri.LocalPath) : ("url", uri.AbsoluteUri));
        foreach (var file in request.Files)
            if (file?.Path is { Length: > 0 } path) items.Add(("file", path));
        return items;
    }

    static IntPtr FirstVisibleWindow(IntPtr app)
    {
        var windows = Send(app, Sel("orderedWindows"));
        ulong count = windows == IntPtr.Zero ? 0 : SendULong(windows, Sel("count"));
        for (ulong i = 0; i < count; i++)
        {
            var w = Send(windows, Sel("objectAtIndex:"), (long)i);
            if (w != IntPtr.Zero && SendByte(w, Sel("isVisible")) != 0 && Send(w, Sel("contentView")) != IntPtr.Zero) return w;
        }
        return IntPtr.Zero;
    }

    bool ShowPicker(ShareRequest request)
    {
        var app = Send(Class("NSApplication"), Sel("sharedApplication"));
        var window = Send(app, Sel("keyWindow"));
        if (window == IntPtr.Zero) window = Send(app, Sel("mainWindow"));
        if (window == IntPtr.Zero) window = FirstVisibleWindow(app); // 应用未激活时没有 key / main 窗口
        if (window == IntPtr.Zero) return false;
        var view = Send(window, Sel("contentView"));
        if (view == IntPtr.Zero) return false;

        var pool = objc_autoreleasePoolPush();
        try
        {
            var entries = Items(request);
            var objects = new IntPtr[entries.Count];
            int count = 0;
            foreach (var (kind, value) in entries)
            {
                IntPtr item = kind switch
                {
                    "text" => NewAutoreleasedString(value),
                    "url" => Send(Class("NSURL"), Sel("URLWithString:"), NewAutoreleasedString(value)),
                    _ => Send(Class("NSURL"), Sel("fileURLWithPath:"), NewAutoreleasedString(value)),
                };
                if (item != IntPtr.Zero) objects[count++] = item;
            }
            if (count == 0) return false;
            IntPtr array;
            fixed (IntPtr* p = objects) array = Send(Class("NSArray"), Sel("arrayWithObjects:count:"), (IntPtr)p, (long)count);

            var picker = Send(Send(Class("NSSharingServicePicker"), Sel("alloc")), Sel("initWithItems:"), array);
            if (picker == IntPtr.Zero) return false;
            if (_picker != IntPtr.Zero) Release(_picker);
            _picker = picker;

            var bounds = SendRect(view, Sel("bounds"));
            bool flipped = SendByte(view, Sel("isFlipped")) != 0;
            double top = flipped ? bounds.Origin.Y : bounds.Origin.Y + bounds.Size.Height - 1;
            var anchor = new NSRect(bounds.Origin.X + bounds.Size.Width / 2, top, 1, 1);
            SendShowRelative(picker, Sel("showRelativeToRect:ofView:preferredEdge:"), anchor, view, MinYEdge);
            return true;
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }
}
