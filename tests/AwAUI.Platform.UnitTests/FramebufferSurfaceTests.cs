using AwAUI.Framebuffer;
using static AwAUI.Framebuffer.FramebufferNative;

namespace AwAUI.Platform.UnitTests;

public class FramebufferSurfaceTests
{
    static FbFixScreenInfo FixedInfo => new()
    {
        Type = FB_TYPE_PACKED_PIXELS, Visual = FB_VISUAL_TRUECOLOR, LineLength = 16,
    };

    static FbVarScreenInfo Bgra => new()
    {
        XRes = 2, YRes = 2, XResVirtual = 3, YResVirtual = 4, XOffset = 1, YOffset = 1,
        BitsPerPixel = 32,
        Red = new() { Offset = 16, Length = 8 },
        Green = new() { Offset = 8, Length = 8 },
        Blue = new() { Length = 8 },
        Transparent = new() { Offset = 24, Length = 8 },
    };

    [Theory]
    [InlineData(1, 2, 0, 0)] // planes
    [InlineData(0, 4, 0, 0)] // DIRECTCOLOR
    [InlineData(0, 2, 1, 0)] // grayscale
    [InlineData(0, 2, 0, 1)] // non-standard
    public void Rejects_unsupported_storage_and_visuals(uint type, uint visual, uint grayscale, uint nonStandard)
    {
        var variable = Bgra with { Grayscale = grayscale, NonStandard = nonStandard };
        var info = FixedInfo with { Type = type, Visual = visual };
        Assert.Throws<InvalidOperationException>(() => FramebufferSurface.Validate(variable, info, "test"));
    }

    [Fact]
    public void Rejects_reversed_bits_in_every_channel()
    {
        var v = Bgra;
        static void Reject(FbVarScreenInfo variable) =>
            Assert.Throws<InvalidOperationException>(() => FramebufferSurface.Validate(variable, FixedInfo, "test"));
        Reject(v with { Red = v.Red with { MsbRight = 1 } });
        Reject(v with { Green = v.Green with { MsbRight = 1 } });
        Reject(v with { Blue = v.Blue with { MsbRight = 1 } });
        Reject(v with { Transparent = v.Transparent with { MsbRight = 1 } });
    }

    [Fact]
    public void Maps_only_the_visible_rows_when_the_backend_does_not_pan()
    {
        var info = FixedInfo with { LineLength = 4096 };
        var variable = Bgra with { YResVirtual = 4, YOffset = 0 };
        Assert.Equal((nuint)(4096 * 2), FramebufferSurface.ComputeMappedLength(info, variable));
        Assert.Equal((nuint)(4096 * 4), FramebufferSurface.ComputeMappedLength(info,
            variable with { YOffset = 2 }));
    }

    [Fact]
    public unsafe void Hide_blanks_only_the_visible_rectangle_and_show_restores_the_latest_shadow()
    {
        FramebufferSurface.Validate(Bgra, FixedInfo, "test");
        const uint padding = 0x12345678;
        uint[] pixels = Enumerable.Repeat(padding, 16).ToArray();
        uint[] shadow = [0xff102030, 0xff405060, 0xff708090, 0xffa0b0c0];
        fixed (uint* mapped = pixels, source = shadow)
        {
            var page = new FramebufferPage(Bgra, FixedInfo, (nint)mapped, (nint)source);
            page.SetVisible(true);
            Assert.True(page.Present(page.Screen));
            Assert.Equal(shadow[0], pixels[5]);
            page.SetPointer(default, CursorShape.Arrow, false);
            page.SetVisible(false);
            page.SetPointer(default, CursorShape.None, false);
            Assert.Equal(0xff102030u, shadow[0]);
            shadow[3] = 0xffabcdef;
            Assert.False(page.Present(new PixelRect(1, 1, 1, 1)));
            const uint black = 0xff000000;
            Assert.Equal(new uint[]
            {
                padding, padding, padding, padding,
                padding, black, black, padding,
                padding, black, black, padding,
                padding, padding, padding, padding,
            }, pixels);
            page.SetVisible(true);
            Assert.Equal(shadow, new[] { pixels[5], pixels[6], pixels[9], pixels[10] });
        }
    }

    [Fact]
    public unsafe void Rgb565_uses_the_device_stride_for_blanking_and_restoring()
    {
        var variable = Bgra with
        {
            BitsPerPixel = 16,
            Red = new() { Offset = 11, Length = 5 },
            Green = new() { Offset = 5, Length = 6 },
            Blue = new() { Length = 5 },
            Transparent = default,
        };
        var info = FixedInfo with { LineLength = 8 };
        FramebufferSurface.Validate(variable, info, "test");
        ushort[] pixels = Enumerable.Repeat(ushort.MaxValue, 16).ToArray();
        uint* shadow = stackalloc uint[4] { 0xffff0000, 0xff00ff00, 0xff0000ff, 0xffffffff };
        fixed (ushort* mapped = pixels)
        {
            var page = new FramebufferPage(variable, info, (nint)mapped, (nint)shadow);
            page.SetVisible(true);
            page.Present(page.Screen);
            page.SetVisible(false);
            Assert.Equal(new ushort[] { 65535, 0, 0, 65535, 65535, 0, 0, 65535 }, pixels[4..12]);
            page.SetVisible(true);
            Assert.Equal(new ushort[] { 0xf800, 0x07e0, 0x001f, 0xffff },
                new[] { pixels[5], pixels[6], pixels[9], pixels[10] });
        }
    }

    [Fact]
    public unsafe void Xrgb8888_uses_direct_copy_and_blanks_visible_rectangle()
    {
        var variable = Bgra with { Transparent = default };
        FramebufferSurface.Validate(variable, FixedInfo, "test");
        const uint padding = 0x12345678;
        uint[] pixels = Enumerable.Repeat(padding, 16).ToArray();
        uint[] shadow = [0xff112233, 0xff445566, 0xff778899, 0xffaabbcc];
        fixed (uint* mapped = pixels, source = shadow)
        {
            var page = new FramebufferPage(variable, FixedInfo, (nint)mapped, (nint)source);
            page.SetVisible(true);
            Assert.True(page.Present(page.Screen));
            Assert.Equal(shadow, new[] { pixels[5], pixels[6], pixels[9], pixels[10] });
            page.SetVisible(false);
            Assert.Equal(new uint[] { padding, 0, 0, padding, padding, 0, 0, padding }, pixels[4..12]);
            page.SetVisible(true);
            Assert.Equal(shadow, new[] { pixels[5], pixels[6], pixels[9], pixels[10] });
        }
    }
}
