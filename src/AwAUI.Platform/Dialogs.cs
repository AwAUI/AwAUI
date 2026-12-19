using System;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Platform;

/// <summary>消息框图标与语义。</summary>
public enum MessageBoxKind
{
    Info,
    Warning,
    Error,
    Question,
}

/// <summary>消息框按钮组合。</summary>
public enum MessageBoxButtons
{
    Ok,
    OkCancel,
    YesNo,
    YesNoCancel,
}

/// <summary>消息框结果。</summary>
public enum MessageBoxResult
{
    /// <summary>对话框被关闭（Esc / 关闭按钮）且没有映射到取消按钮。</summary>
    None,
    Ok,
    Cancel,
    Yes,
    No,
    /// <summary>平台没有原生消息框（例如没有 zenity / kdialog 的 Linux 桌面）。</summary>
    Unsupported,
}

/// <summary>原生消息框参数。</summary>
public sealed class MessageBoxOptions
{
    /// <summary>标题（macOS 上为加粗的主文本）。</summary>
    public string Title { get; set; } = "";

    /// <summary>正文。</summary>
    public string? Message { get; set; }

    public MessageBoxKind Kind { get; set; } = MessageBoxKind.Info;

    public MessageBoxButtons Buttons { get; set; } = MessageBoxButtons.Ok;

    /// <summary>确认按钮文字（Ok / Yes）；null 使用系统默认文字。不支持自定义文字的平台忽略。</summary>
    public string? ConfirmText { get; set; }

    /// <summary>取消按钮文字（Cancel / No）；null 使用系统默认文字。</summary>
    public string? CancelText { get; set; }

    /// <summary>确认操作具有破坏性（删除、覆盖）：macOS 上确认按钮显示为红色，默认焦点落在取消按钮。</summary>
    public bool IsDestructive { get; set; }

    /// <summary>所属窗口；通过 <see cref="PlatformServices.Dialogs"/> 调用时自动填入。</summary>
    public WindowImpl? Owner { get; set; }
}

/// <summary>
/// 原生消息框与确认框（Win32 <c>MessageBoxW</c>、macOS <c>NSAlert</c>、Linux zenity / kdialog、浏览器 <c>alert/confirm</c>、iOS <c>UIAlertController</c>、Android <c>AlertDialog</c>、HarmonyOS <c>promptAction.showDialog</c>）。
/// 通过 <see cref="PlatformServices.Dialogs"/> 获取；平台不支持时 <see cref="IsSupported"/> 为 false，调用返回 <see cref="MessageBoxResult.Unsupported"/>。
/// </summary>
public abstract class DialogService
{
    /// <summary>平台是否有原生消息框。</summary>
    public virtual bool IsSupported => true;

    /// <summary>显示消息框并等待用户选择。</summary>
    public abstract Task<MessageBoxResult> ShowAsync(MessageBoxOptions options, CancellationToken cancellationToken = default);

    /// <summary>显示只有「确定」按钮的提示。</summary>
    public Task<MessageBoxResult> ShowMessageAsync(string title, string? message = null, MessageBoxKind kind = MessageBoxKind.Info, CancellationToken cancellationToken = default) =>
        ShowAsync(new MessageBoxOptions { Title = title, Message = message, Kind = kind }, cancellationToken);

    /// <summary>显示确认框；用户选择确认时返回 true，取消、关闭或平台不支持时返回 false。</summary>
    public async Task<bool> ConfirmAsync(string title, string? message = null, string? confirm = null, string? cancel = null,
        bool destructive = false, CancellationToken cancellationToken = default)
    {
        var result = await ShowAsync(new MessageBoxOptions
        {
            Title = title,
            Message = message,
            Kind = destructive ? MessageBoxKind.Warning : MessageBoxKind.Question,
            Buttons = MessageBoxButtons.OkCancel,
            ConfirmText = confirm,
            CancelText = cancel,
            IsDestructive = destructive,
        }, cancellationToken).ConfigureAwait(false);
        return result is MessageBoxResult.Ok or MessageBoxResult.Yes;
    }
}

/// <summary>把 owner 窗口写入 <see cref="MessageBoxOptions.Owner"/> 后转发。</summary>
sealed class OwnerBoundDialogService : DialogService
{
    readonly DialogService _inner;
    readonly WindowImpl _owner;

    public OwnerBoundDialogService(DialogService inner, WindowImpl owner)
    {
        _inner = inner;
        _owner = owner;
    }

    public override bool IsSupported => _inner.IsSupported;

    public override Task<MessageBoxResult> ShowAsync(MessageBoxOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Owner ??= _owner;
        return _inner.ShowAsync(options, cancellationToken);
    }
}
