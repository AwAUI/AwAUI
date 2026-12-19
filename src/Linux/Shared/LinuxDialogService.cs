using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.Linux.Shared;

/// <summary>
/// Linux 原生消息框：KDE 上优先 kdialog，其余桌面优先 zenity，另一个作为回退；两者都没有时返回
/// <see cref="MessageBoxResult.Unsupported"/>（<see cref="IsSupported"/> 也为 false）。参数逐个传递，不经过 shell；
/// zenity 使用 <c>--no-markup</c>，文本不会被当作 Pango 标记解析。取消令牌触发时结束子进程。
/// </summary>
internal sealed class LinuxDialogService : DialogService
{
    bool? _supported;

    public override bool IsSupported => _supported ??=
        LinuxStorageProvider.FindExecutable("zenity") is not null || LinuxStorageProvider.FindExecutable("kdialog") is not null;

    public override async Task<MessageBoxResult> ShowAsync(MessageBoxOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        bool kde = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")?.Contains("KDE", StringComparison.OrdinalIgnoreCase) == true;
        string[] tools = kde ? ["kdialog", "zenity"] : ["zenity", "kdialog"];
        foreach (string tool in tools)
        {
            if (LinuxStorageProvider.FindExecutable(tool) is not { } executable) continue;
            var arguments = LinuxDialogArguments.Build(tool, options);
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string argument in arguments) info.ArgumentList.Add(argument);
            try
            {
                using var process = Process.Start(info);
                if (process is null) continue;
                using var registration = cancellationToken.Register(() =>
                {
                    try { process.Kill(); }
                    catch (Exception ex) when (ex is ExternalException or InvalidOperationException or NotSupportedException) { }
                });
                var stdout = LinuxFileDialogArguments.ReadCappedAsync(process.StandardOutput, 256, cancellationToken);
                var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, 4096, cancellationToken);
                await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
                return LinuxDialogArguments.ParseResult(tool, options.Buttons, process.ExitCode, await stdout.ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is ExternalException or InvalidOperationException or NotSupportedException or IOException)
            {
                LinuxDiagnosticsLog.Write("Dialogs", $"{tool} unavailable ({ex.GetType().Name}).");
            }
        }
        _supported = false;
        return MessageBoxResult.Unsupported;
    }
}

/// <summary>zenity / kdialog 消息框的参数与结果映射（纯逻辑）。</summary>
internal static class LinuxDialogArguments
{
    /// <summary>YesNoCancel 时 zenity 的额外取消按钮文字（按下时输出到 stdout）。</summary>
    public const string ZenityCancel = "Cancel";

    public static IReadOnlyList<string> Build(string tool, MessageBoxOptions options)
    {
        string title = Clean(options.Title);
        string text = Clean(string.IsNullOrEmpty(options.Message) ? options.Title : options.Message);
        string? confirm = options.ConfirmText is { Length: > 0 } c ? Clean(c) : null;
        string? cancel = options.CancelText is { Length: > 0 } x ? Clean(x) : null;
        var args = new List<string>();
        if (tool == "kdialog")
        {
            bool warn = options.IsDestructive || options.Kind is MessageBoxKind.Warning or MessageBoxKind.Error;
            args.Add(options.Buttons switch
            {
                MessageBoxButtons.Ok => options.Kind switch
                {
                    MessageBoxKind.Error => "--error",
                    MessageBoxKind.Warning => "--sorry",
                    _ => "--msgbox",
                },
                MessageBoxButtons.YesNoCancel => warn ? "--warningyesnocancel" : "--yesnocancel",
                _ => warn ? "--warningyesno" : "--yesno",
            });
            args.Add(text);
            args.Add("--title");
            args.Add(title);
            if (options.Buttons != MessageBoxButtons.Ok)
            {
                args.Add("--yes-label");
                args.Add(confirm ?? (options.Buttons == MessageBoxButtons.OkCancel ? "OK" : "Yes"));
                args.Add("--no-label");
                args.Add(cancel ?? (options.Buttons == MessageBoxButtons.OkCancel ? "Cancel" : "No"));
            }
            else if (confirm is not null)
            {
                args.Add("--ok-label");
                args.Add(confirm);
            }
            return args;
        }

        // zenity
        if (options.Buttons == MessageBoxButtons.Ok)
        {
            args.Add(options.Kind switch
            {
                MessageBoxKind.Error => "--error",
                MessageBoxKind.Warning => "--warning",
                _ => "--info",
            });
            if (confirm is not null) { args.Add("--ok-label"); args.Add(confirm); }
        }
        else
        {
            args.Add("--question");
            args.Add("--ok-label");
            args.Add(confirm ?? (options.Buttons == MessageBoxButtons.OkCancel ? "OK" : "Yes"));
            args.Add("--cancel-label");
            args.Add(cancel ?? (options.Buttons == MessageBoxButtons.OkCancel ? "Cancel" : "No"));
            if (options.Buttons == MessageBoxButtons.YesNoCancel) { args.Add("--extra-button"); args.Add(ZenityCancel); }
            if (options.IsDestructive) args.Add("--default-cancel");
        }
        args.Add("--title");
        args.Add(title);
        args.Add("--text");
        args.Add(text);
        args.Add("--no-markup");
        args.Add("--modal");
        return args;
    }

    public static MessageBoxResult ParseResult(string tool, MessageBoxButtons buttons, int exitCode, string stdout)
    {
        bool yes = buttons is MessageBoxButtons.YesNo or MessageBoxButtons.YesNoCancel;
        if (exitCode == 0) return buttons == MessageBoxButtons.Ok || buttons == MessageBoxButtons.OkCancel ? MessageBoxResult.Ok : MessageBoxResult.Yes;
        if (tool == "kdialog")
        {
            return (exitCode, buttons) switch
            {
                (1, MessageBoxButtons.OkCancel) => MessageBoxResult.Cancel,
                (1, _) when yes => MessageBoxResult.No,
                (2, MessageBoxButtons.YesNoCancel) => MessageBoxResult.Cancel,
                _ => MessageBoxResult.None,
            };
        }
        // zenity：取消 / 关闭为 1；额外按钮也是 1，但把按钮文字写到 stdout
        if (exitCode == 1)
        {
            if (buttons == MessageBoxButtons.YesNoCancel && stdout.Trim() == ZenityCancel) return MessageBoxResult.Cancel;
            return buttons switch
            {
                MessageBoxButtons.OkCancel => MessageBoxResult.Cancel,
                MessageBoxButtons.YesNo or MessageBoxButtons.YesNoCancel => MessageBoxResult.No,
                _ => MessageBoxResult.None,
            };
        }
        return MessageBoxResult.None;
    }

    /// <summary>保留换行与制表符，去掉其他控制字符；限制长度。</summary>
    static string Clean(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(Math.Min(value.Length, 8192));
        foreach (char ch in value)
        {
            if (sb.Length >= 8192) break;
            if (ch == '\n' || ch == '\t' || (ch >= 0x20 && ch != 0x7F)) sb.Append(ch);
        }
        return sb.ToString();
    }
}
