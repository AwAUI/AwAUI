using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Gpu.Frame;

// 决定一个外阴影要不要烘焙成图集掩码。
internal sealed partial class FrameRecorder
{
    /// <summary>连续这么多帧都出现没见过的阴影时，视为阴影正在做动画。</summary>
    const int AnimatedShadowFrames = 3;

    const int MaxSeenShadows = 128;

    /// <summary>决定掩码内容的全部参数（颜色与整数平移无关）。</summary>
    readonly struct ShadowIdentity : IEquatable<ShadowIdentity>
    {
        readonly RoundRect _shape;
        readonly Vector4 _shadow;
        readonly Vector2 _scale;

        public ShadowIdentity(in BoxShadowCmd c, in Matrix3x2 ctm)
        {
            var r = c.Shape.Rect;
            float x = r.X * ctm.M11 + ctm.M31, y = r.Y * ctm.M22 + ctm.M32;
            _shape = new RoundRect(new Rect(x - MathF.Floor(x), y - MathF.Floor(y), r.Width, r.Height),
                c.Shape.TopLeft, c.Shape.TopRight, c.Shape.BottomRight, c.Shape.BottomLeft);
            _shadow = new Vector4(c.OffsetX, c.OffsetY, c.Blur, c.Spread);
            _scale = new Vector2(ctm.M11, ctm.M22);
        }

        public bool Equals(ShadowIdentity o) => _shadow == o._shadow && _scale == o._scale && _shape.Equals(o._shape);
        public override bool Equals(object? obj) => obj is ShadowIdentity o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(_shape, _shadow, _scale);
    }

    readonly Dictionary<ShadowIdentity, long> _seenShadows = new();
    long _newShadowFrame = long.MinValue / 2;
    int _newShadowStreak;

    /// <summary>
    /// 尺寸或小数位置逐帧变化的阴影（弹簧、缩放、小数滚动）每帧都是新掩码：在 CPU 上模糊、上传，用一次就作废，
    /// 还会很快挤满图集，把仍在使用的字形与图标淘汰掉。连续几帧都有新阴影时，没见过的先用解析着色器，停下来（再次出现）后才烘焙。
    /// </summary>
    bool ShouldBakeShadow(in BoxShadowCmd c, in Matrix3x2 ctm)
    {
        var identity = new ShadowIdentity(c, ctm);
        bool seen = _seenShadows.ContainsKey(identity);
        _seenShadows[identity] = _frame;
        if (seen) return true;
        if (_newShadowFrame != _frame)
        {
            // 允许隔一帧：同一后端可能轮流渲染两个窗口
            _newShadowStreak = _frame - _newShadowFrame <= 2 ? _newShadowStreak + 1 : 1;
            _newShadowFrame = _frame;
        }
        return _newShadowStreak < AnimatedShadowFrames;
    }

    void ClearSeenShadows()
    {
        _seenShadows.Clear();
        _newShadowStreak = 0;
        _newShadowFrame = long.MinValue / 2;
    }

    void PruneSeenShadows(long currentFrame)
    {
        if (_seenShadows.Count <= MaxSeenShadows) return;
        foreach (var (identity, lastSeen) in _seenShadows)
            if (currentFrame - lastSeen > 2) _seenShadows.Remove(identity);
    }
}
