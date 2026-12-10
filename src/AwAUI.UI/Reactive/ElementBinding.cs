using System;
using System.ComponentModel;
using System.Globalization;

namespace AwAUI.UI;

/// <summary>
/// <c>.awaui</c> 编译器生成的细粒度直绑辅助（不供手写代码使用）：只引用 <see cref="State{T}"/> / <see cref="Computed{T}"/> 的
/// <c>&lt;text&gt;@expr&lt;/text&gt;</c> 生成为文本直绑，状态变化时只改写该元素，不重建组件。
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class DirectBinding
{
    /// <summary>
    /// 表达式的静态类型一定得到文字（字符串、值类型、非节点的密封类）时把它绑定为 <paramref name="node"/> 的内容；
    /// 可能是节点（<see cref="Node"/>、<see cref="NodeList"/>、<see cref="object"/>、接口、可派生类）时退回到与普通子节点完全相同的写法
    /// （在 Build 中求值，依赖由组件收集）。文字格式与 <see cref="Node.From"/> 一致。
    /// </summary>
    public static void Text<T>(global::AwAUI.UI.Text node, Func<T> getter)
    {
        if (Textual<T>.Value)
        {
            node.BindContent = () => ToText(getter());
            return;
        }
        var list = new NodeList(1);
        list.Add(Node.From(getter()));
        node.Children = list;
    }

    static string? ToText<T>(T value)
    {
        if (value is null) return null;
        if (typeof(T) == typeof(string)) return (string)(object)value;
        if (value is IFormattable f) return f.ToString(null, CultureInfo.CurrentCulture);
        return value.ToString() ?? "";
    }

    static class Textual<T>
    {
        public static readonly bool Value = Compute();

        static bool Compute()
        {
            var t = typeof(T);
            if (t == typeof(string) || t.IsValueType) return true;
            if (t == typeof(object) || typeof(Node).IsAssignableFrom(t) || typeof(NodeList).IsAssignableFrom(t)) return false;
            return t.IsSealed;
        }
    }
}

internal enum ElementBindingTarget : byte
{
    Class = 0,
    Style = 1,
    TextContent = 2,
}

/// <summary>
/// 元素属性的细粒度响应式观察者：直接将 <see cref="State{T}"/> / <see cref="Computed{T}"/> 的派生字符串同步到存活的
/// <see cref="Element"/>（类名、内联样式或文本内容），更新时为 O(1) 原地标脏，完全跳过父组件的 <c>Build()</c> 与虚拟节点对账。
/// </summary>
internal sealed class ElementBindingObserver : ReactiveCell
{
    readonly Element _element;
    readonly ElementBindingTarget _target;
    Func<string?> _getter;
    string? _lastValue;
    bool _hasLastValue;
    internal bool _queued;
    internal ElementBindingObserver? _next;

    public ElementBindingObserver(Element element, ElementBindingTarget target, Func<string?> getter)
    {
        _element = element;
        _target = target;
        _getter = getter;
    }

    public Element Element => _element;
    public ElementBindingTarget Target => _target;
    public Func<string?> Getter => _getter;

    internal override bool IsLinked => _element.IsAttached;

    internal override void Schedule()
    {
        if (_element.Root is { } root)
            root.ScheduleBinding(this);
    }

    public void UpdateGetter(Func<string?> getter)
    {
        if (Equals(_getter, getter))
        {
            if (_status != CellStatus.Clean && ReactiveRuntime.ShouldRun(this))
                EvaluateAndApply();
            return;
        }
        _getter = getter;
        EvaluateAndApply();
    }

    public void EvaluateAndApply()
    {
        _status = CellStatus.Clean;
        var rt = ReactiveRuntime.Current;
        var frame = rt.PushFrame(this);
        string? value = null;
        Exception? error = null;
        bool stale;
        try
        {
            try
            {
                value = _getter();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }
        finally
        {
            stale = rt.FinishTracking(this, frame);
            rt.PopFrame();
        }

        if (error is not null)
        {
            if (_element.Root is { } root)
                root.ReportError(error, _element.Owner, ErrorPhase.Build);
            else
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            return;
        }

        ApplyValue(value);

        if (stale && _element.Root is { } activeRoot)
        {
            _status = CellStatus.Dirty;
            activeRoot.ScheduleBinding(this);
        }
    }

    void ApplyValue(string? value)
    {
        if (_hasLastValue && string.Equals(_lastValue, value, StringComparison.Ordinal))
            return;
        _hasLastValue = true;
        _lastValue = value;
        switch (_target)
        {
            case ElementBindingTarget.Class:
                _element.SetClasses(new ClassValue(value));
                break;
            case ElementBindingTarget.Style:
                _element.SetInlineStyle(new StyleValue(value).Text);
                break;
            case ElementBindingTarget.TextContent:
                if (_element is TextElement te) te.SetContent(value);
                else if (_element is TextNodeElement tne) tne.SetText(value ?? "");
                break;
        }
    }

    public void OnAttached(UIRoot root)
    {
        var deps = _deps;
        if (deps is null)
        {
            EvaluateAndApply();
            return;
        }
        bool stale = _status != CellStatus.Clean;
        for (int i = 0; i < deps.Count; i++)
        {
            var e = deps[i];
            ReactiveRuntime.Link(e);
            if (e.Source._version != e.Version) stale = true;
        }
        if (stale)
        {
            _status = CellStatus.Dirty;
            root.ScheduleBinding(this);
        }
    }

    public void OnDetached()
    {
        _queued = false;
        _hasLastValue = false;
        _lastValue = null;
        var deps = _deps;
        if (deps is null) return;
        for (int i = 0; i < deps.Count; i++)
        {
            var e = deps[i];
            if (e.Linked) ReactiveRuntime.Unlink(e);
        }
    }

    public void Dispose()
    {
        _queued = false;
        ReactiveRuntime.UnlinkAll(this);
    }
}
