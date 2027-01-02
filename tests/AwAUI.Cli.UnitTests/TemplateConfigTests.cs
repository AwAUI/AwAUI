using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class TemplateConfigTests
{
    public static IEnumerable<object[]> Templates => new[]
    {
        new object[] { "awaui-app", "AwAUIApp", "awaui-app" },
        new object[] { "awaui-arc", "AwAUIArcApp", "awaui-arc" },
        new object[] { "awaui-browser-app", "AwAUIBrowserApp", "awaui-browser-app" },
        new object[] { "awaui-netwasm-app", "AwAUINetWasmApp", "awaui-netwasm-app" },
        new object[] { "awaui-ios-app", "AwAUIIosApp", "awaui-ios-app" },
        new object[] { "awaui-android-app", "AwAUIAndroidApp", "awaui-android-app" },
        new object[] { "awaui-harmony-app", "AwAUIHarmonyApp", "awaui-harmony-app" },
    };

    [Theory]
    [MemberData(nameof(Templates))]
    public void Template_config_is_valid_and_has_the_required_fields(string directoryName, string sourceName, string shortName)
    {
        string path = Path.Combine(TestRepository.TemplatesRoot, directoryName, ".template.config", "template.json");
        Assert.True(File.Exists(path), "missing " + path);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);

        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("identity").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("name").GetString()));
        Assert.Equal(sourceName, root.GetProperty("sourceName").GetString());
        Assert.Contains(shortName, ReadShortNames(root));

        JsonElement tags = root.GetProperty("tags");
        Assert.Equal(JsonValueKind.Object, tags.ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(tags.GetProperty("language").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(tags.GetProperty("type").GetString()));
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void Cli_catalog_reads_the_same_metadata(string directoryName, string sourceName, string shortName)
    {
        IReadOnlyList<ProjectTemplate> templates = TemplateCatalog.Load(TestRepository.TemplatesRoot);
        ProjectTemplate? template = TemplateCatalog.Find(templates, shortName);
        Assert.NotNull(template);
        Assert.Equal(sourceName, template!.SourceName);
        Assert.Equal(directoryName, Path.GetFileName(template.DirectoryPath));
        Assert.Contains(shortName, template.ShortNames);
    }

    [Fact]
    public void Short_names_and_identities_are_unique()
    {
        var shortNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var identities = new HashSet<string>(StringComparer.Ordinal);
        bool foundAny = false;

        foreach (string directory in Directory.EnumerateDirectories(TestRepository.TemplatesRoot))
        {
            string config = Path.Combine(directory, ".template.config", "template.json");
            if (!File.Exists(config)) continue;
            foundAny = true;

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(config));
            JsonElement root = document.RootElement;
            foreach (string shortName in ReadShortNames(root))
                Assert.True(shortNames.Add(shortName), "duplicate shortName: " + shortName);
            Assert.True(identities.Add(root.GetProperty("identity").GetString()!), "duplicate identity");
        }

        Assert.True(foundAny, "templates/ 下没有找到模板");
        Assert.Contains("awaui-app", shortNames);
        Assert.Contains("awaui-arc", shortNames);
        Assert.Contains("awaui-arc-app", shortNames);
        Assert.Contains("awaui-browser-app", shortNames);
        Assert.Contains("awaui-netwasm-app", shortNames);
        Assert.Contains("awaui-netwasm", shortNames);
        Assert.Contains("awaui-ios-app", shortNames);
        Assert.Contains("awaui-ios", shortNames);
        Assert.Contains("awaui-android-app", shortNames);
        Assert.Contains("awaui-android", shortNames);
        Assert.Contains("awaui-harmony-app", shortNames);
        Assert.Contains("awaui-harmony", shortNames);
        Assert.Contains("awaui-component", shortNames);
        Assert.Contains("awaui-control", shortNames);
        Assert.Contains("awaui-page", shortNames);
        Assert.Contains("awaui-cscomponent", shortNames);
        Assert.Contains("awaui-cs-component", shortNames);
    }

    public static IEnumerable<object[]> ItemTemplates => new[]
    {
        new object[] { "awaui-component", "NewComponent", "awaui-component", "StatusBadge", "StatusBadge.awaui" },
        new object[] { "awaui-page", "NewPage", "awaui-page", "SettingsPage", "SettingsPage.awaui" },
        new object[] { "awaui-cscomponent", "NewComponent", "awaui-cscomponent", "MetricCard", "MetricCard.cs" },
    };

    [Theory]
    [MemberData(nameof(ItemTemplates))]
    public void Item_template_config_and_generation_work(
        string directoryName,
        string sourceName,
        string shortName,
        string itemName,
        string expectedFileName)
    {
        string path = Path.Combine(TestRepository.TemplatesRoot, directoryName, ".template.config", "template.json");
        Assert.True(File.Exists(path), "missing " + path);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        Assert.Equal("item", root.GetProperty("tags").GetProperty("type").GetString());
        Assert.False(root.GetProperty("preferNameDirectory").GetBoolean());
        Assert.Equal(sourceName, root.GetProperty("sourceName").GetString());

        IReadOnlyList<ProjectTemplate> templates = TemplateCatalog.Load(TestRepository.TemplatesRoot);
        ProjectTemplate? template = TemplateCatalog.Find(templates, shortName);
        Assert.NotNull(template);
        Assert.True(template!.IsItemTemplate);

        using var temp = new TempDirectory();
        var cmd = new NewProjectCommand();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exit = cmd.Execute(
            new NewProjectOptions(
                itemName,
                temp.Path,
                shortName,
                TestRepository.TemplatesRoot,
                force: false,
                parameters: new Dictionary<string, string> { ["namespace"] = "Contoso.Components" }),
            stdout,
            stderr);

        Assert.True(exit == 0, stderr.ToString());
        string generatedPath = Path.Combine(temp.Path, expectedFileName);
        Assert.True(File.Exists(generatedPath), "missing generated item: " + generatedPath);

        string content = File.ReadAllText(generatedPath);
        Assert.Contains(itemName, content);
        Assert.Contains("Contoso.Components", content);
        Assert.DoesNotContain("__AWAUI_NAMESPACE__", content);
    }

    [Theory]
    [InlineData("awaui-arc/Styles/app.css")]
    [InlineData("awaui-app/Styles/app.css")]
    [InlineData("awaui-cross/src/AwAUICrossApp/Styles/app.css")]
    public void Arc_templates_wire_scrollbar_color_and_dark_color_scheme(string relativeCssPath)
    {
        string path = Path.Combine(TestRepository.TemplatesRoot, relativeCssPath);
        Assert.True(File.Exists(path), "missing " + path);
        string css = File.ReadAllText(path);
        Assert.Contains("scrollbar-color: var(--arc-scrollbar-thumb, var(--arc-border-strong)) var(--arc-scrollbar-track, transparent);", css);
        Assert.Contains(":root[data-arc-theme=dark]", css);
        Assert.Contains("color-scheme: dark;", css);
    }

    static List<string> ReadShortNames(JsonElement root)
    {
        var result = new List<string>();
        JsonElement element = root.GetProperty("shortName");
        if (element.ValueKind == JsonValueKind.String)
        {
            result.Add(element.GetString()!);
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                result.Add(item.GetString()!);
        }
        return result;
    }

    [Fact]
    public void Default_template_root_can_be_found_from_the_repository()
    {
        string? root = TemplateCatalog.FindDefaultRoot(AppContext.BaseDirectory, TestRepository.Root);
        Assert.NotNull(root);
        Assert.Equal(Path.GetFullPath(TestRepository.TemplatesRoot), Path.GetFullPath(root!));
    }
}
