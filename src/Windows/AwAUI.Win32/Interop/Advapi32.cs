using System;
using System.Runtime.InteropServices;

namespace AwAUI.Win32.Interop;

/// <summary>advapi32 的裸互操作（外观偏好读取与未打包应用通知 AUMID 注册）。</summary>
internal static unsafe class Advapi32
{
    const string Lib = "advapi32.dll";

    /// <summary>HKEY_CURRENT_USER（预定义句柄，32 位时符号扩展为 0x80000001）。</summary>
    public static readonly IntPtr HKEY_CURRENT_USER = new(unchecked((int)0x80000001));
    /// <summary>HKEY_LOCAL_MACHINE（预定义句柄，32 位时符号扩展为 0x80000002）。</summary>
    public static readonly IntPtr HKEY_LOCAL_MACHINE = new(unchecked((int)0x80000002));

    public const int KEY_READ = 0x20019;
    public const int KEY_WRITE = 0x20006;
    public const uint REG_SZ = 1;
    public const uint REG_EXPAND_SZ = 2;
    public const uint REG_DWORD = 4;

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int RegOpenKeyExW(IntPtr key, char* subKey, uint options, int samDesired, out IntPtr result);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int RegCreateKeyExW(
        IntPtr key,
        char* subKey,
        uint reserved,
        char* lpClass,
        uint options,
        int samDesired,
        IntPtr securityAttributes,
        out IntPtr result,
        out uint disposition);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int RegQueryValueExW(IntPtr key, char* valueName, IntPtr reserved, out uint type, byte* data, ref uint dataSize);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int RegSetValueExW(IntPtr key, char* valueName, uint reserved, uint type, byte* data, uint dataSize);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int RegCloseKey(IntPtr key);
}
