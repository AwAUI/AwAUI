using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Raster;

namespace AwAUI.RenderTests;

/// <summary>hue / saturation / color / luminosity 的像素级语义（W3C Compositing and Blending 1 §4.3.2）。</summary>
public class NonSeparableBlendTests
{
    public static IEnumerable<object[]> Modes => new[]
    {
        new object[] { BlendMode.Hue },
        new object[] { BlendMode.Saturation },
        new object[] { BlendMode.Color },
        new object[] { BlendMode.Luminosity },
    };

    [Theory]
    [MemberData(nameof(Modes))]
    public void Gray_source_over_opaque_blue_matches_the_specification(BlendMode mode)
    {
        var dst = new byte[] { 0, 0, 255, 255 };
        var src = new[] { new Vector4(0.5f, 0.5f, 0.5f, 1f) };
        var coverage = new[] { 1f };

        Blender.BlendRow(dst, bgra: false, src, coverage, mode);

        // 源无饱和度时 hue / saturation / color 都得到背景的亮度灰；luminosity 把蓝色拉到源亮度 0.5。
        var expected = mode == BlendMode.Luminosity
            ? new byte[] { 112, 112, 255, 255 }
            : new byte[] { 28, 28, 28, 255 };
        Assert.Equal(expected, dst);
    }

    [Fact]
    public void Hue_color_saturation_and_luminosity_are_distinct()
    {
        // 低饱和的红色源 + 纯蓝背景：四个模式必须给出四种可区分的颜色（并证明没有回退到 SrcOver）。
        var src = new Vector4(1f, 0.5f, 0.5f, 1f);
        var results = new List<byte[]>();
        foreach (var mode in new[] { BlendMode.Hue, BlendMode.Saturation, BlendMode.Color, BlendMode.Luminosity })
        {
            var dst = new byte[] { 0, 0, 255, 255 };
            Blender.BlendRow(dst, bgra: false, new[] { src }, new[] { 1f }, mode);
            results.Add(dst);
        }

        for (int i = 0; i < results.Count; i++)
        {
            Assert.NotEqual(new byte[] { 255, 128, 128, 255 }, results[i]); // SrcOver 回退的结果
            for (int j = i + 1; j < results.Count; j++)
                Assert.NotEqual(results[i], results[j]);
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Random_premultiplied_pixels_match_independent_reference(BlendMode mode)
    {
        var random = new Random(0x51A7 + (int)mode);
        for (int iteration = 0; iteration < 80; iteration++)
        {
            var source = RandomPremultiplied(random);
            int alphaByte = random.Next(256);
            byte dr = ScaledByte(random, alphaByte);
            byte dg = ScaledByte(random, alphaByte);
            byte db = ScaledByte(random, alphaByte);
            float da = alphaByte / 255f;

            var dst = new[] { dr, dg, db, (byte)alphaByte };
            var before = dst.ToArray();
            Blender.BlendRow(dst, bgra: false, new[] { source }, new[] { 1f }, mode);

            var d = new Vector4(before[0] / 255f, before[1] / 255f, before[2] / 255f, da);
            var expected = Reference(source, d, mode);
            var expectedBytes = new[] { ToByte(expected.X), ToByte(expected.Y), ToByte(expected.Z), ToByte(expected.W) };
            Assert.Equal(expectedBytes, dst);
        }

        static byte ScaledByte(Random random, int alpha) => (byte)(random.Next(256) * alpha / 255);
    }

    [Fact]
    public void Rendering_all_four_modes_reports_no_degradation()
    {
        var degraded = new List<string>();
        using var backend = new SoftwareRenderBackend();
        backend.Degraded += degraded.Add;
        using var target = backend.CreateOffscreenTarget(new PixelSize(32, 16), 1.0);
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 32, 16), Color.FromRgb(30, 80, 200));
        var modes = new[] { BlendMode.Hue, BlendMode.Saturation, BlendMode.Color, BlendMode.Luminosity };
        for (int i = 0; i < modes.Length; i++)
            dc.FillRect(new Rect(i * 8, 0, 8, 16), new Paint(Color.FromRgb(240, 160, 40), modes[i]));
        target.Render(dc.Finish(), new RenderOptions(Color.White));
        Assert.Empty(degraded);
    }

    // ---------------------------------------------------------------- 独立参考实现（只覆盖全覆盖单像素）

    static Vector4 Reference(Vector4 s, Vector4 d, BlendMode mode)
    {
        float sa = s.W, da = d.W;
        var cs = new Vector3(sa > 0 ? s.X / sa : 0, sa > 0 ? s.Y / sa : 0, sa > 0 ? s.Z / sa : 0);
        var cb = new Vector3(da > 0 ? d.X / da : 0, da > 0 ? d.Y / da : 0, da > 0 ? d.Z / da : 0);
        Vector3 b = mode switch
        {
            BlendMode.Hue => SetLum(SetSat(cs, Sat(cb)), Lum(cb)),
            BlendMode.Saturation => SetLum(SetSat(cb, Sat(cs)), Lum(cb)),
            BlendMode.Color => SetLum(cs, Lum(cb)),
            BlendMode.Luminosity => SetLum(cb, Lum(cs)),
            _ => cs,
        };
        return new Vector4(
            s.X * (1 - da) + d.X * (1 - sa) + sa * da * b.X,
            s.Y * (1 - da) + d.Y * (1 - sa) + sa * da * b.Y,
            s.Z * (1 - da) + d.Z * (1 - sa) + sa * da * b.Z,
            sa + da - sa * da);
    }

    static Vector4 RandomPremultiplied(Random random)
    {
        float a = (float)random.NextDouble();
        if (random.Next(4) == 0) a = 1f;
        return new Vector4((float)random.NextDouble() * a, (float)random.NextDouble() * a, (float)random.NextDouble() * a, a);
    }

    static float Lum(Vector3 c) => 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;
    static float Min(Vector3 c) => MathF.Min(c.X, MathF.Min(c.Y, c.Z));
    static float Max(Vector3 c) => MathF.Max(c.X, MathF.Max(c.Y, c.Z));
    static float Sat(Vector3 c) => Max(c) - Min(c);

    static Vector3 SetLum(Vector3 c, float l) => Clip(c + new Vector3(l - Lum(c)));

    static Vector3 Clip(Vector3 c)
    {
        float l = Lum(c), n = Min(c), x = Max(c);
        if (n < 0) c = new Vector3(l) + (c - new Vector3(l)) * (l / (l - n));
        if (x > 1) c = new Vector3(l) + (c - new Vector3(l)) * ((1 - l) / (x - l));
        return c;
    }

    static Vector3 SetSat(Vector3 c, float s)
    {
        float n = Min(c), x = Max(c);
        if (!(x > n)) return Vector3.Zero;
        float k = s / (x - n);
        return new Vector3(
            c.X == n ? 0 : c.X == x ? s : (c.X - n) * k,
            c.Y == n ? 0 : c.Y == x ? s : (c.Y - n) * k,
            c.Z == n ? 0 : c.Z == x ? s : (c.Z - n) * k);
    }

    static byte ToByte(float v)
    {
        v = v * 255f + 0.5f;
        return v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)v;
    }
}
