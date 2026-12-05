using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AwAUI.Rhi.Vulkan.Interop;

/// <summary>
/// 跨平台安全探测并装载 Vulkan Loader（libvulkan.so.1 / libvulkan.so / vulkan-1.dll /
/// libvulkan.1.dylib / libMoltenVK.dylib），并支持环境变量 <c>AWAUI_VULKAN_LIBRARY</c> 显式指定路径。
/// 任何一步失败都返回 <see cref="IntPtr.Zero"/>，绝不抛出。
/// </summary>
internal static class VulkanLibraryLoader
{
    public const string LibraryEnvironmentVariable = "AWAUI_VULKAN_LIBRARY";

    internal static IntPtr TryLoadVulkan()
    {
        var candidates = BuildCandidateNames();
        for (int i = 0; i < candidates.Count; i++)
        {
            IntPtr handle;
            try { handle = TryLoadOne(candidates[i]); }
            catch { handle = IntPtr.Zero; }
            if (handle != IntPtr.Zero) return handle;
        }
        return IntPtr.Zero;
    }

    internal static List<string> BuildCandidateNames()
    {
        var list = new List<string>(8);
        string? explicitPath = ReadEnvironment(LibraryEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(explicitPath))
            list.Add(explicitPath!.Trim());

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            list.Add("vulkan-1.dll");
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            list.Add("libvulkan.1.dylib");
            list.Add("libvulkan.dylib");
            list.Add("libMoltenVK.dylib");
            list.Add("/usr/local/lib/libvulkan.1.dylib");
            list.Add("/opt/homebrew/lib/libvulkan.1.dylib");
        }
        else
        {
            // Linux / Android / HarmonyOS (OpenHarmony 仅提供 libvulkan.so，桌面 Linux 通常为 libvulkan.so.1)
            list.Add("libvulkan.so.1");
            list.Add("libvulkan.so");
        }
        return list;
    }

    internal static IntPtr TryGetExport(IntPtr handle, string name)
    {
        if (handle == IntPtr.Zero || string.IsNullOrEmpty(name)) return IntPtr.Zero;
        try { return TryGetExportOne(handle, name); }
        catch { return IntPtr.Zero; }
    }

    internal static IntPtr GetWin32ModuleHandle()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return IntPtr.Zero;
        try { return GetModuleHandleW(IntPtr.Zero); }
        catch { return IntPtr.Zero; }
    }

    static string? ReadEnvironment(string name)
    {
        try { return Environment.GetEnvironmentVariable(name); }
        catch (System.Security.SecurityException) { return null; }
    }

    [DllImport("kernel32", SetLastError = true)]
    static extern IntPtr GetModuleHandleW(IntPtr moduleName);

#if NETSTANDARD2_0
    static IntPtr TryLoadOne(string name)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return LoadLibraryW(name);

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

    const int RtldNow = 2;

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
    static IntPtr TryLoadOne(string name) =>
        NativeLibrary.TryLoad(name, out var handle) ? handle : IntPtr.Zero;

    static IntPtr TryGetExportOne(IntPtr handle, string name) =>
        NativeLibrary.TryGetExport(handle, name, out var address) ? address : IntPtr.Zero;
#endif
}
