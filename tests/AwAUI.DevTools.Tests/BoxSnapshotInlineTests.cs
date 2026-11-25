using AwAUI.Diagnostics.Json;

namespace AwAUI.DevTools.Tests;

/// <summary>盒模型面板的数据：<c>Layout.getBoxModel</c> 的 <c>inline</c> 字段（行内元素的逐行片段与起止间距，design/27 P3）。</summary>
public class BoxSnapshotInlineTests
{
    static JsonArray Quad(float l, float t, float r, float b) => new() { l, t, r, t, r, b, l, b };

    [Fact]
    public void Parses_inline_fragments_and_edges()
    {
        var o = new JsonObject
        {
            ["margin"] = Quad(0, 0, 50, 20), ["border"] = Quad(3, 0, 47, 20), ["padding"] = Quad(4, 1, 46, 19), ["content"] = Quad(8, 3, 42, 17),
            ["width"] = 44, ["height"] = 20,
            ["inline"] = new JsonObject
            {
                ["start"] = 8, ["end"] = 6.5,
                ["fragments"] = new JsonArray
                {
                    new JsonObject { ["border"] = Quad(3, 0, 47, 10), ["isStart"] = true, ["isEnd"] = false },
                    new JsonObject { ["border"] = Quad(0, 10, 20, 20), ["isStart"] = false, ["isEnd"] = true },
                },
            },
        };
        var b = BoxSnapshot.Parse(o)!;
        Assert.Equal(8, b.InlineStart);
        Assert.Equal(6.5f, b.InlineEnd);
        Assert.Equal(2, b.Fragments!.Count);
        Assert.Equal(44, b.Fragments[0].Width);
        Assert.True(b.Fragments[0].IsStart);
        Assert.True(b.Fragments[1].IsEnd);
        Assert.False(b.Fragments[1].IsStart);
        // 普通盒没有片段
        o.Remove("inline");
        Assert.Null(BoxSnapshot.Parse(o)!.Fragments);
    }
}
