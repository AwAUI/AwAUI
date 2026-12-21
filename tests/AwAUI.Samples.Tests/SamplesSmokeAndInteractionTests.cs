using System.Linq;
using AwAUI.Css.Values;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using ControlCatalog;
using HelloWorld;
using MarkupCookbook;
using PureCSharpTodo;
using ShadcnGallery;
using TodoApp;
using WorkspaceApp;

namespace AwAUI.Samples.Tests;

[Collection("Application")]
public class SamplesSmokeAndInteractionTests
{
    [Fact]
    public void HelloWorld_increments_counter_and_toggles_theme()
    {
        using var app = new SampleHarness(new HelloApplication(), useFluentTheme: true, width: 480, height: 320);
        app.AssertHealthyFrame("HelloWorld");
        Assert.Equal("0", app.ById("count").TextContent);

        app.Click(app.ById("increment"));
        app.Click(app.ById("increment"));
        Assert.Equal("2", app.ById("count").TextContent);

        app.Click(app.ById("theme-toggle"));
        Assert.Equal("dark", app.Root.GetAttribute("data-theme"));
        app.AssertHealthyFrame("HelloWorld dark");
    }

    [Fact]
    public void TodoApp_adds_filters_and_updates_pure_csharp_summary_badge()
    {
        using var app = new SampleHarness(new TodoApplication(), useFluentTheme: true, width: 680, height: 560);
        app.AssertHealthyFrame("TodoApp");
        Assert.Equal("3 of 4 left", app.ById("summary-badge").TextContent);

        app.Click(app.ById("draft"));
        app.Type("Ship redesigned samples");
        app.Key(PhysicalKey.Enter);
        app.Settle(4);

        Assert.Equal("4 of 5 left", app.ById("summary-badge").TextContent);
        Assert.True(app.HasText("Ship redesigned samples"));

        app.Click(app.ById("filter-completed"));
        Assert.Single(app.All(e => e.GetAttribute("data-todo-id") is not null));
        app.AssertHealthyFrame("TodoApp filtered");
    }

    [Fact]
    public void PureCSharpTodo_builds_and_interacts_without_any_markup()
    {
        using var app = new SampleHarness(new PureCSharpApplication(), useFluentTheme: true, width: 700, height: 640);
        app.AssertHealthyFrame("PureCSharpTodo");
        Assert.Equal("3 of 4 left", app.ById("summary-badge").TextContent);

        app.Click(app.ById("draft"));
        app.Type("A task authored in C#");
        app.Key(PhysicalKey.Enter);
        app.Settle(4);

        Assert.Equal("4 of 5 left", app.ById("summary-badge").TextContent);
        Assert.True(app.HasText("A task authored in C#"));

        app.Click(app.ById("filter-completed"));
        Assert.Single(app.All(e => e.GetAttribute("data-todo-id") is not null));

        app.Click(app.ById("theme-toggle"));
        Assert.Equal("dark", app.Root.GetAttribute("data-theme"));
        app.AssertHealthyFrame("PureCSharpTodo dark");
    }

    [Theory]
    [InlineData("buttons")]
    [InlineData("inputs")]
    [InlineData("selection")]
    [InlineData("layout")]
    [InlineData("overlays")]
    [InlineData("pickers")]
    [InlineData("colors")]
    [InlineData("datagrid")]
    [InlineData("treedatagrid")]
    [InlineData("charts")]
    [InlineData("mvvm")]
    public void ControlCatalog_every_page_renders_cleanly(string pageId)
    {
        using var app = new SampleHarness(new ControlCatalogApp(pageId, FluentThemeVariant.Light), useFluentTheme: true);
        app.AssertHealthyFrame("ControlCatalog/" + pageId);
    }

    [Fact]
    public void ControlCatalog_switches_theme_and_compact_density()
    {
        using var app = new SampleHarness(new ControlCatalogApp("buttons", FluentThemeVariant.Light), useFluentTheme: true);
        Assert.Equal("light", app.Root.GetAttribute("data-theme"));

        app.Click(app.ById("theme-cycle"));
        Assert.Equal("dark", app.Root.GetAttribute("data-theme"));

        app.Click(app.ById("compact-toggle"));
        Assert.NotNull(app.Root.GetAttribute("data-aw-compact"));
        app.AssertHealthyFrame("ControlCatalog dark compact");
    }

    [Fact]
    public void ControlCatalog_pickers_keep_visible_selected_styles_under_fluent_theme()
    {
        using var app = new SampleHarness(new ControlCatalogApp("pickers", FluentThemeVariant.Light), useFluentTheme: true);

        var day18 = app.Find(e => e.GetAttribute("part") == "day" && e.GetAttribute("data-date") == "2026-11-18");
        app.Click(day18);

        var minute15 = app.Find(e =>
            e.GetAttribute("part") == "option" &&
            e.GetAttribute("data-column") == "minute" &&
            e.GetAttribute("data-value") == "15");
        app.Click(minute15);

        var year2026 = app.Find(e =>
            e.GetAttribute("part") == "option" &&
            e.GetAttribute("data-column") == "year" &&
            e.GetAttribute("data-value") == "2026");

        Assert.Equal("rgb(0, 95, 184)", day18.ComputedStyle!.BackgroundColor.ToString());
        Assert.Equal("rgb(255, 255, 255)", day18.ComputedStyle!.Color.ToString());

        Assert.Equal("rgb(0, 95, 184)", year2026.ComputedStyle!.BackgroundColor.ToString());
        Assert.Equal("rgb(255, 255, 255)", year2026.ComputedStyle!.Color.ToString());

        // Pointer remains over minute15 after clicking it, so it gets Fluent's accent hover fill.
        Assert.Equal("rgb(0, 84, 159)", minute15.ComputedStyle!.BackgroundColor.ToString());
        Assert.Equal("rgb(255, 255, 255)", minute15.ComputedStyle!.Color.ToString());

        app.AssertHealthyFrame("ControlCatalog/pickers selected");
    }

    [Fact]
    public void ControlCatalog_selection_page_scrolling_10000_rows_keeps_memory_and_realized_rows_bounded()
    {
        using var app = new SampleHarness(new ControlCatalogApp("selection", FluentThemeVariant.Light), useFluentTheme: true, width: 1280, height: 860, scale: 2);
        app.AssertHealthyFrame("ControlCatalog/selection initial");

        var repeater = app.All(e => e.HasClass("aw-items-repeater")).First();
        Assert.NotNull(repeater.ScrollController);
        var sc = repeater.ScrollController!;
        Assert.True(sc.MaxOffset.Y > 200_000, $"Expected 10,000-row virtualized extent, got MaxOffset.Y={sc.MaxOffset.Y}");

        // Verify virtualization only realizes a small window of rows
        int initialRows = app.All(e => e.HasClass("virt-row")).Count;
        Assert.InRange(initialRows, 4, 24);

        // Warm up steady-state caches
        for (int step = 0; step < 10; step++)
        {
            sc.JumpTo(new Point(0, step * 150f));
            app.Settle(2);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long baselineHeap = GC.GetTotalMemory(true);

        // Scroll across all 10,000 rows in 120 steps
        float maxScroll = sc.MaxOffset.Y;
        for (int step = 0; step < 120; step++)
        {
            float y = (maxScroll * step) / 119f;
            sc.JumpTo(new Point(0, y));
            app.Settle(2);
            int realizedNow = app.All(e => e.HasClass("virt-row")).Count;
            Assert.InRange(realizedNow, 4, 24);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long afterHeap = GC.GetTotalMemory(true);
        long growthBytes = afterHeap - baselineHeap;

        Assert.True(growthBytes < 12L * 1024 * 1024, $"Expected bounded managed heap growth (< 12 MB) after scrolling 10,000 rows, grew by {growthBytes / (1024.0 * 1024.0):F2} MB.");
        app.AssertHealthyFrame("ControlCatalog/selection scrolled");
    }

    [Theory]
    [InlineData("installation")]
    [InlineData("introduction")]
    [InlineData("components")]
    [InlineData("blocks-dashboard")]
    [InlineData("blocks-auth")]
    [InlineData("charts-showcase")]
    [InlineData("blocks-tasks-cards")]
    [InlineData("buttons")]
    [InlineData("cards")]
    [InlineData("forms")]
    [InlineData("overlays")]
    [InlineData("navigation")]
    [InlineData("data")]
    [InlineData("layout-panels")]
    [InlineData("typography")]
    [InlineData("ai")]
    [InlineData("ai-workflows")]
    [InlineData("tailwind")]
    [InlineData("glass")]
    public void ShadcnGallery_every_page_renders_and_exposes_embedded_source(string pageId)
    {
        using var app = new SampleHarness(new ShadcnGalleryApp(pageId));
        app.AssertHealthyFrame("ShadcnGallery/" + pageId);

        var page = GalleryCatalog.Pages.Single(p => p.Id == pageId);
        string source = GalleryCatalog.ReadSource(page.SourceFile);
        Assert.False(string.IsNullOrWhiteSpace(source));
        Assert.DoesNotContain("Source resource not found", source);
    }

    [Fact]
    public void ShadcnGallery_glass_switches_from_blur_to_refraction()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("glass"), scale: 2);
        var bar = app.Find(e => e.Classes.Contains("gl-hero-bar"));
        Assert.DoesNotContain(bar.ComputedStyle!.BackdropFilter.Functions, f => f.Kind == CssFilterKind.Refract);

        app.Click(app.All(e => e.TextContent == "Liquid Refract").Last());
        app.Settle(8);
        var filters = bar.ComputedStyle!.BackdropFilter.Functions;
        Assert.Equal(2f, Assert.Single(filters, f => f.Kind == CssFilterKind.Blur).Amount);
        Assert.Equal(18f, Assert.Single(filters, f => f.Kind == CssFilterKind.Refract).Amount);
        Assert.Contains(filters, f => f.Kind == CssFilterKind.Specular);
        app.AssertHealthyFrame("ShadcnGallery/liquid glass");
    }

    [Fact]
    public void ShadcnGallery_toggles_source_panel_dark_theme_and_rtl()
    {
        using var app = new SampleHarness(new ShadcnGalleryApp("buttons"));
        Assert.Null(app.TryFind(e => e.Id == "sg-source-panel"));

        app.Click(app.ById("sg-code-toggle"));
        Assert.NotNull(app.TryFind(e => e.Id == "sg-source-panel"));

        app.Click(app.ById("sg-theme-toggle"));
        Assert.Equal("dark", app.Root.GetAttribute("data-aw-theme"));

        app.Click(app.ById("sg-rtl-toggle"));
        Assert.Equal("rtl", app.Root.GetAttribute("dir"));

        app.Click(app.ById("sg-themes-trigger"));
        app.AssertHealthyFrame("ShadcnGallery source dark rtl themes");
    }

    [Theory]
    [InlineData("dashboard")]
    [InlineData("projects")]
    [InlineData("schedule")]
    [InlineData("settings")]
    public void WorkspaceApp_every_page_renders_cleanly(string pageId)
    {
        using var app = new SampleHarness(new WorkspaceApplication(pageId, dark: false, customChrome: false));
        app.AssertHealthyFrame("WorkspaceApp/" + pageId);
    }

    sealed class CustomChromeWorkspaceApp : AwAUI.UI.Application
    {
        public override void Initialize() => AwAUI.Shadcn.ShadcnTheme.Register();
        public override void OnFrameworkInitializationCompleted()
        {
            if (Lifetime is AwAUI.UI.SingleViewApplicationLifetime singleView)
                singleView.MainView = new WorkspaceApp.Shell { InitialPage = "dashboard", ShowCustomChrome = true };
        }
    }

    [Fact]
    public void WorkspaceApp_custom_chrome_titlebar_buttons_mark_window_regions_and_are_outside_drag_handler()
    {
        using var app = new SampleHarness(new CustomChromeWorkspaceApp());
        app.AssertHealthyFrame("WorkspaceApp/custom-chrome");

        var bar = app.Find(e => e.HasClass("tb-bar"));
        var drag = app.Find(e => e.HasClass("tb-drag"));
        var actions = app.Find(e => e.HasClass("tb-actions"));
        var minBtn = app.Find(e => e.GetAttribute("aria-label") == "Minimize");
        var maxBtn = app.Find(e => e.GetAttribute("aria-label") == "Maximize");
        var closeBtn = app.Find(e => e.GetAttribute("aria-label") == "Close");

        Assert.Equal("caption", bar.GetAttribute("data-window-region"));
        Assert.Equal("client", actions.GetAttribute("data-window-region"));
        Assert.Equal("minimize", minBtn.GetAttribute("data-window-region"));
        Assert.Equal("maximize", maxBtn.GetAttribute("data-window-region"));
        Assert.Equal("close", closeBtn.GetAttribute("data-window-region"));
        Assert.Equal(
            AwAUI.Platform.WindowHitTestKind.Caption,
            app.Host.HitTestWindowRegion(drag.GetBoundingClientRect().Center));

        // 窗口按钮必须是拖拽区域的兄弟子树，避免命中测试或指针事件冲突（#78、#149）
        for (var cur = closeBtn; cur is not null; cur = cur.Parent)
            Assert.NotSame(drag, cur);
    }

    [Fact]
    public void WorkspaceApp_validates_and_creates_project_and_auto_dismisses_toast()
    {
        using var app = new SampleHarness(new WorkspaceApplication("projects", dark: false, customChrome: false));

        app.Click(app.ById("ws-new-project"));
        app.Settle(20);
        app.Click(app.ById("ws-create-project"));
        app.Settle(8);
        Assert.Equal("Give the project a name.", app.ById("proj-error").TextContent);

        app.Click(app.ById("proj-name"));
        app.Type("Wayland EGL Backend");
        app.Click(app.ById("ws-create-project"));
        app.Settle(20);

        Assert.True(app.HasText("Wayland EGL Backend"));
        Assert.NotNull(app.TryFind(e => e.GetAttribute("data-slot") == "sonner-toast"));

        app.Advance(4500);
        Assert.Null(app.TryFind(e => e.GetAttribute("data-slot") == "sonner-toast"));
        app.AssertHealthyFrame("WorkspaceApp created project");
    }

    [Theory]
    [InlineData("direct-binding")]
    [InlineData("forms")]
    [InlineData("control-flow")]
    [InlineData("slots")]
    [InlineData("generics")]
    [InlineData("splatting")]
    [InlineData("styles")]
    [InlineData("svg")]
    [InlineData("imports")]
    [InlineData("interop")]
    public void MarkupCookbook_every_recipe_renders_cleanly(string recipeId)
    {
        using var app = new SampleHarness(new MarkupCookbookApplication(recipeId), useFluentTheme: true, width: 1040, height: 720);
        app.AssertHealthyFrame("MarkupCookbook/" + recipeId);
    }

    [Fact]
    public void MarkupCookbook_direct_binding_updates_without_rebuilding_component()
    {
        using var app = new SampleHarness(new MarkupCookbookApplication("direct-binding"), useFluentTheme: true, width: 1040, height: 720);
        Assert.Equal("3", app.ById("direct-count").TextContent);
        Assert.Equal("1", app.ById("direct-builds").TextContent);

        app.Click(app.ById("direct-inc"));
        app.Click(app.ById("direct-inc"));
        Assert.Equal("5", app.ById("direct-count").TextContent);
        Assert.Equal("1", app.ById("direct-builds").TextContent);
        app.AssertHealthyFrame("MarkupCookbook direct-binding");
    }

    [Fact]
    public void MarkupCookbook_splatting_and_mvvm_interop_work_end_to_end()
    {
        using (var splat = new SampleHarness(new MarkupCookbookApplication("splatting"), useFluentTheme: true, width: 1040, height: 720))
        {
            var pill = splat.ById("splat-pill");
            Assert.Equal("idle", pill.GetAttribute("data-state"));
            Assert.Equal("splat-dict", pill.GetAttribute("data-source"));
            Assert.Equal("action-pill", pill.GetAttribute("data-slot"));

            splat.Click(pill);
            Assert.Equal("armed", splat.ById("splat-pill").GetAttribute("data-state"));
            var buildsBeforeUnrelated = splat.ById("pill-build-count").TextContent;
            splat.Click(splat.ById("splat-unrelated-tick"));
            Assert.Equal(buildsBeforeUnrelated, splat.ById("pill-build-count").TextContent);
        }

        using (var interop = new SampleHarness(new MarkupCookbookApplication("interop"), useFluentTheme: true, width: 1040, height: 720))
        {
            Assert.Equal("40%", interop.ById("meter-percent").TextContent);
            interop.Click(interop.ById("mvvm-step-btn"));
            Assert.Equal("55%", interop.ById("meter-percent").TextContent);
            interop.AssertHealthyFrame("MarkupCookbook interop");
        }
    }
}
