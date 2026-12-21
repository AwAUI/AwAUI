using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using AwAUI.Platform;
using CoreAnimation;
using CoreGraphics;
using UIKit;

namespace AwAUI.iOS;

/// <summary>托管侧 iOS <see cref="UIView"/> 句柄登记表（AOT/Trim 安全）。</summary>
public static class IosNativeViewRegistry
{
    static readonly ConcurrentDictionary<nint, UIView> s_views = new();
    static long s_nextId = 1;

    public static NativeViewHandle Register(UIView view, string? tag = null)
    {
        if (view is null) throw new ArgumentNullException(nameof(view));
        nint id = (nint)Interlocked.Increment(ref s_nextId);
        s_views[id] = view;
        return new NativeViewHandle(id, tag);
    }

    public static bool TryGet(NativeViewHandle handle, out UIView? view) =>
        s_views.TryGetValue(handle.Handle, out view);

    public static void Unregister(NativeViewHandle handle) =>
        s_views.TryRemove(handle.Handle, out _);
}

/// <summary>
/// iOS 窗口级原生子视图宿主管理器（design/31 §4.5）：
/// 将原生子视图嵌套在裁剪 <see cref="UIView"/> 中并叠放在 <see cref="IosWindow.View"/>（<c>CAMetalLayer</c> 之上），
/// 通过 <see cref="CATransaction"/> 同步帧内几何，避免旋转与滚动拉伸。
/// </summary>
internal sealed class IosNativeViewHostManager : NativeViewHostManager
{
    readonly UIView _rootView;
    readonly List<IosNativeViewSlot> _slots = new();
    bool _inTransaction;

    internal IosNativeViewHostManager(UIView rootView) => _rootView = rootView;

    public override NativeViewSlot Attach(NativeViewHandle handle)
    {
        if (!IosNativeViewRegistry.TryGet(handle, out var childView) || childView is null)
            throw new ArgumentException("NativeViewHandle is not registered in IosNativeViewRegistry.", nameof(handle));

        var clipContainer = new UIView(CGRect.Empty)
        {
            ClipsToBounds = true,
            Hidden = true,
            BackgroundColor = UIColor.Clear,
        };
        childView.RemoveFromSuperview();
        clipContainer.AddSubview(childView);
        _rootView.AddSubview(clipContainer);

        var slot = new IosNativeViewSlot(this, handle, clipContainer, childView, _rootView);
        _slots.Add(slot);
        return slot;
    }

    public override void BeginLayoutTransaction()
    {
        if (_inTransaction) return;
        _inTransaction = true;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
    }

    public override void EndLayoutTransaction()
    {
        if (!_inTransaction) return;
        _inTransaction = false;
        CATransaction.Commit();
    }

    internal void SyncZOrder()
    {
        if (_slots.Count <= 1) return;
        _slots.Sort(static (a, b) => a.ZOrder.CompareTo(b.ZOrder));
        for (int i = 0; i < _slots.Count; i++)
            _rootView.BringSubviewToFront(_slots[i].ClipContainer);
    }

    internal void Remove(IosNativeViewSlot slot) => _slots.Remove(slot);

    internal void DisposeAll()
    {
        for (int i = _slots.Count - 1; i >= 0; i--) _slots[i].Dispose();
        _slots.Clear();
    }
}

internal sealed class IosNativeViewSlot : NativeViewSlot
{
    readonly IosNativeViewHostManager _owner;
    readonly UIView _clipContainer;
    readonly UIView _childView;
    readonly UIView _rootView;
    int _zOrder;
    bool _lastVisible;
    bool _hasAppliedGeometry;
    CGRect _lastClip;
    CGRect _lastChildFrame;
    float _lastCornerRadius;
    bool _disposed;

    internal IosNativeViewSlot(
        IosNativeViewHostManager owner,
        NativeViewHandle handle,
        UIView clipContainer,
        UIView childView,
        UIView rootView)
    {
        _owner = owner;
        Handle = handle;
        _clipContainer = clipContainer;
        _childView = childView;
        _rootView = rootView;
    }

    public override NativeViewHandle Handle { get; }
    internal int ZOrder => _zOrder;
    internal UIView ClipContainer => _clipContainer;

    public override void UpdateLayout(in NativeViewLayout layout)
    {
        if (_disposed) return;
        if (!layout.IsVisible || layout.Bounds.IsEmpty || layout.ClipRect.IsEmpty)
        {
            if (_lastVisible)
            {
                _lastVisible = false;
                _clipContainer.Hidden = true;
            }
            return;
        }

        var clip = layout.ClipRect;
        var bounds = layout.Bounds;
        var nextClip = new CGRect(clip.X, clip.Y, clip.Width, clip.Height);
        var nextChildFrame = new CGRect(bounds.X - clip.X, bounds.Y - clip.Y, bounds.Width, bounds.Height);

        if (!_hasAppliedGeometry || _lastClip != nextClip)
        {
            _lastClip = nextClip;
            _clipContainer.Frame = nextClip;
        }
        if (!_hasAppliedGeometry || _lastChildFrame != nextChildFrame)
        {
            _lastChildFrame = nextChildFrame;
            _childView.Frame = nextChildFrame;
        }

        var r = layout.ClipRadius;
        float maxR = Math.Max(Math.Max(r.TopLeft, r.TopRight), Math.Max(r.BottomRight, r.BottomLeft));
        if (!_hasAppliedGeometry || _lastCornerRadius != maxR)
        {
            _lastCornerRadius = maxR;
            _clipContainer.Layer.CornerRadius = maxR;
        }
        _hasAppliedGeometry = true;

        if (_zOrder != layout.ZOrder)
        {
            _zOrder = layout.ZOrder;
            _clipContainer.Layer.ZPosition = layout.ZOrder;
            _owner.SyncZOrder();
        }
        if (!_lastVisible)
        {
            _lastVisible = true;
            _clipContainer.Hidden = false;
        }
    }

    public override void Focus()
    {
        if (!_disposed) _childView.BecomeFirstResponder();
    }

    public override void Blur()
    {
        if (!_disposed)
        {
            // WKWebView 内部编辑焦点在子视图 WKContentView 上，EndEditing(true) 才能可靠收起键盘并失焦
            _childView.EndEditing(true);
            _childView.ResignFirstResponder();
            _rootView.BecomeFirstResponder();
        }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.Remove(this);
        _childView.RemoveFromSuperview();
        _clipContainer.RemoveFromSuperview();
        _clipContainer.Dispose();
    }
}
