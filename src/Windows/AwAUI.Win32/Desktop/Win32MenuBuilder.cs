using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// 把 <see cref="NativeMenu"/> 模型构造成 HMENU（CreateMenu / CreatePopupMenu + AppendMenuW）。
/// 叶子项分配 WM_COMMAND 范围内的命令 ID，并记录 ID → 模型项以便分发点击；根菜单由调用方销毁。
/// </summary>
internal sealed unsafe class Win32MenuBuilder
{
    readonly Dictionary<int, NativeMenuItem> _items = new();
    int _nextId = 1;

    /// <summary>根 HMENU；构建失败或未构建时为 <see cref="IntPtr.Zero"/>。</summary>
    public IntPtr Root { get; private set; }

    /// <summary>构建菜单；<paramref name="popup"/> 为 true 时根是弹出菜单（托盘），否则是窗口菜单栏。</summary>
    public bool Build(NativeMenu? menu, bool popup)
    {
        Destroy();
        if (menu is null) return false;
        Root = popup ? User32.CreatePopupMenu() : User32.CreateMenu();
        if (Root == IntPtr.Zero) return false;
        AppendItems(Root, menu.Items);
        return true;
    }

    /// <summary>命令 ID → 菜单项。</summary>
    public bool TryGetItem(int id, out NativeMenuItem item)
    {
        if (_items.TryGetValue(id, out var found))
        {
            item = found;
            return true;
        }
        item = null!;
        return false;
    }

    public void Destroy()
    {
        if (Root != IntPtr.Zero)
        {
            User32.DestroyMenu(Root);
            Root = IntPtr.Zero;
        }
        _items.Clear();
        _nextId = 1;
    }

    void AppendItems(IntPtr hmenu, IList<NativeMenuItem> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item is null) continue;
            if (item.IsSeparator)
            {
                User32.AppendMenuW(hmenu, MF_SEPARATOR, IntPtr.Zero, null);
                continue;
            }

            uint flags = MF_STRING;
            if (item.IsChecked == true) flags |= MF_CHECKED;
            if (!item.IsEnabled) flags |= MF_GRAYED;
            string text = Win32MenuLogic.ItemText(item.Text, item.Gesture);

            if (item.Submenu is not null)
            {
                var submenu = User32.CreatePopupMenu();
                if (submenu == IntPtr.Zero) continue;
                AppendItems(submenu, item.Submenu.Items);
                if (!AppendText(hmenu, flags | MF_POPUP, submenu, text)) User32.DestroyMenu(submenu);
                continue;
            }

            int id = _nextId;
            if (id > Win32MenuLogic.MaxCommandId) continue; // 命令 ID 用尽：跳过该项而不是回绕
            _nextId++;
            _items[id] = item;
            if (!AppendText(hmenu, flags, new IntPtr(id), text)) _items.Remove(id);
        }
    }

    static bool AppendText(IntPtr hmenu, uint flags, IntPtr id, string text)
    {
        fixed (char* p = text) return User32.AppendMenuW(hmenu, flags, id, p) != 0;
    }
}
