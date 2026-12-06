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

    static IntPtr TryLoadOne(string name) =>
        NativeLibrary.TryLoad(name, out var handle) ? handle : IntPtr.Zero;

    static IntPtr TryGetExportOne(IntPtr handle, string name) =>
        NativeLibrary.TryGetExport(handle, name, out var address) ? address : IntPtr.Zero;
}
