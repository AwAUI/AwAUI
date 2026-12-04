using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

public class MobileTextInputBehaviorTests
{
    [Fact]
    public void Readonly_input_exposes_is_readonly_in_text_input_options()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(320, 240) });
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);

        host.Mount(new Div
        {
            Children =
            {
                new Input { Id = "ro", ReadOnly = true, Value = "hello" },
            },
        });
        platform.RunFrame();

        var input = (InputElement)host.Root.RootElement.ById("ro");
        host.Root.FocusManager.Focus(input);
        platform.RunFrame();

        Assert.NotNull(host.Root.Input.TextInputTarget);
        Assert.True(input.TextInputClient.Options.IsReadOnly);
    }

    [Fact]
    public void Soft_keyboard_safe_area_increase_reveals_focused_input_in_scroll_container()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(320, 400) });
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);

        host.AddStyleSheet(StyleSheet.Parse("""
            #scroller { height: 400px; overflow-y: auto; }
            .spacer { height: 260px; }
            #field { height: 40px; }
            .tail { height: 300px; }
            """));
        host.Mount(new Div
        {
            Id = "scroller",
            Children =
            {
                new Div { Class = "spacer" },
                new Input { Id = "field", Value = "test" },
                new Div { Class = "tail" },
            },
        });
        platform.RunFrame();

        var scroller = host.Root.RootElement.ById("scroller");
        var field = (InputElement)host.Root.RootElement.ById("field");
        Assert.Equal(0, scroller.ScrollController.OffsetY);

        // 聚焦位于 y=260..300 的输入框：无软键盘时已在 400px 视口内，无需滚动
        host.Root.FocusManager.Focus(field);
        platform.RunFrame();
        Assert.Equal(0, scroller.ScrollController.OffsetY);

        // 模拟移动端软键盘弹出占去底部 200px（可见区域缩至 y=0..200）：应自动把输入框顶出键盘遮挡区
        window.SendSafeArea(new Thickness(0, 0, 0, 200));
        platform.RunFrame();

        Assert.True(scroller.ScrollController.OffsetY >= 100, $"Expected scroll offset >= 100, got {scroller.ScrollController.OffsetY}");
    }

    [Fact]
    public void Autocomplete_attributes_map_to_autofill_content_types()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(320, 240) });
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);

        var otpNode = new Input { Id = "otp" };
        otpNode.Attributes["autocomplete"] = "one-time-code";
        var userNode = new Input { Id = "user" };
        userNode.Attributes["autocomplete"] = "username";
        var newPwdNode = new Input { Id = "newpwd" };
        newPwdNode.Attributes["type"] = "password";
        newPwdNode.Attributes["autocomplete"] = "new-password";

        host.Mount(new Div { Children = { otpNode, userNode, newPwdNode } });
        platform.RunFrame();

        var otp = (InputElement)host.Root.RootElement.ById("otp");
        Assert.Equal(TextInputContentType.OneTimeCode, otp.TextInputClient.Options.ContentType);
        Assert.True(otp.TextInputClient.Options.IsSensitive);
        Assert.False(otp.TextInputClient.Options.ShowSuggestions);

        var user = (InputElement)host.Root.RootElement.ById("user");
        Assert.Equal(TextInputContentType.Username, user.TextInputClient.Options.ContentType);

        var newPwd = (InputElement)host.Root.RootElement.ById("newpwd");
        Assert.Equal(TextInputContentType.NewPassword, newPwd.TextInputClient.Options.ContentType);
        Assert.True(newPwd.TextInputClient.Options.IsPassword);
    }

    [Fact]
    public void Touch_swipe_starting_on_input_scrolls_container_instead_of_drag_selecting()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(320, 200) });
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);

        host.AddStyleSheet(StyleSheet.Parse("""
            #scroller { height: 200px; overflow-y: auto; }
            #field { height: 40px; width: 280px; }
            .tall { height: 600px; }
            """));
        host.Mount(new Div
        {
            Id = "scroller",
            Children =
            {
                new Input { Id = "field", Value = "hello world mobile form" },
                new Div { Class = "tall" },
            },
        });
        platform.RunFrame();

        var scroller = host.Root.RootElement.ById("scroller");
        var field = (InputElement)host.Root.RootElement.ById("field");

        // 在输入框上以 Touch 按下并向上滑动（滚动表单）
        var start = new Point(100, 20);
        window.SendPointer(new RawPointerEvent(
            RawPointerEventType.Down, PointerType.Touch, 1, start,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(10)));
        for (int i = 1; i <= 5; i++)
        {
            window.SendPointer(new RawPointerEvent(
                RawPointerEventType.Move, PointerType.Touch, 1, new Point(100, 20 - i * 16),
                PointerButtons.None, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(10 + i * 16)));
        }
        window.SendPointer(new RawPointerEvent(
            RawPointerEventType.Up, PointerType.Touch, 1, new Point(100, -60),
            PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(106)));
        platform.RunFrame();

        Assert.True(scroller.ScrollController.OffsetY > 0, $"Expected container to scroll, got OffsetY={scroller.ScrollController.OffsetY}");
        Assert.Equal(field.SelectionStart, field.SelectionEnd); // 未被误选文本
    }
}
