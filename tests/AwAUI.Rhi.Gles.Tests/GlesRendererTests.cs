using AwAUI.Rhi.Gles;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>后端选择的纯逻辑（环境变量覆盖）。</summary>
public class GlesRendererTests
{
    [Theory]
    [InlineData("software", true)]
    [InlineData(" SOFTWARE ", true)]
    [InlineData("gpu", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Software_override_is_recognized(string? value, bool expected)
    {
        Assert.Equal(expected, GlesRenderer.SoftwareForced(value));
    }

    [Fact]
    public void Environment_variable_name_matches_the_metal_backend()
    {
        Assert.Equal("AWAUI_RENDERER", GlesRenderer.EnvironmentVariable);
    }
}
