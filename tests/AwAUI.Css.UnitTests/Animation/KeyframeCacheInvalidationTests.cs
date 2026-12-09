namespace AwAUI.Css.UnitTests.Animation;

/// <summary>
/// 关键帧帧样式缓存必须随基础样式的任何变化失效：关键帧里的 var() / inherit / currentColor
/// 依赖的不只是字号、行高、方向、颜色。
/// </summary>
public class KeyframeCacheInvalidationTests
{
    [Fact]
    public void Keyframe_var_follows_custom_property_change_mid_animation()
    {
        var h = new AnimationHarness(
            "@keyframes k { from { background-color: var(--c) } to { background-color: var(--c) } }" +
            " .a { animation: k 1s linear; --c: red } .b { --c: blue }", "a");
        h.Resolve(0);
        Assert.Equal("rgb(255, 0, 0)", h.Text("background-color"));

        h.SetClasses("a b", 0.5);
        Assert.Equal("rgb(0, 0, 255)", h.Text("background-color"));
    }
}
