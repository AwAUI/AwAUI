using System;
using System.Runtime.InteropServices;

namespace AwAUI.Rhi.Gles.Interop;

/// <summary>
/// 按名字列表安全地探测并装载原生库、解析导出符号。任何一步失败都返回 <see cref="IntPtr.Zero"/>，
/// 绝不抛出（GEles 设备据此把 <c>IsSupported</c> 判为 false）。
/// <para>net8+ 用 <c>NativeLibrary</c>；netstandard2.0 退回 LoadLibraryW（Windows）/ dlopen（Unix）。</para>
/// </summary>
internal static class NativeLibraryLoader
{
    /// <summary>依次尝试装载，返回第一个成功的库句柄；都失败时返回 0。</summary>
    internal static IntPtr TryLoad(string[] names)
    {
        if (names is null || names.Length == 0) return IntPtr.Zero;
        for (int i = 0; i < names.Length; i++)
        {
            IntPtr handle;
            try { handle = TryLoadOne(names[i]); }
            catch { handle = IntPtr.Zero; }
            if (handle != IntPtr.Zero) return handle;
        }
        return IntPtr.Zero;
    }

    /// <summary>解析导出符号；失败时返回 0。</summary>
    internal static IntPtr TryGetExport(IntPtr handle, string name)
    {
        if (handle == IntPtr.Zero || string.IsNullOrEmpty(name)) return IntPtr.Zero;
        try { return TryGetExportOne(handle, name); }
        catch { return IntPtr.Zero; }
    }

    /// <summary>
    /// 把导出地址转为委托。net8+ 使用泛型重载（AOT 分析器认可，不触发 RequiresDynamicCode）；
    /// netstandard2.0 只有非泛型重载。
    /// </summary>
    internal static T? TryGetDelegate<T>(IntPtr address) where T : Delegate
    {
        if (address == IntPtr.Zero) return null;
        try
        {
#if NET5_0_OR_GREATER
            return Marshal.GetDelegateForFunctionPointer<T>(address);
#else
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
#endif
        }
        catch (ArgumentException) { return null; }
    }

#if NETSTANDARD2_0
    static IntPtr TryLoadOne(string name)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return LoadLibraryW(name);

        // Linux（glibc 2.34 起 dlopen 合并进 libc）/ Android（libdl / libc）/ macOS（libSystem）。
        var handle = DlOpenLibDlSo2(name, RtldNow);
        if (handle != IntPtr.Zero) return handle;
        handle = DlOpenLibDlSo(name, RtldNow);
        if (handle != IntPtr.Zero) return handle;
        handle = DlOpenLibC(name, RtldNow);
        if (handle != IntPtr.Zero) return handle;
        return DlOpenLibSystem(name, RtldNow);
    }

    static IntPtr TryGetExportOne(IntPtr handle, string name)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return GetProcAddress(handle, name);
        var p = DlSymLibDlSo2(handle, name);
        if (p != IntPtr.Zero) return p;
        p = DlSymLibDlSo(handle, name);
        if (p != IntPtr.Zero) return p;
        p = DlSymLibC(handle, name);
        if (p != IntPtr.Zero) return p;
        return DlSymLibSystem(handle, name);
    }

    const int RtldNow = 2; // RTLD_NOW

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibraryW([MarshalAs(UnmanagedType.LPWStr)] string fileName);

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Ansi, ExactSpelling = true)]
    static extern IntPtr GetProcAddress(IntPtr module, string procName);

    [DllImport("libdl.so.2", EntryPoint = "dlopen")] static extern IntPtr DlOpenLibDlSo2(string file, int mode);
    [DllImport("libdl.so.2", EntryPoint = "dlsym")] static extern IntPtr DlSymLibDlSo2(IntPtr handle, string symbol);
    [DllImport("libdl.so", EntryPoint = "dlopen")] static extern IntPtr DlOpenLibDlSo(string file, int mode);
    [DllImport("libdl.so", EntryPoint = "dlsym")] static extern IntPtr DlSymLibDlSo(IntPtr handle, string symbol);
    [DllImport("libc", EntryPoint = "dlopen")] static extern IntPtr DlOpenLibC(string file, int mode);
    [DllImport("libc", EntryPoint = "dlsym")] static extern IntPtr DlSymLibC(IntPtr handle, string symbol);
    [DllImport("libSystem.B.dylib", EntryPoint = "dlopen")] static extern IntPtr DlOpenLibSystem(string file, int mode);
    [DllImport("libSystem.B.dylib", EntryPoint = "dlsym")] static extern IntPtr DlSymLibSystem(IntPtr handle, string symbol);
#else
    static IntPtr TryLoadOne(string name)
    {
        IntPtr handle;
        return NativeLibrary.TryLoad(name, out handle) ? handle : IntPtr.Zero;
    }

    static IntPtr TryGetExportOne(IntPtr handle, string name) =>
        NativeLibrary.TryGetExport(handle, name, out var address) ? address : IntPtr.Zero;
#endif
}
