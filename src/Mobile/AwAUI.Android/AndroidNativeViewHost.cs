using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using AwAUI.Platform;
using AndroidRect = Android.Graphics.Rect;

namespace AwAUI.Android;

/// <summary>
/// 托管侧 Android <see cref="View"/> 句柄登记表（避免跨 <see cref="NativeViewHandle"/> 进行反射或 JNI 反解，100% AOT/Trim 安全）。
/// </summary>
public static class AndroidNativeViewRegistry
{
    static readonly ConcurrentDictionary<nint, View> s_views = new();
    static long s_nextId = 1;

    public static NativeViewHandle Register(View view, string? tag = null)
    {
        if (view is null) throw new ArgumentNullException(nameof(view));
        nint id = (nint)Interlocked.Increment(ref s_nextId);
        s_views[id] = view;
        return new NativeViewHandle(id, tag);
    }

    public static bool TryGet(NativeViewHandle handle, out View? view) =>
        s_views.TryGetValue(handle.Handle, out view);

    public static void Unregister(NativeViewHandle handle) =>
        s_views.TryRemove(handle.Handle, out _);
}

/// <summary>
/// Android 窗口级原生子视图宿主管理器（design/31 §4.4）：
/// 挂接在 <see cref="AndroidWindow"/> 的 <see cref="FrameLayout"/> 顶层叠加容器中，位于 <c>AwAUISurfaceView</c> 之上。
/// </summary>
internal sealed class AndroidNativeViewHostManager : NativeViewHostManager
{
    readonly Context _context;
    readonly FrameLayout _overlay;
    readonly View _surfaceView;
    readonly List<AndroidNativeViewSlot> _slots = new();

    internal AndroidNativeViewHostManager(Context context, FrameLayout overlay, View surfaceView)
    {
        _context = context;
        _overlay = overlay;
        _surfaceView = surfaceView;
    }

    public override NativeViewSlot Attach(NativeViewHandle handle)
    {
        if (!AndroidNativeViewRegistry.TryGet(handle, out var childView) || childView is null)
            throw new ArgumentException("NativeViewHandle is not registered in AndroidNativeViewRegistry.", nameof(handle));

        var clipContainer = new FrameLayout(_context)
        {
            Visibility = ViewStates.Gone,
            ClipToOutline = true,
        };
        clipContainer.SetClipChildren(true);
        clipContainer.SetClipToPadding(false);

        if (childView.Parent is ViewGroup oldParent) oldParent.RemoveView(childView);
        clipContainer.AddView(childView, new FrameLayout.LayoutParams(0, 0));
        _overlay.AddView(clipContainer, new FrameLayout.LayoutParams(0, 0));

        var slot = new AndroidNativeViewSlot(this, handle, clipContainer, childView, _surfaceView);
        _slots.Add(slot);
        return slot;
    }

    internal void Remove(AndroidNativeViewSlot slot, FrameLayout clipContainer)
    {
        _slots.Remove(slot);
        _overlay.RemoveView(clipContainer);
    }

    internal void DisposeAll()
    {
        for (int i = _slots.Count - 1; i >= 0; i--) _slots[i].Dispose();
        _slots.Clear();
    }
}

internal sealed class AndroidNativeViewSlot : NativeViewSlot
{
    readonly AndroidNativeViewHostManager _owner;
    readonly FrameLayout _clipContainer;
    readonly View _childView;
    readonly View _surfaceView;
    readonly RoundedOutlineProvider _outlineProvider = new();
    readonly FrameLayout.LayoutParams _clipParams = new(0, 0, GravityFlags.Top | GravityFlags.Left);
    readonly FrameLayout.LayoutParams _childParams = new(0, 0, GravityFlags.Top | GravityFlags.Left);
    readonly AndroidRect _clipBounds = new();
    bool _disposed;

    internal AndroidNativeViewSlot(
        AndroidNativeViewHostManager owner,
        NativeViewHandle handle,
        FrameLayout clipContainer,
        View childView,
        View surfaceView)
    {
        _owner = owner;
        Handle = handle;
        _clipContainer = clipContainer;
        _childView = childView;
        _surfaceView = surfaceView;
        _clipContainer.OutlineProvider = _outlineProvider;
    }

    public override NativeViewHandle Handle { get; }

    public override void UpdateLayout(in NativeViewLayout layout)
    {
        if (_disposed) return;
        if (!layout.IsVisible || layout.Bounds.IsEmpty || layout.ClipRect.IsEmpty)
        {
            _clipContainer.Visibility = ViewStates.Gone;
            return;
        }

        double scale = layout.RenderScale > 0 ? layout.RenderScale : 1.0;
        int clipLeft = (int)Math.Round(layout.ClipRect.Left * scale);
        int clipTop = (int)Math.Round(layout.ClipRect.Top * scale);
        int clipW = Math.Max(0, (int)Math.Round(layout.ClipRect.Right * scale) - clipLeft);
        int clipH = Math.Max(0, (int)Math.Round(layout.ClipRect.Bottom * scale) - clipTop);
        if (clipW <= 0 || clipH <= 0)
        {
            _clipContainer.Visibility = ViewStates.Gone;
            return;
        }

        int boundsLeft = (int)Math.Round(layout.Bounds.Left * scale);
        int boundsTop = (int)Math.Round(layout.Bounds.Top * scale);
        int boundsW = Math.Max(0, (int)Math.Round(layout.Bounds.Right * scale) - boundsLeft);
        int boundsH = Math.Max(0, (int)Math.Round(layout.Bounds.Bottom * scale) - boundsTop);

        // 显式使用 GravityFlags.Top | GravityFlags.Left 防止 RTL 语言环境下 LeftMargin 偏移错位，并复用 LayoutParams 避免每帧分配 JNI 句柄
        _clipParams.Width = clipW;
        _clipParams.Height = clipH;
        _clipParams.LeftMargin = clipLeft;
        _clipParams.TopMargin = clipTop;
        _clipContainer.LayoutParameters = _clipParams;
        _clipBounds.Set(0, 0, clipW, clipH);
        _clipContainer.ClipBounds = _clipBounds;

        _childParams.Width = boundsW;
        _childParams.Height = boundsH;
        _childParams.LeftMargin = boundsLeft - clipLeft;
        _childParams.TopMargin = boundsTop - clipTop;
        _childView.LayoutParameters = _childParams;

        var r = layout.ClipRadius;
        float maxR = Math.Max(Math.Max(r.TopLeft, r.TopRight), Math.Max(r.BottomRight, r.BottomLeft));
        _outlineProvider.RadiusPx = (float)(maxR * scale);
        _clipContainer.InvalidateOutline();
        _clipContainer.SetZ(layout.ZOrder);
        _clipContainer.Visibility = ViewStates.Visible;
    }

    public override void Focus()
    {
        if (!_disposed) _childView.RequestFocus();
    }

    public override void Blur()
    {
        if (!_disposed)
        {
            _childView.ClearFocus();
            _surfaceView.RequestFocus();
        }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _clipContainer.OutlineProvider = null;
        _clipContainer.RemoveView(_childView);
        _owner.Remove(this, _clipContainer);
        _clipBounds.Dispose();
        _clipParams.Dispose();
        _childParams.Dispose();
        _outlineProvider.Dispose();
        _clipContainer.Dispose();
    }

    sealed class RoundedOutlineProvider : ViewOutlineProvider
    {
        public float RadiusPx;

        public override void GetOutline(View? view, Outline? outline)
        {
            if (view is null || outline is null) return;
            outline.SetRoundRect(0, 0, view.Width, view.Height, RadiusPx);
        }
    }
}
