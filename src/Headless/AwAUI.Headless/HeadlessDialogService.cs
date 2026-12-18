using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.Headless;

/// <summary>
/// 可脚本化的原生消息框：记录每次请求，按 <see cref="Enqueue"/> 的顺序返回结果；队列为空时返回 <see cref="DefaultResult"/>。
/// </summary>
public sealed class HeadlessDialogService : DialogService
{
    readonly List<MessageBoxOptions> _requests = new();
    readonly Queue<MessageBoxResult> _results = new();

    /// <summary>队列为空时的结果；默认 <see cref="MessageBoxResult.Ok"/>。</summary>
    public MessageBoxResult DefaultResult { get; set; } = MessageBoxResult.Ok;

    /// <summary>收到的请求（含自动填入的 <see cref="MessageBoxOptions.Owner"/>）。</summary>
    public IReadOnlyList<MessageBoxOptions> Requests => _requests;

    /// <summary>为下一次 <see cref="ShowAsync"/> 预置结果。</summary>
    public void Enqueue(MessageBoxResult result) => _results.Enqueue(result);

    public override Task<MessageBoxResult> ShowAsync(MessageBoxOptions options, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _requests.Add(options);
        return Task.FromResult(_results.Count > 0 ? _results.Dequeue() : DefaultResult);
    }
}
