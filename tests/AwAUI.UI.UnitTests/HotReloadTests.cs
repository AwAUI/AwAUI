using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using AwAUI.Css.Values;
using AwAUI.Text.Testing;
using AwAUI.Threading;
using AwAUI.UI.HotReload;

namespace AwAUI.UI.UnitTests;

[CollectionDefinition(nameof(HotReloadSerialCollection), DisableParallelization = true)]
public sealed class HotReloadSerialCollection;

[Collection(nameof(HotReloadSerialCollection))]
public partial class HotReloadTests
{
    static Color C(string hex) => Color.Parse(hex);

    static Color BackgroundOf(Element e) => e.ComputedStyle!.ResolveColor(e.ComputedStyle.BackgroundColor);

    sealed partial class StatefulBoxComponent : Component
    {
        readonly string _boxId;
        readonly State<int> _count = new(0);

        public StatefulBoxComponent(string boxId) => _boxId = boxId;

        public int BuildCount { get; private set; }
        public int Count => _count.Peek();

        public void SetCount(int value) => _count.Value = value;

        protected override Node Build()
        {
            BuildCount++;
            return new Div
            {
                Id = _boxId,
                Children = [new TextNode($"count:{_count.Value}")],
            };
        }
    }

    sealed partial class HotReloadStyledComponent : Component
    {
        public static string? ScopedCss;
        public static string? GlobalCss;

        readonly string _id;

        public HotReloadStyledComponent(string id) => _id = id;

        protected internal override string? ScopedStyleSheet => ScopedCss;
        protected internal override string? GlobalStyleSheet => GlobalCss;

        protected override Node Build() => new Div { Id = _id };
    }

    sealed class QueuedDispatcher : IDispatcher
    {
        readonly int _uiThreadId = Environment.CurrentManagedThreadId;
        readonly ConcurrentQueue<Action> _queue = new();

        public int PostCount { get; private set; }

        public bool CheckAccess() => Environment.CurrentManagedThreadId == _uiThreadId;

        public void Post(Action action)
        {
            PostCount++;
            _queue.Enqueue(action);
        }

        public void Drain()
        {
            while (_queue.TryDequeue(out var action))
                action();
        }
    }

    [Fact]
    public void ApplyStyleUpdate_updates_computed_styles_and_preserves_component_state()
    {
        // UIRoot 只在热重载启用时自动登记到 HotReloadManager；普通测试进程默认关闭。
        using var hotReloadSwitch = new HotReloadSwitchScope(true);
        string id = "hr-box-" + Guid.NewGuid().ToString("N");
        string styleKey = "hotreload-test:" + id;
        var component = new StatefulBoxComponent(id);
        var h = new PipelineHarness(component, $"#{id} {{ background-color: #112233; }}");

        try
        {
            h.Frame();
            var elementBefore = h.El(id);
            Assert.Equal(C("#112233"), BackgroundOf(elementBefore));
            Assert.Equal(1, component.BuildCount);

            component.SetCount(42);
            h.Frame();
            Assert.Equal(42, component.Count);
            int buildsBeforeStyleReload = component.BuildCount;

            int frameRequestsBefore = h.FrameRequests;
            HotReloadManager.ApplyStyleUpdate(styleKey, $"#{id} {{ background-color: #ff0000; }}");
            Assert.True(h.FrameRequests > frameRequestsBefore);
            Assert.True(h.Root.NeedsFrame);

            h.Frame();
            Assert.Same(elementBefore, h.El(id));
            Assert.Equal(C("#ff0000"), BackgroundOf(h.El(id)));
            Assert.Equal(42, component.Count);
            Assert.Equal(buildsBeforeStyleReload, component.BuildCount);

            // Second update to the same key replaces the stylesheet in-place
            HotReloadManager.ApplyStyleUpdate(styleKey, $"#{id} {{ background-color: #00ff00; }}");
            h.Frame();
            Assert.Equal(C("#00ff00"), BackgroundOf(h.El(id)));
            Assert.Equal(42, component.Count);

            // Removing the hot-reloaded stylesheet restores the base stylesheet's color
            Assert.True(HotReloadManager.RemoveStyle(styleKey));
            h.Frame();
            Assert.Equal(C("#112233"), BackgroundOf(h.El(id)));
            Assert.Equal(42, component.Count);
        }
        finally
        {
            HotReloadManager.RemoveStyle(styleKey);
            HotReloadManager.Detach(h.Root);
        }
    }

    [Fact]
    public void NotifyMetadataUpdated_triggers_rerender_on_attached_roots_and_does_not_retain_gcd_roots()
    {
        // 元数据更新处理器只在热重载启用时工作；普通测试进程默认关闭。
        using var hotReloadSwitch = new HotReloadSwitchScope(true);
        string id = "hr-meta-" + Guid.NewGuid().ToString("N");
        var dispatcher = new QueuedDispatcher();
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.IncludeAppStyleSheets = false;
        pipeline.SetViewport(new Size(400, 300), 1);

        var root = new UIRoot(dispatcher) { Pipeline = pipeline };
        var component = new StatefulBoxComponent(id);

        try
        {
            root.Mount(component);
            component.SetCount(7);
            root.RunUntilIdle();

            int buildsAfterMount = component.BuildCount;
            Assert.Equal(7, component.Count);

            // Invoke from a background thread so dispatcher marshaling is exercised
            var done = new ManualResetEventSlim(false);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    HotReloadManager.NotifyMetadataUpdated(new[] { typeof(StatefulBoxComponent) });
                }
                finally
                {
                    done.Set();
                }
            });
            Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(dispatcher.PostCount > 0);

            dispatcher.Drain();
            Assert.True(root.NeedsFrame);

            root.RunUntilIdle();
            Assert.Equal(buildsAfterMount + 1, component.BuildCount);
            Assert.Equal(7, component.Count);

#if NET8_0_OR_GREATER
            AwAuiMetadataUpdateHandler.UpdateApplication(null);
            root.RunUntilIdle();
            Assert.Equal(buildsAfterMount + 2, component.BuildCount);
            Assert.Equal(7, component.Count);
#endif
        }
        finally
        {
            HotReloadManager.Detach(root);
        }

        // Verify unreferenced UIRoots are not kept alive by HotReloadManager
        var weakRoot = CreateTransientRoot();
        for (int i = 0; i < 5 && IsRootAlive(weakRoot); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        HotReloadManager.NotifyMetadataUpdated(null);
        Assert.False(IsRootAlive(weakRoot));
    }

    [Fact]
    public void Metadata_update_replaces_component_scoped_styles_in_place_and_can_remove_them()
    {
        string id = "hr-component-style-" + Guid.NewGuid().ToString("N");
        string selector = "#" + id;
        HotReloadStyledComponent.ScopedCss = selector + " { background-color: #111111; }";
        HotReloadStyledComponent.GlobalCss = null;
        var component = new HotReloadStyledComponent(id);
        var h = new PipelineHarness(component);

        try
        {
            h.Frame();
            Assert.Equal(C("#111111"), BackgroundOf(h.El(id)));
            var original = Assert.Single(h.Root.ComponentStyleSheets);
            Assert.Equal(HotReloadStyledComponent.ScopedCss, original.Text);

            HotReloadStyledComponent.ScopedCss = selector + " { background-color: #2222ff; }";
            h.Root.InvalidateForHotReload(new[] { typeof(HotReloadStyledComponent) });

            var replacement = Assert.Single(h.Root.ComponentStyleSheets);
            Assert.NotSame(original, replacement);
            Assert.Equal(HotReloadStyledComponent.ScopedCss, replacement.Text);
            h.Frame();
            Assert.Equal(C("#2222ff"), BackgroundOf(h.El(id)));

            HotReloadStyledComponent.ScopedCss = null;
            h.Root.InvalidateForHotReload(new[] { typeof(HotReloadStyledComponent) });
            Assert.Empty(h.Root.ComponentStyleSheets);

            HotReloadStyledComponent.ScopedCss = selector + " { background-color: #00aa00; }";
            h.Root.InvalidateForHotReload(new[] { typeof(HotReloadStyledComponent) });
            Assert.Equal(HotReloadStyledComponent.ScopedCss, Assert.Single(h.Root.ComponentStyleSheets).Text);
            h.Frame();
            Assert.Equal(C("#00aa00"), BackgroundOf(h.El(id)));
        }
        finally
        {
            HotReloadStyledComponent.ScopedCss = null;
            HotReloadStyledComponent.GlobalCss = null;
            HotReloadManager.Detach(h.Root);
        }
    }

    sealed partial class SharedHotReloadStyleA : Component
    {
        public static string? GlobalCss;
        readonly string _id;
        public SharedHotReloadStyleA(string id) => _id = id;
        protected internal override string? GlobalStyleSheet => GlobalCss;
        protected override Node Build() => new Div { Id = _id };
    }

    sealed partial class SharedHotReloadStyleB : Component
    {
        public static string? GlobalCss;
        readonly string _id;
        public SharedHotReloadStyleB(string id) => _id = id;
        protected internal override string? GlobalStyleSheet => GlobalCss;
        protected override Node Build() => new Div { Id = _id };
    }

    [Fact]
    public void Metadata_update_keeps_shared_component_style_when_only_one_type_changes()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string idA = "hr-shared-a-" + suffix;
        string idB = "hr-shared-b-" + suffix;
        string shared = $"#{idA} {{ background-color: #111111; }} #{idB} {{ background-color: #111111; }}";
        SharedHotReloadStyleA.GlobalCss = shared;
        SharedHotReloadStyleB.GlobalCss = shared;
        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new SharedHotReloadStyleA(idA),
                new SharedHotReloadStyleB(idB),
            ],
        });

        try
        {
            h.Frame();
            Assert.Equal(shared, Assert.Single(h.Root.ComponentStyleSheets).Text);

            SharedHotReloadStyleA.GlobalCss = $"#{idA} {{ background-color: #222222; }}";
            h.Root.InvalidateForHotReload(new[] { typeof(SharedHotReloadStyleA) });
            Assert.Equal(2, h.Root.ComponentStyleSheets.Count);
            Assert.Equal(shared, h.Root.ComponentStyleSheets[0].Text);
            Assert.Equal(SharedHotReloadStyleA.GlobalCss, h.Root.ComponentStyleSheets[1].Text);
            h.Frame();
            Assert.Equal(C("#222222"), BackgroundOf(h.El(idA)));
            Assert.Equal(C("#111111"), BackgroundOf(h.El(idB)));

            SharedHotReloadStyleB.GlobalCss = null;
            h.Root.InvalidateForHotReload(new[] { typeof(SharedHotReloadStyleB) });
            Assert.Equal(SharedHotReloadStyleA.GlobalCss, Assert.Single(h.Root.ComponentStyleSheets).Text);
            h.Frame();
            Assert.Equal(C("#222222"), BackgroundOf(h.El(idA)));
        }
        finally
        {
            SharedHotReloadStyleA.GlobalCss = null;
            SharedHotReloadStyleB.GlobalCss = null;
            HotReloadManager.Detach(h.Root);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference<UIRoot> CreateTransientRoot()
    {
        var transient = new UIRoot();
        return new WeakReference<UIRoot>(transient);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsRootAlive(WeakReference<UIRoot> weakRoot) => weakRoot.TryGetTarget(out _);


#if NET8_0_OR_GREATER
    [AwAuiHotReloadStyles]
    static class GeneratedStyleRegistrationProbe
    {
        public static string SourceName = "";
        public static string Css = "";
        public static int RegisterCount;

        public static void Register()
        {
            RegisterCount++;
            AppStyleSheets.RegisterOrUpdate(Css, SourceName);
        }
    }

    [Fact]
    public void Metadata_update_reinvokes_generated_style_registration_and_updates_registered_css()
    {
        // 元数据更新处理器只在热重载启用时工作；普通测试进程默认关闭。
        using var hotReloadSwitch = new HotReloadSwitchScope(true);
        string sourceName = "hotreload-generated:" + Guid.NewGuid().ToString("N");
        GeneratedStyleRegistrationProbe.SourceName = sourceName;
        GeneratedStyleRegistrationProbe.Css = ".before { color: #111111; }";
        GeneratedStyleRegistrationProbe.RegisterCount = 0;

        AwAuiMetadataUpdateHandler.UpdateApplication(new[] { typeof(GeneratedStyleRegistrationProbe) });
        Assert.Equal(1, GeneratedStyleRegistrationProbe.RegisterCount);
        var sheet = Assert.Single(AppStyleSheets.Registered, s => s.SourceName == sourceName);
        Assert.Equal(".before { color: #111111; }", sheet.Text);
        int version = sheet.Version;

        GeneratedStyleRegistrationProbe.Css = ".after { color: #222222; }";
        AwAuiMetadataUpdateHandler.UpdateApplication(new[] { typeof(GeneratedStyleRegistrationProbe) });
        Assert.Equal(2, GeneratedStyleRegistrationProbe.RegisterCount);
        Assert.Same(sheet, Assert.Single(AppStyleSheets.Registered, s => s.SourceName == sourceName));
        Assert.Equal(".after { color: #222222; }", sheet.Text);
        Assert.True(sheet.Version > version);

        version = sheet.Version;
        AwAuiMetadataUpdateHandler.UpdateApplication(new[] { typeof(GeneratedStyleRegistrationProbe) });
        Assert.Equal(version, sheet.Version);
    }
#endif

    [Fact]
    public void CssFileWatcher_detects_modified_temp_css_file_and_updates_styles()
    {
        // UIRoot 只在热重载启用时自动登记到 HotReloadManager；普通测试进程默认关闭。
        using var hotReloadSwitch = new HotReloadSwitchScope(true);
        string id = "hr-watch-" + Guid.NewGuid().ToString("N");
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-hotreload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string cssPath = Path.Combine(tempDir, "live.css");
        string styleKey = "watch:" + id;

        File.WriteAllText(cssPath, $"#{id} {{ background-color: #112233; }}");
        var h = new PipelineHarness(new Div { Id = id });
        HotReloadManager.ApplyStyleUpdate(styleKey, File.ReadAllText(cssPath));
        h.Frame();
        Assert.Equal(C("#112233"), BackgroundOf(h.El(id)));

        try
        {
            using var reloaded = new ManualResetEventSlim(false);
            using var watcher = CssFileWatcher.WatchCssFile(cssPath, styleKey, debounceMs: 30);
            watcher.StyleReloaded += key =>
            {
                if (key == styleKey) reloaded.Set();
            };

            File.WriteAllText(cssPath, $"#{id} {{ background-color: #22aa66; }}");

            Assert.True(reloaded.Wait(TimeSpan.FromSeconds(5)));
            h.Frame();
            Assert.Equal(C("#22aa66"), BackgroundOf(h.El(id)));
        }
        finally
        {
            HotReloadManager.RemoveStyle(styleKey);
            HotReloadManager.Detach(h.Root);
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
