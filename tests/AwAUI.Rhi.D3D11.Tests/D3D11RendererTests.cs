using AwAUI.Render;

namespace AwAUI.Rhi.D3D11.Tests;

/// <summary>
/// 组合根助手 <see cref="D3D11Renderer"/> 的平台无关行为：非 Windows 上明确不支持并回退到软件后端；
/// 环境变量选择是纯字符串逻辑。
/// </summary>
public class D3D11RendererTests
{
    [Fact]
    public void Environment_override_selects_software_backend()
    {
        Assert.True(D3D11Renderer.SoftwareForced("software"));
        Assert.True(D3D11Renderer.SoftwareForced("  SOFTWARE  "));
        Assert.False(D3D11Renderer.SoftwareForced("gpu"));
        Assert.False(D3D11Renderer.SoftwareForced(string.Empty));
        Assert.False(D3D11Renderer.SoftwareForced(null));
        Assert.Equal("AWAUI_RENDERER", D3D11Renderer.EnvironmentVariable);
    }

    [Fact]
    public void Unsupported_platform_reports_no_gpu_and_falls_back_to_software()
    {
        // Windows 上是否支持取决于驱动；此测试只约束其他平台（包括本仓库的 macOS/Linux 开发机）。
        if (OperatingSystem.IsWindows()) return;
        Assert.False(D3D11Renderer.IsSupported);
        Assert.Null(D3D11Renderer.TryCreate());
        using var backend = D3D11Renderer.Create(preferGpu: true);
        Assert.IsType<SoftwareRenderBackend>(backend);
    }
}
