using System;

namespace AwAUI.UI;

/// <summary>
/// 一个轴上的滚动度量（<see cref="ScrollPhysics"/> 的输入）。偏移量的约定：0 为内容起点，增大 = 内容向上 / 向左移动。
/// </summary>
public readonly struct ScrollMetrics
{
    public ScrollMetrics(double pixels, double minScrollExtent, double maxScrollExtent, double viewportDimension)
    {
        Pixels = pixels;
        MinScrollExtent = minScrollExtent;
        MaxScrollExtent = Math.Max(minScrollExtent, maxScrollExtent);
        ViewportDimension = Math.Max(0, viewportDimension);
    }

    /// <summary>当前偏移（可能越界）。</summary>
    public double Pixels { get; }

    /// <summary>最小偏移（通常为 0）。</summary>
    public double MinScrollExtent { get; }

    /// <summary>最大偏移（内容尺寸 − 视口尺寸，不小于 <see cref="MinScrollExtent"/>）。</summary>
    public double MaxScrollExtent { get; }

    /// <summary>视口在该轴上的尺寸。</summary>
    public double ViewportDimension { get; }

    /// <summary>当前是否越界。</summary>
    public bool OutOfRange => Pixels < MinScrollExtent || Pixels > MaxScrollExtent;

    /// <summary>越过起点（&gt; 0）或终点（&lt; 0）的距离；未越界为 0。</summary>
    public double Overscroll => Pixels < MinScrollExtent ? MinScrollExtent - Pixels : Pixels > MaxScrollExtent ? MaxScrollExtent - Pixels : 0;

    public ScrollMetrics WithPixels(double pixels) => new(pixels, MinScrollExtent, MaxScrollExtent, ViewportDimension);
}

/// <summary>越界的呈现方式。</summary>
public enum OverscrollMode : byte
{
    /// <summary>不越界。</summary>
    None,

    /// <summary>内容整体越界再弹回（Windows、iOS）。</summary>
    Bounce,

    /// <summary>边缘拉伸（Android 12+）：逻辑偏移停在边界，只缩放内容。</summary>
    Stretch,

    /// <summary>边缘辉光（旧版 Android）。目前只作为声明，绘制层未实现。</summary>
    Glow,
}

/// <summary>
/// 滚动物理（design/21「滚动物理」）：把拖动位移换算成实际位移、松手后给出运动模拟。
/// 实现必须是无副作用的纯计算：<see cref="Simulation"/> 将来会交给渲染线程逐帧求值（design/18）；目前在 UI 线程上按帧时钟求值。
/// 所有位移与速度都是「偏移量」的单位（逻辑像素、逻辑像素每秒；正值 = 偏移增大）。
/// </summary>
public abstract class ScrollPhysics
{
    /// <summary>保持在边界内，仍允许正常滚动和惯性。</summary>
    public static ScrollPhysics None { get; } = new DesktopPhysics();

    /// <summary>Windows 和 Linux 默认的越界平移，最大位移为该轴视口尺寸的 10%。</summary>
    public static ScrollPhysics Overpan { get; } = new OverpanPhysics();

    /// <summary>macOS 和 iOS 默认的橡皮筋效果，松手或惯性撞到边界时弹回。</summary>
    public static ScrollPhysics Elastic { get; } = new BouncingPhysics();

    /// <summary>Android 默认的内容拉伸，逻辑偏移保持在范围内，惯性沿用 Android 样条。</summary>
    public static ScrollPhysics Stretch { get; } = new ClampingPhysics();

    /// <summary>拖动中：把手指位移 <paramref name="delta"/>（换算成偏移的增量）换算成实际施加的增量（越界时加阻尼，不允许越界时截断）。</summary>
    public abstract double ApplyDrag(in ScrollMetrics m, double delta);

    /// <summary>松手后：返回一段运动模拟（惯性、回弹）；返回 null 表示立即停止（越界时也必须给出回到范围内的模拟）。</summary>
    public abstract Simulation? CreateFling(in ScrollMetrics m, double velocity);

    /// <summary>是否允许越界，以及越界的呈现方式。</summary>
    public abstract OverscrollMode Overscroll { get; }

    /// <summary>低于它的松手速度不产生惯性（逻辑像素每秒）。</summary>
    public virtual float MinFlingVelocity => 50f;

    /// <summary>松手速度的上限（逻辑像素每秒）。</summary>
    public virtual float MaxFlingVelocity => 8000f;

    static readonly ScrollAnimation s_defaultPreciseWheelAnimation =
        new(TimeSpan.FromMilliseconds(DesktopPhysics.PreciseWheelDefaultMs), ScrollEasing.Linear);

    /// <summary>
    /// 返回普通鼠标滚轮（按格滚动）的平滑动画参数（时长与缓动曲线）。
    /// 默认为 <see cref="ScrollAnimation.DefaultWheel"/>（140 ms，<see cref="ScrollEasing.EaseOut"/>）。
    /// 返回的 <see cref="ScrollAnimation.Duration"/> ≤ 0 表示立即跳到目标。
    /// </summary>
    public virtual ScrollAnimation GetWheelAnimation() => ScrollAnimation.DefaultWheel;

    /// <summary>
    /// 返回无相位精确滚轮（高分辨率滚轮、远程桌面等）的帧间插值动画参数。
    /// <paramref name="elapsedMs"/> 为距上一次精确滚轮事件的时间间隔（毫秒）；没有前序事件（首事件）时为
    /// <see cref="double.PositiveInfinity"/>。默认在间隔处于 (0, 80] ms 时按间隔钳制到 [8, 50] ms 线性插值，
    /// 否则取 16 ms 线性插值。浏览器的首个和高频像素事件直接跟随。返回的 <see cref="ScrollAnimation.Duration"/> ≤ 0 表示立即跳到目标。
    /// </summary>
    public virtual ScrollAnimation GetPreciseWheelAnimation(double elapsedMs) =>
        OperatingSystem.IsBrowser() ? BrowserPreciseWheelAnimation(elapsedMs, 0) : DefaultPreciseWheelAnimation(elapsedMs);

    internal static ScrollAnimation BrowserPreciseWheelAnimation(double elapsedMs, double previousMs)
    {
        // DOM 已包含系统惯性。首包和高频输入直接跟随，只有较慢的输入才需要在两帧间补点。
        // 用相邻两次间隔的均值抵消主线程忙时出现的一长一短。25 ms 位于 60 Hz 和 30 Hz 的周期中间。
        if (!(elapsedMs > 0 && elapsedMs <= DesktopPhysics.PreciseWheelNewGestureMs)) return ScrollAnimation.Instant;
        if (previousMs > 0 && previousMs <= DesktopPhysics.PreciseWheelNewGestureMs)
            elapsedMs = (previousMs + elapsedMs) * 0.5;
        return elapsedMs <= 25 ? ScrollAnimation.Instant : DefaultPreciseWheelAnimation(elapsedMs);
    }

    internal static ScrollAnimation DefaultPreciseWheelAnimation(double elapsedMs)
    {
        if (!(elapsedMs > 0 && elapsedMs <= DesktopPhysics.PreciseWheelNewGestureMs))
            return s_defaultPreciseWheelAnimation;
        double ms = Math.Clamp(elapsedMs, DesktopPhysics.PreciseWheelMinMs, DesktopPhysics.PreciseWheelMaxMs);
        return ms == DesktopPhysics.PreciseWheelDefaultMs
            ? s_defaultPreciseWheelAnimation
            : new ScrollAnimation(TimeSpan.FromMilliseconds(ms), ScrollEasing.Linear);
    }

    /// <summary>把速度钳制到 [−<see cref="MaxFlingVelocity"/>, <see cref="MaxFlingVelocity"/>]，低于 <see cref="MinFlingVelocity"/> 时为 0。</summary>
    protected double ClampVelocity(double velocity)
    {
        if (double.IsNaN(velocity) || double.IsInfinity(velocity)) return 0;
        if (Math.Abs(velocity) < MinFlingVelocity) return 0;
        return Math.Max(-MaxFlingVelocity, Math.Min(MaxFlingVelocity, velocity));
    }

    /// <summary>不越界的拖动：截断到 [min, max]（已经越界时只允许向范围内移动）。</summary>
    protected static double ClampDrag(in ScrollMetrics m, double delta)
    {
        double target = m.Pixels + delta;
        double lo = Math.Min(m.MinScrollExtent, m.Pixels), hi = Math.Max(m.MaxScrollExtent, m.Pixels);
        target = Math.Max(lo, Math.Min(hi, target));
        if (m.Pixels >= m.MinScrollExtent && target < m.MinScrollExtent) target = m.MinScrollExtent;
        if (m.Pixels <= m.MaxScrollExtent && target > m.MaxScrollExtent) target = m.MaxScrollExtent;
        return target - m.Pixels;
    }
}

/// <summary>
/// Windows 风格的边缘平移。按普通 ScrollViewer（未启用缩放）的视口比例限制越界，
/// 触摸和精密触控板共用一条曲线，抬手与惯性撞边使用相同的回位节奏。
/// </summary>
internal sealed class OverpanPhysics : ScrollPhysics
{
    // 回位从静止开始，100/200ms 约剩 35%/5%。在位移和速度进入容差时直接落在边界。
    static readonly SpringDescription s_spring = SpringDescription.WithDampingRatio(0.5f, 220.5f, 0.92f);
    const double Fraction = 0.1;

    public override OverscrollMode Overscroll => OverscrollMode.Bounce;

    public override double ApplyDrag(in ScrollMetrics m, double delta)
    {
        if (!double.IsFinite(delta) || delta == 0) return 0;
        double target = m.Pixels + delta;
        if (!m.OutOfRange && target >= m.MinScrollExtent && target <= m.MaxScrollExtent) return delta;

        double viewport = m.ViewportDimension;
        if (!(viewport > 0) || !double.IsFinite(viewport)) return ClampDrag(m, delta);
        double limit = viewport * Fraction;
        if (m.OutOfRange)
        {
            // 先还原手指累计距离，反向时可在一个输入包内消掉越界再继续正常滚动。
            // 撞边或视口缩小后位移可以接近极限，反函数的入参不能到达 ±1。
            double edge = Math.Clamp(m.Pixels, m.MinScrollExtent, m.MaxScrollExtent);
            double ratio = Math.Clamp((m.Pixels - edge) / limit, -0.999999, 0.999999);
            target = edge + viewport * 0.5 * Math.Atanh(ratio) + delta;
            if (target >= m.MinScrollExtent && target <= m.MaxScrollExtent) return target - m.Pixels;
        }
        double bound = Math.Clamp(target, m.MinScrollExtent, m.MaxScrollExtent);
        return bound - m.Pixels + limit * Math.Tanh(2 * (target - bound) / viewport);
    }

    public override Simulation? CreateFling(in ScrollMetrics m, double velocity)
    {
        velocity = ClampVelocity(velocity);
        double limit = m.ViewportDimension > 0 && double.IsFinite(m.ViewportDimension) ? m.ViewportDimension * Fraction : 0;
        if (m.OutOfRange) return EdgeMotion.Return(m, velocity, s_spring, limit);
        if (velocity == 0) return null;

        // 这组弹簧从边界以单位初速度出发，峰值约为 0.0185。限制碰撞速度而非逐帧截断位置。
        double maxImpact = limit * 53;
        // 已在边界上向外甩时，直接进入回弹，省去持续时间为零的摩擦段和组合模拟。
        if (m.Pixels == (velocity > 0 ? m.MaxScrollExtent : m.MinScrollExtent))
            return new SpringSimulation(s_spring, m.Pixels, m.Pixels, Math.Clamp(velocity, -maxImpact, maxImpact));
        return new BouncingScrollSimulation(m.Pixels, velocity, m.MinScrollExtent, m.MaxScrollExtent,
            s_spring, BouncingPhysics.Drag, maxImpact);
    }
}

/// <summary>
/// iOS 风格：拖动越界时施加渐进阻尼；惯性按指数衰减，到边界后转为弹簧回弹。
/// </summary>
public sealed class BouncingPhysics : ScrollPhysics
{
    /// <summary>每秒速度保留的比例（UIScrollView 的 0.998 每毫秒 → 0.135 每秒）。</summary>
    public const float Drag = 0.135f;

    /// <summary>临界阻尼回弹，静止松手不越过目标。</summary>
    public static readonly SpringDescription Spring = SpringDescription.WithDampingRatio(0.5f, 200f, 1f);

    /// <summary>撞到边界时转交给弹簧的最大速度。</summary>
    public const float MaxSpringTransferVelocity = 5000f;

    public override OverscrollMode Overscroll => OverscrollMode.Bounce;

    static double Limit(double viewport) => Math.Max(1, viewport * 0.5);

    public override double ApplyDrag(in ScrollMetrics m, double delta) =>
        EdgeMotion.Drag(m, delta, Limit(m.ViewportDimension), 0.60);

    public override Simulation? CreateFling(in ScrollMetrics m, double velocity)
    {
        velocity = ClampVelocity(velocity);
        if (velocity == 0 && !m.OutOfRange) return null;
        double limit = Limit(m.ViewportDimension);
        if (m.OutOfRange)
            return EdgeMotion.Return(m, velocity, Spring, limit);
        return new BouncingScrollSimulation(m.Pixels, velocity, m.MinScrollExtent, m.MaxScrollExtent,
            Spring, Drag, Math.Min(MaxSpringTransferVelocity, limit * 12));
    }
}

/// <summary>
/// Android 风格：不越界，惯性用 Android <c>OverScroller</c> 的样条减速曲线（Flutter <c>ClampingScrollSimulation</c> 的拟合），到边界即停。
/// 触摸或触控板越界时由滚动容器单独绘制 <see cref="OverscrollMode.Stretch"/>，不改变逻辑偏移。
/// </summary>
public sealed class ClampingPhysics : ScrollPhysics
{
    /// <summary>滚动摩擦（ViewConfiguration.getScrollFriction）。</summary>
    public const float Friction = 0.015f;

    public override OverscrollMode Overscroll => OverscrollMode.Stretch;

    public override double ApplyDrag(in ScrollMetrics m, double delta) =>
        double.IsNaN(delta) || double.IsInfinity(delta) ? 0 : ClampDrag(m, delta);

    public override Simulation? CreateFling(in ScrollMetrics m, double velocity)
    {
        if (m.OutOfRange)
            return new ClampedSimulation(new SpringSimulation(BouncingPhysics.Spring, m.Pixels, m.Pixels < m.MinScrollExtent ? m.MinScrollExtent : m.MaxScrollExtent, 0),
                double.NegativeInfinity, double.PositiveInfinity);
        velocity = ClampVelocity(velocity);
        if (velocity == 0) return null;
        if ((velocity < 0 && m.Pixels <= m.MinScrollExtent) || (velocity > 0 && m.Pixels >= m.MaxScrollExtent)) return null;
        return new ClampedSimulation(new ClampingScrollSimulation(m.Pixels, velocity, Friction), m.MinScrollExtent, m.MaxScrollExtent);
    }
}

/// <summary>
/// 桌面：不越界。滚轮的平滑动画与触控板跟随由滚动系统处理（触控板有系统惯性相位时不叠加自己的惯性）；
/// 触摸屏拖动松手后的惯性沿用 <see cref="ClampingPhysics"/> 的样条曲线。
/// 可派生本类并重写 <see cref="ScrollPhysics.GetWheelAnimation"/> / <see cref="ScrollPhysics.GetPreciseWheelAnimation"/>
/// 以定制滚轮滚动的时长与缓动曲线。
/// </summary>
public class DesktopPhysics : ScrollPhysics
{
    /// <summary>单格滚轮平滑动画的默认时长（毫秒）；动画进行中的新增量叠加到目标上并重新计时。</summary>
    public const double WheelAnimationMs = 140;

    /// <summary>无相位精确滚轮（高分辨率滚轮、远程桌面等）的默认、最短、最长帧间插值时长（毫秒）。</summary>
    public const double PreciseWheelDefaultMs = 16, PreciseWheelMinMs = 8, PreciseWheelMaxMs = 50;

    /// <summary>两次无相位精确滚轮事件间隔超过它（毫秒）时视为新手势，避免停顿后用一个很长的动画追赶。</summary>
    public const double PreciseWheelNewGestureMs = 80;

    static readonly ClampingPhysics s_clamping = new();

    public override OverscrollMode Overscroll => OverscrollMode.None;

    public override double ApplyDrag(in ScrollMetrics m, double delta) =>
        double.IsNaN(delta) || double.IsInfinity(delta) ? 0 : ClampDrag(m, delta);

    public override Simulation? CreateFling(in ScrollMetrics m, double velocity) => s_clamping.CreateFling(m, velocity);
}
