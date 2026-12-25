using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Platform;

/// <summary>配置应用登录自启（Launch at Login）时的可选参数。</summary>
public sealed class AutoStartOptions
{
    /// <summary>展示给用户的应用名称（如 Linux <c>.desktop</c> 的 <c>Name</c>）；为空时回退到应用标识。</summary>
    public string? DisplayName { get; set; }

    /// <summary>登录自启时附加的命令行参数（例如 <c>["--minimized"]</c> 或 <c>["--tray"]</c>）。</summary>
    public IReadOnlyList<string>? Arguments { get; set; }

    /// <summary>可选覆盖启动可执行文件路径；为空时使用当前进程可执行文件（<see cref="Environment.ProcessPath"/>）。</summary>
    public string? ExecutablePath { get; set; }

    internal AutoStartOptions Clone() => new()
    {
        DisplayName = DisplayName,
        ExecutablePath = ExecutablePath,
        Arguments = Arguments is { Count: > 0 } args ? new List<string>(args) : null,
    };
}

/// <summary>
/// 跨平台开机自启（登录时启动）服务：通过 <see cref="PlatformServices.AutoStart"/> 或
/// <see cref="PlatformServices.Get{T}"/> 获取（#215）。
/// </summary>
public abstract class AutoStartService
{
    /// <summary>当前平台是否支持配置登录自启。</summary>
    public virtual bool IsSupported => true;

    /// <summary>查询当前应用是否已启用登录自启。</summary>
    public abstract Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default);

    /// <summary>启用或禁用登录自启；操作生效时返回 true，不支持或失败时返回 false。</summary>
    public abstract Task<bool> SetEnabledAsync(bool enabled, AutoStartOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>基于内存状态的 <see cref="AutoStartService"/>（供无头测试与自定义宿主使用）。</summary>
public sealed class MemoryAutoStartService : AutoStartService
{
    readonly object _gate = new();
    bool _enabled;
    bool _supported = true;
    AutoStartOptions? _lastOptions;

    public override bool IsSupported => _supported;

    /// <summary>测试可切换模拟是否支持开机自启。</summary>
    public void SetSupported(bool supported) => _supported = supported;

    /// <summary>当前是否处于启用状态。</summary>
    public bool IsEnabled
    {
        get { lock (_gate) return _enabled; }
        set { lock (_gate) _enabled = value; }
    }

    /// <summary>最近一次 <see cref="SetEnabledAsync"/> 传入的选项快照（禁用时置 null）。</summary>
    public AutoStartOptions? LastOptions
    {
        get { lock (_gate) return _lastOptions?.Clone(); }
    }

    public override Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_supported) return Task.FromResult(false);
        lock (_gate) return Task.FromResult(_enabled);
    }

    public override Task<bool> SetEnabledAsync(bool enabled, AutoStartOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_supported) return Task.FromResult(false);
        lock (_gate)
        {
            _enabled = enabled;
            _lastOptions = enabled ? options?.Clone() : null;
        }
        return Task.FromResult(true);
    }
}

/// <summary>
/// 桌面平台登录自启实现（NativeAOT 安全、零外部依赖）：
/// <list type="bullet">
/// <item>Windows：<c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>（<c>advapi32.dll</c>）</item>
/// <item>macOS：<c>~/Library/LaunchAgents/&lt;appId&gt;.plist</c></item>
/// <item>Linux：<c>$XDG_CONFIG_HOME/autostart/&lt;appId&gt;.desktop</c>（默认 <c>~/.config/autostart/</c>）</item>
/// </list>
/// </summary>
public sealed class DesktopAutoStartService : AutoStartService
{
    const string WindowsRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static readonly IntPtr HKEY_CURRENT_USER = unchecked((IntPtr)(int)0x80000001);
    const uint KEY_QUERY_VALUE = 0x0001;
    const uint KEY_SET_VALUE = 0x0002;
    const uint REG_SZ = 1;
    const int ERROR_SUCCESS = 0;
    const int ERROR_FILE_NOT_FOUND = 2;

    readonly string _appId;
    readonly string? _overrideDirectory;
    readonly AutoStartBackendKind _backend;

    public DesktopAutoStartService(string appId)
        : this(appId, DetectBackend(), overrideDirectory: null)
    {
    }

    internal DesktopAutoStartService(string appId, AutoStartBackendKind backend, string? overrideDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(appId))
            throw new ArgumentException("AppId must not be null or whitespace.", nameof(appId));
        _appId = appId.Trim();
        _backend = backend;
        _overrideDirectory = overrideDirectory;
    }

    internal enum AutoStartBackendKind
    {
        Unsupported,
        Windows,
        MacOS,
        Linux,
    }

    static AutoStartBackendKind DetectBackend()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return AutoStartBackendKind.Windows;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return AutoStartBackendKind.MacOS;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return AutoStartBackendKind.Linux;
        return AutoStartBackendKind.Unsupported;
    }

    public override bool IsSupported => _backend != AutoStartBackendKind.Unsupported;

    public override Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(IsEnabledCore());
    }

    public override Task<bool> SetEnabledAsync(bool enabled, AutoStartOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(SetEnabledCore(enabled, options));
    }

    bool IsEnabledCore()
    {
        try
        {
            return _backend switch
            {
                AutoStartBackendKind.Windows => IsWindowsRunEntryPresent(SanitizeEntryName(_appId)),
                AutoStartBackendKind.MacOS => File.Exists(GetMacPlistPath(_appId, _overrideDirectory)),
                AutoStartBackendKind.Linux => File.Exists(GetLinuxDesktopFilePath(_appId, _overrideDirectory)),
                _ => false,
            };
        }
        catch
        {
            return false;
        }
    }

    bool SetEnabledCore(bool enabled, AutoStartOptions? options)
    {
        try
        {
            string entryName = SanitizeEntryName(_appId);
            if (!enabled)
            {
                return _backend switch
                {
                    AutoStartBackendKind.Windows => DeleteWindowsRunEntry(entryName),
                    AutoStartBackendKind.MacOS => DeleteFileIfExists(GetMacPlistPath(_appId, _overrideDirectory)),
                    AutoStartBackendKind.Linux => DeleteFileIfExists(GetLinuxDesktopFilePath(_appId, _overrideDirectory)),
                    _ => false,
                };
            }

            string? executable = !string.IsNullOrWhiteSpace(options?.ExecutablePath)
                ? options!.ExecutablePath!.Trim()
                : Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executable)) return false;

            string displayName = !string.IsNullOrWhiteSpace(options?.DisplayName)
                ? options!.DisplayName!.Trim()
                : _appId;
            var arguments = options?.Arguments;

            switch (_backend)
            {
                case AutoStartBackendKind.Windows:
                    return SetWindowsRunEntry(entryName, FormatWindowsCommandLine(executable, arguments));

                case AutoStartBackendKind.MacOS:
                {
                    string path = GetMacPlistPath(_appId, _overrideDirectory);
                    string? dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    string plist = BuildMacLaunchAgentPlist(entryName, executable, arguments);
                    File.WriteAllText(path, plist, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    return true;
                }

                case AutoStartBackendKind.Linux:
                {
                    string path = GetLinuxDesktopFilePath(_appId, _overrideDirectory);
                    string? dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    string desktop = BuildLinuxDesktopEntry(displayName, executable, arguments);
                    File.WriteAllText(path, desktop, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    return true;
                }

                default:
                    return false;
            }
        }
        catch
        {
            return false;
        }
    }

    static bool DeleteFileIfExists(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        return true;
    }

    // ------------------------------------------------------------ 纯逻辑（跨平台单测覆盖）

    internal static string SanitizeEntryName(string appId)
    {
        string raw = string.IsNullOrWhiteSpace(appId) ? "AwAUI.App" : appId.Trim();
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsLetterOrDigit(c) || c is '.' or '-' or '_') sb.Append(c);
            else sb.Append('_');
        }
        return sb.Length > 0 ? sb.ToString() : "AwAUI.App";
    }

    internal static string GetMacPlistPath(string appId, string? overrideDirectory = null)
    {
        string dir = !string.IsNullOrEmpty(overrideDirectory)
            ? overrideDirectory
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents");
        return Path.Combine(dir, SanitizeEntryName(appId) + ".plist");
    }

    internal static string GetLinuxDesktopFilePath(string appId, string? overrideDirectory = null)
    {
        string dir;
        if (!string.IsNullOrEmpty(overrideDirectory))
        {
            dir = overrideDirectory;
        }
        else
        {
            string? xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            string configRoot = !string.IsNullOrWhiteSpace(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            dir = Path.Combine(configRoot, "autostart");
        }
        return Path.Combine(dir, SanitizeEntryName(appId) + ".desktop");
    }

    /// <summary>按 Windows <c>CommandLineToArgvW</c> 规则拼装注册表 Run 值命令行。</summary>
    internal static string FormatWindowsCommandLine(string executablePath, IReadOnlyList<string>? arguments)
    {
        var sb = new StringBuilder();
        AppendWindowsArgument(sb, executablePath, forceQuote: true);
        if (arguments is not null)
        {
            for (int i = 0; i < arguments.Count; i++)
            {
                string arg = arguments[i];
                if (arg is null) continue;
                sb.Append(' ');
                AppendWindowsArgument(sb, arg, forceQuote: false);
            }
        }
        return sb.ToString();
    }

    static void AppendWindowsArgument(StringBuilder sb, string arg, bool forceQuote)
    {
        bool needsQuote = forceQuote || arg.Length == 0;
        if (!needsQuote)
        {
            for (int i = 0; i < arg.Length; i++)
            {
                if (char.IsWhiteSpace(arg[i]) || arg[i] == '"')
                {
                    needsQuote = true;
                    break;
                }
            }
        }
        if (!needsQuote)
        {
            sb.Append(arg);
            return;
        }
        sb.Append('"');
        int backslashes = 0;
        for (int i = 0; i < arg.Length; i++)
        {
            char c = arg[i];
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(c);
            }
        }
        if (backslashes > 0) sb.Append('\\', backslashes * 2);
        sb.Append('"');
    }

    /// <summary>构造 macOS LaunchAgent XML plist。</summary>
    internal static string BuildMacLaunchAgentPlist(string label, string executablePath, IReadOnlyList<string>? arguments)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">");
        sb.AppendLine("<plist version=\"1.0\">");
        sb.AppendLine("<dict>");
        sb.AppendLine("  <key>Label</key>");
        sb.Append("  <string>").Append(EscapeXml(label)).AppendLine("</string>");
        sb.AppendLine("  <key>ProgramArguments</key>");
        sb.AppendLine("  <array>");
        sb.Append("    <string>").Append(EscapeXml(executablePath)).AppendLine("</string>");
        if (arguments is not null)
        {
            for (int i = 0; i < arguments.Count; i++)
            {
                if (arguments[i] is { } arg)
                    sb.Append("    <string>").Append(EscapeXml(arg)).AppendLine("</string>");
            }
        }
        sb.AppendLine("  </array>");
        sb.AppendLine("  <key>RunAtLoad</key>");
        sb.AppendLine("  <true/>");
        sb.AppendLine("  <key>ProcessType</key>");
        sb.AppendLine("  <string>Interactive</string>");
        sb.AppendLine("</dict>");
        sb.AppendLine("</plist>");
        return sb.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    static string EscapeXml(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&apos;"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>构造符合 freedesktop Desktop Entry 规范的 Linux autostart <c>.desktop</c> 文件。</summary>
    internal static string BuildLinuxDesktopEntry(string displayName, string executablePath, IReadOnlyList<string>? arguments)
    {
        var exec = new StringBuilder();
        AppendDesktopExecArg(exec, executablePath);
        if (arguments is not null)
        {
            for (int i = 0; i < arguments.Count; i++)
            {
                if (arguments[i] is not { } arg) continue;
                exec.Append(' ');
                AppendDesktopExecArg(exec, arg);
            }
        }

        string safeName = displayName.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
        return string.Concat(
            "[Desktop Entry]\n",
            "Type=Application\n",
            "Version=1.0\n",
            "Name=", safeName, "\n",
            "Exec=", exec.ToString(), "\n",
            "Terminal=false\n",
            "X-GNOME-Autostart-enabled=true\n");
    }

    static void AppendDesktopExecArg(StringBuilder sb, string arg)
    {
        // Desktop Entry Spec Exec quoting: quote if empty or contains reserved chars; escape ", `, $, \ and %.
        bool quote = arg.Length == 0;
        if (!quote)
        {
            foreach (char c in arg)
            {
                if (char.IsWhiteSpace(c) || "\"`$>\\<~|&;()*?#'".IndexOf(c) >= 0)
                {
                    quote = true;
                    break;
                }
            }
        }
        if (quote) sb.Append('"');
        foreach (char c in arg)
        {
            if (c == '%')
            {
                sb.Append("%%");
            }
            else if (quote && (c is '"' or '`' or '$' or '\\'))
            {
                sb.Append('\\').Append(c);
            }
            else
            {
                sb.Append(c);
            }
        }
        if (quote) sb.Append('"');
    }

    // ------------------------------------------------------------ Win32 Registry P/Invoke

    static unsafe bool IsWindowsRunEntryPresent(string valueName)
    {
        IntPtr hKey = IntPtr.Zero;
        if (RegOpenKeyExW(HKEY_CURRENT_USER, WindowsRunKey, 0, KEY_QUERY_VALUE, out hKey) != ERROR_SUCCESS)
            return false;
        try
        {
            uint type = 0;
            uint size = 0;
            int status = RegQueryValueExW(hKey, valueName, IntPtr.Zero, &type, IntPtr.Zero, &size);
            return status == ERROR_SUCCESS && type == REG_SZ && size > sizeof(char);
        }
        finally
        {
            RegCloseKey(hKey);
        }
    }

    static unsafe bool SetWindowsRunEntry(string valueName, string commandLine)
    {
        IntPtr hKey = IntPtr.Zero;
        if (RegCreateKeyExW(HKEY_CURRENT_USER, WindowsRunKey, 0, null, 0, KEY_SET_VALUE, IntPtr.Zero, out hKey, out _) != ERROR_SUCCESS)
            return false;
        try
        {
            fixed (char* ptr = commandLine)
            {
                uint byteCount = (uint)((commandLine.Length + 1) * sizeof(char));
                return RegSetValueExW(hKey, valueName, 0, REG_SZ, (IntPtr)ptr, byteCount) == ERROR_SUCCESS;
            }
        }
        finally
        {
            RegCloseKey(hKey);
        }
    }

    static bool DeleteWindowsRunEntry(string valueName)
    {
        IntPtr hKey = IntPtr.Zero;
        int open = RegOpenKeyExW(HKEY_CURRENT_USER, WindowsRunKey, 0, KEY_SET_VALUE, out hKey);
        if (open == ERROR_FILE_NOT_FOUND) return true;
        if (open != ERROR_SUCCESS) return false;
        try
        {
            int status = RegDeleteValueW(hKey, valueName);
            return status == ERROR_SUCCESS || status == ERROR_FILE_NOT_FOUND;
        }
        finally
        {
            RegCloseKey(hKey);
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int RegOpenKeyExW(IntPtr hKey, string subKey, uint options, uint samDesired, out IntPtr phkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int RegCreateKeyExW(IntPtr hKey, string subKey, uint reserved, string? lpClass, uint dwOptions, uint samDesired, IntPtr lpSecurityAttributes, out IntPtr phkResult, out uint lpdwDisposition);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern unsafe int RegQueryValueExW(IntPtr hKey, string valueName, IntPtr reserved, uint* lpType, IntPtr lpData, uint* lpcbData);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int RegSetValueExW(IntPtr hKey, string valueName, uint reserved, uint dwType, IntPtr lpData, uint cbData);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int RegDeleteValueW(IntPtr hKey, string valueName);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    static extern int RegCloseKey(IntPtr hKey);
}
