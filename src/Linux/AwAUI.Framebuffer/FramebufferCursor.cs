using System;
using AwAUI.Platform;

namespace AwAUI.Framebuffer;

internal static class FramebufferCursor
{
    // # 为深色轮廓，+ 为亮色填充，. 保留原画面。
    static readonly string[] Arrow =
    [
        "#", "##", "#+#", "#++#", "#+++#", "#++++#", "#+++++#",
        "#++++++#", "#+++++++#", "#++++++++#", "#+++++++++#",
        "#++++++++++#", "#+++++++++++#", "#++++++++++++#",
        "#+++++++++++++#", "#++++++++######", "#++++#+++#",
        "#++##.#+++#", "#+#...#+++#", "##.....#+++#",
        ".......#+++#", "........###",
    ];

    static readonly string[] Hand =
    [
        ".....###", "....#+++#", "....#+++#", "....#+++#", "....#+++#",
        "....#+++####", "....#+++#++####", "....#+++#++#++###",
        ".##.#+++#++#++#++#", "#++##++++++++++++#", "#+++#++++++++++++#",
        ".#+++++++++++++++#", "..#++++++++++++++#", "...#+++++++++++++#",
        "....#++++++++++++#", "....#+++++++++++#", ".....#++++++++++#",
        "......#++++++++#", "......#++++++++#", "......##########",
    ];

    public static ReadOnlySpan<string> Pixels(CursorShape shape) =>
        shape == CursorShape.Hand ? Hand : Arrow;

    public static PixelRect Bounds(Point p, CursorShape shape) => shape switch
    {
        CursorShape.None => default,
        CursorShape.Hand => new PixelRect((int)p.X - 6, (int)p.Y, 18, Hand.Length),
        _ => new PixelRect((int)p.X, (int)p.Y, 15, Arrow.Length),
    };
}
