using System.Reflection;
using System.Runtime.InteropServices;

namespace AwAUI.ArchitectureTests;

/// <summary>Win32 UIA 手写 COM vtable 的互操作结构约束。</summary>
public class Win32UiaInteropTests
{
    static readonly string[] CallbackNames =
    {
        "QueryInterface", "AddRef", "Release",
        "GetProviderOptions", "GetHostRawElementProvider", "GetPatternProvider", "GetPropertyValue",
        "Navigate", "GetRuntimeId", "GetBoundingRectangle", "GetEmbeddedFragmentRoots", "SetFocus", "GetFragmentRoot",
        "ElementProviderFromPoint", "GetFocus",
        "Invoke", "Toggle", "GetToggleState",
        "SetValueString", "GetValueString", "GetIsReadOnly",
        "SetValueDouble", "GetValueDouble", "GetMaximum", "GetMinimum", "GetLargeChange", "GetSmallChange",
        "Expand", "Collapse", "GetExpandCollapseState",
        "Select", "AddToSelection", "RemoveFromSelection", "GetIsSelected", "GetSelectionContainer",
        "GetSelectionArray", "GetCanSelectMultiple", "GetIsSelectionRequired",
        "GridGetItem", "GetRowCount", "GetColumnCount",
        "GetGridRow", "GetGridColumn", "GetGridRowSpan", "GetGridColumnSpan", "GetContainingGrid",
        "ScrollIntoViewAction",
    };

    [Fact]
    public void Uia_com_callbacks_use_unmanaged_callers_only()
    {
        var type = Assembly.Load("AwAUI.Win32").GetType("AwAUI.Win32.Win32UiaVtables", throwOnError: true)!;
        foreach (string name in CallbackNames)
        {
            var method = type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(method);
            Assert.Contains(method!.GetCustomAttributesData(),
                a => a.AttributeType == typeof(UnmanagedCallersOnlyAttribute));
        }

        var reversePInvokeDelegates = type.GetNestedTypes(BindingFlags.NonPublic)
            .Where(t => t.GetCustomAttributesData().Any(a => a.AttributeType == typeof(UnmanagedFunctionPointerAttribute)))
            .Select(t => t.Name)
            .ToArray();
        Assert.True(reversePInvokeDelegates.Length == 0,
            "UIA COM callbacks must not depend on runtime-generated reverse P/Invoke stubs: " +
            string.Join(", ", reversePInvokeDelegates));
    }

    [Fact]
    public void Uia_core_exports_lookup_id_for_pre_initialization()
    {
        var type = Assembly.Load("AwAUI.Win32").GetType("AwAUI.Win32.Win32UiaNative", throwOnError: true)!;
        var method = type.GetMethod("UiaLookupId", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(method);
        Assert.Contains(method!.GetCustomAttributesData(), a => a.AttributeType == typeof(DllImportAttribute));
    }
}
