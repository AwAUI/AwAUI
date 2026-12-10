using System;
using System.Collections.Generic;

namespace AwAUI.UI;

/// <summary>
/// 托管层父子窗口与嵌套模态协调器（design/35，D74）：
/// 校验所有权合法性（非空、非自身、已显示未关闭、无环路），按引用计数维护每个所有者的模态阻塞状态，
/// 并在托管输入屏障被点击或误激活时自动将栈顶活跃模态子窗置前。
/// </summary>
internal static class ModalStackCoordinator
{
    public static void ValidateOwnership(Window child, Window owner)
    {
        if (owner is null) throw new ArgumentNullException(nameof(owner));
        if (ReferenceEquals(child, owner))
            throw new InvalidOperationException("A window cannot be its own owner.");
        if (owner.IsClosed || !owner.IsShown || owner.Host is null)
            throw new InvalidOperationException("The owner window must be shown and open before displaying a child or modal window.");

        for (var current = owner; current is not null; current = current.Owner)
        {
            if (ReferenceEquals(current, child))
                throw new InvalidOperationException("Circular window ownership is not allowed.");
        }
    }

    public static void PushModal(Window owner, Window modal)
    {
        var stack = owner.ModalChildrenInternal;
        if (stack.Contains(modal)) return;
        stack.Add(modal);
        if (stack.Count == 1 && owner.Host is { } ownerHost && !owner.IsClosed)
        {
            ownerHost.IsModalBlocked = true;
            ownerHost.Window.SetModalBlocked(true);
        }
    }

    public static void PopModal(Window owner, Window modal, bool reactivateTarget)
    {
        var stack = owner.ModalChildrenInternal;
        if (!stack.Remove(modal)) return;

        if (stack.Count == 0)
        {
            if (owner.Host is { } ownerHost && !owner.IsClosed)
            {
                ownerHost.IsModalBlocked = false;
                ownerHost.Window.SetModalBlocked(false);
                if (reactivateTarget && !owner.IsModalBlocked)
                    owner.Activate();
            }
        }
        else if (reactivateTarget)
        {
            var next = FindTopmostModal(owner);
            if (next is not null && !next.IsClosed)
                next.Activate();
        }
    }

    public static Window? FindTopmostModal(Window root)
    {
        Window? current = root;
        Window? deepest = null;
        int guard = 0;
        while (current is not null && guard++ < 64)
        {
            var stack = current.ModalChildrenInternal;
            Window? next = null;
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                if (!stack[i].IsClosed)
                {
                    next = stack[i];
                    break;
                }
            }
            if (next is null) break;
            deepest = next;
            current = next;
        }
        return deepest;
    }

    public static void ActivateTopmostModal(Window blockedOwner)
    {
        var topmost = FindTopmostModal(blockedOwner);
        if (topmost is not null && !topmost.IsClosed)
            topmost.Activate();
    }
}
