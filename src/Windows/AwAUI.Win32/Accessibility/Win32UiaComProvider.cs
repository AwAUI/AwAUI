using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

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
    GCHandle _handle;
    readonly object _gate = new();
    readonly System.Collections.Generic.Dictionary<Win32ComInterfaceKind, IntPtr> _blocks = new();
    int _refCount = 1; // 桥持有的一枚引用
    bool _freed;

    protected Win32ComProvider()
    {
        _handle = GCHandle.Alloc(this, GCHandleType.Normal);
    }

    internal bool HasNativeBlocks
    {
        get
        {
            lock (_gate) return !_freed && _blocks.Count > 0;
        }
    }

    /// <summary>是否支持某个接口（由派生类按节点模式决定）。</summary>
    protected internal abstract bool SupportsInterface(Win32ComInterfaceKind kind);

    /// <summary>返回接口块指针；<paramref name="addRef"/> 为 true 时按 COM 约定增加引用。</summary>
    internal IntPtr GetInterfacePointer(Win32ComInterfaceKind kind, bool addRef)
    {
        lock (_gate)
        {
            if (_freed || Volatile.Read(ref _refCount) <= 0) return IntPtr.Zero;
            if (!SupportsInterface(kind)) return IntPtr.Zero;
            if (addRef && !TryAddRefCore(out _)) return IntPtr.Zero;
            if (!_blocks.TryGetValue(kind, out var block))
            {
                var vtable = Win32UiaVtables.Get(kind);
                block = Marshal.AllocHGlobal(IntPtr.Size * 2);
                Marshal.WriteIntPtr(block, 0, vtable);
                Marshal.WriteIntPtr(block, IntPtr.Size, GCHandle.ToIntPtr(_handle));
                _blocks.Add(kind, block);
            }
            return block;
        }
    }

    /// <summary>释放桥持有的那一枚引用（节点被移出语义树时调用）。</summary>
    internal void ReleaseBridgeReference()
    {
        ReleaseCore();
    }

    bool TryAddRefCore(out uint newCount)
    {
        while (true)
        {
            int current = Volatile.Read(ref _refCount);
            if (current <= 0)
            {
                newCount = 0;
                return false;
            }
            int next = current + 1;
            if (Interlocked.CompareExchange(ref _refCount, next, current) == current)
            {
                newCount = (uint)next;
                return true;
            }
        }
    }

    internal uint AddRefCore() => TryAddRefCore(out uint count) ? count : 0u;

    internal uint ReleaseCore()
    {
        while (true)
        {
            int current = Volatile.Read(ref _refCount);
            if (current <= 0) return 0u;
            int next = current - 1;
            if (Interlocked.CompareExchange(ref _refCount, next, current) != current) continue;
            if (next == 0) FreeNative();
            return (uint)next;
        }
    }

    void FreeNative()
    {
        lock (_gate)
        {
            if (_freed) return;
            _freed = true;
            foreach (var block in _blocks.Values) Marshal.FreeHGlobal(block);
            _blocks.Clear();
            if (_handle.IsAllocated) _handle.Free();
        }
    }

    internal static void ReleasePointer(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero) return;
        FromPointer(pointer).ReleaseCore();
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

/// <summary>所有 provider 接口的 vtable 与静态回调。回调使用 UnmanagedCallersOnly 函数指针，不依赖运行时动态反向 P/Invoke 存根。</summary>
internal static unsafe class Win32UiaVtables
{
    // ------------------------------------------------------------ vtable（进程生命周期内不释放）
    static readonly IntPtr s_simpleVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), Fn(&GetProviderOptions), Fn(&GetPatternProvider), Fn(&GetPropertyValue), Fn(&GetHostRawElementProvider));
    static readonly IntPtr s_fragmentVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), Fn(&Navigate), Fn(&GetRuntimeId), Fn(&GetBoundingRectangle), Fn(&GetEmbeddedFragmentRoots), Fn(&SetFocus), Fn(&GetFragmentRoot));
    static readonly IntPtr s_fragmentRootVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, double, double, IntPtr*, int>)&ElementProviderFromPoint, Fn(&GetFocus));
    static readonly IntPtr s_invokeVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), Fn(&Invoke));
    static readonly IntPtr s_toggleVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), Fn(&Toggle), Fn(&GetToggleState));
    static readonly IntPtr s_valueVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), Fn(&SetValueString), Fn(&GetValueString), Fn(&GetIsReadOnly));
    static readonly IntPtr s_rangeValueVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), Fn(&SetValueDouble), Fn(&GetValueDouble), Fn(&GetIsReadOnly), Fn(&GetMaximum), Fn(&GetMinimum), Fn(&GetLargeChange), Fn(&GetSmallChange));
    static readonly IntPtr s_expandCollapseVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), Fn(&Expand), Fn(&Collapse), Fn(&GetExpandCollapseState));
    static readonly IntPtr s_selectionItemVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), Fn(&Select), Fn(&AddToSelection), Fn(&RemoveFromSelection), Fn(&GetIsSelected), Fn(&GetSelectionContainer));
    static readonly IntPtr s_selectionVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), Fn(&GetSelectionArray), Fn(&GetCanSelectMultiple), Fn(&GetIsSelectionRequired));
    static readonly IntPtr s_gridVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)&GridGetItem, Fn(&GetRowCount), Fn(&GetColumnCount));
    static readonly IntPtr s_gridItemVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), Fn(&GetGridRow), Fn(&GetGridColumn), Fn(&GetGridRowSpan), Fn(&GetGridColumnSpan), Fn(&GetContainingGrid));
    static readonly IntPtr s_scrollItemVtable = Build(
        Fn(&QueryInterface), Fn(&AddRef), Fn(&Release), Fn(&ScrollIntoViewAction));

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

    // 强类型函数指针重载：方法组在调用点解析到唯一签名，CLR 与 NativeAOT 都不需要动态封送存根。
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, uint> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, int> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, int*, int> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, double*, int> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, int, Win32UiaVariant*, int> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, Win32UiaRect*, int> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, char*, int> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, double, int> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int> method) => (IntPtr)method;
    static IntPtr Fn(delegate* unmanaged[Stdcall]<IntPtr, double, double, IntPtr*, int> method) => (IntPtr)method;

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
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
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

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint AddRef(IntPtr self)
    {
        if (self == IntPtr.Zero) return 0;
        try { return Win32ComProvider.FromPointer(self).AddRefCore(); }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint Release(IntPtr self)
    {
        if (self == IntPtr.Zero) return 0;
        try { return Win32ComProvider.FromPointer(self).ReleaseCore(); }
        catch { return 0; }
    }

    // ------------------------------------------------------------ IRawElementProviderSimple
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetProviderOptions(IntPtr self, int* value)
    {
        if (value == null) return Win32UiaNative.E_POINTER;
        *value = Win32UiaConstants.ProviderOptionsServerSide;
        return Win32UiaNative.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetHostRawElementProvider(IntPtr self, IntPtr* provider) =>
        InvokeOutPtr(self, provider, static (Win32UiaNode n, out IntPtr p) => n.GetHostRawElementProvider(out p));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetPatternProvider(IntPtr self, int patternId, IntPtr* provider)
    {
        if (provider == null) return Win32UiaNative.E_POINTER;
        *provider = IntPtr.Zero;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).GetPatternProvider(patternId, out *provider); }
        catch { *provider = IntPtr.Zero; return Win32UiaNative.E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetPropertyValue(IntPtr self, int propertyId, Win32UiaVariant* value)
    {
        if (value == null) return Win32UiaNative.E_POINTER;
        *value = default;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).GetPropertyValue(propertyId, value); }
        catch { *value = default; return Win32UiaNative.E_FAIL; }
    }

    // ------------------------------------------------------------ IRawElementProviderFragment
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int Navigate(IntPtr self, int direction, IntPtr* provider)
    {
        if (provider == null) return Win32UiaNative.E_POINTER;
        *provider = IntPtr.Zero;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).Navigate(direction, out *provider); }
        catch { *provider = IntPtr.Zero; return Win32UiaNative.E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetRuntimeId(IntPtr self, IntPtr* array) =>
        InvokeOutPtr(self, array, static (Win32UiaNode n, out IntPtr a) => n.GetRuntimeId(out a));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetBoundingRectangle(IntPtr self, Win32UiaRect* rect)
    {
        if (rect == null) return Win32UiaNative.E_POINTER;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).GetBoundingRectangle(rect); }
        catch { return Win32UiaNative.E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetEmbeddedFragmentRoots(IntPtr self, IntPtr* array)
    {
        if (array == null) return Win32UiaNative.E_POINTER;
        *array = IntPtr.Zero;
        return Win32UiaNative.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int SetFocus(IntPtr self) =>
        InvokeNoArg(self, static n => n.SetFocus());

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetFragmentRoot(IntPtr self, IntPtr* provider) =>
        InvokeOutPtr(self, provider, static (Win32UiaNode n, out IntPtr p) => n.GetFragmentRoot(out p));

    // ------------------------------------------------------------ IRawElementProviderFragmentRoot
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int ElementProviderFromPoint(IntPtr self, double x, double y, IntPtr* provider)
    {
        if (provider == null) return Win32UiaNative.E_POINTER;
        *provider = IntPtr.Zero;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).ElementProviderFromPoint(x, y, out *provider); }
        catch { *provider = IntPtr.Zero; return Win32UiaNative.E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetFocus(IntPtr self, IntPtr* provider) =>
        InvokeOutPtr(self, provider, static (Win32UiaNode n, out IntPtr p) => n.GetFocus(out p));

    // ------------------------------------------------------------ IInvokeProvider
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int Invoke(IntPtr self) =>
        InvokeNoArg(self, static n => n.Invoke());

    // ------------------------------------------------------------ IToggleProvider
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int Toggle(IntPtr self) =>
        InvokeNoArg(self, static n => n.Toggle());

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetToggleState(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetToggleState(out v));

    // ------------------------------------------------------------ IValueProvider
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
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

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetValueString(IntPtr self, IntPtr* value) =>
        InvokeOutPtr(self, value, static (Win32UiaNode n, out IntPtr v) => n.GetValue(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetIsReadOnly(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetIsReadOnly(out v));

    // ------------------------------------------------------------ IRangeValueProvider
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int SetValueDouble(IntPtr self, double value)
    {
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).SetRangeValue(value); }
        catch { return Win32UiaNative.E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetValueDouble(IntPtr self, double* value) =>
        InvokeOutDouble(self, value, static (Win32UiaNode n, out double v) => n.GetRangeValue(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetMaximum(IntPtr self, double* value) =>
        InvokeOutDouble(self, value, static (Win32UiaNode n, out double v) => n.GetRangeMaximum(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetMinimum(IntPtr self, double* value) =>
        InvokeOutDouble(self, value, static (Win32UiaNode n, out double v) => n.GetRangeMinimum(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetLargeChange(IntPtr self, double* value) =>
        InvokeOutDouble(self, value, static (Win32UiaNode n, out double v) => n.GetRangeLargeChange(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetSmallChange(IntPtr self, double* value) =>
        InvokeOutDouble(self, value, static (Win32UiaNode n, out double v) => n.GetRangeSmallChange(out v));

    // ------------------------------------------------------------ IExpandCollapseProvider
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int Expand(IntPtr self) =>
        InvokeNoArg(self, static n => n.Expand());

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int Collapse(IntPtr self) =>
        InvokeNoArg(self, static n => n.Collapse());

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetExpandCollapseState(IntPtr self, int* value) =>
        InvokeOutInt(self, value, Win32UiaConstants.ExpandCollapseStateLeafNode,
            static (Win32UiaNode n, out int v) => n.GetExpandCollapseState(out v));

    // ------------------------------------------------------------ ISelectionItemProvider
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int Select(IntPtr self) =>
        InvokeNoArg(self, static n => n.Select());

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int AddToSelection(IntPtr self) =>
        InvokeNoArg(self, static n => n.AddToSelection());

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int RemoveFromSelection(IntPtr self) =>
        InvokeNoArg(self, static n => n.RemoveFromSelection());

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetIsSelected(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetIsSelected(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetSelectionContainer(IntPtr self, IntPtr* provider) =>
        InvokeOutPtr(self, provider, static (Win32UiaNode n, out IntPtr p) => n.GetSelectionContainer(out p));

    // ------------------------------------------------------------ ISelectionProvider
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetSelectionArray(IntPtr self, IntPtr* array) =>
        InvokeOutPtr(self, array, static (Win32UiaNode n, out IntPtr a) => n.GetSelectionArray(out a));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetCanSelectMultiple(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetCanSelectMultiple(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetIsSelectionRequired(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetIsSelectionRequired(out v));

    // ------------------------------------------------------------ IGridProvider
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GridGetItem(IntPtr self, int row, int column, IntPtr* provider)
    {
        if (provider == null) return Win32UiaNative.E_POINTER;
        *provider = IntPtr.Zero;
        if (self == IntPtr.Zero) return Win32UiaNative.E_INVALIDARG;
        try { return Node(self).GridGetItem(row, column, out *provider); }
        catch { *provider = IntPtr.Zero; return Win32UiaNative.E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetRowCount(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetRowCount(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetColumnCount(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetColumnCount(out v));

    // ------------------------------------------------------------ IGridItemProvider
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetGridRow(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetGridRow(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetGridColumn(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 0, static (Win32UiaNode n, out int v) => n.GetGridColumn(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetGridRowSpan(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 1, static (Win32UiaNode n, out int v) => n.GetGridRowSpan(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetGridColumnSpan(IntPtr self, int* value) =>
        InvokeOutInt(self, value, 1, static (Win32UiaNode n, out int v) => n.GetGridColumnSpan(out v));

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetContainingGrid(IntPtr self, IntPtr* provider) =>
        InvokeOutPtr(self, provider, static (Win32UiaNode n, out IntPtr p) => n.GetContainingGrid(out p));

    // ------------------------------------------------------------ IScrollItemProvider
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int ScrollIntoViewAction(IntPtr self) =>
        InvokeNoArg(self, static n => n.ScrollIntoViewAction());
}
