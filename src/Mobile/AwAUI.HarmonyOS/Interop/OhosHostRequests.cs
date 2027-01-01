using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS.Interop;

// 保留原宿主回调表的大小。NAPI 在初始化前为同一张表登记带请求号的异步服务。
// 新建平台时复制函数指针，未登记的自定义宿主仍使用自己的回调表。
internal static class OhosHostRequests
{
    static nint s_table;
    static nint s_dispatch;
    static int s_nextId;
    static readonly ConcurrentDictionary<int, TaskCompletionSource<string?>> Requests = new();

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_register_host_requests", CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static void Register(nint table, nint dispatch)
    {
        s_table = table;
        s_dispatch = dispatch;
    }

    internal static nint ForTable(nint table) => table == s_table ? s_dispatch : 0;

    // null 表示失败或没有该格式，空字符串可表示写入成功或实际读到了空文本。
    internal static async Task<string?> SendAsync(nint dispatch, Action<Action> onMainThread,
        string operation, string value, TimeSpan timeout)
    {
        int id = Interlocked.Increment(ref s_nextId);
        var source = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Requests.TryAdd(id, source)) throw new InvalidOperationException("Duplicate host request ID.");
        try
        {
            onMainThread(() =>
            {
                if (!Requests.ContainsKey(id)) return;
                var op = Encoding.UTF8.GetBytes(operation);
                var data = Encoding.UTF8.GetBytes(value);
                unsafe
                {
                    var send = (delegate* unmanaged[Cdecl]<int, byte*, int, byte*, int, byte>)dispatch;
                    fixed (byte* p = op, v = data)
                        if (send(id, p, op.Length, v, data.Length) == 0) source.TrySetResult(null);
                }
            });
            return await source.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException) { return null; }
        finally { Requests.TryRemove(id, out _); }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_host_request_result", CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static unsafe byte Result(int id, byte* utf8, int length, byte success)
    {
        if (!Requests.TryRemove(id, out var source)) return 0;
        string? value = success == 0 || length < 0 || length > Clipboard.MaxTextLength * 4 || (length > 0 && utf8 == null)
            ? null
            : length == 0 ? string.Empty : Encoding.UTF8.GetString(utf8, length);
        return source.TrySetResult(value) ? (byte)1 : (byte)0;
    }
}

public sealed partial class OhosHostCallbacksBridge
{
    readonly nint _dispatch;
    Task<string?>? _textRead;
    Task<string?>? _htmlRead;

    internal ClipboardFormats ClipboardCapabilities => _dispatch != 0
        ? ClipboardFormats.Text | ClipboardFormats.Html
        : HasTextClipboard ? ClipboardFormats.Text : ClipboardFormats.None;

    unsafe bool HasTextClipboard => _callbacks.SetClipboardText != null || _callbacks.RequestClipboardText != null;

    Task<string?> ReadClipboard(bool html)
    {
        lock (_clipboardGate)
        {
            ref Task<string?>? pending = ref (html ? ref _htmlRead : ref _textRead);
            if (pending is { IsCompleted: false }) return pending;
            var read = pending = OhosHostRequests.SendAsync(_dispatch, RunOnMainThread,
                html ? "readHtml" : "readText", string.Empty, ClipboardReadTimeout);
            // 桥只保留进行中的读取，避免在剪贴板清空后仍持有上一次的文本。
            _ = read.ContinueWith(completed =>
            {
                lock (_clipboardGate)
                {
                    if (ReferenceEquals(_textRead, completed)) _textRead = null;
                    if (ReferenceEquals(_htmlRead, completed)) _htmlRead = null;
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return read;
        }
    }

    async Task<bool> WriteClipboard(string operation, string value)
    {
        if (_dispatch == 0) return false;
        var result = await OhosHostRequests.SendAsync(_dispatch, RunOnMainThread, operation, value,
            ClipboardReadTimeout).ConfigureAwait(false);
        if (result is null) return false;

        // 写入或清空会同时改变两种格式。旧读取仍可完成，但新读取不能再复用它。
        lock (_clipboardGate)
        {
            _textRead = null;
            _htmlRead = null;
        }
        return true;
    }

    public override Task<string?> GetClipboardHtmlAsync() =>
        _dispatch == 0 ? Task.FromResult<string?>(null) : ReadClipboard(true);

    public override Task<bool> SetClipboardHtmlAsync(string html) => WriteClipboard("writeHtml", html);

    public override Task<bool> ClearClipboardAsync() => WriteClipboard("clear", string.Empty);

    public override Task<bool> LaunchFileAsync(StorageFile file) => LaunchPathAsync(file.Path, false);

    public override Task<bool> LaunchFolderAsync(StorageFolder folder) => LaunchPathAsync(folder.Path, true);

    async Task<bool> LaunchPathAsync(string path, bool folder)
    {
        if (_dispatch == 0 || !Path.IsPathFullyQualified(path) ||
            !(folder ? Directory.Exists(path) : File.Exists(path))) return false;

        return await OhosHostRequests.SendAsync(_dispatch, RunOnMainThread,
            folder ? "launchFolder" : "launchFile", path, TimeSpan.FromSeconds(30)).ConfigureAwait(false) is not null;
    }
}
