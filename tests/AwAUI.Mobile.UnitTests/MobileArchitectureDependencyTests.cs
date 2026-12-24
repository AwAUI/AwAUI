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

        // 只有 iOS 的 Emoji 回退依赖 UnicodeData。也要检查漏引：常规 CI 不编译 iOS 后端。
        var expectedRefs = expectedTfm == "net10.0-ios"
            ? AllowedMobileReferences.Append("AwAUI.Unicode")
            : AllowedMobileReferences;
        Assert.Equal(expectedRefs.Order(StringComparer.Ordinal), projectRefs.Order(StringComparer.Ordinal));

        var packageRefs = doc.Descendants("PackageReference").ToArray();
        Assert.Empty(packageRefs);

        string rawText = File.ReadAllText(fullPath);
        Assert.DoesNotContain("/samples/", rawText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\\samples\\", rawText, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// iOS 根视图同时承担文本输入与全部控件的触摸。UITextInteraction 会带来 UIKit 的文本手势，单击被识别后
    /// 取消视图的原始触摸，所有按钮都不再触发点击；自己添加的识别器也必须只旁听。
    /// </summary>
    [Fact]
    public void Ios_root_view_does_not_let_uikit_gestures_take_over_touches()
    {
        string dir = Path.Combine(FindRepoRoot(), "src", "Mobile", "AwAUI.iOS");
        foreach (var file in Directory.EnumerateFiles(dir, "*.cs"))
        {
            string code = string.Join('\n', File.ReadLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            Assert.False(code.Contains("UITextInteraction", StringComparison.Ordinal), $"{Path.GetFileName(file)} must not attach UITextInteraction");
        }

        string window = File.ReadAllText(Path.Combine(dir, "IosWindow.cs"));
        Assert.Contains("recognizer.CancelsTouchesInView = false;", window, StringComparison.Ordinal);
        Assert.Contains("recognizer.DelaysTouchesBegan = false;", window, StringComparison.Ordinal);
        Assert.Contains("recognizer.DelaysTouchesEnded = false;", window, StringComparison.Ordinal);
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
