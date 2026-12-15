using AwAUI.UI;

namespace AwAUI.Localization;

/// <summary>
/// 向组件子树提供 <see cref="LocalizationManager"/>（不同窗口 / 子树可使用不同语言）。子树中：
/// <list type="bullet">
/// <item>任意组件用 <c>this.T("key")</c> / <c>this.UseLocalization()</c>（<see cref="LocalizationComponentExtensions"/>）读取；</item>
/// <item>派生自 <see cref="LocalizedComponent"/> 的组件直接写 <c>T("key")</c>；</item>
/// <item><see cref="LocalizedText"/> 自动使用最近的提供者；</item>
/// <item>也可以用 <c>Use&lt;LocalizationManager&gt;()</c> 读取（本组件同时以 <see cref="Context.Provide{T}"/> 提供管理器）。</item>
/// </list>
/// 没有任何提供者时使用 <see cref="LocalizationManager.Default"/>。<see cref="Manager"/> 为 null 时继承上层提供者。
/// <para>
/// <see cref="ApplyDirection"/> 为 true 时以一个 <c>div</c> 包裹子树，并按当前文化写入 <c>dir="rtl|ltr"</c> 与 <c>lang</c> 属性
/// （供 CSS <c>:dir()</c> / <c>:lang()</c> 与双向文本排版使用）。
/// </para>
/// </summary>
/// <example>
/// <code>
/// var i18n = new LocalizationManager(CultureInfo.GetCultureInfo("zh-CN"))
///     .AddSource(JsonLocalizationSource.FromDirectory("Locales"));
/// root.Mount(new LocalizationProvider { Manager = i18n, Child = new App() });
/// </code>
/// </example>
public sealed class LocalizationProvider : Component
{
    // 仅存活实例在首次被后代读取时创建：Props 载体（父组件每次重建 new 出的临时对象）不分配 State，也不会在父组件 Build 中写 State
    State<LocalizationManager?>? _cell;
    LocalizationManager? _manager;

    /// <summary>提供给子树的管理器；为 null 时继承上层提供者或 <see cref="LocalizationManager.Default"/>。</summary>
    public LocalizationManager? Manager
    {
        get => _manager;
        set => _manager = value;
    }

    /// <summary>单个子节点（优先于 <see cref="Children"/>）。</summary>
    public Node? Child { get; set; }

    /// <summary>子节点列表（<c>.awaui</c> 中的子内容）。</summary>
    public NodeList? Children { get; set; }

    /// <summary>是否以带 <c>dir</c> / <c>lang</c> 属性的 <c>div</c> 包裹子树（默认 false，不引入额外元素）。</summary>
    public bool ApplyDirection { get; set; }

    /// <summary><see cref="ApplyDirection"/> 包裹元素的 class。</summary>
    public ClassValue Class { get; set; }

    /// <summary><see cref="ApplyDirection"/> 包裹元素的内联样式。</summary>
    public StyleValue Style { get; set; }

    /// <summary>读取本提供者的管理器（登记响应式依赖）；<see cref="Manager"/> 为 null 时返回 false。</summary>
    internal bool TryRead(out LocalizationManager manager)
    {
        _cell ??= new State<LocalizationManager?>(_manager);
        var m = _cell.Value;
        manager = m!;
        return m is not null;
    }

    /// <inheritdoc />
    protected override Node Build()
    {
        var manager = LocalizationComponentExtensions.Resolve(this);
        Node content = Child ?? (Children is { Count: 1 } single ? single[0] : new Fragment(Children ?? new NodeList()));
        content = Context.Provide(manager, content);
        if (!ApplyDirection) return content;

        var host = new Div { Class = Class, Style = Style, Children = { content } };
        host.Attributes["dir"] = manager.IsRightToLeft.Value ? "rtl" : "ltr";
        host.Attributes["lang"] = manager.Culture.Name;
        return host;
    }

    /// <inheritdoc />
    protected override bool PropsEqual(Component other)
    {
        var o = (LocalizationProvider)other;
        return ReferenceEquals(_manager, o._manager)
            && ReferenceEquals(Child, o.Child)
            && Equals(Children, o.Children)
            && ApplyDirection == o.ApplyDirection
            && Class.Equals(o.Class)
            && Style.Equals(o.Style);
    }

    /// <inheritdoc />
    protected override void AdoptProps(Component other)
    {
        var o = (LocalizationProvider)other;
        _manager = o._manager;
        Child = o.Child;
        Children = o.Children;
        ApplyDirection = o.ApplyDirection;
        Class = o.Class;
        Style = o.Style;
        // 与 ContextProvider 相同：在协调阶段更新共享单元，只让读过它的后代重建
        if (_cell is not null) _cell.Value = _manager;
    }
}
