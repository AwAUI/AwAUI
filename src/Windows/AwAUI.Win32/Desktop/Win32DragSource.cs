using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Win32.Interop;

namespace AwAUI.Win32;

/// <summary>
/// 从窗口发起 OLE 拖动（design/04「拖放」）：用最小的 <c>IDataObject</c>（文本 / HTML / 文件 / URL / 自定义格式）与
/// <c>IDropSource</c> 调用 DoDragDrop，返回目标最终执行的效果。
/// <para>
/// 平台未能完成这次拖动时（OLE 未初始化、DoDragDrop 返回失败 HRESULT、原生调用抛错）让任务出错，而不是返回 None：
/// 框架（<c>InputManager.StartDrag</c>）据此退回应用内拖放。返回 None 只表示一次真实拖动被用户取消 / 目标拒绝。
/// </para>
/// </summary>
internal sealed class Win32DragSource : DragSource
{
    readonly Win32Window _window;

    internal Win32DragSource(Win32Window window) => _window = window;

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (_window.Platform.Dispatcher.CheckAccess()) return Task.FromResult(Run(data, allowedEffects));
        // 正常路径是在指针事件处理中（UI 线程）调用；从其他线程调用时投递到 UI 线程再等待。
        var tcs = new TaskCompletionSource<DragDropEffects>(TaskCreationOptions.RunContinuationsAsynchronously);
        _window.Platform.Dispatcher.Post(() =>
        {
            try { tcs.TrySetResult(Run(data, allowedEffects)); }
            catch (Exception e) { tcs.TrySetException(e); }
        });
        return tcs.Task;
    }

    DragDropEffects Run(DataTransfer data, DragDropEffects allowedEffects)
    {
        if (!_window.Platform.OleAvailable)
            throw new InvalidOperationException("OLE drag-and-drop is not initialized.");
        uint allowed = Win32DragDropLogic.ToOleEffects(allowedEffects);
        if (allowed == Win32OleConstants.DROPEFFECT_NONE) return DragDropEffects.None;

        using var dataObject = new Win32DragDataObject(data);
        using var dropSource = new Win32DropSource();
        int hr = Ole32.DoDragDrop(dataObject.InterfacePointer, dropSource.InterfacePointer, allowed, out uint effect);
        if (hr < 0)
        {
            // 失败 HRESULT = 拖动没有正常结束（原生调用失败）。向上抛出，让框架退回应用内拖动。
            Marshal.ThrowExceptionForHR(hr);
        }
        return Win32DragDropLogic.ToEffects(effect) & allowedEffects;
    }
}
