using System.Runtime.CompilerServices;
using System.Text.Json;
using AwAUI.Css.Animation;
using AwAUI.Css.Introspection;
using AwAUI.Css.Values;
using AwAUI.Tools.CssPropertyGen;

namespace AwAUI.Css.UnitTests;

/// <summary>属性清单（Properties.json）与生成代码的一致性。</summary>
public class PropertyManifestTests
{
    static string RepoRoot([CallerFilePath] string path = "")
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(path)! })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "global.json"))) dir = dir.Parent;
            if (dir != null) return dir.FullName;
        }
        throw new InvalidOperationException("找不到仓库根目录");
    }

    [Fact]
    public void Generated_files_are_up_to_date()
    {
        var root = RepoRoot();
        var css = Path.Combine(root, "src", "AwAUI.Css");
        var files = PropertyCodeGenerator.Generate(File.ReadAllText(Path.Combine(css, "Properties.json")));
        Assert.NotEmpty(files);
        foreach (var kv in files)
        {
            var path = Path.Combine(css, "Generated", kv.Key);
            Assert.True(File.Exists(path), $"缺少生成文件 {path}；请运行 dotnet run --project src/tools/CssPropertyGen");
            var actual = File.ReadAllText(path).Replace("\r\n", "\n");
            Assert.True(actual == kv.Value, $"{kv.Key} 已过期；请运行 dotnet run --project src/tools/CssPropertyGen");
        }
        // 没有残留的旧生成文件
        foreach (var f in Directory.GetFiles(Path.Combine(css, "Generated"), "*.g.cs"))
            Assert.True(files.ContainsKey(Path.GetFileName(f)), $"多余的生成文件 {f}");
    }

    [Fact]
    public void Generated_animation_accessors_and_copy_cover_every_stored_longhand()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src", "AwAUI.Css", "Properties.json")));
        var source = Cascade.CascadeTestHelper.One("x { display: flex; color: blue; width: 15%; height: 4px; border: 1px solid red; border-radius: 5px; opacity: .4; transform: translateX(3px); font-size: 19px; animation-name: foo; transition-duration: 1s }", new El("x"));
        var target = new StyleBuilder();
        target.ResetGroupsFrom(ComputedStyle.Initial);
        var read = new StyleBuilder();
        read.ResetGroupsFrom(ComputedStyle.Initial);
        foreach (var entry in manifest.RootElement.GetProperty("longhands").EnumerateArray())
        {
            Assert.True(CssProperties.TryGet(entry.GetProperty("name").GetString()!, out var property));
            var id = property.Id;
            if (entry.TryGetProperty("computed", out var computed) && !computed.GetBoolean())
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => AnimationDispatch.GetAnimatedValue(source, id));
                Assert.Throws<ArgumentOutOfRangeException>(() => AnimationDispatch.ValueEquals(source, source, id));
                continue;
            }
            var value = AnimationDispatch.GetAnimatedValue(source, id);
            AnimationDispatch.SetAnimatedValue(target, id, in value);
            read.CopyFrom(id, source);
            Assert.True(AnimationDispatch.ValueEquals(source, new ComputedStyle(target), id), property.Name);
            Assert.True(AnimationDispatch.ValueEquals(source, new ComputedStyle(read), id), property.Name);
        }
        Assert.True(target.ShareEqualGroups(source));
        Assert.True(read.ShareEqualGroups(source));
        Assert.False(AnimationDispatch.ValueEquals(ComputedStyle.Initial, source, CssPropertyId.Width));
        Assert.False(AnimationDispatch.ValueEquals(ComputedStyle.Initial, source, CssPropertyId.Display));
    }

    /// <summary>
    /// 生成的分派表必须隔离结构体临时量：直接内联每个分支时，各分支的结构体临时变量合在一个栈帧里，
    /// 每设置一个属性都要先清零数 KB（曾占整页重算样式的约 16%）。
    /// </summary>
    [Theory]
    [InlineData(typeof(AnimationDispatch), "GetAnimatedValue")]
    [InlineData(typeof(AnimationDispatch), "SetAnimatedValue")]
    [InlineData(typeof(AnimationDispatch), "ValueEquals")]
    [InlineData(typeof(StyleBuilder), "Apply")]
    [InlineData(typeof(StyleBuilder), "CopyFrom")]
    [InlineData(typeof(ComputedStyle), "DiffGroups")]
    public void Generated_dispatchers_keep_a_small_stack_frame(Type type, string method)
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
            | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var body = type.GetMethod(method, any)!.GetMethodBody()!;
        Assert.InRange(body.LocalVariables.Count, 0, 4);
    }

    [Fact]
    public void Generator_is_deterministic()
    {
        var json = File.ReadAllText(Path.Combine(RepoRoot(), "src", "AwAUI.Css", "Properties.json"));
        var a = PropertyCodeGenerator.Generate(json);
        var b = PropertyCodeGenerator.Generate(json);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Generator_rejects_inconsistent_manifest()
    {
        const string bad = """
            { "groups": [ { "name": "Box", "inherited": false, "doc": "x" } ], "enums": [],
              "longhands": [ { "name": "color", "type": "Color", "initial": "black", "inherited": true, "animatable": "no", "affects": "paint", "group": "Box", "phase": 1 } ] }
            """;
        Assert.Throws<FormatException>(() => PropertyCodeGenerator.Generate(bad));
        Assert.Throws<FormatException>(() => PropertyCodeGenerator.Generate("{ \"groups\": [ }"));
    }

    [Fact]
    public void Every_phase1_property_from_design16_is_present()
    {
        string[] expected =
        {
            "display", "box-sizing", "width", "height", "min-width", "min-height", "max-width", "max-height",
            "margin-top", "margin-right", "margin-bottom", "margin-left", "padding-top", "padding-right", "padding-bottom", "padding-left",
            "border-top-width", "border-right-width", "border-bottom-width", "border-left-width", "overflow-x", "overflow-y", "visibility",
            "position", "top", "right", "bottom", "left", "z-index",
            "flex-direction", "flex-wrap", "flex-grow", "flex-shrink", "flex-basis", "justify-content", "align-items", "align-self", "align-content",
            "row-gap", "column-gap",
            "background-color", "background-image", "border-top-color", "border-top-style", "border-top-left-radius", "box-shadow",
            "opacity", "color", "font-family", "font-size", "font-weight", "font-style", "font-stretch", "line-height", "text-align",
            "white-space", "word-break", "overflow-wrap", "text-overflow", "cursor", "pointer-events",
            "object-fit", "object-position", "image-rendering", "aspect-ratio",
            "margin", "padding", "inset", "border", "border-top", "border-width", "border-style", "border-color", "border-radius",
            "flex", "flex-flow", "gap", "overflow", "background", "font", "all",
        };
        foreach (var name in expected) Assert.True(CssProperties.TryGet(name, out _), name);
    }

    [Fact]
    public void Metadata_matches_manifest()
    {
        Assert.True(CssProperties.TryGet("COLOR", out var color));
        Assert.True(color.Inherited);
        Assert.Equal(StyleDifference.Paint, color.Affects);
        Assert.Equal(CssPropertyGroup.Text, color.Group);
        Assert.Equal("black", color.InitialText);
        Assert.False(color.IsShorthand);

        var opacity = CssProperties.Get(CssPropertyId.Opacity);
        Assert.Equal(StyleDifference.Composite, opacity.Affects);
        Assert.Equal(CssAnimatable.ByComputedValue, opacity.Animatable);
        Assert.Equal(StyleDifference.Behavior, CssProperties.Get(CssPropertyId.Cursor).Affects);
        Assert.Equal(StyleDifference.Structure, CssProperties.Get(CssPropertyId.Display).Affects);

        var margin = CssProperties.Get(CssPropertyId.Margin);
        Assert.True(margin.IsShorthand);
        Assert.Equal(new[] { CssPropertyId.MarginTop, CssPropertyId.MarginRight, CssPropertyId.MarginBottom, CssPropertyId.MarginLeft }, margin.Longhands);
        Assert.Equal(CssProperties.LonghandCount, CssProperties.Get(CssPropertyId.All).Longhands.Count);
        Assert.Equal(CssProperties.Count, CssProperties.All.Count);
        for (int i = 0; i < CssProperties.All.Count; i++) Assert.Equal((CssPropertyId)i, CssProperties.All[i].Id);
    }

    [Fact]
    public void Generated_property_index_matches_the_registry_and_rejects_collisions()
    {
        foreach (var property in CssProperties.All)
        {
            string upper = property.Name.ToUpperInvariant();
            Assert.True(CssProperties.TryGet(upper, out var actual), upper);
            Assert.Same(property, actual);
            Assert.True(CssPropertyRegistry.TryGet(("!" + upper).AsSpan(1), out var metadata), upper);
            Assert.Equal(property.Id, metadata.Id);
        }

        // 只改未采样的位置，或用 ASCII 折叠时与 '-' 落入同一桶的控制字符。
        Assert.Equal(CssNameIndex.Hash("display"), CssNameIndex.Hash("dixplay"));
        foreach (string unknown in new[] { "", "dixplay", "font\rsize", "wİdth", "--color", new string('x', 65) })
        {
            Assert.False(CssProperties.TryGet(unknown, out var missing));
            Assert.Null(missing);
            Assert.False(CssPropertyRegistry.TryGet(unknown.AsSpan(), out _));
        }
        Assert.True(CssProperties.TryGetPlannedPhase("-AW-HIT-SLOP", out int phase));
        Assert.Equal(2, phase);
    }

    [Fact]
    public void Generated_keywords_and_aliases_round_trip_in_their_own_table()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src", "AwAUI.Css", "Properties.json")));
        foreach (var entry in manifest.RootElement.GetProperty("enums").EnumerateArray())
        {
            var name = entry.GetProperty("name").GetString()!;
            var table = Assert.IsType<KeywordTable>(typeof(KeywordTables).GetField(name)!.GetValue(null));
            int index = 0;
            foreach (var word in entry.GetProperty("values").EnumerateArray())
            {
                string key = word.GetString()!;
                Assert.True(table.TryGet(key.ToUpperInvariant(), out int value), key);
                Assert.Equal(index++, value);
                Assert.Equal(key, table.NameOf(value));
            }
            Assert.Empty(table.NameOf(-1));
            Assert.Empty(table.NameOf(index));
            Assert.False(table.TryGet("not-a-keyword", out _));
            if (!entry.TryGetProperty("aliases", out var aliases)) continue;
            foreach (var alias in aliases.EnumerateObject())
            {
                Assert.True(table.TryGet(alias.Name.ToUpperInvariant(), out int value));
                Assert.Equal(alias.Value.GetString(), table.NameOf(value));
            }
        }
        Assert.False(KeywordTables.CssDisplay.TryGet("sticky", out _));
        Assert.False(KeywordTables.CssPosition.TryGet("stickY!", out _));
    }

    [Fact]
    public void Suggestions_match_scalar_edit_distance_in_manifest_order()
    {
        static int Distance(string a, string b)
        {
            Span<int> row = stackalloc int[b.Length + 1];
            for (int j = 0; j < row.Length; j++) row[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                int diagonal = row[0];
                row[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int prior = row[j];
                    row[j] = Math.Min(Math.Min(row[j - 1], prior) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                    diagonal = prior;
                }
            }
            return row[b.Length];
        }

        var queries = new List<string> { "", "x", "CoLr", "wİdth", "Kolor", "-webkit-text-decoration", new string('x', 64) };
        foreach (var property in CssProperties.All)
            queries.Add(property.Name.Remove(property.Name.Length / 2, 1));
        foreach (var query in queries)
        {
            string lower = Syntax.CssSerializer.ToAsciiLower(query);
            int limit = Math.Max(2, query.Length / 3);
            string? expected = null;
            foreach (var property in CssProperties.All)
            {
                if (Math.Abs(property.Name.Length - lower.Length) > limit) continue;
                int distance = Distance(lower, property.Name);
                if (distance > limit) continue;
                expected = property.Name;
                limit = distance - 1;
            }
            Assert.Equal(expected, CssProperties.SuggestName(query));
        }
    }

    [Fact]
    public void Every_initial_value_parses_and_round_trips()
    {
        for (int i = 0; i < CssProperties.LonghandCount; i++)
        {
            var p = CssProperties.All[i];
            Assert.False(string.IsNullOrEmpty(ComputedStyle.Initial.GetPropertyValueText(p.Id)), p.Name);
        }
    }

    [Theory]
    [InlineData("colr", "color")]
    [InlineData("widht", "width")]
    [InlineData("backgroud-color", "background-color")]
    [InlineData("justify-contnet", "justify-content")]
    public void Suggests_close_names(string typo, string expected) => Assert.Equal(expected, CssProperties.SuggestName(typo));

    [Fact]
    public void No_suggestion_for_unrelated_or_huge_names()
    {
        Assert.Null(CssProperties.SuggestName("zzzzzzzzzzzz"));
        Assert.Null(CssProperties.SuggestName(new string('a', 100000)));
    }

    [Fact]
    public void Planned_and_unsupported_lookup()
    {
        Assert.True(CssProperties.TryGetPlannedPhase("-aw-hit-slop", out var phase));
        Assert.False(CssProperties.TryGetPlannedPhase("background-size", out _));
        Assert.Equal(2, phase);
        Assert.False(CssProperties.TryGetPlannedPhase("transform", out _));
        Assert.True(CssProperties.TryGetUnsupportedHint("float", out var hint));
        Assert.Contains("flex", hint);
        Assert.False(CssProperties.TryGetPlannedPhase("color", out _));
    }
}
