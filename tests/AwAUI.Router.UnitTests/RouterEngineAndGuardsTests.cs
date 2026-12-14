using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.UI;

namespace AwAUI.Router.UnitTests;

public partial class RouterEngineAndGuardsTests
{
    sealed partial class SimplePage : RouteComponent
    {
        readonly string _name;
        readonly List<string>? _log;

        public SimplePage(string name, List<string>? log = null)
        {
            _name = name;
            _log = log;
        }

        public string? LastParamId { get; private set; }

        protected override Node Build() => new Div { Id = _name };

        protected override void OnRouteEnter(RouteContext context)
        {
            LastParamId = context.Params.GetString("id");
            _log?.Add($"{_name}:enter:{context.Location.FullPath}");
        }

        protected override void OnRouteUpdate(RouteContext context)
        {
            LastParamId = context.Params.GetString("id");
            _log?.Add($"{_name}:update:{context.Location.FullPath}");
        }

        protected override void OnRouteLeave(RouteLeaveContext context)
            => _log?.Add($"{_name}:leave:{context.TargetLocation?.FullPath}");

        protected override void OnRouteReturn(RouteContext context, object? result)
            => _log?.Add($"{_name}:return:{result}");
    }

    sealed partial class LeaveGuardedPage : RouteComponent
    {
        public bool AllowLeave { get; set; }

        protected override Node Build() => new Div { Id = "guarded" };

        protected override ValueTask<bool> CanLeaveRouteAsync(RouteLeaveContext context) => new(AllowLeave);
    }

    sealed partial class UiCompatGuardedPage : Component
    {
        public bool AllowLeave { get; set; }

        protected override Node Build() => new Div { Id = "ui-guarded" };

        protected override Task<bool> CanNavigateAway(NavigatingEventArgs args) => Task.FromResult(AllowLeave);
    }

    sealed class AuthGuard : RouteGuard
    {
        readonly Func<bool> _isAuthenticated;

        public AuthGuard(Func<bool> isAuthenticated) => _isAuthenticated = isAuthenticated;

        public override ValueTask<GuardResult> CanActivateAsync(RouteGuardContext context, CancellationToken cancellationToken)
        {
            if (context.Meta.RequiresAuth == true && !_isAuthenticated())
                return new(GuardResult.Redirect($"/login?returnTo={Uri.EscapeDataString(context.FullPath)}"));
            return new(GuardResult.Allow());
        }
    }

    [Fact]
    public async Task Push_pop_with_result_pop_to_and_pop_to_root_manage_stack()
    {
        var log = new List<string>();
        var router = Router.Create(cfg =>
        {
            cfg.Page("/", _ => new SimplePage("home", log), name: "home");
            cfg.Page("/step1", _ => new SimplePage("step1", log), name: "step1");
            cfg.Page("/step2", _ => new SimplePage("step2", log), name: "step2");
            cfg.Page("/step3", _ => new SimplePage("step3", log), name: "step3");
        });

        await router.InitializeAsync();
        Assert.Equal("/", router.FullPath);
        Assert.False(router.CanPop);

        var step1Task = router.PushAsync("/step1");
        Assert.Equal("/step1", router.FullPath);
        Assert.True(router.CanPop);
        Assert.Equal(2, router.Current.Stack.Count);

        var step2Task = router.PushNamedAsync("step2");
        var step3Task = router.PushAsync("/step3");
        Assert.Equal(4, router.Current.Stack.Count);

        // Pop with typed result
        Assert.True(router.Pop("done-3"));
        Assert.Equal("done-3", await step3Task);
        Assert.Equal("/step2", router.FullPath);
        Assert.Contains("step2:return:done-3", log);

        // PopTo("step1") skips step2 and cancels step2's result task
        Assert.True(await router.PopToAsync("step1"));
        Assert.Equal("/step1", router.FullPath);
        Assert.True(step2Task.IsCanceled);

        // Pop with result completes step1Task
        Assert.True(router.Pop(123));
        Assert.Equal(123, await step1Task);
        Assert.Equal("/", router.FullPath);
        Assert.False(router.CanPop);

        // PopToRoot from deep stack
        _ = router.PushAsync("/step1");
        _ = router.PushAsync("/step2");
        Assert.True(await router.PopToRootAsync());
        Assert.Equal("/", router.FullPath);
        Assert.Single(router.Current.Stack);
    }

    [Fact]
    public async Task Global_and_route_guards_handle_auth_redirect_cancel_and_loop_detection()
    {
        bool loggedIn = false;
        var router = Router.Create(cfg =>
        {
            cfg.MaxRedirects = 4;
            cfg.GlobalGuard(new AuthGuard(() => loggedIn));
            cfg.Page("/", _ => new SimplePage("home"));
            cfg.Page("/login", _ => new SimplePage("login"), name: "login");
            cfg.Page("/dashboard", _ => new SimplePage("dashboard"), name: "dashboard",
                meta: new RouteMeta { Title = "Dashboard", RequiresAuth = true });
            cfg.Page("/blocked", _ => new SimplePage("blocked"),
                configure: r => r.WithGuard(_ => GuardResult.Cancel()));
            cfg.Redirect("/old-home", "/", permanent: true);
            cfg.Redirect("/loop-a", "/loop-b");
            cfg.Redirect("/loop-b", "/loop-a");
        });

        await router.InitializeAsync();

        // 未登录访问受保护页 → 重定向到 /login?returnTo=%2Fdashboard
        var res = await router.GoAsync("/dashboard");
        Assert.True(res.Succeeded);
        Assert.Equal("/login", router.Location.Path);
        Assert.Equal("/dashboard", router.Current.Query.GetString("returnTo"));

        // 登录后放行
        loggedIn = true;
        var res2 = await router.GoAsync("/dashboard");
        Assert.True(res2.Succeeded);
        Assert.Equal("/dashboard", router.Location.Path);
        Assert.Equal("Dashboard", router.Current.Meta.Title);

        // 守卫取消导航，停留在 /dashboard
        var cancelled = await router.GoAsync("/blocked");
        Assert.True(cancelled.WasCancelled);
        Assert.Equal("/dashboard", router.Location.Path);

        // 静态永久重定向
        var redir = await router.GoAsync("/old-home");
        Assert.True(redir.Succeeded);
        Assert.Equal("/", router.Location.Path);
        Assert.Equal(1, redir.RedirectCount);

        // 循环重定向检测
        await Assert.ThrowsAsync<RouterException>(() => router.GoAsync("/loop-a"));
    }

    [Fact]
    public async Task Leave_guards_block_and_allow_leaving_for_both_route_component_and_ui_component()
    {
        var routeGuarded = new LeaveGuardedPage { AllowLeave = false };
        var uiGuarded = new UiCompatGuardedPage { AllowLeave = false };

        var router = Router.Create(cfg =>
        {
            cfg.Page("/", _ => new SimplePage("home"));
            cfg.Page("/edit", _ => routeGuarded);
            cfg.Page("/compat", _ => uiGuarded);
        });

        await router.InitializeAsync();
        await router.GoAsync("/edit");
        Assert.Equal("/edit", router.FullPath);

        // RouteComponent.CanLeaveRouteAsync 拦截离开
        var blocked = await router.GoAsync("/");
        Assert.True(blocked.WasCancelled);
        Assert.Equal("/edit", router.FullPath);

        routeGuarded.AllowLeave = true;
        var allowed = await router.GoAsync("/compat");
        Assert.True(allowed.Succeeded);
        Assert.Equal("/compat", router.FullPath);

        // 兼容 AwAUI.UI.Component.CanNavigateAway
        var blocked2 = await router.GoAsync("/");
        Assert.True(blocked2.WasCancelled);
        Assert.Equal("/compat", router.FullPath);

        uiGuarded.AllowLeave = true;
        Assert.True((await router.GoAsync("/")).Succeeded);
    }

    [Fact]
    public async Task Same_route_param_change_reuses_instance_and_invokes_on_route_update()
    {
        var log = new List<string>();
        int createdCount = 0;
        SimplePage? page = null;

        var router = Router.Create(cfg =>
        {
            cfg.Page("/users/{id:int}", _ =>
            {
                createdCount++;
                return page = new SimplePage("user", log);
            }, name: "user-detail");
        });

        await router.GoAsync("/users/10");
        Assert.Equal(1, createdCount);
        Assert.Equal("10", page!.LastParamId);
        Assert.Equal(10, router.Current.Params.Get<int>("id"));

        await router.GoNamedAsync("user-detail", new Dictionary<string, object?> { ["id"] = 25 });
        Assert.Equal(1, createdCount); // 复用同一组件实例
        Assert.Equal("25", page.LastParamId);
        Assert.Contains("user:update:/users/25", log);
    }

    [Fact]
    public async Task Deep_link_fallback_404_dynamic_routes_and_external_history_work()
    {
        var history = new MemoryRouterHistory("/");
        var router = Router.Create(cfg =>
        {
            cfg.DeepLinkIgnoredHosts.Add("open");
            cfg.Page("/", _ => new SimplePage("home"));
            cfg.Page("/users/:id", _ => new SimplePage("user"), meta: new RouteMeta { Title = "User" });
            cfg.NotFound(_ => new SimplePage("not-found"), meta: new RouteMeta { Title = "404" });
        }, history);

        await router.InitializeAsync();

        // DeepLink
        var dl = await router.HandleDeepLinkAsync(new Uri("myapp://open/users/99?tab=activity"));
        Assert.True(dl.Succeeded);
        Assert.Equal("/users/99", router.Location.Path);
        Assert.Equal(99, router.Current.Params.Get<int>("id"));
        Assert.Equal("activity", router.Current.Query.GetString("tab"));

        // 404 兜底
        var nf = await router.GoAsync("/does/not/exist");
        Assert.True(nf.Succeeded);
        Assert.True(router.Current.Match!.IsFallback);
        Assert.Equal("404", router.Current.Meta.Title);

        // 动态追加路由
        router.AddRoutes(r => r.Page("/plugin/hello", _ => new SimplePage("plugin"), name: "plugin-hello"));
        var plug = await router.GoNamedAsync("plugin-hello");
        Assert.True(plug.Succeeded);
        Assert.False(router.Current.Match!.IsFallback);

        // 动态移除路由后重新回退到 404
        Assert.True(router.RemoveRoute("plugin-hello"));
        await router.GoAsync("/plugin/hello");
        Assert.True(router.Current.Match!.IsFallback);

        // 外部历史回退（模拟浏览器后退按钮：从 /plugin/hello 回到前一条 /does/not/exist）
        Assert.True(history.SimulateExternalGo(-1));
        Assert.Equal("/does/not/exist", history.CurrentLocation);
        Assert.Equal("/does/not/exist", router.FullPath);
    }
}
