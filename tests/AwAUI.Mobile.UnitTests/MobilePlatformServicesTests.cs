using AwAUI.Android;
using AwAUI.iOS;
using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

public class MobilePlatformServicesTests
{
    [Theory]
    [InlineData("https://example.com/path", true)]
    [InlineData("http://localhost:8080", true)]
    [InlineData("mailto:user@example.com", true)]
    [InlineData("tel:+15551234567", true)]
    [InlineData("sms:+15551234567", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("data:text/plain;base64,SGVsbG8=", false)]
    public void Mobile_launcher_validates_uri_schemes(string uriString, bool expected)
    {
        var uri = new Uri(uriString, UriKind.Absolute);
        Assert.Equal(expected, MobileLauncherValidation.CanLaunchUri(uri));
    }

    [Fact]
    public void Mobile_launcher_rejects_null_and_relative_uris()
    {
        Assert.False(MobileLauncherValidation.CanLaunchUri(null));
        Assert.False(MobileLauncherValidation.CanLaunchUri(new Uri("/relative/path", UriKind.Relative)));
    }

    [Fact]
    public void File_type_mapping_resolves_mime_types_for_android_saf()
    {
        var imageType = new FilePickerFileType("Images");
        imageType.Patterns.Add("*.png");
        imageType.Patterns.Add("*.JPG");
        var pdfType = new FilePickerFileType("PDF");
        pdfType.MimeTypes.Add("application/pdf");

        string[] mimes = MobileFileTypeMapping.ResolveMimeTypes(new[] { imageType, pdfType });
        Assert.Equal(new[] { "image/png", "image/jpeg", "application/pdf" }, mimes);

        Assert.Equal(new[] { "*/*" }, MobileFileTypeMapping.ResolveMimeTypes(Array.Empty<FilePickerFileType>()));
        Assert.Equal(new[] { "text/plain" }, MobileFileTypeMapping.ResolveMimeTypes(null, defaultExtension: "txt"));
    }

    [Fact]
    public void File_type_mapping_resolves_utis_for_ios_document_picker()
    {
        var type = new FilePickerFileType("Docs");
        type.AppleUniformTypeIdentifiers.Add("com.adobe.pdf");
        type.Patterns.Add("*.png");
        type.MimeTypes.Add("text/plain");

        string[] utis = MobileFileTypeMapping.ResolveUniformTypeIdentifiers(new[] { type });
        Assert.Equal(new[] { "com.adobe.pdf", "public.plain-text", "public.png" }, utis);
        Assert.Equal(new[] { "public.item" }, MobileFileTypeMapping.ResolveUniformTypeIdentifiers(null));
    }

    [Fact]
    public void Suggested_file_name_appends_default_extension_when_missing()
    {
        Assert.Equal("report.pdf", MobileFileTypeMapping.ResolveSuggestedFileName("report", "pdf"));
        Assert.Equal("report.txt", MobileFileTypeMapping.ResolveSuggestedFileName("report.txt", "pdf"));
        Assert.Equal("untitled.json", MobileFileTypeMapping.ResolveSuggestedFileName(null, ".json"));
    }

    [Fact]
    public void Screen_geometry_subtracts_safe_area_for_working_area_and_normalizes_font_scale()
    {
        var work = MobileScreenGeometry.ComputeWorkingArea(new Rect(0, 0, 390, 844), new Thickness(0, 47, 0, 34));
        Assert.Equal(0f, work.X);
        Assert.Equal(47f, work.Y);
        Assert.Equal(390f, work.Width);
        Assert.Equal(763f, work.Height);

        var clamped = MobileScreenGeometry.ComputeWorkingArea(new Rect(0, 0, 100, 100), new Thickness(80, 80, 80, 80));
        Assert.Equal(0f, clamped.Width);
        Assert.Equal(0f, clamped.Height);

        Assert.Equal(1.0, MobileScreenGeometry.NormalizeFontScale(double.NaN));
        Assert.Equal(1.0, MobileScreenGeometry.NormalizeFontScale(0));
        Assert.Equal(0.25, MobileScreenGeometry.NormalizeFontScale(0.1));
        Assert.Equal(8.0, MobileScreenGeometry.NormalizeFontScale(20));
        Assert.Equal(1.3, MobileScreenGeometry.NormalizeFontScale(1.3));
    }

    [Fact]
    public void Accessibility_mapping_covers_android_class_names_states_and_bidi()
    {
        Assert.Equal("android.widget.Button", MobileAccessibilityMapping.MapAndroidClassName("button"));
        Assert.Equal("android.widget.CheckBox", MobileAccessibilityMapping.MapAndroidClassName("checkbox"));
        Assert.Equal("android.widget.EditText", MobileAccessibilityMapping.MapAndroidClassName("textbox"));
        Assert.Equal("android.widget.SeekBar", MobileAccessibilityMapping.MapAndroidClassName("slider"));

        var checkbox = new AccessibilityNodeSnapshot
        {
            Id = "cb1",
            Role = "checkbox",
            Name = "Remember me",
            States = new[] { "checked" },
            Actions = new[] { AccessibilityActionKind.Toggle, AccessibilityActionKind.Focus },
        };
        Assert.True(MobileAccessibilityMapping.IsCheckable(checkbox));
        Assert.True(MobileAccessibilityMapping.IsClickable(checkbox));
        Assert.True(MobileAccessibilityMapping.IsFocusable(checkbox));
        Assert.True(MobileAccessibilityMapping.HasState(checkbox, "checked"));
        Assert.False(MobileAccessibilityMapping.IsEditable(checkbox));

        var liveNode = new AccessibilityNodeSnapshot
        {
            Id = "toast",
            Role = "status",
            Value = "Saved",
            LiveRegion = AccessibilityPoliteness.Polite,
        };
        Assert.Equal("Saved", MobileAccessibilityMapping.BuildLiveRegionAnnouncement(liveNode));

        Assert.True(MobileAccessibilityMapping.IsRightToLeftAt("مرحبا بالعالم", 0));
        Assert.True(MobileAccessibilityMapping.IsRightToLeftAt("שלום", 1));
        Assert.False(MobileAccessibilityMapping.IsRightToLeftAt("Hello world", 0));
    }

    [Fact]
    public void Ios_hover_and_trackpad_scroll_map_to_mouse_and_precise_wheel_events()
    {
        Assert.True(IosInputMapping.TryCreateHoverEvent(
            IosInputMapping.GestureStateBegan, 40, 60, IosInputMapping.ModifierShift, 1.5, out var enter));
        Assert.Equal(RawPointerEventType.Enter, enter.Type);
        Assert.Equal(PointerType.Mouse, enter.Device);
        Assert.Equal(KeyModifiers.Shift, enter.Modifiers);
        Assert.Equal(40f, enter.Position.X);

        Assert.True(IosInputMapping.TryCreateHoverEvent(
            IosInputMapping.GestureStateChanged, 45, 62, 0, 1.6, out var move));
        Assert.Equal(RawPointerEventType.Move, move.Type);

        Assert.True(IosInputMapping.TryCreateHoverEvent(
            IosInputMapping.GestureStateEnded, 45, 62, 0, 1.7, out var leave));
        Assert.Equal(RawPointerEventType.Leave, leave.Type);

        Assert.True(IosInputMapping.TryCreateTrackpadScrollEvent(
            IosInputMapping.GestureStateChanged, 100, 120, 4.5, -12.0, IosInputMapping.ModifierCommand, 2.0, out var wheel));
        Assert.Equal(RawPointerEventType.Wheel, wheel.Type);
        Assert.Equal(PointerType.Mouse, wheel.Device);
        Assert.Equal(WheelDeltaMode.Pixel, wheel.WheelDeltaMode);
        Assert.True(wheel.PreciseWheel);
        Assert.Equal(ScrollPhase.Changed, wheel.ScrollPhase);
        Assert.Equal(4.5f, wheel.WheelDeltaX);
        Assert.Equal(-12.0f, wheel.WheelDeltaY);
        Assert.Equal(KeyModifiers.Meta, wheel.Modifiers);
    }

    [Fact]
    public void Mobile_service_contracts_and_autofill_content_types_work()
    {
        Assert.True(typeof(IHapticsService).IsInterface);
        Assert.True(typeof(IShareService).IsInterface);
        Assert.True(typeof(IAppActivationService).IsInterface);
        Assert.True(typeof(ISystemBarsService).IsInterface);

        var emptyShare = new ShareRequest();
        Assert.True(emptyShare.IsEmpty);
        var textShare = new ShareRequest { Text = "hello", Uri = new Uri("https://example.com") };
        Assert.False(textShare.IsEmpty);

        var activation = new AppActivationArgs(AppActivationKind.Uri, new Uri("awaui://open/item/42"));
        Assert.Equal(AppActivationKind.Uri, activation.Kind);
        Assert.Equal("awaui://open/item/42", activation.Uri!.AbsoluteUri);
        Assert.Empty(activation.Files);

        var newPwd = new TextInputOptions(TextInputContentType.NewPassword);
        Assert.True(newPwd.IsPassword);
        Assert.False(newPwd.AutoCorrect);

        var otp = new TextInputOptions(TextInputContentType.OneTimeCode);
        Assert.False(otp.IsPassword);
        Assert.Equal(TextInputContentType.OneTimeCode, otp.ContentType);
    }
}
