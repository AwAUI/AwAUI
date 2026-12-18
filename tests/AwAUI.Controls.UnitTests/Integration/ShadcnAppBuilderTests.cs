using AwAUI.Shadcn;
using AwAUI.UI;

namespace AwAUI.Controls.UnitTests.Integration;

public class ShadcnAppBuilderTests
{
    [Fact]
    public void UseShadcnTheme_declares_the_app_theme_and_keeps_the_builder_type_for_chaining()
    {
        string? previous = AppTheme.Current;
        try
        {
            AppTheme.Use(null);
            using var builder = new ProbeBuilder();

            ProbeBuilder chained = builder.UseShadcnTheme();

            Assert.Same(builder, chained);
            // 声明主题后，构建器的默认 Fluent 不再套用
            Assert.Equal(ShadcnTheme.ThemeName, AppTheme.Current);
        }
        finally
        {
            AppTheme.Use(previous);
        }
    }

    sealed class ProbeBuilder : AppBuilder<ProbeBuilder>;
}
