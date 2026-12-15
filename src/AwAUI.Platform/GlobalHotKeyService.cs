using System;

namespace AwAUI.Platform;

/// <summary>全局快捷键组合（物理按键 + 修饰键，design/59，D95）。</summary>
public readonly record struct GlobalHotKeyGesture(PhysicalKey Key, KeyModifiers Modifiers)
{
    /// <summary>按固定顺序（Control、Alt、Shift、Meta）输出，例如 <c>Control+Shift+KeyA</c>。</summary>
    public override string ToString()
    {
        var text = new System.Text.StringBuilder();
        if ((Modifiers & KeyModifiers.Control) != 0) text.Append("Control+");
        if ((Modifiers & KeyModifiers.Alt) != 0) text.Append("Alt+");
        if ((Modifiers & KeyModifiers.Shift) != 0) text.Append("Shift+");
        if ((Modifiers & KeyModifiers.Meta) != 0) text.Append("Meta+");
        return text.Append(Key.ToString()).ToString();
    }
}

/// <summary>已注册的全局快捷键句柄；调用 <see cref="Dispose"/> 注销快捷键。</summary>
public abstract class GlobalHotKeyRegistration : IDisposable
{
    protected GlobalHotKeyRegistration(GlobalHotKeyGesture gesture) => Gesture = gesture;

    /// <summary>该句柄绑定的全局快捷键组合。</summary>
    public GlobalHotKeyGesture Gesture { get; }

    /// <summary>是否已注销。</summary>
    public abstract bool IsDisposed { get; }

    public abstract void Dispose();
}

/// <summary>
/// 操作系统级全局快捷键服务（design/59，D95）：即使应用处于后台、最小化或托盘常驻状态也能响应。
/// 经 <see cref="PlatformBackend.GetService{T}"/> 查询；遵循 D23 使用抽象类以便演进。
/// </summary>
public abstract class GlobalHotKeyService : IDisposable
{
    /// <summary>当前平台与会话是否支持全局快捷键注册。</summary>
    public virtual bool IsSupported => false;

    /// <summary>
    /// 注册一个系统级全局快捷键。组合已被其他应用占用或平台不支持时返回 null；
    /// 回调保证在主线程或平台消息循环线程上触发。
    /// </summary>
    public abstract GlobalHotKeyRegistration? Register(GlobalHotKeyGesture gesture, Action callback);

    public virtual void Dispose() { }
}
