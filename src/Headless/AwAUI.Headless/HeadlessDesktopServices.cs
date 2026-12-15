using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.Headless;

/// <summary>
/// 可脚本化的全局快捷键服务（design/59，D95）：注册只记录在内存中，由测试调用 <see cref="Trigger"/> 模拟按下。
/// </summary>
public sealed class HeadlessGlobalHotKeyService : GlobalHotKeyService
{
    readonly Dictionary<GlobalHotKeyGesture, Action> _registrations = new();

    public override bool IsSupported => true;

    /// <summary>当前已注册的快捷键组合。</summary>
    public IReadOnlyCollection<GlobalHotKeyGesture> RegisteredGestures => _registrations.Keys;

    /// <summary>
    /// 模拟被其他应用占用的组合：其中的组合注册时返回 null（对应 Win32 <c>RegisterHotKey</c> 失败、X11 <c>BadAccess</c>）。
    /// </summary>
    public HashSet<GlobalHotKeyGesture> ReservedGestures { get; } = new();

    public override GlobalHotKeyRegistration? Register(GlobalHotKeyGesture gesture, Action callback)
    {
        if (callback is null) throw new ArgumentNullException(nameof(callback));
        if (ReservedGestures.Contains(gesture) || _registrations.ContainsKey(gesture)) return null;
        _registrations[gesture] = callback;
        return new Registration(this, gesture);
    }

    /// <summary>模拟系统投递一次全局快捷键；命中注册时调用回调并返回 true。</summary>
    public bool Trigger(GlobalHotKeyGesture gesture)
    {
        if (!_registrations.TryGetValue(gesture, out var callback)) return false;
        callback();
        return true;
    }

    public override void Dispose() => _registrations.Clear();

    sealed class Registration : GlobalHotKeyRegistration
    {
        readonly HeadlessGlobalHotKeyService _owner;
        bool _disposed;

        public Registration(HeadlessGlobalHotKeyService owner, GlobalHotKeyGesture gesture) : base(gesture) => _owner = owner;

        public override bool IsDisposed => _disposed;

        public override void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _owner._registrations.Remove(Gesture);
        }
    }
}
