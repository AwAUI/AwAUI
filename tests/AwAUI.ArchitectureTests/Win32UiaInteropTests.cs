using System;
using System.Reflection;
using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Win32;

namespace AwAUI.ArchitectureTests;

/// <summary>Win32 UIA 手写 COM vtable 的互操作结构约束与二进制派发回归测试。</summary>
public unsafe class Win32UiaInteropTests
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

    [Fact]
    public void Fragment_and_root_methods_return_matching_com_interface_vtables()
    {
        var bridge = Win32AccessibilityBridge.CreateForTesting();
        bridge.Core.Geometry = new Win32AccessibilityClientGeometry(1f, 0, 0);
        bridge.Core.ClientBounds = new Rect(0, 0, 400, 300);
        bridge.LoadSnapshotForTesting(new AccessibilitySnapshot
        {
            Version = 1,
            RootId = "root",
            Nodes = new[]
            {
                new AccessibilityNodeSnapshot
                {
                    Id = "root",
                    Role = "root",
                    Name = "Root",
                    Bounds = new Rect(0, 0, 400, 300),
                    ChildIds = new[] { "list", "grid" },
                    Actions = Array.Empty<AccessibilityActionKind>(),
                    States = Array.Empty<string>(),
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "list",
                    Role = "list",
                    Name = "List",
                    ParentId = "root",
                    Bounds = new Rect(10, 10, 150, 80),
                    ChildIds = new[] { "item" },
                    Actions = Array.Empty<AccessibilityActionKind>(),
                    States = Array.Empty<string>(),
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "item",
                    Role = "listitem",
                    Name = "Item 1",
                    ParentId = "list",
                    Bounds = new Rect(20, 20, 100, 30),
                    ChildIds = Array.Empty<string>(),
                    Actions = new[] { AccessibilityActionKind.Focus, AccessibilityActionKind.Invoke },
                    States = new[] { "selected", "focused" },
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "grid",
                    Role = "table",
                    Name = "Grid",
                    ParentId = "root",
                    Bounds = new Rect(10, 120, 200, 100),
                    ChildIds = new[] { "cell" },
                    Actions = Array.Empty<AccessibilityActionKind>(),
                    States = Array.Empty<string>(),
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "cell",
                    Role = "cell",
                    Name = "Cell 0",
                    ParentId = "grid",
                    Bounds = new Rect(15, 130, 80, 30),
                    ChildIds = Array.Empty<string>(),
                    Actions = Array.Empty<AccessibilityActionKind>(),
                    States = Array.Empty<string>(),
                },
            },
        });

        IntPtr rootSimple = IntPtr.Zero;
        IntPtr rootFragment = IntPtr.Zero;
        IntPtr rootFragmentRoot = IntPtr.Zero;
        IntPtr childFragment = IntPtr.Zero;
        IntPtr fragmentRootFromChild = IntPtr.Zero;
        IntPtr focusFragment = IntPtr.Zero;
        IntPtr hitFragment = IntPtr.Zero;
        IntPtr parentFromFocus = IntPtr.Zero;
        IntPtr itemSelItem = IntPtr.Zero;
        IntPtr selContainer = IntPtr.Zero;
        IntPtr gridProvider = IntPtr.Zero;
        IntPtr gridCellSimple = IntPtr.Zero;
        IntPtr gridItemProvider = IntPtr.Zero;
        IntPtr containingGrid = IntPtr.Zero;

        try
        {
            rootSimple = bridge.GetRootPointer(Win32ComInterfaceKind.Simple, addRef: true);
            Assert.NotEqual(IntPtr.Zero, rootSimple);
            Assert.Equal(Win32UiaVtables.Get(Win32ComInterfaceKind.Simple), VtableOf(rootSimple));

            Assert.Equal(Win32UiaNative.S_OK, CallQueryInterface(rootSimple, Win32UiaGuids.IRawElementProviderFragment, out rootFragment));
            Assert.Equal(Win32UiaVtables.Get(Win32ComInterfaceKind.Fragment), VtableOf(rootFragment));

            Assert.Equal(Win32UiaNative.S_OK, CallQueryInterface(rootSimple, Win32UiaGuids.IRawElementProviderFragmentRoot, out rootFragmentRoot));
            Assert.Equal(Win32UiaVtables.Get(Win32ComInterfaceKind.FragmentRoot), VtableOf(rootFragmentRoot));

            // 1. IRawElementProviderFragment::Navigate 必须返回 IRawElementProviderFragment*。
            Assert.Equal(Win32UiaNative.S_OK, CallNavigate(rootFragment, Win32UiaConstants.NavigateFirstChild, out childFragment));
            Assert.NotEqual(IntPtr.Zero, childFragment);
            Assert.Equal(Win32UiaVtables.Get(Win32ComInterfaceKind.Fragment), VtableOf(childFragment));

            // 2. 直接通过返回的 childFragment 调用 slot 8 (get_FragmentRoot)：若返回的是 Simple（仅 7 槽）此处会越界崩溃。
            Assert.Equal(Win32UiaNative.S_OK, CallGetFragmentRoot(childFragment, out fragmentRootFromChild));
            Assert.NotEqual(IntPtr.Zero, fragmentRootFromChild);
            Assert.Equal(Win32UiaVtables.Get(Win32ComInterfaceKind.FragmentRoot), VtableOf(fragmentRootFromChild));

            // 3. 直接通过 get_FragmentRoot 返回的指针调用 IRawElementProviderFragmentRoot::GetFocus（slot 4）。
            Assert.Equal(Win32UiaNative.S_OK, CallGetFocus(fragmentRootFromChild, out focusFragment));
            Assert.NotEqual(IntPtr.Zero, focusFragment);
            Assert.Equal(Win32UiaVtables.Get(Win32ComInterfaceKind.Fragment), VtableOf(focusFragment));

            // 4. 直接通过 get_FragmentRoot 返回的指针调用 IRawElementProviderFragmentRoot::ElementProviderFromPoint（slot 3）。
            Assert.Equal(Win32UiaNative.S_OK, CallElementProviderFromPoint(fragmentRootFromChild, 30.0, 30.0, out hitFragment));
            Assert.NotEqual(IntPtr.Zero, hitFragment);
            Assert.Equal(Win32UiaVtables.Get(Win32ComInterfaceKind.Fragment), VtableOf(hitFragment));

            // 5. 直接在 GetFocus 返回的 Fragment 上调用 Navigate(Parent)（slot 3）与 get_BoundingRectangle（slot 5）。
            Assert.Equal(Win32UiaNative.S_OK, CallNavigate(focusFragment, Win32UiaConstants.NavigateParent, out parentFromFocus));
            Assert.Equal(Win32UiaVtables.Get(Win32ComInterfaceKind.Fragment), VtableOf(parentFromFocus));
            Assert.Equal(Win32UiaNative.S_OK, CallGetBoundingRectangle(focusFragment, out var focusRect));
            Assert.Equal(20.0, focusRect.Left);
            Assert.Equal(20.0, focusRect.Top);
            Assert.Equal(100.0, focusRect.Width);
            Assert.Equal(30.0, focusRect.Height);

            // 6. ISelectionItemProvider::get_SelectionContainer / IGridProvider::GetItem / IGridItemProvider::get_ContainingGrid 返回 Simple。
            Assert.Equal(Win32UiaNative.S_OK, CallQueryInterface(focusFragment, Win32UiaGuids.ISelectionItemProvider, out itemSelItem));
            Assert.Equal(Win32UiaNative.S_OK, CallOutPtrSlot(itemSelItem, 7, out selContainer));
            Assert.Equal(Win32UiaVtables.Get(Win32ComInterfaceKind.Simple), VtableOf(selContainer));

            int gridId = bridge.Core.Index!.Entries.Values.First(e => e.StringId == "grid").Id;
            gridProvider = bridge.GetProviderPointer(gridId, Win32ComInterfaceKind.Grid, addRef: true);
            Assert.Equal(Win32UiaNative.S_OK, CallGridGetItem(gridProvider, 0, 0, out gridCellSimple));
            Assert.Equal(Win32UiaVtables.Get(Win32ComInterfaceKind.Simple), VtableOf(gridCellSimple));

            Assert.Equal(Win32UiaNative.S_OK, CallQueryInterface(gridCellSimple, Win32UiaGuids.IGridItemProvider, out gridItemProvider));
            Assert.Equal(Win32UiaNative.S_OK, CallOutPtrSlot(gridItemProvider, 7, out containingGrid));
            Assert.Equal(Win32UiaVtables.Get(Win32ComInterfaceKind.Simple), VtableOf(containingGrid));
        }
        finally
        {
            ReleaseIfNonZero(containingGrid);
            ReleaseIfNonZero(gridItemProvider);
            ReleaseIfNonZero(gridCellSimple);
            ReleaseIfNonZero(gridProvider);
            ReleaseIfNonZero(selContainer);
            ReleaseIfNonZero(itemSelItem);
            ReleaseIfNonZero(parentFromFocus);
            ReleaseIfNonZero(hitFragment);
            ReleaseIfNonZero(focusFragment);
            ReleaseIfNonZero(fragmentRootFromChild);
            ReleaseIfNonZero(childFragment);
            ReleaseIfNonZero(rootFragmentRoot);
            ReleaseIfNonZero(rootFragment);
            ReleaseIfNonZero(rootSimple);
            bridge.Dispose();
        }
    }

    [Fact]
    public void Com_provider_does_not_resurrect_after_final_release()
    {
        var bridge = Win32AccessibilityBridge.CreateForTesting();
        bridge.LoadSnapshotForTesting(new AccessibilitySnapshot
        {
            Version = 1,
            RootId = "root",
            Nodes = new[]
            {
                new AccessibilityNodeSnapshot
                {
                    Id = "root",
                    Role = "root",
                    Name = "Root",
                    Bounds = new Rect(0, 0, 100, 100),
                    ChildIds = Array.Empty<string>(),
                    Actions = Array.Empty<AccessibilityActionKind>(),
                    States = Array.Empty<string>(),
                },
            },
        });

        var node = bridge.GetProvider(bridge.RootId)!;
        IntPtr externalRef = bridge.GetRootPointer(Win32ComInterfaceKind.Simple, addRef: true);
        Assert.NotEqual(IntPtr.Zero, externalRef);
        Assert.True(node.HasNativeBlocks);

        // 销毁桥：桥释放自身引用，但外部 COM 引用仍存活。
        bridge.Dispose();
        Assert.True(node.HasNativeBlocks);
        Assert.Equal(2u, CallAddRef(externalRef));
        Assert.Equal(1u, CallRelease(externalRef));

        // 释放最后一枚外部引用：原生块与 GCHandle 被彻底释放，不能复活或重复释放。
        Assert.Equal(0u, CallRelease(externalRef));
        Assert.False(node.HasNativeBlocks);
        Assert.Equal(IntPtr.Zero, node.GetInterfacePointer(Win32ComInterfaceKind.Simple, addRef: true));
        Assert.Equal(0u, node.AddRefCore());
        Assert.Equal(0u, node.ReleaseCore());
    }

    [Fact]
    public void Variant_bool_and_int_set_exact_payload_width()
    {
        var bTrue = Win32UiaVariant.FromBool(true);
        Assert.Equal(Win32UiaVariant.VT_BOOL, bTrue.Vt);
        Assert.Equal(0xFFFFL, bTrue.Data.ToInt64());

        var bFalse = Win32UiaVariant.FromBool(false);
        Assert.Equal(Win32UiaVariant.VT_BOOL, bFalse.Vt);
        Assert.Equal(0L, bFalse.Data.ToInt64());

        var negOne = Win32UiaVariant.FromInt(-1);
        Assert.Equal(Win32UiaVariant.VT_I4, negOne.Vt);
        Assert.Equal(-1, unchecked((int)negOne.Data.ToInt64()));
        if (IntPtr.Size == 8)
            Assert.Equal(0x0000_0000_FFFF_FFFFL, negOne.Data.ToInt64());
    }

    static IntPtr VtableOf(IntPtr comPointer) => Marshal.ReadIntPtr(comPointer, 0);

    static IntPtr Slot(IntPtr comPointer, int index) =>
        Marshal.ReadIntPtr(VtableOf(comPointer), index * IntPtr.Size);

    static int CallQueryInterface(IntPtr self, Guid iid, out IntPtr result)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(self, 0);
        IntPtr output = IntPtr.Zero;
        int hr = fn(self, &iid, &output);
        result = output;
        return hr;
    }

    static uint CallAddRef(IntPtr self) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(self, 1))(self);

    static uint CallRelease(IntPtr self) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(self, 2))(self);

    static void ReleaseIfNonZero(IntPtr self)
    {
        if (self != IntPtr.Zero) CallRelease(self);
    }

    static int CallNavigate(IntPtr fragment, int direction, out IntPtr target)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)Slot(fragment, 3);
        IntPtr output = IntPtr.Zero;
        int hr = fn(fragment, direction, &output);
        target = output;
        return hr;
    }

    static int CallGetBoundingRectangle(IntPtr fragment, out Win32UiaRect rect)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Win32UiaRect*, int>)Slot(fragment, 5);
        Win32UiaRect output = default;
        int hr = fn(fragment, &output);
        rect = output;
        return hr;
    }

    static int CallGetFragmentRoot(IntPtr fragment, out IntPtr root) =>
        CallOutPtrSlot(fragment, 8, out root);

    static int CallElementProviderFromPoint(IntPtr fragmentRoot, double x, double y, out IntPtr target)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, double, double, IntPtr*, int>)Slot(fragmentRoot, 3);
        IntPtr output = IntPtr.Zero;
        int hr = fn(fragmentRoot, x, y, &output);
        target = output;
        return hr;
    }

    static int CallGetFocus(IntPtr fragmentRoot, out IntPtr target) =>
        CallOutPtrSlot(fragmentRoot, 4, out target);

    static int CallGridGetItem(IntPtr grid, int row, int column, out IntPtr item)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)Slot(grid, 3);
        IntPtr output = IntPtr.Zero;
        int hr = fn(grid, row, column, &output);
        item = output;
        return hr;
    }

    static int CallOutPtrSlot(IntPtr self, int slot, out IntPtr result)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(self, slot);
        IntPtr output = IntPtr.Zero;
        int hr = fn(self, &output);
        result = output;
        return hr;
    }
}
