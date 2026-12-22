using AwAUI.Tests.Shared;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>OpenGL ES 上跨帧复用背景模糊与大阴影（见 <see cref="RetainedTargetScenarios"/>）。</summary>
public class GlesRetainedTargetTests
{
    [GlesFact]
    public void Static_page_reuses_the_blur() =>
        GlesTestSupport.Run(() => RetainedTargetScenarios.Static_page_reuses_the_blur(GlesTestSupport.Backend.Device));

    [GlesFact]
    public void Any_change_behind_the_glass_is_picked_up() =>
        GlesTestSupport.Run(() => RetainedTargetScenarios.Any_change_behind_the_glass_is_picked_up(GlesTestSupport.Backend.Device));

    [GlesFact]
    public void Trimmed_memory_renders_again() =>
        GlesTestSupport.Run(() => RetainedTargetScenarios.Trimmed_memory_renders_again(GlesTestSupport.Backend.Device));

    [GlesFact]
    public void Large_shadow_is_rendered_once() =>
        GlesTestSupport.Run(() => RetainedTargetScenarios.Large_shadow_is_rendered_once(GlesTestSupport.Backend.Device));

    [GlesFact]
    public void Animated_shadow_does_not_fill_the_atlas() =>
        GlesTestSupport.Run(() => RetainedTargetScenarios.Animated_shadow_does_not_fill_the_atlas(GlesTestSupport.Backend.Device));
}
