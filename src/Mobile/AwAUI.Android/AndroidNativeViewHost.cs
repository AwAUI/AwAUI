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
        clipContainer.AddView(childView, new FrameLayout.LayoutParams(0, 0, GravityFlags.Top | GravityFlags.Left));
        _overlay.AddView(clipContainer, new FrameLayout.LayoutParams(0, 0, GravityFlags.Top | GravityFlags.Left));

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
    bool _lastVisible;
    int _lastClipLeft = int.MinValue;
    int _lastClipTop = int.MinValue;
    int _lastClipW = -1;
    int _lastClipH = -1;
    int _lastBoundsW = -1;
    int _lastBoundsH = -1;
    int _lastChildOffsetX = int.MinValue;
    int _lastChildOffsetY = int.MinValue;
    float _lastRadiusPx = -1f;
    int _lastZOrder = int.MinValue;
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
            if (_lastVisible)
            {
                _clipContainer.Visibility = ViewStates.Gone;
                _lastVisible = false;
            }
            return;
        }

        double scale = layout.RenderScale > 0 ? layout.RenderScale : 1.0;
        int clipLeft = (int)Math.Round(layout.ClipRect.Left * scale);
        int clipTop = (int)Math.Round(layout.ClipRect.Top * scale);
        int clipW = Math.Max(0, (int)Math.Round(layout.ClipRect.Right * scale) - clipLeft);
        int clipH = Math.Max(0, (int)Math.Round(layout.ClipRect.Bottom * scale) - clipTop);
        if (clipW <= 0 || clipH <= 0)
        {
            if (_lastVisible)
            {
                _clipContainer.Visibility = ViewStates.Gone;
                _lastVisible = false;
            }
            return;
        }

        int boundsLeft = (int)Math.Round(layout.Bounds.Left * scale);
        int boundsTop = (int)Math.Round(layout.Bounds.Top * scale);
        int boundsW = Math.Max(0, (int)Math.Round(layout.Bounds.Right * scale) - boundsLeft);
        int boundsH = Math.Max(0, (int)Math.Round(layout.Bounds.Bottom * scale) - boundsTop);

        // 仅在宽高变化时更新 LayoutParams 与 ClipBounds；滚动位移走硬件层 TranslationX/Y，避免触发 ViewGroup.requestLayout + measure + layout
        if (clipW != _lastClipW || clipH != _lastClipH)
        {
            _clipParams.Width = clipW;
            _clipParams.Height = clipH;
            _clipContainer.LayoutParameters = _clipParams;
            _clipBounds.Set(0, 0, clipW, clipH);
            _clipContainer.ClipBounds = _clipBounds;
            _lastClipW = clipW;
            _lastClipH = clipH;
        }

        if (clipLeft != _lastClipLeft)
        {
            _clipContainer.TranslationX = clipLeft;
            _lastClipLeft = clipLeft;
        }
        if (clipTop != _lastClipTop)
        {
            _clipContainer.TranslationY = clipTop;
            _lastClipTop = clipTop;
        }

        if (boundsW != _lastBoundsW || boundsH != _lastBoundsH)
        {
            _childParams.Width = boundsW;
            _childParams.Height = boundsH;
            _childView.LayoutParameters = _childParams;
            _lastBoundsW = boundsW;
            _lastBoundsH = boundsH;
        }

        int childOffsetX = boundsLeft - clipLeft;
        int childOffsetY = boundsTop - clipTop;
        if (childOffsetX != _lastChildOffsetX)
        {
            _childView.TranslationX = childOffsetX;
            _lastChildOffsetX = childOffsetX;
        }
        if (childOffsetY != _lastChildOffsetY)
        {
            _childView.TranslationY = childOffsetY;
            _lastChildOffsetY = childOffsetY;
        }

        var r = layout.ClipRadius;
        float maxR = MathF.Max(MathF.Max(r.TopLeft, r.TopRight), MathF.Max(r.BottomRight, r.BottomLeft));
        float radiusPx = MathF.Max(0f, (float)(maxR * scale));
        if (MathF.Abs(radiusPx - _lastRadiusPx) > 0.01f)
        {
            _outlineProvider.RadiusPx = radiusPx;
            _clipContainer.InvalidateOutline();
            _lastRadiusPx = radiusPx;
        }

        if (layout.ZOrder != _lastZOrder)
        {
            _clipContainer.SetZ(layout.ZOrder);
            _lastZOrder = layout.ZOrder;
        }

        if (!_lastVisible)
        {
            _clipContainer.Visibility = ViewStates.Visible;
            _lastVisible = true;
        }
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
        _childView.TranslationX = 0f;
        _childView.TranslationY = 0f;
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
