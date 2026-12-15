using System;
using AwAUI.Platform;

namespace AwAUI.Linux.Shared;

/// <summary>
/// 不支持全局快捷键的 Linux 会话（Wayland、GTK 宿主）的安全降级占位（design/59，D95）：
/// <see cref="GlobalHotKeyService.IsSupported"/> 为 false，<see cref="Register"/> 总是返回 null。
/// <para>
/// Wayland 合成器出于安全考虑不开放传统的全局键盘抓取。后续接入点是 xdg-desktop-portal 的
/// <c>org.freedesktop.portal.GlobalShortcuts</c>（CreateSession → BindShortcuts，经 <c>Activated</c> 信号回调；
/// 快捷键由用户在系统设置中确认 / 改绑，因此注册是异步且可能被拒绝的），届时以新的实现替换本类即可。
/// </para>
/// </summary>
internal sealed class LinuxUnsupportedGlobalHotKeyService : GlobalHotKeyService
{
    public override bool IsSupported => false;

    public override GlobalHotKeyRegistration? Register(GlobalHotKeyGesture gesture, Action callback)
    {
        if (callback is null) throw new ArgumentNullException(nameof(callback));
        return null;
    }
}
