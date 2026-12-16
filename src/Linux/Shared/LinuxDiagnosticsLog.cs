using System;
using System.Globalization;
using System.IO;

namespace AwAUI.Linux.Shared;

/// <summary>
/// Best-effort Linux backend diagnostics (backend choice, X11 / XInput2 / visual / SHM state, renderer, a11y bridge).
/// Lines are appended to the file named by <c>AWAUI_LINUX_LOG</c> (the Linux counterpart of <c>AWAUI_WIN32_LOG</c>), and
/// mirrored to stderr when <c>AWAUI_X11_DEBUG=1</c>. Writes never throw and do nothing when neither is configured.
/// Linked into each Linux assembly that reports (internal per assembly); the environment variable is the only contract.
/// </summary>
internal static class LinuxDiagnosticsLog
{
    public const string LogFileVariable = "AWAUI_LINUX_LOG";

    static readonly object s_gate = new();

    public static bool IsEnabled =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(LogFileVariable))
        || Environment.GetEnvironmentVariable("AWAUI_X11_DEBUG") == "1";

    /// <summary>Appends <c>[utc] [source] message</c>.</summary>
    public static void Write(string source, string message)
    {
        try
        {
            string? path = Environment.GetEnvironmentVariable(LogFileVariable);
            bool stderr = Environment.GetEnvironmentVariable("AWAUI_X11_DEBUG") == "1";
            if (string.IsNullOrWhiteSpace(path) && !stderr) return;
            string line = string.Create(CultureInfo.InvariantCulture, $"[{DateTime.UtcNow:O}] [{source}] {message}");
            if (stderr) Console.Error.WriteLine(line);
            if (string.IsNullOrWhiteSpace(path)) return;
            lock (s_gate) File.AppendAllText(path, line + Environment.NewLine);
        }
        catch
        {
            // Diagnostics are strictly best-effort.
        }
    }

    /// <summary>Session facts that decide the backend: XDG_SESSION_TYPE, XDG_CURRENT_DESKTOP, WAYLAND_DISPLAY / DISPLAY presence.</summary>
    public static string DescribeSession()
    {
        static string Env(string name)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrEmpty(value) ? "<unset>" : value;
        }
        return $"XDG_SESSION_TYPE={Env("XDG_SESSION_TYPE")} XDG_CURRENT_DESKTOP={Env("XDG_CURRENT_DESKTOP")} " +
               $"WAYLAND_DISPLAY={Env("WAYLAND_DISPLAY")} DISPLAY={Env("DISPLAY")} AWAUI_LINUX_BACKEND={Env("AWAUI_LINUX_BACKEND")}";
    }
}
