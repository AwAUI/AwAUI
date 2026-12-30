using System;
using System.Runtime.InteropServices;

namespace AwAUI.Win32.Interop;

/// <summary>
/// user32 的裸互操作。所有签名只用 blittable 类型（design/11）：字符串用 char*（调用方以 fixed 固定，
/// .NET 字符串固定后以 '\0' 结尾），BOOL 用 int，句柄用 IntPtr。显式使用 W 版本并设置 ExactSpelling，
/// 避免运行时按 CharSet 探测 A/W 后缀。32 位上 DllImport 默认调用约定为 Winapi（即 stdcall）。
/// </summary>
internal static unsafe class User32
{
    const string Lib = "user32.dll";

    // ------------------------------------------------------------ 窗口类与窗口
    [DllImport(Lib, ExactSpelling = true, SetLastError = true)] public static extern ushort RegisterClassExW(WNDCLASSEXW* wc);
    [DllImport(Lib, ExactSpelling = true, SetLastError = true)]
    public static extern IntPtr CreateWindowExW(uint exStyle, char* className, char* windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport(Lib, ExactSpelling = true)] public static extern int DestroyWindow(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern int ShowWindow(IntPtr hwnd, int cmdShow);
    [DllImport(Lib, ExactSpelling = true)] public static extern int SetWindowTextW(IntPtr hwnd, char* text);
    [DllImport(Lib, ExactSpelling = true)] public static extern uint RegisterWindowMessageW(char* lpString);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr SendMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport(Lib, ExactSpelling = true)] public static extern int IsZoomed(IntPtr hwnd);
    // 全局快捷键（design/59，D95）：WM_HOTKEY 投递到注册时传入的窗口（这里是平台的隐藏消息窗口）
    [DllImport(Lib, ExactSpelling = true, SetLastError = true)] public static extern int RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport(Lib, ExactSpelling = true, SetLastError = true)] public static extern int UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetClientRect(IntPtr hwnd, RECT* rect);
    [DllImport(Lib, ExactSpelling = true)] public static extern int ScreenToClient(IntPtr hwnd, POINT* point);
    [DllImport(Lib, ExactSpelling = true)] public static extern int ClientToScreen(IntPtr hwnd, POINT* point);
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport(Lib, ExactSpelling = true)] public static extern int AdjustWindowRectEx(RECT* rect, uint style, int menu, uint exStyle);
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetWindowRect(IntPtr hwnd, RECT* rect);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr MonitorFromRect(RECT* rect, uint flags);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport(Lib, ExactSpelling = true)] public static extern int EnableNonClientDpiScaling(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetMonitorInfoW(IntPtr monitor, MONITORINFO* info);
    /// <summary>与 <see cref="GetMonitorInfoW(IntPtr, MONITORINFO*)"/> 相同，但返回带设备名的 MONITORINFOEXW。</summary>
    [DllImport(Lib, ExactSpelling = true, EntryPoint = "GetMonitorInfoW")]
    public static extern int GetMonitorInfoExW(IntPtr monitor, MONITORINFOEXW* info);
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int EnumDisplaySettingsW(char* lpszDeviceName, uint iModeNum, DEVMODEW* lpDevMode);
    /// <summary>显示器枚举回调：返回非零继续枚举。</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int MonitorEnumProc(IntPtr monitor, IntPtr hdc, RECT* clip, IntPtr data);
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int EnumDisplayMonitors(IntPtr hdc, RECT* clip, MonitorEnumProc callback, IntPtr data);
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetSystemMetrics(int index);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr LoadIconW(IntPtr instance, IntPtr iconName);
    [DllImport(Lib, ExactSpelling = true)]
    public static extern IntPtr CreateIconIndirect(ICONINFO* iconInfo);
    [DllImport(Lib, ExactSpelling = true)] public static extern int DestroyIcon(IntPtr icon);
    [DllImport(Lib, ExactSpelling = true)] public static extern int IsIconic(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern int IsWindowVisible(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr GetForegroundWindow();
    [DllImport(Lib, ExactSpelling = true)] public static extern int SetForegroundWindow(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr GetActiveWindow();
    [DllImport(Lib, ExactSpelling = true)] public static extern int EnableWindow(IntPtr hwnd, int enable);
    [DllImport(Lib, ExactSpelling = true)] public static extern int IsWindow(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);
    [DllImport(Lib, ExactSpelling = true)] public static extern int KillTimer(IntPtr hwnd, UIntPtr uIDEvent);
    [DllImport(Lib, ExactSpelling = true)] public static extern int FlashWindowEx(FLASHWINFO* info);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr SetParent(IntPtr child, IntPtr newParent);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr SetFocus(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr BeginDeferWindowPos(int numWindows);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr DeferWindowPos(IntPtr winPosInfo, IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport(Lib, ExactSpelling = true)] public static extern int EndDeferWindowPos(IntPtr winPosInfo);
    [DllImport(Lib, ExactSpelling = true)] public static extern int SetWindowRgn(IntPtr hwnd, IntPtr hrgn, int redraw);
    [DllImport(Lib, ExactSpelling = true, SetLastError = true)] public static extern int SetWindowDisplayAffinity(IntPtr hwnd, uint dwAffinity);
    [DllImport(Lib, ExactSpelling = true)] public static extern uint GetDoubleClickTime();
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetCursorPos(POINT* point);

    // ------------------------------------------------------------ 菜单（winuser.h）
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr CreateMenu();
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr CreatePopupMenu();
    [DllImport(Lib, ExactSpelling = true)] public static extern int DestroyMenu(IntPtr menu);
    [DllImport(Lib, ExactSpelling = true)] public static extern int AppendMenuW(IntPtr menu, uint flags, IntPtr item, char* text);
    [DllImport(Lib, ExactSpelling = true)] public static extern int SetMenu(IntPtr hwnd, IntPtr menu);
    [DllImport(Lib, ExactSpelling = true)] public static extern int DrawMenuBar(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr GetSystemMenu(IntPtr hwnd, int revert);
    [DllImport(Lib, ExactSpelling = true)] public static extern int EnableMenuItem(IntPtr menu, uint uIDEnableItem, uint uEnable);
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, RECT* rect);
    // Get/SetWindowLongPtrW 只在 64 位 user32 上导出；32 位用 Get/SetWindowLongW（调用方按 IntPtr.Size 选择）。
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
    [DllImport(Lib, EntryPoint = "GetWindowLongW")] public static extern int GetWindowLongW(IntPtr hwnd, int index);
    [DllImport(Lib, EntryPoint = "SetWindowLongW")] public static extern int SetWindowLongW(IntPtr hwnd, int index, int value);
    [DllImport(Lib, ExactSpelling = true)] public static extern uint RegisterClipboardFormatW(char* format);
    [DllImport(Lib, ExactSpelling = true)] public static extern int MessageBoxW(IntPtr hwnd, char* text, char* caption, uint type);

    // ------------------------------------------------------------ 消息循环
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetMessageW(MSG* msg, IntPtr hwnd, uint filterMin, uint filterMax);
    [DllImport(Lib, ExactSpelling = true)] public static extern int PeekMessageW(MSG* msg, IntPtr hwnd, uint filterMin, uint filterMax, uint removeMsg);
    [DllImport(Lib, ExactSpelling = true)] public static extern uint MsgWaitForMultipleObjectsEx(uint nCount, IntPtr* pHandles, uint dwMilliseconds, uint dwWakeMask, uint dwFlags);
    [DllImport(Lib, ExactSpelling = true)] public static extern int TranslateMessage(MSG* msg);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr DispatchMessageW(MSG* msg);
    [DllImport(Lib, ExactSpelling = true)] public static extern int PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport(Lib, ExactSpelling = true)] public static extern void PostQuitMessage(int exitCode);
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetMessageTime();
    [DllImport(Lib, ExactSpelling = true)] public static extern int SystemParametersInfoW(uint action, uint param, void* pvParam, uint winIni);

    // ------------------------------------------------------------ 绘制
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr BeginPaint(IntPtr hwnd, PAINTSTRUCT* ps);
    [DllImport(Lib, ExactSpelling = true)] public static extern int EndPaint(IntPtr hwnd, PAINTSTRUCT* ps);
    [DllImport(Lib, ExactSpelling = true)] public static extern int UpdateWindow(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern int InvalidateRect(IntPtr hwnd, RECT* rect, int erase);
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetUpdateRect(IntPtr hwnd, RECT* rect, int erase);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport(Lib, ExactSpelling = true)] public static extern int FillRect(IntPtr hdc, RECT* rect, IntPtr brush);

    // ------------------------------------------------------------ 输入
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern int ReleaseCapture();
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr GetCapture();
    [DllImport(Lib, ExactSpelling = true)] public static extern int TrackMouseEvent(TRACKMOUSEEVENT* tme);
    /// <summary>当前消息的额外设备信息；用于识别由触摸 / 笔合成的鼠标兼容消息。</summary>
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr GetMessageExtraInfo();
    /// <summary>WM_POINTER 的通用信息（Windows 8+；只有收到相应消息时才调用）。</summary>
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetPointerInfo(uint pointerId, POINTER_INFO* pointerInfo);
    /// <summary>PT_TOUCH 的触点信息（压感 0..1024，掩码指示字段是否有效）。</summary>
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetPointerTouchInfo(uint pointerId, POINTER_TOUCH_INFO* touchInfo);
    /// <summary>PT_PEN 的笔信息（压感 0..1024）。</summary>
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetPointerPenInfo(uint pointerId, POINTER_PEN_INFO* penInfo);
    /// <summary>PT_TOUCHPAD 的触点信息（布局与 POINTER_TOUCH_INFO 相同；Windows 10+）。</summary>
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetPointerTouchpadInfo(uint pointerId, POINTER_TOUCH_INFO* touchpadInfo);
    /// <summary>查询指针输入设备的设备矩形与显示矩形（Windows 8+，供 WebView2 PointerInfo 映射）。</summary>
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetPointerDeviceRects(IntPtr device, RECT* pointerDeviceRect, RECT* displayRect);
    [DllImport(Lib, ExactSpelling = true)] public static extern short GetKeyState(int virtualKey);
    [DllImport(Lib, ExactSpelling = true)] public static extern uint MapVirtualKeyW(uint code, uint mapType);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr LoadCursorW(IntPtr instance, IntPtr cursorName);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetKeyboardState(byte* state);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr GetKeyboardLayout(uint threadId);
    /// <summary>flags 第 2 位（4）：不改变内核的键盘状态（不消耗死键），Windows 10 1607+。</summary>
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int ToUnicodeEx(uint virtualKey, uint scanCode, byte* keyState, char* buffer, int bufferChars, uint flags, IntPtr layout);

    // ------------------------------------------------------------ 剪贴板
    [DllImport(Lib, ExactSpelling = true, SetLastError = true)] public static extern int OpenClipboard(IntPtr owner);
    [DllImport(Lib, ExactSpelling = true)] public static extern int CloseClipboard();
    [DllImport(Lib, ExactSpelling = true)] public static extern int EmptyClipboard();
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr GetClipboardData(uint format);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport(Lib, ExactSpelling = true)] public static extern int IsClipboardFormatAvailable(uint format);

    // ------------------------------------------------------------ DPI（较新系统才有的入口点：调用方须捕获 EntryPointNotFoundException）
    /// <summary>Windows 10 1607+（DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 需 1703+）。</summary>
    [DllImport(Lib, ExactSpelling = true)] public static extern int SetProcessDpiAwarenessContext(IntPtr context);
    /// <summary>Windows Vista+。</summary>
    [DllImport(Lib, ExactSpelling = true)] public static extern int SetProcessDPIAware();
    /// <summary>Windows 10 1607+。</summary>
    [DllImport(Lib, ExactSpelling = true)] public static extern uint GetDpiForWindow(IntPtr hwnd);
    /// <summary>Windows 10 1607+。</summary>
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int AdjustWindowRectExForDpi(RECT* rect, uint style, int menu, uint exStyle, uint dpi);
    /// <summary>Windows 10 1607+。</summary>
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int GetSystemMetricsForDpi(int index, uint dpi);
}

internal static unsafe class Gdi32
{
    const string Lib = "gdi32.dll";

    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport(Lib, ExactSpelling = true)] public static extern int DeleteDC(IntPtr hdc);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport(Lib, ExactSpelling = true)] public static extern int DeleteObject(IntPtr obj);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr GetStockObject(int index);
    [DllImport(Lib, ExactSpelling = true)]
    public static extern IntPtr CreateDIBSection(IntPtr hdc, BITMAPINFO* info, uint usage, void** bits, IntPtr section, uint offset);
    [DllImport(Lib, ExactSpelling = true)]
    public static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, void* bits);
    [DllImport(Lib, ExactSpelling = true)] public static extern int SetBitmapBits(IntPtr bitmap, uint bytes, void* bits);
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);
    [DllImport(Lib, ExactSpelling = true)] public static extern int GdiFlush();
    [DllImport(Lib, ExactSpelling = true)] public static extern int GetDeviceCaps(IntPtr hdc, int index);
}

internal static unsafe class Kernel32
{
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern IntPtr GetModuleHandleW(char* moduleName);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern void* GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern int GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern UIntPtr GlobalSize(IntPtr memory);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern void Sleep(uint milliseconds);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    public static extern IntPtr CreateWaitableTimerExW(IntPtr lpTimerAttributes, char* lpTimerName, uint dwFlags, uint dwDesiredAccess);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    public static extern IntPtr CreateWaitableTimerW(IntPtr lpTimerAttributes, int bManualReset, char* lpTimerName);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    public static extern int SetWaitableTimer(IntPtr hTimer, long* lpDueTime, int lPeriod, IntPtr pfnCompletionRoutine, IntPtr lpArgToCompletionRoutine, int fResume);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern int CancelWaitableTimer(IntPtr hTimer);
    [DllImport("kernel32.dll", ExactSpelling = true)] public static extern int CloseHandle(IntPtr hObject);
}

/// <summary>imm32.dll：输入法（IMM32）。所有 Windows 版本都有。</summary>
internal static unsafe class Imm32
{
    const string Lib = "imm32.dll";

    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr ImmGetContext(IntPtr hwnd);
    [DllImport(Lib, ExactSpelling = true)] public static extern int ImmReleaseContext(IntPtr hwnd, IntPtr himc);
    /// <summary>返回字节数（字符串）或值（GCS_CURSORPOS）；负数为错误。</summary>
    [DllImport(Lib, ExactSpelling = true)] public static extern int ImmGetCompositionStringW(IntPtr himc, uint index, void* buffer, uint bufferBytes);
    [DllImport(Lib, ExactSpelling = true)] public static extern int ImmSetCompositionWindow(IntPtr himc, COMPOSITIONFORM* form);
    [DllImport(Lib, ExactSpelling = true)] public static extern int ImmSetCandidateWindow(IntPtr himc, CANDIDATEFORM* form);
    [DllImport(Lib, ExactSpelling = true)] public static extern int ImmNotifyIME(IntPtr himc, uint action, uint index, uint value);
    /// <summary>创建不与任何窗口关联的输入上下文；用完必须 <see cref="ImmDestroyContext"/>。</summary>
    [DllImport(Lib, ExactSpelling = true, SetLastError = true)] public static extern IntPtr ImmCreateContext();
    [DllImport(Lib, ExactSpelling = true, SetLastError = true)] public static extern int ImmDestroyContext(IntPtr himc);
    /// <summary>关联输入上下文（<see cref="IntPtr.Zero"/> 表示解除关联）；返回之前关联的上下文。</summary>
    [DllImport(Lib, ExactSpelling = true, SetLastError = true)] public static extern IntPtr ImmAssociateContext(IntPtr hwnd, IntPtr himc);
    [DllImport(Lib, ExactSpelling = true, SetLastError = true)] public static extern int ImmAssociateContextEx(IntPtr hwnd, IntPtr himc, uint flags);
    /// <summary>返回窗口对应的默认 IME 窗口句柄（诊断上下文丢失用）。</summary>
    [DllImport(Lib, ExactSpelling = true)] public static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hwnd);
}

/// <summary>shcore.dll：Windows 8.1+。旧系统上调用会抛出 DllNotFoundException / EntryPointNotFoundException。</summary>
internal static class Shcore
{
    [DllImport("shcore.dll", ExactSpelling = true)] public static extern int SetProcessDpiAwareness(int value);
    /// <summary>按显示器查询 DPI（设计 04）。返回 HRESULT：0 成功。</summary>
    [DllImport("shcore.dll", ExactSpelling = true)]
    public static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
}

/// <summary>shell32.dll：启动器与目录选择。</summary>
internal static unsafe class Shell32
{
    const string Lib = "shell32.dll";

    /// <summary>返回值 &gt; 32 表示成功。operation / file / parameters / directory / verb 均为以 NUL 结尾的字符串。</summary>
    [DllImport(Lib, ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr ShellExecuteW(IntPtr hwnd, char* operation, char* file, char* parameters, char* directory, int showCmd);
    [DllImport(Lib, ExactSpelling = true)]
    public static extern IntPtr SHBrowseForFolderW(BROWSEINFOW* info);
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int SHGetPathFromIDListW(IntPtr pidl, char* path);
    /// <summary>托盘图标（NIM_ADD / NIM_MODIFY / NIM_DELETE）。返回 0 表示失败。</summary>
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int Shell_NotifyIconW(uint message, NOTIFYICONDATAW* data);
    /// <summary>任务栏应用栏查询（如 ABM_GETAUTOHIDEBAREX 检测自动隐藏任务栏所在边）。</summary>
    [DllImport(Lib, ExactSpelling = true)]
    public static extern UIntPtr SHAppBarMessage(uint dwMessage, APPBARDATA* pData);
    /// <summary>查询当前进程显式设置的 AUMID（非零失败；成功时需用 <see cref="Ole32.CoTaskMemFree"/> 释放）。</summary>
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int GetCurrentProcessExplicitAppUserModelID(out char* appId);
}

/// <summary>comdlg32.dll：经典打开/保存文件对话框。</summary>
internal static unsafe class Comdlg32
{
    const string Lib = "comdlg32.dll";

    [DllImport(Lib, ExactSpelling = true, SetLastError = true)]
    public static extern int GetOpenFileNameW(OPENFILENAMEW* info);
    [DllImport(Lib, ExactSpelling = true, SetLastError = true)]
    public static extern int GetSaveFileNameW(OPENFILENAMEW* info);
}

/// <summary>ole32.dll：COM / OLE 拖放与 shell 分配的 PIDL。</summary>
internal static unsafe class Ole32
{
    /// <summary>初始化 OLE（STA）。返回 RPC_E_CHANGED_MODE 时线程已是 MTA，拖放不可用。</summary>
    [DllImport("ole32.dll", ExactSpelling = true)] public static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll", ExactSpelling = true)] public static extern void OleUninitialize();
    [DllImport("ole32.dll", ExactSpelling = true)] public static extern int RegisterDragDrop(IntPtr hwnd, IntPtr dropTarget);
    [DllImport("ole32.dll", ExactSpelling = true)] public static extern int RevokeDragDrop(IntPtr hwnd);
    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int DoDragDrop(IntPtr dataObject, IntPtr dropSource, uint okEffects, out uint effect);
    /// <summary>释放 IDataObject::GetData 返回的 STGMEDIUM（TYMED_HGLOBAL 时释放 HGLOBAL）。</summary>
    [DllImport("ole32.dll", ExactSpelling = true)] public static extern void ReleaseStgMedium(Win32StgMedium* medium);
    [DllImport("ole32.dll", ExactSpelling = true)] public static extern void CoTaskMemFree(IntPtr memory);
    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);
    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CoRegisterClassObject(ref Guid rclsid, IntPtr pUnk, uint dwClsContext, uint flags, out uint lpdwRegister);
    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CoRevokeClassObject(uint dwRegister);
}

/// <summary>dwmapi.dll：Windows Vista+。</summary>
internal static unsafe class Dwmapi
{
    [DllImport("dwmapi.dll", ExactSpelling = true)] public static extern int DwmFlush();
    /// <summary>当前强调色（0xAARRGGBB）与不透明混合量。</summary>
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    public static extern int DwmGetColorizationColor(out uint colorizationColor, out int colorizationOpaqueBlend);
    /// <summary>设置 DWM 窗口属性（如 Windows 11 的圆角偏好、系统材质 DWMWA_SYSTEMBACKDROP_TYPE 与暗色标题栏）。</summary>
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, uint dwAttribute, void* pvAttribute, uint cbAttribute);
    /// <summary>将 DWM 窗口玻璃/材质框架扩展到客户区（全 -1 扩展至整个客户区；顶边 1px 可在扩展客户区下保留原生阴影）。</summary>
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, MARGINS* pMarInset);
    /// <summary>DWM 默认窗口过程：配合扩展框架处理非客户区悬停/离开与 Windows 11 Snap Layouts 等 DWM 交互（返回非零表示已处理）。</summary>
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    public static extern int DwmDefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr* plResult);
}

/// <summary>Windows SDK 常量（winuser.h / wingdi.h / shellscalingapi.h）。</summary>
internal static class Const
{
    // 窗口样式
    public const uint WS_OVERLAPPED = 0x00000000;
    public const uint WS_POPUP = 0x80000000;
    public const uint WS_CHILD = 0x40000000;
    public const uint WS_CLIPSIBLINGS = 0x04000000;
    public const uint WS_CLIPCHILDREN = 0x02000000;
    public const uint WS_VISIBLE = 0x10000000;
    public const uint WS_CAPTION = 0x00C00000;
    public const uint WS_EX_APPWINDOW = 0x00040000;
    public const uint WS_EX_TOOLWINDOW = 0x00000080;
    public const uint WS_EX_TOPMOST = 0x00000008;
    public const uint WS_EX_NOACTIVATE = 0x08000000;
    public const uint WS_SYSMENU = 0x00080000;
    public const uint WS_THICKFRAME = 0x00040000;
    public const uint WS_MINIMIZEBOX = 0x00020000;
    public const uint WS_MAXIMIZEBOX = 0x00010000;
    public const uint WS_OVERLAPPEDWINDOW = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX; // 0x00CF0000

    public const uint CS_VREDRAW = 0x0001;
    public const uint CS_HREDRAW = 0x0002;

    public const int CW_USEDEFAULT = unchecked((int)0x80000000);
    public static readonly IntPtr HWND_MESSAGE = new(-3);

    public const int SW_HIDE = 0;
    public const int SW_SHOWNORMAL = 1;
    public const int SW_SHOWMINIMIZED = 2;
    public const int SW_SHOWMAXIMIZED = 3;
    public const int SW_MAXIMIZE = 3;
    public const int SW_SHOWNOACTIVATE = 4;
    public const int SW_MINIMIZE = 6;
    public const int SW_SHOWMINNOACTIVE = 7;
    public const int SW_RESTORE = 9;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_HIDEWINDOW = 0x0080;
    public const uint SWP_NOOWNERZORDER = 0x0200;

    // DWM 窗口圆角偏好、沉浸式暗色、边框/标题栏颜色与系统背景材质（Windows 10 1903+ / Windows 11 Build 22000+ / 22621+）
    public const uint DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
    public const uint DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const uint DWMWA_BORDER_COLOR = 34;
    public const uint DWMWA_CAPTION_COLOR = 35;
    public const uint DWMWA_TEXT_COLOR = 36;
    public const uint DWMWA_SYSTEMBACKDROP_TYPE = 38;
    public const uint DWMWA_MICA_EFFECT = 1029;
    public const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;
    public const uint DWMWA_COLOR_DEFAULT = 0xFFFFFFFF;
    public const int DWMWCP_DEFAULT = 0;
    public const int DWMWCP_DONOTROUND = 1;
    public const int DWMWCP_ROUND = 2;
    public const int DWMWCP_ROUNDSMALL = 3;
    public const int DWMSBT_AUTO = 0;
    public const int DWMSBT_NONE = 1;
    public const int DWMSBT_MAINWINDOW = 2;
    public const int DWMSBT_TRANSIENTWINDOW = 3;
    public const int DWMSBT_TABBEDWINDOW = 4;

    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);

    // GetWindowLong / SetWindowLong 索引
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;

    public const uint MONITOR_DEFAULTTOPRIMARY = 0x00000001;
    public const uint MONITORINFOF_PRIMARY = 0x00000001;
    public const int SM_CXSCREEN = 0;
    public const int SM_CYSCREEN = 1;
    public const int SM_CXICON = 11;
    public const int SM_CYICON = 12;
    public const int SM_CXSIZEFRAME = 32;
    public const int SM_CYSIZEFRAME = 33;
    public const int SM_CXSMICON = 49;
    public const int SM_CYSMICON = 50;
    public const int SM_CXPADDEDBORDER = 92;

    /// <summary>显示器 DPI 类型：有效 DPI（Per-Monitor V2 下含用户缩放）。</summary>
    public const int MDT_EFFECTIVE_DPI = 0;

    public const int IDI_APPLICATION = 32512;
    public const int ICON_SMALL = 0;
    public const int ICON_BIG = 1;

    public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    // 消息
    public const uint WM_DESTROY = 0x0002;
    public const uint WM_MOVE = 0x0003;
    public const uint WM_SIZE = 0x0005;
    public const uint WM_ACTIVATE = 0x0006;
    public const uint WM_SETFOCUS = 0x0007;
    public const uint WM_KILLFOCUS = 0x0008;
    public const uint WM_PAINT = 0x000F;
    public const uint WM_CLOSE = 0x0010;
    public const uint WM_QUIT = 0x0012;
    public const uint WM_ERASEBKGND = 0x0014;
    public const uint WM_SHOWWINDOW = 0x0018;
    public const uint WM_ACTIVATEAPP = 0x001C;
    public const uint WM_SETCURSOR = 0x0020;
    public const uint WM_MOUSEACTIVATE = 0x0021;
    public const int MA_NOACTIVATE = 3;
    /// <summary>输入语言改变（切换键盘布局 / 输入法）。</summary>
    public const uint WM_INPUTLANGCHANGE = 0x0051;
    public const uint WM_GETMINMAXINFO = 0x0024;
    /// <summary>进入交互式移动/缩放模态循环（拖动边框或标题栏）。</summary>
    public const uint WM_ENTERSIZEMOVE = 0x0231;
    /// <summary>退出交互式移动/缩放模态循环。</summary>
    public const uint WM_EXITSIZEMOVE = 0x0232;
    /// <summary>查询窗口的大/小图标句柄（wParam 为 ICON_BIG / ICON_SMALL）。</summary>
    public const uint WM_GETICON = 0x007F;
    /// <summary>设置窗口的大/小图标（lParam 为 HICON，wParam 为 ICON_BIG / ICON_SMALL）。</summary>
    public const uint WM_SETICON = 0x0080;
    public const uint WM_NCDESTROY = 0x0082;
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const uint WM_CHAR = 0x0102;
    public const uint WM_SYSKEYDOWN = 0x0104;
    public const uint WM_SYSKEYUP = 0x0105;
    public const uint WM_SYSCHAR = 0x0106;
    public const uint WM_TIMER = 0x0113;
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_RBUTTONDOWN = 0x0204;
    public const uint WM_RBUTTONUP = 0x0205;
    public const uint WM_MBUTTONDOWN = 0x0207;
    public const uint WM_MBUTTONUP = 0x0208;
    public const uint WM_MOUSEWHEEL = 0x020A;
    public const uint WM_XBUTTONDOWN = 0x020B;
    public const uint WM_XBUTTONUP = 0x020C;
    public const uint WM_MOUSEHWHEEL = 0x020E;
    public const uint WM_CAPTURECHANGED = 0x0215;
    // WM_POINTER*（Windows 8+；winuser.h）。触摸 / 笔消息由应用直接处理，不让 DefWindowProc 再降级成鼠标消息。
    public const uint WM_POINTERUPDATE = 0x0245;
    public const uint WM_POINTERDOWN = 0x0246;
    public const uint WM_POINTERUP = 0x0247;
    public const uint WM_POINTERENTER = 0x0249;
    public const uint WM_POINTERLEAVE = 0x024A;
    public const uint WM_POINTERCAPTURECHANGED = 0x024C;
    public const uint WM_POINTERWHEEL = 0x024E;
    public const uint WM_POINTERHWHEEL = 0x024F;
    /// <summary>DirectManipulation 触控板命中测试消息（Windows 8+；winuser.h）。</summary>
    public const uint DM_POINTERHITTEST = 0x0250;
    public const uint CLSCTX_INPROC_SERVER = 0x1;
    public const uint CLSCTX_LOCAL_SERVER = 0x4;
    public const uint REGCLS_MULTIPLEUSE = 1;
    public const uint WM_NCMOUSEMOVE = 0x00A0;
    public const uint WM_NCLBUTTONDOWN = 0x00A1;
    public const uint WM_NCLBUTTONUP = 0x00A2;
    public const uint WM_NCLBUTTONDBLCLK = 0x00A3;
    public const uint WM_NCRBUTTONUP = 0x00A5;
    public const uint WM_NCCREATE = 0x0081;
    public const uint WM_NCCALCSIZE = 0x0083;
    public const uint ABM_GETAUTOHIDEBAREX = 0x0000000B;
    public const uint ABE_LEFT = 0;
    public const uint ABE_TOP = 1;
    public const uint ABE_RIGHT = 2;
    public const uint ABE_BOTTOM = 3;
    public const uint WM_NCHITTEST = 0x0084;
    public const uint WM_NCMOUSEHOVER = 0x02A0;
    public const uint WM_NCMOUSELEAVE = 0x02A2;
    public const uint WM_SYSCOMMAND = 0x0112;
    public const uint WM_INITMENU = 0x0116;
    public const uint WM_DWMCOMPOSITIONCHANGED = 0x031E;
    public const uint FLASHW_STOP = 0;
    public const uint FLASHW_CAPTION = 0x00000001;
    public const uint FLASHW_TRAY = 0x00000002;
    public const uint FLASHW_ALL = FLASHW_CAPTION | FLASHW_TRAY;
    public const uint FLASHW_TIMERNOFG = 0x0000000C;
    public const uint WM_MOUSELEAVE = 0x02A3;
    public const uint WM_DPICHANGED = 0x02E0;
    public const uint WM_DISPLAYCHANGE = 0x007E;
    public const uint WM_THEMECHANGED = 0x031A;
    public const uint WM_APP = 0x8000;
    /// <summary>PeekMessageW 的 removeMsg：只查看队首消息，不取走。</summary>
    public const uint PM_NOREMOVE = 0x0000;
    /// <summary>PeekMessageW 的 removeMsg：取走消息（而不是只查看）。</summary>
    public const uint PM_REMOVE = 0x0001;
    // MsgWaitForMultipleObjectsEx / 高分辨率 WaitableTimer（Windows 10 1803+）
    public const uint QS_ALLINPUT = 0x04FF;
    public const uint MWMO_INPUTAVAILABLE = 0x0004;
    public const uint WAIT_OBJECT_0 = 0x00000000;
    public const uint WAIT_TIMEOUT = 0x00000102;
    public const uint WAIT_FAILED = 0xFFFFFFFF;
    public const uint INFINITE = 0xFFFFFFFF;
    public const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
    public const uint TIMER_ALL_ACCESS = 0x001F0003;
    // EnumDisplaySettingsW 显示器刷新率查询
    public const uint ENUM_CURRENT_SETTINGS = 0xFFFFFFFF;
    public const uint DM_DISPLAYFREQUENCY = 0x00400000;

    public const int SIZE_RESTORED = 0;
    public const int SIZE_MINIMIZED = 1;
    public const int SIZE_MAXIMIZED = 2;
    public const int WA_INACTIVE = 0;
    public const int HTNOWHERE = 0;
    public const int HTCLIENT = 1;
    public const int HTCAPTION = 2;
    public const int HTSYSMENU = 3;
    public const int HTMINBUTTON = 8;
    public const int HTMAXBUTTON = 9;
    public const int HTLEFT = 10;
    public const int HTRIGHT = 11;
    public const int HTTOP = 12;
    public const int HTTOPLEFT = 13;
    public const int HTTOPRIGHT = 14;
    public const int HTBOTTOM = 15;
    public const int HTBOTTOMLEFT = 16;
    public const int HTBOTTOMRIGHT = 17;
    public const int HTCLOSE = 20;
    public const int WHEEL_DELTA = 120;
    public const uint WM_SETTINGCHANGE = 0x001A;
    public const uint SPI_GETWHEELSCROLLLINES = 0x0068, SPI_SETWHEELSCROLLLINES = 0x0069;
    public const uint SPI_GETWHEELSCROLLCHARS = 0x006C, SPI_SETWHEELSCROLLCHARS = 0x006D;
    /// <summary>工作区（任务栏位置/大小）变化。</summary>
    public const uint SPI_SETWORKAREA = 0x002F;
    /// <summary>「在 Windows 中显示动画」（辅助功能 → 视觉效果）。</summary>
    public const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
    public const int XBUTTON1 = 0x0001;
    public const int XBUTTON2 = 0x0002;

    // wParam 中的 MK_* 按键状态
    public const int MK_LBUTTON = 0x0001;
    public const int MK_RBUTTON = 0x0002;
    public const int MK_MBUTTON = 0x0010;
    public const int MK_XBUTTON1 = 0x0020;
    public const int MK_XBUTTON2 = 0x0040;

    public const uint TME_HOVER = 0x00000001;
    public const uint TME_LEAVE = 0x00000002;
    public const uint TME_NONCLIENT = 0x00000010;
    public const uint TME_QUERY = 0x40000000;
    public const uint TME_CANCEL = 0x80000000;
    public const uint HOVER_DEFAULT = 0xFFFFFFFF;

    // 虚拟键
    public const int VK_SHIFT = 0x10;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;
    public const int VK_SPACE = 0x20;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;

    public const uint MAPVK_VK_TO_VSC_EX = 4;
    public const int VK_LCONTROL = 0xA2;
    public const int VK_RCONTROL = 0xA3;
    public const int VK_LMENU = 0xA4;
    public const int VK_RMENU = 0xA5;
    public const int VK_PROCESSKEY = 0xE5;

    // 输入法（imm.h）
    public const uint WM_IME_STARTCOMPOSITION = 0x010D;
    public const uint WM_IME_ENDCOMPOSITION = 0x010E;
    public const uint WM_IME_COMPOSITION = 0x010F;
    public const uint WM_IME_SETCONTEXT = 0x0281;
    /// <summary>输入法产生的字符消息（不应再交给 DefWindowProc，否则会再生成 WM_CHAR）。</summary>
    public const uint WM_IME_CHAR = 0x0286;
    public const uint GCS_COMPSTR = 0x0008;
    public const uint GCS_COMPATTR = 0x0010;
    public const uint GCS_CURSORPOS = 0x0080;
    public const uint GCS_RESULTSTR = 0x0800;
    public const uint ISC_SHOWUICOMPOSITIONWINDOW = 0x80000000;
    public const uint CFS_POINT = 0x0002;
    public const uint CFS_EXCLUDE = 0x0080;
    public const uint NI_COMPOSITIONSTR = 0x0015;
    public const uint CPS_COMPLETE = 0x0001;
    public const uint CPS_CANCEL = 0x0004;
    public const uint IACE_DEFAULT = 0x0010;

    // 剪贴板
    public const uint CF_UNICODETEXT = 13;
    public const uint CF_HDROP = 15;
    public const uint CF_DIB = 8;
    public const uint CF_DIBV5 = 17;
    public const uint GMEM_MOVEABLE = 0x0002;

    // 拖放 / OLE
    /// <summary>托盘图标的回调消息（wParam = 图标 ID，lParam = 鼠标消息）。</summary>
    public const uint WM_AWAUI_TRAY = WM_APP + 3;
    public const uint WM_NULL = 0x0000;
    public const uint WM_COMMAND = 0x0111;
    public const uint WM_INITMENUPOPUP = 0x0117;
    public const uint WM_SYSCOLORCHANGE = 0x0015;
    public const uint WM_CONTEXTMENU = 0x007B;
    public const uint WM_LBUTTONDBLCLK = 0x0203;
    /// <summary>DWM 强调色变化（wParam = 0xAARRGGBB，lParam = 不透明混合量）。</summary>
    public const uint WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
    public const int VK_ESCAPE = 0x1B;

    // 系统设置
    public const uint SPI_GETHIGHCONTRAST = 0x0042;
    public const int SM_CXDOUBLECLK = 36;
    public const int SM_CYDOUBLECLK = 37;

    // 菜单（winuser.h）
    public const uint MF_BYCOMMAND = 0x00000000;
    public const uint MF_STRING = 0x00000000;
    public const uint MF_POPUP = 0x00000010;
    public const uint MF_SEPARATOR = 0x00000800;
    public const uint MF_CHECKED = 0x00000008;
    public const uint MF_UNCHECKED = 0x00000000;
    public const uint MF_GRAYED = 0x00000001;
    public const uint MF_DISABLED = 0x00000002;
    public const uint MF_ENABLED = 0x00000000;
    public const uint TPM_LEFTALIGN = 0x0000;
    public const uint TPM_CENTERALIGN = 0x0004;
    public const uint TPM_RIGHTALIGN = 0x0008;
    public const uint TPM_BOTTOMALIGN = 0x0020;
    public const uint TPM_RIGHTBUTTON = 0x0002;
    public const uint TPM_RETURNCMD = 0x0100;
    public const uint TPM_NONOTIFY = 0x0080;

    // 系统菜单命令（WM_SYSCOMMAND）
    public const uint SC_SIZE = 0xF000;
    public const uint SC_MOVE = 0xF010;
    public const uint SC_MINIMIZE = 0xF020;
    public const uint SC_MAXIMIZE = 0xF030;
    public const uint SC_CLOSE = 0xF060;
    public const uint SC_KEYMENU = 0xF100;
    public const uint SC_RESTORE = 0xF120;

    // 托盘（shellapi.h）
    public const uint NIF_MESSAGE = 0x00000001;
    public const uint NIF_ICON = 0x00000002;
    public const uint NIF_TIP = 0x00000004;
    public const uint NIF_STATE = 0x00000008;
    public const uint NIF_INFO = 0x00000010;
    public const uint NIM_ADD = 0x00000000;
    public const uint NIM_MODIFY = 0x00000001;
    public const uint NIM_DELETE = 0x00000002;
    public const uint NIIF_NONE = 0x00000000;
    public const uint NIIF_INFO = 0x00000001;
    public const uint NIIF_WARNING = 0x00000002;
    public const uint NIIF_ERROR = 0x00000003;
    public const uint NIIF_NOSOUND = 0x00000010;
    public const uint NIN_BALLOONSHOW = 0x0402;
    public const uint NIN_BALLOONHIDE = 0x0403;
    public const uint NIN_BALLOONTIMEOUT = 0x0404;
    public const uint NIN_BALLOONUSERCLICK = 0x0405;
    public const uint NIS_HIDDEN = 0x00000001;

    // comdlg32 打开/保存标志
    public const uint OFN_READONLY = 0x00000001;
    public const uint OFN_OVERWRITEPROMPT = 0x00000002;
    public const uint OFN_HIDEREADONLY = 0x00000004;
    public const uint OFN_NOCHANGEDIR = 0x00000008;
    public const uint OFN_PATHMUSTEXIST = 0x00000800;
    public const uint OFN_FILEMUSTEXIST = 0x00001000;
    public const uint OFN_ALLOWMULTISELECT = 0x00000200;
    public const uint OFN_EXPLORER = 0x00080000;

    // SHBrowseForFolder 标志
    public const uint BIF_RETURNONLYFSDIRS = 0x00000001;
    public const uint BIF_EDITBOX = 0x00000010;
    public const uint BIF_NEWDIALOGSTYLE = 0x00000040;
    public const uint BIF_USENEWUI = BIF_EDITBOX | BIF_NEWDIALOGSTYLE;

    // GDI
    public const uint BI_RGB = 0;
    public const uint BI_BITFIELDS = 3;
    public const uint DIB_RGB_COLORS = 0;
    public const uint SRCCOPY = 0x00CC0020;
    public const int LOGPIXELSX = 88;
    public const int BLACK_BRUSH = 4;

    // 系统光标（MAKEINTRESOURCE）
    public const int IDC_ARROW = 32512;
    public const int IDC_IBEAM = 32513;
    public const int IDC_WAIT = 32514;
    public const int IDC_CROSS = 32515;
    public const int IDC_SIZENWSE = 32642;
    public const int IDC_SIZENESW = 32643;
    public const int IDC_SIZEWE = 32644;
    public const int IDC_SIZENS = 32645;
    public const int IDC_SIZEALL = 32646;
    public const int IDC_NO = 32648;
    public const int IDC_HAND = 32649;

    // DPI
    public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);
    public const int PROCESS_PER_MONITOR_DPI_AWARE = 2;
    public const uint USER_DEFAULT_SCREEN_DPI = 96;
}
