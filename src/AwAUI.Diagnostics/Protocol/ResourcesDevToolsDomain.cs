using System;
using System.Collections.Generic;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;

namespace AwAUI.Diagnostics.Protocol;

/// <summary>
/// Resources 域（design/20 <c>Resources</c>）：图片、字体、图集、进程与 GC 内存统计，以及内存快照 Diff / 强制 GC。
/// 数据源是 <see cref="DevToolsTarget.Resources"/>。
/// </summary>
/// <remarks>
/// <para><b>方法</b>（都需要 enable，在目标的 UI 线程上执行）：</para>
/// <list type="bullet">
/// <item><c>getImages() → { images: { id, source, size, decodedBytes, usedBy }[] }</c>。</item>
/// <item><c>getFonts() → { fonts: { family, face, source, loadedTables }[] }</c>。</item>
/// <item><c>getAtlas({ kind: "glyph" | "color" | "mask", page }) → { blobId, usage }</c>：图集页的 PNG 与占用率。
/// 运行时没有暴露对应图集（当前 UI 运行时没有）时返回 -32004。</item>
/// <item><c>getMemory() → { managedBytes, textureBytes, displayListBytes, workingSetBytes, privateMemoryBytes, gcHeapSizeBytes, gc, allocatedBytes, allocationRateBytesPerSec, liveObjects, breakdown }</c>：不可得的字段为 JSON null。</item>
/// <item><c>takeMemorySnapshot({ label? }) → { snapshot, trend }</c>：捕获轻量级内存/存活对象快照并分析多快照泄漏趋势。</item>
/// <item><c>listMemorySnapshots() → { snapshots, trend }</c>：列出当前目标已捕获的快照与趋势。</item>
/// <item><c>diffMemorySnapshots({ baselineId, currentId }) → { diff }</c>：对比两次快照的增量并标出潜在泄漏项。</item>
/// <item><c>clearMemorySnapshots() → { cleared }</c>：清空当前目标的已捕获快照。</item>
/// <item><c>forceGc() → { before, after, reclaimedManagedBytes, reclaimedWorkingSetBytes }</c>：触发完整 GC 并返回前后对比。</item>
/// </list>
/// <para>不可得的数据（图片来源与引用元素、字体 face / 来源 / 已加载表、纹理内存、字形图集、Wasm 下的 WorkingSet）如实省略或写成 null，不猜测。</para>
/// </remarks>
public sealed class ResourcesDevToolsDomain : DevToolsDomain
{
    /// <summary>每个目标最多保留的内存快照数量（超出时丢弃最旧的）。</summary>
    public const int MaxSnapshotsPerTarget = 32;

    readonly object _gate = new();
    readonly Dictionary<DevToolsTarget, TargetSnapshotStore> _stores = new();

    internal ResourcesDevToolsDomain() : base("Resources", DiagnosticCategory.Resources) { }

    sealed class TargetSnapshotStore
    {
        public readonly List<MemorySnapshot> Snapshots = new();
        public long NextId = 1;
    }

    protected override void RegisterMethods(DevToolsMethodTable methods)
    {
        InspectionProtocol.Add(methods, "getImages", GetImages, requiresEnable: true);
        InspectionProtocol.Add(methods, "getFonts", GetFonts, requiresEnable: true);
        InspectionProtocol.Add(methods, "getAtlas", GetAtlas, requiresEnable: true);
        InspectionProtocol.Add(methods, "getMemory", GetMemory, requiresEnable: true);
        InspectionProtocol.Add(methods, "takeMemorySnapshot", TakeMemorySnapshot, requiresEnable: true);
        InspectionProtocol.Add(methods, "listMemorySnapshots", ListMemorySnapshots, requiresEnable: true);
        InspectionProtocol.Add(methods, "diffMemorySnapshots", DiffMemorySnapshots, requiresEnable: true);
        InspectionProtocol.Add(methods, "clearMemorySnapshots", ClearMemorySnapshots, requiresEnable: true);
        InspectionProtocol.Add(methods, "forceGc", ForceGc, requiresEnable: true);
    }

    static JsonValue? GetImages(DevToolsCallContext ctx)
    {
        var resources = InspectionProtocol.RequireResources(ctx);
        var images = new JsonArray();
        foreach (var image in resources.GetImages())
        {
            images.Add(new JsonObject
            {
                ["id"] = image.Id,
                ["source"] = image.Source,
                ["size"] = new JsonObject
                {
                    ["width"] = InspectionProtocol.Number(image.Size.Width),
                    ["height"] = InspectionProtocol.Number(image.Size.Height),
                },
                ["decodedBytes"] = image.DecodedBytes,
                ["usedBy"] = NodeIdsJson(image.UsedBy),
            });
        }
        return new JsonObject { ["images"] = images };
    }

    static JsonValue? GetFonts(DevToolsCallContext ctx)
    {
        var resources = InspectionProtocol.RequireResources(ctx);
        var fonts = new JsonArray();
        foreach (var font in resources.GetFonts())
        {
            fonts.Add(new JsonObject
            {
                ["family"] = font.Family,
                ["face"] = font.Face,
                ["source"] = font.Source,
                ["loadedTables"] = InspectionProtocol.StringArray(font.LoadedTables),
            });
        }
        return new JsonObject { ["fonts"] = fonts };
    }

    static JsonValue? GetAtlas(DevToolsCallContext ctx)
    {
        var resources = InspectionProtocol.RequireResources(ctx);
        string kind = ctx.GetString("kind");
        if (kind is not ("glyph" or "color" or "mask"))
            throw DevToolsProtocolException.InvalidParams(
                "Parameter 'kind' must be \"glyph\", \"color\" or \"mask\".", new JsonObject { ["parameter"] = "kind" });
        long page = ctx.GetInt64("page");
        if (page < 0 || page > int.MaxValue)
            throw DevToolsProtocolException.InvalidParams("Parameter 'page' must be a non-negative integer.", new JsonObject { ["parameter"] = "page" });
        var atlas = resources.GetAtlas(kind, (int)page);
        return new JsonObject
        {
            ["blobId"] = ctx.AttachBlob(atlas.Png, "image/png"),
            ["usage"] = double.IsNaN(atlas.Usage) || double.IsInfinity(atlas.Usage) ? 0 : atlas.Usage,
        };
    }

    static JsonValue? GetMemory(DevToolsCallContext ctx)
    {
        var resources = InspectionProtocol.RequireResources(ctx);
        return MemoryJson(resources.GetMemory());
    }

    static JsonValue? TakeMemorySnapshot(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Resources;
        var target = InspectionProtocol.RequireTarget(ctx);
        var resources = InspectionProtocol.RequireResources(ctx);
        string? label = null;
        if (ctx.Params["label"] is { IsNull: false }) label = ctx.GetString("label");

        long id;
        lock (domain._gate)
        {
            var store = domain.GetStoreLocked(target);
            id = store.NextId++;
        }

        var snapshot = resources.TakeMemorySnapshot(id, label);
        MemorySnapshot[] all;
        lock (domain._gate)
        {
            var store = domain.GetStoreLocked(target);
            store.Snapshots.Add(snapshot);
            while (store.Snapshots.Count > MaxSnapshotsPerTarget)
                store.Snapshots.RemoveAt(0);
            all = store.Snapshots.ToArray();
        }

        var trend = MemorySnapshotComparer.AnalyzeTrend(all);
        return new JsonObject
        {
            ["snapshot"] = SnapshotJson(snapshot),
            ["trend"] = TrendJson(trend),
        };
    }

    static JsonValue? ListMemorySnapshots(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Resources;
        var target = InspectionProtocol.RequireTarget(ctx);
        _ = InspectionProtocol.RequireResources(ctx);
        MemorySnapshot[] all;
        lock (domain._gate)
        {
            all = domain._stores.TryGetValue(target, out var store)
                ? store.Snapshots.ToArray()
                : Array.Empty<MemorySnapshot>();
        }
        var arr = new JsonArray();
        foreach (var s in all) arr.Add(SnapshotJson(s));
        return new JsonObject
        {
            ["snapshots"] = arr,
            ["trend"] = TrendJson(MemorySnapshotComparer.AnalyzeTrend(all)),
        };
    }

    static JsonValue? DiffMemorySnapshots(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Resources;
        var target = InspectionProtocol.RequireTarget(ctx);
        _ = InspectionProtocol.RequireResources(ctx);
        long baselineId = ctx.GetInt64("baselineId");
        long currentId = ctx.GetInt64("currentId");
        if (baselineId <= 0)
            throw DevToolsProtocolException.InvalidParams("Parameter 'baselineId' must be a positive integer.", new JsonObject { ["parameter"] = "baselineId" });
        if (currentId <= 0)
            throw DevToolsProtocolException.InvalidParams("Parameter 'currentId' must be a positive integer.", new JsonObject { ["parameter"] = "currentId" });

        MemorySnapshot? baseline = null;
        MemorySnapshot? current = null;
        lock (domain._gate)
        {
            if (domain._stores.TryGetValue(target, out var store))
            {
                foreach (var s in store.Snapshots)
                {
                    if (s.Id == baselineId) baseline = s;
                    if (s.Id == currentId) current = s;
                }
            }
        }
        if (baseline is null)
            throw DevToolsProtocolException.InvalidParams($"Memory snapshot #{baselineId} not found.", new JsonObject { ["parameter"] = "baselineId" });
        if (current is null)
            throw DevToolsProtocolException.InvalidParams($"Memory snapshot #{currentId} not found.", new JsonObject { ["parameter"] = "currentId" });

        var diff = MemorySnapshotComparer.Compare(baseline, current);
        return new JsonObject { ["diff"] = DiffJson(diff) };
    }

    static JsonValue? ClearMemorySnapshots(DevToolsCallContext ctx)
    {
        var domain = ctx.Session.Agent.Resources;
        var target = InspectionProtocol.RequireTarget(ctx);
        _ = InspectionProtocol.RequireResources(ctx);
        int cleared = 0;
        lock (domain._gate)
        {
            if (domain._stores.TryGetValue(target, out var store))
            {
                cleared = store.Snapshots.Count;
                store.Snapshots.Clear();
            }
        }
        return new JsonObject { ["cleared"] = cleared };
    }

    static JsonValue? ForceGc(DevToolsCallContext ctx)
    {
        var resources = InspectionProtocol.RequireResources(ctx);
        var result = resources.ForceGc();
        return new JsonObject
        {
            ["before"] = MemoryJson(result.Before),
            ["after"] = MemoryJson(result.After),
            ["reclaimedManagedBytes"] = result.ReclaimedManagedBytes,
            ["reclaimedWorkingSetBytes"] = InspectionProtocol.NullableLong(result.ReclaimedWorkingSetBytes),
        };
    }

    TargetSnapshotStore GetStoreLocked(DevToolsTarget target)
    {
        if (!_stores.TryGetValue(target, out var store)) _stores[target] = store = new TargetSnapshotStore();
        return store;
    }

    internal void ForgetTarget(DevToolsTarget target)
    {
        lock (_gate) _stores.Remove(target);
    }

    static JsonObject MemoryJson(ResourceMemoryInfo memory)
    {
        var breakdown = new JsonObject();
        foreach (KeyValuePair<string, long> kv in memory.Breakdown)
            breakdown[kv.Key] = kv.Value;
        return new JsonObject
        {
            ["managedBytes"] = memory.ManagedBytes,
            ["textureBytes"] = InspectionProtocol.NullableLong(memory.TextureBytes),
            ["displayListBytes"] = memory.DisplayListBytes,
            ["workingSetBytes"] = InspectionProtocol.NullableLong(memory.WorkingSetBytes),
            ["privateMemoryBytes"] = InspectionProtocol.NullableLong(memory.PrivateMemoryBytes),
            ["gcHeapSizeBytes"] = InspectionProtocol.NullableLong(memory.GcHeapSizeBytes),
            ["gc"] = new JsonObject
            {
                ["gen0"] = InspectionProtocol.NullableInt(memory.Gen0Collections),
                ["gen1"] = InspectionProtocol.NullableInt(memory.Gen1Collections),
                ["gen2"] = InspectionProtocol.NullableInt(memory.Gen2Collections),
            },
            ["allocatedBytes"] = InspectionProtocol.NullableLong(memory.AllocatedBytes),
            ["allocationRateBytesPerSec"] = InspectionProtocol.NullableDouble(memory.AllocationRateBytesPerSec),
            ["liveObjects"] = new JsonObject
            {
                ["elements"] = InspectionProtocol.NullableInt(memory.ElementCount),
                ["components"] = InspectionProtocol.NullableInt(memory.ComponentCount),
                ["bitmaps"] = InspectionProtocol.NullableInt(memory.BitmapCount),
                ["bitmapDecodedBytes"] = InspectionProtocol.NullableLong(memory.BitmapDecodedBytes),
                ["retainedImages"] = InspectionProtocol.NullableInt(memory.RetainedImageCount),
                ["retainedImageBytes"] = InspectionProtocol.NullableLong(memory.RetainedImageBytes),
            },
            ["breakdown"] = breakdown,
        };
    }

    static JsonObject SnapshotJson(MemorySnapshot s)
    {
        var tags = new JsonObject();
        foreach (var kv in s.ElementTagCounts) tags[kv.Key] = kv.Value;
        var comps = new JsonObject();
        foreach (var kv in s.ComponentTypeCounts) comps[kv.Key] = kv.Value;
        return new JsonObject
        {
            ["id"] = s.Id,
            ["label"] = s.Label,
            ["timestamp"] = s.Timestamp,
            ["managedBytes"] = s.ManagedBytes,
            ["workingSetBytes"] = InspectionProtocol.NullableLong(s.WorkingSetBytes),
            ["displayListBytes"] = s.DisplayListBytes,
            ["textureBytes"] = InspectionProtocol.NullableLong(s.TextureBytes),
            ["gc"] = new JsonObject
            {
                ["gen0"] = InspectionProtocol.NullableInt(s.Gen0Collections),
                ["gen1"] = InspectionProtocol.NullableInt(s.Gen1Collections),
                ["gen2"] = InspectionProtocol.NullableInt(s.Gen2Collections),
            },
            ["allocatedBytes"] = InspectionProtocol.NullableLong(s.AllocatedBytes),
            ["allocationRateBytesPerSec"] = InspectionProtocol.NullableDouble(s.AllocationRateBytesPerSec),
            ["elements"] = s.ElementCount,
            ["components"] = s.ComponentCount,
            ["bitmaps"] = s.BitmapCount,
            ["bitmapDecodedBytes"] = s.BitmapDecodedBytes,
            ["retainedImages"] = s.RetainedImageCount,
            ["retainedImageBytes"] = s.RetainedImageBytes,
            ["elementTagCounts"] = tags,
            ["componentTypeCounts"] = comps,
        };
    }

    static JsonObject DiffJson(MemorySnapshotDiff d) => new()
    {
        ["baselineId"] = d.BaselineId,
        ["currentId"] = d.CurrentId,
        ["baselineLabel"] = d.BaselineLabel,
        ["currentLabel"] = d.CurrentLabel,
        ["elapsedMs"] = d.ElapsedMs,
        ["managedBytesDelta"] = d.ManagedBytesDelta,
        ["workingSetBytesDelta"] = InspectionProtocol.NullableLong(d.WorkingSetBytesDelta),
        ["displayListBytesDelta"] = d.DisplayListBytesDelta,
        ["elementsDelta"] = d.ElementCountDelta,
        ["componentsDelta"] = d.ComponentCountDelta,
        ["bitmapsDelta"] = d.BitmapCountDelta,
        ["bitmapDecodedBytesDelta"] = d.BitmapDecodedBytesDelta,
        ["retainedImagesDelta"] = d.RetainedImageCountDelta,
        ["retainedImageBytesDelta"] = d.RetainedImageBytesDelta,
        ["gcDelta"] = new JsonObject
        {
            ["gen0"] = InspectionProtocol.NullableInt(d.Gen0Delta),
            ["gen1"] = InspectionProtocol.NullableInt(d.Gen1Delta),
            ["gen2"] = InspectionProtocol.NullableInt(d.Gen2Delta),
        },
        ["allocatedBytesDelta"] = InspectionProtocol.NullableLong(d.AllocatedBytesDelta),
        ["elementTagDeltas"] = CountDeltasJson(d.ElementTagDeltas),
        ["componentTypeDeltas"] = CountDeltasJson(d.ComponentTypeDeltas),
        ["hasSuspectedLeak"] = d.HasSuspectedLeak,
        ["suspects"] = SuspectsJson(d.Suspects),
    };

    static JsonObject TrendJson(MemoryTrendAnalysis trend) => new()
    {
        ["snapshotCount"] = trend.SnapshotCount,
        ["suspected"] = trend.Suspected,
        ["suspects"] = SuspectsJson(trend.Suspects),
    };

    static JsonArray CountDeltasJson(IReadOnlyList<CountDelta> deltas)
    {
        var arr = new JsonArray();
        foreach (var d in deltas)
        {
            arr.Add(new JsonObject
            {
                ["name"] = d.Name,
                ["baseline"] = d.BaselineCount,
                ["current"] = d.CurrentCount,
                ["delta"] = d.Delta,
            });
        }
        return arr;
    }

    static JsonArray SuspectsJson(IReadOnlyList<MemoryLeakSuspect> suspects)
    {
        var arr = new JsonArray();
        foreach (var s in suspects)
        {
            arr.Add(new JsonObject
            {
                ["category"] = s.Category,
                ["severity"] = s.Severity,
                ["delta"] = s.Delta,
                ["message"] = s.Message,
            });
        }
        return arr;
    }

    static JsonArray NodeIdsJson(IReadOnlyList<long> ids)
    {
        var a = new JsonArray();
        if (ids != null)
            foreach (var id in ids) a.Add(id);
        return a;
    }
}
