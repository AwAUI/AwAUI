using System;
using AwAUI.Router;
using AwAUI.UI;
using ControlButton = AwAUI.Controls.Button;

namespace RouterDemo;

/// <summary>
/// 演示纯配置式路由（go_router 风格）：包含 StatefulShellRoute 多 Tab 独立状态保留、
/// 双语法参数模板（:id 与 {id:int}）、以及 Push/Pop(result) 弹窗式选值回传。
/// </summary>
public static partial class ConfigRouterFactory
{
    public static Router CreateFileHybridRouter()
    {
        var builder = AppRoutes.CreateBuilder();
        builder.DeepLinkIgnoredHosts.Add("open");
        builder.GlobalGuard(ctx =>
        {
            if (ctx.Meta.RequiresAuth == true && !DemoSession.IsSignedIn.Value)
                return GuardResult.Redirect($"/login?returnTo={Uri.EscapeDataString(ctx.FullPath)}");
            return GuardResult.Allow();
        });
        // 混合模式：在文件式路由扫描结果上，代码追加一个栈式选值页
        builder.Page<ColorPickerPage>("/picker", name: "color-picker",
            meta: new RouteMeta { Title = "Pick Accent Color" });
        return builder.Build();
    }

    public static Router CreateConfigRouter() => Router.Create(cfg =>
    {
        cfg.InitialLocation = "/workspace/inbox";
        cfg.StatefulShell<StatefulTabsShell>(shell =>
        {
            shell.Id = "config-tabs";
            shell.Branch(b =>
            {
                b.Page("/workspace/inbox", _ => new StatefulTabPage("Inbox", "Counter survives tab switches"),
                    name: "inbox", meta: new RouteMeta { Title = "Inbox" });
            }, id: "inbox", initialLocation: "/workspace/inbox");
            shell.Branch(b =>
            {
                b.Page("/workspace/analytics", _ => new StatefulTabPage("Analytics", "Independent branch state"),
                    name: "analytics", meta: new RouteMeta { Title = "Analytics" });
            }, id: "analytics", initialLocation: "/workspace/analytics");
        });
        cfg.Page<ColorPickerPage>("/picker", name: "config-picker",
            meta: new RouteMeta { Title = "Color Picker" });
    });

    sealed partial class StatefulTabsShell : Component
    {
        protected override Node Build()
        {
            var router = this.UseRouter();
            var route = this.UseRoute();
            return new Div
            {
                Class = "config-shell",
                Children =
                {
                    new Div
                    {
                        Class = "tab-row",
                        Children =
                        {
                            new ControlButton
                            {
                                Class = Cx("tab-btn", ("active", router.IsActive("/workspace/inbox"))),
                                OnClick = e => { _ = router.GoBranchAsync("config-tabs", 0); },
                                Children = ["Inbox Branch"],
                            },
                            new ControlButton
                            {
                                Class = Cx("tab-btn", ("active", router.IsActive("/workspace/analytics"))),
                                OnClick = e => { _ = router.GoBranchAsync("config-tabs", 1); },
                                Children = ["Analytics Branch"],
                            },
                            new AwAUI.UI.Text($"Active: {route.Meta.Title ?? route.Path}") { Class = "muted" },
                        },
                    },
                    new RouterOutlet(),
                },
            };
        }
    }

    sealed partial class StatefulTabPage : Component
    {
        readonly string _title;
        readonly string _hint;
        readonly State<int> _count = new(0);

        public StatefulTabPage(string title, string hint)
        {
            _title = title;
            _hint = hint;
        }

        protected override Node Build() => new Div
        {
            Class = "card",
            Children =
            {
                new AwAUI.UI.Text(_title) { Class = "card-title" },
                new AwAUI.UI.Text(_hint) { Class = "muted" },
                new Div
                {
                    Class = "row",
                    Children =
                    {
                        new AwAUI.UI.Text($"Local Counter: {_count.Value}"),
                        new ControlButton { Children = ["+1"], OnClick = _ => _count.Value++ },
                    },
                },
            },
        };
    }

    sealed partial class ColorPickerPage : Component
    {
        protected override Node Build()
        {
            var router = this.UseRouter();
            return new Div
            {
                Class = "card",
                Children =
                {
                    new AwAUI.UI.Text("Push / Pop Result Demo") { Class = "card-title" },
                    new AwAUI.UI.Text("Select an option to Pop(result) back to the caller:") { Class = "muted" },
                    new Div
                    {
                        Class = "row",
                        Children =
                        {
                            new ControlButton { Children = ["Ocean Blue"], OnClick = _ => router.Pop("Ocean Blue") },
                            new ControlButton { Children = ["Emerald"], OnClick = _ => router.Pop("Emerald") },
                            new ControlButton { Children = ["Amber"], OnClick = _ => router.Pop("Amber") },
                            new ControlButton { Children = ["Cancel"], OnClick = e => { _ = router.GoBackAsync(); } },
                        },
                    },
                },
            };
        }
    }
}
