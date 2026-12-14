using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.UI;
using Xunit;

namespace AwAUI.UI.UnitTests;

public sealed partial class ReactiveStoreTests : IDisposable
{
    public ReactiveStoreTests()
    {
        Stores.Clear();
    }

    public void Dispose()
    {
        Stores.Clear();
    }

    // ---- 测试用模块化 Store 定义 ----

    sealed partial class CounterStore : ReactiveStore
    {
        [State(0)] public partial int Count { get; set; }
        [State("init")] public partial string Label { get; set; }

        [Computed] public int ComputeDoubled() => Count * 2;

        public int InitCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public int EffectRuns { get; private set; }
        public int EffectCleanups { get; private set; }
        public int CleanupCallbacks { get; private set; }
        public bool TrackedResourceDisposed { get; private set; }

        protected override void OnInit()
        {
            InitCalls++;
            AddEffect(() =>
            {
                _ = Count;
                EffectRuns++;
                return () => EffectCleanups++;
            });
            TrackDisposable(new ActionDisposable(() => TrackedResourceDisposed = true));
            OnCleanup(() => CleanupCallbacks++);
        }

        protected override void OnDispose()
        {
            DisposeCalls++;
        }

        public void Increment() => RunAction(nameof(Increment), () => Count++);

        public void IncrementAndRename(string label) => RunAction(nameof(IncrementAndRename), () =>
        {
            Count++;
            Label = label;
        });

        public Task<int> IncrementAsync(int delta) => RunActionAsync(nameof(IncrementAsync), async () =>
        {
            await Task.Yield();
            Count += delta;
            return Count;
        });

        public void FailingAction() => RunAction(nameof(FailingAction), () => throw new InvalidOperationException("boom"));
    }

    sealed partial class ApiBackedStore : ReactiveStore
    {
        public string Endpoint { get; }

        [State(false)] public partial bool Ready { get; set; }

        public ApiBackedStore(string endpoint)
        {
            Endpoint = endpoint;
        }
    }

    sealed partial class CustomSnapshotStore : ReactiveStore
    {
        [State(1)] public partial int Value { get; set; }

        protected override void CollectSnapshot(IDictionary<string, object?> entries)
        {
            entries["Custom"] = Value * 10;
        }
    }

    sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            onDispose();
        }
    }

    // ---- 测试用组件 ----

    sealed partial class CountReader : Component
    {
        public int Builds { get; private set; }
        public CounterStore? ResolvedStore { get; private set; }

        protected override Node Build()
        {
            Builds++;
            var store = UseStore<CounterStore>();
            ResolvedStore = store;
            return new Div { Id = "count", Children = { new Text(store.Count.ToString()) } };
        }
    }

    sealed partial class LabelReader : Component
    {
        public int Builds { get; private set; }

        protected override Node Build()
        {
            Builds++;
            var store = UseStore<CounterStore>();
            return new Div { Id = "label", Children = { new Text(store.Label) } };
        }
    }

    sealed partial class GlobalShell : Component
    {
        public CountReader Counter { get; } = new();
        public LabelReader Label { get; } = new();

        protected override Node Build() => new Div { Children = { Counter, Label } };
    }

    sealed partial class ScopedToggleHost : Component
    {
        readonly State<bool> _showPage = new(true);
        readonly State<int> _parentTick = new(0);
        public CountReader PageReader { get; } = new();
        public List<CounterStore> CreatedStores { get; } = new();

        public bool ShowPage { get => _showPage.Peek(); set => _showPage.Value = value; }
        public int ParentTick { get => _parentTick.Peek(); set => _parentTick.Value = value; }

        protected override Node Build()
        {
            int tick = _parentTick.Value;
            if (!_showPage.Value) return new Div { Id = "empty", Children = { new Text("off:" + tick) } };
            return ProvideStore(
                () =>
                {
                    var s = new CounterStore { Label = "scoped" };
                    CreatedStores.Add(s);
                    return s;
                },
                new Div { Id = "wrap", Children = { new Text("tick:" + tick), PageReader } });
        }
    }

    sealed partial class IsolatedPagesHost : Component
    {
        public CountReader PageA { get; } = new();
        public CountReader PageB { get; } = new();

        protected override Node Build() => new Div
        {
            Children =
            {
                ProvideStore<CounterStore>(PageA),
                ProvideStore<CounterStore>(PageB),
            }
        };
    }

    sealed partial class RegistryRootHost : Component
    {
        public StoreRegistry Registry { get; } = new();
        public CountReader Reader { get; } = new();

        protected override Node Build() => ProvideStore(Registry, Reader, disposeOnUnmount: true);
    }

    static UIRoot Mount(Component root)
    {
        var ui = new UIRoot();
        ui.Mount(root);
        return ui;
    }

    [Fact]
    public void Global_store_works_without_provider_and_updates_fine_grained()
    {
        var shell = new GlobalShell();
        var ui = Mount(shell);

        Assert.Equal(1, shell.Counter.Builds);
        Assert.Equal(1, shell.Label.Builds);

        // 直接全局获取（Pinia/Zustand 风格），无需顶层 Provider
        var store = Stores.Get<CounterStore>();
        Assert.Same(store, shell.Counter.ResolvedStore);
        Assert.Equal(StoreScopeKind.Global, store.Scope);
        Assert.Equal(1, store.InitCalls);

        // 直接写响应式属性：只重建读取 Count 的组件，不重建读取 Label 的组件
        store.Count = 5;
        ui.RunFrame();
        Assert.Equal(2, shell.Counter.Builds);
        Assert.Equal(1, shell.Label.Builds);
        Assert.Equal(10, store.Doubled);

        // 只改 Label：只重建 LabelReader
        store.Label = "updated";
        ui.RunFrame();
        Assert.Equal(2, shell.Counter.Builds);
        Assert.Equal(2, shell.Label.Builds);
    }

    [Fact]
    public void Scoped_store_isolates_pages_survives_parent_rebuild_and_disposes_on_unmount()
    {
        var global = Stores.Get<CounterStore>();
        global.Count = 99;

        var host = new ScopedToggleHost();
        var ui = Mount(host);

        Assert.Single(host.CreatedStores);
        var scoped = host.CreatedStores[0];
        Assert.NotSame(global, scoped);
        Assert.Same(scoped, host.PageReader.ResolvedStore);
        Assert.Equal(StoreScopeKind.Scoped, scoped.Scope);
        Assert.Equal(1, scoped.InitCalls);
        Assert.False(scoped.IsDisposed);

        // 父组件重渲染不会重新创建作用域 Store
        scoped.Increment();
        ui.RunFrame();
        host.ParentTick = 1;
        ui.RunFrame();
        Assert.Single(host.CreatedStores);
        Assert.Same(scoped, host.PageReader.ResolvedStore);
        Assert.Equal(1, scoped.Count);
        Assert.Equal(99, global.Count);

        // 作用域卸载时自动销毁 Store、副作用、托管资源与清理回调
        host.ShowPage = false;
        ui.RunFrame();
        Assert.True(scoped.IsDisposed);
        Assert.Equal(1, scoped.DisposeCalls);
        Assert.True(scoped.TrackedResourceDisposed);
        Assert.Equal(1, scoped.CleanupCallbacks);
        Assert.True(scoped.EffectCleanups >= 1);
        Assert.False(global.IsDisposed);
    }

    [Fact]
    public void Sibling_scoped_providers_keep_independent_instances()
    {
        var host = new IsolatedPagesHost();
        var ui = Mount(host);

        var a = host.PageA.ResolvedStore!;
        var b = host.PageB.ResolvedStore!;
        Assert.NotSame(a, b);

        a.Count = 7;
        ui.RunFrame();

        Assert.Equal(7, a.Count);
        Assert.Equal(0, b.Count);
        Assert.Equal(2, host.PageA.Builds);
        Assert.Equal(1, host.PageB.Builds);
    }

    [Fact]
    public void Ancestor_store_registry_isolates_subtree_from_global_default()
    {
        var global = Stores.Get<CounterStore>();
        global.Count = 42;

        var host = new RegistryRootHost();
        var ui = Mount(host);

        var isolated = host.Reader.ResolvedStore!;
        Assert.NotSame(global, isolated);
        Assert.Equal(0, isolated.Count);

        isolated.Count = 3;
        ui.RunFrame();
        Assert.Equal(3, isolated.Count);
        Assert.Equal(42, global.Count);

        ui.Unmount();
        Assert.True(isolated.IsDisposed);
        Assert.False(global.IsDisposed);
    }

    [Fact]
    public void Subscribe_tracks_selected_slice_and_batches_actions()
    {
        using var store = new CounterStore();
        store.Initialize();

        var seenCounts = new List<(int Next, int Prev)>();
        var rawChanges = new List<StoreStateChange>();
        var actions = new List<StoreActionEvent>();

        using var subSlice = store.Subscribe(() => store.Count, (next, prev) => seenCounts.Add((next, prev)), fireImmediately: true);
        using var subRaw = store.Subscribe(c => rawChanges.Add(c));
        using var subAction = store.SubscribeActions(a => actions.Add(a));

        Assert.Single(seenCounts);
        Assert.Equal((0, 0), seenCounts[0]);

        // 修改无关属性不触发 Count 选择器订阅
        store.Label = "quiet";
        Assert.Single(seenCounts);
        Assert.Single(rawChanges);
        Assert.Equal("Label", rawChanges[0].MemberName);
        Assert.Equal("init", rawChanges[0].PreviousValue);
        Assert.Equal("quiet", rawChanges[0].CurrentValue);

        // RunAction 批处理：合并为单次响应式刷新并广播 Before / After
        int combinedRuns = 0;
        using var combined = Reactive.Effect(() =>
        {
            _ = store.Count;
            _ = store.Label;
            combinedRuns++;
        });
        Assert.Equal(1, combinedRuns);

        store.IncrementAndRename("batched");
        Assert.Equal(2, combinedRuns); // 两次写入在 Batch 内合并为一次刷新
        Assert.Equal(2, seenCounts.Count);
        Assert.Equal((1, 0), seenCounts[1]);
        Assert.Equal(2, actions.Count);
        Assert.Equal(StoreActionPhase.Before, actions[0].Phase);
        Assert.Equal(StoreActionPhase.After, actions[1].Phase);
        Assert.Equal(nameof(CounterStore.IncrementAndRename), actions[1].ActionName);

        // Action 抛异常广播 Error 阶段
        Assert.Throws<InvalidOperationException>(() => store.FailingAction());
        Assert.Equal(StoreActionPhase.Error, actions[^1].Phase);
        Assert.IsType<InvalidOperationException>(actions[^1].Exception);

        // 退订后不再接收通知
        subSlice.Dispose();
        store.Count = 10;
        Assert.Equal(2, seenCounts.Count);
    }

    [Fact]
    public async Task Async_action_reports_before_and_after_events()
    {
        using var store = new CounterStore();
        store.Initialize();

        var phases = new List<StoreActionPhase>();
        using var sub = store.SubscribeActions(ev => phases.Add(ev.Phase));

        int total = await store.IncrementAsync(5);
        Assert.Equal(5, total);
        Assert.Equal(5, store.Count);
        Assert.Equal([StoreActionPhase.Before, StoreActionPhase.After], phases);
    }

    [Fact]
    public void Snapshot_and_devtools_hooks_are_zero_reflection_and_untracked()
    {
        var created = new List<ReactiveStore>();
        var disposed = new List<ReactiveStore>();
        var changed = new List<StoreStateChange>();

        Action<ReactiveStore> onCreated = s => created.Add(s);
        Action<ReactiveStore> onDisposed = s => disposed.Add(s);
        Action<StoreStateChange> onChanged = c => changed.Add(c);

        StoreDevTools.StoreCreated += onCreated;
        StoreDevTools.StoreDisposed += onDisposed;
        StoreDevTools.StateChanged += onChanged;
        try
        {
            var store = Stores.Get<CounterStore>();
            Assert.Contains(store, created);
            Assert.Contains(store, StoreDevTools.GetActiveStores());

            store.Count = 4;
            store.Label = "hello";
            Assert.Contains(changed, c => ReferenceEquals(c.Store, store) && c.MemberName == "Count" && Equals(c.CurrentValue, 4));
            Assert.Contains(changed, c => ReferenceEquals(c.Store, store) && c.MemberName == "Label" && Equals(c.CurrentValue, "hello"));

            // GetSnapshot 在 Untrack 中执行，不向外部 Effect 登记依赖
            int effectRuns = 0;
            StoreSnapshot? snap = null;
            using (Reactive.Effect(() =>
            {
                effectRuns++;
                snap = store.GetSnapshot();
            }))
            {
                Assert.Equal(1, effectRuns);
                Assert.NotNull(snap);
                Assert.Equal(4, snap!.Entries["Count"]);
                Assert.Equal("hello", snap.Entries["Label"]);
                Assert.Equal(8, snap.Entries["Doubled"]);

                store.Count = 5;
                Assert.Equal(1, effectRuns); // 未被 GetSnapshot 订阅
            }

            var allSnaps = StoreDevTools.CaptureAllSnapshots();
            Assert.Contains(allSnaps, s => s.StoreType == typeof(CounterStore) && Equals(s.Entries["Count"], 5));

            Stores.Reset<CounterStore>();
            Assert.Contains(store, disposed);
            Assert.DoesNotContain(store, StoreDevTools.GetActiveStores());
        }
        finally
        {
            StoreDevTools.StoreCreated -= onCreated;
            StoreDevTools.StoreDisposed -= onDisposed;
            StoreDevTools.StateChanged -= onChanged;
        }
    }

    [Fact]
    public void Custom_factory_registration_and_custom_snapshot_override_work()
    {
        Stores.Register(() => new ApiBackedStore("https://api.example.com"));
        Assert.True(Stores.TryGet<ApiBackedStore>(out var api));
        Assert.Equal("https://api.example.com", api.Endpoint);
        Assert.Equal(StoreScopeKind.Global, api.Scope);

        using var custom = new CustomSnapshotStore { Value = 3 };
        custom.Initialize();
        var snap = custom.GetSnapshot();
        Assert.Single(snap.Entries);
        Assert.Equal(30, snap.Entries["Custom"]);
    }
}
