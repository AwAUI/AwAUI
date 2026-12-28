using System;

namespace AwAUI.Platform;

/// <summary>
/// 平台提供的单调时间源与定时回调服务，经 <see cref="WindowImpl.GetFeature{T}"/> 或
/// <see cref="PlatformBackend.GetService{T}"/> 获取；在 UI 线程上读取与触发。
/// <para>
/// 确定性平台（如 <c>HeadlessPlatform</c>）实现此接口，使 CSS 过渡、动画、定时器与 <c>RunFrame()</c>
/// 共享同一条虚拟时间线，不再依赖墙上时钟或线程池定时器。
/// </para>
/// </summary>
public interface IPlatformClock
{
    /// <summary>当前单调时间。</summary>
    TimeSpan Now { get; }

    /// <summary>在 <paramref name="delay"/> 之后于 UI 线程调用 <paramref name="callback"/> 一次；释放返回值可取消。</summary>
    IDisposable Schedule(TimeSpan delay, Action callback);
}
