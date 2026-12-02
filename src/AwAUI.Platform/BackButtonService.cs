using System;

namespace AwAUI.Platform;

/// <summary>
/// 平台返回键 / 返回手势的来源（Android 后退键、浏览器 popstate、桌面快捷键等）。
/// 平台实现只在主线程触发 <see cref="BackRequested"/>；导航层决定是返回上一页、拦截，还是让平台执行默认行为。
/// </summary>
/// <remarks>
/// 本接口只是接线点：各平台后端把系统事件桥接到它的工作留待平台实现完成（TODO）。
/// 桌面快捷键（例如 Alt+Left）也应先翻译成本事件，而不是直接调用导航 API。
/// </remarks>
public interface IBackButtonService
{
    /// <summary>平台请求返回。触发线程必须是 UI 主线程。</summary>
    event Action? BackRequested;
}
