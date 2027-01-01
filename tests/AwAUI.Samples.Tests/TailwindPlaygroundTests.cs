using AwAUI.Platform;
using AwAUI.UI;
using ShadcnGallery;

namespace AwAUI.Samples.Tests;

[Collection("Application")]
public class TailwindPlaygroundTests
{
    static AppStyleSheet PlaygroundSheet() => Assert.Single(AppStyleSheets.Registered,
        s => s.SourceName == "tailwind:ShadcnGallery/Styles/playground.css");

    [Fact]
    public void Playground_upgrades_the_registered_sheet_in_place_and_live_edits_still_work()
    {
        AppStyleSheet sheet;
        using (var other = new SampleHarness(new ShadcnGalleryApp("button")))
        {
            sheet = PlaygroundSheet();
            Assert.Contains("@layer utilities", sheet.Text);
            other.AssertHealthyFrame("before-playground");
        }

        using var app = new SampleHarness(new ShadcnGalleryApp("tailwind"));
        Assert.Same(sheet, PlaygroundSheet());
        Assert.Equal(24f, app.ById("tw-preview-box").ComputedStyle!.PaddingTop.Resolve(0));
        app.Click(app.ById("tw-class-input"));
        app.Key(PhysicalKey.End);
        app.Type(" w-[247.25px] not-a-tailwind-utility ");
        app.Settle();
        Assert.Contains("247.25px", sheet.Text);
        Assert.InRange(app.ById("tw-preview-box").GetBoundingClientRect().Width, 247f, 248f);
        Assert.True(app.HasText("AW2001 · Unrecognized utility class(es)"));
        app.Click(app.Find(e => e.Tag == "button" && e.TextContent == "Amber"));
        app.Advance(250);
        Assert.DoesNotContain("247.25px", sheet.Text);
        Assert.False(app.HasText("AW2001 · Unrecognized utility class(es)"));
        Assert.Equal(20f, app.ById("tw-preview-box").ComputedStyle!.PaddingTop.Resolve(0));
        Assert.Same(sheet, PlaygroundSheet());
        app.AssertHealthyFrame("after-playground");
    }

    [Fact]
    public void Playground_only_releases_dynamic_rules_after_the_last_preview_and_on_unmount()
    {
        AppStyleSheet sheet;
        using (var app = new SampleHarness(new TwoPreviews(), height: 1500))
        {
            sheet = PlaygroundSheet();
            var inputs = app.All(e => e.Id == "tw-class-input");
            Assert.Equal(2, inputs.Count);
            foreach (var input in inputs)
            {
                app.Click(input);
                app.Key(PhysicalKey.End);
                app.Type(" w-[273.125px] w-[273.125px] ");
            }
            Assert.Contains("273.125px", sheet.Text);
            var amber = app.All(e => e.Tag == "button" && e.TextContent == "Amber");
            app.Click(amber[0]);
            Assert.Contains("273.125px", sheet.Text);
            app.Click(amber[1]);
            Assert.DoesNotContain("273.125px", sheet.Text);
            Assert.Contains(".p-6{", sheet.Text);
            app.Click(inputs[0]);
            app.Key(PhysicalKey.End);
            app.Type(" w-[291.625px] ");
            Assert.Contains("291.625px", sheet.Text);
            app.AssertHealthyFrame("two-previews");
        }
        Assert.DoesNotContain("291.625px", sheet.Text);
        Assert.Contains(".p-6{", sheet.Text);
    }

    sealed class TwoPreviews : Application
    {
        public override void Initialize() => AwAUI.Shadcn.ShadcnTheme.Register();

        public override void OnFrameworkInitializationCompleted()
        {
            if (Lifetime is SingleViewApplicationLifetime singleView) singleView.MainView = new Pair();
        }
    }

    sealed class Pair : Component
    {
        protected override Node Build() => new Div
        {
            Children = [new ShadcnGallery.Examples.TailwindPlayground(), new ShadcnGallery.Examples.TailwindPlayground()],
        };
    }
}
