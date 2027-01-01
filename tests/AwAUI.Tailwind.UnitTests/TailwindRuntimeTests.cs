using AwAUI.Css;
using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;
using AwAUI.Tailwind.Runtime;
using Xunit;

namespace AwAUI.Tailwind.UnitTests;

/// <summary>
/// 运行时补全（design/23 第 3 层机制 3、6）：基线、按 <see cref="TailwindGeneratedRule.Index"/> 插入的规则顺序、主题变量与
/// <c>@property</c> / <c>@keyframes</c> 的追加、幂等、无效类名与关闭模式；并用 AwAUI.Css 解析生成的组合样式表验证层叠结果。
/// </summary>
public class TailwindRuntimeTests
{
    const string Entry = "@import \"tailwindcss\";";

    static TailwindOptions Options() => new() { ThemeRootSelector = ":root" };

    /// <summary>测试期间打开运行时补全（默认值取决于构建配置：Release 为 false）。</summary>
    static IDisposable RuntimeEnabled()
    {
        bool old = TailwindRuntime.Enabled;
        TailwindRuntime.Enabled = true;
        return new Restore(() => TailwindRuntime.Enabled = old);
    }

    static IDisposable RuntimeDisabled()
    {
        bool old = TailwindRuntime.Enabled;
        TailwindRuntime.Enabled = false;
        return new Restore(() => TailwindRuntime.Enabled = old);
    }

    sealed class Restore : IDisposable
    {
        readonly Action _restore;
        public Restore(Action restore) => _restore = restore;
        public void Dispose() => _restore();
    }

    static int Occurrences(string text, string value)
    {
        int count = 0;
        for (int i = 0; (i = text.IndexOf(value, i, StringComparison.Ordinal)) >= 0; i += value.Length) count++;
        return count;
    }

    [Fact]
    public void Invalid_lookup_checks_only_reported_names_without_allocating_or_altering_history()
    {
        using var enabled = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, null, Options());
        Assert.Throws<ArgumentNullException>(() => runtime.IsInvalidCandidate(null!));
        Assert.False(runtime.TryAddCandidates(["unknown-a"]));
        Assert.False(runtime.IsInvalidCandidate("unknown-a"));
        int events = 0;
        runtime.InvalidCandidate += (rt, c) => { Assert.True(rt.IsInvalidCandidate(c)); events++; };
        runtime.AddCandidates(["unknown-a", "p-4", "unknown-b", "unknown-a"]);
        var snapshot = runtime.InvalidCandidates;
        runtime.AddCandidates(["unknown-c"]);
        Assert.False(runtime.IsInvalidCandidate("UNKNOWN-A"));
        Assert.False(runtime.IsInvalidCandidate("p-4"));
        long start = GC.GetAllocatedBytesForCurrentThread();
        int hits = 0;
        for (int i = 0; i < 1000; i++)
            if (runtime.IsInvalidCandidate("unknown-a") && !runtime.IsInvalidCandidate("unknown-d")) hits++;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, bytes);
        Assert.Equal(1000, hits);
        Assert.Equal(3, events);
        Assert.Equal(new[] { "unknown-a", "unknown-b" }, snapshot);
        Assert.Equal(new[] { "unknown-a", "unknown-b", "unknown-c" }, runtime.InvalidCandidates);
    }

    [Fact]
    public void Deferred_bindings_retain_immutable_versions_and_share_one_materialization()
    {
        using var enabled = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, ["grid", "p-2"], Options());
        var snapshots = new List<(Lazy<string> Text, int Offset)>();
        var expected = new List<string>();
        using var token = runtime.BindDeferred((text, offset) =>
        {
            Assert.False(text.IsValueCreated);
            Assert.Equal(runtime.Recompose().Length, runtime.CssLength);
            snapshots.Add((text, offset));
            expected.Add(runtime.Recompose());
        });
        Assert.Equal(0, snapshots[0].Offset);
        runtime.AddCandidates(["mt-1", "shadow-md", "animate-spin"]);
        runtime.UpdateCandidates(["hover:w-8"], ["grid", "p-2"]);
        runtime.RemovedCandidateCacheSize = 0;
        runtime.AddCandidates(["p-2", "grid"]);
        Assert.Equal(4, snapshots.Count);
        Assert.All(snapshots, x => Assert.False(x.Text.IsValueCreated));
        Parallel.For(0, 100, i => Assert.Same(runtime.Css, snapshots[^1].Text.Value));
        for (int i = snapshots.Count - 1; i >= 0; i--)
        {
            Assert.Equal(expected[i], snapshots[i].Text.Value);
            if (i > 0) Assert.True(expected[i].AsSpan(0, snapshots[i].Offset).SequenceEqual(expected[i - 1].AsSpan(0, snapshots[i].Offset)));
        }
        token.Dispose();
        runtime.AddCandidates(["italic"]);
        Assert.Equal(4, snapshots.Count);
    }

    [Fact]
    public void Lazy_css_and_immediate_bindings_keep_reference_identity_and_error_behavior()
    {
        using var enabled = RuntimeEnabled();
        var r = new TailwindRuntime("@tailwind utilities;");
        Assert.Throws<ArgumentNullException>(() => r.BindDeferred(null!));
        Assert.Throws<InvalidOperationException>(() => r.BindDeferred((_, _) => throw new InvalidOperationException()));
        string? direct = null;
        using var immediate = r.BindIncremental((text, _) => direct = text);
        using var lazy = r.BindDeferred((snapshot, _) => Assert.Same(direct, snapshot.Value));
        r.AddCandidates(["grid"]);
        string grid = r.Css;
        Assert.Same(grid, direct);
        Assert.False(r.AddCandidates(["grid"]));
        Assert.Same(grid, r.Css);
        r.RemoveCandidates(["grid"]);
        Assert.Equal(r.Recompose(), r.Css);
        Assert.Contains(".grid", grid);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(128)]
    public void Reversed_batch_restores_original_slots_and_mixes_new_rules(int count)
    {
        using var enabled = RuntimeEnabled();
        const string css = Entry + " @utility paired { padding: 1px; } @utility paired { margin: 2px; }";
        string[] names = ["paired", ..Enumerable.Range(0, count - 1).Select(i => $"hover:mt-[{i}px]")];
        var r = new TailwindRuntime(css, ["animate-spin", "p-2", "shadow-xs", "grid", ..names], Options());
        var expected = new TailwindRuntime(css, ["animate-spin", "p-2", "shadow-xs", "grid", ..names], Options());
        string original = r.Css;
        Assert.True(r.RemoveCandidates(names));
        Assert.True(r.AddCandidates(names.Reverse()));
        Assert.Equal(original, r.Css);
        Assert.True(r.RemoveCandidates([..names, "grid"]));
        expected.RemoveCandidates(["grid", "p-2"]);
        expected.AddCandidates(["focus:w-[317px]", "text-blue-500"]);
        string before = r.Css;
        Assert.True(r.UpdateCandidates(["focus:w-[317px]", ..names.Reverse(), "paired", "text-blue-500"], ["p-2"]));
        Assert.Equal(expected.Css, r.Css);
        Assert.Equal(r.Recompose(), r.Css);
        Assert.True(before.AsSpan(0, r.LastChangeOffset).SequenceEqual(r.Css.AsSpan(0, r.LastChangeOffset)));
        Assert.True(r.AddCandidates(["grid"]));
        Assert.Equal(r.Recompose(), r.Css);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(1024)]
    public void Frame_delta_matches_two_operations_but_publishes_only_once(int capacity)
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, ["p-2", "shadow-xs", "animate-spin"], Options()) { RemovedCandidateCacheSize = capacity };
        var expected = new TailwindRuntime(Entry, ["p-2", "shadow-xs", "animate-spin"], Options()) { RemovedCandidateCacheSize = capacity };
        int changes = 0, offsets = 0, reports = 0;
        runtime.Changed += r => { changes++; Assert.Equal(expected.Css, r.Css); };
        runtime.ChangedFrom += (r, offset) => { offsets++; Assert.Equal(r.LastChangeOffset, offset); };
        runtime.InvalidCandidate += (_, _) => reports++;
        string[] removed = ["p-2", "shadow-xs", "animate-spin", "p-2"];
        string[] added = ["hover:p-4", "m-2", "ring-2", "bad-utility", "bad-utility"];
        for (int i = 0; i < 12; i++)
        {
            string before = runtime.Css;
            expected.RemoveCandidates(removed);
            expected.AddCandidates(added);
            Assert.True(runtime.UpdateCandidates(added, removed));
            Assert.Equal(i + 1, changes);
            Assert.Equal(changes, offsets);
            Assert.Equal(expected.Css, runtime.Css);
            Assert.Equal(runtime.Recompose(), runtime.Css);
            Assert.True(before.AsSpan(0, runtime.LastChangeOffset).SequenceEqual(runtime.Css.AsSpan(0, runtime.LastChangeOffset)));
            // 新增优先：同一批同时出现的不撤回，不发事件。
            string current = runtime.Css;
            Assert.False(runtime.UpdateCandidates(added, added));
            Assert.Same(current, runtime.Css);
            (added, removed) = (removed, added);
        }
        Assert.Equal(1, reports);
        Assert.False(runtime.UpdateCandidates(["another-fake"], [], reportInvalid: false));
        Assert.Equal(new[] { "bad-utility" }, runtime.InvalidCandidates);
    }

    [Fact]
    public void A_throwing_batch_iterator_does_not_publish_partial_edits()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, ["p-4"], Options());
        string css = runtime.Css;
        static IEnumerable<string> Fails()
        {
            yield return "bad-utility";
            yield return "text-red-500";
            throw new InvalidOperationException();
        }
        Assert.Throws<InvalidOperationException>(() => runtime.UpdateCandidates(Fails(), ["p-4"]));
        Assert.Same(css, runtime.Css);
        Assert.Equal(css, runtime.Recompose());
        Assert.Empty(runtime.InvalidCandidates);
        Assert.False(runtime.AddCandidates(["p-4"]));
    }

    [Fact]
    public void Repeating_active_arrays_does_not_allocate_or_publish()
    {
        using var _ = RuntimeEnabled();
        string[] names = ["m-1", "text-green-500", "w-[15px]", "m-1"];
        var runtime = new TailwindRuntime(Entry, names, Options());
        string before = runtime.Css;
        Assert.False(runtime.AddCandidates(names));
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) runtime.AddCandidates(names);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - start < 1024);
        Assert.Same(before, runtime.Css);
    }

    [Fact]
    public void Baseline_candidates_are_part_of_the_stylesheet()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, new[] { "p-4", "bg-red-500" }, Options());
        Assert.Contains(".p-4 {", runtime.Css);
        Assert.Contains(".bg-red-500 {", runtime.Css);
        Assert.Contains("--color-red-500", runtime.Css);
        Assert.Contains("@layer utilities {", runtime.Css);
        // 基线也是编译器已知的候选：重复加入不产生变化
        Assert.False(runtime.AddCandidates(new[] { "p-4", "bg-red-500" }));
    }

    [Fact]
    public void Incremental_text_matches_a_full_recomposition()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, new[] { "p-4" }, Options());
        void Check() => Assert.Equal(runtime.Recompose(), runtime.Css);

        Check();
        // 规则在中间插入（m-2 排在 p-4 之前）
        Assert.True(runtime.AddCandidates(new[] { "m-2" }));
        Check();
        // 主题块插在已有主题块之后、全局块之前
        Assert.True(runtime.AddCandidates(new[] { "text-blue-500" }));
        Check();
        // 第一个全局块追加在末尾
        Assert.True(runtime.AddCandidates(new[] { "animate-spin" }));
        Check();
        // 之后到达的主题块仍排在全局块之前
        Assert.True(runtime.AddCandidates(new[] { "bg-lime-500" }));
        Check();
        // 之后到达的全局块追加在已有全局块之后
        Assert.True(runtime.AddCandidates(new[] { "ring-2", "shadow-xs" }));
        Check();
        // 夹在既有规则之间的批量插入
        Assert.True(runtime.AddCandidates(new[] { "mt-1", "hover:bg-red-500", "p-8" }));
        Check();

        // 文本仍能被 AwAUI.Css 正常解析
        Assert.DoesNotContain(StyleSheet.Parse(runtime.Css, "runtime").Diagnostics, d => d.Severity == CssDiagnosticSeverity.Error);
    }

    [Fact]
    public void Late_rules_are_inserted_at_their_index_order()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, new[] { "p-4" }, Options());
        Assert.True(runtime.AddCandidates(new[] { "hover:bg-red-500", "m-2" }));

        // 与一次性 Build 的规则顺序对照：m-2 的排序下标在 p-4 之前，hover:bg-red-500 在两者之后
        string fresh = TailwindCompiler.CreateDefault(Options()).Build(new[] { "p-4", "hover:bg-red-500", "m-2" });
        string[] selectors = { ".m-2 {", ".p-4 {", ".hover\\:bg-red-500:hover {" };
        var expected = selectors.Select(s => fresh.IndexOf(s, StringComparison.Ordinal)).ToArray();
        var actual = selectors.Select(s => runtime.Css.IndexOf(s, StringComparison.Ordinal)).ToArray();
        Assert.DoesNotContain(-1, expected);
        Assert.DoesNotContain(-1, actual);
        Assert.Equal(expected.OrderBy(p => p), expected);
        Assert.Equal(actual.OrderBy(p => p), actual);
    }

    [Fact]
    public void Late_theme_variables_are_appended_and_cascade()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, new[] { "p-4" }, Options());
        Assert.True(runtime.AddCandidates(new[] { "text-blue-500", "mt-2" }));

        // 晚到的主题变量进入追加的 @layer theme 块
        Assert.Contains("--color-blue-500", runtime.Css);
        Assert.True(runtime.Css.IndexOf("--color-blue-500", StringComparison.Ordinal)
                    > runtime.Css.IndexOf("@layer base", StringComparison.Ordinal));
        Assert.True(Occurrences(runtime.Css, "@layer theme {") >= 2);

        // AwAUI.Css 解析组合后的样式表：层序仍是 theme < base < utilities，晚到变量在 utilities 规则里生效
        var sheet = StyleSheet.Parse(runtime.Css, "runtime");
        Assert.DoesNotContain(sheet.Diagnostics, d => d.Severity == CssDiagnosticSeverity.Error);
        var engine = new StyleEngine();
        engine.AddStyleSheet(sheet);
        var el = new TestElement("div", "p-4 mt-2 text-blue-500");
        var style = engine.Resolve(el, null);
        Assert.Equal(16f, style.PaddingTop.Resolve(0));
        Assert.Equal(8f, style.MarginTop.Value.Resolve(0));

        // 与一次性 Build 的合并输出对照：同一元素的计算颜色相同，说明追加 theme 块与单份样式表等价
        var mergedEngine = new StyleEngine();
        mergedEngine.AddStyleSheet(StyleSheet.Parse(
            TailwindCompiler.CreateDefault(Options()).Build(new[] { "p-4", "mt-2", "text-blue-500" })));
        var merged = mergedEngine.Resolve(new TestElement("div", "p-4 mt-2 text-blue-500"), null);
        Assert.Equal(Rgba(merged.ResolveColor(merged.Color)), Rgba(style.ResolveColor(style.Color)));
        Assert.NotEqual("0,0,0", Rgba(style.ResolveColor(style.Color)));
    }

    [Fact]
    public void Property_and_keyframes_are_emitted_once_and_updates_are_idempotent()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, null, Options());
        Assert.True(runtime.AddCandidates(new[] { "shadow-xs", "animate-spin" }));
        Assert.Equal(1, Occurrences(runtime.Css, "@property --tw-ring-shadow "));
        Assert.Equal(1, Occurrences(runtime.Css, "@keyframes spin"));
        string css = runtime.Css;

        Assert.False(runtime.AddCandidates(new[] { "shadow-xs", "animate-spin" }));
        Assert.Equal(css, runtime.Css);
        Assert.Equal(1, Occurrences(runtime.Css, "@property --tw-ring-shadow "));
        Assert.Equal(1, Occurrences(runtime.Css, "@keyframes spin"));

        // 另一个用到相同 @property 的候选不会重复输出
        Assert.True(runtime.AddCandidates(new[] { "ring-2" }));
        Assert.Equal(1, Occurrences(runtime.Css, "@property --tw-ring-shadow "));
        Assert.Equal(1, Occurrences(runtime.Css, "@property --tw-ring-color "));
    }

    [Fact]
    public void Removed_candidates_retract_their_rules_and_can_be_restored_in_place()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, new[] { "p-4" }, Options());
        Assert.True(runtime.AddCandidates(new[] { "m-2", "hover:bg-red-500" }));
        string before = runtime.Css;
        Assert.Equal(runtime.Recompose(), before);

        // 类名从树上消失：对应规则撤回，其余规则原位不动
        Assert.True(runtime.RemoveCandidates(new[] { "m-2" }));
        Assert.DoesNotContain(".m-2 {", runtime.Css);
        Assert.Contains(".p-4 {", runtime.Css);
        Assert.Contains(".hover\\:bg-red-500", runtime.Css);
        Assert.Equal(runtime.Recompose(), runtime.Css);

        // 重复移除、移除从未加入或无效的类名都是无操作
        Assert.False(runtime.RemoveCandidates(new[] { "m-2" }));
        Assert.False(runtime.RemoveCandidates(new[] { "not-a-class" }));

        // 重新加入：从缓存恢复，文本与移除前逐字节相同（规则回到原来的下标）
        Assert.True(runtime.AddCandidates(new[] { "m-2" }));
        Assert.Equal(before, runtime.Css);
        Assert.Equal(runtime.Recompose(), runtime.Css);
    }

    [Fact]
    public void Inline_sources_keep_legacy_insertion_order_unless_bounded_history_is_requested()
    {
        using var _ = RuntimeEnabled();
        const string css = "@import \"tailwindcss/utilities.css\"; @source inline(\"fixed\");";
        var legacy = new TailwindRuntime(css, ["relative"]);
        var bounded = new TailwindRuntime(css, ["relative"]) { RemovedCandidateCacheSize = 0 };
        foreach (var name in new[] { "absolute", "sticky", "static", "grid", "flex" })
        {
            legacy.AddCandidates([name]);
            bounded.AddCandidates([name]);
        }
        // 旧版本把固定基线的 fixed 也计入下标；该顺序会影响同时声明 grid、flex 的元素。
        Assert.True(legacy.Css.IndexOf(".grid {", StringComparison.Ordinal) < legacy.Css.IndexOf(".flex {", StringComparison.Ordinal));
        Assert.True(bounded.Css.IndexOf(".flex {", StringComparison.Ordinal) < bounded.Css.IndexOf(".grid {", StringComparison.Ordinal));
        string before = bounded.Css;
        bounded.RemoveCandidates(["flex", "static"]);
        bounded.AddCandidates(["static", "flex"]);
        Assert.Equal(before, bounded.Css);
        Assert.False(bounded.AddCandidates(["fixed"]));
        Assert.False(bounded.RemoveCandidates(["fixed"]));
    }

    [Fact]
    public void Lowering_history_limit_compacts_without_changing_text_or_reloading_the_entry()
    {
        using var _ = RuntimeEnabled();
        var resolver = new CountingResolver();
        var options = Options();
        options.Resolver = resolver;
        string[] classes = ["shadow-xs", "animate-spin", "text-blue-500", "w-10", "w-2", "hover:w-2"];
        var runtime = new TailwindRuntime(Entry + "@import './theme.css';", classes, options);
        Assert.Equal(int.MaxValue, runtime.RemovedCandidateCacheSize);
        Assert.Throws<ArgumentOutOfRangeException>(() => runtime.RemovedCandidateCacheSize = -1);
        string before = runtime.Css;
        Assert.False(runtime.RemoveCandidates(["flex"])); // @source inline 在固定基线里
        int changes = 0, invalid = 0;
        runtime.ChangedFrom += (_, _) => changes++;
        runtime.InvalidCandidate += (_, _) => invalid++;
        Assert.False(runtime.AddCandidates(["not-a-class"]));
        Assert.True(runtime.RemoveCandidates(classes));
        string empty = runtime.Css;
        int offset = runtime.LastChangeOffset;
        runtime.RemovedCandidateCacheSize = 0;
        Assert.Same(empty, runtime.Css);
        Assert.Equal(runtime.Css, runtime.Recompose());
        Assert.Equal(offset, runtime.LastChangeOffset);
        Assert.Equal(1, changes);
        Assert.False(runtime.RemoveCandidates(classes));
        Assert.False(runtime.AddCandidates(["not-a-class", "flex"]));
        Assert.Equal(1, invalid);
        Assert.True(runtime.AddCandidates(["w-10", "animate-spin", "hover:w-2"]));
        Assert.True(runtime.AddCandidates(classes));
        Assert.Equal(before, runtime.Css);
        Assert.Equal(1, Occurrences(runtime.Css, "@property --tw-ring-shadow "));
        Assert.Equal(1, Occurrences(runtime.Css, "@keyframes spin"));
        Assert.Equal(1, Occurrences(runtime.Css, "--color-blue-500:"));
        Assert.Equal(1, resolver.Calls);
    }

    sealed class CountingResolver : StylesheetResolver
    {
        public int Calls;
        public override ResolvedStylesheet Resolve(string id, string? baseDirectory)
        {
            Calls++;
            return new ResolvedStylesheet("@source inline(\"flex\");");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Bounded_history_matches_retaining_all_rules_across_mixed_updates(int limit)
    {
        using var _ = RuntimeEnabled();
        const string css = Entry + "@utility paired { margin: 1px; } @utility paired { padding: 2px; }";
        var bounded = new TailwindRuntime(css, ["p-4", "w-2"], Options()) { RemovedCandidateCacheSize = limit };
        var reference = new TailwindRuntime(css, ["p-4", "w-2"], Options()) { RemovedCandidateCacheSize = int.MaxValue };
        string[] pool = ["p-4", "m-1", "w-2", "w-12", "w-[02px]", "w-[2px]", "hover:w-2", "shadow-sm", "paired",
            "md:text-lg", "focus:underline", "hover:bg-blue-500", "data-[state=open]:p-2", "[&>p]:text-sm",
            "animate-spin", "animate-pulse", "ring-2", "mt-2", "bg-red-500", "not-a-class", "", "--spacing"];
        var random = new Random(718);
        for (int step = 0; step < 200; step++)
        {
            var batch = Enumerable.Range(0, random.Next(1, 9)).Select(_ => pool[random.Next(pool.Length)]).ToArray();
            if (random.Next(2) == 0) Assert.Equal(reference.AddCandidates(batch), bounded.AddCandidates(batch));
            else Assert.Equal(reference.RemoveCandidates(batch), bounded.RemoveCandidates(batch));
            Assert.Equal(reference.LastChangeOffset, bounded.LastChangeOffset);
            Assert.Equal(reference.Css, bounded.Css);
            Assert.Equal(bounded.Css, bounded.Recompose());
        }
        Assert.Equal(reference.InvalidCandidates, bounded.InvalidCandidates);
    }

    [Fact]
    public void Default_history_compaction_keeps_active_rules_and_orders_recompiled_candidates()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, ["w-4", "md:w-3"], Options());
        Assert.Equal(1024, runtime.RemovedCandidateCacheSize);
        var batch = Enumerable.Range(0, 1100).Select(i => $"w-[{i}px]").ToArray();
        string before = runtime.Css;
        Assert.True(runtime.AddCandidates(batch));
        string all = runtime.Css;
        Assert.True(runtime.RemoveCandidates(batch));
        Assert.Equal(before, runtime.Css);
        Assert.True(runtime.AddCandidates(batch.Reverse()));
        Assert.Equal(all, runtime.Css);
        Assert.Equal(runtime.Css, runtime.Recompose());
    }

    [Fact]
    public void Removing_every_rule_leaves_shared_theme_blocks_in_place()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, null, Options());
        Assert.True(runtime.AddCandidates(new[] { "text-blue-500" }));
        Assert.Contains(".text-blue-500 {", runtime.Css);

        Assert.True(runtime.RemoveCandidates(new[] { "text-blue-500" }));
        Assert.DoesNotContain(".text-blue-500 {", runtime.Css);
        // 主题变量是共享的一次性输出，不随类名撤回；空的 utilities 层保留，规则槽位不重排
        Assert.Equal(1, Occurrences(runtime.Css, "--color-blue-500:"));
        Assert.Equal(runtime.Recompose(), runtime.Css);

        // 再加回来：规则回到原槽位，主题变量不重复
        Assert.True(runtime.AddCandidates(new[] { "text-blue-500" }));
        Assert.Contains(".text-blue-500 {", runtime.Css);
        Assert.Equal(1, Occurrences(runtime.Css, "--color-blue-500:"));
        Assert.Equal(runtime.Recompose(), runtime.Css);
    }

    [Fact]
    public void Removal_interleaved_with_new_candidates_still_matches_a_full_recomposition()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, new[] { "p-4" }, Options());
        void Check()
        {
            Assert.Equal(runtime.Recompose(), runtime.Css);
            Assert.DoesNotContain(StyleSheet.Parse(runtime.Css, "runtime").Diagnostics,
                d => d.Severity == CssDiagnosticSeverity.Error);
        }

        Assert.True(runtime.AddCandidates(new[] { "m-2" }));
        Check();
        Assert.True(runtime.RemoveCandidates(new[] { "m-2" }));
        Check();
        // 移除后到达的规则插入到空洞之间的正确位置
        Assert.True(runtime.AddCandidates(new[] { "mt-1", "text-blue-500" }));
        Check();
        // 恢复的规则回到空洞（m-2 仍在 p-4 之前）
        Assert.True(runtime.AddCandidates(new[] { "m-2" }));
        Check();
        Assert.True(runtime.Css.IndexOf(".m-2 {", StringComparison.Ordinal)
                    < runtime.Css.IndexOf(".p-4 {", StringComparison.Ordinal));
        // 基线候选也可以撤回，之后的批量插入 / 移除继续成立
        Assert.True(runtime.RemoveCandidates(new[] { "p-4", "mt-1" }));
        Check();
        Assert.True(runtime.AddCandidates(new[] { "hover:bg-red-500" }));
        Check();
        Assert.True(runtime.AddCandidates(new[] { "p-4" }));
        Check();
    }

    [Fact]
    public void Changed_fires_when_rules_are_removed()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, null, Options());
        int changed = 0;
        runtime.Changed += _ => changed++;
        Assert.True(runtime.AddCandidates(new[] { "flex", "grid" }));
        Assert.True(runtime.RemoveCandidates(new[] { "grid" }));
        Assert.Equal(2, changed);
        Assert.False(runtime.RemoveCandidates(new[] { "grid" }));
        Assert.Equal(2, changed);
    }

    /// <summary>增量解析从运行时报告的偏移开始，结果必须与整段解析完全一致（规则区间也相同）。</summary>
    static void AssertIncrementalMatchesFull(string before, string after, int from)
    {
        var previous = StyleSheet.Parse(before);
        var incremental = StyleSheet.ParseIncremental(after, null, previous, from);
        var full = StyleSheet.Parse(after);
        Assert.Equal(full.Rules.Count, incremental.Rules.Count);
        for (int i = 0; i < full.Rules.Count; i++)
            Assert.Equal(full.Rules[i].Range, incremental.Rules[i].Range);
        Assert.Equal(full.Diagnostics.Count, incremental.Diagnostics.Count);
    }

    [Fact]
    public void ChangedFrom_reports_the_utilities_block_start()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, new[] { "p-4" }, Options());
        var offsets = new List<int>();
        runtime.ChangedFrom += (_, at) => offsets.Add(at);

        string before = runtime.Css;
        Assert.True(runtime.AddCandidates(new[] { "m-2" }));
        string after = runtime.Css;

        // 规则都在 @layer utilities 块里：报告块开头，之前的前缀逐字符相同
        int at = Assert.Single(offsets);
        Assert.Equal(after.IndexOf("@layer utilities {", StringComparison.Ordinal), at);
        Assert.Equal(before.Substring(0, at), after.Substring(0, at));
        AssertIncrementalMatchesFull(before, after, at);

        offsets.Clear();
        string beforeRemove = runtime.Css;
        Assert.True(runtime.RemoveCandidates(new[] { "m-2" }));
        int removeAt = Assert.Single(offsets);
        Assert.Equal(beforeRemove.Substring(0, removeAt), runtime.Css.Substring(0, removeAt));
        AssertIncrementalMatchesFull(beforeRemove, runtime.Css, removeAt);
    }

    [Fact]
    public void ChangedFrom_points_at_an_appended_theme_block()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, new[] { "p-4" }, Options());
        string before = runtime.Css;
        int at = -1;
        runtime.ChangedFrom += (_, offset) => at = offset;

        Assert.True(runtime.AddCandidates(new[] { "--color-blue-500" }));
        string after = runtime.Css;
        Assert.Contains("--color-blue-500", after);
        Assert.Equal(before.Substring(0, at), after.Substring(0, at));
        Assert.StartsWith("@layer theme {", after.Substring(at));
        AssertIncrementalMatchesFull(before, after, at);
    }

    [Fact]
    public void BindIncremental_applies_the_current_stylesheet_and_the_first_changed_boundary()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, new[] { "p-4" }, Options());
        var applied = new List<(string Css, int From)>();
        string initial = runtime.Css;

        var binding = runtime.BindIncremental((css, from) => applied.Add((css, from)));
        Assert.Equal(new[] { (initial, 0) }, applied);

        Assert.True(runtime.AddCandidates(new[] { "m-2" }));
        Assert.Equal(2, applied.Count);
        Assert.Equal(runtime.Css, applied[1].Css);
        Assert.Equal(runtime.Css.IndexOf("@layer utilities {", StringComparison.Ordinal), applied[1].From);
        Assert.Equal(applied[1].From, runtime.LastChangeOffset);

        binding.Dispose();
        Assert.True(runtime.AddCandidates(new[] { "grid" }));
        Assert.Equal(2, applied.Count);
    }

    [Fact]
    public void Invalid_candidates_are_reported_once_and_never_throw()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, null, Options());
        Assert.True(runtime.AddCandidates(new[] { "p-4", "not-a-class", "bg-not-a-color", "p-4" }));
        Assert.Contains("p-4", runtime.Css);
        Assert.Equal(new[] { "not-a-class", "bg-not-a-color" }, runtime.InvalidCandidates);

        // 再次提交无效类名：不重复记录，也不改变样式表
        string css = runtime.Css;
        Assert.False(runtime.AddCandidates(new[] { "not-a-class", "bg-not-a-color" }));
        Assert.Equal(css, runtime.Css);
        Assert.Equal(2, runtime.InvalidCandidates.Count);

        // 重复提交有效类名同样不变化
        Assert.False(runtime.AddCandidates(new[] { "p-4" }));
    }

    [Fact]
    public void TryAddCandidates_ignores_non_tailwind_classes_without_reporting_them()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, null, Options());
        var reported = new List<string>();
        runtime.InvalidCandidate += (_, candidate) => reported.Add(candidate);

        // 整树扫描会混入应用自定义类：仍然生成 p-4，但不把 my-widget 当作错误
        Assert.True(runtime.TryAddCandidates(new[] { "my-widget", "p-4" }));
        Assert.Contains(".p-4 {", runtime.Css);
        Assert.Empty(runtime.InvalidCandidates);
        Assert.Empty(reported);

        // 显式提交时仍按普通规则报告
        Assert.False(runtime.AddCandidates(new[] { "my-widget" }));
        Assert.Equal(new[] { "my-widget" }, runtime.InvalidCandidates);
        Assert.Equal(new[] { "my-widget" }, reported);
    }

    [Fact]
    public void Invalid_candidate_event_fires_once_per_class()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, null, Options());
        var reported = new List<string>();
        runtime.InvalidCandidate += (_, candidate) => reported.Add(candidate);

        // 同一批里的有效类名照常生效；无效类名按首次出现顺序触发事件
        Assert.True(runtime.AddCandidates(new[] { "not-a-class", "p-4", "bg-not-a-color" }));
        Assert.Contains("p-4", runtime.Css);
        Assert.Equal(new[] { "not-a-class", "bg-not-a-color" }, reported);

        Assert.False(runtime.AddCandidates(new[] { "not-a-class", "bg-not-a-color" }));
        Assert.Equal(2, reported.Count);
    }

    [Fact]
    public void Bind_applies_the_current_stylesheet_and_later_changes()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, new[] { "p-4" }, Options());
        var applied = new List<string>();
        string initial = runtime.Css;

        var binding = runtime.Bind(applied.Add);
        Assert.Equal(new[] { initial }, applied);

        Assert.True(runtime.AddCandidates(new[] { "m-2" }));
        Assert.Equal(2, applied.Count);
        Assert.Equal(runtime.Css, applied[1]);
        Assert.Contains("m-2", applied[1]);

        binding.Dispose();
        Assert.True(runtime.AddCandidates(new[] { "grid" }));
        Assert.Equal(2, applied.Count);
    }

    [Fact]
    public void Disabled_runtime_is_a_no_op()
    {
        using var _ = RuntimeDisabled();
        var runtime = new TailwindRuntime(Entry, new[] { "p-4" }, Options());
        string css = runtime.Css;
        Assert.False(runtime.AddCandidates(new[] { "m-2", "not-a-class" }));
        Assert.Equal(css, runtime.Css);
        Assert.Empty(runtime.InvalidCandidates);
    }

    [Fact]
    public void Incremental_add_candidates_matches_fresh_order_across_same_new_and_batch_variants()
    {
        using var _ = RuntimeEnabled();
        var initial = new[] { "p-4", "m-2", "hover:bg-blue-500", "text-sm", "flex" };
        // 第一轮：快路径（无新变体）
        var step1 = new[] { "p-2", "mt-[17px]", "hover:text-white", "m-4" };
        // 第二轮：引入全新变体（触发 variantOrder 重算回退）
        var step2 = new[] { "focus:ring-2", "md:p-6", "sm:p-3", "lg:hover:opacity-50" };
        // 第三轮：大批量（>64 条，走线性双指针归并路径）
        var step3 = Enumerable.Range(1, 80).Select(i => $"mt-[{i + 100}px]").ToArray();

        var incremental = new TailwindRuntime(Entry, initial, Options());
        Assert.True(incremental.AddCandidates(step1));
        Assert.True(incremental.AddCandidates(step2));
        Assert.True(incremental.AddCandidates(step3));

        var all = initial.Concat(step1).Concat(step2).Concat(step3).ToArray();
        var fresh = new TailwindRuntime(Entry, all, Options());

        // 增量追加的新主题变量会落在后续 @layer theme 块，而 @layer utilities 块内的规则顺序必须与全量构建逐字一致
        static string ExtractUtilities(string css)
        {
            int start = css.IndexOf("@layer utilities {\n", StringComparison.Ordinal);
            Assert.True(start >= 0);
            int end = css.IndexOf("\n}\n", start, StringComparison.Ordinal);
            Assert.True(end > start);
            return css.Substring(start, end - start + 3);
        }
        Assert.Equal(ExtractUtilities(fresh.Css), ExtractUtilities(incremental.Css));
        Assert.Contains("--color-white: #fff", incremental.Css);
        Assert.Contains("--spacing: 0.25rem", incremental.Css);
    }

    [Fact]
    public void CandidateScanner_handles_duplicates_non_ascii_and_custom_comparer()
    {
        string text = "class=\"p-4 m-2 p-4 中文 hover:bg-red-500 p-4 m-2 [color:red] foo.\"";
        var extracted = CandidateScanner.Extract(text);
        Assert.Contains("p-4", extracted);
        Assert.Contains("m-2", extracted);
        Assert.Contains("hover:bg-red-500", extracted);
        Assert.Contains("[color:red]", extracted);
        Assert.Contains("foo", extracted);
        Assert.Equal(extracted.Count, new HashSet<string>(extracted, StringComparer.Ordinal).Count);

        // 非 Ordinal 比较器与 ordered == null 路径
        var ciSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CandidateScanner.Extract("P-4 p-4 m-2", ciSeen, ordered: null);
        Assert.Equal(2, ciSeen.Count);
        Assert.Contains("p-4", ciSeen);
        Assert.Contains("m-2", ciSeen);
    }

    [Fact]
    public void Changed_fires_only_when_the_stylesheet_changes()
    {
        using var _ = RuntimeEnabled();
        var runtime = new TailwindRuntime(Entry, null, Options());
        int changed = 0;
        runtime.Changed += _ => changed++;
        Assert.True(runtime.AddCandidates(new[] { "flex" }));
        Assert.Equal(1, changed);
        Assert.False(runtime.AddCandidates(new[] { "flex" }));
        Assert.Equal(1, changed);
        Assert.True(runtime.AddCandidates(new[] { "grid" }));
        Assert.Equal(2, changed);
    }

    static string Rgba(Color color) =>
        $"{(int)Math.Round(color.R * 255)},{(int)Math.Round(color.G * 255)},{(int)Math.Round(color.B * 255)}";

    /// <summary>最小的内存元素，用于让 AwAUI.Css 的级联计算结果。</summary>
    sealed class TestElement : StyleElement
    {
        readonly List<string> _classes = new();

        public TestElement(string tag, string? classes)
        {
            Tag = tag;
            if (!string.IsNullOrEmpty(classes)) _classes.AddRange(classes!.Split(' '));
        }

        public override string Tag { get; }
        public override string? Id => null;
        public override IReadOnlyList<string> Classes => _classes;
        public override string? GetAttribute(string name) => null;
        public override StyleElement? Parent => null;
        public override StyleElement? PreviousSibling => null;
        public override StyleElement? NextSibling => null;
        public override PseudoStates States => PseudoStates.None;
        public override bool IsEmpty => true;
    }
}
