using System;
using System.Runtime.InteropServices;

namespace AwAUI.Win32.Interop;

// Win32 结构体。全部为 blittable：句柄、WPARAM、LPARAM、指针一律用 IntPtr（随进程位数变化），
// 其余字段与 Windows SDK 头文件逐一对应；Sequential 布局按 C 的自然对齐填充，32 位与 64 位均正确。

/// <summary>POINT（windef.h）：8 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct POINT
{
    public int X, Y;
}

/// <summary>SHDRAGIMAGE（shobjidl_core.h）：供 IDragSourceHelper::InitializeFromBitmap 使用。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SHDRAGIMAGE
{
    public int cx;
    public int cy;
    public int ptOffsetX;
    public int ptOffsetY;
    public IntPtr hbmpDragImage;
    public uint crColorKey;
}

/// <summary>FLASHWINFO（winuser.h）：FlashWindowEx 参数，blittable。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct FLASHWINFO
{
    public uint cbSize;
    public IntPtr hwnd;
    public uint dwFlags;
    public uint uCount;
    public uint dwTimeout;
}

/// <summary>RECT（windef.h）：16 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RECT
{
    public int Left, Top, Right, Bottom;
    public RECT(int left, int top, int right, int bottom) { Left = left; Top = top; Right = right; Bottom = bottom; }
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>MSG（winuser.h）：x64 为 48 字节，x86 为 32 字节（含 lPrivate；较新 SDK 无条件声明该字段，多出的空间无害）。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MSG
{
    public IntPtr hwnd;
    public uint message;
    public IntPtr wParam;
    public IntPtr lParam;
    public uint time;
    public POINT pt;
    public uint lPrivate;
}

/// <summary>WNDCLASSEXW（winuser.h）：x64 为 80 字节，x86 为 48 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WNDCLASSEXW
{
    public uint cbSize;
    public uint style;
    public IntPtr lpfnWndProc;
    public int cbClsExtra;
    public int cbWndExtra;
    public IntPtr hInstance;
    public IntPtr hIcon;
    public IntPtr hCursor;
    public IntPtr hbrBackground;
    public char* lpszMenuName;
    public char* lpszClassName;
    public IntPtr hIconSm;
}

/// <summary>PAINTSTRUCT（winuser.h）：x64 为 72 字节，x86 为 64 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PAINTSTRUCT
{
    public IntPtr hdc;
    public int fErase;
    public RECT rcPaint;
    public int fRestore;
    public int fIncUpdate;
    public fixed byte rgbReserved[32];
}

/// <summary>BITMAPINFOHEADER（wingdi.h）：40 字节，与位数无关。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct BITMAPINFOHEADER
{
    public uint biSize;
    public int biWidth;
    public int biHeight;
    public ushort biPlanes;
    public ushort biBitCount;
    public uint biCompression;
    public uint biSizeImage;
    public int biXPelsPerMeter;
    public int biYPelsPerMeter;
    public uint biClrUsed;
    public uint biClrImportant;
}

/// <summary>BITMAPINFO（wingdi.h）：头 + 1 个 RGBQUAD（32 位 BI_RGB 不使用颜色表），44 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct BITMAPINFO
{
    public BITMAPINFOHEADER bmiHeader;
    public uint bmiColors;
}

/// <summary>TRACKMOUSEEVENT（winuser.h）：x64 为 24 字节，x86 为 16 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct TRACKMOUSEEVENT
{
    public uint cbSize;
    public uint dwFlags;
    public IntPtr hwndTrack;
    public uint dwHoverTime;
}

/// <summary>
/// POINTER_INFO（winuser.h）：x64 为 96 字节，x86 为 88 字节。字段顺序与 SDK 一致；
/// ULONGLONG 的自然对齐使末尾有填充，不能使用 Pack=1。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct POINTER_INFO
{
    public uint pointerType;
    public uint pointerId;
    public uint frameId;
    public uint pointerFlags;
    public IntPtr sourceDevice;
    public IntPtr hwndTarget;
    public POINT ptPixelLocation;
    public POINT ptHimetricLocation;
    public POINT ptPixelLocationRaw;
    public POINT ptHimetricLocationRaw;
    public uint dwTime;
    public uint historyCount;
    public int InputData;
    public uint dwKeyStates;
    public ulong PerformanceCount;
    public int ButtonChangeType;
}

/// <summary>POINTER_TOUCH_INFO（winuser.h）：x64 为 144 字节，x86 为 136 字节；PT_TOUCHPAD 也使用这一布局。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct POINTER_TOUCH_INFO
{
    public POINTER_INFO pointerInfo;
    public uint touchFlags;
    public uint touchMask;
    public RECT rcContact;
    public RECT rcContactRaw;
    public uint orientation;
    public uint pressure;
}

/// <summary>POINTER_PEN_INFO（winuser.h）：通用信息后跟笔的掩码、压感、旋转与倾斜。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct POINTER_PEN_INFO
{
    public POINTER_INFO pointerInfo;
    public uint penFlags;
    public uint penMask;
    public uint pressure;
    public uint rotation;
    public int tiltX;
    public int tiltY;
}

/// <summary>MINMAXINFO（winuser.h）：5 个 POINT，40 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MINMAXINFO
{
    public POINT ptReserved;
    public POINT ptMaxSize;
    public POINT ptMaxPosition;
    public POINT ptMinTrackSize;
    public POINT ptMaxTrackSize;
}

/// <summary>MONITORINFO（winuser.h）：40 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MONITORINFO
{
    public uint cbSize;
    public RECT rcMonitor;
    public RECT rcWork;
    public uint dwFlags;
}

/// <summary>MONITORINFOEXW（winuser.h）：MONITORINFO + 32 个字符的设备名，104 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct MONITORINFOEXW
{
    public uint cbSize;
    public RECT rcMonitor;
    public RECT rcWork;
    public uint dwFlags;
    public fixed char szDevice[32];
}

/// <summary>ICONINFO（winuser.h）：x64 为 32 字节，x86 为 20 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ICONINFO
{
    public int fIcon;
    public uint xHotspot;
    public uint yHotspot;
    public IntPtr hbmMask;
    public IntPtr hbmColor;
}

/// <summary>OPENFILENAMEW（commdlg.h）：与位数无关的字段顺序；指针随进程位数变化。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct OPENFILENAMEW
{
    public uint lStructSize;
    public IntPtr hwndOwner;
    public IntPtr hInstance;
    public char* lpstrFilter;
    public char* lpstrCustomFilter;
    public uint nMaxCustFilter;
    public uint nFilterIndex;
    public char* lpstrFile;
    public uint nMaxFile;
    public char* lpstrFileTitle;
    public uint nMaxFileTitle;
    public char* lpstrInitialDir;
    public char* lpstrTitle;
    public uint Flags;
    public ushort nFileOffset;
    public ushort nFileExtension;
    public char* lpstrDefExt;
    public IntPtr lCustData;
    public IntPtr lpfnHook;
    public char* lpTemplateName;
    public IntPtr pvReserved;
    public uint dwReserved;
    public uint FlagsEx;
}

/// <summary>BROWSEINFOW（shlobj.h）：x64 为 56 字节，x86 为 32 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct BROWSEINFOW
{
    public IntPtr hwndOwner;
    public IntPtr pidlRoot;
    public char* pszDisplayName;
    public char* lpszTitle;
    public uint ulFlags;
    public IntPtr lpfn;
    public IntPtr lParam;
    public int iImage;
}

/// <summary>DROPFILES（shellapi.h）：20 字节；文件列表紧随其后（偏移 pFiles）。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DROPFILES
{
    public uint pFiles;
    public POINT pt;
    public int fNC;
    public int fWide;
}

/// <summary>COMPOSITIONFORM（imm.h）：28 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct COMPOSITIONFORM
{
    public uint dwStyle;
    public POINT ptCurrentPos;
    public RECT rcArea;
}

/// <summary>CANDIDATEFORM（imm.h）：32 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CANDIDATEFORM
{
    public uint dwIndex;
    public uint dwStyle;
    public POINT ptCurrentPos;
    public RECT rcArea;
}

/// <summary>HIGHCONTRASTW（winuser.h）：x64 为 16 字节，x86 为 12 字节。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HIGHCONTRASTW
{
    public uint cbSize;
    public uint dwFlags;
    public IntPtr lpszDefaultScheme;
}

/// <summary>
/// NOTIFYICONDATAW（shellapi.h，Vista 形态）。x64 为 976 字节，x86 为 956 字节；
/// cbSize 取 sizeof(NOTIFYICONDATAW)，与 SDK 的 NOTIFYICONDATAW_V3_SIZE 及以上一致。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NOTIFYICONDATAW
{
    public uint cbSize;
    public IntPtr hWnd;
    public uint uID;
    public uint uFlags;
    public uint uCallbackMessage;
    public IntPtr hIcon;
    public fixed char szTip[128];
    public uint dwState;
    public uint dwStateMask;
    public fixed char szInfo[256];
    public uint uTimeoutOrVersion;
    public fixed char szInfoTitle[64];
    public uint dwInfoFlags;
    public Guid guidItem;
    public IntPtr hBalloonIcon;
}

/// <summary>MARGINS（uxtheme.h / dwmapi.h）：DwmExtendFrameIntoClientArea 的四边像素边距（全 -1 表示整窗玻璃化）。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MARGINS
{
    public int cxLeftWidth;
    public int cxRightWidth;
    public int cyTopHeight;
    public int cyBottomHeight;

    public MARGINS(int left, int right, int top, int bottom)
    {
        cxLeftWidth = left;
        cxRightWidth = right;
        cyTopHeight = top;
        cyBottomHeight = bottom;
    }
}

/// <summary>NCCALCSIZE_PARAMS（winuser.h）：WM_NCCALCSIZE（wParam != 0）传入的非客户区计算参数。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NCCALCSIZE_PARAMS
{
    public RECT rgrc0;
    public RECT rgrc1;
    public RECT rgrc2;
    public IntPtr lppos;
}

/// <summary>APPBARDATA（shellapi.h）：SHAppBarMessage 查询自动隐藏任务栏所在边。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct APPBARDATA
{
    public uint cbSize;
    public IntPtr hWnd;
    public uint uCallbackMessage;
    public uint uEdge;
    public RECT rc;
    public IntPtr lParam;
}

/// <summary>DEVMODEW（wingdi.h，显示模式查询布局）：固定 220 字节，用于经 EnumDisplaySettingsW 读取显示器刷新率。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DEVMODEW
{
    public fixed char dmDeviceName[32];
    public ushort dmSpecVersion;
    public ushort dmDriverVersion;
    public ushort dmSize;
    public ushort dmDriverExtra;
    public uint dmFields;
    public int dmPositionX;
    public int dmPositionY;
    public uint dmDisplayOrientation;
    public uint dmDisplayFixedOutput;
    public short dmColor;
    public short dmDuplex;
    public short dmYResolution;
    public short dmTTOption;
    public short dmCollate;
    public fixed char dmFormName[32];
    public ushort dmLogPixels;
    public uint dmBitsPerPel;
    public uint dmPelsWidth;
    public uint dmPelsHeight;
    public uint dmDisplayFlags;
    public uint dmDisplayFrequency;
    public uint dmICMMethod;
    public uint dmICMIntent;
    public uint dmMediaType;
    public uint dmDitherType;
    public uint dmReserved1;
    public uint dmReserved2;
    public uint dmPanningWidth;
    public uint dmPanningHeight;
}
