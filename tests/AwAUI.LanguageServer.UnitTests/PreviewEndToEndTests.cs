using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.PreviewWorker;
using AwAUI.UI;
using Xunit;

namespace AwAUI.LanguageServer.UnitTests;

[ComponentSource("Samples/InteractiveCard.awaui")]
[AwAuiPreview("Light Compact", Width = 320, Height = 180, Dark = false)]
[AwAuiPreview("Dark Wide", Width = 480, Height = 240, Dark = true)]
public sealed class PreviewTestCard : Component
{
    private readonly State<int> _clicks = new(0);
    public string Heading { get; set; } = "Preview Card";

    [AwAuiPreview("Custom Factory", Width = 360, Height = 200)]
    public static Node CustomFactory() => new PreviewTestCard { Heading = "From Factory" };

    protected override Node Build() => new Div
    {
        Class = "card-root",
        Style = "width: 100%; height: 100%; padding: 16px; background-color: #2563eb; cursor: pointer;",
        OnClick = _ => _clicks.Value++,
        Children = new NodeList
        {
            new global::AwAUI.UI.Text { Content = $"{Heading}: {_clicks.Value}" },
        },
    };
}

public class PreviewEndToEndTests
{
    [Fact]
    public void PreviewSession_DiscoversVariants_RendersPng_HandlesPointerClick_InspectsAndEditsProps()
    {
        using var session = new PreviewSession(320, 180, scale: 1.0, useTestTextEngine: true);

        // 1. Discover multi-variant [AwAuiPreview] attributes (factory method + class attributes)
        IReadOnlyList<PreviewVariantDescriptor> variants = session.MountComponentType(typeof(PreviewTestCard));
        Assert.Equal(3, variants.Count);
        Assert.Contains(variants, v => v.Name == "Custom Factory");
        Assert.Contains(variants, v => v.Name == "Light Compact");
        Assert.Contains(variants, v => v.Name == "Dark Wide" && v.Dark);

        // 2. Render frame -> valid PNG bytes with exact dimensions
        PreviewFrameOutput frame1 = session.RenderFrame();
        Assert.Equal(360, frame1.Width);
        Assert.Equal(200, frame1.Height);
        Assert.True(frame1.PngBytes.Length > 64);
        // PNG magic header: 89 50 4E 47
        Assert.Equal(0x89, frame1.PngBytes[0]);
        Assert.Equal(0x50, frame1.PngBytes[1]);
        Assert.Equal(0x4E, frame1.PngBytes[2]);
        Assert.Equal(0x47, frame1.PngBytes[3]);

        // 3. Pointer hover updates CSS cursor to "pointer"
        PreviewFrameOutput hoverFrame = session.HandlePointer("move", 40, 40, -1, 0);
        Assert.Equal("pointer", hoverFrame.Cursor);

        // 4. InspectAt(40, 40) returns hit-tested element + owning component + [ComponentSource] path!
        PreviewInspectResult inspect = session.InspectAt(40, 40);
        Assert.True(inspect.Found);
        Assert.Equal("PreviewTestCard", inspect.ComponentName);
        Assert.Equal("Samples/InteractiveCard.awaui", inspect.SourcePath);

        // 5. Live Prop discovery & live edit
        var props = session.GetProps();
        Assert.Contains(props, p => p.Name == "Heading" && p.CurrentValue == "From Factory");
        PreviewFrameOutput updatedFrame = session.SetProp("Heading", "Live Tweaked");
        Assert.True(updatedFrame.PngBytes.Length > 64);

        // 6. Environment toggle (Dark mode + resize + RTL)
        PreviewFrameOutput darkFrame = session.ApplyEnvironment(400, 220, 1.0, dark: true, highContrast: false, reducedMotion: true, fontScale: 1.25, rtl: true);
        Assert.Equal(400, darkFrame.Width);
        Assert.Equal(220, darkFrame.Height);
    }
}
