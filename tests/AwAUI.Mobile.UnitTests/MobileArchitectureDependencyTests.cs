using System.Xml.Linq;
using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

public class MobileArchitectureDependencyTests
{
    static readonly HashSet<string> AllowedMobileReferences = new(StringComparer.Ordinal)
    {
        "AwAUI.Foundation",
        "AwAUI.Graphics",
        "AwAUI.Platform",
    };

    [Theory]
    [InlineData("src/Mobile/AwAUI.Android/AwAUI.Android.csproj", "net10.0-android")]
    [InlineData("src/Mobile/AwAUI.iOS/AwAUI.iOS.csproj", "net10.0-ios")]
    [InlineData("src/Mobile/AwAUI.HarmonyOS/AwAUI.HarmonyOS.csproj", "net10.0")]
    public void Mobile_projects_obey_layer_dependency_rules_and_target_expected_tfms(string relCsproj, string expectedTfm)
    {
        string root = FindRepoRoot();
        string fullPath = Path.Combine(root, relCsproj);
        Assert.True(File.Exists(fullPath), $"Missing project file: {relCsproj}");

        var doc = XDocument.Load(fullPath);
        string? tfm = doc.Descendants("TargetFramework").Select(e => e.Value.Trim()).FirstOrDefault();
        Assert.Equal(expectedTfm, tfm);

        var projectRefs = doc.Descendants("ProjectReference")
            .Select(e => e.Attribute("Include")?.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => Path.GetFileNameWithoutExtension(v!.Replace('\\', '/')))
            .ToArray();

        Assert.NotEmpty(projectRefs);
        var illegal = projectRefs.Where(r => !AllowedMobileReferences.Contains(r)).ToArray();
        Assert.True(illegal.Length == 0, $"{relCsproj} must only reference Foundation/Graphics/Platform, found: {string.Join(", ", illegal)}");

        var packageRefs = doc.Descendants("PackageReference").ToArray();
        Assert.Empty(packageRefs);

        string rawText = File.ReadAllText(fullPath);
        Assert.DoesNotContain("/samples/", rawText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\\samples\\", rawText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Mobile_surface_and_memory_pressure_contracts_exist()
    {
        Assert.True(typeof(IAndroidWindowSurface).IsInterface);
        Assert.NotNull(typeof(IAndroidWindowSurface).GetProperty(nameof(IAndroidWindowSurface.ANativeWindow)));

        Assert.True(typeof(IOhosWindowSurface).IsInterface);
        Assert.NotNull(typeof(IOhosWindowSurface).GetProperty(nameof(IOhosWindowSurface.OhNativeWindow)));

        Assert.True(typeof(IMetalLayerSurface).IsInterface);
        Assert.NotNull(typeof(IMetalLayerSurface).GetProperty(nameof(IMetalLayerSurface.MetalLayer)));

        Assert.True(typeof(IWindowMemoryPressureEvents).IsInterface);
        Assert.NotNull(typeof(IWindowMemoryPressureEvents).GetMethod(nameof(IWindowMemoryPressureEvents.OnMemoryPressure)));
    }

    [Fact]
    public void HarmonyOS_assembly_obeys_runtime_dependency_and_extension_point_rules()
    {
        var asm = typeof(AwAUI.HarmonyOS.OhosPlatform).Assembly;
        var awauiRefs = asm.GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => n.StartsWith("AwAUI", StringComparison.Ordinal))
            .ToArray();
        var illegal = awauiRefs.Where(r => !AllowedMobileReferences.Contains(r)).ToArray();
        Assert.Empty(illegal);

        var thirdParty = asm.GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => !n.StartsWith("AwAUI", StringComparison.Ordinal)
                && !n.StartsWith("System", StringComparison.Ordinal)
                && n != "netstandard" && n != "mscorlib")
            .ToArray();
        Assert.Empty(thirdParty);

        // design/11：扩展点必须是抽象类而非公开接口
        var publicInterfaces = asm.GetExportedTypes().Where(t => t.IsInterface).Select(t => t.FullName).ToArray();
        Assert.Empty(publicInterfaces);
    }

    static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AwAUI.slnx")))
                return dir.FullName;
        }
        throw new DirectoryNotFoundException("Repository root (AwAUI.slnx) not found above " + AppContext.BaseDirectory);
    }
}
