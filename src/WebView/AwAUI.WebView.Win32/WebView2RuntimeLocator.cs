using System;
using System.IO;
using System.Runtime.InteropServices;

namespace AwAUI.WebView.Win32;

/// <summary>
/// 零 <c>WebView2Loader.dll</c> 纯 C# WebView2 Runtime 发现器（design/31 §4.1，D56）：
/// 按官方优先级探测环境变量与 Windows 注册表（Evergreen Runtime → Edge Beta/Dev/Canary），
/// 直接定位并加载 <c>EBWebView\&lt;arch&gt;\EmbeddedBrowserWebView.dll</c>。
/// </summary>
public static unsafe class WebView2RuntimeLocator
{
    public const string BrowserExecutableFolderEnvVar = "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER";

    // EdgeUpdate ClientState GUID（官方 WebView2Loader 同款顺序）
    internal static readonly string[] ClientGuids =
    {
        "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}", // Evergreen WebView2 Runtime
        "{2CD8A007-E189-409D-A2C8-9AF4EF3C72AA}", // Edge Beta
        "{0D50BFEC-CD6A-4F9A-964C-C7416E3ACB10}", // Edge Dev
        "{65C35B14-6C1D-4122-AC46-7148CC9D6497}", // Edge Canary
    };

    // 64 位 Windows 上预定义 HKEY 必须按有符号 32 位符号扩展（0xFFFFFFFF80000001 / 0xFFFFFFFF80000002），否则 RegOpenKeyExW 返回 ERROR_INVALID_HANDLE
    static readonly IntPtr HKEY_CURRENT_USER = new(unchecked((int)0x80000001));
    static readonly IntPtr HKEY_LOCAL_MACHINE = new(unchecked((int)0x80000002));
    const uint KEY_READ = 0x20019;
    const uint REG_SZ = 1;

    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern int RegOpenKeyExW(IntPtr hKey, char* subKey, uint options, uint samDesired, out IntPtr result);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern int RegQueryValueExW(IntPtr hKey, char* valueName, IntPtr reserved, out uint type, byte* data, ref uint dataBytes);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern int RegCloseKey(IntPtr hKey);

    /// <summary>根据进程架构返回 <c>EBWebView</c> 下的子目录名。</summary>
    public static string GetArchFolder(Architecture arch) => arch switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => "x64",
    };

    /// <summary>
    /// 从给定的 Runtime 目录拼出 <c>EmbeddedBrowserWebView.dll</c> 路径（纯逻辑，跨平台可测）。
    /// 支持目录本身已是 <c>EBWebView\&lt;arch&gt;</c> 或上级根目录两种形态。
    /// </summary>
    public static string ResolveEmbeddedDllPath(string runtimeFolder, Architecture arch)
    {
        if (string.IsNullOrWhiteSpace(runtimeFolder))
            throw new ArgumentException("Runtime folder cannot be empty.", nameof(runtimeFolder));

        string trimmed = runtimeFolder.Trim().Trim('"').TrimEnd('\\', '/');
        if (trimmed.EndsWith("EmbeddedBrowserWebView.dll", StringComparison.OrdinalIgnoreCase))
            return trimmed;

        string archName = GetArchFolder(arch);
        if (trimmed.EndsWith("\\" + archName, StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("/" + archName, StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(trimmed, "EmbeddedBrowserWebView.dll");
        }

        return Path.Combine(trimmed, "EBWebView", archName, "EmbeddedBrowserWebView.dll");
    }

    /// <summary>尝试定位当前 Windows 机器上的 <c>EmbeddedBrowserWebView.dll</c> 与对应浏览器目录。</summary>
    public static bool TryLocate(out string embeddedDllPath, out string browserFolder)
    {
        embeddedDllPath = string.Empty;
        browserFolder = string.Empty;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;

        var arch = RuntimeInformation.ProcessArchitecture;
        string? envFolder = Environment.GetEnvironmentVariable(BrowserExecutableFolderEnvVar);
        if (!string.IsNullOrWhiteSpace(envFolder))
        {
            string dll = ResolveEmbeddedDllPath(envFolder!, arch);
            if (File.Exists(dll))
            {
                embeddedDllPath = dll;
                browserFolder = envFolder!.Trim().Trim('"');
                return true;
            }
        }

        for (int i = 0; i < ClientGuids.Length; i++)
        {
            string guid = ClientGuids[i];
            if (TryQueryClient(HKEY_CURRENT_USER, @"Software\Microsoft\EdgeUpdate\Clients\" + guid, arch, out embeddedDllPath, out browserFolder))
                return true;
            if (TryQueryClient(HKEY_LOCAL_MACHINE, @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + guid, arch, out embeddedDllPath, out browserFolder))
                return true;
            if (TryQueryClient(HKEY_LOCAL_MACHINE, @"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + guid, arch, out embeddedDllPath, out browserFolder))
                return true;
        }

        return false;
    }

    static bool TryQueryClient(IntPtr root, string subKey, Architecture arch, out string embeddedDllPath, out string browserFolder)
    {
        embeddedDllPath = string.Empty;
        browserFolder = string.Empty;
        string? ebWebView = ReadRegString(root, subKey, "ebwebview");
        if (!string.IsNullOrWhiteSpace(ebWebView))
        {
            string dll = ResolveEmbeddedDllPath(ebWebView!, arch);
            if (File.Exists(dll))
            {
                embeddedDllPath = dll;
                browserFolder = ebWebView!;
                return true;
            }
        }

        string? location = ReadRegString(root, subKey, "location");
        string? pv = ReadRegString(root, subKey, "pv");
        if (!string.IsNullOrWhiteSpace(location) && !string.IsNullOrWhiteSpace(pv))
        {
            string versioned = Path.Combine(location!, pv!);
            string dll = ResolveEmbeddedDllPath(versioned, arch);
            if (File.Exists(dll))
            {
                embeddedDllPath = dll;
                browserFolder = versioned;
                return true;
            }
        }

        return false;
    }

    static string? ReadRegString(IntPtr root, string subKey, string valueName)
    {
        IntPtr key;
        fixed (char* pSub = subKey)
        {
            if (RegOpenKeyExW(root, pSub, 0, KEY_READ, out key) != 0) return null;
        }
        try
        {
            uint type;
            uint size = 0;
            fixed (char* pVal = valueName)
            {
                if (RegQueryValueExW(key, pVal, IntPtr.Zero, out type, null, ref size) != 0 || type != REG_SZ || size < 2 || size > 65536)
                    return null;
                var managed = new byte[size];
                fixed (byte* buf = managed)
                {
                    if (RegQueryValueExW(key, pVal, IntPtr.Zero, out type, buf, ref size) != 0 || type != REG_SZ)
                        return null;
                    int chars = (int)(size / 2);
                    while (chars > 0 && ((char*)buf)[chars - 1] == '\0') chars--;
                    return chars > 0 ? new string((char*)buf, 0, chars) : null;
                }
            }
        }
        finally
        {
            RegCloseKey(key);
        }
    }
}
