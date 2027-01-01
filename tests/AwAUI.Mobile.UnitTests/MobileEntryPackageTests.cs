using System.Xml.Linq;
using AwAUI.Android;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.UI;

namespace AwAUI.Mobile.UnitTests;

/// <summary>移动端入口包（AwAUI.*.App）：一个包引用即带上运行时、平台与渲染器；鸿蒙构建器的挂载与清理。</summary>
[Collection(nameof(OhosAppBuilderCollection))]
public unsafe class MobileEntryPackageTests
{
    [Theory]
    [InlineData("templates/awaui-ios-app/Info.plist")]
    [InlineData("templates/awaui-cross/src/AwAUICrossApp.iOS/Info.plist")]
    [InlineData("samples/MobileBench/iOS/Info.plist")]
    [InlineData("samples/MobileServices/iOS/Info.plist")]
    public void Ios_apps_allow_the_display_link_to_request_more_than_60_hz(string path)
    {
        var dict = XDocument.Load(Path.Combine(FindRepoRoot(), path)).Root!.Element("dict")!;
        var key = Assert.Single(dict.Elements("key"), k => k.Value == "CADisableMinimumFrameDurationOnPhone");
        Assert.Equal("true", key.ElementsAfterSelf().First().Name.LocalName);
    }

    [Theory]
    [InlineData("src/Mobile/AwAUI.iOS.App/AwAUI.iOS.App.csproj", "net10.0-ios", "AwAUI.iOS", "AwAUI.Rhi.Metal")]
    [InlineData("src/Mobile/AwAUI.Android.App/AwAUI.Android.App.csproj", "net10.0-android", "AwAUI.Android", "AwAUI.Rhi.Gles", "AwAUI.Rhi.Vulkan")]
    [InlineData("src/Mobile/AwAUI.HarmonyOS.App/AwAUI.HarmonyOS.App.csproj", "net10.0", "AwAUI.HarmonyOS", "AwAUI.Rhi.Gles")]
    public void Entry_package_flows_the_runtime_platform_and_renderer_to_the_app(string relCsproj, string expectedTfm, string platform, params string[] renderers)
    {
        var doc = XDocument.Load(Path.Combine(FindRepoRoot(), relCsproj));
        Assert.Equal(expectedTfm, doc.Descendants("TargetFramework").Single().Value.Trim());

        var refs = doc.Descendants("ProjectReference").ToArray();
        var names = refs.Select(r => Path.GetFileNameWithoutExtension(r.Attribute("Include")!.Value.Replace('\\', '/'))).OrderBy(n => n, StringComparer.Ordinal);
        Assert.Equal(new[] { "AwAUI", platform }.Concat(renderers).OrderBy(n => n, StringComparer.Ordinal), names);
        // 应用只引用入口包：所有引用都必须作为依赖传给应用
        Assert.All(refs, r => Assert.Equal("none", r.Attribute("PrivateAssets")?.Value));
        Assert.Empty(doc.Descendants("PackageReference"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("gles")]
    [InlineData("unknown")]
    public void Android_keeps_gles_by_default(string? environment)
    {
        Assert.Equal(AndroidRendererKind.Gles, AndroidRendererSelection.Select(false, false, environment));
    }

    [Fact]
    public void Android_accepts_vulkan_from_the_builder_or_environment()
    {
        Assert.Equal(AndroidRendererKind.Vulkan, AndroidRendererSelection.Select(false, true, null));
        Assert.Equal(AndroidRendererKind.Vulkan, AndroidRendererSelection.Select(false, false, " VuLkAn "));
    }

    [Fact]
    public void Android_forced_software_takes_precedence_over_vulkan()
    {
        Assert.Equal(AndroidRendererKind.Software, AndroidRendererSelection.Select(true, true, "vulkan"));
        Assert.Equal(AndroidRendererKind.Software, AndroidRendererSelection.Select(false, true, " SOFTWARE "));
    }

    [Fact]
    public void Harmony_init_mounts_the_view_with_a_ready_context_and_shutdown_cleans_up()
    {
        AppHostContext? seen = null;
        var hostCalls = new List<string>();
        try
        {
            int result = OhosAppBuilder.Create()
                .UseSoftwareRenderer()
                .ConfigureHost(_ => hostCalls.Add("host"))
                .Init(1080, 2340, 3.0, (OhosHostCallbacks*)null, context =>
                {
                    seen = context;
                    return new ProbeRoot();
                });

            Assert.True(result == 0, OhosAppBuilder.LastInitError?.ToString());
            Assert.Null(OhosAppBuilder.LastInitError);
            Assert.NotNull(seen);
            var platform = Assert.IsType<OhosPlatform>(seen!.Platform);
            Assert.Same(platform, OhosNativeHost.CurrentPlatform);
            Assert.NotNull(seen.TextEngine);
            Assert.Equal(new[] { "host" }, hostCalls);
            Assert.NotNull(Application.Current);
        }
        finally
        {
            OhosAppBuilder.Shutdown();
        }

        Assert.Null(OhosNativeHost.CurrentPlatform);
        Assert.Null(Application.Current);
    }

    [Fact]
    public void Harmony_init_again_ends_the_previous_run_first()
    {
        try
        {
            Assert.Equal(0, OhosAppBuilder.Create().UseSoftwareRenderer().Init<ProbeRoot>(800, 600, 2.0, (OhosHostCallbacks*)null));
            var first = OhosNativeHost.CurrentPlatform;
            var firstApp = Application.Current;

            // 宿主重建 Surface 时会再次调用初始化函数：不能因为上一个 Application 仍在运行而失败
            Assert.Equal(0, OhosAppBuilder.Create().UseSoftwareRenderer().Init<ProbeRoot>(800, 600, 2.0, (OhosHostCallbacks*)null));
            Assert.NotNull(first);
            Assert.NotSame(first, OhosNativeHost.CurrentPlatform);
            Assert.NotSame(firstApp, Application.Current);
        }
        finally
        {
            OhosAppBuilder.Shutdown();
        }
    }

    [Fact]
    public void Harmony_init_failure_returns_minus_one_reports_the_error_and_leaves_nothing_attached()
    {
        var boom = new InvalidOperationException("boom");
        int result = OhosAppBuilder.Create().UseSoftwareRenderer().Init(800, 600, 2.0, (OhosHostCallbacks*)null, _ => throw boom);

        Assert.Equal(-1, result);
        Assert.Same(boom, OhosAppBuilder.LastInitError);
        Assert.Null(OhosNativeHost.CurrentPlatform);
        Assert.Null(Application.Current);

        // 失败后仍可再次初始化
        try
        {
            Assert.Equal(0, OhosAppBuilder.Create().UseSoftwareRenderer().Init<ProbeRoot>(800, 600, 2.0, (OhosHostCallbacks*)null));
            Assert.Null(OhosAppBuilder.LastInitError);
        }
        finally
        {
            OhosAppBuilder.Shutdown();
        }
    }

    sealed class ProbeRoot : Component
    {
        protected override Node Build() => new Div();
    }

    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AwAUI.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

[CollectionDefinition(nameof(OhosAppBuilderCollection), DisableParallelization = true)]
public sealed class OhosAppBuilderCollection;
