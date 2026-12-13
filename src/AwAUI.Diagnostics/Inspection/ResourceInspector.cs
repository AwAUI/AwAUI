using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using AwAUI.Diagnostics.Protocol;

namespace AwAUI.Diagnostics.Inspection;

/// <summary>一张已解码的图片（design/20 <c>Resources.getImages</c> 的 <c>Image</c>）。</summary>
public sealed class ResourceImageInfo
{
    public ResourceImageInfo(string id)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
    }

    /// <summary>图片标识（同一张位图在同一会话内稳定）。</summary>
    public string Id { get; }
    /// <summary>来源 URL / 路径；不可得时为 null。</summary>
    public string? Source { get; set; }
    /// <summary>像素尺寸。</summary>
    public Size Size { get; set; }
    /// <summary>解码后的字节数（RGBA 8 位每通道）。</summary>
    public long DecodedBytes { get; set; }
    /// <summary>引用该图片的元素 id；不可得时为空数组。</summary>
    public IReadOnlyList<long> UsedBy { get; set; } = Array.Empty<long>();
}

/// <summary>一种已加载的字体（design/20 <c>Resources.getFonts</c> 的 <c>Font</c>）。</summary>
public sealed class ResourceFontInfo
{
    public ResourceFontInfo(string family)
    {
        Family = family ?? throw new ArgumentNullException(nameof(family));
    }

    /// <summary>字体族名。</summary>
    public string Family { get; }
    /// <summary>具体字型（face）名；不可得时为 null。</summary>
    public string? Face { get; set; }
    /// <summary>来源（文件路径 / 系统）；不可得时为 null。</summary>
    public string? Source { get; set; }
    /// <summary>已加载的表（<c>cmap</c>、<c>glyf</c> 等）；不可得时为空数组。</summary>
    public IReadOnlyList<string> LoadedTables { get; set; } = Array.Empty<string>();
}

/// <summary>图集页（design/20 <c>Resources.getAtlas</c>）。</summary>
public sealed class ResourceAtlasInfo
{
    public ResourceAtlasInfo(ReadOnlyMemory<byte> png, double usage)
    {
        Png = png;
        Usage = usage;
    }

    /// <summary>该页的 PNG 编码图像。</summary>
    public ReadOnlyMemory<byte> Png { get; }
    /// <summary>该页的占用率（0–1）。</summary>
    public double Usage { get; }
}

/// <summary>
/// 内存统计（design/20 <c>Resources.getMemory</c>）。无法从当前运行时得到的字段为 null（协议层写成 JSON null），不猜测。
/// </summary>
public sealed class ResourceMemoryInfo
{
    /// <summary>托管堆字节数（<c>GC.GetTotalMemory(false)</c>）。</summary>
    public long ManagedBytes { get; set; }
    /// <summary>纹理内存（字节）；后端不报告时为 null。</summary>
    public long? TextureBytes { get; set; }
    /// <summary>最近一帧 DisplayList 命令流的字节数（顶层列表）。</summary>
    public long DisplayListBytes { get; set; }
    /// <summary>进程工作集字节数（<c>Process.WorkingSet64</c>）；受限/Wasm 环境不可得时为 null。</summary>
    public long? WorkingSetBytes { get; set; }
    /// <summary>进程私有内存字节数（<c>Process.PrivateMemorySize64</c>）；不可得时为 null。</summary>
    public long? PrivateMemoryBytes { get; set; }
    /// <summary>GC 堆大小（<c>GC.GetGCMemoryInfo().HeapSizeBytes</c>）；不可得时为 null。</summary>
    public long? GcHeapSizeBytes { get; set; }
    /// <summary>Gen 0 垃圾回收次数；不可得时为 null。</summary>
    public int? Gen0Collections { get; set; }
    /// <summary>Gen 1 垃圾回收次数；不可得时为 null。</summary>
    public int? Gen1Collections { get; set; }
    /// <summary>Gen 2 垃圾回收次数；不可得时为 null。</summary>
    public int? Gen2Collections { get; set; }
    /// <summary>进程累计分配的托管字节数（<c>GC.GetTotalAllocatedBytes</c>）；不可得时为 null。</summary>
    public long? AllocatedBytes { get; set; }
    /// <summary>托管堆分配速率（字节/秒，由相邻两次采样的 <see cref="AllocatedBytes"/> 差分计算）；首次采样或不可得时为 null。</summary>
    public double? AllocationRateBytesPerSec { get; set; }
    /// <summary>当前挂载的 Element 数量；不可得时为 null。</summary>
    public int? ElementCount { get; set; }
    /// <summary>当前存活的 Component 数量；不可得时为 null。</summary>
    public int? ComponentCount { get; set; }
    /// <summary>最近一帧引用的已解码 Bitmap 数量；不可得时为 null。</summary>
    public int? BitmapCount { get; set; }
    /// <summary>最近一帧引用的已解码 Bitmap 字节数；不可得时为 null。</summary>
    public long? BitmapDecodedBytes { get; set; }
    /// <summary>空闲图片 LRU 缓存中保留的图片数量；不可得时为 null。</summary>
    public int? RetainedImageCount { get; set; }
    /// <summary>空闲图片 LRU 缓存中保留的估算解码字节数；不可得时为 null。</summary>
    public long? RetainedImageBytes { get; set; }
    /// <summary>按类别的细分（至少含 <c>displayList</c>）；不可得的类别不出现。</summary>
    public IReadOnlyDictionary<string, long> Breakdown { get; set; } = new Dictionary<string, long>();
}

/// <summary>
/// 轻量级内存与存活对象快照：用于两次快照对比（Diff）及多快照泄漏趋势追踪。
/// </summary>
public sealed class MemorySnapshot
{
    public MemorySnapshot(long id, string label)
    {
        Id = id;
        Label = string.IsNullOrWhiteSpace(label)
            ? "Snapshot #" + id.ToString(CultureInfo.InvariantCulture)
            : label;
    }

    public long Id { get; }
    public string Label { get; }
    public long Timestamp { get; set; }
    public long ManagedBytes { get; set; }
    public long? WorkingSetBytes { get; set; }
    public long DisplayListBytes { get; set; }
    public long? TextureBytes { get; set; }
    public int? Gen0Collections { get; set; }
    public int? Gen1Collections { get; set; }
    public int? Gen2Collections { get; set; }
    public long? AllocatedBytes { get; set; }
    public double? AllocationRateBytesPerSec { get; set; }
    public int ElementCount { get; set; }
    public int ComponentCount { get; set; }
    public int BitmapCount { get; set; }
    public long BitmapDecodedBytes { get; set; }
    public int RetainedImageCount { get; set; }
    public long RetainedImageBytes { get; set; }
    public IReadOnlyDictionary<string, int> ElementTagCounts { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, int> ComponentTypeCounts { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
}

/// <summary>按标签或组件类型统计的数量增量。</summary>
public sealed class CountDelta
{
    public CountDelta(string name, int baselineCount, int currentCount)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        BaselineCount = baselineCount;
        CurrentCount = currentCount;
    }

    public string Name { get; }
    public int BaselineCount { get; }
    public int CurrentCount { get; }
    public int Delta => CurrentCount - BaselineCount;
}

/// <summary>潜在内存泄漏 / 增长告警项。</summary>
public sealed class MemoryLeakSuspect
{
    public MemoryLeakSuspect(string category, string severity, long delta, string message)
    {
        Category = category ?? throw new ArgumentNullException(nameof(category));
        Severity = severity ?? "info";
        Delta = delta;
        Message = message ?? string.Empty;
    }

    /// <summary>分类（如 <c>elements</c>、<c>components</c>、<c>bitmaps</c>、<c>managedHeap</c>、<c>workingSet</c>、<c>displayList</c>）。</summary>
    public string Category { get; }
    /// <summary>告警级别：<c>warning</c> 或 <c>info</c>。</summary>
    public string Severity { get; }
    /// <summary>增长增量（字节数或对象个数）。</summary>
    public long Delta { get; }
    /// <summary>可读的中文/英文简短说明。</summary>
    public string Message { get; }
}

/// <summary>两次 <see cref="MemorySnapshot"/> 的差异结果与潜在泄漏告警。</summary>
public sealed class MemorySnapshotDiff
{
    public long BaselineId { get; set; }
    public long CurrentId { get; set; }
    public string BaselineLabel { get; set; } = string.Empty;
    public string CurrentLabel { get; set; } = string.Empty;
    public long ElapsedMs { get; set; }
    public long ManagedBytesDelta { get; set; }
    public long? WorkingSetBytesDelta { get; set; }
    public long DisplayListBytesDelta { get; set; }
    public int ElementCountDelta { get; set; }
    public int ComponentCountDelta { get; set; }
    public int BitmapCountDelta { get; set; }
    public long BitmapDecodedBytesDelta { get; set; }
    public int RetainedImageCountDelta { get; set; }
    public long RetainedImageBytesDelta { get; set; }
    public int? Gen0Delta { get; set; }
    public int? Gen1Delta { get; set; }
    public int? Gen2Delta { get; set; }
    public long? AllocatedBytesDelta { get; set; }
    public IReadOnlyList<CountDelta> ElementTagDeltas { get; set; } = Array.Empty<CountDelta>();
    public IReadOnlyList<CountDelta> ComponentTypeDeltas { get; set; } = Array.Empty<CountDelta>();
    public IReadOnlyList<MemoryLeakSuspect> Suspects { get; set; } = Array.Empty<MemoryLeakSuspect>();
    public bool HasSuspectedLeak => Suspects.Count > 0;
}

/// <summary>基于连续多个快照的泄漏增长趋势分析。</summary>
public sealed class MemoryTrendAnalysis
{
    public int SnapshotCount { get; set; }
    public IReadOnlyList<MemoryLeakSuspect> Suspects { get; set; } = Array.Empty<MemoryLeakSuspect>();
    public bool Suspected => Suspects.Count > 0;
}

/// <summary><c>Resources.forceGc</c> 的前后内存对比结果。</summary>
public sealed class ForceGcResult
{
    public ForceGcResult(ResourceMemoryInfo before, ResourceMemoryInfo after)
    {
        Before = before ?? throw new ArgumentNullException(nameof(before));
        After = after ?? throw new ArgumentNullException(nameof(after));
    }

    public ResourceMemoryInfo Before { get; }
    public ResourceMemoryInfo After { get; }
    public long ReclaimedManagedBytes => Before.ManagedBytes - After.ManagedBytes;
    public long? ReclaimedWorkingSetBytes =>
        Before.WorkingSetBytes is { } b && After.WorkingSetBytes is { } a ? b - a : null;
}

/// <summary>
/// 进程与 GC 内存指标采样器：安全读取 WorkingSet、PrivateMemory、GC 分代收集次数、累计分配字节及分配速率。
/// 在 Browser / WASI 或受限环境下进程级指标优雅降级为 <c>null</c>。
/// </summary>
public sealed class ProcessMemorySampler
{
    readonly object _gate = new();
    readonly Func<long?> _readWorkingSet;
    readonly Func<long?> _readPrivateMemory;
    readonly Func<long?> _readAllocatedBytes;
    readonly Func<TimeSpan> _readWallTime;
    bool _processUnsupported;
    bool _hasAllocBaseline;
    long _lastAllocatedBytes;
    TimeSpan _lastAllocWallTime;
    double? _lastAllocRate;

    public ProcessMemorySampler()
        : this(ReadWorkingSet, ReadPrivateMemory, ReadAllocatedBytes, ReadWallTime)
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
            _processUnsupported = true;
    }

    /// <summary>用于确定性测试的构造函数。</summary>
    public ProcessMemorySampler(
        Func<long?> readWorkingSet,
        Func<long?> readPrivateMemory,
        Func<long?> readAllocatedBytes,
        Func<TimeSpan> readWallTime)
    {
        _readWorkingSet = readWorkingSet ?? throw new ArgumentNullException(nameof(readWorkingSet));
        _readPrivateMemory = readPrivateMemory ?? throw new ArgumentNullException(nameof(readPrivateMemory));
        _readAllocatedBytes = readAllocatedBytes ?? throw new ArgumentNullException(nameof(readAllocatedBytes));
        _readWallTime = readWallTime ?? throw new ArgumentNullException(nameof(readWallTime));
    }

    /// <summary>填充 <see cref="ResourceMemoryInfo"/> 中的进程与 GC 字段（不覆盖已有的 UI 层资源字段）。</summary>
    public void Populate(ResourceMemoryInfo target)
    {
        if (target is null) throw new ArgumentNullException(nameof(target));
        lock (_gate)
        {
            if (!_processUnsupported)
            {
                target.WorkingSetBytes = SafeReadProcessMetric(_readWorkingSet);
                target.PrivateMemoryBytes = SafeReadProcessMetric(_readPrivateMemory);
            }
            else
            {
                target.WorkingSetBytes = null;
                target.PrivateMemoryBytes = null;
            }

            try
            {
                target.GcHeapSizeBytes = GC.GetGCMemoryInfo().HeapSizeBytes;
            }
            catch (Exception)
            {
                target.GcHeapSizeBytes = null;
            }

            try
            {
                target.Gen0Collections = GC.CollectionCount(0);
                target.Gen1Collections = GC.CollectionCount(1);
                target.Gen2Collections = GC.CollectionCount(2);
            }
            catch (Exception)
            {
                target.Gen0Collections = null;
                target.Gen1Collections = null;
                target.Gen2Collections = null;
            }

            long? allocated;
            try
            {
                allocated = _readAllocatedBytes();
            }
            catch (Exception)
            {
                allocated = null;
            }

            target.AllocatedBytes = allocated;
            if (allocated is { } currAlloc)
            {
                TimeSpan now = _readWallTime();
                if (_hasAllocBaseline)
                {
                    double dtSec = (now - _lastAllocWallTime).TotalSeconds;
                    if (dtSec > 0)
                    {
                        long delta = currAlloc - _lastAllocatedBytes;
                        _lastAllocRate = delta >= 0 ? delta / dtSec : 0;
                        _lastAllocatedBytes = currAlloc;
                        _lastAllocWallTime = now;
                    }
                }
                else
                {
                    _hasAllocBaseline = true;
                    _lastAllocatedBytes = currAlloc;
                    _lastAllocWallTime = now;
                }
                target.AllocationRateBytesPerSec = _lastAllocRate;
            }
            else
            {
                target.AllocationRateBytesPerSec = null;
            }
        }
    }

    long? SafeReadProcessMetric(Func<long?> reader)
    {
        try
        {
            return reader();
        }
        catch (PlatformNotSupportedException)
        {
            _processUnsupported = true;
            return null;
        }
        catch (NotSupportedException)
        {
            _processUnsupported = true;
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    static long? ReadWorkingSet()
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi()) return null;
        using var proc = Process.GetCurrentProcess();
        return proc.WorkingSet64;
    }

    static long? ReadPrivateMemory()
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi()) return null;
        using var proc = Process.GetCurrentProcess();
        return proc.PrivateMemorySize64;
    }

    static long? ReadAllocatedBytes() => GC.GetTotalAllocatedBytes(precise: false);

    static TimeSpan ReadWallTime() => Stopwatch.GetElapsedTime(0);
}

/// <summary>内存快照 Diff 与多快照泄漏趋势分析器（纯计算、确定性、零反射）。</summary>
public static class MemorySnapshotComparer
{
    const long ManagedHeapWarningBytes = 1024 * 1024;       // 1 MiB
    const long WorkingSetWarningBytes = 4L * 1024 * 1024;   // 4 MiB
    const long DisplayListWarningBytes = 64 * 1024;         // 64 KiB

    /// <summary>计算两次快照之间的增量，并标出显著增长的潜在泄漏项。</summary>
    public static MemorySnapshotDiff Compare(MemorySnapshot baseline, MemorySnapshot current)
    {
        if (baseline is null) throw new ArgumentNullException(nameof(baseline));
        if (current is null) throw new ArgumentNullException(nameof(current));

        var diff = new MemorySnapshotDiff
        {
            BaselineId = baseline.Id,
            CurrentId = current.Id,
            BaselineLabel = baseline.Label,
            CurrentLabel = current.Label,
            ElapsedMs = current.Timestamp - baseline.Timestamp,
            ManagedBytesDelta = current.ManagedBytes - baseline.ManagedBytes,
            WorkingSetBytesDelta = NullableDelta(baseline.WorkingSetBytes, current.WorkingSetBytes),
            DisplayListBytesDelta = current.DisplayListBytes - baseline.DisplayListBytes,
            ElementCountDelta = current.ElementCount - baseline.ElementCount,
            ComponentCountDelta = current.ComponentCount - baseline.ComponentCount,
            BitmapCountDelta = current.BitmapCount - baseline.BitmapCount,
            BitmapDecodedBytesDelta = current.BitmapDecodedBytes - baseline.BitmapDecodedBytes,
            RetainedImageCountDelta = current.RetainedImageCount - baseline.RetainedImageCount,
            RetainedImageBytesDelta = current.RetainedImageBytes - baseline.RetainedImageBytes,
            Gen0Delta = NullableDelta(baseline.Gen0Collections, current.Gen0Collections),
            Gen1Delta = NullableDelta(baseline.Gen1Collections, current.Gen1Collections),
            Gen2Delta = NullableDelta(baseline.Gen2Collections, current.Gen2Collections),
            AllocatedBytesDelta = NullableDelta(baseline.AllocatedBytes, current.AllocatedBytes),
            ElementTagDeltas = ComputeCountDeltas(baseline.ElementTagCounts, current.ElementTagCounts),
            ComponentTypeDeltas = ComputeCountDeltas(baseline.ComponentTypeCounts, current.ComponentTypeCounts),
        };

        var suspects = new List<MemoryLeakSuspect>();
        if (diff.ElementCountDelta > 0)
        {
            string severity = diff.ElementCountDelta >= 20 || (baseline.ElementCount > 0 && diff.ElementCountDelta * 5 >= baseline.ElementCount)
                ? "warning"
                : "info";
            suspects.Add(new MemoryLeakSuspect(
                "elements",
                severity,
                diff.ElementCountDelta,
                $"Mounted elements grew by +{diff.ElementCountDelta.ToString(CultureInfo.InvariantCulture)} ({baseline.ElementCount} -> {current.ElementCount})."));
        }

        if (diff.ComponentCountDelta > 0)
        {
            string severity = diff.ComponentCountDelta >= 10 || (baseline.ComponentCount > 0 && diff.ComponentCountDelta * 5 >= baseline.ComponentCount)
                ? "warning"
                : "info";
            suspects.Add(new MemoryLeakSuspect(
                "components",
                severity,
                diff.ComponentCountDelta,
                $"Live components grew by +{diff.ComponentCountDelta.ToString(CultureInfo.InvariantCulture)} ({baseline.ComponentCount} -> {current.ComponentCount})."));
        }

        if (diff.BitmapCountDelta > 0 || diff.BitmapDecodedBytesDelta > 0)
        {
            long delta = diff.BitmapDecodedBytesDelta > 0 ? diff.BitmapDecodedBytesDelta : diff.BitmapCountDelta;
            suspects.Add(new MemoryLeakSuspect(
                "bitmaps",
                "warning",
                delta,
                $"Decoded bitmaps grew by +{diff.BitmapCountDelta.ToString(CultureInfo.InvariantCulture)} ({FormatBytes(diff.BitmapDecodedBytesDelta)})."));
        }

        if (diff.DisplayListBytesDelta >= DisplayListWarningBytes ||
            (baseline.DisplayListBytes > 0 && diff.DisplayListBytesDelta > 0 && diff.DisplayListBytesDelta * 4 >= baseline.DisplayListBytes))
        {
            suspects.Add(new MemoryLeakSuspect(
                "displayList",
                "warning",
                diff.DisplayListBytesDelta,
                $"DisplayList size grew by +{FormatBytes(diff.DisplayListBytesDelta)}."));
        }

        if (diff.ManagedBytesDelta >= ManagedHeapWarningBytes ||
            (baseline.ManagedBytes > 0 && diff.ManagedBytesDelta > 0 && diff.ManagedBytesDelta * 5 >= baseline.ManagedBytes))
        {
            suspects.Add(new MemoryLeakSuspect(
                "managedHeap",
                "warning",
                diff.ManagedBytesDelta,
                $"Managed heap grew by +{FormatBytes(diff.ManagedBytesDelta)}."));
        }

        if (diff.WorkingSetBytesDelta is { } wsDelta &&
            (wsDelta >= WorkingSetWarningBytes ||
             (baseline.WorkingSetBytes is > 0 and { } baseWs && wsDelta > 0 && wsDelta * 5 >= baseWs)))
        {
            suspects.Add(new MemoryLeakSuspect(
                "workingSet",
                "warning",
                wsDelta,
                $"Working set grew by +{FormatBytes(wsDelta)}."));
        }

        diff.Suspects = suspects;
        return diff;
    }

    /// <summary>
    /// 检测连续 3 个及以上快照中的单调持续增长趋势（识别潜在内存/节点/位图泄漏）。
    /// </summary>
    public static MemoryTrendAnalysis AnalyzeTrend(IReadOnlyList<MemorySnapshot> snapshots)
    {
        var analysis = new MemoryTrendAnalysis { SnapshotCount = snapshots?.Count ?? 0 };
        if (snapshots is null || snapshots.Count < 3) return analysis;

        var suspects = new List<MemoryLeakSuspect>();
        int start = Math.Max(0, snapshots.Count - 4);
        int windowCount = snapshots.Count - start;

        CheckMonotonic(snapshots, start, windowCount, s => s.ElementCount, "elements", "Mounted elements", isBytes: false, suspects);
        CheckMonotonic(snapshots, start, windowCount, s => s.ComponentCount, "components", "Live components", isBytes: false, suspects);
        CheckMonotonic(snapshots, start, windowCount, s => s.BitmapDecodedBytes, "bitmaps", "Decoded bitmap memory", isBytes: true, suspects);
        CheckMonotonic(snapshots, start, windowCount, s => s.DisplayListBytes, "displayList", "DisplayList size", isBytes: true, suspects);
        CheckMonotonic(snapshots, start, windowCount, s => s.ManagedBytes, "managedHeap", "Managed heap", isBytes: true, suspects);

        bool allHaveWorkingSet = true;
        for (int i = start; i < snapshots.Count; i++)
        {
            if (snapshots[i].WorkingSetBytes is null) { allHaveWorkingSet = false; break; }
        }
        if (allHaveWorkingSet)
            CheckMonotonic(snapshots, start, windowCount, s => s.WorkingSetBytes!.Value, "workingSet", "Working set", isBytes: true, suspects);

        analysis.Suspects = suspects;
        return analysis;
    }

    static void CheckMonotonic(
        IReadOnlyList<MemorySnapshot> snapshots,
        int start,
        int count,
        Func<MemorySnapshot, long> selector,
        string category,
        string label,
        bool isBytes,
        List<MemoryLeakSuspect> suspects)
    {
        long first = selector(snapshots[start]);
        long prev = first;
        int strictIncreases = 0;
        for (int i = start + 1; i < snapshots.Count; i++)
        {
            long curr = selector(snapshots[i]);
            if (curr < prev) return;
            if (curr > prev) strictIncreases++;
            prev = curr;
        }
        long totalDelta = prev - first;
        if (strictIncreases >= 2 && totalDelta > 0)
        {
            string formatted = isBytes ? FormatBytes(totalDelta) : totalDelta.ToString(CultureInfo.InvariantCulture);
            suspects.Add(new MemoryLeakSuspect(
                category,
                "warning",
                totalDelta,
                $"{label} increased monotonically across {count.ToString(CultureInfo.InvariantCulture)} snapshots (+{formatted})."));
        }
    }

    static IReadOnlyList<CountDelta> ComputeCountDeltas(IReadOnlyDictionary<string, int> baseline, IReadOnlyDictionary<string, int> current)
    {
        if (baseline.Count == 0 && current.Count == 0) return Array.Empty<CountDelta>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var k in baseline.Keys) keys.Add(k);
        foreach (var k in current.Keys) keys.Add(k);
        var deltas = new List<CountDelta>();
        foreach (var key in keys)
        {
            baseline.TryGetValue(key, out int b);
            current.TryGetValue(key, out int c);
            if (c != b) deltas.Add(new CountDelta(key, b, c));
        }
        deltas.Sort((a, b) =>
        {
            int cmp = b.Delta.CompareTo(a.Delta);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Name, b.Name);
        });
        return deltas;
    }

    static long? NullableDelta(long? baseline, long? current) =>
        baseline is { } b && current is { } c ? c - b : null;

    static int? NullableDelta(int? baseline, int? current) =>
        baseline is { } b && current is { } c ? c - b : null;

    static string FormatBytes(long bytes)
    {
        long abs = bytes < 0 ? -bytes : bytes;
        if (abs >= 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024 * 1024)).ToString("0.00", CultureInfo.InvariantCulture) + " GiB";
        if (abs >= 1024L * 1024) return (bytes / (1024.0 * 1024)).ToString("0.00", CultureInfo.InvariantCulture) + " MiB";
        if (abs >= 1024L) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KiB";
        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }
}

/// <summary>
/// 资源检查接缝：<c>Resources</c> 域（design/20 <c>Resources</c>）的数据源。UI 层基于 <c>RenderPipeline</c> 的
/// DisplayList 资源表、<c>UIRoot</c> 元素/组件树与 <c>TextEngine</c> 实现派生类，赋给 <see cref="Protocol.DevToolsTarget.Resources"/>。
/// </summary>
/// <remarks>
/// <para>线程与错误约定同 <see cref="InspectableTree"/>：只在目标的 UI 线程上调用；不支持的操作抛 <see cref="NotSupportedException"/>
/// （-32004），例如 <see cref="GetAtlas"/> 在运行时没有暴露字形图集时。</para>
/// <para>当前实现能报告：DisplayList 资源表中的位图（尺寸与解码字节数，来源与引用元素不可得）、
/// 文本引擎已注册的字体族名（face / 来源 / 已加载表不可得）、托管堆、进程 WorkingSet、GC 分代与分配速率、
/// 存活 Element / Component / Bitmap 统计、DisplayList 字节数，以及轻量级快照与强制 GC。纹理内存与字形图集不可得。</para>
/// </remarks>
public abstract class ResourceInspector
{
    internal DevToolsTarget? Owner;

    /// <summary>所属目标（赋给 <see cref="Protocol.DevToolsTarget.Resources"/> 后设置）。</summary>
    public DevToolsTarget? Target => Owner;

    /// <summary>已解码的图片；没有时为空的列表。</summary>
    public abstract IReadOnlyList<ResourceImageInfo> GetImages();

    /// <summary>已加载的字体；没有时为空的列表。</summary>
    public abstract IReadOnlyList<ResourceFontInfo> GetFonts();

    /// <summary>
    /// 图集页的图像与占用率。<paramref name="kind"/> 为 <c>glyph</c> / <c>color</c> / <c>mask</c>，<paramref name="page"/> 为页索引。
    /// 运行时没有暴露对应图集时抛 <see cref="NotSupportedException"/>。
    /// </summary>
    public abstract ResourceAtlasInfo GetAtlas(string kind, int page);

    /// <summary>内存统计。</summary>
    public abstract ResourceMemoryInfo GetMemory();

    /// <summary>捕获轻量级内存与存活对象快照（默认基于 <see cref="GetMemory"/> 与 <see cref="GetImages"/> 合成）。</summary>
    public virtual MemorySnapshot TakeMemorySnapshot(long id, string? label = null)
    {
        var memory = GetMemory();
        int bitmapCount = memory.BitmapCount ?? 0;
        long bitmapBytes = memory.BitmapDecodedBytes ?? 0;
        if (memory.BitmapCount is null || memory.BitmapDecodedBytes is null)
        {
            var images = GetImages();
            bitmapCount = images.Count;
            bitmapBytes = 0;
            for (int i = 0; i < images.Count; i++) bitmapBytes += images[i].DecodedBytes;
        }
        return new MemorySnapshot(id, label ?? string.Empty)
        {
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ManagedBytes = memory.ManagedBytes,
            WorkingSetBytes = memory.WorkingSetBytes,
            DisplayListBytes = memory.DisplayListBytes,
            TextureBytes = memory.TextureBytes,
            Gen0Collections = memory.Gen0Collections,
            Gen1Collections = memory.Gen1Collections,
            Gen2Collections = memory.Gen2Collections,
            AllocatedBytes = memory.AllocatedBytes,
            AllocationRateBytesPerSec = memory.AllocationRateBytesPerSec,
            ElementCount = memory.ElementCount ?? 0,
            ComponentCount = memory.ComponentCount ?? 0,
            BitmapCount = bitmapCount,
            BitmapDecodedBytes = bitmapBytes,
            RetainedImageCount = memory.RetainedImageCount ?? 0,
            RetainedImageBytes = memory.RetainedImageBytes ?? 0,
        };
    }

    /// <summary>触发完整 GC 并返回前后内存采样对比。</summary>
    public virtual ForceGcResult ForceGc()
    {
        var before = GetMemory();
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        }
        catch (PlatformNotSupportedException)
        {
            GC.Collect();
        }
        var after = GetMemory();
        return new ForceGcResult(before, after);
    }
}
