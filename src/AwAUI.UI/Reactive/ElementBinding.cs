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

    /// <summary>
    /// 零分配格式化直绑辅助（design/39 D87）：复用 <c>char[]</c> 缓冲调用 <see cref="ISpanFormattable.TryFormat"/>，
    /// 仅当格式化后的字符序列确实变化时才生成新 <see cref="string"/>，高频数字/遥测面板在值未变或舍入等价时 0 字符串分配。
    /// </summary>
    public static Func<string?> CreateFormattedGetter<T>(Func<T> getter, string? format = null, IFormatProvider? provider = null)
        where T : ISpanFormattable
    {
        if (getter is null) throw new ArgumentNullException(nameof(getter));
        var prov = provider ?? CultureInfo.InvariantCulture;
        char[] buf = new char[64];
        string? cached = null;
        return () =>
        {
            T value = getter();
            int written;
            while (!value.TryFormat(buf, out written, format.AsSpan(), prov))
            {
                if (buf.Length >= 4096)
                {
                    string fallback = value.ToString(format, prov);
                    if (cached is not null && string.Equals(cached, fallback, StringComparison.Ordinal))
                        return cached;
                    cached = fallback;
                    return cached;
                }
                buf = new char[buf.Length * 2];
            }
            var span = buf.AsSpan(0, written);
            if (cached is not null && span.SequenceEqual(cached.AsSpan()))
                return cached;
            cached = new string(span);
            return cached;
        };
    }

    /// <summary>
    /// 真正零字符串分配的格式化直写器（design/39 D87）：用栈上缓冲将 <see cref="ISpanFormattable"/>
    /// 直接写入 <see cref="TextElement.SetFormattedContent"/>，配合 <c>TextLayout.TryUpdateTextOnlyFastAscii(ReadOnlySpan&lt;char&gt;)</c>
    /// 全链路零 <see cref="string"/> 堆分配。
    /// </summary>
    internal static Action<TextElement> CreateFormattedWriter<T>(Func<T> getter, string? format = null, IFormatProvider? provider = null)
        where T : ISpanFormattable
    {
        if (getter is null) throw new ArgumentNullException(nameof(getter));
        var prov = provider ?? CultureInfo.InvariantCulture;
        if (getter is Func<double> number && ReferenceEquals(prov, CultureInfo.InvariantCulture)
            && format is ['F' or 'f', >= '0' and <= '9'])
            return CreateFixedWriter(number, format);

        return target =>
        {
            T value = getter();
            Span<char> stackBuf = stackalloc char[128];
            if (value.TryFormat(stackBuf, out int written, format.AsSpan(), prov))
            {
                target.SetFormattedContent(stackBuf[..written]);
                return;
            }
            WriteLongValue(target, value, format, prov);
        };
    }

    // 在绑定时解析固定小数位数。缩放后小于 2^50 时，乘法的绝对舍入误差至多 1/16。
    // 只接受离整数不到 1/4 的结果，半整数附近、极大值及非有限值均由原格式化器处理。
    static Action<TextElement> CreateFixedWriter(Func<double> getter, string format)
    {
        int places = format[1] - '0';
        int scale = 1;
        for (int i = 0; i < places; i++) scale *= 10;
        return target =>
        {
            double value = getter();
            double scaled = Math.Abs(value) * scale;
            double rounded = Math.Round(scaled);
            Span<char> buffer = stackalloc char[32];
            if (scaled < 1_125_899_906_842_624d && Math.Abs(scaled - rounded) < 0.25)
            {
                int end = buffer.Length;
                ulong digits = (ulong)rounded;
                if (places != 0)
                {
                    for (int i = 0; i < places; i++)
                    {
                        buffer[--end] = (char)('0' + digits % 10);
                        digits /= 10;
                    }
                    buffer[--end] = '.';
                }
                do
                {
                    buffer[--end] = (char)('0' + digits % 10);
                    digits /= 10;
                } while (digits != 0);
                if (double.IsNegative(value)) buffer[--end] = '-';
                target.SetFormattedContent(buffer[end..]);
            }
            else if (value.TryFormat(buffer, out int written, format, CultureInfo.InvariantCulture))
                target.SetFormattedContent(buffer[..written]);
            else
                WriteLongValue(target, value, format, CultureInfo.InvariantCulture);
        };
    }

    // 超长文本的数组租借与异常清理单独执行，短文本无需保留池化数组的异常处理栈帧。
    static void WriteLongValue<T>(TextElement target, T value, string? format, IFormatProvider provider)
        where T : ISpanFormattable
    {
        for (int size = 256; size <= 4096; size *= 2)
        {
            char[] rented = System.Buffers.ArrayPool<char>.Shared.Rent(size);
            try
            {
                if (value.TryFormat(rented, out int written, format.AsSpan(), provider))
                {
                    target.SetFormattedContent(rented.AsSpan(0, written));
                    return;
                }
            }
            finally
            {
                System.Buffers.ArrayPool<char>.Shared.Return(rented);
            }
        }
        target.SetContent(value.ToString(format, provider));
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
    Func<string?>? _getter;
    Action<TextElement>? _formattedWriter;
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

    public ElementBindingObserver(Element element, Action<TextElement> formattedWriter)
    {
        _element = element;
        _target = ElementBindingTarget.TextContent;
        _formattedWriter = formattedWriter;
    }

    public Element Element => _element;
    public ElementBindingTarget Target => _target;
    public Func<string?>? Getter => _getter;
    internal bool IsDisposed => _getter is null && _formattedWriter is null;

    internal override bool IsLinked => _element.IsAttached;

    internal override void Schedule() => Schedule(ReactiveRuntime.Current);

    internal void Schedule(ReactiveRuntime rt) => _element.Root?.ScheduleAttachedBinding(this, rt);

    public void UpdateGetter(Func<string?> getter)
    {
        if (_formattedWriter is null && Equals(_getter, getter))
        {
            if (_status != CellStatus.Clean && ReactiveRuntime.ShouldRun(this))
                EvaluateAndApply();
            return;
        }
        _formattedWriter = null;
        _getter = getter;
        EvaluateAndApply();
    }

    public void UpdateFormattedWriter(Action<TextElement> writer)
    {
        if (_getter is null && Equals(_formattedWriter, writer))
        {
            if (_status != CellStatus.Clean && ReactiveRuntime.ShouldRun(this))
                EvaluateAndApply();
            return;
        }
        _getter = null;
        _formattedWriter = writer;
        _hasLastValue = false;
        _lastValue = null;
        EvaluateAndApply();
    }

    public void EvaluateAndApply() => EvaluateAndApply(ReactiveRuntime.Current);

    internal void EvaluateAndApply(ReactiveRuntime rt)
    {
        _status = CellStatus.Clean;
        var frame = rt.PushFrame(this);
        string? value = null;
        Exception? error = null;
        bool stale;
        bool handledByWriter = false;
        try
        {
            try
            {
                if (_formattedWriter is { } writer && _element is TextElement te)
                {
                    writer(te);
                    handledByWriter = true;
                }
                else if (_getter is { } getter)
                {
                    value = getter();
                }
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

        if (!handledByWriter && (!_hasLastValue || !ReferenceEquals(_lastValue, value)))
            ApplyValue(value);

        if (stale && _element.Root is { } activeRoot)
        {
            _status = CellStatus.Dirty;
            activeRoot.ScheduleAttachedBinding(this, rt);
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
        // 协调时元素可能原地复用，根相同。让帧内已排队的旧绑定通过 ShouldRun 直接跳过。
        _status = CellStatus.Clean;
        _queued = false;
        _getter = null;
        _formattedWriter = null;
        _lastValue = null;
        ReactiveRuntime.UnlinkAll(this);
    }
}
