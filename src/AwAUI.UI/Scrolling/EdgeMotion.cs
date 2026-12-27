using System;

namespace AwAUI.UI;

/// <summary>拖动、精确滚动和惯性共用的边界响应。拉伸位移只进入绘制，不进入公开的滚动偏移。</summary>
internal static class EdgeMotion
{
    public const double MaxStretchFraction = 0.14;
    static readonly SpringDescription s_stretchSpring = SpringDescription.WithDampingRatio(0.5f, 215f, 0.94f);

    public static bool Enabled(ScrollPhysics physics) => physics.Overscroll is OverscrollMode.Bounce or OverscrollMode.Stretch;

    public static double Drag(in ScrollMetrics m, double delta, double limit, double response)
    {
        if (!double.IsFinite(delta) || delta == 0 || !double.IsFinite(limit) || limit <= 0 || !double.IsFinite(response) || response <= 0)
            return 0;
        double target = m.Pixels + delta;
        if (!m.OutOfRange && target >= m.MinScrollExtent && target <= m.MaxScrollExtent) return delta;

        double edge = Math.Clamp(m.Pixels, m.MinScrollExtent, m.MaxScrollExtent);
        double past = m.Pixels - edge;
        // 视口缩小等情况可能使已显示的越界量不小于上限：外拉不再增加，回拉直接向边界收拢，避免在渐近线附近锁死。
        if (Math.Abs(past) >= limit)
        {
            if (delta * past > 0) return 0;
            if ((target - edge) * past > 0) return delta;
            double inBound = Math.Clamp(target, m.MinScrollExtent, m.MaxScrollExtent);
            double excess = (target - inBound) * response;
            return inBound - m.Pixels + excess / (1 + Math.Abs(excess) / limit);
        }

        // 先反解已显示的位移，再按累计拖动距离求值。只阻尼越界部分；分包、合并和反向输入走同一曲线。
        double pull = past / (response * (1 - Math.Abs(past) / limit));
        target = edge + pull + delta;
        double bound = Math.Clamp(target, m.MinScrollExtent, m.MaxScrollExtent);
        double outside = (target - bound) * response;
        return bound - m.Pixels + outside / (1 + Math.Abs(outside) / limit);
    }

    static double StretchLimit(double viewport) =>
        double.IsFinite(viewport) && viewport > 0 ? Math.Max(1, viewport * MaxStretchFraction) : 1;

    // 仅内置 ClampingPhysics 需要补上视觉拉伸。自定义物理自行决定拖动阻尼和释放轨迹。
    public static double Apply(ScrollPhysics physics, in ScrollMetrics m, double delta) =>
        physics is ClampingPhysics
            ? Drag(m, delta, StretchLimit(m.ViewportDimension), 0.5)
            : physics.ApplyDrag(m, delta);

    public static SpringSimulation Return(in ScrollMetrics m, double velocity, SpringDescription spring, double limit)
    {
        double target = Math.Clamp(m.Pixels, m.MinScrollExtent, m.MaxScrollExtent);
        double past = m.Pixels - target;
        // 已经拉开时只保留能被弹簧吸收的速度，避免越拉越快或松手时穿过另一侧。
        double room = Math.Max(0, limit - Math.Abs(past));
        double speed = Math.Min(Math.Abs(velocity), 12 * (velocity * past > 0 ? room : Math.Abs(past)));
        return new SpringSimulation(spring, m.Pixels, target, Math.CopySign(speed, velocity));
    }

    public static Simulation? Release(ScrollPhysics physics, in ScrollMetrics m, double velocity)
    {
        if (physics is not ClampingPhysics) return physics.CreateFling(m, velocity);
        if (!double.IsFinite(velocity) || Math.Abs(velocity) < physics.MinFlingVelocity) velocity = 0;
        velocity = Math.Clamp(velocity, -physics.MaxFlingVelocity, physics.MaxFlingVelocity);
        double limit = StretchLimit(m.ViewportDimension);
        if (m.OutOfRange) return Return(m, velocity, s_stretchSpring, limit);
        if (velocity == 0) return null;

        // 样条单调，在松手时一次求出撞击时刻，跨帧、掉帧时也从相同的位置和速度开始拉伸。
        double edge = velocity > 0 ? m.MaxScrollExtent : m.MinScrollExtent;
        var spline = new ClampingScrollSimulation(m.Pixels, velocity);
        if ((spline.Position(spline.Duration) - edge) * velocity <= 0) return spline;
        double lo = 0, hi = spline.Duration;
        for (int i = 0; i < 20; i++)
        {
            double mid = (lo + hi) * 0.5;
            if ((spline.Position(mid) - edge) * velocity < 0) lo = mid;
            else hi = mid;
        }
        double speed = Math.Clamp(spline.Velocity(hi), -limit * 26, limit * 26);
        var spring = new SpringSimulation(s_stretchSpring, edge, edge, speed);
        return new BouncingScrollSimulation(spline, hi, spring);
    }
}
