using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Router.UnitTests;

public partial class RouterComponentsTests
{
    sealed partial class MainShellLayout : Component
    {
        public int MountCount { get; private set; }

        protected override void OnMount() => MountCount++;

        protected override Node Build()
        {
            var route = this.UseRoute();
            return new Div
            {
                Id = "main-shell",
                Children =
                {
                    new Div { Id = "shell-title", Children = { new AwAUI.UI.Text(route.Meta.Title ?? "Untitled") } },
                    new RouterLink { Id = "link-home", To = "/", Exact = true, Label = "Home" },
                    new RouterLink { Id = "link-about", To = "/about", Label = "About" },
                    new RouterOutlet { Id = "main-outlet" },
                },
            };
        }
    }

    sealed partial class TabShellLayout : Component
    {
        protected override Node Build() => new Div
        {
            Id = "tab-shell",
            Children = { new RouterOutlet { Id = "tab-outlet" } },
        };
    }

    sealed partial class StatefulCounterPage : Component, IDisposable
    {
        public StatefulCounterPage(string id) => PageId = id;

        public string PageId { get; }

        public int Counter { get; set; }

        public int MountCount { get; private set; }

        public bool Disposed { get; private set; }

        protected override void OnMount() => MountCount++;

        protected override Node Build() => new Div { Id = PageId, Children = { new AwAUI.UI.Text(PageId) } };

        public void Dispose() => Disposed = true;
    }

    sealed partial class LoadingSpinner : Component
    {
        protected override Node Build() => new Div { Id = "loading-spinner" };
    }

    sealed partial class ErrorFallbackView : Component
    {
        readonly string _msg;

        public ErrorFallbackView(string msg) => _msg = msg;

        protected override Node Build() => new Div { Id = "error-view", Children = { new AwAUI.UI.Text(_msg) } };
    }

    sealed class TestBackButtonService : IBackButtonService
    {
        public event Action? BackRequested;

        public void Raise() => BackRequested?.Invoke();
    }

    static Element? FindById(Element root, string id)
    {
        if (root.Id == id) return root;
        foreach (var child in root.Children)
        {
            var hit = FindById(child, id);
            if (hit is not null) return hit;
        }
        return null;
    }

    [Fact]
    public async Task Shell_layout_is_reused_across_child_navigations_and_router_link_updates_reactively()
    {
        MainShellLayout? shell = null;
        StatefulCounterPage? homePage = null;

        var router = Router.Create(cfg =>
        {
            cfg.Shell(_ => shell = new MainShellLayout(), s =>
            {
                s.Page("/", _ => homePage = new StatefulCounterPage("page-home"),
                    meta: new RouteMeta { Title = "Home" });
                s.Page("/about", _ => new StatefulCounterPage("page-about"),
                    meta: new RouteMeta { Title = "About" });
            });
        });

        var root = new UIRoot();
        root.Mount(new RouterView { Router = router });
        root.RunUntilIdle();

        Assert.NotNull(shell);
        Assert.Equal(1, shell!.MountCount);
        Assert.NotNull(FindById(root.RootElement, "page-home"));
        Assert.Null(FindById(root.RootElement, "page-about"));

        var linkHome = FindById(root.RootElement, "link-home")!;
        var linkAbout = FindById(root.RootElement, "link-about")!;
        Assert.NotNull(linkHome.GetAttribute("data-active"));
        Assert.Null(linkAbout.GetAttribute("data-active"));

        // 切换到子页 /about：外壳不被卸载重建，旧页面卸载后自动 Dispose，RouterLink 激活态响应式切换
        await router.GoAsync("/about");
        root.RunUntilIdle();

        Assert.Equal(1, shell.MountCount);
        Assert.True(homePage!.Disposed);
        Assert.Null(FindById(root.RootElement, "page-home"));
        Assert.NotNull(FindById(root.RootElement, "page-about"));
        Assert.Null(FindById(root.RootElement, "link-home")!.GetAttribute("data-active"));
        Assert.NotNull(FindById(root.RootElement, "link-about")!.GetAttribute("data-active"));
    }

    [Fact]
    public async Task Stateful_shell_preserves_each_tab_component_state_when_switching_branches()
    {
        StatefulCounterPage? feedPage = null;
        StatefulCounterPage? profilePage = null;

        var router = Router.Create(cfg =>
        {
            cfg.InitialLocation = "/feed";
            cfg.StatefulShell<TabShellLayout>(shell =>
            {
                shell.Id = "main-tabs";
                shell.Branch(b => b.Page("/feed", _ => feedPage = new StatefulCounterPage("tab-feed")), id: "feed", initialLocation: "/feed");
                shell.Branch(b => b.Page("/profile", _ => profilePage = new StatefulCounterPage("tab-profile")), id: "profile", initialLocation: "/profile");
            });
        });

        var root = new UIRoot();
        root.Mount(new RouterView { Router = router });
        root.RunUntilIdle();

        Assert.NotNull(feedPage);
        feedPage!.Counter = 77;
        var feedEl = FindById(root.RootElement, "tab-feed")!;
        Assert.Equal(1, feedPage.MountCount);

        // 切换到 profile 分支
        await router.GoBranchAsync("main-tabs", 1);
        root.RunUntilIdle();

        Assert.NotNull(profilePage);
        Assert.False(feedPage.Disposed); // feed 分支保持存活
        Assert.Same(feedEl, FindById(root.RootElement, "tab-feed")); // 同一元素树保留在后台

        // 切回 feed 分支：组件实例与状态完整保留，不重复挂载
        await router.GoBranchAsync("main-tabs", 0);
        root.RunUntilIdle();

        Assert.Equal(77, feedPage.Counter);
        Assert.Equal(1, feedPage.MountCount);
        Assert.Same(feedEl, FindById(root.RootElement, "tab-feed"));
    }

    [Fact]
    public async Task Lazy_page_shows_loading_then_loaded_and_supports_error_and_cancellation()
    {
        var gate1 = new TaskCompletionSource<Component>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate2 = new TaskCompletionSource<Component>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool gate1Cancelled = false;

        var router = Router.Create(cfg =>
        {
            cfg.Loading<LoadingSpinner>();
            cfg.Error(ctx => new ErrorFallbackView(ctx.Exception.Message));
            cfg.Page("/", _ => new StatefulCounterPage("page-root"));
            cfg.LazyPage("/slow", async (_, ct) =>
            {
                try
                {
                    return await gate1.Task.WaitAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    gate1Cancelled = true;
                    throw;
                }
            });
            cfg.LazyPage("/slow2", async (_, ct) => await gate2.Task.WaitAsync(ct));
            cfg.LazyPage("/broken", (_, _) => ValueTask.FromException<Component>(new InvalidOperationException("load-boom")));
        });

        var root = new UIRoot();
        root.Mount(new RouterView { Router = router });
        root.RunUntilIdle();

        // 发起异步懒加载 → 立即显示 Loading 占位
        var nav1 = router.GoAsync("/slow");
        root.RunUntilIdle();
        Assert.True(router.Current.IsLoading);
        Assert.NotNull(FindById(root.RootElement, "loading-spinner"));

        // 尚未加载完成时切到 /slow2 → /slow 自动被取消
        var nav2 = router.GoAsync("/slow2");
        var r1 = await nav1;
        root.RunUntilIdle();
        Assert.True(r1.WasCancelled);
        Assert.True(gate1Cancelled);

        // /slow2 完成 → 渲染真实页面
        gate2.SetResult(new StatefulCounterPage("page-slow2"));
        var r2 = await nav2;
        root.RunUntilIdle();
        Assert.True(r2.Succeeded);
        Assert.False(router.Current.IsLoading);
        Assert.NotNull(FindById(root.RootElement, "page-slow2"));
        Assert.Null(FindById(root.RootElement, "loading-spinner"));

        // 加载异常 → 渲染 ErrorBuilder 回退
        var broken = await router.GoAsync("/broken");
        root.RunUntilIdle();
        Assert.Equal(RouteNavigationStatus.Error, broken.Status);
        Assert.NotNull(FindById(root.RootElement, "error-view"));
    }

    [Fact]
    public async Task Platform_back_button_pops_router_stack()
    {
        var back = new TestBackButtonService();
        var router = Router.Create(cfg =>
        {
            cfg.Page("/", _ => new StatefulCounterPage("page-home"));
            cfg.Page("/detail", _ => new StatefulCounterPage("page-detail"));
        });

        var root = new UIRoot();
        root.Mount(new RouterView { Router = router, BackButtonService = back });
        root.RunUntilIdle();

        _ = router.PushAsync("/detail");
        root.RunUntilIdle();
        Assert.Equal("/detail", router.FullPath);

        back.Raise();
        root.RunUntilIdle();
        Assert.Equal("/", router.FullPath);
    }
}
