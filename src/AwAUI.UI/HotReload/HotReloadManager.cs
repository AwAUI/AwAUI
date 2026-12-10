using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using AwAUI.Css;
using AwAUI.Css.Cascade;

namespace AwAUI.UI.HotReload;

/// <summary>
/// 运行时热重载管理器（M5）：维护活跃 <see cref="UIRoot"/> 的弱引用注册表，
/// 支持样式表热替换（<see cref="ApplyStyleUpdate"/> / <see cref="RemoveStyle"/>）与元数据更新通知（<see cref="NotifyMetadataUpdated"/>）。
/// </summary>
public static class HotReloadManager
{
    sealed class RootStyleState
    {
        public readonly Dictionary<string, CascadeStyleSheet> Sheets = new(StringComparer.Ordinal);
    }

    static readonly object s_gate = new();
    static readonly List<WeakReference<UIRoot>> s_roots = new();
    static readonly ConditionalWeakTable<UIRoot, RootStyleState> s_rootStates = new();
    static readonly Dictionary<string, StyleSheet> s_styleSheets = new(StringComparer.Ordinal);

    static long s_metadataUpdateCount;
    static long s_lastMetadataUpdateUtcTicks;

    /// <summary>
    /// 已处理的元数据更新通知次数（供开发时守护进程 / 诊断面板确认补丁是否落地）。
    /// 热路径只做一次 <see cref="Interlocked.Increment(ref long)"/>，不分配内存。
    /// </summary>
    public static long MetadataUpdateCount => Interlocked.Read(ref s_metadataUpdateCount);

    /// <summary>
    /// 最近一次元数据更新通知的 UTC 时间；从未收到通知时为 <c>null</c>。
    /// 热路径只记录 ticks，不分配 <see cref="DateTime"/> 对象。
    /// </summary>
    public static DateTime? LastMetadataUpdateUtc
    {
        get
        {
            long ticks = Interlocked.Read(ref s_lastMetadataUpdateUtcTicks);
            return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
        }
    }

    /// <summary>当前仍存活的已登记 <see cref="UIRoot"/> 数量（会顺带清理已被 GC 回收的弱引用）。</summary>
    public static int ActiveRootCount
    {
        get
        {
            lock (s_gate)
            {
                return SnapshotLiveRootsLocked().Count;
            }
        }
    }

    /// <summary>登记一个 <see cref="UIRoot"/> 以接收后续热重载更新（以弱引用持有，不阻止 GC 回收）。</summary>
    public static void Attach(UIRoot root)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));

        KeyValuePair<string, StyleSheet>[]? pendingSheets = null;
        lock (s_gate)
        {
            for (int i = s_roots.Count - 1; i >= 0; i--)
            {
                if (!s_roots[i].TryGetTarget(out var existing))
                {
                    s_roots.RemoveAt(i);
                    continue;
                }
                if (ReferenceEquals(existing, root))
                    return;
            }

            s_roots.Add(new WeakReference<UIRoot>(root));
            if (s_styleSheets.Count > 0 && root.Pipeline is RenderPipeline)
            {
                pendingSheets = new KeyValuePair<string, StyleSheet>[s_styleSheets.Count];
                int idx = 0;
                foreach (var kv in s_styleSheets)
                    pendingSheets[idx++] = kv;
            }
        }

        if (pendingSheets is not null)
        {
            DispatchToRoot(root, () =>
            {
                foreach (var kv in pendingSheets)
                    ApplyStyleToRoot(root, kv.Key, kv.Value);
            });
        }
    }

    /// <summary>取消登记一个 <see cref="UIRoot"/>。</summary>
    public static bool Detach(UIRoot root)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));

        lock (s_gate)
        {
            bool removed = false;
            for (int i = s_roots.Count - 1; i >= 0; i--)
            {
                if (!s_roots[i].TryGetTarget(out var existing))
                {
                    s_roots.RemoveAt(i);
                    continue;
                }
                if (ReferenceEquals(existing, root))
                {
                    s_roots.RemoveAt(i);
                    removed = true;
                }
            }
            s_rootStates.Remove(root);
            return removed;
        }
    }

    /// <summary>
    /// 解析 <paramref name="cssText"/> 并替换/添加到所有活跃 <see cref="UIRoot"/> 的渲染管线中，
    /// 触发样式失效与帧请求，同时保留组件 <see cref="State{T}"/> 与元素树状态。
    /// </summary>
    public static void ApplyStyleUpdate(string key, string cssText)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Style key must not be null or empty.", nameof(key));
        if (cssText is null) throw new ArgumentNullException(nameof(cssText));

        var sheet = StyleSheet.Parse(cssText, key);
        List<UIRoot> roots;
        lock (s_gate)
        {
            s_styleSheets[key] = sheet;
            roots = SnapshotLiveRootsLocked();
        }

        foreach (var root in roots)
        {
            var target = root;
            DispatchToRoot(target, () => ApplyStyleToRoot(target, key, sheet));
        }
    }

    /// <summary>从所有活跃 <see cref="UIRoot"/> 中移除指定 <paramref name="key"/> 对应的热重载样式表并触发重算。</summary>
    public static bool RemoveStyle(string key)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Style key must not be null or empty.", nameof(key));

        bool existed;
        List<UIRoot> roots;
        lock (s_gate)
        {
            existed = s_styleSheets.Remove(key);
            roots = SnapshotLiveRootsLocked();
        }

        foreach (var root in roots)
        {
            var target = root;
            DispatchToRoot(target, () => RemoveStyleFromRoot(target, key));
        }

        return existed;
    }

    /// <summary>
    /// 元数据热更新通知（由 <c>MetadataUpdateHandler</c> 或测试调用）：
    /// 封送到每个活跃 <see cref="UIRoot"/> 的 UI 线程，触发组件重建与样式/视觉刷新。
    /// </summary>
    public static void NotifyMetadataUpdated(Type[]? updatedTypes = null)
    {
        Interlocked.Increment(ref s_metadataUpdateCount);
        Interlocked.Exchange(ref s_lastMetadataUpdateUtcTicks, DateTime.UtcNow.Ticks);

        List<UIRoot> roots;
        lock (s_gate)
        {
            roots = SnapshotLiveRootsLocked();
        }

        foreach (var root in roots)
        {
            var target = root;
            DispatchToRoot(target, () => target.InvalidateForHotReload(updatedTypes));
        }
    }

    static List<UIRoot> SnapshotLiveRootsLocked()
    {
        var live = new List<UIRoot>(s_roots.Count);
        for (int i = s_roots.Count - 1; i >= 0; i--)
        {
            if (s_roots[i].TryGetTarget(out var root))
                live.Add(root);
            else
                s_roots.RemoveAt(i);
        }
        return live;
    }

    static void DispatchToRoot(UIRoot root, Action action)
    {
        var dispatcher = root.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            dispatcher.Post(action);
        else
            action();
    }

    static void ApplyStyleToRoot(UIRoot root, string key, StyleSheet sheet)
    {
        if (root.Pipeline is not RenderPipeline pipeline) return;

        var state = s_rootStates.GetOrCreateValue(root);
        if (state.Sheets.TryGetValue(key, out var existing))
        {
            var replaced = pipeline.ReplaceStyleSheet(existing, sheet);
            state.Sheets[key] = replaced ?? pipeline.AddStyleSheet(sheet);
        }
        else
        {
            state.Sheets[key] = pipeline.AddStyleSheet(sheet);
        }

        root.RootElement.MarkDirty(ElementDirtyFlags.Style);
        root.RequestFrame();
    }

    static void RemoveStyleFromRoot(UIRoot root, string key)
    {
        if (root.Pipeline is not RenderPipeline pipeline) return;
        if (!s_rootStates.TryGetValue(root, out var state)) return;
        if (!state.Sheets.TryGetValue(key, out var existing)) return;

        state.Sheets.Remove(key);
        pipeline.RemoveStyleSheet(existing);
        root.RootElement.MarkDirty(ElementDirtyFlags.Style);
        root.RequestFrame();
    }
}
