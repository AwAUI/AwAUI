using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace AwAUI.MacOS.Interop;

/// <summary>
/// 把后端内部错误写到标准错误。默认经 <see cref="Console.Error"/>，<see cref="Console.SetError"/> 的重定向照常生效；
/// 体积预设关闭 <see cref="SwitchName"/> 后直接写文件描述符，应用自己不用 <see cref="Console"/> 时 NativeAOT 可以把它整个裁掉。
/// </summary>
internal static unsafe class StandardError
{
    public const string SwitchName = "AwAUI.MacOS.ConsoleError.Enabled";

    const int Descriptor = 2;
    const int EINTR = 4;

    [FeatureSwitchDefinition(SwitchName)]
    static bool UsesConsole => !AppContext.TryGetSwitch(SwitchName, out bool enabled) || enabled;

    public static void WriteLine(string message)
    {
        if (UsesConsole) Console.Error.WriteLine(message);
        else Write(Descriptor, message + "\n");
    }

    /// <summary>
    /// 从描述符的当前位置写入。不能换成 FileStream / RandomAccess：它们按自己记录的偏移写，
    /// 标准错误重定向到文件时后一条会覆盖前一条。
    /// </summary>
    internal static void Write(int descriptor, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        fixed (byte* p = bytes)
        {
            for (int offset = 0; offset < bytes.Length;)
            {
                nint written = write(descriptor, p + offset, (nuint)(bytes.Length - offset));
                if (written > 0) offset += (int)written;
                else if (Marshal.GetLastPInvokeError() != EINTR) return;
            }
        }
    }

    [DllImport("/usr/lib/libSystem.dylib", SetLastError = true)]
    static extern nint write(int fd, byte* buffer, nuint count);
}
