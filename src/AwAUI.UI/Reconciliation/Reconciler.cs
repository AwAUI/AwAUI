using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AwAUI.UI;

/// <summary>
/// 协调器（design/12「协调器」）：把新的描述与上一次的实例记录比较，产生元素树上的最少变更。
/// <list type="number">
/// <item>按「类型 + Key」匹配；无 Key 的按「类型 + 同类型无 Key 节点中的序号」匹配（因此条件插入其他类型的节点不会打乱匹配）。</item>
/// <item>未匹配的旧节点先卸载（按旧顺序），然后按新顺序更新匹配项、挂载新项。</item>
/// <item>元素：类型自己的 Diff 只写变化的字段；组件：PropsEqual 为真且无脏依赖时整棵子树跳过，否则 AdoptProps 后重建。</item>
/// <item>宿主同步：每个元素的子元素按新顺序排列，保持在最长递增子序列中的不动，其余移动/插入，因此移动次数最少。</item>
/// </list>
/// </summary>
internal sealed class Reconciler
{
    const int LinearMatchLimit = 8;

    readonly UIRoot _root;
    long _stamp;
    long _hostMutationSerial;
    bool _inLayoutRebuild;
    long _layoutRebuildRound;
    readonly Stack<List<Element>> _elementLists = new();
    readonly Stack<List<Fiber>> _fiberLists = new();
    // 哈希匹配用的两个字典按层租借：MatchHashed 期间不递归，但 MatchHashed 之外仍可能重入，
    // 因此用栈而不是单个共享实例，任何嵌套深度都拿到独立的一份。
    readonly Stack<Dictionary<MatchKey, Fiber>> _keyedPool = new();
    readonly Stack<Dictionary<Type, int>> _ordinalPool = new();
    readonly HashSet<MatchKey> _mountSeenKeys = new();
    HashSet<Type>? _reportedMissingGlue;

    public Reconciler(UIRoot root) => _root = root;

    internal void BeginLayoutRebuildRound()
    {
        _inLayoutRebuild = true;
        _layoutRebuildRound++;
    }

    internal void EndLayoutRebuildRound() => _inLayoutRebuild = false;

    internal bool WasBuiltInCurrentLayoutRound(Component c) =>
        _inLayoutRebuild && c._layoutBuiltRound == _layoutRebuildRound;

    // ------------------------------------------------------------ 子列表

    /// <summary>协调 <paramref name="parent"/> 的子实例。根、元素、片段传 <paramref name="list"/>；组件传单个输出 <paramref name="single"/>。</summary>
    public void ReconcileChildren(Fiber parent, NodeList? list, Node? single, Component? owner)
    {
        int count = list?.Count ?? (single is null ? 0 : 1);
        var oldSingle = parent.ChildrenStore.Value as Fiber;
        var oldList = parent.ChildrenStore.Value as List<Fiber>;
        int oldCount = oldList?.Count ?? (oldSingle is not null ? 1 : 0);
        if (count == 0 && oldCount == 0) return;

        // 首次挂载零租借快路径：旧子节点数为 0 时无需租借清零 ArrayPool 匹配表与中转 Fiber 列表；单子节点直接内联存储免分配 List。
        if (oldCount == 0)
        {
            parent.HadDuplicateKeys = false;
            _hostMutationSerial++;
            if (count == 1)
            {
                var node0 = list is not null ? list[0] : single!;
                var f = Mount(node0, parent, owner);
                parent.ChildrenStore = f is not null ? (FiberChildren)f : default;
                if (oldList is not null) ReturnFiberList(oldList);
            }
            else
            {
                if (list is not null && count > 1)
                    ReportDuplicateKeysOnMount(parent, list, count, owner);
                var children = oldList ?? new List<Fiber>(count);
                if (oldList is not null) children.Clear();
                for (int i = 0; i < count; i++)
                {
                    var f = Mount(list![i], parent, owner);
                    if (f is not null) children.Add(f);
                }
                if (children.Count == 0)
                {
                    parent.ChildrenStore = default;
                    ReturnFiberList(children);
                }
                else if (children.Count == 1)
                {
                    parent.ChildrenStore = children[0];
                    ReturnFiberList(children);
                }
                else
                {
                    parent.ChildrenStore = children;
                }
            }
            if (parent.IsHost) SyncHost(parent);
            return;
        }

        // 零分配原地对账快路径：新旧数量相同、无历史重复 Key，且逐项类型与 Key 一一匹配时，
        // 省去 ArrayPool 租借、哈希表构建与查询、Fiber 列表搬移，且若子树无任何结构变更则连 SyncHost 的整树扫描也跳过。
        if (oldCount == count && count > 0 && !parent.HadDuplicateKeys && TryReconcileInPlace(parent, oldSingle, oldList, list, single, count, owner))
            return;

        parent.HadDuplicateKeys = false;
        _hostMutationSerial++;
        var matches = ArrayPool<Fiber?>.Shared.Rent(Math.Max(count, 1));
        try
        {
            long stamp = ++_stamp;
            if (oldCount > 0 && count > 0)
            {
                if (oldCount <= LinearMatchLimit && count <= LinearMatchLimit) MatchLinear(parent, oldSingle, oldList, list, single, count, matches, stamp, owner);
                else MatchHashed(parent, oldSingle, oldList, list, single, count, matches, stamp, owner);
            }
            else
            {
                Array.Clear(matches, 0, count);
                // 首次挂载时同样报告重复 Key（之后的更新中后出现的那个会被重新挂载）
                if (oldCount == 0 && list is not null && count > 1) ReportDuplicateKeysOnMount(parent, list, count, owner);
            }

            // 未匹配的旧实例先卸载
            if (oldSingle is not null)
            {
                if (oldSingle.Stamp != stamp) Unmount(oldSingle);
            }
            else if (oldList is not null)
            {
                for (int i = 0; i < oldList.Count; i++)
                {
                    var f = oldList[i];
                    if (f.Stamp != stamp) Unmount(f);
                }
            }

            if (count == 0)
            {
                parent.ChildrenStore = default;
                if (oldList is not null) ReturnFiberList(oldList);
            }
            else if (count == 1)
            {
                var node = list is not null ? list[0] : single!;
                var m = matches[0];
                Fiber? child;
                if (m is not null)
                {
                    Update(m, node, owner);
                    child = m;
                }
                else
                {
                    child = Mount(node, parent, owner);
                }
                parent.ChildrenStore = child is not null ? (FiberChildren)child : default;
                if (oldList is not null) ReturnFiberList(oldList);
            }
            else
            {
                var next = RentFiberList();
                for (int i = 0; i < count; i++)
                {
                    var node = list is not null ? list[i] : single!;
                    var m = matches[i];
                    if (m is not null)
                    {
                        Update(m, node, owner);
                        next.Add(m);
                    }
                    else
                    {
                        var f = Mount(node, parent, owner);
                        if (f is not null) next.Add(f);
                    }
                }
                if (oldList is not null) ReturnFiberList(oldList);
                if (next.Count == 0)
                {
                    parent.ChildrenStore = default;
                    ReturnFiberList(next);
                }
                else if (next.Count == 1)
                {
                    parent.ChildrenStore = next[0];
                    ReturnFiberList(next);
                }
                else
                {
                    parent.ChildrenStore = next;
                }
            }
        }
        finally
        {
            Array.Clear(matches, 0, Math.Max(count, 1));
            ArrayPool<Fiber?>.Shared.Return(matches);
        }

        if (parent.IsHost) SyncHost(parent);
    }

    bool TryReconcileInPlace(Fiber parent, Fiber? oldSingle, List<Fiber>? oldList, NodeList? list, Node? single, int count, Component? owner)
    {
        if (oldSingle is not null)
        {
            var node = list is not null ? list[0] : single!;
            if (!ReferenceEquals(oldSingle.Type, node.MatchType)) return false;
            var fk = oldSingle.Key;
            var nk = node.Key;
            if (fk is null) { if (nk is not null) return false; }
            else if (nk is null || (!ReferenceEquals(fk, nk) && !fk.Equals(nk))) return false;
            if (oldSingle.Kind == FiberKind.Component)
            {
                var live = oldSingle.Component!;
                var carrier = (Component)node;
                if (!ReferenceEquals(live, carrier) && !live.InvokeCanAdoptProps(carrier)) return false;
            }
            long serialBefore1 = _hostMutationSerial;
            bool overlayBefore1 = parent.Kind == FiberKind.Root && _root.Overlay.IsAttached;
            Update(oldSingle, node, owner);
            if (parent.IsHost)
            {
                bool overlayAfter1 = parent.Kind == FiberKind.Root && _root.Overlay.IsAttached;
                if (_hostMutationSerial != serialBefore1 || overlayBefore1 != overlayAfter1)
                    SyncHost(parent);
            }
            return true;
        }

        var old = oldList!;
        var oldSpan = CollectionsMarshal.AsSpan(old);
        if (list is not null)
        {
            var nodes = list.AsSpan();
            for (int i = 0; i < count; i++)
            {
                var f = oldSpan[i];
                var node = nodes[i];
                if (!ReferenceEquals(f.Type, node.MatchType)) return false;
                var fk = f.Key;
                var nk = node.Key;
                if (fk is null) { if (nk is not null) return false; }
                else if (nk is null || (!ReferenceEquals(fk, nk) && !fk.Equals(nk))) return false;
                if (f.Kind == FiberKind.Component)
                {
                    var live = f.Component!;
                    var carrier = (Component)node;
                    if (!ReferenceEquals(live, carrier) && !live.InvokeCanAdoptProps(carrier)) return false;
                }
            }
        }
        else
        {
            var f = oldSpan[0];
            var node = single!;
            if (!ReferenceEquals(f.Type, node.MatchType)) return false;
            var fk = f.Key;
            var nk = node.Key;
            if (fk is null) { if (nk is not null) return false; }
            else if (nk is null || (!ReferenceEquals(fk, nk) && !fk.Equals(nk))) return false;
            if (f.Kind == FiberKind.Component)
            {
                var live = f.Component!;
                var carrier = (Component)node;
                if (!ReferenceEquals(live, carrier) && !live.InvokeCanAdoptProps(carrier)) return false;
            }
        }

        long serialBefore = _hostMutationSerial;
        bool overlayBefore = parent.Kind == FiberKind.Root && _root.Overlay.IsAttached;
        if (list is not null)
        {
            for (int i = 0; i < count; i++)
                Update(old[i], list[i], owner);
        }
        else
        {
            Update(old[0], single!, owner);
        }

        if (parent.IsHost)
        {
            bool overlayAfter = parent.Kind == FiberKind.Root && _root.Overlay.IsAttached;
            if (_hostMutationSerial != serialBefore || overlayBefore != overlayAfter)
                SyncHost(parent);
        }
        return true;
    }

    void MatchLinear(Fiber parent, Fiber? oldSingle, List<Fiber>? oldList, NodeList? list, Node? single, int count, Fiber?[] matches, long stamp, Component? owner)
    {
        for (int i = 0; i < count; i++)
        {
            var node = list is not null ? list[i] : single!;
            var type = node.MatchType;
            var key = node.Key;
            Fiber? found = null;
            if (key is not null)
            {
                if (oldSingle is not null)
                {
                    if (ReferenceEquals(oldSingle.Type, type) && oldSingle.Key is not null && oldSingle.Key.Equals(key))
                    {
                        if (oldSingle.Stamp == stamp) { parent.HadDuplicateKeys = true; ReportDuplicateKey(type, key, owner); }
                        else found = oldSingle;
                    }
                }
                else if (oldList is not null)
                {
                    foreach (var f in oldList)
                    {
                        if (ReferenceEquals(f.Type, type) && f.Key is not null && f.Key.Equals(key))
                        {
                            if (f.Stamp == stamp) { parent.HadDuplicateKeys = true; ReportDuplicateKey(type, key, owner); }
                            else found = f;
                            break;
                        }
                    }
                }
            }
            else
            {
                int ordinal = 0;
                for (int j = 0; j < i; j++)
                {
                    var prev = list![j];
                    if (prev.Key is null && ReferenceEquals(prev.MatchType, type)) ordinal++;
                }
                if (oldSingle is not null)
                {
                    if (ordinal == 0 && oldSingle.Key is null && ReferenceEquals(oldSingle.Type, type))
                        found = oldSingle;
                }
                else if (oldList is not null)
                {
                    foreach (var f in oldList)
                    {
                        if (f.Key is null && ReferenceEquals(f.Type, type))
                        {
                            if (ordinal == 0)
                            {
                                found = f;
                                break;
                            }
                            ordinal--;
                        }
                    }
                }
            }
            matches[i] = Accept(found, node, stamp);
        }
    }

    void MatchHashed(Fiber parent, Fiber? oldSingle, List<Fiber>? oldList, NodeList? list, Node? single, int count, Fiber?[] matches, long stamp, Component? owner)
    {
        var keyed = RentKeyedMap();
        Dictionary<Type, int>? ordinals = null;
        try
        {
            if (oldSingle is not null)
            {
                var k = oldSingle.Key is not null
                    ? new MatchKey(oldSingle.Type!, oldSingle.Key, -1)
                    : new MatchKey(oldSingle.Type!, null, 0);
                keyed.TryAdd(k, oldSingle);
            }
            else if (oldList is not null)
            {
                keyed.EnsureCapacity(oldList.Count);
                var oldSpan = CollectionsMarshal.AsSpan(oldList);
                for (int i = 0; i < oldSpan.Length; i++)
                {
                    var f = oldSpan[i];
                    MatchKey k;
                    if (f.Key is not null)
                    {
                        k = new MatchKey(f.Type!, f.Key, -1);
                    }
                    else
                    {
                        ordinals ??= RentOrdinalMap();
                        ref int o = ref CollectionsMarshal.GetValueRefOrAddDefault(ordinals, f.Type!, out _);
                        k = new MatchKey(f.Type!, null, o++);
                    }
                    keyed.TryAdd(k, f);
                }
            }
            ordinals?.Clear();
            for (int i = 0; i < count; i++)
            {
                var node = list is not null ? list[i] : single!;
                var type = node.MatchType;
                MatchKey k;
                if (node.Key is not null)
                {
                    k = new MatchKey(type, node.Key, -1);
                }
                else
                {
                    ordinals ??= RentOrdinalMap();
                    ref int o = ref CollectionsMarshal.GetValueRefOrAddDefault(ordinals, type, out _);
                    k = new MatchKey(type, null, o++);
                }
                Fiber? found = null;
                if (keyed.TryGetValue(k, out var f))
                {
                    if (f.Stamp == stamp) { parent.HadDuplicateKeys = true; ReportDuplicateKey(type, node.Key!, owner); }
                    else found = f;
                }
                matches[i] = Accept(found, node, stamp);
            }
        }
        finally
        {
            ReturnKeyedMap(keyed);
            if (ordinals is not null) ReturnOrdinalMap(ordinals);
        }
    }

    Dictionary<MatchKey, Fiber> RentKeyedMap() =>
        _keyedPool.Count > 0 ? _keyedPool.Pop() : new Dictionary<MatchKey, Fiber>();

    void ReturnKeyedMap(Dictionary<MatchKey, Fiber> map)
    {
        map.Clear();
        _keyedPool.Push(map);
    }

    Dictionary<Type, int> RentOrdinalMap() =>
        _ordinalPool.Count > 0 ? _ordinalPool.Pop() : new Dictionary<Type, int>();

    void ReturnOrdinalMap(Dictionary<Type, int> map)
    {
        map.Clear();
        _ordinalPool.Push(map);
    }

    /// <summary>首次挂载的列表中查找重复的「类型 + Key」。O(n)。</summary>
    void ReportDuplicateKeysOnMount(Fiber parent, NodeList list, int count, Component? owner)
    {
        if (count <= LinearMatchLimit)
        {
            for (int i = 1; i < count; i++)
            {
                var n = list[i];
                if (n.Key is null) continue;
                var type = n.MatchType;
                for (int j = 0; j < i; j++)
                {
                    var p = list[j];
                    if (p.Key is not null && ReferenceEquals(p.MatchType, type) && p.Key.Equals(n.Key))
                    {
                        parent.HadDuplicateKeys = true;
                        ReportDuplicateKey(type, n.Key, owner);
                        break;
                    }
                }
            }
            return;
        }
        HashSet<MatchKey>? seen = null;
        try
        {
            for (int i = 0; i < count; i++)
            {
                var n = list[i];
                if (n.Key is null) continue;
                if (seen is null)
                {
                    seen = _mountSeenKeys.Count == 0 ? _mountSeenKeys : new HashSet<MatchKey>();
#if !NETSTANDARD2_0
                    seen.EnsureCapacity(count);
#endif
                }
                var type = n.MatchType;
                if (!seen.Add(new MatchKey(type, n.Key, -1)))
                {
                    parent.HadDuplicateKeys = true;
                    ReportDuplicateKey(type, n.Key, owner);
                }
            }
        }
        finally
        {
            if (ReferenceEquals(seen, _mountSeenKeys))
                _mountSeenKeys.Clear();
        }
    }

    /// <summary>确认匹配：组件的只读 Props 变化时不能沿用实例（返回 null 使其重新挂载）。</summary>
    static Fiber? Accept(Fiber? found, Node node, long stamp)
    {
        if (found is null) return null;
        if (found.Kind == FiberKind.Component)
        {
            var live = found.Component!;
            var carrier = (Component)node;
            if (!ReferenceEquals(live, carrier) && !live.InvokeCanAdoptProps(carrier)) return null;
        }
        found.Stamp = stamp;
        return found;
    }

    void ReportDuplicateKey(Type type, object key, Component? owner) =>
        _root.ReportDiagnostic(new UIDiagnostic(
            "AW1008", DiagnosticSeverity.Warning,
            "同级节点中出现重复的 Key「" + key + "」（类型 " + type.Name + "），后出现的节点会被重新挂载。",
            owner));

    readonly struct MatchKey : IEquatable<MatchKey>
    {
        readonly Type _type;
        readonly object? _key;
        readonly int _ordinal;

        public MatchKey(Type type, object? key, int ordinal)
        {
            _type = type;
            _key = key;
            _ordinal = ordinal;
        }

        public bool Equals(MatchKey other) =>
            ReferenceEquals(_type, other._type) && _ordinal == other._ordinal && Equals(_key, other._key);

        public override bool Equals(object? obj) => obj is MatchKey m && Equals(m);

        public override int GetHashCode() => HashCodeCompat.Combine(_type.GetHashCode(), _key?.GetHashCode() ?? 0, _ordinal);
    }

    // ------------------------------------------------------------ 更新与挂载

    void Update(Fiber f, Node node, Component? owner)
    {
        if (f.Kind != FiberKind.Text && !StackGuard.HasSufficientStack())
        {
            _root.ReportError(StackGuard.CreateException(), owner, ErrorPhase.Build);
            return;
        }
        switch (f.Kind)
        {
            case FiberKind.Element:
            {
                var en = (ElementNode)node;
                if (ReferenceEquals(en, f.ElementNode)) return; // 同一描述对象：整棵子树不变（其中的脏组件会单独重建）
                en.Diff(f.ElementNode, f.Element!);
                f.ElementNode = en;
                ReconcileChildren(f, en.ChildrenOrNull, null, owner);
                return;
            }
            case FiberKind.Text:
            {
                var tn = (TextNode)node;
                if (ReferenceEquals(tn, f.TextNode)) return;
                ((TextNodeElement)f.Element!).SetText(tn.Text);
                f.TextNode = tn;
                return;
            }
            case FiberKind.Fragment:
            {
                var fr = (Fragment)node;
                if (ReferenceEquals(fr, f.FragmentNode)) return;
                f.FragmentNode = fr;
                ReconcileChildren(f, fr.ChildrenOrNull, null, owner);
                return;
            }
            case FiberKind.Portal:
            {
                var pn = (Portal)node;
                if (ReferenceEquals(pn, f.PortalNode)) return;
                f.PortalNode = pn;
                ReconcileChildren(f, pn.ChildrenOrNull, null, owner);
                return;
            }
            case FiberKind.Component:
                UpdateComponent(f.Component!, (Component)node);
                return;
        }
    }

    void UpdateComponent(Component live, Component carrier)
    {
        bool rebuild = false;
        if (!ReferenceEquals(live, carrier))
        {
            SyncComponentRef(live, carrier);
            if (UIDevToolsOptions.IsDiagnosticsEnabled && RuntimeFeature.IsDynamicCodeSupported)
                MissingPropsGlueDetector.ReportIfMissing(_root, live, ref _reportedMissingGlue);
            if (!live.InvokePropsEqual(carrier))
            {
                live.InvokeAdoptProps(carrier);
                rebuild = true;
            }
        }
        if (!rebuild)
        {
            var obs = live._observer!;
            rebuild = live._forceRebuild || (obs._status != CellStatus.Clean && ReactiveRuntime.ShouldRun(obs));
        }
        if (!rebuild) return;
        bool allowLayoutPassRebuild = _inLayoutRebuild && live._layoutBuiltRound != _layoutRebuildRound;
        if (live._builtFrame == _root.FrameNumber && !live._extraBuildAllowed && !allowLayoutPassRebuild)
        {
            // 每帧最多重建一次：推迟到下一帧
            live._forceRebuild = true;
            _root.ScheduleRebuild(live);
            return;
        }
        Render(live, firstMount: false);
    }

    static void SyncComponentRef(Component live, Component carrier)
    {
        var oldRef = live._componentRef;
        var newRef = carrier._componentRef;
        if (!ReferenceEquals(oldRef, newRef))
        {
            oldRef?.ClearIf(live);
            live._componentRef = newRef;
            newRef?.Set(live);
        }
    }

    Fiber? Mount(Node node, Fiber parent, Component? owner)
    {
        if (!StackGuard.HasSufficientStack())
        {
            _root.ReportError(StackGuard.CreateException(), owner, ErrorPhase.Build);
            return null;
        }
        switch (node)
        {
            case TextNode tn:
            {
                var el = new TextNodeElement(tn.Text) { _owner = owner };
                return new Fiber { Kind = FiberKind.Text, Type = typeof(TextNode), Key = tn.Key, Parent = parent, Element = el, TextNode = tn };
            }
            case ElementNode en:
            {
                var el = en.CreateElement();
                el._owner = owner;
                var f = new Fiber { Kind = FiberKind.Element, Type = en.MatchType, Key = en.Key, Parent = parent, Element = el, ElementNode = en };
                en.Diff(null, el);
                ReconcileChildren(f, en.ChildrenOrNull, null, owner);
                return f;
            }
            case Fragment fr:
            {
                var f = new Fiber { Kind = FiberKind.Fragment, Type = typeof(Fragment), Key = fr.Key, Parent = parent, FragmentNode = fr };
                ReconcileChildren(f, fr.ChildrenOrNull, null, owner);
                return f;
            }
            case Portal pn:
            {
                // 先建立覆盖层中的一层，再协调子节点：嵌套的 Portal 因此叠在外层之上（打开顺序）
                var layer = _root.Overlay.CreateLayer(pn.ZOrder, owner);
                var f = new Fiber { Kind = FiberKind.Portal, Type = typeof(Portal), Key = pn.Key, Parent = parent, Element = layer, PortalNode = pn };
                ReconcileChildren(f, pn.ChildrenOrNull, null, owner);
                return f;
            }
            case Component c:
            {
                if (c._mounted || c._fiber is not null)
                {
                    _root.ReportError(new InvalidOperationException(
                        "组件实例 " + c.GetType().Name + " 已经挂载在别处：Build() 每次都应创建新的组件对象，不能复用。"), owner, ErrorPhase.Build);
                    return null;
                }
                var f = new Fiber { Kind = FiberKind.Component, Type = c.MatchType, Key = c.Key, Parent = parent, Component = c };
                var live = c.EnsureLive();
                live.Fiber = f;
                live.Root = _root;
                live.Parent = owner;
                live.Depth = owner is null ? 0 : owner._depth + 1;
                live.Mounted = true;
                live.Ref?.Set(c);
                if (c is IServiceProviderBoundary) _root._serviceBoundaryCount++;
                if (c is IContextProviderMarker) _root._contextProviderCount++;
                _root.RegisterComponentStyles(c);
                Render(c, firstMount: true);
                return f;
            }
            default:
                _root.ReportError(new NotSupportedException("不支持的节点类型：" + node.GetType().FullName), owner, ErrorPhase.Build);
                return null;
        }
    }

    /// <summary>执行组件的 Build（收集依赖）并协调其输出。Build 抛出异常时保留上一次的输出并交给错误边界。</summary>
    public void Render(Component c, bool firstMount)
    {
        c._builtFrame = _root.FrameNumber;
        if (_inLayoutRebuild) c._layoutBuiltRound = _layoutRebuildRound;
        c._forceRebuild = false;
        c._extraBuildAllowed = false;
        var obs = c._observer!;
        obs._status = CellStatus.Clean;
        var rt = ReactiveRuntime.Current;
        var frame = rt.PushFrame(obs);
        Node? output = null;
        Exception? error = null;
        bool stale;
        try
        {
            try
            {
                output = c.InvokeBuild();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            stale = rt.FinishTracking(obs, frame);
        }
        finally
        {
            rt.PopFrame();
            c.EndBuild(error is null);
        }
        if (stale && obs._status == CellStatus.Clean)
        {
            // Build 读取之后又被写入（通常是 Build 中写 State）：下一帧重建
            obs._status = CellStatus.Dirty;
            _root.ScheduleRebuild(c);
        }
        if (error is not null)
        {
            _root.ReportError(error, c, ErrorPhase.Build);
            return;
        }
        ReconcileChildren(c._fiber!, null, output, c);
        _root.EnqueueCommit(c);
    }

    /// <summary>独立重建一个脏组件；若其顶层元素序列变化，同步其宿主。</summary>
    public void RebuildStandalone(Component c)
    {
        var fiber = c._fiber!;
        // 单一元素根快路径（95%+ 的组件）：渲染前后顶层仍是同一个 Element 引用时完全跳过两次 CollectHosts 与列表租借
        if (fiber.ChildrenStore.Value is Fiber ch0 && ch0.Element is { } beforeSingle)
        {
            Render(c, firstMount: false);
            if (c._fiber is null) return;
            if (c._fiber.ChildrenStore.Value is Fiber ch1 && ReferenceEquals(ch1.Element, beforeSingle))
                return;
            SyncHost(HostOf(c._fiber));
            return;
        }
        var before = RentElementList();
        var after = RentElementList();
        try
        {
            CollectHosts(fiber, before);
            Render(c, firstMount: false);
            if (c._fiber is null) return;
            CollectHosts(c._fiber, after);
            if (!SameSequence(before, after)) SyncHost(HostOf(c._fiber));
        }
        finally
        {
            ReturnElementList(before);
            ReturnElementList(after);
        }
    }

    // ------------------------------------------------------------ 卸载

    /// <summary>
    /// 卸载一棵实例子树：先对整棵子树按后序执行组件回调（副作用清理 → OnUnmount），再清空 Ref、标记组件已卸载。
    /// 元素本身的摘离由宿主同步完成。
    /// </summary>
    public void Unmount(Fiber f)
    {
        _hostMutationSerial++;
        RunUnmountCallbacks(f);
        Detach(f);
    }

    readonly Stack<(Fiber Fiber, int Next)> _unmountStack = new();
    readonly Stack<Fiber> _detachStack = new();

    /// <summary>后序遍历（子先于父，同级按顺序）执行组件回调；显式栈，不受树深限制。</summary>
    void RunUnmountCallbacks(Fiber top)
    {
        // 回调中的用户代码理论上不会重入卸载；万一重入则使用独立的栈
        var stack = _unmountStack.Count == 0 ? _unmountStack : new Stack<(Fiber, int)>();
        BeginUnmount(top);
        stack.Push((top, 0));
        while (stack.Count > 0)
        {
            var (f, next) = stack.Pop();
            if (f.ChildrenStore.Value is Fiber singleChild)
            {
                if (next == 0)
                {
                    stack.Push((f, 1));
                    BeginUnmount(singleChild);
                    stack.Push((singleChild, 0));
                    continue;
                }
            }
            else if (f.ChildrenStore.Value is List<Fiber> children && next < children.Count)
            {
                stack.Push((f, next + 1));
                var child = children[next];
                BeginUnmount(child);
                stack.Push((child, 0));
                continue;
            }
            FinishUnmount(f);
        }
    }

    static void BeginUnmount(Fiber f)
    {
        if (f.Kind == FiberKind.Component) f.Component!._unmounting = true;
    }

    void FinishUnmount(Fiber f)
    {
        if (f.Kind != FiberKind.Component) return;
        var c = f.Component!;
        c.RunAllCleanups(_root);
        if (c._mountCalled)
        {
            try
            {
                c.InvokeOnUnmount();
            }
            catch (Exception ex)
            {
                _root.ReportError(ex, c, ErrorPhase.Unmount);
            }
        }
        if (c._observer is not null) ReactiveRuntime.UnlinkAll(c._observer);
        c.StopAllMotionSlots(_root);
    }

    /// <summary>
    /// 摘离实例子树：清空 Ref，把组件恢复为「未挂载」。同一个组件对象之后可以再次挂载（例如被缓存的实例、
    /// <see cref="ErrorBoundary.Reset"/> 后重新渲染的 Children），届时它会重新收到 OnMount，与 OnUnmount 成对。
    /// </summary>
    void Detach(Fiber top)
    {
        var stack = _detachStack.Count == 0 ? _detachStack : new Stack<Fiber>();
        stack.Push(top);
        while (stack.Count > 0)
        {
            var f = stack.Pop();
            if (f.ChildrenStore.Value is Fiber singleChild)
            {
                stack.Push(singleChild);
            }
            else if (f.ChildrenStore.Value is List<Fiber> children)
            {
                for (int i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
            }
            switch (f.Kind)
            {
                case FiberKind.Element:
                {
                    var r = f.ElementNode?.Ref;
                    if (r is not null && ReferenceEquals(r.Current, f.Element)) r.Current = null;
                    break;
                }
                case FiberKind.Portal:
                    // 覆盖层中的层不属于任何父宿主的子节点：在这里摘离（整个子树的卸载回调已执行完）
                    _root.Overlay.RemoveLayer(f.Element!);
                    break;
                case FiberKind.Component:
                {
                    var c = f.Component!;
                    c._componentRef?.ClearIf(c);
                    if (c is IServiceProviderBoundary && _root._serviceBoundaryCount > 0) _root._serviceBoundaryCount--;
                    if (c is IContextProviderMarker && _root._contextProviderCount > 0) _root._contextProviderCount--;
                    c._live?.ClearInjected();
                    c._mounted = false;
                    c._unmounting = false;
                    c._mountCalled = false;
                    c._forceRebuild = false;
                    c._extraBuildAllowed = false;
                    c._builtFrame = -1;
                    c._fiber = null;
                    c._root = null;
                    break;
                }
            }
        }
    }

    // ------------------------------------------------------------ 宿主同步

    /// <summary>收集实例的顶层宿主元素（组件与片段展开）。</summary>
    public static void CollectHosts(Fiber f, List<Element> into)
    {
        if (f.ChildrenStore.Value is Fiber singleChild)
        {
            if (singleChild.Kind == FiberKind.Element || singleChild.Kind == FiberKind.Text) into.Add(singleChild.Element!);
            else if (singleChild.Kind != FiberKind.Portal) CollectHosts(singleChild, into);
            return;
        }
        if (f.ChildrenStore.Value is not List<Fiber> children) return;
        for (int i = 0; i < children.Count; i++)
        {
            var c = children[i];
            if (c.Kind == FiberKind.Element || c.Kind == FiberKind.Text) into.Add(c.Element!);
            else if (c.Kind != FiberKind.Portal) CollectHosts(c, into); // 传送门的元素在覆盖层中
        }
    }

    static Fiber HostOf(Fiber f)
    {
        var p = f.Parent;
        while (p is not null && !p.IsHost) p = p.Parent;
        return p ?? throw new InvalidOperationException("实例没有宿主。");
    }

    static bool SameSequence(List<Element> a, List<Element> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }

    long _syncStamp;

    /// <summary>
    /// 让宿主元素的子节点与实例树展开后的顺序一致：移除不再出现的、插入新的，已有的按最长递增子序列保留，
    /// 其余报告为移动（移动次数最少）。挂在根上的宿主才发出观察者通知。
    /// </summary>
    public void SyncHost(Fiber hostFiber)
    {
        var host = hostFiber.Element!;
        var desired = RentElementList();
        try
        {
            CollectHosts(hostFiber, desired);
            // 根元素的最后一个子元素是覆盖层根（有 Portal 时），不由实例树管理
            if (hostFiber.Kind == FiberKind.Root && _root.Overlay.IsAttached) desired.Add(_root.Overlay.Element);
            var current = host.MutableChildren;
            if (desired.Count == current.Count)
            {
                bool same = true;
                for (int i = 0; i < desired.Count; i++)
                {
                    if (!ReferenceEquals(desired[i], current[i]) || !ReferenceEquals(desired[i]._parent, host))
                    {
                        same = false;
                        break;
                    }
                }
                if (same) return;
            }

            if (current.Count == 0)
            {
                int n0 = desired.Count;
                bool attached0 = host._root is not null;
                List<Element> list0 = current.Capacity == 0 ? new List<Element>(n0) : current;
                list0.Clear();
                for (int i = 0; i < n0; i++)
                {
                    var d = desired[i];
                    if (d._parent is not null)
                        throw new InvalidOperationException("元素 " + d + " 已有父节点，不能再插入到 " + host + "。");
                    d._parent = host;
                    list0.Add(d);
                }
                host.ReplaceChildren(list0);
                // 先在宿主上置 Children 脏标记，再设置子节点本地脏状态并单次向上传播：
                // 避免 >=64 宽容器挂载时逐子触发 DirtyBranches O(K²) 插入 + EnsureIndices() O(N) 扫描 + 溢出清零。
                host.MarkDirty(ElementDirtyFlags.Style | ElementDirtyFlags.Layout | ElementDirtyFlags.Children);
                for (int i = 0; i < n0; i++)
                {
                    var e = list0[i];
                    if (attached0) Element.SetRootRecursive(e, _root);
                    e.MarkInsertedDirtyLocal();
                }
                host.NoteInsertedChildrenDirty();
                if (attached0 && _root.HasTreeObservers)
                {
                    var pipe = _root.Pipeline as RenderPipeline;
                    pipe?.BeginStructureBatch(host);
                    try
                    {
                        for (int i = n0 - 1; i >= 0; i--)
                            _root.NotifyChildInserted(host, list0[i]);
                    }
                    finally
                    {
                        pipe?.EndStructureBatch();
                    }
                }
                return;
            }

            long stamp = ++_syncStamp;
            for (int i = 0; i < desired.Count; i++) desired[i]._syncStamp = stamp;
            bool attached = host._root is not null;

            // 移除
            List<Element>? removed = null;
            try
            {
                for (int i = 0; i < current.Count; i++)
                {
                    var c = current[i];
                    c._index = i; // 旧位置，供 LIS
                    if (c._syncStamp != stamp && ReferenceEquals(c._parent, host))
                    {
                        c._parent = null;
                        (removed ??= RentElementList()).Add(c);
                    }
                }

                // 已有元素的旧位置：若所有保留项已经单调递增（追加 / 头插 / 中间插删占 95%+），完全跳过 LIS 与 positions/keep 租借
                int n = desired.Count;
                byte[]? rentedKinds = null;
                Span<byte> kinds = n <= 128
                    ? stackalloc byte[Math.Max(n, 1)]
                    : (rentedKinds = ArrayPool<byte>.Shared.Rent(n)).AsSpan(0, n);
                try
                {
                    bool anyInserted = false, anyMoved = false;
                    bool monotonic = true;
                    int lastPos = -1;
                    for (int i = 0; i < n; i++)
                    {
                        var d = desired[i];
                        if (ReferenceEquals(d._parent, host))
                        {
                            int pos = d._index;
                            if (pos < lastPos) monotonic = false;
                            else lastPos = pos;
                            kinds[i] = 0;
                        }
                        else
                        {
                            if (d._parent is not null)
                                throw new InvalidOperationException("元素 " + d + " 已有父节点，不能再插入到 " + host + "。");
                            d._parent = host;
                            kinds[i] = 1;
                            anyInserted = true;
                        }
                    }

                    if (!monotonic)
                    {
                        int[]? rentedPos = null;
                        bool[]? rentedKeep = null;
                        Span<int> positions = n <= 128
                            ? stackalloc int[n]
                            : (rentedPos = ArrayPool<int>.Shared.Rent(n)).AsSpan(0, n);
                        Span<bool> keep = n <= 128
                            ? stackalloc bool[n]
                            : (rentedKeep = ArrayPool<bool>.Shared.Rent(n)).AsSpan(0, n);
                        try
                        {
                            for (int i = 0; i < n; i++)
                                positions[i] = kinds[i] == 0 ? desired[i]._index : -1;
                            Lis.Compute(positions, keep);
                            for (int i = 0; i < n; i++)
                            {
                                if (kinds[i] == 0 && !keep[i])
                                {
                                    kinds[i] = 2;
                                    anyMoved = true;
                                }
                            }
                        }
                        finally
                        {
                            if (rentedPos is not null) ArrayPool<int>.Shared.Return(rentedPos);
                            if (rentedKeep is not null) ArrayPool<bool>.Shared.Return(rentedKeep);
                        }
                    }

                    // 写入新顺序
                    List<Element> list = current.Capacity == 0 ? new List<Element>(n) : current;
                    list.Clear();
                    list.AddRange(desired);
                    host.ReplaceChildren(list);
                    host.MarkDirty(ElementDirtyFlags.Style | ElementDirtyFlags.Layout | ElementDirtyFlags.Children);

                    var pipe = attached ? _root.Pipeline as RenderPipeline : null;
                    pipe?.BeginStructureBatch(host);
                    try
                    {
                        if (removed is not null)
                        {
                            for (int i = 0; i < removed.Count; i++)
                            {
                                var r = removed[i];
                                if (attached) _root.OnSubtreeRemoved(host, r);
                                Element.SetRootRecursive(r, null);
                                if (attached) _root.NotifyChildRemoved(host, r);
                            }
                        }
                        if (anyInserted)
                        {
                            for (int i = 0; i < n; i++)
                            {
                                if (kinds[i] != 1) continue;
                                var e = desired[i];
                                if (attached) Element.SetRootRecursive(e, _root);
                                e.MarkInsertedDirtyLocal();
                            }
                            host.NoteInsertedChildrenDirty();
                        }
                        if (attached && (anyMoved || anyInserted) && _root.HasTreeObservers)
                        {
                            // 通知顺序让增量维护子节点顺序的观察者（DevTools 的元素树镜像）每一步都能定位：
                            // 先从后往前报告移动，before 取其后第一个不是新插入的兄弟（此时它们都已在最终位置）；
                            // 再从后往前报告插入，此时其后的兄弟全部已报告且位于最终位置。总计 O(子节点数)。
                            if (anyMoved)
                            {
                                Element? settled = null;
                                for (int i = n - 1; i >= 0; i--)
                                {
                                    if (kinds[i] == 1) continue;
                                    if (kinds[i] == 2) _root.NotifyChildMoved(host, desired[i], settled);
                                    settled = desired[i];
                                }
                            }
                            if (anyInserted)
                            {
                                for (int i = n - 1; i >= 0; i--)
                                    if (kinds[i] == 1) _root.NotifyChildInserted(host, desired[i]);
                            }
                        }
                    }
                    finally
                    {
                        pipe?.EndStructureBatch();
                    }
                }
                finally
                {
                    if (rentedKinds is not null) ArrayPool<byte>.Shared.Return(rentedKinds);
                }
            }
            finally
            {
                if (removed is not null) ReturnElementList(removed);
            }
        }
        finally
        {
            ReturnElementList(desired);
        }
    }

    // ------------------------------------------------------------ 临时列表池

    List<Element> RentElementList() => _elementLists.Count > 0 ? _elementLists.Pop() : new List<Element>();

    void ReturnElementList(List<Element> list)
    {
        list.Clear();
        _elementLists.Push(list);
    }

    List<Fiber> RentFiberList() => _fiberLists.Count > 0 ? _fiberLists.Pop() : new List<Fiber>();

    void ReturnFiberList(List<Fiber> list)
    {
        list.Clear();
        _fiberLists.Push(list);
    }
}
