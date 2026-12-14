using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.UI;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace AwAUI.Router.Generator.Tests;

public partial class FileBasedRoutingEndToEndTests
{
    sealed partial class CustomAdminPage : Component
    {
        protected override Node Build() => new Div { Id = "page-custom-admin" };
    }

    sealed partial class LoginPage : Component
    {
        protected override Node Build() => new Div { Id = "page-login" };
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
    public async Task Generated_file_routes_cover_layouts_groups_params_catchall_codebehind_and_404()
    {
        // 验证生成的强类型路径常量与参数构造器
        Assert.Equal("/", AppRoutes.Paths.Home);
        Assert.Equal("/about", AppRoutes.Paths.About);
        Assert.Equal("/user-profile", AppRoutes.Paths.UserProfile);
        Assert.Equal("/feed", AppRoutes.Paths.Feed);
        Assert.Equal("/users/42", AppRoutes.Paths.UsersId(42));
        Assert.Equal("/docs/guide/router", AppRoutes.Paths.DocsSlug("guide/router"));
        Assert.Equal("/orders/777", AppRoutes.Paths.OrderDetail(777));
        Assert.Equal("home", AppRoutes.Names.Home);
        Assert.Equal("order-detail", AppRoutes.Names.OrderDetail);

        var router = AppRoutes.Build();
        var root = new UIRoot();
        root.Mount(new RouterView { Router = router });
        root.RunUntilIdle();

        // 1. 首页 Index.awaui 嵌套在 _Layout.awaui 下
        Assert.Equal("/", router.FullPath);
        Assert.Equal("Home", router.Current.Meta.Title);
        Assert.Equal("house", router.Current.Meta.Icon);
        Assert.NotNull(FindById(root.RootElement, "root-layout"));
        Assert.NotNull(FindById(root.RootElement, "page-index"));

        // 2. 静态 .awaui 页面
        await router.GoAsync(AppRoutes.Paths.About);
        root.RunUntilIdle();
        Assert.NotNull(FindById(root.RootElement, "root-layout"));
        Assert.NotNull(FindById(root.RootElement, "page-about"));

        // 3. 纯 C# 页面（UserProfile -> /user-profile）
        await router.GoAsync(AppRoutes.Paths.UserProfile);
        root.RunUntilIdle();
        Assert.Equal("User Profile", router.Current.Meta.Title);
        Assert.NotNull(FindById(root.RootElement, "page-user-profile"));

        // 4. 路由分组 _Tabs_：不影响 URL，但同时嵌套 root-layout 与 tabs-layout 两层布局壳
        await router.GoAsync(AppRoutes.Paths.Feed);
        root.RunUntilIdle();
        Assert.Equal("/feed", router.FullPath);
        Assert.True(router.Current.Meta.RequiresAuth);
        Assert.NotNull(FindById(root.RootElement, "root-layout"));
        Assert.NotNull(FindById(root.RootElement, "tabs-layout"));
        Assert.NotNull(FindById(root.RootElement, "page-feed"));

        // 5. 动态参数文件 Users/_Id.awaui -> /users/:id
        await router.GoAsync(AppRoutes.Paths.UsersId("alice"));
        root.RunUntilIdle();
        Assert.Equal("alice", router.Current.Params["id"]);
        Assert.NotNull(FindById(root.RootElement, "page-user-id"));

        // 6. .awaui + .awaui.cs 代码后置显式 [Route("{orderId:int}")] + [RouteName("order-detail")]
        await router.GoNamedAsync(AppRoutes.Names.OrderDetail, new Dictionary<string, object?> { ["orderId"] = 777 });
        root.RunUntilIdle();
        Assert.Equal("/orders/777", router.FullPath);
        Assert.Equal(777, router.Current.Params.Get<int>("orderId"));
        Assert.Equal("Order Detail", router.Current.Meta.Title);
        Assert.NotNull(FindById(root.RootElement, "page-order-detail"));

        // 非整数不匹配 {orderId:int}，回落到 404
        await router.GoAsync("/orders/not-a-number");
        root.RunUntilIdle();
        Assert.True(router.Current.Match!.IsFallback);
        Assert.NotNull(FindById(root.RootElement, "page-not-found"));

        // 7. 通配捕获 Docs/__Slug.awaui -> /docs/*slug
        await router.GoAsync(AppRoutes.Paths.DocsSlug("api/v1/router"));
        root.RunUntilIdle();
        Assert.Equal("api/v1/router", router.Current.Params["slug"]);
        Assert.NotNull(FindById(root.RootElement, "page-docs-slug"));

        // 8. [RouteIgnore] 组件未注册为路由，访问时落入 404
        await router.GoAsync("/ignored-helper-widget");
        root.RunUntilIdle();
        Assert.True(router.Current.Match!.IsFallback);
    }

    [Fact]
    public async Task Hybrid_mode_allows_customizing_generated_builder_with_guards_and_extra_routes()
    {
        bool signedIn = false;
        var builder = AppRoutes.CreateBuilder();
        builder.GlobalGuard(ctx =>
            ctx.Meta.RequiresAuth == true && !signedIn
                ? GuardResult.Redirect("/login")
                : GuardResult.Allow());
        builder.Page<LoginPage>("/login", name: "login");
        builder.Page<CustomAdminPage>("/custom-admin", name: "custom-admin",
            meta: new RouteMeta { Title = "Admin", RequiresAuth = true });

        var router = builder.Build();
        var root = new UIRoot();
        root.Mount(new RouterView { Router = router });
        root.RunUntilIdle();

        // 访问文件式扫描出的受保护页 /feed → 被混合追加的全局守卫重定向到代码声明的 /login
        await router.GoAsync("/feed");
        root.RunUntilIdle();
        Assert.Equal("/login", router.FullPath);
        Assert.NotNull(FindById(root.RootElement, "page-login"));

        // 登录后可同时访问文件式路由与追加的配置式路由
        signedIn = true;
        await router.GoAsync("/custom-admin");
        root.RunUntilIdle();
        Assert.Equal("/custom-admin", router.FullPath);
        Assert.NotNull(FindById(root.RootElement, "page-custom-admin"));
    }

    // ------------------------------------------------------------ Roslyn 编译期诊断测试

    sealed class InMemoryAdditionalText : AdditionalText
    {
        readonly SourceText _text;

        public InMemoryAdditionalText(string path, string content)
        {
            Path = path;
            _text = SourceText.From(content);
        }

        public override string Path { get; }

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }

    sealed class DictAnalyzerConfigOptions : AnalyzerConfigOptions
    {
        readonly Dictionary<string, string> _values;

        public DictAnalyzerConfigOptions(Dictionary<string, string> values) => _values = values;

        public override bool TryGetValue(string key, out string value) => _values.TryGetValue(key, out value!);
    }

    sealed class DictAnalyzerConfigOptionsProvider : AnalyzerConfigOptionsProvider
    {
        readonly AnalyzerConfigOptions _global;
        static readonly AnalyzerConfigOptions s_empty = new DictAnalyzerConfigOptions(new Dictionary<string, string>());

        public DictAnalyzerConfigOptionsProvider(Dictionary<string, string> global) =>
            _global = new DictAnalyzerConfigOptions(global);

        public override AnalyzerConfigOptions GlobalOptions => _global;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => s_empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => s_empty;
    }

    static ImmutableArray<Diagnostic> RunGeneratorDiagnostics(params (string Path, string Content)[] markupFiles)
    {
        var compilation = CSharpCompilation.Create(
            "TestApp",
            references: new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Component).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Router).Assembly.Location),
            },
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var additional = markupFiles
            .Select(f => (AdditionalText)new InMemoryAdditionalText(f.Path, f.Content))
            .ToImmutableArray();

        var optionsProvider = new DictAnalyzerConfigOptionsProvider(new Dictionary<string, string>
        {
            ["build_property.RootNamespace"] = "TestApp",
            ["build_property.ProjectDir"] = "/proj/",
            ["build_property.AwAUIRoutesDir"] = "Pages",
        });

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: new ISourceGenerator[] { new RouterSourceGenerator().AsSourceGenerator() },
            additionalTexts: additional,
            optionsProvider: optionsProvider);

        driver = driver.RunGenerators(compilation);
        return driver.GetRunResult().Diagnostics;
    }

    [Fact]
    public void Generator_reports_compile_time_diagnostics_for_duplicate_paths_names_and_invalid_templates()
    {
        var dupPathDiags = RunGeneratorDiagnostics(
            ("/proj/Pages/A.awaui", "@attribute [Route(\"/same\")]\n<div>A</div>"),
            ("/proj/Pages/B.awaui", "@attribute [Route(\"/same\")]\n<div>B</div>"));
        Assert.Contains(dupPathDiags, d => d.Id == "AWR001");

        var dupNameDiags = RunGeneratorDiagnostics(
            ("/proj/Pages/A.awaui", "@attribute [RouteName(\"dup\")]\n<div>A</div>"),
            ("/proj/Pages/B.awaui", "@attribute [RouteName(\"dup\")]\n<div>B</div>"));
        Assert.Contains(dupNameDiags, d => d.Id == "AWR002");

        var badTemplateDiags = RunGeneratorDiagnostics(
            ("/proj/Pages/Bad.awaui", "@attribute [Route(\"/users/{id:notAType}\")]\n<div>Bad</div>"));
        Assert.Contains(badTemplateDiags, d => d.Id == "AWR003");
    }
}
