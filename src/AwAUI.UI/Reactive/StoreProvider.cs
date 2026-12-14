using System;

namespace AwAUI.UI;

/// <summary>
/// 响应式 Store 作用域提供者（Provide / Inject 风格）：
/// <list type="bullet">
/// <item>
/// <b>工厂托管模式</b>（传入 <see cref="Factory"/>）：首次挂载时惰性创建一次 <typeparamref name="TStore"/> 实例，
/// 父组件重渲染期间保持同一实例不重建，并在本作用域卸载时自动调用 <see cref="IDisposable.Dispose"/> 防止内存泄漏。
/// </item>
/// <item>
/// <b>外部实例模式</b>（传入 <see cref="Instance"/>）：向子树注入指定实例（默认不接管释放；设置 <see cref="DisposeOnUnmount"/> 为 <c>true</c> 时随卸载释放）。
/// </item>
/// </list>
/// 后代组件无论嵌套多深，均可通过 <c>UseStore&lt;TStore&gt;()</c>、<c>TryUseStore&lt;TStore&gt;(out _)</c> 或 <c>Use&lt;TStore&gt;()</c> 获取；
/// 内层 <see cref="StoreProvider{TStore}"/> 会自然遮蔽外层与全局实例，实现页面级/模块级状态隔离。
/// </summary>
public sealed class StoreProvider<TStore> : Component where TStore : class
{
    TStore? _ownedInstance;
    bool _ownsCurrentInstance;

    /// <summary>要注入的外部 Store 实例（与 <see cref="Factory"/> 二选一）。</summary>
    public TStore? Instance { get; set; }

    /// <summary>作用域首次挂载时创建托管 Store 的工厂（卸载时自动释放）。</summary>
    public Func<TStore>? Factory { get; set; }

    /// <summary>使用 <see cref="Instance"/> 注入外部实例时，是否在作用域卸载时一并释放它（默认 false）。</summary>
    public bool DisposeOnUnmount { get; set; }

    /// <summary>接收该 Store 作用域的子树节点。</summary>
    public Node? Child { get; set; }

    protected override Node Build()
    {
        TStore active = ResolveActiveInstance();
        return Context.Provide(active, Child ?? new Fragment());
    }

    TStore ResolveActiveInstance()
    {
        if (Instance is { } external)
        {
            if (_ownsCurrentInstance && _ownedInstance is not null && !ReferenceEquals(_ownedInstance, external))
            {
                DisposeOwned();
            }
            _ownedInstance = external;
            _ownsCurrentInstance = DisposeOnUnmount;
            if (external is ReactiveStore rs) rs.EnsureInitialized(StoreScopeKind.Scoped);
            return external;
        }

        if (_ownedInstance is null)
        {
            if (Factory is null)
                throw new InvalidOperationException("StoreProvider<" + typeof(TStore).Name + "> 必须提供 Instance 或 Factory。");
            _ownedInstance = Factory() ?? throw new InvalidOperationException("StoreProvider<" + typeof(TStore).Name + "> 的 Factory 不能返回 null。");
            _ownsCurrentInstance = true;
            if (_ownedInstance is ReactiveStore rs) rs.EnsureInitialized(StoreScopeKind.Scoped);
        }
        return _ownedInstance;
    }

    protected override void OnUnmount()
    {
        if (_ownsCurrentInstance)
        {
            DisposeOwned();
        }
        else if (Instance is null)
        {
            _ownedInstance = null;
        }
    }

    void DisposeOwned()
    {
        var inst = _ownedInstance;
        _ownedInstance = null;
        _ownsCurrentInstance = false;
        if (inst is IDisposable d) d.Dispose();
    }

    protected override bool CanAdoptProps(Component other)
    {
        var o = (StoreProvider<TStore>)other;
        bool wasExternal = Instance is not null;
        bool isExternal = o.Instance is not null;
        return wasExternal == isExternal;
    }

    protected override bool PropsEqual(Component other)
    {
        var o = (StoreProvider<TStore>)other;
        return ReferenceEquals(Instance, o.Instance)
            && DisposeOnUnmount == o.DisposeOnUnmount
            && ReferenceEquals(Child, o.Child);
    }

    protected override void AdoptProps(Component other)
    {
        var o = (StoreProvider<TStore>)other;
        if (Instance is not null && o.Instance is not null && !ReferenceEquals(Instance, o.Instance) && _ownsCurrentInstance)
        {
            DisposeOwned();
        }
        Instance = o.Instance;
        Factory = o.Factory;
        DisposeOnUnmount = o.DisposeOnUnmount;
        Child = o.Child;
    }
}
