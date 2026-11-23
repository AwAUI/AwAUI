using System;
using System.Runtime.InteropServices;
using AwAUI.Platform;

namespace AwAUI.Win32;

/// <summary>
/// 拖动源的 <c>IDropSource</c>：ESC 取消，所有鼠标键抬起后落下（DRAGDROP_S_DROP），否则继续；
/// 光标使用系统默认拖放光标。vtable 手写（design/11）。
/// </summary>
internal sealed unsafe class Win32DropSource : Win32ComObject, IDisposable
{
    static readonly Guid s_iidDropSource = new("00000121-0000-0000-C000-000000000046");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int QueryContinueDragCallback(IntPtr self, int escapePressed, uint keyState);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GiveFeedbackCallback(IntPtr self, uint effect);

    static readonly QueryContinueDragCallback s_queryContinueDrag = QueryContinueDrag;
    static readonly GiveFeedbackCallback s_giveFeedback = GiveFeedback;

    static readonly IntPtr s_vtable = BuildVtable(new Delegate[]
    {
        s_queryInterface, s_addRef, s_release, s_queryContinueDrag, s_giveFeedback,
    });

    protected override Guid InterfaceId => s_iidDropSource;
    protected override IntPtr Vtable => s_vtable;

    public void Dispose() => DisposeCom();

    static int QueryContinueDrag(IntPtr self, int escapePressed, uint keyState)
    {
        if (escapePressed != 0) return Win32OleConstants.DRAGDROP_S_CANCEL;
        const uint buttons = (uint)(Win32OleConstants.MK_LBUTTON | Win32OleConstants.MK_RBUTTON | Win32OleConstants.MK_MBUTTON);
        if ((keyState & buttons) == 0) return Win32OleConstants.DRAGDROP_S_DROP;
        return Win32OleConstants.S_OK;
    }

    static int GiveFeedback(IntPtr self, uint effect) => Win32OleConstants.DRAGDROP_S_USEDEFAULTCURSORS;
}
