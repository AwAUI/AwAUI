using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Platform;

namespace AwAUI.Win32;

// 纯逻辑：按 UIA 属性 ID 读取节点快照。返回平台无关的 Win32AccessibilityValue，
// 由 Accessibility/ 中的 COM 层转换成 VARIANT / SAFEARRAY。测试直接断言这里的值。

/// <summary>指向索引中单个节点的引用（与普通 Int32 属性区分）。</summary>
internal readonly struct Win32NodeRef
{
    public Win32NodeRef(int id) => Id = id;
    public int Id { get; }
}

/// <summary>一个 UIA 属性值的平台无关表示（零装箱自定义 C# 15 Union，重叠标量负载）。<c>default</c>（<see cref="Empty"/>）表示空值。</summary>
[Union]
internal readonly struct Win32AccessibilityValue
{
    [StructLayout(LayoutKind.Explicit)]
    struct ScalarPayload
    {
        [FieldOffset(0)] public int Int32;
        [FieldOffset(0)] public double Double;
        [FieldOffset(0)] public bool Boolean;
        [FieldOffset(0)] public Win32NodeRef Node;
        [FieldOffset(0)] public Win32AccessibilityRect Rect;
    }

    const byte TagString = 1;
    const byte TagInt32 = 2;
    const byte TagDouble = 3;
    const byte TagBoolean = 4;
    const byte TagRect = 5;
    const byte TagNode = 6;
    const byte TagNodes = 7;

    readonly object? _ref;
    readonly ScalarPayload _scalar;
    readonly byte _tag;

    public Win32AccessibilityValue(string value)
    {
        _tag = TagString;
        _ref = value ?? "";
        _scalar = default;
    }

    public Win32AccessibilityValue(int value)
    {
        _tag = TagInt32;
        _ref = null;
        _scalar = new ScalarPayload { Int32 = value };
    }

    public Win32AccessibilityValue(double value)
    {
        _tag = TagDouble;
        _ref = null;
        _scalar = new ScalarPayload { Double = value };
    }

    public Win32AccessibilityValue(bool value)
    {
        _tag = TagBoolean;
        _ref = null;
        _scalar = new ScalarPayload { Boolean = value };
    }

    public Win32AccessibilityValue(Win32AccessibilityRect value)
    {
        _tag = TagRect;
        _ref = null;
        _scalar = new ScalarPayload { Rect = value };
    }

    public Win32AccessibilityValue(Win32NodeRef value)
    {
        _tag = TagNode;
        _ref = null;
        _scalar = new ScalarPayload { Node = value };
    }

    public Win32AccessibilityValue(int[] value)
    {
        _tag = TagNodes;
        _ref = value ?? Array.Empty<int>();
        _scalar = default;
    }

    public static Win32AccessibilityValue Empty => default;

    public bool HasValue => _tag != 0;

    public object? Value => _tag switch
    {
        TagString => _ref,
        TagInt32 => _scalar.Int32,
        TagDouble => _scalar.Double,
        TagBoolean => _scalar.Boolean,
        TagRect => _scalar.Rect,
        TagNode => _scalar.Node,
        TagNodes => _ref,
        _ => null,
    };

    public bool TryGetValue(out string value)
    {
        if (_tag == TagString) { value = (string)_ref!; return true; }
        value = "";
        return false;
    }

    public bool TryGetValue(out int value)
    {
        if (_tag == TagInt32) { value = _scalar.Int32; return true; }
        value = 0;
        return false;
    }

    public bool TryGetValue(out double value)
    {
        if (_tag == TagDouble) { value = _scalar.Double; return true; }
        value = 0;
        return false;
    }

    public bool TryGetValue(out bool value)
    {
        if (_tag == TagBoolean) { value = _scalar.Boolean; return true; }
        value = false;
        return false;
    }

    public bool TryGetValue(out Win32AccessibilityRect value)
    {
        if (_tag == TagRect) { value = _scalar.Rect; return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out Win32NodeRef value)
    {
        if (_tag == TagNode) { value = _scalar.Node; return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out int[] value)
    {
        if (_tag == TagNodes) { value = (int[])_ref!; return true; }
        value = Array.Empty<int>();
        return false;
    }
}

/// <summary>按 UIA 属性 ID 读取索引中的节点。</summary>
internal static class Win32AccessibilityPropertyReader
{
    public static Win32AccessibilityValue GetProperty(Win32AccessibilityIndex? index, int nodeId, int propertyId,
        Win32AccessibilityClientGeometry geometry, Rect clientBounds)
    {
        if (index is null || !index.TryGet(nodeId, out var entry) || entry is null)
            return Win32AccessibilityValue.Empty;
        var node = entry.Node;
        var role = node.Role ?? "";
        var patterns = entry.Patterns;

        switch (propertyId)
        {
            // ---------------------------------------------------------- 标识与基本信息
            case Win32UiaPropertyIds.BoundingRectangle:
                return Win32AccessibilityGeometry.ToScreenRect(node.Bounds, geometry);
            case Win32UiaPropertyIds.ControlType:
                return entry.ControlTypeId;
            case Win32UiaPropertyIds.LocalizedControlType:
                return Win32AccessibilityMapping.LocalizedControlType(role);
            case Win32UiaPropertyIds.Name:
                return Win32AccessibilityMapping.Name(node);
            case Win32UiaPropertyIds.AutomationId:
                return entry.StringId;
            case Win32UiaPropertyIds.ClassName:
                return Win32AccessibilityMapping.ClassName(role);
            case Win32UiaPropertyIds.HelpText:
                return Win32AccessibilityMapping.HelpText(node);
            case Win32UiaPropertyIds.ItemType:
                return Win32AccessibilityMapping.ItemType(role);
            case Win32UiaPropertyIds.AcceleratorKey:
                return Win32AccessibilityMapping.AcceleratorKey(node);
            case Win32UiaPropertyIds.AccessKey:
                return Win32AccessibilityMapping.AccessKey(node);
            case Win32UiaPropertyIds.FrameworkId:
                return Win32AccessibilityMapping.FrameworkId;
            case Win32UiaPropertyIds.ItemStatus:
                return Win32AccessibilityMapping.ItemStatus(node);
            case Win32UiaPropertyIds.ProcessId:
                return Win32AccessibilityEnvironment.ProcessId;

            // ---------------------------------------------------------- 状态
            case Win32UiaPropertyIds.IsEnabled:
                return Win32AccessibilityMapping.IsEnabled(node);
            case Win32UiaPropertyIds.IsKeyboardFocusable:
                return Win32AccessibilityMapping.IsKeyboardFocusable(node);
            case Win32UiaPropertyIds.HasKeyboardFocus:
                return Win32AccessibilityMapping.HasKeyboardFocus(node);
            case Win32UiaPropertyIds.IsOffscreen:
                return IsOffscreen(node, clientBounds);
            case Win32UiaPropertyIds.IsControlElement:
                return Win32AccessibilityMapping.IsControlElement(node);
            case Win32UiaPropertyIds.IsContentElement:
                return true;
            case Win32UiaPropertyIds.IsPassword:
                return Win32AccessibilityMapping.IsPassword(node);
            case Win32UiaPropertyIds.IsRequiredForForm:
                return Win32AccessibilityMapping.IsRequiredForForm(node);
            case Win32UiaPropertyIds.Orientation:
                return Win32AccessibilityGeometry.OrientationFor(role, node.Bounds);
            case Win32UiaPropertyIds.LiveSetting:
                return Win32AccessibilityMapping.LiveSetting(node);
            case Win32UiaPropertyIds.HeadingLevel:
                return Win32AccessibilityMapping.Level(node);
            case Win32UiaPropertyIds.IsDialog:
                return role is "dialog" or "alertdialog";

            // ---------------------------------------------------------- 集合位置
            case Win32UiaPropertyIds.PositionInSet:
                return Win32AccessibilityMapping.PositionInSet(
                    node, entry.SiblingIndex, Win32AccessibilityMapping.IsItemRole(role));
            case Win32UiaPropertyIds.SizeOfSet:
                return Win32AccessibilityMapping.SizeOfSet(
                    node, index.SiblingCount(nodeId), Win32AccessibilityMapping.IsItemRole(role));
            case Win32UiaPropertyIds.Level:
                // 树项的 Level 是层级（顶层树项为 1）；其余角色使用标题层级。
                return string.Equals(role, "treeitem", StringComparison.Ordinal)
                    ? TreeItemLevel(index, entry)
                    : Win32AccessibilityMapping.Level(node);

            // ---------------------------------------------------------- 关系
            case Win32UiaPropertyIds.LabeledBy:
                return entry.LabelledBy.Length > 0
                    ? new Win32NodeRef(entry.LabelledBy[0])
                    : Win32AccessibilityValue.Empty;
            case Win32UiaPropertyIds.DescribedBy:
                return entry.DescribedBy.Length > 0
                    ? entry.DescribedBy
                    : Win32AccessibilityValue.Empty;
            case Win32UiaPropertyIds.ControllerFor:
                return entry.Controls.Length > 0
                    ? entry.Controls
                    : Win32AccessibilityValue.Empty;

            // ---------------------------------------------------------- Value 模式
            case Win32UiaPropertyIds.ValueValue:
                return (patterns & Win32AccessibilityPattern.Value) != 0
                    ? Win32AccessibilityMapping.TextValue(node)
                    : Win32AccessibilityValue.Empty;
            case Win32UiaPropertyIds.ValueIsReadOnly:
                return (patterns & Win32AccessibilityPattern.Value) != 0
                    ? Win32AccessibilityMapping.IsReadOnly(node)
                    : Win32AccessibilityValue.Empty;

            // ---------------------------------------------------------- RangeValue 模式
            case Win32UiaPropertyIds.RangeValueValue:
            case Win32UiaPropertyIds.RangeValueMinimum:
            case Win32UiaPropertyIds.RangeValueMaximum:
            case Win32UiaPropertyIds.RangeValueLargeChange:
            case Win32UiaPropertyIds.RangeValueSmallChange:
            case Win32UiaPropertyIds.RangeValueIsReadOnly:
                return (patterns & Win32AccessibilityPattern.RangeValue) != 0
                    ? ReadRangeProperty(node, propertyId)
                    : Win32AccessibilityValue.Empty;

            // ---------------------------------------------------------- Toggle / ExpandCollapse
            case Win32UiaPropertyIds.ToggleToggleState:
                return (patterns & Win32AccessibilityPattern.Toggle) != 0
                    ? Win32AccessibilityMapping.ToggleState(node)
                    : Win32AccessibilityValue.Empty;
            case Win32UiaPropertyIds.ExpandCollapseExpandCollapseState:
                return (patterns & Win32AccessibilityPattern.ExpandCollapse) != 0
                    ? Win32AccessibilityMapping.ExpandCollapseState(node)
                    : Win32AccessibilityValue.Empty;

            // ---------------------------------------------------------- Selection / SelectionItem
            case Win32UiaPropertyIds.SelectionCanSelectMultiple:
                return Win32AccessibilityMapping.HasState(node, "multiselectable");
            case Win32UiaPropertyIds.SelectionIsSelectionRequired:
                return false;
            case Win32UiaPropertyIds.SelectionItemIsSelected:
                return (patterns & Win32AccessibilityPattern.SelectionItem) != 0
                    ? Win32AccessibilityMapping.IsSelected(node)
                    : Win32AccessibilityValue.Empty;
            case Win32UiaPropertyIds.SelectionItemSelectionContainer:
                return entry.ParentId >= 0
                    ? new Win32NodeRef(entry.ParentId)
                    : Win32AccessibilityValue.Empty;

            // ---------------------------------------------------------- Grid / GridItem
            case Win32UiaPropertyIds.GridRowCount:
            case Win32UiaPropertyIds.GridColumnCount:
                // 快照不携带表格的行列布局；返回 0 让客户端以子项为准。
                return (patterns & Win32AccessibilityPattern.Grid) != 0
                    ? 0
                    : Win32AccessibilityValue.Empty;
            case Win32UiaPropertyIds.GridItemRow:
                return (patterns & Win32AccessibilityPattern.GridItem) != 0
                    ? 0
                    : Win32AccessibilityValue.Empty;
            case Win32UiaPropertyIds.GridItemColumn:
                return (patterns & Win32AccessibilityPattern.GridItem) != 0
                    ? entry.SiblingIndex
                    : Win32AccessibilityValue.Empty;
            case Win32UiaPropertyIds.GridItemRowSpan:
            case Win32UiaPropertyIds.GridItemColumnSpan:
                return (patterns & Win32AccessibilityPattern.GridItem) != 0
                    ? 1
                    : Win32AccessibilityValue.Empty;
            case Win32UiaPropertyIds.GridItemContainingGrid:
                return (patterns & Win32AccessibilityPattern.GridItem) != 0 && entry.ParentId >= 0
                    ? new Win32NodeRef(entry.ParentId)
                    : Win32AccessibilityValue.Empty;

            // ---------------------------------------------------------- 模式可用性
            case Win32UiaPropertyIds.IsInvokePatternAvailable:
                return (patterns & Win32AccessibilityPattern.Invoke) != 0;
            case Win32UiaPropertyIds.IsTogglePatternAvailable:
                return (patterns & Win32AccessibilityPattern.Toggle) != 0;
            case Win32UiaPropertyIds.IsValuePatternAvailable:
                return (patterns & Win32AccessibilityPattern.Value) != 0;
            case Win32UiaPropertyIds.IsRangeValuePatternAvailable:
                return (patterns & Win32AccessibilityPattern.RangeValue) != 0;
            case Win32UiaPropertyIds.IsExpandCollapsePatternAvailable:
                return (patterns & Win32AccessibilityPattern.ExpandCollapse) != 0;
            case Win32UiaPropertyIds.IsSelectionItemPatternAvailable:
                return (patterns & Win32AccessibilityPattern.SelectionItem) != 0;
            case Win32UiaPropertyIds.IsSelectionPatternAvailable:
                return (patterns & Win32AccessibilityPattern.Selection) != 0;
            case Win32UiaPropertyIds.IsGridPatternAvailable:
                return (patterns & Win32AccessibilityPattern.Grid) != 0;
            case Win32UiaPropertyIds.IsGridItemPatternAvailable:
                return (patterns & Win32AccessibilityPattern.GridItem) != 0;
            case Win32UiaPropertyIds.IsTextPatternAvailable:
                return false;
            case Win32UiaPropertyIds.IsScrollItemPatternAvailable:
                return Win32AccessibilityMapping.HasAction(node, AccessibilityActionKind.ScrollIntoView);
            case Win32UiaPropertyIds.IsScrollPatternAvailable:
            case Win32UiaPropertyIds.IsWindowPatternAvailable:
            case Win32UiaPropertyIds.IsTablePatternAvailable:
            case Win32UiaPropertyIds.IsTableItemPatternAvailable:
            case Win32UiaPropertyIds.IsMultipleViewPatternAvailable:
            case Win32UiaPropertyIds.IsDockPatternAvailable:
                return false;

            default:
                return Win32AccessibilityValue.Empty;
        }
    }

    /// <summary>树项层级 = 从根到自身的 treeitem 祖先数量（顶层树项为 1）。</summary>
    static int TreeItemLevel(Win32AccessibilityIndex index, Win32AccessibilityEntry entry)
    {
        int level = 0;
        Win32AccessibilityEntry? current = entry;
        int guard = 0;
        while (current is not null && guard++ < 10_000)
        {
            if (string.Equals(current.Node.Role, "treeitem", StringComparison.Ordinal)) level++;
            current = current.ParentId >= 0 && index.TryGet(current.ParentId, out var parent) ? parent : null;
        }
        return level;
    }

    /// <summary>元素是否完全在客户区之外或标记为隐藏。</summary>
    public static bool IsOffscreen(AccessibilityNodeSnapshot node, Rect clientBounds)
    {
        if (node.IsOffscreen || Win32AccessibilityMapping.HasState(node, "hidden")) return true;
        var effective = node.VisibleBounds ?? node.Bounds;
        return Win32AccessibilityGeometry.IsOffscreen(effective, clientBounds);
    }

    /// <summary>UIA RangeValue 的默认范围：快照没有 min/max，使用 0..100、步长 1/10。</summary>
    public static bool TryGetRange(AccessibilityNodeSnapshot node, out double minimum, out double maximum,
        out double value, out double smallChange, out double largeChange, out bool isReadOnly)
    {
        minimum = 0;
        maximum = 100;
        smallChange = 1;
        largeChange = 10;
        value = 0;
        isReadOnly = Win32AccessibilityMapping.IsReadOnly(node);

        var text = node.Text?.Value ?? node.Value;
        if (!string.IsNullOrEmpty(text) &&
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            value = parsed;
        }
        if (value < minimum) minimum = value;
        if (value > maximum) maximum = value;
        if (maximum <= minimum) maximum = minimum + 1;
        return true;
    }

    static Win32AccessibilityValue ReadRangeProperty(AccessibilityNodeSnapshot node, int propertyId)
    {
        TryGetRange(node, out double minimum, out double maximum, out double value,
            out double smallChange, out double largeChange, out bool isReadOnly);
        switch (propertyId)
        {
            case Win32UiaPropertyIds.RangeValueValue: return value;
            case Win32UiaPropertyIds.RangeValueMinimum: return minimum;
            case Win32UiaPropertyIds.RangeValueMaximum: return maximum;
            case Win32UiaPropertyIds.RangeValueLargeChange: return largeChange;
            case Win32UiaPropertyIds.RangeValueSmallChange: return smallChange;
            case Win32UiaPropertyIds.RangeValueIsReadOnly: return isReadOnly;
            default: return Win32AccessibilityValue.Empty;
        }
    }
}

/// <summary>netstandard2.0 没有 Environment.ProcessId。</summary>
internal static class Win32AccessibilityEnvironment
{
    static int s_processId;

    public static int ProcessId
    {
        get
        {
            if (s_processId == 0)
            {
                using var process = System.Diagnostics.Process.GetCurrentProcess();
                s_processId = process.Id;
            }
            return s_processId;
        }
    }
}
