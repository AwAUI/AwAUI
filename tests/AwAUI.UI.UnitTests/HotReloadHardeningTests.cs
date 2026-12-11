using System;
using AwAUI.Svg;
using AwAUI.UI.HotReload;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 热重载加固测试：null 类型列表刷新、SVG 缓存、功能开关与元数据更新诊断。
/// 与 <see cref="HotReloadTests"/> 同属串行集合，避免进程级功能开关互相干扰。
/// </summary>
[Collection(nameof(HotReloadSerialCollection))]
public sealed class HotReloadHardeningTests
{
    [AwAuiHotReloadStyles]
    static class NullUpdateStyleProbe
    {
        public static int RegisterCount;

        public static void Register() => RegisterCount++;
    }

    const string Svg10 =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><rect width=\"10\" height=\"10\" fill=\"red\"/></svg>";

    [Fact]
    public void Null_updated_types_refreshes_registered_style_types()
    {
        NullUpdateStyleProbe.RegisterCount = 0;

        AwAuiMetadataUpdateHandler.RefreshGeneratedStyleRegistrations(new[] { typeof(NullUpdateStyleProbe) });
        Assert.Equal(1, NullUpdateStyleProbe.RegisterCount);

        // dotnet watch / 部分 EnC 宿主用 null 表示“所有类型”
        AwAuiMetadataUpdateHandler.RefreshGeneratedStyleRegistrations(null);
        Assert.Equal(2, NullUpdateStyleProbe.RegisterCount);
    }

    [Fact]
    public void ClearCache_clears_svg_document_cache()
    {
        SvgDocumentCache.Clear();
        int calls = 0;
        Func<string, SvgDocument> factory = xml =>
        {
            calls++;
            return SvgDocument.Parse(xml);
        };

        var first = SvgDocumentCache.GetOrParse(Svg10, factory);
        var second = SvgDocumentCache.GetOrParse(Svg10, factory);
        Assert.Same(first, second);
        Assert.Equal(1, calls);
        Assert.Equal(1, SvgDocumentCache.Count);

        AwAuiMetadataUpdateHandler.ClearCache(null);
        Assert.Equal(0, SvgDocumentCache.Count);

        var third = SvgDocumentCache.GetOrParse(Svg10, factory);
        Assert.Equal(2, calls);
        Assert.NotSame(first, third);
    }

    [Fact]
    public void Svg_document_cache_is_bounded()
    {
        int originalCapacity = SvgDocumentCache.Capacity;
        try
        {
            SvgDocumentCache.Clear();
            SvgDocumentCache.Capacity = 2;

            for (int i = 0; i < 5; i++)
            {
                SvgDocumentCache.GetOrParse(
                    $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{i + 1}\" height=\"1\"/>");
            }

            Assert.Equal(2, SvgDocumentCache.Count);
        }
        finally
        {
            SvgDocumentCache.Clear();
            SvgDocumentCache.Capacity = originalCapacity;
        }
    }

    [Fact]
    public void IsEnabled_is_false_in_a_normal_test_process()
    {
        // 显式固定 AppContext 开关，确保测试不依赖 DOTNET_MODIFIABLE_ASSEMBLIES 等环境变量。
        using var _ = new HotReloadSwitchScope(false);
        Assert.False(HotReloadFeature.IsEnabled);
    }

    [Fact]
    public void Metadata_update_diagnostics_track_count_and_timestamp()
    {
        long countBefore = HotReloadManager.MetadataUpdateCount;
        var timeBefore = HotReloadManager.LastMetadataUpdateUtc;

        HotReloadManager.NotifyMetadataUpdated(Array.Empty<Type>());
        HotReloadManager.NotifyMetadataUpdated(null);

        Assert.Equal(countBefore + 2, HotReloadManager.MetadataUpdateCount);

        var last = HotReloadManager.LastMetadataUpdateUtc;
        Assert.NotNull(last);
        Assert.True(last!.Value >= (timeBefore ?? DateTime.MinValue));
        Assert.True(last.Value <= DateTime.UtcNow);
    }
}

/// <summary>
/// 在测试作用域内临时把 <c>AwAUI.UI.HotReload.Enabled</c> AppContext 开关设为指定值；
/// 释放后恢复为关闭（普通进程的默认值）。共享串行集合保证不会与其它测试交叠。
/// </summary>
internal sealed class HotReloadSwitchScope : IDisposable
{
    public HotReloadSwitchScope(bool enabled) =>
        AppContext.SetSwitch(HotReloadFeature.SwitchName, enabled);

    public void Dispose() =>
        AppContext.SetSwitch(HotReloadFeature.SwitchName, false);
}
