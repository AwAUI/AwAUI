using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using AwAUI.Platform;
using static AwAUI.Win32.Win32UiaNative;

namespace AwAUI.Win32;

/// <summary>
/// Win32 UI Automation 桥（design/10、design/04）：把语义树快照映射成一棵 COM provider 树，
/// 响应 WM_GETOBJECT，并把辅助技术发起的动作封送回 UI 线程。
/// </summary>
internal sealed unsafe class Win32AccessibilityBridge : AccessibilityBridge
{
    static readonly object s_logGate = new();
    static volatile bool s_available = true;
    static readonly Lazy<bool> s_enabled = new(ReadEnabled);
    static volatile bool s_uiaInitialized;

    readonly Win32Platform? _platform;
    readonly Win32Window? _window;
    readonly Win32AccessibilityProviderCore _core = new();
    readonly object _providersGate = new();
    readonly Dictionary<int, Win32UiaNode> _providers = new();

    volatile bool _disposed;
    volatile bool _providerExposed;
    bool _inGetObject;
    IntPtr _hwnd;

    // 客户端探测：NeedsUpdates 每个渲染帧都会被查询，UiaClientsAreListening 不宜每帧调用。
    static readonly long ListeningCheckInterval = (long)(Stopwatch.Frequency * 0.5);
    static readonly long ClientActivityHold = (long)(Stopwatch.Frequency * 10.0);
    const int MaxPropertyEventsPerUpdate = 32;

    long _lastClientActivityTicks;
    long _listeningCheckedTicks;
    bool _listening;
    long _lastSnapshotVersion = -1;
    AccessibilitySnapshot? _pendingSnapshot;
    bool _updatePosted;

    internal Win32AccessibilityBridge(Win32Platform platform, Win32Window window)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _window = window ?? throw new ArgumentNullException(nameof(window));
        EnsureUiaInitialized();
        _core.ActionHandler = ExecuteAction;
    }

    Win32AccessibilityBridge()
    {
        _core.ActionHandler = ExecuteAction;
    }

    /// <summary>纯单元测试用：不依赖 Win32 窗口/平台与 uiautomationcore.dll，直接构建 COM provider 树验证 vtable。</summary>
    internal static Win32AccessibilityBridge CreateForTesting() => new();

    /// <summary>单元测试用：不经 UIA 事件加载快照到核心索引并刷新 provider。</summary>
    internal void LoadSnapshotForTesting(AccessibilitySnapshot snapshot)
    {
        _providerExposed = true;
        UpdateCore(snapshot, raiseEvents: false);
    }

    [FeatureSwitchDefinition("AwAUI.Win32.Accessibility.Enabled")]
    internal static bool FeatureEnabled { get; } =
        !AppContext.TryGetSwitch("AwAUI.Win32.Accessibility.Enabled", out bool enabled) || enabled;

    /// <summary>环境变量 <c>AWAUI_WIN32_UIA=0</c> 关闭桥；UIA 调用失败会全局关闭。</summary>
    internal static bool IsEnabled => FeatureEnabled && s_available && s_enabled.Value;

    /// <summary>配置是否启用（不读取运行时失败标记，也不触发 <see cref="s_enabled"/> 缓存）。</summary>
    internal static bool IsConfiguredEnabled => FeatureEnabled && ReadEnabled();

    /// <summary>
    /// 没有辅助技术客户端时跳过语义树重建与推送。读屏器 / 自动化工具注册了 UIA 事件时由
    /// <c>UiaClientsAreListening</c> 报告；只按需查询节点的客户端由最近的 provider 请求保持 10 秒。
    /// </summary>
    public override bool NeedsUpdates
    {
        get
        {
            if (!IsEnabled || !_providerExposed) return false;
            long now = Stopwatch.GetTimestamp();
            if (now - Interlocked.Read(ref _lastClientActivityTicks) < ClientActivityHold) return true;
            if (now - _listeningCheckedTicks >= ListeningCheckInterval)
            {
                _listeningCheckedTicks = now;
                _listening = QueryClientsListening();
            }
            return _listening;
        }
    }

    static bool QueryClientsListening()
    {
        try
        {
            return UiaClientsAreListening() != 0;
        }
        catch (Exception)
        {
            // 查询失败时宁可多更新，也不能让辅助技术读到过期数据。
            return true;
        }
    }

    /// <summary>记录一次来自辅助技术的 UIA 调用（provider 属性、导航、动作）。</summary>
    internal void MarkClientActive()
    {
        _providerExposed = true;
        Interlocked.Exchange(ref _lastClientActivityTicks, Stopwatch.GetTimestamp());
    }
    internal static bool IsRootObjectRequest(IntPtr lParam) =>
        unchecked((int)lParam.ToInt64()) == Win32UiaConstants.RootObjectId;

    internal Win32AccessibilityProviderCore Core => _core;
    internal int RootId => _core.RootId;

    /// <summary>窗口句柄（根节点的 HostRawElementProvider 需要它）。</summary>
    internal IntPtr WindowHandle => _hwnd;

    static bool ReadEnabled()
    {
        var value = Environment.GetEnvironmentVariable("AWAUI_WIN32_UIA");
        return !string.Equals(value, "0", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 在首个 WM_GETOBJECT 之前强制 UIA 完成进程内初始化。否则 STA 线程上 UiaReturnRawElementProvider
    /// 可能重入 WM_GETOBJECT（AccessKit issue #37 记录的 Windows 竞态），在窗口过程中造成递归初始化/崩溃。
    /// </summary>
    internal static void EnsureUiaInitialized()
    {
        if (s_uiaInitialized) return;
        try
        {
            var controlTypeProperty = new Guid("CA774FEA-28AC-4BC2-94CA-ACEC6D6C10A3");
            // AutomationIdentifierType_Property = 0。返回值不需要；调用本身足以让 uiautomationcore 初始化。
            _ = UiaLookupId(0, &controlTypeProperty);
            s_uiaInitialized = true;
        }
        catch (Exception e)
        {
            Disable(e);
        }
    }

    /// <summary>语义树快照更新（UI 线程）：按 Version 增量重建，并只对变化发事件。</summary>
    public override void Update(AccessibilitySnapshot snapshot)
    {
        if (_disposed || (_platform is not null && !IsEnabled) || !_providerExposed) return;
        // 帧绘制（WM_PAINT / LayoutCompleted）期间同步调用 UiaRaise* / UiaDisconnectProvider 会在 STA 线程进入 COM 模态循环，
        // 既可能阻塞渲染又可能重入 WndProc；推迟到当前帧结束后合并推送最新快照。
        if (_window is { IsInPaint: true } && _platform is not null)
        {
            _pendingSnapshot = snapshot;
            if (!_updatePosted)
            {
                _updatePosted = true;
                _platform.Dispatcher.Post(FlushPendingUpdate);
            }
            return;
        }
        _pendingSnapshot = null;
        UpdateCore(snapshot, raiseEvents: true);
    }

    void FlushPendingUpdate()
    {
        _updatePosted = false;
        if (_disposed || (_platform is not null && !IsEnabled) || !_providerExposed)
        {
            _pendingSnapshot = null;
            return;
        }
        if (_window is { IsInPaint: true } && _platform is not null)
        {
            if (_pendingSnapshot is not null)
            {
                _updatePosted = true;
                _platform.Dispatcher.Post(FlushPendingUpdate);
            }
            return;
        }
        var snapshot = _pendingSnapshot;
        _pendingSnapshot = null;
        if (snapshot is not null)
            UpdateCore(snapshot, raiseEvents: true);
    }

    void UpdateCore(AccessibilitySnapshot snapshot, bool raiseEvents)
    {
        if (_disposed || (_platform is not null && !IsEnabled) || !_providerExposed) return;
        if (!_core.TryUpdate(snapshot, out var previous)) return;
        _lastSnapshotVersion = snapshot.Version;
        var current = _core.Index;
        if (current is null) return;

        var disconnected = RefreshProviders(current);
        if (raiseEvents && disconnected is not null)
            DisconnectPointers(disconnected);
        else if (disconnected is not null)
            ReleasePointers(disconnected);

        if (raiseEvents && previous is not null)
        {
            var diff = Win32AccessibilityDiff.Compute(previous, current);
            RaiseEvents(diff, previous, current);
        }
    }

    List<IntPtr>? RefreshProviders(Win32AccessibilityIndex current)
    {
        List<IntPtr>? disconnected = null;
        lock (_providersGate)
        {
            foreach (var entry in current.Entries.Values)
            {
                if (!_providers.TryGetValue(entry.Id, out var provider))
                {
                    provider = new Win32UiaNode(this, entry.Id);
                    _providers.Add(entry.Id, provider);
                }
                provider.UpdateEntry(entry);
            }

            List<int>? stale = null;
            foreach (var pair in _providers)
            {
                if (current.TryGet(pair.Key, out _)) continue;
                (stale ??= new List<int>()).Add(pair.Key);
            }
            if (stale is null) return null;
            for (int i = 0; i < stale.Count; i++)
            {
                if (!_providers.TryGetValue(stale[i], out var provider)) continue;
                _providers.Remove(stale[i]);
                if (provider.HasNativeBlocks)
                {
                    var ptr = provider.GetInterfacePointer(Win32ComInterfaceKind.Simple, addRef: true);
                    if (ptr != IntPtr.Zero) (disconnected ??= new List<IntPtr>()).Add(ptr);
                }
                provider.Detach();
            }
        }
        return disconnected;
    }

    internal Win32UiaNode? GetProvider(int nodeId)
    {
        if (_disposed) return null;
        lock (_providersGate)
        {
            if (_providers.TryGetValue(nodeId, out var existing)) return existing;
            var entry = _core.GetEntry(nodeId);
            if (entry is null) return null;
            var provider = new Win32UiaNode(this, nodeId);
            provider.UpdateEntry(entry);
            _providers.Add(nodeId, provider);
            return provider;
        }
    }

    internal IntPtr GetProviderPointer(int nodeId, Win32ComInterfaceKind kind, bool addRef)
    {
        // 同一把锁内完成查找/创建与 AddRef，避免 UI 线程移除节点时与 UIA 线程竞争。
        // 注意：事件推送内部也会走这里，因此不在这里标记客户端活动（否则自身事件会不断续期）。
        lock (_providersGate)
        {
            var provider = GetProvider(nodeId);
            return provider?.GetInterfacePointer(kind, addRef) ?? IntPtr.Zero;
        }
    }

    internal IntPtr GetRootPointer(Win32ComInterfaceKind kind, bool addRef) =>
        GetProviderPointer(_core.RootId, kind, addRef);

    /// <summary>动作请求：UIA 线程 → 调度器 → UI 线程执行。</summary>
    internal bool RequestAction(int nodeId, AccessibilityActionKind action, string? value)
    {
        if (_disposed || !IsEnabled) return false;
        var entry = _core.GetEntry(nodeId);
        if (entry is null) return false;
        var request = new AccessibilityActionRequest(entry.StringId, action, value);

        if (_platform is null || _platform.Dispatcher.CheckAccess())
            return RaiseActionRequested(request);

        try
        {
            _platform.Dispatcher.Post(() =>
            {
                if (!_disposed) RaiseActionRequested(request);
            });
            return true;
        }
        catch (Exception e)
        {
            LogOnce("posting accessibility action failed: " + e.Message);
            return false;
        }
    }

    bool ExecuteAction(int nodeId, AccessibilityActionKind action, string? value) =>
        RequestAction(nodeId, action, value);

    /// <summary>客户区原点的屏幕物理像素与 DIP 客户区矩形（UI 线程调用）。</summary>
    internal void RefreshGeometry(IntPtr hwnd, double scale)
    {
        if (_disposed) return;
        _hwnd = hwnd;
        var origin = new Win32UiaPoint();
        try
        {
            if (hwnd == IntPtr.Zero || ClientToScreen(hwnd, ref origin) == 0)
            {
                origin.X = 0;
                origin.Y = 0;
            }
        }
        catch (Exception e)
        {
            LogOnce("ClientToScreen failed: " + e.Message);
            origin.X = 0;
            origin.Y = 0;
        }

        var size = _window?.ClientSize ?? default;
        _core.Geometry = new Win32AccessibilityClientGeometry((float)scale, origin.X, origin.Y);
        _core.ClientBounds = new Rect(0, 0, size.Width, size.Height);
    }

    /// <summary>WM_GETOBJECT：把根 provider 交给 UIA。失败返回 <see cref="IntPtr.Zero"/> 并记录。</summary>
    internal IntPtr HandleGetObject(IntPtr hwnd, IntPtr wParam, IntPtr lParam)
    {
        // 窗口过程是 native → managed 边界：任何逃逸异常都可能直接终结进程。UIA 出错时宁可关闭桥，
        // 也不能让异常穿过 WM_GETOBJECT。
        if (_inGetObject) return IntPtr.Zero;
        _inGetObject = true;
        try
        {
            return HandleGetObjectCore(hwnd, wParam, lParam);
        }
        catch (Exception e)
        {
            Disable(e);
            return IntPtr.Zero;
        }
        finally
        {
            _inGetObject = false;
        }
    }

    IntPtr HandleGetObjectCore(IntPtr hwnd, IntPtr wParam, IntPtr lParam)
    {
        if (_disposed || !IsEnabled) return IntPtr.Zero;
        if (hwnd != IntPtr.Zero) _hwnd = hwnd;
        _providerExposed = true;
        MarkClientActive();
        // 客户端首次接入：补齐没有客户端期间跳过的更新（WM_GETOBJECT 在 UI 线程上，可安全重建语义树，
        // 但不要在 WM_GETOBJECT 内同步触发 UiaRaise* 以免重入）。
        RefreshSnapshot();
        // 持有临时引用直到 UiaReturnRawElementProvider 返回，防止期间并发销毁造成悬空指针；
        // UiaReturnRawElementProvider 内部会自行 AddRef。
        var pointer = GetRootPointer(Win32ComInterfaceKind.Simple, addRef: true);
        if (pointer == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            var result = UiaReturnRawElementProvider(hwnd, wParam, lParam, pointer);
            if (result != IntPtr.Zero) return result;
            LogOnce("UiaReturnRawElementProvider returned 0");
        }
        catch (Exception e)
        {
            Disable(e);
        }
        finally
        {
            Win32ComProvider.ReleasePointer(pointer);
        }
        return IntPtr.Zero;
    }

    /// <summary>客户端出现时按需补推一版：此前因为 NeedsUpdates 为 false 而跳过的更新在这里补齐。</summary>
    void RefreshSnapshot()
    {
        var factory = SnapshotFactory;
        if (factory is null) return;
        AccessibilitySnapshot snapshot;
        try
        {
            snapshot = factory();
        }
        catch (Exception e)
        {
            Disable(e);
            return;
        }
        if (snapshot.Version != _lastSnapshotVersion) UpdateCore(snapshot, raiseEvents: false);
    }

    /// <summary>窗口获得焦点时通知 UIA 当前焦点元素（失去焦点由系统转到其他窗口处理）。</summary>
    internal void OnWindowFocusChanged(bool focused)
    {
        if (!focused || _disposed || !IsEnabled || !_providerExposed) return;
        int nodeId = _core.FindFocusedId(_core.RootId);
        if (nodeId < 0) return;
        RaiseAutomationEvent(nodeId, Win32UiaEventIds.AutomationFocusChanged);
    }

    void RaiseEvents(Win32AccessibilityDiff diff, Win32AccessibilityIndex previous, Win32AccessibilityIndex current)
    {
        for (int i = 0; i < diff.Structures.Count; i++) RaiseStructureChanged(diff.Structures[i]);
        if (diff.Properties.Count > MaxPropertyEventsPerUpdate)
        {
            if (_core.RootId >= 0)
                RaiseStructureChanged(new Win32AccessibilityStructureChange
                {
                    ParentId = _core.RootId,
                    ChangeType = Win32UiaConstants.StructureChangeChildrenInvalidated,
                    ChildIds = Array.Empty<int>(),
                });
        }
        else
        {
            for (int i = 0; i < diff.Properties.Count; i++)
                RaisePropertyChanged(diff.Properties[i], previous, current);
        }
        if (diff.FocusChanged) RaiseAutomationEvent(diff.FocusedNodeId, Win32UiaEventIds.AutomationFocusChanged);
        for (int i = 0; i < diff.Notifications.Count; i++) RaiseNotification(diff.Notifications[i]);
    }

    void RaiseStructureChanged(Win32AccessibilityStructureChange change)
    {
        var childIds = change.ChildIds ?? Array.Empty<int>();
        int targetNodeId = change.ParentId;
        int changeType = change.ChangeType;
        int[]? runtimeId = null;

        // UIA 规范：
        // - ChildAdded 必须在被添加的子节点上触发，并携带该单个子节点的 RuntimeId；多个新增改用 ChildrenBulkAdded（父节点，runtimeId=null）。
        // - ChildRemoved 在父节点上触发，携带单个被移除子节点的 RuntimeId；多个移除改用 ChildrenBulkRemoved（父节点，runtimeId=null）。
        // - ChildrenInvalidated / ChildrenBulkAdded / ChildrenBulkRemoved / ChildrenReordered 在父节点上触发，runtimeId 必须为 null。
        if (changeType == Win32UiaConstants.StructureChangeChildAdded)
        {
            if (childIds.Length == 1)
            {
                targetNodeId = childIds[0];
                runtimeId = new[] { Win32UiaConstants.AppendRuntimeId, childIds[0] };
            }
            else if (childIds.Length > 1)
            {
                changeType = Win32UiaConstants.StructureChangeChildrenBulkAdded;
            }
        }
        else if (changeType == Win32UiaConstants.StructureChangeChildRemoved)
        {
            if (childIds.Length == 1)
            {
                runtimeId = new[] { Win32UiaConstants.AppendRuntimeId, childIds[0] };
            }
            else if (childIds.Length > 1)
            {
                changeType = Win32UiaConstants.StructureChangeChildrenBulkRemoved;
            }
        }

        var pointer = GetProviderPointer(targetNodeId, Win32ComInterfaceKind.Simple, addRef: true);
        if (pointer == IntPtr.Zero) return;
        try
        {
            if (runtimeId is not null)
            {
                fixed (int* ids = runtimeId)
                    UiaRaiseStructureChangedEvent(pointer, changeType, ids, runtimeId.Length);
            }
            else
            {
                UiaRaiseStructureChangedEvent(pointer, changeType, null, 0);
            }
        }
        catch (Exception e)
        {
            LogOnce("UiaRaiseStructureChangedEvent failed: " + e.Message);
        }
        finally
        {
            Win32ComProvider.ReleasePointer(pointer);
        }
    }

    void RaisePropertyChanged(Win32AccessibilityPropertyChange change,
        Win32AccessibilityIndex previous, Win32AccessibilityIndex current)
    {
        var pointer = GetProviderPointer(change.NodeId, Win32ComInterfaceKind.Simple, addRef: true);
        if (pointer == IntPtr.Zero) return;
        var oldValue = ToVariant(ReadProperty(previous, change.NodeId, change.PropertyId), out var oldBstr);
        var newValue = ToVariant(ReadProperty(current, change.NodeId, change.PropertyId), out var newBstr);
        try
        {
            UiaRaiseAutomationPropertyChangedEvent(pointer, change.PropertyId, oldValue, newValue);
        }
        catch (Exception e)
        {
            LogOnce("UiaRaiseAutomationPropertyChangedEvent failed: " + e.Message);
        }
        finally
        {
            if (oldBstr != IntPtr.Zero) SysFreeString(oldBstr);
            if (newBstr != IntPtr.Zero) SysFreeString(newBstr);
            Win32ComProvider.ReleasePointer(pointer);
        }
    }

    void RaiseNotification(Win32AccessibilityNotification notification)
    {
        var pointer = GetProviderPointer(notification.NodeId, Win32ComInterfaceKind.Simple, addRef: true);
        if (pointer == IntPtr.Zero) return;
        var text = AllocBstr(notification.Text);
        try
        {
            int processing = notification.Politeness == AccessibilityPoliteness.Assertive
                ? Win32UiaConstants.NotificationProcessingImportantMostRecent
                : Win32UiaConstants.NotificationProcessingMostRecent;
            UiaRaiseNotificationEvent(pointer, Win32UiaConstants.NotificationKindOther, processing, text, IntPtr.Zero);
        }
        catch (EntryPointNotFoundException)
        {
            // Win10 1709 之前没有通知 API：退化为 Name 属性变化事件。
            RaiseNameFallback(pointer);
        }
        catch (Exception e)
        {
            LogOnce("UiaRaiseNotificationEvent failed: " + e.Message);
            RaiseNameFallback(pointer);
        }
        finally
        {
            if (text != IntPtr.Zero) SysFreeString(text);
            Win32ComProvider.ReleasePointer(pointer);
        }
    }

    static void RaiseNameFallback(IntPtr pointer)
    {
        try
        {
            UiaRaiseAutomationPropertyChangedEvent(pointer, Win32UiaPropertyIds.Name,
                Win32UiaVariant.Empty, Win32UiaVariant.Empty);
        }
        catch (Exception e)
        {
            LogOnce("name fallback event failed: " + e.Message);
        }
    }

    void RaiseAutomationEvent(int nodeId, int eventId)
    {
        if (nodeId < 0) return;
        var pointer = GetProviderPointer(nodeId, Win32ComInterfaceKind.Simple, addRef: true);
        if (pointer == IntPtr.Zero) return;
        try
        {
            UiaRaiseAutomationEvent(pointer, eventId);
        }
        catch (Exception e)
        {
            LogOnce("UiaRaiseAutomationEvent failed: " + e.Message);
        }
        finally
        {
            Win32ComProvider.ReleasePointer(pointer);
        }
    }

    Win32AccessibilityValue ReadProperty(Win32AccessibilityIndex index, int nodeId, int propertyId)
    {
        // 事件只使用当前桥的几何；属性事件的值主要用于日志/调试，客户端会重新查询。
        return GetProperty(index, nodeId, propertyId);
    }

    Win32AccessibilityValue GetProperty(Win32AccessibilityIndex index, int nodeId, int propertyId) =>
        Win32AccessibilityPropertyReader.GetProperty(index, nodeId, propertyId, _core.Geometry, _core.ClientBounds);

    static Win32UiaVariant ToVariant(Win32AccessibilityValue value, out IntPtr bstr)
    {
        IntPtr allocated = IntPtr.Zero;
        var variant = value switch
        {
            string text => ToBstrVariant(text, out allocated),
            int number => Win32UiaVariant.FromInt(number),
            double number => Win32UiaVariant.FromDouble(number),
            bool flag => Win32UiaVariant.FromBool(flag),
            Win32AccessibilityRect => Win32UiaVariant.Empty,
            Win32NodeRef => Win32UiaVariant.Empty,
            int[] => Win32UiaVariant.Empty,
            null => Win32UiaVariant.Empty,
        };
        bstr = allocated;
        return variant;

        static Win32UiaVariant ToBstrVariant(string text, out IntPtr bstrOut)
        {
            if (string.IsNullOrEmpty(text)) { bstrOut = IntPtr.Zero; return Win32UiaVariant.FromBstr(IntPtr.Zero); }
            bstrOut = AllocBstr(text);
            return Win32UiaVariant.FromBstr(bstrOut);
        }
    }

    static void Disable(Exception e)
    {
        s_available = false;
        LogOnce("UIA unavailable, falling back to no accessibility bridge: " + e.Message);
    }

    static void LogOnce(string message)
    {
        lock (s_logGate)
        {
            try { Console.Error.WriteLine("[AwAUI.Win32.UIA] " + message); } catch { }
        }
    }

    static void DisconnectPointers(List<IntPtr> pointers)
    {
        bool disconnectAllFallback = false;
        try
        {
            for (int i = 0; i < pointers.Count; i++)
            {
                var pointer = pointers[i];
                if (pointer == IntPtr.Zero) continue;
                try
                {
                    UiaDisconnectProvider(pointer);
                }
                catch (EntryPointNotFoundException)
                {
                    disconnectAllFallback = true;
                    break;
                }
                catch (Exception e)
                {
                    LogOnce("UiaDisconnectProvider failed: " + e.Message);
                }
            }
            if (disconnectAllFallback)
            {
                try { UiaDisconnectAllProviders(); }
                catch { /* Win7 没有断开 API；进程退出时由系统清理 */ }
            }
        }
        finally
        {
            ReleasePointers(pointers);
        }
    }

    static void ReleasePointers(List<IntPtr> pointers)
    {
        for (int i = 0; i < pointers.Count; i++)
            Win32ComProvider.ReleasePointer(pointers[i]);
    }

    /// <summary>窗口销毁时断开与 UIA 的连接并释放桥持有的 provider 引用。</summary>
    internal void Dispose()
    {
        if (_disposed) return;
        _pendingSnapshot = null;
        bool wasExposed = _providerExposed;
        IntPtr hwnd = _hwnd;
        List<IntPtr>? exposedPointers = null;

        lock (_providersGate)
        {
            if (_disposed) return;
            _disposed = true;
            if (wasExposed && _providers.Count > 0)
            {
                exposedPointers = new List<IntPtr>(_providers.Count);
                foreach (var provider in _providers.Values)
                {
                    if (!provider.HasNativeBlocks) continue;
                    var ptr = provider.GetInterfacePointer(Win32ComInterfaceKind.Simple, addRef: true);
                    if (ptr != IntPtr.Zero) exposedPointers.Add(ptr);
                }
            }
            foreach (var provider in _providers.Values) provider.Detach();
            _providers.Clear();
        }

        if (exposedPointers is not null)
        {
            if (_platform is not null)
                DisconnectPointers(exposedPointers);
            else
                ReleasePointers(exposedPointers);
        }

        if (wasExposed && hwnd != IntPtr.Zero && _platform is not null)
        {
            // 按 Microsoft UIA 文档建议，在窗口销毁时清空该 HWND 的内部事件映射。
            try { UiaReturnRawElementProvider(hwnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); }
            catch (Exception e) { LogOnce("UiaReturnRawElementProvider(null) cleanup failed: " + e.Message); }
        }
    }
}
