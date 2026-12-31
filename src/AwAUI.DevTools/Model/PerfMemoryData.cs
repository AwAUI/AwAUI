using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Diagnostics.Json;
using AwAUI.UI;

namespace AwAUI.DevTools;

/// <summary>顶层 DevTools 面板切换页签。</summary>
internal enum PanelTab : byte { Elements, Network, Console, Performance, Memory }

/// <summary>单帧性能采样（对应 <c>Perf.frame</c> 或 <c>Perf.getMetrics.recentFrames</c>）。</summary>
internal sealed class PerfFrameEntry
{
    public long FrameId { get; init; }
    public long Timestamp { get; init; }
    public double TotalMs { get; init; }
    public double? Fps { get; init; }
    public double? CpuUsagePercent { get; init; }
    public double? InputMs { get; init; }
    public double? AnimateMs { get; init; }
    public double? BuildMs { get; init; }
    public double? StyleMs { get; init; }
    public double? LayoutMs { get; init; }
    public double? PaintMs { get; init; }
    public double? CommitMs { get; init; }
    public double? CompositeMs { get; init; }
    public double? RasterMs { get; init; }
    public double? PresentMs { get; init; }
    public int Components { get; init; }
    public int Styled { get; init; }
    public int LaidOut { get; init; }
    public int Painted { get; init; }
    public bool Dropped { get; init; }

    public static PerfFrameEntry? Parse(JsonValue? value)
    {
        if (value is not JsonObject o) return null;
        var phases = o["phases"] as JsonObject;
        var dirty = o["dirty"] as JsonObject;
        double? input = ReadNullableDouble(phases?["input"]);
        double? animate = ReadNullableDouble(phases?["animate"]);
        double? build = ReadNullableDouble(phases?["build"]);
        double? style = ReadNullableDouble(phases?["style"]);
        double? layout = ReadNullableDouble(phases?["layout"]);
        double? paint = ReadNullableDouble(phases?["paint"]);
        double? commit = ReadNullableDouble(phases?["commit"]);
        double? composite = ReadNullableDouble(phases?["composite"]);
        double? raster = ReadNullableDouble(phases?["raster"]);
        double? present = ReadNullableDouble(phases?["present"]);
        double total = ReadNullableDouble(o["totalMs"])
            ?? SumPhases(input, animate, build, style, layout, paint, commit, composite, raster, present);
        return new PerfFrameEntry
        {
            FrameId = ReadInt64(o["frameId"]),
            Timestamp = ReadInt64(o["timestamp"]),
            TotalMs = Math.Max(0, total),
            Fps = ReadNullableDouble(o["fps"]),
            CpuUsagePercent = ReadNullableDouble(o["cpuUsagePercent"]),
            InputMs = input,
            AnimateMs = animate,
            BuildMs = build,
            StyleMs = style,
            LayoutMs = layout,
            PaintMs = paint,
            CommitMs = commit,
            CompositeMs = composite,
            RasterMs = raster,
            PresentMs = present,
            Components = (int)Math.Max(0, ReadInt64(dirty?["components"])),
            Styled = (int)Math.Max(0, ReadInt64(dirty?["styled"])),
            LaidOut = (int)Math.Max(0, ReadInt64(dirty?["laidOut"])),
            Painted = (int)Math.Max(0, ReadInt64(dirty?["painted"])),
            Dropped = o["dropped"] is JsonBoolean b && b.GetBoolean(),
        };
    }

    static double SumPhases(params double?[] values)
    {
        double sum = 0;
        foreach (var v in values)
            if (v is { } d && d > 0) sum += d;
        return sum;
    }

    internal static long ReadInt64(JsonValue? v, long fallback = 0) =>
        v is JsonNumber n && n.TryGetInt64(out long x) ? x : fallback;

    internal static long? ReadNullableInt64(JsonValue? v) =>
        v is JsonNumber n && n.TryGetInt64(out long x) ? x : null;

    internal static int? ReadNullableInt32(JsonValue? v) =>
        v is JsonNumber n && n.TryGetInt64(out long x) ? (int)Math.Clamp(x, int.MinValue, int.MaxValue) : null;

    internal static double? ReadNullableDouble(JsonValue? v)
    {
        if (v is not JsonNumber n) return null;
        double d = n.GetDouble();
        return double.IsNaN(d) || double.IsInfinity(d) ? null : d;
    }
}

/// <summary>一次录制的汇总（停止录制并解析 JSON blob 后显示）。</summary>
internal sealed class PerfRecordingSummary
{
    public int FrameCount { get; init; }
    public double? Fps { get; init; }
    public double AvgFrameMs { get; init; }
    public double P95FrameMs { get; init; }
    public double MaxFrameMs { get; init; }
    public int DroppedFrames { get; init; }
}

/// <summary>渲染慢放与暂停状态（对应 <c>Perf.getFramePacing</c> / <c>Perf.setFramePacing</c>）。</summary>
internal sealed class PerfFramePacingState
{
    public double? TargetFps { get; init; }
    public double TimeScale { get; init; } = 1.0;
    public bool Paused { get; init; }
    public bool Supported { get; init; }

    public bool IsSlowMotion => TargetFps is not null || Math.Abs(TimeScale - 1.0) > 1e-6;
    public bool IsActive => Paused || IsSlowMotion;

    public static PerfFramePacingState Parse(JsonValue? value)
    {
        if (value is not JsonObject o) return new PerfFramePacingState();
        return new PerfFramePacingState
        {
            TargetFps = PerfFrameEntry.ReadNullableDouble(o["targetFps"]),
            TimeScale = PerfFrameEntry.ReadNullableDouble(o["timeScale"]) ?? 1.0,
            Paused = o["paused"] is JsonBoolean p && p.GetBoolean(),
            Supported = o["supported"] is JsonBoolean s && s.GetBoolean(),
        };
    }
}

/// <summary>录制期间捕获的一帧截图（对应 <c>Perf.getRecording.screenshots</c> 与 <c>Perf.getFrameScreenshot</c>）。</summary>
internal sealed class PerfFrameScreenshotEntry
{
    public long Id { get; init; }
    public long FrameId { get; init; }
    public long Timestamp { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Bytes { get; init; }
    public ImageSource? Image { get; set; }
    public bool Loading { get; set; }

    public static PerfFrameScreenshotEntry? Parse(JsonValue? value)
    {
        if (value is not JsonObject o) return null;
        long id = PerfFrameEntry.ReadInt64(o["id"]);
        if (id <= 0) return null;
        return new PerfFrameScreenshotEntry
        {
            Id = id,
            FrameId = PerfFrameEntry.ReadInt64(o["frameId"]),
            Timestamp = PerfFrameEntry.ReadInt64(o["timestamp"]),
            Width = (int)Math.Max(0, PerfFrameEntry.ReadInt64(o["width"])),
            Height = (int)Math.Max(0, PerfFrameEntry.ReadInt64(o["height"])),
            Bytes = (int)Math.Max(0, PerfFrameEntry.ReadInt64(o["bytes"])),
        };
    }
}

/// <summary>实时内存统计快照（对应 <c>Resources.getMemory</c>）。</summary>
internal sealed class MemoryMetricsSnapshot
{
    public long ManagedBytes { get; init; }
    public long? TextureBytes { get; init; }
    public long DisplayListBytes { get; init; }
    public long? WorkingSetBytes { get; init; }
    public long? PrivateMemoryBytes { get; init; }
    public long? GcHeapSizeBytes { get; init; }
    public int? Gen0 { get; init; }
    public int? Gen1 { get; init; }
    public int? Gen2 { get; init; }
    public long? AllocatedBytes { get; init; }
    public double? AllocationRateBytesPerSec { get; init; }
    public int? Elements { get; init; }
    public int? Components { get; init; }
    public int? Bitmaps { get; init; }
    public long? BitmapDecodedBytes { get; init; }
    public int? RetainedImages { get; init; }
    public long? RetainedImageBytes { get; init; }
    public List<KeyValuePair<string, long>> Breakdown { get; init; } = new();

    public static MemoryMetricsSnapshot Parse(JsonObject o)
    {
        var gc = o["gc"] as JsonObject;
        var live = o["liveObjects"] as JsonObject;
        var breakdown = new List<KeyValuePair<string, long>>();
        if (o["breakdown"] is JsonObject bd)
        {
            foreach (var kv in bd)
                breakdown.Add(new KeyValuePair<string, long>(kv.Key, PerfFrameEntry.ReadInt64(kv.Value)));
            breakdown.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        }
        return new MemoryMetricsSnapshot
        {
            ManagedBytes = PerfFrameEntry.ReadInt64(o["managedBytes"]),
            TextureBytes = PerfFrameEntry.ReadNullableInt64(o["textureBytes"]),
            DisplayListBytes = PerfFrameEntry.ReadInt64(o["displayListBytes"]),
            WorkingSetBytes = PerfFrameEntry.ReadNullableInt64(o["workingSetBytes"]),
            PrivateMemoryBytes = PerfFrameEntry.ReadNullableInt64(o["privateMemoryBytes"]),
            GcHeapSizeBytes = PerfFrameEntry.ReadNullableInt64(o["gcHeapSizeBytes"]),
            Gen0 = PerfFrameEntry.ReadNullableInt32(gc?["gen0"]),
            Gen1 = PerfFrameEntry.ReadNullableInt32(gc?["gen1"]),
            Gen2 = PerfFrameEntry.ReadNullableInt32(gc?["gen2"]),
            AllocatedBytes = PerfFrameEntry.ReadNullableInt64(o["allocatedBytes"]),
            AllocationRateBytesPerSec = PerfFrameEntry.ReadNullableDouble(o["allocationRateBytesPerSec"]),
            Elements = PerfFrameEntry.ReadNullableInt32(live?["elements"]),
            Components = PerfFrameEntry.ReadNullableInt32(live?["components"]),
            Bitmaps = PerfFrameEntry.ReadNullableInt32(live?["bitmaps"]),
            BitmapDecodedBytes = PerfFrameEntry.ReadNullableInt64(live?["bitmapDecodedBytes"]),
            RetainedImages = PerfFrameEntry.ReadNullableInt32(live?["retainedImages"]),
            RetainedImageBytes = PerfFrameEntry.ReadNullableInt64(live?["retainedImageBytes"]),
            Breakdown = breakdown,
        };
    }
}

/// <summary>单张已解码位图资源条目。</summary>
internal sealed class ResourceImageEntry
{
    public string Id { get; init; } = "";
    public string? Source { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public long DecodedBytes { get; init; }
}

/// <summary>捕获的一条内存快照。</summary>
internal sealed class MemorySnapshotEntry
{
    public long Id { get; init; }
    public string Label { get; init; } = "";
    public long Timestamp { get; init; }
    public long ManagedBytes { get; init; }
    public long? WorkingSetBytes { get; init; }
    public long DisplayListBytes { get; init; }
    public int Elements { get; init; }
    public int Components { get; init; }
    public int Bitmaps { get; init; }
    public long BitmapDecodedBytes { get; init; }
    public int RetainedImages { get; init; }
    public long RetainedImageBytes { get; init; }
    public int? Gen0 { get; init; }
    public int? Gen1 { get; init; }
    public int? Gen2 { get; init; }

    public static MemorySnapshotEntry? Parse(JsonValue? value)
    {
        if (value is not JsonObject o) return null;
        var gc = o["gc"] as JsonObject;
        long id = PerfFrameEntry.ReadInt64(o["id"]);
        if (id <= 0) return null;
        return new MemorySnapshotEntry
        {
            Id = id,
            Label = o.GetStringOrDefault("label") ?? ("Snapshot #" + id.ToString(CultureInfo.InvariantCulture)),
            Timestamp = PerfFrameEntry.ReadInt64(o["timestamp"]),
            ManagedBytes = PerfFrameEntry.ReadInt64(o["managedBytes"]),
            WorkingSetBytes = PerfFrameEntry.ReadNullableInt64(o["workingSetBytes"]),
            DisplayListBytes = PerfFrameEntry.ReadInt64(o["displayListBytes"]),
            Elements = (int)PerfFrameEntry.ReadInt64(o["elements"]),
            Components = (int)PerfFrameEntry.ReadInt64(o["components"]),
            Bitmaps = (int)PerfFrameEntry.ReadInt64(o["bitmaps"]),
            BitmapDecodedBytes = PerfFrameEntry.ReadInt64(o["bitmapDecodedBytes"]),
            RetainedImages = (int)PerfFrameEntry.ReadInt64(o["retainedImages"]),
            RetainedImageBytes = PerfFrameEntry.ReadInt64(o["retainedImageBytes"]),
            Gen0 = PerfFrameEntry.ReadNullableInt32(gc?["gen0"]),
            Gen1 = PerfFrameEntry.ReadNullableInt32(gc?["gen1"]),
            Gen2 = PerfFrameEntry.ReadNullableInt32(gc?["gen2"]),
        };
    }
}

/// <summary>单类 Element / Component 的快照增量。</summary>
internal sealed class MemoryCountDeltaEntry
{
    public string Name { get; init; } = "";
    public int Baseline { get; init; }
    public int Current { get; init; }
    public int Delta { get; init; }
}

/// <summary>潜在泄漏告警项。</summary>
internal sealed class MemoryLeakSuspectEntry
{
    public string Category { get; init; } = "";
    public string Severity { get; init; } = "info";
    public long Delta { get; init; }
    public string Message { get; init; } = "";

    public static List<MemoryLeakSuspectEntry> ParseList(JsonValue? value)
    {
        var list = new List<MemoryLeakSuspectEntry>();
        if (value is not JsonArray arr) return list;
        foreach (var item in arr)
        {
            if (item is not JsonObject o) continue;
            list.Add(new MemoryLeakSuspectEntry
            {
                Category = o.GetStringOrDefault("category") ?? "",
                Severity = o.GetStringOrDefault("severity") ?? "info",
                Delta = PerfFrameEntry.ReadInt64(o["delta"]),
                Message = o.GetStringOrDefault("message") ?? "",
            });
        }
        return list;
    }
}

/// <summary>两次内存快照的 Diff 结果。</summary>
internal sealed class MemoryDiffEntry
{
    public long BaselineId { get; init; }
    public long CurrentId { get; init; }
    public string BaselineLabel { get; init; } = "";
    public string CurrentLabel { get; init; } = "";
    public long ElapsedMs { get; init; }
    public long ManagedBytesDelta { get; init; }
    public long? WorkingSetBytesDelta { get; init; }
    public long DisplayListBytesDelta { get; init; }
    public int ElementsDelta { get; init; }
    public int ComponentsDelta { get; init; }
    public int BitmapsDelta { get; init; }
    public long BitmapDecodedBytesDelta { get; init; }
    public int RetainedImagesDelta { get; init; }
    public long RetainedImageBytesDelta { get; init; }
    public int? Gen0Delta { get; init; }
    public int? Gen1Delta { get; init; }
    public int? Gen2Delta { get; init; }
    public long? AllocatedBytesDelta { get; init; }
    public bool HasSuspectedLeak { get; init; }
    public List<MemoryCountDeltaEntry> ElementTagDeltas { get; init; } = new();
    public List<MemoryCountDeltaEntry> ComponentTypeDeltas { get; init; } = new();
    public List<MemoryLeakSuspectEntry> Suspects { get; init; } = new();

    public static MemoryDiffEntry? Parse(JsonValue? value)
    {
        if (value is not JsonObject o) return null;
        var gc = o["gcDelta"] as JsonObject;
        return new MemoryDiffEntry
        {
            BaselineId = PerfFrameEntry.ReadInt64(o["baselineId"]),
            CurrentId = PerfFrameEntry.ReadInt64(o["currentId"]),
            BaselineLabel = o.GetStringOrDefault("baselineLabel") ?? "",
            CurrentLabel = o.GetStringOrDefault("currentLabel") ?? "",
            ElapsedMs = PerfFrameEntry.ReadInt64(o["elapsedMs"]),
            ManagedBytesDelta = PerfFrameEntry.ReadInt64(o["managedBytesDelta"]),
            WorkingSetBytesDelta = PerfFrameEntry.ReadNullableInt64(o["workingSetBytesDelta"]),
            DisplayListBytesDelta = PerfFrameEntry.ReadInt64(o["displayListBytesDelta"]),
            ElementsDelta = (int)PerfFrameEntry.ReadInt64(o["elementsDelta"]),
            ComponentsDelta = (int)PerfFrameEntry.ReadInt64(o["componentsDelta"]),
            BitmapsDelta = (int)PerfFrameEntry.ReadInt64(o["bitmapsDelta"]),
            BitmapDecodedBytesDelta = PerfFrameEntry.ReadInt64(o["bitmapDecodedBytesDelta"]),
            RetainedImagesDelta = (int)PerfFrameEntry.ReadInt64(o["retainedImagesDelta"]),
            RetainedImageBytesDelta = PerfFrameEntry.ReadInt64(o["retainedImageBytesDelta"]),
            Gen0Delta = PerfFrameEntry.ReadNullableInt32(gc?["gen0"]),
            Gen1Delta = PerfFrameEntry.ReadNullableInt32(gc?["gen1"]),
            Gen2Delta = PerfFrameEntry.ReadNullableInt32(gc?["gen2"]),
            AllocatedBytesDelta = PerfFrameEntry.ReadNullableInt64(o["allocatedBytesDelta"]),
            HasSuspectedLeak = o["hasSuspectedLeak"] is JsonBoolean b && b.GetBoolean(),
            ElementTagDeltas = ParseCountDeltas(o["elementTagDeltas"]),
            ComponentTypeDeltas = ParseCountDeltas(o["componentTypeDeltas"]),
            Suspects = MemoryLeakSuspectEntry.ParseList(o["suspects"]),
        };
    }

    static List<MemoryCountDeltaEntry> ParseCountDeltas(JsonValue? value)
    {
        var list = new List<MemoryCountDeltaEntry>();
        if (value is not JsonArray arr) return list;
        foreach (var item in arr)
        {
            if (item is not JsonObject o) continue;
            list.Add(new MemoryCountDeltaEntry
            {
                Name = o.GetStringOrDefault("name") ?? "",
                Baseline = (int)PerfFrameEntry.ReadInt64(o["baseline"]),
                Current = (int)PerfFrameEntry.ReadInt64(o["current"]),
                Delta = (int)PerfFrameEntry.ReadInt64(o["delta"]),
            });
        }
        return list;
    }
}

/// <summary>一次 <c>Resources.forceGc</c> 的前后回收摘要。</summary>
internal sealed class ForceGcSummary
{
    public long BeforeManagedBytes { get; init; }
    public long AfterManagedBytes { get; init; }
    public long ReclaimedManagedBytes { get; init; }
    public long? ReclaimedWorkingSetBytes { get; init; }
}

/// <summary>性能与内存面板的数值格式化工具（CultureInvariant，零反射）。</summary>
internal static class DevToolsFormat
{
    public static string Bytes(long? bytes) =>
        bytes is { } b ? Bytes(b) : "N/A";

    public static string Bytes(long bytes)
    {
        long abs = bytes == long.MinValue ? long.MaxValue : Math.Abs(bytes);
        if (abs >= 1024L * 1024 * 1024) return (bytes / (1024.0 * 1024 * 1024)).ToString("0.00", CultureInfo.InvariantCulture) + " GiB";
        if (abs >= 1024L * 1024) return (bytes / (1024.0 * 1024)).ToString("0.00", CultureInfo.InvariantCulture) + " MiB";
        if (abs >= 1024L) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KiB";
        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }

    public static string SignedBytes(long? delta) =>
        delta is { } d ? SignedBytes(d) : "N/A";

    public static string SignedBytes(long delta) =>
        delta > 0 ? "+" + Bytes(delta) : delta == 0 ? "0 B" : Bytes(delta);

    public static string SignedCount(int delta) =>
        delta > 0 ? "+" + delta.ToString(CultureInfo.InvariantCulture) : delta.ToString(CultureInfo.InvariantCulture);

    public static string Rate(double? bytesPerSec)
    {
        if (bytesPerSec is not { } r || double.IsNaN(r) || double.IsInfinity(r)) return "N/A";
        return Bytes((long)Math.Max(0, Math.Round(r))) + "/s";
    }

    public static string Ms(double? ms) =>
        ms is { } v && !double.IsNaN(v) && !double.IsInfinity(v)
            ? v.ToString("0.00", CultureInfo.InvariantCulture) + " ms"
            : "N/A";

    public static string Fps(double? fps) =>
        fps is { } v && !double.IsNaN(v) && !double.IsInfinity(v)
            ? v.ToString("0.0", CultureInfo.InvariantCulture)
            : "—";

    public static string Percent(double? pct) =>
        pct is { } v && !double.IsNaN(v) && !double.IsInfinity(v)
            ? v.ToString("0.0", CultureInfo.InvariantCulture) + "%"
            : "N/A";
}
