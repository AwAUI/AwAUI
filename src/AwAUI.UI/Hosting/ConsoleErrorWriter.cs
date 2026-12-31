using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace AwAUI.UI;

/// <summary>
/// 将宿主与生命周期内部诊断/错误输出写入标准错误。
/// 默认经 <see cref="Console.Error"/>，<see cref="Console.SetError"/> 的重定向照常生效；
/// 体积预设关闭 <see cref="SwitchName"/> 后在桌面端直接写操作系统标准错误句柄，
/// 使不使用 <see cref="Console"/> 的应用在 NativeAOT 中可将整套 <c>System.Console</c> 裁掉。
/// </summary>
internal static unsafe class ConsoleErrorWriter
{
    public const string SwitchName = "AwAUI.Desktop.ConsoleError.Enabled";

    const int StderrFd = 2;
    const int Eintr = 4;
    const int Win32StdErrorHandle = -12;

    [FeatureSwitchDefinition(SwitchName)]
    static bool UsesConsole => !AppContext.TryGetSwitch(SwitchName, out bool enabled) || enabled;

    public static void WriteLine(string message)
    {
        if (UsesConsole)
        {
            Console.Error.WriteLine(message);
            return;
        }

        WriteDirect(message + Environment.NewLine);
    }

    static void WriteDirect(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length == 0) return;

#if NET6_0_OR_GREATER
        if (OperatingSystem.IsMacOS())
        {
            WriteUnixMac(bytes);
        }
        else if (OperatingSystem.IsLinux())
        {
            WriteUnixLinux(bytes);
        }
        else if (OperatingSystem.IsWindows())
        {
            WriteWindows(bytes);
        }
#else
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            WriteUnixMac(bytes);
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            WriteUnixLinux(bytes);
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            WriteWindows(bytes);
        }
#endif
    }

    static void WriteUnixMac(byte[] bytes)
    {
        fixed (byte* p = bytes)
        {
            for (int offset = 0; offset < bytes.Length;)
            {
                nint written = mac_write(StderrFd, p + offset, (nuint)(bytes.Length - offset));
                if (written > 0) offset += (int)written;
                else if (Marshal.GetLastWin32Error() != Eintr) return;
            }
        }
    }

    static void WriteUnixLinux(byte[] bytes)
    {
        fixed (byte* p = bytes)
        {
            for (int offset = 0; offset < bytes.Length;)
            {
                nint written = libc_write(StderrFd, p + offset, (nuint)(bytes.Length - offset));
                if (written > 0) offset += (int)written;
                else if (Marshal.GetLastWin32Error() != Eintr) return;
            }
        }
    }

    static void WriteWindows(byte[] bytes)
    {
        IntPtr handle = GetStdHandle(Win32StdErrorHandle);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return;
        fixed (byte* p = bytes)
        {
            for (int offset = 0; offset < bytes.Length;)
            {
                if (!WriteFile(handle, p + offset, (uint)(bytes.Length - offset), out uint written, IntPtr.Zero) || written == 0)
                    return;
                offset += (int)written;
            }
        }
    }

    [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "write", SetLastError = true)]
    static extern nint mac_write(int fd, byte* buffer, nuint count);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    static extern nint libc_write(int fd, byte* buffer, nuint count);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool WriteFile(IntPtr hFile, byte* lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);
}
