using System;
using System.Runtime.InteropServices;

namespace AwAUI.Rhi.Gles.Interop;

/// <summary>
/// 按名字列表安全地探测并装载原生库、解析导出符号。任何一步失败都返回 <see cref="IntPtr.Zero"/>，
/// 绝不抛出（GEles 设备据此把 <c>IsSupported</c> 判为 false）。
/// <para>使用现代 .NET 的 <c>NativeLibrary</c> API，兼容裁剪与 NativeAOT。</para>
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
            return unsafe(Marshal.GetDelegateForFunctionPointer<T>(address));
        }
        catch (ArgumentException) { return null; }
    }

    static IntPtr TryLoadOne(string name)
    {
        IntPtr handle;
        return NativeLibrary.TryLoad(name, out handle) ? handle : IntPtr.Zero;
    }

    static IntPtr TryGetExportOne(IntPtr handle, string name) =>
        NativeLibrary.TryGetExport(handle, name, out var address) ? address : IntPtr.Zero;
}
