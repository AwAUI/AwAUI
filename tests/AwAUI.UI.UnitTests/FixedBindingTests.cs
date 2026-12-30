using System.Globalization;

namespace AwAUI.UI.UnitTests;

public sealed class FixedBindingTests
{
    [Fact]
    public void Invariant_fixed_writes_match_the_runtime_at_rounding_and_range_boundaries()
    {
        var text = new TextElement();
        var random = new Random(1245);
        double value = 0;
        for (int places = 0; places <= 9; places++)
        {
            string format = (places % 2 == 0 ? "F" : "f") + places;
            var write = DirectBinding.CreateFormattedWriter(() => value, format);
            void Check(double input)
            {
                value = input;
                write(text);
                Assert.Equal(value.ToString(format, CultureInfo.InvariantCulture), text.Content);
            }
            double scale = Math.Pow(10, places);
            foreach (double number in new[] { 0d, double.Epsilon, 0.125, 0.375, 1.005, 9.9999,
                12.5 / scale, 123.5 / scale, Math.ScaleB(1d, 50) / scale, double.MaxValue,
                double.PositiveInfinity, double.NaN })
                foreach (double adjacent in new[] { number, double.BitDecrement(number), double.BitIncrement(number) })
                {
                    Check(adjacent);
                    Check(-adjacent);
                }
            for (int i = 0; i < 1000; i++)
            {
                long whole = random.NextInt64(-1L << 50, 1L << 50);
                Check((whole + random.NextDouble()) / scale);
                Check((whole + 0.5) / scale);
            }
        }
    }

    [Fact]
    public void Writer_preserves_custom_separators_formats_and_single_getter_evaluation()
    {
        var text = new TextElement();
        var info = new NumberFormatInfo { NegativeSign = "*", NumberDecimalSeparator = "," };
        int calls = 0;
        double Next() { calls++; return -12.25; }
        DirectBinding.CreateFormattedWriter(Next, "F2", info)(text);
        Assert.Equal("*12,25", text.Content);
        DirectBinding.CreateFormattedWriter(Next, "0.000")(text);
        Assert.Equal("-12.250", text.Content);
        DirectBinding.CreateFormattedWriter(Next, "F2", CultureInfo.InvariantCulture)(text);
        Assert.Equal("-12.25", text.Content);
        Assert.Equal(3, calls);
    }
}
