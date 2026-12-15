using System.Collections.Generic;
using System.Runtime.InteropServices.JavaScript;

namespace AwAUI.WebView.Browser.Interop;

/// <summary>
/// JS → C#：iframe 事件入口（[JSExport]，JS 端经 <c>getAssemblyExports("AwAUI.WebView.Browser")</c> 取得）。
/// 按编号找到实例后交给它处理；实例已释放（仍在途的事件）时静默忽略。浏览器 WASM 中这些回调都在主线程上发生。
/// </summary>
internal static partial class BrowserWebViewCallbacks
{
    static readonly object s_gate = new();
    static readonly Dictionary<int, BrowserWebViewInstance> s_instances = new();

    internal static void Register(int id, BrowserWebViewInstance instance)
    {
        lock (s_gate) s_instances[id] = instance;
    }

    internal static void Unregister(int id, BrowserWebViewInstance instance)
    {
        lock (s_gate)
        {
            if (s_instances.TryGetValue(id, out var current) && ReferenceEquals(current, instance))
                s_instances.Remove(id);
        }
    }

    static BrowserWebViewInstance? Find(int id)
    {
        lock (s_gate) return s_instances.TryGetValue(id, out var instance) ? instance : null;
    }

    /// <summary>iframe 的 load 事件。<paramref name="accessible"/> 为 true 表示文档同源可读，此时带回地址与标题。</summary>
    [JSExport]
    internal static void OnLoad(int id, string? href, string? title, bool accessible) =>
        Find(id)?.HandleLoad(href, title, accessible);

    /// <summary>桥接代理上报的标题变化。</summary>
    [JSExport]
    internal static void OnTitle(int id, string title) => Find(id)?.HandleTitle(title);

    /// <summary>页面发来的业务消息（经 <c>window.awaui.postMessage</c> 或直接 <c>parent.postMessage</c>）。</summary>
    [JSExport]
    internal static void OnMessage(int id, string message, string origin) => Find(id)?.HandleMessage(message, origin);
}
