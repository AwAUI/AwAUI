using System;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn.Integration;

/// <summary>Wave 4A regressions: multi-theme base palettes, accent themes, radius presets, reduced motion, and CSS export.</summary>
public class ShadcnWave4Tests
{
    static ShadcnWave4Tests() => ShadcnTheme.Register();

    static UIHarness Harness(Func<Node> render) =>
        new(render, appStyleSheets: true, width: 800, height: 600);

    [Fact]
    public void Base_palettes_accent_themes_and_radius_presets_update_computed_styles()
    {
        var h = Harness(() => new Div
        {
            Children =
            [
                new Button { Rest = new AttributeDictionary { ["id"] = "primary-btn" }, Children = [new UIText("Action")] },
                new Div { Id = "radius-box", Class = "rounded-lg bg-card p-4" },
            ],
        });

        var btn = h.ById("primary-btn");
        var box = h.ById("radius-box");
        var neutralLightBg = btn.ComputedStyle!.BackgroundColor.Value;
        float defaultRadius = box.ComputedStyle!.BorderTopLeftRadius.Horizontal.Length;

        // Blue accent overrides Neutral primary with a blue hue (B > R).
        ShadcnTheme.SetAccentColor(h.Root, ShadcnAccentColor.Blue);
        h.Frame();
        var blueBg = btn.ComputedStyle!.BackgroundColor.Value;
        Assert.NotEqual(neutralLightBg, blueBg);
        Assert.True(blueBg.B > blueBg.R, $"Expected blue accent background, got {blueBg}");

        // Rose accent switches primary to a red/rose hue (R > B).
        ShadcnTheme.SetAccentColor(h.Root, ShadcnAccentColor.Rose);
        h.Frame();
        var roseBg = btn.ComputedStyle!.BackgroundColor.Value;
        Assert.True(roseBg.R > roseBg.B, $"Expected rose accent background, got {roseBg}");

        // Slate dark base changes root background to dark blue-tinted slate.
        ShadcnTheme.Apply(h.Root, dark: true, baseColor: ShadcnBaseColor.Slate, accent: ShadcnAccentColor.Default, radius: ShadcnRadius.None);
        h.Frame();
        var slateDarkBg = h.Root.RootElement.ComputedStyle!.BackgroundColor.Value;
        Assert.True(slateDarkBg.B >= slateDarkBg.R && slateDarkBg.R < 40, $"Expected dark slate bg, got {slateDarkBg}");
        Assert.Equal(0f, box.ComputedStyle!.BorderTopLeftRadius.Horizontal.Length);

        // Xl radius preset increases rounded-lg beyond default 0.625rem (10px -> 16px).
        ShadcnTheme.SetRadius(h.Root, ShadcnRadius.Xl);
        h.Frame();
        Assert.True(box.ComputedStyle!.BorderTopLeftRadius.Horizontal.Length > defaultRadius);

        // Accent overrides dark base color too.
        ShadcnTheme.SetAccentColor(h.Root, ShadcnAccentColor.Green);
        h.Frame();
        var darkGreenBtn = btn.ComputedStyle!.BackgroundColor.Value;
        Assert.True(darkGreenBtn.G > darkGreenBtn.R, $"Expected green dark primary, got {darkGreenBtn}");
    }

    [Fact]
    public void Reduced_motion_and_css_export_work()
    {
        var h = Harness(() => new Div { Class = "bg-background" });
        ShadcnTheme.SetReducedMotion(h.Root, true);
        Assert.Equal("true", h.Root.RootElement.GetAttribute("data-aw-reduced-motion"));
        Assert.True(((RenderPipeline)h.Root.Pipeline!).StyleEngine.Environment.Media.PrefersReducedMotion);
        ShadcnTheme.SetReducedMotion(h.Root, false);
        Assert.Null(h.Root.RootElement.GetAttribute("data-aw-reduced-motion"));
        Assert.False(((RenderPipeline)h.Root.Pipeline!).StyleEngine.Environment.Media.PrefersReducedMotion);

        string css = ShadcnTheme.GenerateCss(ShadcnBaseColor.Zinc, ShadcnAccentColor.Violet, ShadcnRadius.Lg);
        Assert.Contains("--radius: 0.75rem;", css);
        Assert.Contains("oklch(0.606 0.25 292.717)", css);
        Assert.Contains(".dark {", css);
        Assert.Contains("oklch(0.141 0.005 285.823)", css);
    }
}
