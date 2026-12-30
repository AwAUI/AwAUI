using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 把一次拖动路由到元素树（design/04「拖放」）：命中测试 → 维护当前目标 → 派发冒泡的
/// <c>dragenter</c> / <c>dragover</c> / <c>dragleave</c> / <c>drop</c>。
/// <para>
/// 平台拖入窗口（<see cref="UIHost"/> 实现的 <see cref="IWindowDragDropEvents"/>）与元素内建拖动
/// （<see cref="Element.StartDragAsync"/> 在没有平台 <see cref="DragSource"/> 时的应用内会话）都经过这里，
/// 因此同一种事件处理器与落点行为在两种来源下一致。
/// </para>
/// <para>
/// 与 DOM 的拖放事件一致：目标变化时在旧目标上派发 <c>dragleave</c>、在新目标上派发 <c>dragenter</c>，
/// 每次移动在目标上派发 <c>dragover</c>，放下时派发 <c>drop</c>。事件都冒泡，因此每个祖先也能观察到进入 / 离开，
/// 并且每个收到 <c>dragenter</c> 的目标都会在离开或取消时收到配对的 <c>dragleave</c>。
/// </para>
/// </summary>
sealed class DragDropManager
{
    readonly UIRoot _root;
    Element? _target;
    SelectionDragAutoScroll? _autoScroll;

    internal DragDropManager(UIRoot root) => _root = root;

    /// <summary>当前最深的目标元素；没有拖动或指针不在任何元素上时为 null。</summary>
    internal Element? Target => _target;

    /// <summary>是否处于一次拖动中（收到 enter 之后、leave / drop / cancel 之前）。</summary>
    internal bool IsActive { get; private set; }

    /// <summary>命中并进入：派发 <c>dragenter</c>，返回目标链选择的效应。</summary>
    internal DragDropEffects Enter(DataTransfer data, Point position, DragDropEffects allowed, KeyModifiers modifiers)
    {
        _root.BeginDispatch();
        try
        {
            IsActive = true;
            var hit = HitTest(position);
            var effect = Transition(hit, data, position, allowed, modifiers);
            return Clamp(effect, allowed);
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    /// <summary>移动：目标变化时派发离 / 进事件，然后向最深目标派发 <c>dragover</c>。</summary>
    internal DragDropEffects Over(DataTransfer data, Point position, DragDropEffects allowed, KeyModifiers modifiers,
        bool fromScroll = false)
    {
        _root.BeginDispatch();
        try
        {
            IsActive = true;
            var hit = HitTest(position);
            if (!ReferenceEquals(hit, _target)) Transition(hit, data, position, allowed, modifiers);
            if (_target is null)
            {
                _autoScroll?.Stop();
                return DragDropEffects.None;
            }
            var e = new DragEvent("dragover", data, position, allowed, modifiers);
            Dispatch(_target, e, EventKind.DragOver);
            var effect = Clamp(e.Effect, allowed);
            if (effect == DragDropEffects.None || !e.AutoScroll || _target is null)
                _autoScroll?.Stop();
            else if (!fromScroll)
                (_autoScroll ??= new SelectionDragAutoScroll(_root, RefreshAfterScroll)).Update(_target, position);
            return effect;
        }
        finally
        {
            _root.EndDispatch();
        }
    }

    /// <summary>放下：向当前目标派发 <c>drop</c>，返回它选择的效应，然后结束本次拖动（不再派发 leave）。</summary>
    internal DragDropEffects Drop(DataTransfer data, Point position, DragDropEffects allowed, KeyModifiers modifiers)
    {
        _root.BeginDispatch();
        try
        {
            var hit = HitTest(position);
            if (!ReferenceEquals(hit, _target)) Transition(hit, data, position, allowed, modifiers);
            DragDropEffects effect = DragDropEffects.None;
            if (_target is not null)
            {
                var e = new DragEvent("drop", data, position, allowed, modifiers);
                Dispatch(_target, e, EventKind.Drop);
                effect = Clamp(e.Effect, allowed);
            }
            // drop 是终点：目标链已经收到 drop，不再补发 dragleave
            return effect;
        }
        finally
        {
            ResetTarget();
            _root.EndDispatch();
        }
    }

    /// <summary>退出窗口或取消拖动：向仍然进入的元素派发 <c>dragleave</c>。</summary>
    internal void Leave()
    {
        _root.BeginDispatch();
        try
        {
            LeaveChain(_target);
        }
        finally
        {
            ResetTarget();
            _root.EndDispatch();
        }
    }

    /// <summary>取消当前拖动（Escape、指针取消、窗口失焦）：与 <see cref="Leave"/> 相同。</summary>
    internal void Cancel() => Leave();

    /// <summary>元素从树上摘除：目标或它的祖先被移除时结束拖动。</summary>
    internal void OnSubtreeRemoved(Element removed)
    {
        if (_target is null) return;
        if (removed.IsInclusiveAncestorOf(_target)) ResetTarget();
    }

    void RefreshAfterScroll(Point position)
    {
        if (IsActive && _lastData is { } data)
            Over(data, position, _lastAllowed, _lastModifiers, fromScroll: true);
    }

    void ResetTarget()
    {
        _autoScroll?.Stop();
        SetTarget(null);
        _lastData = null;
        IsActive = false;
    }

    void SetTarget(Element? hit)
    {
        // Keep :drag-over on the common ancestors when moving between siblings.
        var common = InputManager.CommonAncestor(_target, hit);
        for (var e = _target; e is not null && !ReferenceEquals(e, common); e = e.Parent)
            e.SetState(PseudoStates.DragOver, false);
        for (var e = hit; e is not null && !ReferenceEquals(e, common); e = e.Parent)
            e.SetState(PseudoStates.DragOver, true);
        _target = hit;
    }

    /// <summary>命中测试（与指针派发一致：文本节点归到父元素，模态指针屏蔽下落到根元素）。</summary>
    Element? HitTest(Point position)
    {
        if (_root.Pipeline is not RenderPipeline pipeline) return null;
        var hit = pipeline.HitTest(position);
        if (hit is not null && !ReferenceEquals(hit.Root, _root)) hit = null;
        if (hit is not null && hit.IsTextNode) hit = hit.Parent;
        if (hit is not null && _root.IsPointerBlocked(hit)) hit = _root.RootElement;
        return hit;
    }

    /// <summary>
    /// 从旧目标过渡到 <paramref name="hit"/>：在旧目标上派发 <c>dragleave</c>、在新目标上派发 <c>dragenter</c>（均冒泡），
    /// 返回新目标选择的效应。与 DOM 一致，只有目标变化时才派发 enter / leave，祖先经冒泡收到它们。
    /// </summary>
    DragDropEffects Transition(Element? hit, DataTransfer data, Point position, DragDropEffects allowed, KeyModifiers modifiers)
    {
        if (ReferenceEquals(hit, _target)) return DragDropEffects.None;
        var old = _target;
        if (old is not null && old.IsAttached)
            Dispatch(old, new DragEvent("dragleave", data, position, allowed, modifiers), EventKind.DragLeave);
        SetTarget(hit);
        if (hit is null) return DragDropEffects.None;
        var e = new DragEvent("dragenter", data, position, allowed, modifiers);
        Dispatch(hit, e, EventKind.DragEnter);
        return e.Effect;
    }

    void LeaveChain(Element? target)
    {
        if (target is null || !target.IsAttached) return;
        // 平台回调没有位置与数据：使用最后一次看到的拖动状态
        var data = _lastData ?? EmptyTransfer;
        Dispatch(target, new DragEvent("dragleave", data, _lastPosition, _lastAllowed, _lastModifiers), EventKind.DragLeave);
    }

    // Leave 时平台不提供数据与位置：保留最后一次看到的拖动状态用于 dragleave。
    DataTransfer? _lastData;
    Point _lastPosition;
    DragDropEffects _lastAllowed;
    KeyModifiers _lastModifiers;

    static readonly DataTransfer EmptyTransfer = new();

    void Dispatch(Element target, DragEvent e, EventKind kind)
    {
        _lastData = e.Data;
        _lastPosition = e.Position;
        _lastAllowed = e.AllowedEffects;
        _lastModifiers = e.Modifiers;
        _root.Input.Dispatch(target, e, kind, null);
    }

    /// <summary>目标选择的效应必须是源允许的子集；越界（或 <see cref="DragDropEffects.None"/>）时为 None。</summary>
    internal static DragDropEffects Clamp(DragDropEffects effect, DragDropEffects allowed) => effect & allowed;
}
