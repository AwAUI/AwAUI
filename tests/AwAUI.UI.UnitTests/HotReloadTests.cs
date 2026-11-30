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

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference<UIRoot> CreateTransientRoot()
    {
        var transient = new UIRoot();
        return new WeakReference<UIRoot>(transient);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsRootAlive(WeakReference<UIRoot> weakRoot) => weakRoot.TryGetTarget(out _);

    [Fact]
    public void CssFileWatcher_detects_modified_temp_css_file_and_updates_styles()
    {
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
