using AwAUI.Shadcn;
using AwAUI.UI;
using StreamMark.AwAUI;
using StreamMark.AwAUI.Extensions;
using StreamMark.AwAUI.Rendering;
using StreamMark.AwAUI.Themes;
using StreamMark.Core.Highlighting;
using StreamMark.Mermaid;
using ShadcnMarkdown = AwAUI.Shadcn.Markdown;

namespace AwAUI.Markdown.UnitTests;

public sealed class ShadcnMarkdownTests
{
    [Fact]
    public void ShadcnTheme_ReactiveState_TracksMutations()
    {
        using var host = new MarkdownTestHost(width: 480f, height: 320f);
        ShadcnTheme.Register();

        Assert.Equal(ShadcnThemeState.Default, ShadcnTheme.PeekState(host.Root));

        ShadcnTheme.SetDark(host.Root, true);
        ShadcnTheme.SetBaseColor(host.Root, ShadcnBaseColor.Slate);
        ShadcnTheme.SetAccentColor(host.Root, ShadcnAccentColor.Violet);
        ShadcnTheme.SetRadius(host.Root, ShadcnRadius.Lg);
        ShadcnTheme.SetReducedMotion(host.Root, true);

        var state = ShadcnTheme.PeekState(host.Root);
        Assert.True(state.IsDark);
        Assert.Equal(ShadcnBaseColor.Slate, state.BaseColor);
        Assert.Equal(ShadcnAccentColor.Violet, state.AccentColor);
        Assert.Equal(ShadcnRadius.Lg, state.Radius);
        Assert.True(state.ReducedMotion);
    }

    [Fact]
    public void ShadcnMarkdownTheme_CachesStylesAndFollowsPalettes()
    {
        var lightNeutral1 = ShadcnMarkdownTheme.ToMarkdownStyle(new ShadcnThemeState(IsDark: false));
        var lightNeutral2 = ShadcnMarkdownTheme.ToMarkdownStyle(new ShadcnThemeState(IsDark: false));
        Assert.Same(lightNeutral1, lightNeutral2);

        var darkNeutral = ShadcnMarkdownTheme.ToMarkdownStyle(new ShadcnThemeState(IsDark: true));
        Assert.NotSame(lightNeutral1, darkNeutral);
        Assert.True(darkNeutral.IsDark);
        Assert.NotEqual(lightNeutral1.ForegroundColor, darkNeutral.ForegroundColor);

        var blueAccent = ShadcnMarkdownTheme.ToMarkdownStyle(new ShadcnThemeState(IsDark: false, AccentColor: ShadcnAccentColor.Blue));
        var roseAccent = ShadcnMarkdownTheme.ToMarkdownStyle(new ShadcnThemeState(IsDark: false, AccentColor: ShadcnAccentColor.Rose));
        Assert.NotEqual(blueAccent.LinkForegroundColor, roseAccent.LinkForegroundColor);

        var noneRadius = ShadcnMarkdownTheme.ToMarkdownStyle(new ShadcnThemeState(Radius: ShadcnRadius.None));
        var xlRadius = ShadcnMarkdownTheme.ToMarkdownStyle(new ShadcnThemeState(Radius: ShadcnRadius.Xl));
        Assert.Equal(0f, noneRadius.CornerRadius);
        Assert.True(xlRadius.CornerRadius > noneRadius.CornerRadius);
    }

    [Fact]
    public void ShadcnMarkdownCodeHighlighter_HighlightsMultipleLanguages()
    {
        var highlighter = ShadcnMarkdownCodeHighlighter.Shared;
        Assert.True(highlighter.SupportsLanguage("csharp"));
        Assert.True(highlighter.SupportsLanguage("python"));
        Assert.True(highlighter.SupportsLanguage("sql"));
        Assert.False(highlighter.SupportsLanguage("diff"));
        Assert.False(highlighter.SupportsLanguage("text"));

        using var session = highlighter.CreateSession("csharp", HighlightThemeKind.Dark);
        var lines = session.Update("public static int Demo() => 42; // answer\nvar s = \"hi\";");
        Assert.Equal(2, lines.Count);
        Assert.NotEmpty(lines[0]);
        Assert.NotEmpty(lines[1]);
        // Comment token on line 0 should be italic
        Assert.Contains(lines[0], t => (t.Style & HighlightFontStyle.Italic) != 0);
    }

    [Fact]
    public void ShadcnMarkdown_RendersAndReactsToDarkModeToggle()
    {
        ShadcnTheme.Register();
        using var host = new MarkdownTestHost(width: 680f, height: 420f);
        ShadcnMarkdown? live = null;

        const string sample = """
            # Release Notes

            Built with **AwAUI.Markdown** + `AwAUI.Shadcn`, supporting [links](https://awaui.com).

            | Feature | Status |
            | :--- | :---: |
            | Streaming | Ready |
            | Mermaid | Ready |

            ```csharp
            public sealed record Greeting(string Text);
            ```
            """;

        host.Mount(new ShadcnMarkdown
        {
            Text = sample,
            OnReady = m => live = m,
        });

        Assert.NotNull(live);
        Assert.True(live!.IsDocumentReady);
        Assert.NotNull(host.FindBySlot("markdown"));
        Assert.Single(live.GetOutline());
        Assert.True(live.Find("Mermaid") >= 1);

        using var lightBmp = host.RenderBitmap(Color.White);
        Assert.True(MarkdownTestHost.CountNonColorPixels(lightBmp, Color.White) > 500);

        ShadcnTheme.SetDark(host.Root, true);
        using var darkBmp = host.RenderBitmap(Color.Black);
        Assert.True(MarkdownTestHost.CountNonColorPixels(darkBmp, Color.Black) > 500);
        Assert.True(MarkdownTestHost.CountDifferentPixels(lightBmp, darkBmp) > 500);
    }

    [Fact]
    public async Task ShadcnMarkdown_DeclarativeIsStreaming_AndMessageResponse_WorkEndToEnd()
    {
        ShadcnTheme.Register();
        using var host = new MarkdownTestHost(width: 640f, height: 320f);
        var content = new State<string>("# Hello\n\nStreaming **bol");
        var streaming = new State<bool>(true);
        ShadcnMarkdown? live = null;

        host.Mount(() => new MessageResponse
        {
            Content = content.Value,
            IsStreaming = streaming.Value,
            OnReady = m => live = m,
        });

        Assert.NotNull(host.FindBySlot("message-response"));
        Assert.NotNull(live);
        Assert.True(live!.IsActiveStreaming);

        content.Value = "# Hello\n\nStreaming **bold** text.";
        streaming.Value = false;
        host.Frame();
        await live.WhenIdleAsync();
        host.AdvanceClock(1);

        Assert.False(live.IsActiveStreaming);
        Assert.True(live.IsDocumentReady);
        Assert.True(live.Find("bold") >= 1);
    }

    [Fact]
    public void ShadcnMarkdown_WithMermaidPlugin_RendersDiagramWithoutArcDependency()
    {
        ShadcnTheme.Register();
        using var host = new MarkdownTestHost(width: 720f, height: 480f);
        var services = new MarkdownServices
        {
            Plugins = [new MermaidPlugin()],
        };

        host.Mount(new ShadcnMarkdown
        {
            Services = services,
            Text = """
                # Architecture

                ```mermaid
                flowchart LR
                    A[AwAUI.Markdown] --> B[AwAUI.Shadcn]
                    A --> C[AwA.Arc]
                ```
                """,
        });

        using var bmp = host.RenderBitmap(Color.White);
        Assert.True(MarkdownTestHost.CountNonColorPixels(bmp, Color.White) > 500);
        Assert.Empty(host.Diagnostics);
    }

    [Fact]
    public void StreamMarkThemeScope_FollowsShadcnAmbientThemeWhenRegistered()
    {
        ShadcnTheme.Register();
        using var host = new MarkdownTestHost(width: 480f, height: 240f);
        ShadcnTheme.SetDark(host.Root, true);
        MarkdownView? live = null;

        host.Mount(new StreamMarkThemeScope
        {
            Child = new MarkdownView
            {
                Markdown = "Ambient themed text",
                OnReady = v => live = v,
            },
        });

        Assert.NotNull(live);
        using var bmp = host.RenderBitmap(Color.Black);
        Assert.True(MarkdownTestHost.CountNonColorPixels(bmp, Color.Black) > 50);
    }
}
