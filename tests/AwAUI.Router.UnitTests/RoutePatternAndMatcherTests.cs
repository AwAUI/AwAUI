using System;
using System.Collections.Generic;
using AwAUI.UI;

namespace AwAUI.Router.UnitTests;

public partial class RoutePatternAndMatcherTests
{
    sealed partial class DummyPage : Component
    {
        protected override Node Build() => new Div();
    }

    [Fact]
    public void Dual_syntax_supports_colon_and_brace_parameters_and_constraints()
    {
        var router = Router.Create(cfg =>
        {
            cfg.Page<DummyPage>("/users/settings", name: "user-settings");
            cfg.Page<DummyPage>("/users/{id:int}", name: "user-int");
            cfg.Page<DummyPage>("/users/:slug", name: "user-slug");
            cfg.Page<DummyPage>("/orders/:id(guid)/items/{itemId:long}", name: "order-item");
            cfg.Page<DummyPage>("/docs/*path", name: "docs-star");
            cfg.Page<DummyPage>("/files/{*filePath}", name: "files-brace-star");
        });

        // 静态段优先于带约束参数与普通动态参数
        var mStatic = router.MatchLocation("/users/settings");
        Assert.NotNull(mStatic);
        Assert.Equal("user-settings", mStatic!.RouteName);

        // 带 int 约束的 {id:int} 优先于 :slug
        var mInt = router.MatchLocation("/users/42");
        Assert.NotNull(mInt);
        Assert.Equal("user-int", mInt!.RouteName);
        Assert.Equal(42, mInt.Params.Get<int>("id"));

        // 非整数回退到 :slug
        var mSlug = router.MatchLocation("/users/alice");
        Assert.NotNull(mSlug);
        Assert.Equal("user-slug", mSlug!.RouteName);
        Assert.Equal("alice", mSlug.Params["slug"]);

        // 混合 :id(guid) 与 {itemId:long}
        var guid = Guid.NewGuid();
        var mOrder = router.MatchLocation($"/orders/{guid}/items/9876543210");
        Assert.NotNull(mOrder);
        Assert.Equal("order-item", mOrder!.RouteName);
        Assert.Equal(guid, mOrder.Params.Get<Guid>("id"));
        Assert.Equal(9876543210L, mOrder.Params.Get<long>("itemId"));

        // 两种通配语法
        var mDocs = router.MatchLocation("/docs/guide/getting-started/intro");
        Assert.NotNull(mDocs);
        Assert.Equal("docs-star", mDocs!.RouteName);
        Assert.Equal("guide/getting-started/intro", mDocs.Params["path"]);

        var mFiles = router.MatchLocation("/files/a/b/c.txt");
        Assert.NotNull(mFiles);
        Assert.Equal("files-brace-star", mFiles!.RouteName);
        Assert.Equal("a/b/c.txt", mFiles.Params["filePath"]);
    }

    [Fact]
    public void Pattern_format_generates_escaped_urls_and_validates_constraints()
    {
        var p = RoutePattern.Parse("/users/{id:int}/posts/:slug");
        string url = p.Format(
            new Dictionary<string, object?> { ["id"] = 7, ["slug"] = "hello world" },
            new Dictionary<string, object?> { ["tab"] = "comments", ["page"] = 2 },
            fragment: "top");

        Assert.Equal("/users/7/posts/hello%20world?tab=comments&page=2#top", url);

        Assert.Throws<ArgumentException>(() => p.Format(new Dictionary<string, object?> { ["id"] = "abc", ["slug"] = "ok" }));
        Assert.Throws<ArgumentException>(() => p.Format(new Dictionary<string, object?> { ["id"] = 1 }));
    }

    [Fact]
    public void Query_params_parse_typed_and_multi_value_entries()
    {
        var q = QueryParams.Parse("?page=3&active=true&tag=ui&tag=router&q=hello+world");
        Assert.Equal(3, q.Get<int>("page"));
        Assert.True(q.Get<bool>("active"));
        Assert.Equal("hello world", q.GetString("q"));
        Assert.Equal(new[] { "ui", "router" }, q.GetAll("tag"));
        Assert.Equal(99, q.GetOrDefault("missing", 99));
        Assert.Equal("?page=3&active=true&tag=ui&tag=router&q=hello%20world", q.ToQueryString());
    }

    [Fact]
    public void Deep_link_parsing_supports_custom_schemes_ignored_hosts_and_https()
    {
        var custom = RouteLocation.FromDeepLink(new Uri("myapp://users/42?ref=push#bio"));
        Assert.Equal("/users/42", custom.Path);
        Assert.Equal("push", custom.Query.GetString("ref"));
        Assert.Equal("bio", custom.Fragment);

        var withIgnoredHost = RouteLocation.FromDeepLink(
            new Uri("myapp://open/users/42?ref=share"),
            ignoredHosts: new[] { "open" });
        Assert.Equal("/users/42", withIgnoredHost.Path);
        Assert.Equal("share", withIgnoredHost.Query.GetString("ref"));

        var web = RouteLocation.FromDeepLink(new Uri("https://awaui.com/docs/router?lang=zh"));
        Assert.Equal("/docs/router", web.Path);
        Assert.Equal("zh", web.Query.GetString("lang"));
    }

    [Fact]
    public void Hash_url_codec_round_trips_locations()
    {
        Assert.Equal("#/users/42?tab=posts", HashUrlCodec.Encode("/users/42?tab=posts"));
        Assert.Equal("/users/42?tab=posts", HashUrlCodec.Decode("#/users/42?tab=posts"));
        Assert.Equal("/", HashUrlCodec.Decode(""));
    }

    [Fact]
    public void Invalid_templates_throw_clear_argument_exceptions()
    {
        Assert.Throws<ArgumentException>(() => RoutePattern.Parse("/users/{id}/posts/{id}"));
        Assert.Throws<ArgumentException>(() => RoutePattern.Parse("/docs/*slug/more"));
        Assert.Throws<ArgumentException>(() => RoutePattern.Parse("/users/{id:unknownType}"));
        Assert.Throws<ArgumentException>(() => RoutePattern.Parse("/users/{unclosed"));
    }
}
