using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// <c>caret-color</c>（CSS UI 4）：<c>auto</c> 沿用文字色，显式颜色 / <c>currentcolor</c> / <c>transparent</c>、
/// 继承、动态样式切换（含增量重绘）与多行输入框均按计算样式绘制插入点。
/// </summary>
[Collection(nameof(ShortcutConventionsCollection))]
public class CaretColorTests
{
    static (int X, int Y) CaretPixel(InputElement input)
    {
        var b = input.BoundingRect;
        return ((int)MathF.Round(b.X + input.CaretLocal.X),
            (int)MathF.Round(b.Y + input.CaretLocal.Y + input.CaretLocal.Height / 2));
    }

    static (byte R, byte G, byte B, byte A) At(byte[] pixels, int x, int y, int width)
    {
        int i = (y * width + x) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
    }

    static TextInputFixture SingleInput(string style, string? parentStyle = null, bool multiline = false) =>
        new(_ => new Div
        {
            Style = parentStyle,
            Children =
            {
                multiline
                    ? new TextArea
                    {
                        Id = "in",
                        CaretBlinkInterval = TimeSpan.Zero,
                        Style = "width: 120px; height: 32px; background-color: #ffffff; border: 0; padding: 4px; " + style,
                    }
                    : new Input
                    {
                        Id = "in",
                        CaretBlinkInterval = TimeSpan.Zero,
                        Style = "width: 120px; height: 32px; background-color: #ffffff; border: 0; padding: 4px; " + style,
                    },
            },
        }, "");

    [Fact]
    public void Auto_caret_color_uses_element_text_color()
    {
        var f = SingleInput("color: #0000ff;");
        f.Focus();
        var (x, y) = CaretPixel(f.Input());
        var px = At(f.Pixels(), x, y, 400);
        Assert.True(px.B > 230 && px.R < 20 && px.G < 20 && px.A == 255, $"expected blue caret, got {px}");

        var fExplicitAuto = SingleInput("color: #00aa00; caret-color: auto;");
        fExplicitAuto.Focus();
        var (x2, y2) = CaretPixel(fExplicitAuto.Input());
        var px2 = At(fExplicitAuto.Pixels(), x2, y2, 400);
        Assert.True(px2.G > 150 && px2.R < 20 && px2.B < 20 && px2.A == 255, $"expected green caret, got {px2}");
    }

    [Fact]
    public void Explicit_caret_color_overrides_text_color()
    {
        var f = SingleInput("color: #000000; caret-color: #ff0000;");
        f.Focus();
        var (x, y) = CaretPixel(f.Input());
        var px = At(f.Pixels(), x, y, 400);
        Assert.True(px.R > 230 && px.G < 20 && px.B < 20 && px.A == 255, $"expected red caret, got {px}");
    }

    [Fact]
    public void Currentcolor_follows_element_text_color()
    {
        var f = SingleInput("color: #0080ff; caret-color: currentcolor;");
        f.Focus();
        var (x, y) = CaretPixel(f.Input());
        var px = At(f.Pixels(), x, y, 400);
        Assert.True(px.R < 20 && px.G is >= 115 and <= 140 && px.B > 230 && px.A == 255, $"expected #0080ff caret, got {px}");
    }

    [Fact]
    public void Transparent_caret_color_hides_caret_while_keeping_caret_geometry()
    {
        var f = SingleInput("color: #000000; caret-color: transparent;");
        f.Focus();
        var input = f.Input();
        Assert.True(input.CaretLocal.Height > 0);
        var (x, y) = CaretPixel(input);
        var px = At(f.Pixels(), x, y, 400);
        Assert.True(px.R > 245 && px.G > 245 && px.B > 245 && px.A == 255, $"expected white background (no caret), got {px}");
    }

    [Fact]
    public void Inherited_and_dynamically_updated_caret_color_triggers_repaint()
    {
        var parentCaret = new State<string>("#ff0000");
        var f = new TextInputFixture(_ => new Div
        {
            Style = $"caret-color: {parentCaret.Value};",
            Children =
            {
                new Input
                {
                    Id = "in",
                    CaretBlinkInterval = TimeSpan.Zero,
                    Style = "width: 120px; height: 32px; color: #00cc00; background-color: #ffffff; border: 0; padding: 4px;",
                },
            },
        }, "");
        f.Focus();
        var input = f.Input();

        // 继承父元素的红色
        var (x, y) = CaretPixel(input);
        var red = At(f.Pixels(), x, y, 400);
        Assert.True(red.R > 230 && red.G < 20 && red.B < 20, $"expected red, got {red}");

        // 改为蓝色：样式 diff / 继承传播触发增量重绘
        parentCaret.Value = "#0000ff";
        f.Frame();
        var blue = At(f.Pixels(), x, y, 400);
        Assert.True(blue.B > 230 && blue.R < 20 && blue.G < 20, $"expected blue, got {blue}");

        // 改为 transparent：隐藏光标
        parentCaret.Value = "transparent";
        f.Frame();
        var hidden = At(f.Pixels(), x, y, 400);
        Assert.True(hidden.R > 245 && hidden.G > 245 && hidden.B > 245, $"expected white, got {hidden}");

        // 改为 auto：回退到输入框自身的绿色文字色
        parentCaret.Value = "auto";
        f.Frame();
        var green = At(f.Pixels(), x, y, 400);
        Assert.True(green.G > 180 && green.R < 20 && green.B < 20, $"expected green, got {green}");
    }

    [Fact]
    public void Multiline_input_respects_caret_color()
    {
        var f = SingleInput("color: #000000; caret-color: #ff00ff;", multiline: true);
        f.Focus();
        var (x, y) = CaretPixel(f.Input());
        var px = At(f.Pixels(), x, y, 400);
        Assert.True(px.R > 230 && px.G < 20 && px.B > 230 && px.A == 255, $"expected magenta caret, got {px}");
    }
}
