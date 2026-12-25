using AwAUI.Svg;

namespace AwAUI.Icons.Lucide.Integration;

/// <summary>
/// Verifies the Lucide documents vendored for shadcn parity: every icon parses into a non-empty 24x24 document with no
/// diagnostics, and the public properties hand back one cached instance.
/// </summary>
public class LucideIconsTests
{
    [Fact]
    public void ArrowDown_parses_as_cached_24x24_document() =>
        AssertIcon(LucideIcons.ArrowDown, () => LucideIcons.ArrowDown);

    [Fact]
    public void ArrowLeft_parses_as_cached_24x24_document() =>
        AssertIcon(LucideIcons.ArrowLeft, () => LucideIcons.ArrowLeft);

    [Fact]
    public void ArrowRight_parses_as_cached_24x24_document() =>
        AssertIcon(LucideIcons.ArrowRight, () => LucideIcons.ArrowRight);

    [Fact]
    public void Calendar_parses_as_cached_24x24_document() =>
        AssertIcon(LucideIcons.Calendar, () => LucideIcons.Calendar);

    [Fact]
    public void GripVertical_parses_as_cached_24x24_document() =>
        AssertIcon(LucideIcons.GripVertical, () => LucideIcons.GripVertical);

    [Fact]
    public void Every_builtin_icon_parses_cleanly_as_cached_24x24_document()
    {
        var props = typeof(LucideIcons).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        Assert.True(props.Length >= 130, $"Expected expanded catalog, found {props.Length}");
        foreach (var prop in props)
        {
            var first = Assert.IsType<SvgDocument>(prop.GetValue(null));
            AssertIcon(first, () => (SvgDocument)prop.GetValue(null)!);
        }

        // Verify #212 requested icons and aliases resolve to shared cached documents.
        Assert.NotNull(LucideIcons.ArrowUp);
        Assert.NotNull(LucideIcons.Download);
        Assert.NotNull(LucideIcons.Upload);
        Assert.NotNull(LucideIcons.Globe);
        Assert.NotNull(LucideIcons.Shield);
        Assert.NotNull(LucideIcons.FileText);
        Assert.NotNull(LucideIcons.ExternalLink);
        Assert.NotNull(LucideIcons.Activity);
        Assert.NotNull(LucideIcons.Save);
        Assert.Same(LucideIcons.Trash, LucideIcons.Trash2);
        Assert.Same(LucideIcons.Funnel, LucideIcons.Filter);
        Assert.Same(LucideIcons.SlidersHorizontal, LucideIcons.Sliders);
        Assert.Same(LucideIcons.CircleQuestionMark, LucideIcons.HelpCircle);
    }

    static void AssertIcon(SvgDocument icon, Func<SvgDocument> access)
    {
        // The property is backed by a static cache, so every access returns the same parsed document.
        Assert.Same(icon, access());
        Assert.True(icon.HasViewBox);
        Assert.Equal(new Rect(0, 0, 24, 24), icon.ViewBox);
        Assert.Equal(new Size(24, 24), icon.IntrinsicSize);
        Assert.Empty(icon.Diagnostics);
        Assert.False(icon.IsEmpty);
        Assert.False(icon.ToDisplayList().IsEmpty);
    }
}
