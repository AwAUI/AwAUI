using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using Value = AwAUI.Linux.Shared.LinuxDBusValue;

namespace AwAUI.Linux.Shared;

/// <summary>
/// 由桌面会话选择 FileChooser 后端。每次请求独占一条短连接，完成后自动移除信号订阅。
/// null 表示服务不可用；已接受的请求即使取消或失败也返回空列表，不再弹出第二个对话框。
/// </summary>
internal static class LinuxFileChooserPortal
{
    const string Service = LinuxPortalRequest.Service;
    const string Desktop = LinuxPortalRequest.DesktopPath;
    const string Chooser = "org.freedesktop.portal.FileChooser";
    const int SetupTimeout = LinuxPortalRequest.SetupTimeout;

    public static async Task<IReadOnlyList<string>?> TryPickAsync(
        LinuxFileDialogKind kind, FilePickerOptions options, Func<ValueTask<string>> getParent, CancellationToken cancellationToken)
    {
        try
        {
            using var client = LinuxDBusTransport.TryConnectSessionBus(SetupTimeout);
            if (client is null) return null;
            LinuxPortalRequest.WatchOwner(client);
            uint? version = LinuxPortalRequest.GetVersion(client, Chooser, out string? owner, out bool denied);
            if (denied) return [];
            // 老版本会忽略 directory，不能把文件选择结果当成目录。
            if (version is not { } number || owner is null || (kind == LinuxFileDialogKind.Folder && number < 3))
                return null;

            string token = LinuxPortalRequest.NewToken();
            string expected = LinuxPortalRequest.ExpectedHandle(client.UniqueName!, token);
            string parent = await getParent().ConfigureAwait(false);
            var call = CreateRequest(kind, options, parent, token);
            // 先订阅再发起请求，避免极快的响应在方法返回前丢失。
            LinuxPortalRequest.WatchResponses(client);
            cancellationToken.ThrowIfCancellationRequested();
            client.Send(call);
            LinuxDiagnosticsLog.Write("FileChooser", $"Desktop portal v{number} ({kind}, parent={parent.Length != 0}).");
            return await ReadResponseAsync(client, call.Serial, owner, expected,
                kind == LinuxFileDialogKind.Open && options.AllowMultiple, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or LinuxDBusException or UnauthorizedAccessException)
        {
            LinuxDiagnosticsLog.Write("FileChooser", $"Portal unavailable ({ex.GetType().Name}).");
            return null;
        }
    }

    internal static LinuxDBusMessage CreateRequest(LinuxFileDialogKind kind, FilePickerOptions options, string parent, string token)
    {
        var fields = new List<Value>();
        void Add(string key, Value value) => fields.Add(Value.DictEntry(Value.String(key), Value.Variant(value)));

        Add("handle_token", Value.String(token));
        if (kind == LinuxFileDialogKind.Folder) Add("directory", Value.Boolean(true));
        if (kind == LinuxFileDialogKind.Open && options.AllowMultiple) Add("multiple", Value.Boolean(true));
        if (kind == LinuxFileDialogKind.Save && LinuxFileDialogArguments.SuggestedName(options) is { } name)
            Add("current_name", Value.String(name));
        if (kind != LinuxFileDialogKind.Folder && options.FileTypes.Count > 0)
        {
            var filters = new List<Value>();
            foreach (var type in options.FileTypes)
            {
                var rules = new List<Value>();
                AddRules(rules, type.Patterns, 0);
                AddRules(rules, type.MimeTypes, 1);
                if (rules.Count == 0) continue;
                string label = LinuxFileDialogArguments.StripControl(type.Name).Trim();
                filters.Add(Value.Struct(Value.String(label.Length > 0 ? label : "Files"), Value.Array("(us)", rules)));
            }
            if (filters.Count > 0) Add("filters", Value.Array("(sa(us))", filters));
        }

        string title = LinuxFileDialogArguments.StripControl(options.Title ?? "");
        return LinuxDBusMessage.MethodCall(Service, Desktop, Chooser, kind == LinuxFileDialogKind.Save ? "SaveFile" : "OpenFile",
            Value.String(parent), Value.String(title), Value.Array("{sv}", fields));
    }

    static void AddRules(List<Value> rules, IList<string> patterns, uint kind)
    {
        foreach (string text in patterns)
        {
            if (string.IsNullOrWhiteSpace(text) || LinuxStoragePath.HasControlCharacters(text)) continue;
            rules.Add(Value.Struct(Value.UInt32(kind), Value.String(text)));
        }
    }

    /// <summary>null 表示 portal 未接受请求（可以改用 zenity / kdialog）；已接受的请求即使取消或失败也返回空列表。</summary>
    internal static async Task<IReadOnlyList<string>?> ReadResponseAsync(
        LinuxDBusClient client, uint serial, string owner, string expected, bool multiple, CancellationToken cancellationToken)
    {
        var reply = await LinuxPortalRequest.ReadResponseAsync(client, serial, owner, expected, cancellationToken).ConfigureAwait(false);
        return reply.Status switch
        {
            LinuxPortalRequestStatus.Unavailable => null,
            LinuxPortalRequestStatus.Responded => ParseResponse(reply.Response!, multiple),
            _ => [],
        };
    }

    internal static IReadOnlyList<string> ParseResponse(LinuxDBusMessage response, bool multiple)
    {
        var body = response.Body;
        if (body.Count != 2 || body[0].Signature != "u" || body[0].AsUInt32() != 0 || body[1].Signature != "a{sv}") return [];
        foreach (var entry in body[1].Items)
        {
            if (entry.Items.Count != 2 || entry.Items[0].AsString() != "uris"
                || entry.Items[1].Inner is not { Signature: "as" } uris) continue;
            var paths = new List<string>();
            foreach (var uri in uris.Items)
            {
                if (LinuxStoragePath.FromFileUri(uri.AsString()) is not { } path) continue;
                paths.Add(path);
                if (!multiple || paths.Count >= 1024) break;
            }
            return paths;
        }
        return [];
    }
}
