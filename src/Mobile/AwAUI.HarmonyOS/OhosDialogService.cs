using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS;

/// <summary>消息框中的一个按钮（对应 ArkTS <c>promptAction.Button</c>）。</summary>
public readonly struct OhosMessageBoxButton
{
    public OhosMessageBoxButton(string text, MessageBoxResult role, bool isDestructive, bool isPrimary)
    {
        Text = text ?? string.Empty;
        Role = role;
        IsDestructive = isDestructive;
        IsPrimary = isPrimary;
    }

    /// <summary>按钮文字；空串表示由宿主按 <see cref="Role"/> 使用系统语言的默认文字（确定 / 取消 / 是 / 否）。</summary>
    public string Text { get; }

    /// <summary>按钮语义：<see cref="MessageBoxResult.Ok"/>、<see cref="MessageBoxResult.Cancel"/>、<see cref="MessageBoxResult.Yes"/> 或 <see cref="MessageBoxResult.No"/>。</summary>
    public MessageBoxResult Role { get; }

    /// <summary>破坏性确认按钮，宿主用警示色显示。</summary>
    public bool IsDestructive { get; }

    /// <summary>默认按钮（ArkTS <c>Button.primary</c>：外接键盘回车直接响应）。</summary>
    public bool IsPrimary { get; }
}

/// <summary>一次原生消息框请求（经宿主桥以 JSON 交给 ArkTS）。</summary>
public sealed class OhosMessageBoxRequest
{
    public OhosMessageBoxRequest(int requestId, string title, string? message, MessageBoxKind kind, IReadOnlyList<OhosMessageBoxButton> buttons)
    {
        RequestId = requestId;
        Title = title ?? string.Empty;
        Message = message;
        Kind = kind;
        Buttons = buttons ?? throw new ArgumentNullException(nameof(buttons));
    }

    /// <summary>请求 ID；宿主回传结果时原样带回。</summary>
    public int RequestId { get; }

    public string Title { get; }

    public string? Message { get; }

    /// <summary>消息框语义；<c>promptAction.showDialog</c> 没有图标，HostShell 不使用，自定义宿主可按需映射。</summary>
    public MessageBoxKind Kind { get; }

    /// <summary>从左到右的按钮（确认按钮在最右），宿主回传的下标即此列表的下标。</summary>
    public IReadOnlyList<OhosMessageBoxButton> Buttons { get; }

    /// <summary>
    /// 零反射 JSON 序列化：
    /// <c>{"requestId","title","message","kind":0..3,"buttons":[{"text","role":"ok|cancel|yes|no","destructive","primary"}]}</c>。
    /// </summary>
    public string ToJson()
    {
        var sb = new StringBuilder(128);
        sb.Append("{\"requestId\":").Append(RequestId.ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"title\":\"");
        OhosMenuTreeState.AppendJsonEscaped(sb, Title);
        sb.Append('"');
        if (Message is not null)
        {
            sb.Append(",\"message\":\"");
            OhosMenuTreeState.AppendJsonEscaped(sb, Message);
            sb.Append('"');
        }
        sb.Append(",\"kind\":").Append(((int)Kind).ToString(CultureInfo.InvariantCulture));
        sb.Append(",\"buttons\":[");
        for (int i = 0; i < Buttons.Count; i++)
        {
            var button = Buttons[i];
            if (i > 0) sb.Append(',');
            sb.Append("{\"text\":\"");
            OhosMenuTreeState.AppendJsonEscaped(sb, button.Text);
            sb.Append("\",\"role\":\"").Append(FormatRole(button.Role));
            sb.Append("\",\"destructive\":").Append(button.IsDestructive ? "true" : "false");
            sb.Append(",\"primary\":").Append(button.IsPrimary ? "true" : "false").Append('}');
        }
        sb.Append("]}");
        return sb.ToString();
    }

    static string FormatRole(MessageBoxResult role) => role switch
    {
        MessageBoxResult.Cancel => "cancel",
        MessageBoxResult.Yes => "yes",
        MessageBoxResult.No => "no",
        _ => "ok",
    };
}

/// <summary>
/// HarmonyOS 原生消息框：经 <see cref="OhosHostBridge.ShowMessageBox"/> → C++ NAPI → ArkTS
/// <c>UIContext.getPromptAction().showDialog</c>，用户选择后宿主经 <c>awaui_ohos_message_box_result</c> 回传按钮下标。
/// <para>
/// 按鸿蒙弹窗习惯确认按钮在最右（<see cref="MobileDialogLayout.ButtonsConfirmLast"/>）；未自定义的按钮文字留空，由宿主按系统语言填写。
/// 返回手势 / 点遮罩关闭时按 <see cref="MobileDialogLayout.DismissResult"/> 记为 Cancel 或 None。
/// <c>showDialog</c> 不能由代码关闭：取消 <c>CancellationToken</c> 会立即以取消结束等待，但对话框留在屏幕上直到用户关闭，其结果被丢弃。
/// 宿主没有实现消息框（<see cref="OhosHostBridge.SupportsMessageBox"/> 为 false）时 <see cref="IsSupported"/> 为 false。
/// </para>
/// </summary>
public sealed class OhosDialogService : DialogService
{
    /// <summary>宿主回传的「被关闭」下标（返回手势 / 点遮罩 / 弹窗失败）。</summary>
    public const int DismissedIndex = -1;

    readonly OhosHostBridge _hostBridge;
    readonly OhosDispatcher _dispatcher;
    readonly object _gate = new();
    readonly Dictionary<int, Pending> _pending = new();
    int _nextRequestId;

    internal OhosDialogService(OhosHostBridge hostBridge, OhosDispatcher dispatcher)
    {
        _hostBridge = hostBridge ?? throw new ArgumentNullException(nameof(hostBridge));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public override bool IsSupported => _hostBridge.SupportsMessageBox;

    public override Task<MessageBoxResult> ShowAsync(MessageBoxOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_hostBridge.SupportsMessageBox) return Task.FromResult(MessageBoxResult.Unsupported);

        // 默认文字传空串：宿主知道系统语言（NativeAOT 常以 InvariantGlobalization 运行，C# 侧拿不到）
        var (labels, results, cancelIndex) = MobileDialogLayout.ButtonsConfirmLast(options, ok: "", cancel: "", yes: "", no: "");
        int confirmIndex = labels.Length - 1;
        // 破坏性操作的默认按钮落在取消上，与 iOS / Android 一致
        int primaryIndex = options.IsDestructive && cancelIndex >= 0 ? cancelIndex : confirmIndex;
        var buttons = new OhosMessageBoxButton[labels.Length];
        for (int i = 0; i < labels.Length; i++)
            buttons[i] = new OhosMessageBoxButton(labels[i], results[i], options.IsDestructive && i == confirmIndex, i == primaryIndex);

        var tcs = new TaskCompletionSource<MessageBoxResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int requestId;
        lock (_gate)
        {
            requestId = ++_nextRequestId;
            _pending[requestId] = new Pending(tcs, results, MobileDialogLayout.DismissResult(options));
        }
        var request = new OhosMessageBoxRequest(requestId, options.Title, options.Message, options.Kind, buttons);

        Action show = () =>
        {
            if (tcs.Task.IsCompleted) return; // 投递期间已被取消
            bool started;
            try
            {
                started = _hostBridge.ShowMessageBox(request);
            }
            catch (Exception ex)
            {
                if (TryRemove(requestId, out _)) tcs.TrySetException(ex);
                return;
            }
            if (!started && TryRemove(requestId, out _))
                tcs.TrySetResult(MessageBoxResult.Unsupported);
        };

        var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(() =>
            {
                if (TryRemove(requestId, out _) && tcs.TrySetCanceled(cancellationToken))
                    _dispatcher.Post(() => _hostBridge.DismissMessageBox(requestId));
            })
            : default;
        _ = tcs.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);

        if (_dispatcher.CheckAccess()) show();
        else _dispatcher.Post(show);
        return tcs.Task;
    }

    /// <summary>
    /// 宿主回传结果：<paramref name="buttonIndex"/> 为 <see cref="OhosMessageBoxRequest.Buttons"/> 的下标，
    /// <see cref="DismissedIndex"/>（或越界）表示被关闭。未知或已结束的请求返回 false。
    /// </summary>
    public bool HandleResult(int requestId, int buttonIndex)
    {
        if (!TryRemove(requestId, out var pending)) return false;
        var result = buttonIndex >= 0 && buttonIndex < pending.Results.Length
            ? pending.Results[buttonIndex]
            : pending.DismissResult;
        return pending.Tcs.TrySetResult(result);
    }

    /// <summary>平台释放时结束全部等待（宿主之后的回传已无法路由到本实例），按被关闭处理。</summary>
    internal void CompleteAllAsDismissed()
    {
        Pending[] snapshot;
        lock (_gate)
        {
            snapshot = new Pending[_pending.Count];
            _pending.Values.CopyTo(snapshot, 0);
            _pending.Clear();
        }
        foreach (var pending in snapshot)
            pending.Tcs.TrySetResult(pending.DismissResult);
    }

    bool TryRemove(int requestId, out Pending pending)
    {
        lock (_gate) return _pending.Remove(requestId, out pending!);
    }

    sealed class Pending(TaskCompletionSource<MessageBoxResult> tcs, MessageBoxResult[] results, MessageBoxResult dismissResult)
    {
        public TaskCompletionSource<MessageBoxResult> Tcs { get; } = tcs;
        public MessageBoxResult[] Results { get; } = results;
        public MessageBoxResult DismissResult { get; } = dismissResult;
    }
}
