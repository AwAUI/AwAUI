using System;

namespace AwAUI.Platform;

/// <summary>
/// 平台地址栏 / 历史记录服务抽象（例如浏览器 <c>window.history</c> 与 <c>window.location</c>）。
/// 经 <see cref="PlatformBackend.GetService{T}"/> 或 <see cref="PlatformBackend.LocationHistory"/> 查询；
/// 不支持地址栏的桌面/移动端后端返回 null，由路由层自动回退到内存历史。
/// </summary>
public abstract class LocationHistoryService
{
    /// <summary>读取当前原始位置字符串（在浏览器中为 <c>pathname + search + hash</c>）。</summary>
    public abstract string CurrentLocation { get; }

    /// <summary>外部导航（例如浏览器前进/后退按钮或手动修改地址栏/Hash）触发时在 UI 主线程通知。</summary>
    public abstract event Action<string>? LocationChanged;

    /// <summary>压入一条新的历史记录并更新地址栏。</summary>
    public abstract void Push(string location);

    /// <summary>替换当前历史记录条目并更新地址栏。</summary>
    public abstract void Replace(string location);

    /// <summary>按步长在历史记录中前进或后退（负数后退，正数前进）。</summary>
    public abstract void Go(int delta);
}
