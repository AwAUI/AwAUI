using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Router.UnitTests;

public partial class PlatformHistoryAndActivationTests
{
    sealed class FakeLocationHistoryService : LocationHistoryService
    {
        readonly List<string> _entries = new();
        int _index;

        public FakeLocationHistoryService(string initial)
        {
            _entries.Add(initial);
            _index = 0;
        }

        public override string CurrentLocation => _entries[_index];

        public override event Action<string>? LocationChanged;

        public IReadOnlyList<string> Entries => _entries;

        public override void Push(string location)
        {
            if (_index < _entries.Count - 1)
                _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
            _entries.Add(location);
            _index = _entries.Count - 1;
        }

        public override void Replace(string location) => _entries[_index] = location;

        public override void Go(int delta)
        {
            int next = _index + delta;
            if (next < 0 || next >= _entries.Count) return;
            _index = next;
            LocationChanged?.Invoke(_entries[_index]);
        }

        public void SimulateBrowserPop(string rawLocation)
        {
            Push(rawLocation);
            LocationChanged?.Invoke(rawLocation);
        }
    }

    sealed class FakeActivationService : IAppActivationService
    {
        public AppActivationArgs? InitialActivation { get; set; }

        public event Action<AppActivationArgs>? Activated;

        public void RaiseUri(string uri) =>
            Activated?.Invoke(new AppActivationArgs(AppActivationKind.Uri, new Uri(uri)));
    }

    sealed partial class TagPage : Component
    {
        readonly string _id;

        public TagPage(string id) => _id = id;

        protected override Node Build() => new Div { Id = _id };
    }

    [Fact]
    public async Task Platform_router_history_supports_path_mode_with_base_path_and_external_pop()
    {
        var service = new FakeLocationHistoryService("/app/users/10?tab=bio");
        using var history = new PlatformRouterHistory(service, RouterHistoryMode.Path, basePath: "/app");

        var router = Router.Create(cfg =>
        {
            cfg.Page("/", _ => new TagPage("home"));
            cfg.Page("/users/{id:int}", _ => new TagPage("user"));
            cfg.Page("/about", _ => new TagPage("about"));
        }, history);

        await router.InitializeAsync();
        Assert.Equal("/users/10", router.Location.Path);
        Assert.Equal(10, router.Current.Params.Get<int>("id"));
        Assert.Equal("bio", router.Current.Query.GetString("tab"));

        await router.GoAsync("/about");
        Assert.Equal("/app/about", service.CurrentLocation);

        await router.GoAsync("/");
        Assert.Equal("/app", service.CurrentLocation);

        // 模拟浏览器后退（popstate）
        service.Go(-1);
        Assert.Equal("/about", router.Location.Path);
    }

    [Fact]
    public async Task Platform_router_history_supports_hash_mode_for_static_deployments()
    {
        var service = new FakeLocationHistoryService("/index.html#/users/77?ref=mail");
        using var history = new PlatformRouterHistory(service, RouterHistoryMode.Hash);

        var router = Router.Create(cfg =>
        {
            cfg.Page("/", _ => new TagPage("home"));
            cfg.Page("/users/:id", _ => new TagPage("user"));
            cfg.Page("/settings", _ => new TagPage("settings"));
        }, history);

        await router.InitializeAsync();
        Assert.Equal("/users/77", router.Location.Path);
        Assert.Equal("mail", router.Current.Query.GetString("ref"));

        await router.GoAsync("/settings");
        Assert.Equal("#/settings", service.CurrentLocation);

        // 模拟浏览器手动修改 hash
        service.SimulateBrowserPop("/index.html#/users/88");
        Assert.Equal("/users/88", router.Location.Path);
        Assert.Equal(88, router.Current.Params.Get<int>("id"));
    }

    [Fact]
    public void From_platform_falls_back_to_memory_history_when_platform_has_no_location_service()
    {
        var history = PlatformRouterHistory.FromPlatform(null, fallbackInitialLocation: "/start");
        Assert.IsType<MemoryRouterHistory>(history);
        Assert.Equal("/start", history.CurrentLocation);
    }

    [Fact]
    public void Router_view_auto_routes_cold_start_and_hot_start_deep_links_from_activation_service()
    {
        var activation = new FakeActivationService
        {
            InitialActivation = new AppActivationArgs(AppActivationKind.Uri, new Uri("myapp://open/users/42?src=cold")),
        };

        var router = Router.Create(cfg =>
        {
            cfg.DeepLinkIgnoredHosts.Add("open");
            cfg.Page("/", _ => new TagPage("home"));
            cfg.Page("/users/{id:int}", _ => new TagPage("user"));
            cfg.Page("/promo/:code", _ => new TagPage("promo"));
        });

        var root = new UIRoot();
        root.Mount(new RouterView { Router = router, ActivationService = activation });
        root.RunUntilIdle();

        // 冷启动 DeepLink
        Assert.Equal("/users/42", router.Location.Path);
        Assert.Equal(42, router.Current.Params.Get<int>("id"));
        Assert.Equal("cold", router.Current.Query.GetString("src"));

        // 热启动 DeepLink
        activation.RaiseUri("myapp://open/promo/SPRING26?discount=20");
        root.RunUntilIdle();

        Assert.Equal("/promo/SPRING26", router.Location.Path);
        Assert.Equal("SPRING26", router.Current.Params["code"]);
        Assert.Equal(20, router.Current.Query.Get<int>("discount"));
    }
}
