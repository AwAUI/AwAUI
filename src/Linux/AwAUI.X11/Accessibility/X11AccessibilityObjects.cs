using System;
using System.Collections.Generic;
using AwAUI.Linux.Shared;
using AwAUI.Platform;

namespace AwAUI.X11;

// AT-SPI 对象的方法实现。所有处理器都在 UI 线程上运行（由桥封送），
// 只读取当前快照并把动作经 AccessibilityBridge.RaiseActionRequested 回传。

internal sealed partial class X11AccessibilityBridge
{
    bool IsRootPath(string? path) =>
        string.Equals(path, LinuxAtSpiPaths.Root, StringComparison.Ordinal);

    // 无障碍注册器通过 Application.Id 写入的数值 id（AT-SPI 规范为 readwrite）。
    int _applicationId;

    static LinuxDBusValue Arg(LinuxDBusMessage call, int index)
    {
        if (call.Body.Count <= index)
            throw new ArgumentException($"Missing argument {index} for {call.Interface}.{call.Member}.");
        return call.Body[index];
    }

    static int ArgInt(LinuxDBusMessage call, int index)
    {
        var value = Arg(call, index);
        if (value.Signature != "i") throw new ArgumentException("Expected an int32 argument.");
        return value.AsInt32();
    }

    static uint ArgUInt(LinuxDBusMessage call, int index)
    {
        var value = Arg(call, index);
        if (value.Signature != "u") throw new ArgumentException("Expected a uint32 argument.");
        return value.AsUInt32();
    }

    static string ArgString(LinuxDBusMessage call, int index)
    {
        var value = Arg(call, index);
        if (value.Signature != "s" && value.Signature != "o" && value.Signature != "g")
            throw new ArgumentException("Expected a string argument.");
        return value.AsString();
    }

    AccessibilityNodeSnapshot? FindNode(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (_gate) return _snapshot?.Find(id!);
    }

    AccessibilityNodeSnapshot? ParentNode(AccessibilityNodeSnapshot? node) =>
        node?.ParentId is string parentId ? FindNode(parentId) : null;

    string RoleOf(AccessibilityNodeSnapshot? node, bool isRoot) => node?.Role ?? (isRoot ? "root" : "");

    void HandleAccessible(LinuxDBusMessage call, string? nodeId, AccessibilityNodeSnapshot? node)
    {
        bool isRoot = IsRootPath(call.Path);
        switch (call.Member)
        {
            case "GetChildren":
            {
                var ids = ChildIds(node);
                var refs = new LinuxDBusValue[ids.Count];
                for (int i = 0; i < ids.Count; i++) refs[i] = Reference(ids[i]);
                SafeReply(call, LinuxDBusValue.Array("(so)", refs));
                break;
            }
            case "GetChildAtIndex":
            {
                int index = ArgInt(call, 0);
                var ids = ChildIds(node);
                if (index < 0 || index >= ids.Count)
                {
                    SafeError(call, "org.freedesktop.DBus.Error.InvalidArgs", "Child index out of range.");
                    return;
                }
                SafeReply(call, Reference(ids[index]));
                break;
            }
            case "GetIndexInParent":
                SafeReply(call, LinuxDBusValue.Int32(IndexInParent(node)));
                break;
            case "GetRole":
                SafeReply(call, LinuxDBusValue.UInt32(unchecked((uint)LinuxAtSpiMapping.Role(RoleOf(node, isRoot)))));
                break;
            case "GetRoleName":
                SafeReply(call, LinuxDBusValue.String(
                    LinuxAtSpiRoles.Name(LinuxAtSpiMapping.Role(RoleOf(node, isRoot)))));
                break;
            case "GetLocalizedRoleName":
                // 角色名在本桥中不随语言变化；本地化名与规范名相同。
                SafeReply(call, LinuxDBusValue.String(
                    LinuxAtSpiRoles.Name(LinuxAtSpiMapping.Role(RoleOf(node, isRoot)))));
                break;
            case "GetState":
            {
                var states = LinuxAtSpiMapping.States(node);
                if (node is null && isRoot)
                {
                    states.Set(LinuxAtSpiStates.Enabled);
                    states.Set(LinuxAtSpiStates.Sensitive);
                    states.Set(LinuxAtSpiStates.Showing);
                    states.Set(LinuxAtSpiStates.Visible);
                }
                // at-spi2-core 的 spi_atk_state_to_dbus_array：两个 uint32 状态位域组成的数组。
                SafeReply(call, LinuxDBusValue.Array("u", new[]
                {
                    LinuxDBusValue.UInt32(states.Lo), LinuxDBusValue.UInt32(states.Hi),
                }));
                break;
            }
            case "GetAttributes":
                SafeReply(call, AttributesDict(LinuxAtSpiMapping.Attributes(node)));
                break;
            case "GetApplication":
                SafeReply(call, RootReference());
                break;
            case "GetInterfaces":
            {
                var interfaces = LinuxAtSpiMapping.Interfaces(node, isRoot, RoleOf(node, isRoot));
                var values = new LinuxDBusValue[interfaces.Count];
                for (int i = 0; i < interfaces.Count; i++) values[i] = LinuxDBusValue.String(interfaces[i]);
                SafeReply(call, LinuxDBusValue.Array("s", values));
                break;
            }
            case "GetRelationSet":
            {
                var relations = LinuxAtSpiMapping.Relations(node);
                var values = new LinuxDBusValue[relations.Count];
                for (int i = 0; i < relations.Count; i++)
                {
                    var targets = new LinuxDBusValue[relations[i].Targets.Count];
                    for (int t = 0; t < targets.Length; t++) targets[t] = Reference(relations[i].Targets[t]);
                    values[i] = LinuxDBusValue.Struct(LinuxDBusValue.UInt32(unchecked((uint)relations[i].Type)),
                        LinuxDBusValue.Array("(so)", targets));
                }
                SafeReply(call, LinuxDBusValue.Array("(ua(so))", values));
                break;
            }
            default:
                SafeError(call, "org.freedesktop.DBus.Error.UnknownMethod", "Unknown Accessible method.");
                break;
        }
    }

    int IndexInParent(AccessibilityNodeSnapshot? node)
    {
        // 规范：没有父对象的对象（应用根）返回 -1。
        if (node?.ParentId is not string parentId) return -1;
        var parent = FindNode(parentId);
        if (parent is null) return -1;
        for (int i = 0; i < parent.ChildIds.Count; i++)
            if (string.Equals(parent.ChildIds[i], node.Id, StringComparison.Ordinal)) return i;
        return -1;
    }

    static LinuxDBusValue AttributesDict(IReadOnlyList<KeyValuePair<string, string>> attributes)
    {
        var entries = new LinuxDBusValue[attributes.Count];
        for (int i = 0; i < attributes.Count; i++)
            entries[i] = LinuxDBusValue.DictEntry(LinuxDBusValue.String(attributes[i].Key), LinuxDBusValue.String(attributes[i].Value));
        return LinuxDBusValue.Array("{ss}", entries);
    }

    void HandleApplication(LinuxDBusMessage call, AccessibilityNodeSnapshot? node)
    {
        switch (call.Member)
        {
            case "GetLocale":
                ArgUInt(call, 0); // lctype；本桥只有一种区域设置
                SafeReply(call, LinuxDBusValue.String(LinuxAtSpiMapping.Locale()));
                break;
            case "GetApplicationBusAddress":
                // 桥只在无障碍总线上通信，不提供 P2P 地址。
                SafeReply(call, LinuxDBusValue.String(""));
                break;
            default:
                SafeError(call, "org.freedesktop.DBus.Error.UnknownMethod",
                    "Unknown Application method.");
                break;
        }
    }

    // ---------------------------------------------------------------- Component

    void HandleComponent(LinuxDBusMessage call, string? nodeId, AccessibilityNodeSnapshot? node)
    {
        switch (call.Member)
        {
            case "GetExtents":
            {
                uint coordType = ArgUInt(call, 0);
                Extents(node, coordType, out int x, out int y, out int w, out int h);
                SafeReply(call, LinuxDBusValue.Struct(LinuxDBusValue.Int32(x), LinuxDBusValue.Int32(y),
                    LinuxDBusValue.Int32(w), LinuxDBusValue.Int32(h)));
                break;
            }
            case "Contains":
            {
                int x = ArgInt(call, 0);
                int y = ArgInt(call, 1);
                uint coordType = ArgUInt(call, 2);
                bool contains = node is not null && !LinuxAtSpiMapping.HasState(node, "hidden")
                    && LinuxAtSpiGeometry.Contains(node.Bounds, ParentBounds(node), unchecked((int)coordType),
                        _window.Position, _window.RenderScale, x, y);
                SafeReply(call, LinuxDBusValue.Boolean(contains));
                break;
            }
            case "GetAccessibleAtPoint":
            {
                int x = ArgInt(call, 0);
                int y = ArgInt(call, 1);
                uint coordType = ArgUInt(call, 2);
                string? hit;
                lock (_gate)
                {
                    hit = _snapshot is null
                        ? null
                        : LinuxAtSpiGeometry.HitTest(_snapshot, unchecked((int)coordType),
                            _window.Position, _window.RenderScale, x, y);
                }
                SafeReply(call, hit is null ? RootReference() : Reference(hit));
                break;
            }
            case "GrabFocus":
                SafeReply(call, LinuxDBusValue.Boolean(node is not null && RaiseAction(node, AccessibilityActionKind.Focus)));
                break;
            case "ScrollTo":
            case "ScrollToPoint":
            {
                bool scrolled = node is not null && RaiseAction(node, AccessibilityActionKind.ScrollIntoView);
                SafeReply(call, LinuxDBusValue.Boolean(scrolled));
                break;
            }
            case "GetPosition":
            {
                uint coordType = ArgUInt(call, 0);
                Extents(node, coordType, out int x, out int y, out _, out _);
                SafeReply(call, LinuxDBusValue.Int32(x), LinuxDBusValue.Int32(y));
                break;
            }
            case "GetSize":
            {
                Extents(node, LinuxAtSpiGeometry.CoordWindow, out _, out _, out int width, out int height);
                SafeReply(call, LinuxDBusValue.Int32(width), LinuxDBusValue.Int32(height));
                break;
            }
            case "GetLayer":
                SafeReply(call, LinuxDBusValue.UInt32(0));
                break;
            case "GetMDIZOrder":
                SafeReply(call, LinuxDBusValue.Int16(-1));
                break;
            default:
                SafeError(call, "org.freedesktop.DBus.Error.UnknownMethod", "Unknown Component method.");
                break;
        }
    }

    void Extents(AccessibilityNodeSnapshot? node, uint coordType, out int x, out int y, out int width, out int height)
    {
        var bounds = node?.Bounds ?? Rect.Empty;
        LinuxAtSpiGeometry.ToExtents(bounds, ParentBounds(node), unchecked((int)coordType),
            _window.Position, _window.RenderScale, out x, out y, out width, out height);
    }

    Rect? ParentBounds(AccessibilityNodeSnapshot? node)
    {
        var parent = ParentNode(node);
        return parent is null ? null : parent.Bounds;
    }

    // ---------------------------------------------------------------- Action

    void HandleAction(LinuxDBusMessage call, AccessibilityNodeSnapshot? node)
    {
        switch (call.Member)
        {
            case "GetActions":
            {
                var actions = node?.Actions ?? Array.Empty<AccessibilityActionKind>();
                var values = new LinuxDBusValue[actions.Count];
                for (int i = 0; i < actions.Count; i++)
                {
                    string name = LinuxAtSpiMapping.ActionName(actions[i]);
                    values[i] = LinuxDBusValue.Struct(LinuxDBusValue.String(name), LinuxDBusValue.String(name), LinuxDBusValue.String(""));
                }
                SafeReply(call, LinuxDBusValue.Array("(sss)", values));
                break;
            }
            case "DoAction":
            {
                int index = ArgInt(call, 0);
                var action = LinuxAtSpiMapping.ActionAt(node, index);
                bool result = action is AccessibilityActionKind kind && kind != AccessibilityActionKind.SetValue
                    && RaiseAction(node, kind);
                SafeReply(call, LinuxDBusValue.Boolean(result));
                break;
            }
            case "GetName":
            case "GetDescription":
            case "GetLocalizedName":
                SafeReply(call, LinuxDBusValue.String(ActionNameAt(node, ArgInt(call, 0))));
                break;
            case "GetKeyBinding":
                SafeReply(call, LinuxDBusValue.String(""));
                break;
            default:
                SafeError(call, "org.freedesktop.DBus.Error.UnknownMethod", "Unknown Action method.");
                break;
        }
    }

    static string ActionNameAt(AccessibilityNodeSnapshot? node, int index)
    {
        var action = LinuxAtSpiMapping.ActionAt(node, index);
        return action is AccessibilityActionKind kind ? LinuxAtSpiMapping.ActionName(kind) : "";
    }

    bool RaiseAction(AccessibilityNodeSnapshot? node, AccessibilityActionKind action)
    {
        if (node is null) return false;
        return RaiseActionRequested(new AccessibilityActionRequest(node.Id, action));
    }

    // ---------------------------------------------------------------- Value

    void HandleValue(LinuxDBusMessage call, AccessibilityNodeSnapshot? node)
    {
        SafeError(call, "org.freedesktop.DBus.Error.UnknownMethod",
            "The Value interface only exposes properties.");
    }

    // ---------------------------------------------------------------- Text

    void HandleText(LinuxDBusMessage call, AccessibilityNodeSnapshot? node)
    {
        // 偏移一律按码位（AT-SPI 的“字符”），换算与分段都在 Shared/LinuxAtSpiText，与 Wayland 共用
        string text = LinuxAtSpiMapping.TextValue(node);
        int length = LinuxAtSpiText.Length(text);
        switch (call.Member)
        {
            case "GetText":
            {
                int start = ArgInt(call, 0);
                int end = ArgInt(call, 1);
                // end = -1 表示到末尾（AT-SPI 约定）；与 Wayland 共用同一切片规则
                SafeReply(call, LinuxDBusValue.String(LinuxAtSpiMapping.SliceText(node, start, end)));
                break;
            }
            case "GetTextAtOffset":
                ReplyRange(call, LinuxAtSpiText.TextAtOffset(text, ArgInt(call, 0), ArgUInt(call, 1)));
                break;
            case "GetTextBeforeOffset":
                ReplyRange(call, LinuxAtSpiText.TextBeforeOffset(text, ArgInt(call, 0), ArgUInt(call, 1)));
                break;
            case "GetTextAfterOffset":
                ReplyRange(call, LinuxAtSpiText.TextAfterOffset(text, ArgInt(call, 0), ArgUInt(call, 1)));
                break;
            case "GetStringAtOffset":
                ReplyRange(call, LinuxAtSpiText.StringAtOffset(text, ArgInt(call, 0), ArgUInt(call, 1)));
                break;
            case "GetCharacterAtOffset":
            {
                int offset = ArgInt(call, 0);
                SafeReply(call, LinuxDBusValue.Int32(LinuxAtSpiMapping.CharacterAt(text, offset)));
                break;
            }
            case "GetAttributeValue":
                ArgInt(call, 0);
                ArgString(call, 1);
                SafeReply(call, LinuxDBusValue.String(""));
                break;
            case "GetAttributes":
                ArgInt(call, 0);
                SafeReply(call, LinuxDBusValue.EmptyArray("{ss}"), LinuxDBusValue.Int32(0), LinuxDBusValue.Int32(length));
                break;
            case "GetDefaultAttributes":
                SafeReply(call, LinuxDBusValue.EmptyArray("{ss}"));
                break;
            case "GetCharacterExtents":
            {
                int offset = ArgInt(call, 0);
                uint coordType = ArgUInt(call, 1);
                CharacterExtents(node, length, offset, offset + 1, coordType, out int x, out int y, out int w, out int h);
                SafeReply(call, LinuxDBusValue.Int32(x), LinuxDBusValue.Int32(y),
                    LinuxDBusValue.Int32(w), LinuxDBusValue.Int32(h));
                break;
            }
            case "GetRangeExtents":
            {
                int start = ArgInt(call, 0);
                int end = ArgInt(call, 1);
                uint coordType = ArgUInt(call, 2);
                CharacterExtents(node, length, start, end, coordType, out int x, out int y, out int w, out int h);
                SafeReply(call, LinuxDBusValue.Int32(x), LinuxDBusValue.Int32(y),
                    LinuxDBusValue.Int32(w), LinuxDBusValue.Int32(h));
                break;
            }
            case "GetNSelections":
                SafeReply(call, LinuxDBusValue.Int32(LinuxAtSpiMapping.SelectionLength(node) > 0 ? 1 : 0));
                break;
            case "GetSelection":
            {
                int index = ArgInt(call, 0);
                if (index != 0)
                {
                    SafeError(call, "org.freedesktop.DBus.Error.InvalidArgs", "Only one selection is supported.");
                    return;
                }
                SafeReply(call, LinuxDBusValue.Int32(LinuxAtSpiMapping.SelectionStart(node)),
                    LinuxDBusValue.Int32(LinuxAtSpiMapping.SelectionEnd(node)));
                break;
            }
            case "AddSelection":
            case "RemoveSelection":
            case "SetSelection":
            case "SetCaretOffset":
                SafeReply(call, LinuxDBusValue.Boolean(false));
                break;
            case "GetOffsetAtPoint":
                ArgInt(call, 0);
                ArgInt(call, 1);
                ArgUInt(call, 2);
                SafeReply(call, LinuxDBusValue.Int32(-1));
                break;
            default:
                SafeError(call, "org.freedesktop.DBus.Error.UnknownMethod", "Unknown Text method.");
                break;
        }
    }

    void ReplyRange(LinuxDBusMessage call, LinuxAtSpiTextRange range) =>
        SafeReply(call, LinuxDBusValue.String(range.Text), LinuxDBusValue.Int32(range.Start), LinuxDBusValue.Int32(range.End));

    void CharacterExtents(AccessibilityNodeSnapshot? node, int textLength, int start, int end, uint coordType,
        out int x, out int y, out int width, out int height)
    {
        var slice = LinuxAtSpiGeometry.TextRangeBounds(node?.Bounds ?? Rect.Empty, textLength, start, end);
        LinuxAtSpiGeometry.ToExtents(slice, ParentBounds(node), unchecked((int)coordType),
            _window.Position, _window.RenderScale, out x, out y, out width, out height);
    }

    // ---------------------------------------------------------------- EditableText

    void HandleEditableText(LinuxDBusMessage call, AccessibilityNodeSnapshot? node)
    {
        switch (call.Member)
        {
            case "SetTextContents":
            {
                string value = ArgString(call, 0);
                SafeReply(call, LinuxDBusValue.Boolean(SetNodeText(node, value)));
                break;
            }
            case "InsertText":
            {
                int offset = ArgInt(call, 0);
                string inserted = ArgString(call, 1);
                int length = ArgInt(call, 2); // 长度参数不使用：插入的文本已经给出
                _ = length;
                string current = node?.Text?.Value ?? "";
                SafeReply(call, LinuxDBusValue.Boolean(SetNodeText(node, LinuxAtSpiMapping.InsertText(current, offset, inserted))));
                break;
            }
            case "DeleteText":
            {
                int start = ArgInt(call, 0);
                int end = ArgInt(call, 1);
                string current = node?.Text?.Value ?? "";
                SafeReply(call, LinuxDBusValue.Boolean(SetNodeText(node, LinuxAtSpiMapping.DeleteText(current, start, end))));
                break;
            }
            case "CopyText":
                // 剪贴板操作由宿主输入层负责；AT-SPI 的 CopyText 没有返回值。
                SafeReply(call);
                break;
            case "CutText":
            case "PasteText":
                // 本桥不代理剪贴板，按规范仍需返回成功标志。
                SafeReply(call, LinuxDBusValue.Boolean(false));
                break;
            default:
                SafeError(call, "org.freedesktop.DBus.Error.UnknownMethod", "Unknown EditableText method.");
                break;
        }
    }

    bool SetNodeText(AccessibilityNodeSnapshot? node, string value)
    {
        if (node is null) return false;
        return RaiseActionRequested(new AccessibilityActionRequest(node.Id, AccessibilityActionKind.SetValue, value));
    }

    // ---------------------------------------------------------------- 属性

    void HandleProperties(LinuxDBusMessage call)
    {
        string member = call.Member ?? "";
        string iface = ArgString(call, 0);
        if (member == "GetAll")
        {
            if (!TryGetNode(call.Path, out _, out var node))
            {
                SafeError(call, "org.freedesktop.DBus.Error.UnknownObject", "Unknown accessible object path.");
                return;
            }
            SafeReply(call, LinuxAtSpiProperties.All(iface, node, IsRootPath(call.Path), _applicationId,
                () => ParentReference(node)));
            return;
        }
        if (member == "Get")
        {
            string property = ArgString(call, 1);
            if (!TryGetNode(call.Path, out _, out var node))
            {
                SafeError(call, "org.freedesktop.DBus.Error.UnknownObject", "Unknown accessible object path.");
                return;
            }
            if (!LinuxAtSpiProperties.TryGet(iface, property, node, IsRootPath(call.Path), _applicationId,
                    () => ParentReference(node), out LinuxDBusValue? value))
            {
                SafeError(call, "org.freedesktop.DBus.Error.UnknownProperty",
                    $"Unknown property '{iface}.{property}'.");
                return;
            }
            SafeReply(call, LinuxDBusValue.Variant(value!));
            return;
        }
        if (member == "Set")
        {
            string property = ArgString(call, 1);
            var variant = Arg(call, 2);
            if (!TryGetNode(call.Path, out _, out var node))
            {
                SafeError(call, "org.freedesktop.DBus.Error.UnknownObject", "Unknown accessible object path.");
                return;
            }
            if (!LinuxAtSpiProperties.TryParseSet(iface, property, variant, out var write,
                    out string errorName, out string errorMessage))
            {
                SafeError(call, errorName, errorMessage);
                return;
            }
            if (write.Kind == LinuxAtSpiPropertyWriteKind.ApplicationId)
                _applicationId = write.ApplicationId;
            else if (node is not null)
                RaiseActionRequested(new AccessibilityActionRequest(node.Id, AccessibilityActionKind.SetValue, write.Value));
            SafeReply(call);
            return;
        }
        SafeError(call, "org.freedesktop.DBus.Error.UnknownMethod", "Unknown Properties method.");
    }
}
