using System;
using System.Runtime.InteropServices;

namespace AwAUI.Win32;

// 手写 COM vtable（design/11：netstandard2.0 没有 ComWrappers，统一用裸 vtable 指针，不使用运行时 COM 封送）。
// 每个 provider 在非托管内存里有一个 { vtable, GCHandle } 块；回调经 GCHandle 取回托管对象。
// 引用计数统一指向托管对象，多个接口块共享同一个计数与生命周期。

internal enum Win32ComInterfaceKind
{
    Simple,
    Fragment,
    FragmentRoot,
    Invoke,
    Toggle,
    Value,
    RangeValue,
    ExpandCollapse,
    SelectionItem,
    Selection,
    Grid,
    GridItem,
    ScrollItem,
}

/// <summary>手写 COM 对象的基类：引用计数、接口块缓存与 QueryInterface 分派。</summary>
internal abstract unsafe class Win32ComProvider
{
    readonly GCHandle _handle;
    readonly object _gate = new();
    readonly System.Collections.Generic.Dictionary<Win32ComInterfaceKind, IntPtr> _blocks = new();
    int _refCount = 1; // 桥持有的一枚引用

    protected Win32ComProvider()
    {
        _handle = GCHandle.Alloc(this, GCHandleType.Normal);
    }

    /// <summary>是否支持某个接口（由派生类按节点模式决定）。</summary>
    protected internal abstract bool SupportsInterface(Win32ComInterfaceKind kind);

    /// <summary>返回接口块指针；<paramref name="addRef"/> 为 true 时按 COM 约定增加引用。</summary>
    internal IntPtr GetInterfacePointer(Win32ComInterfaceKind kind, bool addRef)
    {
        lock (_gate)
        {
            if (!SupportsInterface(kind)) return IntPtr.Zero;
            if (!_blocks.TryGetValue(kind, out var block))
            {
                var vtable = Win32UiaVtables.Get(kind);
                block = Marshal.AllocHGlobal(IntPtr.Size * 2);
                Marshal.WriteIntPtr(block, 0, vtable);
                Marshal.WriteIntPtr(block, IntPtr.Size, GCHandle.ToIntPtr(_handle));
                _blocks.Add(kind, block);
            }
            if (addRef) AddRefCore();
            return block;
        }
    }

    /// <summary>释放桥持有的那一枚引用（节点被移出语义树时调用）。</summary>
    internal void ReleaseBridgeReference()
    {
        ReleaseCore();
    }

    internal uint AddRefCore()
    {
        int count = System.Threading.Interlocked.Increment(ref _refCount);
        return (uint)count;
    }

    internal uint ReleaseCore()
    {
        int count = System.Threading.Interlocked.Decrement(ref _refCount);
        if (count == 0) FreeNative();
        return count <= 0 ? 0u : (uint)count;
    }

    void FreeNative()
    {
        lock (_gate)
        {
            foreach (var block in _blocks.Values) Marshal.FreeHGlobal(block);
            _blocks.Clear();
            if (_handle.IsAllocated) _handle.Free();
        }
    }

    internal static Win32ComProvider FromPointer(IntPtr self)
    {
        var handle = Marshal.ReadIntPtr(self, IntPtr.Size);
        var target = GCHandle.FromIntPtr(handle).Target;
        return (Win32ComProvider)target!;
    }

    internal int QueryInterfaceCore(ref Guid iid, out IntPtr interfacePointer)
    {
        interfacePointer = IntPtr.Zero;
        var kind = Win32UiaVtables.KindForIid(iid);
        if (kind is null || !SupportsInterface(kind.Value)) return Win32UiaNative.E_NOINTERFACE;
        interfacePointer = GetInterfacePointer(kind.Value, addRef: true);
        return interfacePointer == IntPtr.Zero ? Win32UiaNative.E_NOINTERFACE : Win32UiaNative.S_OK;
    }
}

/// <summary>所有 provider 接口的 vtable 与静态回调。委托保存在静态字段中，防止 GC 回收原生函数指针。</summary>
internal static unsafe class Win32UiaVtables
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int QueryInterfaceCallback(IntPtr self, Guid* iid, IntPtr* interfacePointer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate uint AddRefCallback(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate uint ReleaseCallback(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetIntCallback(IntPtr self, int* value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetDoubleCallback(IntPtr self, double* value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetStringCallback(IntPtr self, IntPtr* value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetProviderCallback(IntPtr self, IntPtr* provider);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetPatternProviderCallback(IntPtr self, int patternId, IntPtr* provider);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetPropertyValueCallback(IntPtr self, int propertyId, Win32UiaVariant* value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int NavigateCallback(IntPtr self, int direction, IntPtr* provider);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetSafeArrayCallback(IntPtr self, IntPtr* array);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetRectCallback(IntPtr self, Win32UiaRect* rect);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int NoArgCallback(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int SetStringCallback(IntPtr self, char* value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int SetDoubleCallback(IntPtr self, double value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetItemCallback(IntPtr self, int row, int column, IntPtr* provider);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int ElementFromPointCallback(IntPtr self, double x, double y, IntPtr* provider);

    // ------------------------------------------------------------ 静态委托（保持强引用）
    static readonly QueryInterfaceCallback s_queryInterface = QueryInterface;
    static readonly AddRefCallback s_addRef = AddRef;
    static readonly ReleaseCallback s_release = Release;
    static readonly GetIntCallback s_getProviderOptions = GetProviderOptions;
    static readonly GetPatternProviderCallback s_getPatternProvider = GetPatternProvider;
    static readonly GetPropertyValueCallback s_getPropertyValue = GetPropertyValue;
    static readonly GetProviderCallback s_getHostRawElementProvider = GetHostRawElementProvider;
    static readonly NavigateCallback s_navigate = Navigate;
    static readonly GetSafeArrayCallback s_getRuntimeId = GetRuntimeId;
    static readonly GetRectCallback s_getBoundingRectangle = GetBoundingRectangle;
    static readonly GetSafeArrayCallback s_getEmbeddedFragmentRoots = GetEmbeddedFragmentRoots;
    static readonly NoArgCallback s_setFocus = SetFocus;
    static readonly GetProviderCallback s_getFragmentRoot = GetFragmentRoot;
    static readonly ElementFromPointCallback s_elementProviderFromPoint = ElementProviderFromPoint;
    static readonly GetProviderCallback s_getFocus = GetFocus;
    static readonly NoArgCallback s_invoke = Invoke;
    static readonly NoArgCallback s_toggle = Toggle;
    static readonly GetIntCallback s_getToggleState = GetToggleState;
    static readonly SetStringCallback s_setValueString = SetValueString;
    static readonly GetStringCallback s_getValueString = GetValueString;
    static readonly GetIntCallback s_getIsReadOnly = GetIsReadOnly;
    static readonly SetDoubleCallback s_setValueDouble = SetValueDouble;
    static readonly GetDoubleCallback s_getValueDouble = GetValueDouble;
    static readonly GetDoubleCallback s_getMaximum = GetMaximum;
    static readonly GetDoubleCallback s_getMinimum = GetMinimum;
    static readonly GetDoubleCallback s_getLargeChange = GetLargeChange;
    static readonly GetDoubleCallback s_getSmallChange = GetSmallChange;
    static readonly NoArgCallback s_expand = Expand;
    static readonly NoArgCallback s_collapse = Collapse;
    static readonly GetIntCallback s_getExpandCollapseState = GetExpandCollapseState;
    static readonly NoArgCallback s_select = Select;
    static readonly NoArgCallback s_addToSelection = AddToSelection;
    static readonly NoArgCallback s_removeFromSelection = RemoveFromSelection;
    static readonly GetIntCallback s_getIsSelected = GetIsSelected;
    static readonly GetProviderCallback s_getSelectionContainer = GetSelectionContainer;
    static readonly GetSafeArrayCallback s_getSelection = GetSelectionArray;
    static readonly GetIntCallback s_getCanSelectMultiple = GetCanSelectMultiple;
    static readonly GetIntCallback s_getIsSelectionRequired = GetIsSelectionRequired;
    static readonly GetItemCallback s_gridGetItem = GridGetItem;
    static readonly GetIntCallback s_getRowCount = GetRowCount;
    static readonly GetIntCallback s_getColumnCount = GetColumnCount;
    static readonly GetIntCallback s_getGridRow = GetGridRow;
    static readonly GetIntCallback s_getGridColumn = GetGridColumn;
    static readonly GetIntCallback s_getGridRowSpan = GetGridRowSpan;
    static readonly GetIntCallback s_getGridColumnSpan = GetGridColumnSpan;
    static readonly GetProviderCallback s_getContainingGrid = GetContainingGrid;
    static readonly NoArgCallback s_scrollIntoView = ScrollIntoViewAction;

    // ------------------------------------------------------------ vtable（进程生命周期内不释放）
    static readonly IntPtr s_simpleVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_getProviderOptions), Fn(s_getPatternProvider), Fn(s_getPropertyValue), Fn(s_getHostRawElementProvider));
    static readonly IntPtr s_fragmentVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_navigate), Fn(s_getRuntimeId), Fn(s_getBoundingRectangle), Fn(s_getEmbeddedFragmentRoots), Fn(s_setFocus), Fn(s_getFragmentRoot));
    static readonly IntPtr s_fragmentRootVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_elementProviderFromPoint), Fn(s_getFocus));
    static readonly IntPtr s_invokeVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_invoke));
    static readonly IntPtr s_toggleVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_toggle), Fn(s_getToggleState));
    static readonly IntPtr s_valueVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_setValueString), Fn(s_getValueString), Fn(s_getIsReadOnly));
    static readonly IntPtr s_rangeValueVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_setValueDouble), Fn(s_getValueDouble), Fn(s_getIsReadOnly), Fn(s_getMaximum), Fn(s_getMinimum), Fn(s_getLargeChange), Fn(s_getSmallChange));
    static readonly IntPtr s_expandCollapseVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_expand), Fn(s_collapse), Fn(s_getExpandCollapseState));
    static readonly IntPtr s_selectionItemVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_select), Fn(s_addToSelection), Fn(s_removeFromSelection), Fn(s_getIsSelected), Fn(s_getSelectionContainer));
    static readonly IntPtr s_selectionVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_getSelection), Fn(s_getCanSelectMultiple), Fn(s_getIsSelectionRequired));
    static readonly IntPtr s_gridVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_gridGetItem), Fn(s_getRowCount), Fn(s_getColumnCount));
    static readonly IntPtr s_gridItemVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_getGridRow), Fn(s_getGridColumn), Fn(s_getGridRowSpan), Fn(s_getGridColumnSpan), Fn(s_getContainingGrid));
    static readonly IntPtr s_scrollItemVtable = Build(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_scrollIntoView));

    public static IntPtr Get(Win32ComInterfaceKind kind)
    {
        switch (kind)
        {
            case Win32ComInterfaceKind.Simple: return s_simpleVtable;
            case Win32ComInterfaceKind.Fragment: return s_fragmentVtable;
            case Win32ComInterfaceKind.FragmentRoot: return s_fragmentRootVtable;
            case Win32ComInterfaceKind.Invoke: return s_invokeVtable;
            case Win32ComInterfaceKind.Toggle: return s_toggleVtable;
            case Win32ComInterfaceKind.Value: return s_valueVtable;
            case Win32ComInterfaceKind.RangeValue: return s_rangeValueVtable;
            case Win32ComInterfaceKind.ExpandCollapse: return s_expandCollapseVtable;
            case Win32ComInterfaceKind.SelectionItem: return s_selectionItemVtable;
            case Win32ComInterfaceKind.Selection: return s_selectionVtable;
            case Win32ComInterfaceKind.Grid: return s_gridVtable;
            case Win32ComInterfaceKind.GridItem: return s_gridItemVtable;
            case Win32ComInterfaceKind.ScrollItem: return s_scrollItemVtable;
            default: return IntPtr.Zero;
        }
    }

    /// <summary>IID → 接口种类。IRawElementProviderSimple / IUnknown 统一到 Simple（COM 标识）。</summary>
    public static Win32ComInterfaceKind? KindForIid(Guid iid)
    {
        if (iid == Win32UiaGuids.IUnknown || iid == Win32UiaGuids.IRawElementProviderSimple)
            return Win32ComInterfaceKind.Simple;
        if (iid == Win32UiaGuids.IRawElementProviderFragment) return Win32ComInterfaceKind.Fragment;
        if (iid == Win32UiaGuids.IRawElementProviderFragmentRoot) return Win32ComInterfaceKind.FragmentRoot;
        if (iid == Win32UiaGuids.IInvokeProvider) return Win32ComInterfaceKind.Invoke;
        if (iid == Win32UiaGuids.IToggleProvider) return Win32ComInterfaceKind.Toggle;
        if (iid == Win32UiaGuids.IValueProvider) return Win32ComInterfaceKind.Value;
        if (iid == Win32UiaGuids.IRangeValueProvider) return Win32ComInterfaceKind.RangeValue;
        if (iid == Win32UiaGuids.IExpandCollapseProvider) return Win32ComInterfaceKind.ExpandCollapse;
        if (iid == Win32UiaGuids.ISelectionItemProvider) return Win32ComInterfaceKind.SelectionItem;
        if (iid == Win32UiaGuids.ISelectionProvider) return Win32ComInterfaceKind.Selection;
        if (iid == Win32UiaGuids.IGridProvider) return Win32ComInterfaceKind.Grid;
        if (iid == Win32UiaGuids.IGridItemProvider) return Win32ComInterfaceKind.GridItem;
        if (iid == Win32UiaGuids.IScrollItemProvider) return Win32ComInterfaceKind.ScrollItem;
        return null;
    }

    /// <summary>
    /// 取委托的原生函数指针。泛型重载让调用点静态保留委托类型：CLR 与 NativeAOT 都能生成反向
    /// P/Invoke 存根（非泛型重载类型被擦除，在 NativeAOT 下不可用）。所有回调签名均为纯指针/blittable，
    /// 封送存根可以静态生成。
    /// </summary>
    static IntPtr Fn<T>(T method) where T : Delegate =>
        Marshal.GetFunctionPointerForDelegate(method);

    static IntPtr Build(params IntPtr[] methods)
    {
        var pointer = Marshal.AllocHGlobal(methods.Length * IntPtr.Size);
        for (int i = 0; i < methods.Length; i++)
            Marshal.WriteIntPtr(pointer, i * IntPtr.Size, methods[i]);
        return pointer;
    }

    static Win32UiaNode Node(IntPtr self)
    {
        var node = (Win32UiaNode)Win32ComProvider.FromPointer(self);
        // 所有从 UIA 进入 provider 的 COM 调用都经过这里：视为客户端仍在交互。
        node.MarkClientActive();
        return node;
    }

    delegate int NodeOutPtrAction(Win32UiaNode node, out IntPtr value);
    delegate int NodeOutIntAction(Win32UiaNode node, out int value);
    delegate int NodeOutDoubleAction(Win32UiaNode node, out double value);

    static int InvokeOutPtr(IntPtr self, IntPtr* output, NodeOutPtrAction action)
    {
        if (output == null) return Win32UiaNative.E_POINTER;
        *output = IntPtr.Zero;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return action(Node(self), out *output); }
        catch { *output = IntPtr.Zero; return Win32UiaNative.E_FAIL; }
    }

    static int InvokeOutInt(IntPtr self, int* output, int fallback, NodeOutIntAction action)
    {
        if (output == null) return Win32UiaNative.E_POINTER;
        *output = fallback;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return action(Node(self), out *output); }
        catch { *output = fallback; return Win32UiaNative.E_FAIL; }
    }

    static int InvokeOutDouble(IntPtr self, double* output, NodeOutDoubleAction action)
    {
        if (output == null) return Win32UiaNative.E_POINTER;
        *output = 0;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return action(Node(self), out *output); }
        catch { *output = 0; return Win32UiaNative.E_FAIL; }
    }

    static int InvokeNoArg(IntPtr self, Func<Win32UiaNode, int> action)
    {
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return action(Node(self)); }
        catch { return Win32UiaNative.E_FAIL; }
    }

    // ------------------------------------------------------------ IUnknown
    static int QueryInterface(IntPtr self, Guid* iid, IntPtr* interfacePointer)
    {
        if (interfacePointer == null) return Win32UiaNative.E_POINTER;
        *interfacePointer = IntPtr.Zero;
        if (self == IntPtr.Zero || iid == null) return Win32UiaNative.E_INVALIDARG;
        try
        {
            return Win32ComProvider.FromPointer(self).QueryInterfaceCore(ref *iid, out *interfacePointer);
        }
        catch { *interfacePointer = IntPtr.Zero; return Win32UiaNative.E_FAIL; }
    }

    static uint AddRef(IntPtr self)
    {
        if (self == IntPtr.Zero) return 0;
        try { return Win32ComProvider.FromPointer(self).AddRefCore(); }
        catch { return 0; }
    }

    static uint Release(IntPtr self)
    {
        if (self == IntPtr.Zero) return 0;
        try { return Win32ComProvider.FromPointer(self).ReleaseCore(); }
        catch { return 0; }
    }

    // ------------------------------------------------------------ IRawElementProviderSimple
    static int GetProviderOptions(IntPtr self, int* value)
    {
        if (value == null) return Win32UiaNative.E_POINTER;
        *value = Win32UiaConstants.ProviderOptionsServerSide;
        return Win32UiaNative.S_OK;
    }

    static int GetHostRawElementProvider(IntPtr self, IntPtr* provider) =>
        InvokeOutPtr(self, provider, static (Win32UiaNode n, out IntPtr p) => n.GetHostRawElementProvider(out p));

    static int GetPatternProvider(IntPtr self, int patternId, IntPtr* provider)
    {
        if (provider == null) return Win32UiaNative.E_POINTER;
        *provider = IntPtr.Zero;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).GetPatternProvider(patternId, out *provider); }
        catch { *provider = IntPtr.Zero; return Win32UiaNative.E_FAIL; }
    }

    static int GetPropertyValue(IntPtr self, int propertyId, Win32UiaVariant* value)
    {
        if (value == null) return Win32UiaNative.E_POINTER;
        *value = default;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).GetPropertyValue(propertyId, value); }
        catch { *value = default; return Win32UiaNative.E_FAIL; }
    }

    // ------------------------------------------------------------ IRawElementProviderFragment
    static int Navigate(IntPtr self, int direction, IntPtr* provider)
    {
        if (provider == null) return Win32UiaNative.E_POINTER;
        *provider = IntPtr.Zero;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).Navigate(direction, out *provider); }
        catch { *provider = IntPtr.Zero; return Win32UiaNative.E_FAIL; }
    }

    static int GetRuntimeId(IntPtr self, IntPtr* array) =>
        InvokeOutPtr(self, array, static (Win32UiaNode n, out IntPtr a) => n.GetRuntimeId(out a));

    static int GetBoundingRectangle(IntPtr self, Win32UiaRect* rect)
    {
        if (rect == null) return Win32UiaNative.E_POINTER;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).GetBoundingRectangle(rect); }
        catch { return Win32UiaNative.E_FAIL; }
    }

    static int GetEmbeddedFragmentRoots(IntPtr self, IntPtr* array)
    {
        if (array == null) return Win32UiaNative.E_POINTER;
        *array = IntPtr.Zero;
        return Win32UiaNative.S_OK;
    }

    static int SetFocus(IntPtr self) =>
        InvokeNoArg(self, static n => n.SetFocus());

    static int GetFragmentRoot(IntPtr self, IntPtr* provider) =>
        InvokeOutPtr(self, provider, static (Win32UiaNode n, out IntPtr p) => n.GetFragmentRoot(out p));

    // ------------------------------------------------------------ IRawElementProviderFragmentRoot
    static int ElementProviderFromPoint(IntPtr self, double x, double y, IntPtr* provider)
    {
        if (provider == null) return Win32UiaNative.E_POINTER;
        *provider = IntPtr.Zero;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).ElementProviderFromPoint(x, y, out *provider); }
        catch { *provider = IntPtr.Zero; return Win32UiaNative.E_FAIL; }
    }

    static int GetFocus(IntPtr self, IntPtr* provider) =>
        InvokeOutPtr(self, provider, static (Win32UiaNode n, out IntPtr p) => n.GetFocus(out p));

    // ------------------------------------------------------------ IInvokeProvider
    static int Invoke(IntPtr self) =>
        InvokeNoArg(self, static n => n.Invoke());

    // ------------------------------------------------------------ IToggleProvider
    static int Toggle(IntPtr self) =>
        InvokeNoArg(self, static n => n.Toggle());

    static int GetToggleState(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetToggleState(out v));

    // ------------------------------------------------------------ IValueProvider
    static int SetValueString(IntPtr self, char* value)
    {
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try
        {
            string text = value == null ? "" : Marshal.PtrToStringUni((IntPtr)value) ?? "";
            return Node(self).SetValue(text);
        }
        catch { return Win32UiaNative.E_FAIL; }
    }

    static int GetValueString(IntPtr self, IntPtr* value) =>
        InvokeOutPtr(self, value, static (Win32UiaNode n, out IntPtr v) => n.GetValue(out v));

    static int GetIsReadOnly(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetIsReadOnly(out v));

    // ------------------------------------------------------------ IRangeValueProvider
    static int SetValueDouble(IntPtr self, double value)
    {
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).SetRangeValue(value); }
        catch { return Win32UiaNative.E_FAIL; }
    }

    static int GetValueDouble(IntPtr self, double* value) =>
        InvokeOutDouble(self, value, static (Win32UiaNode n, out double v) => n.GetRangeValue(out v));

    static int GetMaximum(IntPtr self, double* value) =>
        InvokeOutDouble(self, value, static (Win32UiaNode n, out double v) => n.GetRangeMaximum(out v));

    static int GetMinimum(IntPtr self, double* value) =>
        InvokeOutDouble(self, value, static (Win32UiaNode n, out double v) => n.GetRangeMinimum(out v));

    static int GetLargeChange(IntPtr self, double* value) =>
        InvokeOutDouble(self, value, static (Win32UiaNode n, out double v) => n.GetRangeLargeChange(out v));

    static int GetSmallChange(IntPtr self, double* value) =>
        InvokeOutDouble(self, value, static (Win32UiaNode n, out double v) => n.GetRangeSmallChange(out v));

    // ------------------------------------------------------------ IExpandCollapseProvider
    static int Expand(IntPtr self) =>
        InvokeNoArg(self, static n => n.Expand());

    static int Collapse(IntPtr self) =>
        InvokeNoArg(self, static n => n.Collapse());

    static int GetExpandCollapseState(IntPtr self, int* value) =>
        InvokeOutInt(self, value, Win32UiaConstants.ExpandCollapseStateLeafNode,
            static (Win32UiaNode n, out int v) => n.GetExpandCollapseState(out v));

    // ------------------------------------------------------------ ISelectionItemProvider
    static int Select(IntPtr self) =>
        InvokeNoArg(self, static n => n.Select());

    static int AddToSelection(IntPtr self) =>
        InvokeNoArg(self, static n => n.AddToSelection());

    static int RemoveFromSelection(IntPtr self) =>
        InvokeNoArg(self, static n => n.RemoveFromSelection());

    static int GetIsSelected(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetIsSelected(out v));

    static int GetSelectionContainer(IntPtr self, IntPtr* provider) =>
        InvokeOutPtr(self, provider, static (Win32UiaNode n, out IntPtr p) => n.GetSelectionContainer(out p));

    // ------------------------------------------------------------ ISelectionProvider
    static int GetSelectionArray(IntPtr self, IntPtr* array) =>
        InvokeOutPtr(self, array, static (Win32UiaNode n, out IntPtr a) => n.GetSelectionArray(out a));

    static int GetCanSelectMultiple(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetCanSelectMultiple(out v));

    static int GetIsSelectionRequired(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetIsSelectionRequired(out v));

    // ------------------------------------------------------------ IGridProvider
    static int GridGetItem(IntPtr self, int row, int column, IntPtr* provider)
    {
        if (provider == null) return Win32UiaNative.E_POINTER;
        *provider = IntPtr.Zero;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).GridGetItem(row, column, out *provider); }
        catch { *provider = IntPtr.Zero; return Win32UiaNative.E_FAIL; }
    }

    static int GetRowCount(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetRowCount(out v));

    static int GetColumnCount(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetColumnCount(out v));

    // ------------------------------------------------------------ IGridItemProvider
    static int GetGridRow(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetGridRow(out v));

    static int GetGridColumn(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetGridColumn(out v));

    static int GetGridRowSpan(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 1, static (Win32UiaNode n, out int v) => n.GetGridRowSpan(out v));

    static int GetGridColumnSpan(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 1, static (Win32UiaNode n, out int v) => n.GetGridColumnSpan(out v));

    static int GetContainingGrid(IntPtr self, IntPtr* provider) =>
        InvokeOutPtr(self, provider, static (Win32UiaNode n, out IntPtr p) => n.GetContainingGrid(out p));

    // ------------------------------------------------------------ IScrollItemProvider
    static int ScrollIntoViewAction(IntPtr self) =>
        InvokeNoArg(self, static n => n.ScrollIntoViewAction());
}
