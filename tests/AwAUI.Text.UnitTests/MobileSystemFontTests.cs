using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text.OpenType;

namespace AwAUI.Text.UnitTests;

/// <summary>
/// Android / iOS 系统字体的解析：提供者索引与直探的配合、fonts.xml、占位字体，以及由平台字形源绘制引擎不能解析的字型。
/// 用仓库内的字体与合成字体冒充系统字体，结果与平台无关。
/// </summary>
public sealed class MobileSystemFontTests : IDisposable
{
    static string NotoPath => Path.Combine(TestFonts.FontsDir, TestFonts.NotoSans);
    static string AbelPath => Path.Combine(TestFonts.FontsDir, TestFonts.Abel);

    readonly string _dir = Directory.CreateTempSubdirectory("awaui-fonts-").FullName;

    // 字体文件以内存映射打开，Windows 上映射释放前不能删除；临时目录留给系统清理
    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    string Write(string name, byte[] data)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    sealed class StubProvider : SystemFontProvider
    {
        public string[] Files { get; init; } = Array.Empty<string>();
        public string? Default { get; init; }
        public Func<string, int, FontStyle, string?> Find { get; init; } = (_, _, _) => null;
        public Dictionary<string, IReadOnlyList<string>>? Index { get; init; }
        public string[] Fallbacks { get; init; } = Array.Empty<string>();
        public Func<string, string, int, int, PlatformGlyphSource?> Glyphs { get; init; } = (_, _, _, _) => null;
        public int IndexBuilds { get; private set; }

        public override IReadOnlyList<string> FontFiles => Files;
        public override string? DefaultFamilyName => Default;
        public override IReadOnlyList<string> GetFallbackFamilies(int codePoint, string? locale) => Fallbacks;
        public override string? TryFindFontFile(string familyName, int weight, FontStyle style) => Find(familyName, weight, style);
        public override PlatformGlyphSource? TryCreateGlyphSource(string path, string postScriptName, int glyphCount, int weight) =>
            Glyphs(path, postScriptName, glyphCount, weight);

        public override IReadOnlyDictionary<string, IReadOnlyList<string>>? TryBuildFamilyIndex()
        {
            IndexBuilds++;
            return Index;
        }
    }

    /// <summary>每个字形都是设计单位下 (0,-100)–(weight, 0) 的方块；前进量等于字重。</summary>
    sealed class StubGlyphs(int weight) : PlatformGlyphSource
    {
        public override int Weight => weight;

        public override bool GetOutline(ushort glyph, PathBuilder sink, in Matrix3x2 transform)
        {
            sink.MoveTo(0, 0).LineTo(weight, 0).LineTo(weight, -100).LineTo(0, -100).Close();
            return true;
        }

        public override bool TryGetGlyphBounds(ushort glyph, out Rect bounds)
        {
            bounds = new Rect(0, -100, weight, 100);
            return true;
        }

        public override bool TryGetAdvance(ushort glyph, out int advance)
        {
            advance = weight;
            return true;
        }
    }

    static byte[] NameTable(string family, string subfamily, string postScript)
    {
        var names = new[] { (Id: 1, Text: family), (Id: 2, Text: subfamily), (Id: 6, Text: postScript) };
        var w = new BeWriter();
        w.U16(0).U16(names.Length).U16(6 + names.Length * 12);
        int offset = 0;
        foreach (var (id, text) in names)
        {
            w.U16(3).U16(1).U16(0x409).U16(id).U16(text.Length * 2).U16(offset);
            offset += text.Length * 2;
        }
        foreach (var (_, text) in names)
            foreach (char c in text) w.U16(c);
        return w.ToArray();
    }

    static SyntheticFont Font(string family, string subfamily, string postScript, int codePoint)
    {
        var sf = new SyntheticFont();
        sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 100)));
        sf.Cmap = SyntheticFont.CmapFormat4((codePoint, sf.AddGlyph(SyntheticFont.Simple(SyntheticFont.Square(0, 0, 500)))));
        sf.ExtraTables["name"] = NameTable(family, subfamily, postScript);
        return sf;
    }

    /// <summary>把 'glyf' 改名为 Apple 的 'hvgl'：引擎认不出轮廓格式，但 cmap 与度量都有效（与 iOS 的 PingFangUI.ttc 相同）。</summary>
    static byte[] WithoutOutlines(SyntheticFont font)
    {
        var data = font.Build();
        int tables = (data[4] << 8) | data[5];
        for (int i = 0; i < tables; i++)
        {
            var tag = data.AsSpan(12 + i * 16, 4);
            if (tag.SequenceEqual("glyf"u8)) "hvgl"u8.CopyTo(tag);
        }
        return data;
    }

    // ---------------------------------------------------------------- Android：索引与直探

    /// <summary>与 API 35 相同的结构：默认族只能直探，索引以别名为键，没有默认族的真实名称。</summary>
    static StubProvider AndroidLikeProvider(params string[] fallbacks) => new()
    {
        Files = new[] { AbelPath, NotoPath },
        Default = "Noto Sans",
        Fallbacks = fallbacks,
        Find = (family, _, _) => family == "Noto Sans" ? NotoPath : null,
        Index = new() { ["sans-serif"] = new[] { NotoPath } },
    };

    [Fact]
    public void Default_family_still_resolves_for_new_styles_after_the_provider_index_was_built()
    {
        var provider = AndroidLikeProvider();
        var fonts = new FontCollection { SystemFonts = provider };
        Assert.Equal("Noto Sans", fonts.Match(new FontQuery("sans-serif"))?.Descriptor.FamilyName);

        // 未安装的族名触发全量索引；它自己也应落到默认族
        Assert.Equal("Noto Sans", fonts.Match(new FontQuery("Avenir Next"))?.Descriptor.FamilyName);
        Assert.Equal(1, provider.IndexBuilds);

        // 索引建立之后才第一次用到的字重与样式
        foreach (int weight in new[] { 300, 500, 700, 900 })
            foreach (var style in new[] { FontStyle.Normal, FontStyle.Italic })
                foreach (var family in new[] { "sans-serif", "Noto Sans", "system-ui", "Not Installed" })
                    Assert.Equal("Noto Sans", fonts.Match(new FontQuery(family, new FontWeight(weight), style))?.Descriptor.FamilyName);
    }

    [Fact]
    public void Fallback_that_builds_the_index_does_not_break_the_default_family()
    {
        var provider = AndroidLikeProvider("Not Installed");
        var fonts = new FontCollection { SystemFonts = provider };
        Assert.NotNull(fonts.Fallback('Ж', new FontQuery("sans-serif"), "ru"));
        Assert.Equal(1, provider.IndexBuilds);
        Assert.Equal("Noto Sans", fonts.Match(new FontQuery("sans-serif", FontWeight.Bold))?.Descriptor.FamilyName);
    }

    [Fact]
    public void Families_missing_from_the_provider_index_are_still_found_by_file_name()
    {
        var fonts = new FontCollection { SystemFonts = AndroidLikeProvider() };
        Assert.NotNull(fonts.Match(new FontQuery("Not Installed")));   // 建立索引
        Assert.Equal("Abel", fonts.Match(new FontQuery("Abel"))?.Descriptor.FamilyName);
    }

    [Fact]
    public void Monospace_resolves_after_the_provider_index_was_built()
    {
        string[] mono = { "Menlo", "Consolas", "DejaVu Sans Mono", "Droid Sans Mono" };
        var fonts = new FontCollection
        {
            SystemFonts = new StubProvider
            {
                Files = new[] { NotoPath },
                Default = "Noto Sans",
                Find = (family, _, _) => mono.Contains(family) ? AbelPath : family == "Noto Sans" ? NotoPath : null,
                Index = new() { ["sans-serif"] = new[] { NotoPath } },
            },
        };
        Assert.NotNull(fonts.Match(new FontQuery("Not Installed")));   // 建立索引
        Assert.Equal("Abel", fonts.Match(new FontQuery("monospace"))?.Descriptor.FamilyName);
    }

    [Fact]
    public void Android_fonts_xml_reads_variable_fonts_with_axis_children()
    {
        string xml = Write("fonts.xml", System.Text.Encoding.UTF8.GetBytes($"""
            <familyset version="23">
              <!-- API 31+：可变字体的文件名后面是 axis 子元素 -->
              <family name="sans-serif">
                <font weight="100" style="normal" supportedAxes="wght,ital">{TestFonts.NotoSans}
                  <axis tag="ital" stylevalue="0" />
                  <axis tag="wght" stylevalue="100" />
                </font>
                <font weight="400" style="normal">{TestFonts.NotoSans}
                  <axis tag="wght" stylevalue="400" />
                </font>
              </family>
              <alias name="arial" to="sans-serif" />
              <family name="sans-serif-condensed"><font weight="400" style="normal">{TestFonts.Abel}</font></family>
              <family lang="und-Arab"><font weight="400" style="normal">{TestFonts.Abel}</font></family>
              <family name="missing"><font weight="400" style="normal">NotThere.ttf</font></family>
            </familyset>
            """));
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var aliases = new List<(string Name, string To)>();
        DirectorySystemFontProvider.ParseAndroidFontsXml(xml, TestFonts.FontsDir, map, aliases);

        Assert.Equal(new[] { "sans-serif", "sans-serif-condensed" }, map.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { NotoPath }, map["sans-serif"]);
        Assert.Equal(new[] { AbelPath }, map["sans-serif-condensed"]);
        Assert.Equal(("arial", "sans-serif"), Assert.Single(aliases));
    }

    // ---------------------------------------------------------------- iOS：集合文件、占位字体、平台字形源

    [Fact]
    public void Direct_lookup_in_a_collection_honors_the_requested_style()
    {
        // 集合中斜体排在前面（iOS 的 Avenir Next.ttc）
        string path = Write("Avenir.ttc", SyntheticFont.MakeCollection(
            Font("Avenir Next", "Italic", "AvenirNext-Italic", 'A').Build(),
            Font("Avenir Next", "Regular", "AvenirNext-Regular", 'A').Build()));
        var fonts = new FontCollection { SystemFonts = new StubProvider { Files = new[] { path }, Find = (_, _, _) => path } };
        Assert.Equal(FontStyle.Normal, fonts.Match(new FontQuery("Avenir Next"))?.Descriptor.Style);
        Assert.Equal(FontStyle.Italic, fonts.Match(new FontQuery("Avenir Next", default, FontStyle.Italic))?.Descriptor.Style);
    }

    [Fact]
    public void Last_resort_font_is_never_used_as_a_fallback()
    {
        string lastResort = Write("LastResort.otf", Font(".LastResort", "Regular", "LastResort", 0x4E2D).Build());
        string real = Write("Real.ttf", Font("Real", "Regular", "Real-Regular", 0x4E2D).Build());
        var both = new FontCollection { SystemFonts = new StubProvider { Files = new[] { lastResort, real } } };
        Assert.Equal("Real", both.Fallback(0x4E2D, new FontQuery("sans-serif"), "zh-Hans")?.Descriptor.FamilyName);

        var only = new FontCollection { SystemFonts = new StubProvider { Files = new[] { lastResort } } };
        int missing = 0;
        only.MissingGlyphs += (_, _) => missing++;
        Assert.Null(only.Fallback(0x4E2D, new FontQuery("sans-serif"), "zh-Hans"));
        Assert.Equal(1, missing);
    }

    [Fact]
    public void Faces_without_drawable_glyphs_are_skipped_unless_the_platform_provides_them()
    {
        string blank = Write("PingFang.ttf", WithoutOutlines(Font("PingFang SC", "Regular", "PingFangSC-Regular", 0x4E2D)));
        string real = Write("Real.ttf", Font("Hiragino Sans", "Regular", "HiraginoSans-Regular", 0x4E2D).Build());
        StubProvider Provider(Func<string, string, int, int, PlatformGlyphSource?> glyphs) => new()
        {
            Files = new[] { blank, real },
            Fallbacks = new[] { "PingFang SC", "Hiragino Sans" },
            Find = (family, _, _) => family == "PingFang SC" ? blank : family == "Hiragino Sans" ? real : null,
            Glyphs = glyphs,
        };

        // cmap 收录了码点但画不出来：不能选中，否则文字是空白
        var none = new FontCollection { SystemFonts = Provider((_, _, _, _) => null) };
        Assert.Equal("Hiragino Sans", none.Fallback(0x4E2D, new FontQuery("sans-serif"), "zh-Hans")?.Descriptor.FamilyName);
        Assert.Null(none.Match(new FontQuery("PingFang SC")));

        var calls = new List<(string Path, string Name, int Glyphs, int Weight)>();
        var native = new FontCollection
        {
            SystemFonts = Provider((path, name, glyphs, weight) =>
            {
                calls.Add((path, name, glyphs, weight));
                return new StubGlyphs(weight);
            }),
        };
        var face = native.Fallback(0x4E2D, new FontQuery("sans-serif"), "zh-Hans");
        Assert.NotNull(face);
        Assert.Equal("PingFang SC", face!.Descriptor.FamilyName);
        Assert.Equal(OutlineFormat.Platform, face.OutlineFormat);
        Assert.Equal((blank, "PingFangSC-Regular", 2, 400), Assert.Single(calls));

        Assert.True(face.TryGetGlyph(0x4E2D, out ushort glyph));
        Assert.Equal(400, face.GetAdvance(glyph));
        Assert.True(face.TryGetGlyphBounds(glyph, out var bounds));
        Assert.Equal(new Rect(0, -100, 400, 100), bounds);
        var sink = new PathBuilder();
        Assert.True(face.GetOutline(glyph, FontVariation.Default, sink));
        Assert.NotEqual(0, sink.WrittenPoints.Length);

        // 仍是 OpenTypeFace：继续使用文件里的 GSUB / GPOS 整形
        Assert.IsType<OpenTypeFace>(face);
        Assert.Same(face, native.Match(new FontQuery("PingFang SC")));
        Assert.Single(calls);
    }

    [Fact]
    public void Platform_glyphs_are_bound_to_the_requested_weight_of_a_variable_font()
    {
        var sf = Font("PingFang SC", "Medium", "PingFangSC-Medium", 0x4E2D);
        sf.ExtraTables["fvar"] = M4TextCompletenessTests.BuildFvar(
            new[] { (OpenTypeTag.Make("wght"), 100f, 500f, 900f, (ushort)0) }, Array.Empty<float[]>());
        string path = Write("PingFang.ttf", WithoutOutlines(sf));
        var weights = new List<int>();
        var fonts = new FontCollection
        {
            SystemFonts = new StubProvider
            {
                Files = new[] { path },
                Find = (_, _, _) => path,
                Glyphs = (_, _, _, weight) =>
                {
                    weights.Add(weight);
                    return new StubGlyphs(Math.Min(weight, 600));   // 苹方最高只到 Semibold
                },
            },
        };

        // 描述符反映实际生效的字重：600 及以上不会再叠加合成粗体
        Assert.Equal(400, fonts.Match(new FontQuery("PingFang SC"))!.Descriptor.Weight.Value);
        Assert.Equal(600, fonts.Match(new FontQuery("PingFang SC", new FontWeight(600)))!.Descriptor.Weight.Value);
        Assert.Equal(600, fonts.Match(new FontQuery("PingFang SC", FontWeight.Black))!.Descriptor.Weight.Value);
        // 相近的字重共用一个平台字体
        Assert.Same(fonts.Match(new FontQuery("PingFang SC")), fonts.Match(new FontQuery("PingFang SC", new FontWeight(410))));
        Assert.Equal(new[] { 400, 600, 900 }, weights);
    }

    [Theory]
    [InlineData("emjc", true)]
    [InlineData("png ", false)]
    public void Only_emjc_bitmap_fonts_ask_the_platform_for_glyphs(string format, bool expected)
    {
        var sf = Font("Apple Color Emoji", "Regular", "AppleColorEmoji", 0x231A);
        sf.ExtraTables["sbix"] = M4TextCompletenessTests.BuildSbix(sf.Glyphs.Count, new[]
        {
            (Ppem: 32, Entries: new (int Glyph, short Ox, short Oy, string Tag, byte[] Data)[] { (1, 0, 0, format, new byte[] { 1, 2, 3, 4 }) }),
        });
        string path = Write("Emoji.ttf", sf.Build());
        int calls = 0;
        var fonts = new FontCollection
        {
            SystemFonts = new StubProvider
            {
                Files = new[] { path },
                Find = (_, _, _) => path,
                Glyphs = (_, _, _, weight) => { calls++; return null; },
            },
        };
        // 平台不支持时仍可使用该字型
        Assert.Equal("Apple Color Emoji", fonts.Match(new FontQuery("Apple Color Emoji"))?.Descriptor.FamilyName);
        Assert.Equal(expected ? 1 : 0, calls);
    }
}
