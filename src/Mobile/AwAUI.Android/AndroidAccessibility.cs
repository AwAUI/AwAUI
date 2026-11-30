using System;
using System.Collections.Generic;
using Android.OS;
using Android.Views;
using Android.Views.Accessibility;
using AwAUI.Platform;
using AccessibilityAction = Android.Views.Accessibility.Action;
using AndroidRect = Android.Graphics.Rect;

namespace AwAUI.Android;

/// <summary>
/// Android 无障碍桥骨架（<see cref="AccessibilityBridge"/>）：维护快照与字符串 ID 到虚拟视图 ID 的双向映射。
/// </summary>
public sealed class AndroidAccessibilityBridge : AccessibilityBridge
{
    readonly Dictionary<string, int> _idToVirtual = new(StringComparer.Ordinal);
    readonly Dictionary<int, string> _virtualToId = new();
    int _nextVirtualId = 1;
    AccessibilitySnapshot? _snapshot;

    internal AccessibilitySnapshot? Snapshot => _snapshot;

    public override void Update(AccessibilitySnapshot snapshot)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        for (int i = 0; i < snapshot.Nodes.Count; i++)
            GetOrCreateVirtualId(snapshot.Nodes[i].Id);
    }

    internal int GetOrCreateVirtualId(string nodeId)
    {
        if (_idToVirtual.TryGetValue(nodeId, out int id)) return id;
        id = _nextVirtualId++;
        _idToVirtual[nodeId] = id;
        _virtualToId[id] = nodeId;
        return id;
    }

    internal bool TryGetNodeId(int virtualViewId, out string? nodeId) =>
        _virtualToId.TryGetValue(virtualViewId, out nodeId);

    internal bool RaiseAction(string nodeId, AccessibilityActionKind action, string? value = null) =>
        RaiseActionRequested(new AccessibilityActionRequest(nodeId, action, value));
}

/// <summary>把 <see cref="AndroidAccessibilityBridge"/> 暴露给 Android TalkBack 的 <see cref="AccessibilityNodeProvider"/>。</summary>
internal sealed class AwAUIAccessibilityNodeProvider : AccessibilityNodeProvider
{
    readonly View _host;
    readonly AndroidAccessibilityBridge _bridge;

    public AwAUIAccessibilityNodeProvider(View host, AndroidAccessibilityBridge bridge)
    {
        _host = host;
        _bridge = bridge;
    }

    public override AccessibilityNodeInfo? CreateAccessibilityNodeInfo(int virtualViewId)
    {
        var snapshot = _bridge.Snapshot ?? _bridge.SnapshotFactory?.Invoke();
        if (snapshot is null) return null;

        if (virtualViewId == HostViewId)
        {
#pragma warning disable CA1422 // Obtain() 在部分 API 级别标记为过时，兼容性保留
            var rootInfo = AccessibilityNodeInfo.Obtain(_host);
#pragma warning restore CA1422
            if (rootInfo is null) return null;
            if (snapshot.RootId is not null)
                rootInfo.AddChild(_host, _bridge.GetOrCreateVirtualId(snapshot.RootId));
            return rootInfo;
        }

        if (!_bridge.TryGetNodeId(virtualViewId, out var nodeId) || nodeId is null)
            return null;
        var node = snapshot.Find(nodeId);
        if (node is null) return null;

#pragma warning disable CA1422
        var info = AccessibilityNodeInfo.Obtain(_host, virtualViewId);
#pragma warning restore CA1422
        if (info is null) return null;

        info.PackageName = _host.Context?.PackageName;
        info.ContentDescription = node.Name ?? node.Description;
        info.Text = node.Value;
        double scale = AndroidInputMapping.NormalizeScale(_host.Resources?.DisplayMetrics?.Density ?? 1.0);
        var bounds = new AndroidRect(
            (int)Math.Floor(node.Bounds.X * scale),
            (int)Math.Floor(node.Bounds.Y * scale),
            (int)Math.Ceiling(node.Bounds.Right * scale),
            (int)Math.Ceiling(node.Bounds.Bottom * scale));
#pragma warning disable CA1422
        info.SetBoundsInParent(bounds);
#pragma warning restore CA1422

        for (int i = 0; i < node.ChildIds.Count; i++)
            info.AddChild(_host, _bridge.GetOrCreateVirtualId(node.ChildIds[i]));

        return info;
    }

    public override bool PerformAction(int virtualViewId, AccessibilityAction action, Bundle? arguments)
    {
        if (!_bridge.TryGetNodeId(virtualViewId, out var nodeId) || nodeId is null)
            return false;

        return action switch
        {
            AccessibilityAction.Click => _bridge.RaiseAction(nodeId, AccessibilityActionKind.Invoke),
            AccessibilityAction.Focus or AccessibilityAction.AccessibilityFocus => _bridge.RaiseAction(nodeId, AccessibilityActionKind.Focus),
            AccessibilityAction.ScrollForward => _bridge.RaiseAction(nodeId, AccessibilityActionKind.Increment),
            AccessibilityAction.ScrollBackward => _bridge.RaiseAction(nodeId, AccessibilityActionKind.Decrement),
            _ => false,
        };
    }
}
