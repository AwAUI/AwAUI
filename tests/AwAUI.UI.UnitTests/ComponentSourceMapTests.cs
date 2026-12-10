using System;
using System.Runtime.CompilerServices;
using AwAUI.Diagnostics.Inspection;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 元素/组件源码位置注册表：登记与读取、按文件:行:列反查最深层级、缺失条目、弱表回收与 Reset。
/// 与热重载测试同属串行集合，避免进程级特性开关互相干扰。
/// </summary>
[Collection(nameof(HotReloadSerialCollection))]
public sealed partial class ComponentSourceMapTests : IDisposable
{
    const string File = "Views/Counter.awaui";

    readonly HotReloadSwitchScope _scope = new(true);

    public ComponentSourceMapTests() => ComponentSourceMap.Reset();

    public void Dispose()
    {
        ComponentSourceMap.Reset();
        _scope.Dispose();
    }

    sealed partial class ProbeComponent : Component
    {
        protected override Node Build() => new Div();
    }

    [Fact]
    public void Register_and_retrieve_instance_location()
    {
        var component = new ProbeComponent();
        var location = new ComponentSourceLocation(File, 3, 5, 3, 20);

        ComponentSourceMap.Register(component, location);

        Assert.True(ComponentSourceMap.TryGetSourceLocation(component, out var retrieved));
        Assert.Equal(location, retrieved);
        Assert.Equal(File, retrieved.FilePath);
        Assert.Equal(3, retrieved.Line);
        Assert.Equal(5, retrieved.Column);
        Assert.Equal(3, retrieved.EndLine);
        Assert.Equal(20, retrieved.EndColumn);
    }

    [Fact]
    public void Type_registration_is_a_fallback_and_instance_overrides_it()
    {
        var typeLocation = new ComponentSourceLocation(File, 1, 1, 1, 10);
        var instanceLocation = new ComponentSourceLocation("Views/Other.awaui", 8, 2, 8, 4);
        ComponentSourceMap.Register(typeof(ProbeComponent), typeLocation);

        var withoutInstance = new ProbeComponent();
        Assert.True(ComponentSourceMap.TryGetSourceLocation(withoutInstance, out var fromType));
        Assert.Equal(typeLocation, fromType);

        var withInstance = new ProbeComponent();
        ComponentSourceMap.Register(withInstance, instanceLocation);
        Assert.True(ComponentSourceMap.TryGetSourceLocation(withInstance, out var fromInstance));
        Assert.Equal(instanceLocation, fromInstance);
        Assert.True(ComponentSourceMap.TryGetTypeSourceLocation(typeof(ProbeComponent), out var stillType));
        Assert.Equal(typeLocation, stillType);
    }

    [Fact]
    public void Element_without_own_location_falls_back_to_its_owner_component()
    {
        var owner = new ProbeComponent();
        var location = new ComponentSourceLocation(File, 7, 3, 7, 40);
        ComponentSourceMap.Register(owner, location);

        var element = new Element("div") { _owner = owner };

        Assert.True(ComponentSourceMap.TryGetSourceLocation(element, out var retrieved));
        Assert.Equal(location, retrieved);
    }

    [Fact]
    public void Reverse_lookup_picks_the_deepest_containing_range()
    {
        var outer = new Element("div");
        var inner = new Element("span");
        var sibling = new Element("p");
        ComponentSourceMap.Register(outer, new ComponentSourceLocation(File, 1, 1, 10, 1));
        ComponentSourceMap.Register(inner, new ComponentSourceLocation(File, 2, 1, 4, 20));
        ComponentSourceMap.Register(sibling, new ComponentSourceLocation(File, 2, 1, 2, 8));

        // 行 3 只落在 inner / outer：inner 区间更窄，胜出。
        Assert.True(ComponentSourceMap.TryFindAtPosition(File, 3, 1, out var target, out var location));
        Assert.Same(inner, target);
        Assert.Equal(new ComponentSourceLocation(File, 2, 1, 4, 20), location);

        // 行 6 只落在 outer。
        Assert.True(ComponentSourceMap.TryFindElementAtPosition(File, 6, 1, out var element, out var outerLocation));
        Assert.Same(outer, element);
        Assert.Equal(new ComponentSourceLocation(File, 1, 1, 10, 1), outerLocation);

        // 行 2 列 1 同时落在 sibling / inner / outer；inner 跨 3 行，sibling 跨 1 行，sibling 更窄。
        Assert.True(ComponentSourceMap.TryFindElementAtPosition(File, 2, 1, out element, out _));
        Assert.Same(sibling, element);

        // 组件级条目即使更窄，也不会挡住元素反查。
        ComponentSourceMap.Register(new ProbeComponent(), new ComponentSourceLocation(File, 3, 1));
        Assert.True(ComponentSourceMap.TryFindAtPosition(File, 3, 1, out var componentTarget, out _));
        Assert.IsType<ProbeComponent>(componentTarget);
        Assert.True(ComponentSourceMap.TryFindElementAtPosition(File, 3, 1, out element, out _));
        Assert.Same(inner, element);
    }

    [Fact]
    public void Missing_entries_return_false_and_reset_clears_everything()
    {
        Assert.False(ComponentSourceMap.TryGetSourceLocation(new ProbeComponent(), out _));
        Assert.False(ComponentSourceMap.TryFindAtPosition(File, 1, 1, out _, out _));

        var component = new ProbeComponent();
        var element = new Element("div");
        ComponentSourceMap.Register(component, new ComponentSourceLocation(File, 1, 1));
        ComponentSourceMap.Register(element, new ComponentSourceLocation(File, 2, 1, 2, 5));
        ComponentSourceMap.Register(typeof(ProbeComponent), new ComponentSourceLocation(File, 3, 1));
        Assert.Equal(3, ComponentSourceMap.Count);

        ComponentSourceMap.Reset();

        Assert.Equal(0, ComponentSourceMap.Count);
        Assert.False(ComponentSourceMap.TryGetSourceLocation(component, out _));
        Assert.False(ComponentSourceMap.TryFindAtPosition(File, 2, 1, out _, out _));
    }

    [Fact]
    public void Registration_is_a_no_op_when_source_locations_are_disabled()
    {
        using var off = new HotReloadSwitchScope(false);

        var component = new ProbeComponent();
        ComponentSourceMap.Register(component, new ComponentSourceLocation(File, 1, 1));

        Assert.False(ComponentSourceMap.TryGetSourceLocation(component, out _));
        Assert.Equal(0, ComponentSourceMap.Count);
    }

    [Fact]
    public void Instance_entry_is_removed_when_the_component_is_collected()
    {
        var weak = RegisterTransient();
        for (int i = 0; i < 20 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(weak.IsAlive, "测试对象应已被回收");
        Assert.False(ComponentSourceMap.TryFindAtPosition(File, 5, 1, out _, out _));
        Assert.Equal(0, ComponentSourceMap.Count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference RegisterTransient()
    {
        var component = new ProbeComponent();
        ComponentSourceMap.Register(component, new ComponentSourceLocation(File, 5, 1, 5, 9));
        return new WeakReference(component);
    }

    [Fact]
    public void Protocol_source_location_keeps_the_end_of_the_range()
    {
        var location = new ComponentSourceLocation(File, 12, 4, 14, 18).ToSourceLocation();

        Assert.Equal(File, location.File);
        Assert.Equal(12, location.Line);
        Assert.Equal(4, location.Column);
        Assert.Equal(14, location.EndLine);
        Assert.Equal(18, location.EndColumn);
        Assert.True(location.HasRange);
    }
}
