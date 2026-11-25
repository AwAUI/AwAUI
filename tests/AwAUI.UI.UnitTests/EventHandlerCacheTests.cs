using System;
using AwAUI.UI;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 生成代码使用的带缓存 <see cref="EventHandlers"/>.Wrap：源处理器与上次相等（同一目标与方法）时复用上次的结果，
/// 捕获了局部变量的闭包每次都不同，必须照常换成新的处理器。
/// </summary>
public class EventHandlerCacheTests
{
    int _clicks;
    Delegate? _source;
    Action<PointerEvent>? _result;

    void Click() => _clicks++;

    void ClickWith(PointerEvent e) => _clicks++;

    [Fact]
    public void Parameterless_method_group_reuses_the_wrapper_while_the_handler_is_equal()
    {
        var first = EventHandlers.Wrap(ref _source, ref _result, Click);
        var second = EventHandlers.Wrap(ref _source, ref _result, Click);   // 新的委托实例，但目标与方法相同
        Assert.NotNull(first);
        Assert.Same(first, second);
        second!(new PointerEvent("click"));
        Assert.Equal(1, _clicks);
    }

    [Fact]
    public void Single_argument_handler_is_returned_as_the_same_instance_while_equal()
    {
        var first = EventHandlers.Wrap<PointerEvent>(ref _source, ref _result, ClickWith);
        var second = EventHandlers.Wrap<PointerEvent>(ref _source, ref _result, ClickWith);
        Assert.Same(first, second);
    }

    [Fact]
    public void Closures_over_changing_locals_are_not_reused()
    {
        int seen = -1;
        Action<PointerEvent>? last = null;
        for (int i = 0; i < 3; i++)
        {
            int captured = i;
            var h = EventHandlers.Wrap(ref _source, ref _result, () => seen = captured);
            Assert.NotSame(last, h);
            h!(new PointerEvent("click"));
            Assert.Equal(i, seen);
            last = h;
        }
    }

    [Fact]
    public void Different_methods_replace_the_cached_wrapper_and_null_clears_the_assignment()
    {
        var a = EventHandlers.Wrap(ref _source, ref _result, Click);
        var b = EventHandlers.Wrap(ref _source, ref _result, () => _clicks += 10);
        Assert.NotSame(a, b);
        b!(new PointerEvent("click"));
        Assert.Equal(10, _clicks);
        Assert.Null(EventHandlers.Wrap(ref _source, ref _result, (Action?)null));
    }
}
