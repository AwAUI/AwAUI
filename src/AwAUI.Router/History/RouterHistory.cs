using System;
using System.Collections.Generic;

namespace AwAUI.Router;

/// <summary>
/// 平台历史记录适配器抽象基类（符合 AwAUI 扩展点使用抽象类的规范）。
/// 桌面/移动端与测试使用 <see cref="MemoryRouterHistory"/>；浏览器平台可派生实现 History API 或 Hash 同步。
/// </summary>
public abstract class RouterHistory
{
    /// <summary>当前历史指针所在位置。</summary>
    public abstract string CurrentLocation { get; }

    /// <summary>是否可以后退。</summary>
    public abstract bool CanBack { get; }

    /// <summary>是否可以前进。</summary>
    public abstract bool CanForward { get; }

    /// <summary>外部（如浏览器前进/后退按钮或系统地址栏变更）触发位置变化时通知路由器。</summary>
    public abstract event Action<string>? ExternalLocationChanged;

    /// <summary>压入一条新的历史记录。</summary>
    public abstract void Push(string location);

    /// <summary>替换当前历史记录条目。</summary>
    public abstract void Replace(string location);

    /// <summary>按步长移动历史指针（负数后退，正数前进）。返回是否成功移动。</summary>
    public abstract bool Go(int delta);

    /// <summary>后退一步。</summary>
    public bool Back() => Go(-1);

    /// <summary>前进一步。</summary>
    public bool Forward() => Go(1);
}

/// <summary>
/// 内存历史记录实现：适用于 Desktop、Mobile、Headless 测试，以及不绑定浏览器地址栏的局部嵌入式路由。
/// </summary>
public sealed class MemoryRouterHistory : RouterHistory
{
    readonly List<string> _entries = new();
    int _index;

    /// <summary>创建内存历史记录。</summary>
    public MemoryRouterHistory(string initialLocation = "/")
    {
        _entries.Add(RouteLocation.Parse(initialLocation).FullPath);
        _index = 0;
    }

    /// <inheritdoc />
    public override string CurrentLocation => _entries[_index];

    /// <inheritdoc />
    public override bool CanBack => _index > 0;

    /// <inheritdoc />
    public override bool CanForward => _index < _entries.Count - 1;

    /// <summary>历史条目只读视图（供调试与测试断言）。</summary>
    public IReadOnlyList<string> Entries => _entries;

    /// <summary>当前历史索引。</summary>
    public int CurrentIndex => _index;

    /// <inheritdoc />
    public override event Action<string>? ExternalLocationChanged;

    /// <inheritdoc />
    public override void Push(string location)
    {
        string normalized = RouteLocation.Parse(location).FullPath;
        if (_index < _entries.Count - 1)
            _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
        _entries.Add(normalized);
        _index = _entries.Count - 1;
    }

    /// <inheritdoc />
    public override void Replace(string location)
    {
        string normalized = RouteLocation.Parse(location).FullPath;
        _entries[_index] = normalized;
    }

    /// <inheritdoc />
    public override bool Go(int delta)
    {
        int next = _index + delta;
        if (next < 0 || next >= _entries.Count) return false;
        _index = next;
        return true;
    }

    /// <summary>模拟外部历史跳转（例如测试浏览器 popstate）。</summary>
    public bool SimulateExternalGo(int delta)
    {
        if (!Go(delta)) return false;
        ExternalLocationChanged?.Invoke(CurrentLocation);
        return true;
    }

    /// <summary>模拟外部直接修改地址（例如用户编辑地址栏）。</summary>
    public void SimulateExternalNavigate(string location)
    {
        Push(location);
        ExternalLocationChanged?.Invoke(CurrentLocation);
    }
}

/// <summary>Hash 路由编解码工具（便于静态部署的浏览器应用把路由路径映射到 <c>#/...</c>）。</summary>
public static class HashUrlCodec
{
    /// <summary>将应用内路径编码为 Hash 片段（例如 <c>/users/1?a=2</c> → <c>#/users/1?a=2</c>）。</summary>
    public static string Encode(string location)
    {
        string normalized = RouteLocation.Parse(location).FullPath;
        return "#" + normalized;
    }

    /// <summary>将浏览器 <c>window.location.hash</c> 解码为应用内路由路径。</summary>
    public static string Decode(string? hash)
    {
        if (string.IsNullOrWhiteSpace(hash)) return "/";
        string raw = hash!.Trim();
        if (raw[0] == '#') raw = raw.Substring(1);
        return RouteLocation.Parse(raw).FullPath;
    }
}
