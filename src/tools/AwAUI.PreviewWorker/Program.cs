using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.PreviewWorker;

/// <summary>
/// Out-of-process Live Preview Worker CLI (<c>awaui-preview --connect ws://127.0.0.1:PORT/?token=...</c>
/// or newline-delimited JSON RPC over stdio).
/// Pins all <see cref="PreviewSession"/> rendering onto the main thread for <c>HeadlessDispatcher</c> thread affinity.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        string? wsUrl = null;
        int? parentPid = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] is "--connect" or "-c")
                wsUrl = args[i + 1];
            else if (args[i] == "--parent-pid" && int.TryParse(args[i + 1], out int parsedPid) && parsedPid > 0)
                parentPid = parsedPid;
        }

        if (parentPid is > 0)
            StartParentPidWatchdog(parentPid.Value);

        if (!string.IsNullOrWhiteSpace(wsUrl))
        {
            return RunWebSocketMode(new Uri(wsUrl!));
        }

        return RunStdioMode();
    }

    static void StartParentPidWatchdog(int parentPid)
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(2000);
                try
                {
                    using var p = System.Diagnostics.Process.GetProcessById(parentPid);
                    if (p.HasExited)
                        Environment.Exit(0);
                }
                catch
                {
                    Environment.Exit(0);
                }
            }
        })
        {
            IsBackground = true,
            Name = "AwAUI.PreviewWorker.ParentWatchdog",
        };
        t.Start();
    }

    static int RunStdioMode()
    {
        var sessions = new Dictionary<string, PreviewSession>(StringComparer.Ordinal);
        try
        {
            string? line;
            while ((line = Console.In.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string response = HandleCommand(sessions, line);
                Console.Out.WriteLine(response);
                Console.Out.Flush();
            }
            return 0;
        }
        finally
        {
            foreach (PreviewSession s in sessions.Values) s.Dispose();
        }
    }

    static int RunWebSocketMode(Uri endpoint)
    {
        var sessions = new Dictionary<string, PreviewSession>(StringComparer.Ordinal);
        using var queue = new BlockingCollection<(string Message, Action<string> Reply)>();
        using var cts = new CancellationTokenSource();

        Task wsTask = Task.Run(async () =>
        {
            using var ws = new ClientWebSocket();
            try
            {
                await ws.ConnectAsync(endpoint, cts.Token).ConfigureAwait(false);
                await SendTextAsync(ws, JsonSerializer.Serialize(new { type = "workerReady", pid = Environment.ProcessId }), cts.Token).ConfigureAwait(false);

                var buffer = new byte[128 * 1024];
                using var ms = new MemoryStream();
                while (ws.State == WebSocketState.Open && !cts.IsCancellationRequested)
                {
                    ms.SetLength(0);
                    WebSocketReceiveResult res;
                    do
                    {
                        res = await ws.ReceiveAsync(buffer, cts.Token).ConfigureAwait(false);
                        if (res.MessageType == WebSocketMessageType.Close) return;
                        ms.Write(buffer, 0, res.Count);
                    }
                    while (!res.EndOfMessage);

                    if (res.MessageType != WebSocketMessageType.Text) continue;
                    string text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    var replyTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Add((text, r => replyTcs.TrySetResult(r)));
                    string reply = await replyTcs.Task.ConfigureAwait(false);
                    await SendTextAsync(ws, reply, cts.Token).ConfigureAwait(false);
                }
            }
            catch { }
            finally
            {
                queue.CompleteAdding();
            }
        });

        // Main thread pumps HeadlessPlatform / PreviewSession commands (shared across all multi-tab sessionIds!)
        try
        {
            foreach (var (msg, reply) in queue.GetConsumingEnumerable())
            {
                reply(HandleCommand(sessions, msg));
            }
        }
        finally
        {
            foreach (PreviewSession s in sessions.Values) s.Dispose();
            sessions.Clear();
        }

        cts.Cancel();
        try { wsTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        return 0;
    }

    static async Task SendTextAsync(ClientWebSocket ws, string text, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
    }

    public static string HandleCommand(Dictionary<string, PreviewSession> sessions, string json)
    {
        string reqId = string.Empty;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            reqId = root.TryGetProperty("id", out var idEl) ? idEl.ToString() : string.Empty;
            string cmd = root.TryGetProperty("cmd", out var c) ? (c.GetString() ?? string.Empty) : string.Empty;
            string sessionId = root.TryGetProperty("sessionId", out var sid) && sid.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(sid.GetString())
                ? sid.GetString()!
                : "default";

            if (cmd == "closeSession")
            {
                if (sessions.Remove(sessionId, out PreviewSession? old))
                    old.Dispose();
                return JsonSerializer.Serialize(new { type = "closed", id = reqId, sessionId, activeSessions = sessions.Count });
            }

            if (!sessions.TryGetValue(sessionId, out PreviewSession? session))
            {
                if (cmd is not ("mount" or "mountBytes"))
                    return JsonSerializer.Serialize(new { type = "noop", id = reqId, reason = $"Session '{sessionId}' is not mounted." });

                session = new PreviewSession();
                sessions[sessionId] = session;
            }

            return HandleCommand(session, root, reqId);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { type = "error", id = reqId, error = ex.InnerException?.Message ?? ex.Message });
        }
    }

    public static string HandleCommand(PreviewSession session, string json)
    {
        string reqId = string.Empty;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            reqId = root.TryGetProperty("id", out var idEl) ? idEl.ToString() : string.Empty;
            return HandleCommand(session, root, reqId);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { type = "error", id = reqId, error = ex.InnerException?.Message ?? ex.Message });
        }
    }

    static string HandleCommand(PreviewSession session, JsonElement root, string reqId)
    {
        string cmd = root.TryGetProperty("cmd", out var c) ? (c.GetString() ?? string.Empty) : string.Empty;

        switch (cmd)
        {
            case "mount":
            {
                string asm = root.GetProperty("assemblyPath").GetString() ?? string.Empty;
                string typeName = root.GetProperty("componentType").GetString() ?? string.Empty;
                string? variant = root.TryGetProperty("variantId", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                IReadOnlyList<string>? refPaths = ReadStringArray(root, "referencePaths");
                IReadOnlyList<PreviewVariantDescriptor> variants = session.LoadAssemblyAndMount(asm, typeName, variant, refPaths);
                PreviewFrameOutput frame = session.RenderFrame();
                IReadOnlyList<PreviewPropDescriptor> props = session.GetProps();
                return SerializeFrame(reqId, frame, variants, props);
            }

            case "mountBytes":
            {
                byte[] dll = Convert.FromBase64String(root.GetProperty("dllBase64").GetString() ?? string.Empty);
                byte[]? pdb = root.TryGetProperty("pdbBase64", out var pb) && pb.ValueKind == JsonValueKind.String
                    ? Convert.FromBase64String(pb.GetString() ?? string.Empty)
                    : null;
                string typeName = root.GetProperty("componentType").GetString() ?? string.Empty;
                string? variant = root.TryGetProperty("variantId", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                string? probeDir = root.TryGetProperty("probeDirectory", out var pd) && pd.ValueKind == JsonValueKind.String ? pd.GetString() : null;
                IReadOnlyList<string>? refPaths = ReadStringArray(root, "referencePaths");
                IReadOnlyList<PreviewVariantDescriptor> variants = session.LoadStandaloneBytesAndMount(dll, pdb, typeName, variant, probeDir, refPaths);
                PreviewFrameOutput frame = session.RenderFrame();
                IReadOnlyList<PreviewPropDescriptor> props = session.GetProps();
                return SerializeFrame(reqId, frame, variants, props);
            }

            case "env":
            {
                if (!session.IsMounted) return JsonSerializer.Serialize(new { type = "noop", id = reqId });
                PreviewFrameOutput frame = session.ApplyEnvironment(
                    GetOptInt(root, "width"),
                    GetOptInt(root, "height"),
                    GetOptDouble(root, "scale"),
                    GetOptBool(root, "dark"),
                    GetOptBool(root, "highContrast"),
                    GetOptBool(root, "reducedMotion"),
                    GetOptDouble(root, "fontScale"),
                    GetOptBool(root, "rtl"));
                return SerializeFrame(reqId, frame, null, null);
            }

            case "pointer":
            {
                if (!session.IsMounted) return JsonSerializer.Serialize(new { type = "noop", id = reqId });
                string kind = root.GetProperty("kind").GetString() ?? "move";
                double x = root.GetProperty("x").GetDouble();
                double y = root.GetProperty("y").GetDouble();
                int button = root.TryGetProperty("button", out var b) ? b.GetInt32() : -1;
                int buttons = root.TryGetProperty("buttons", out var bs) ? bs.GetInt32() : 0;
                return SerializeFrame(reqId, session.HandlePointer(
                    kind, x, y, button, buttons,
                    GetOptBool(root, "shift") == true,
                    GetOptBool(root, "ctrl") == true,
                    GetOptBool(root, "alt") == true,
                    GetOptBool(root, "meta") == true), null, null);
            }

            case "wheel":
            {
                if (!session.IsMounted) return JsonSerializer.Serialize(new { type = "noop", id = reqId });
                double x = root.GetProperty("x").GetDouble();
                double y = root.GetProperty("y").GetDouble();
                double dy = root.TryGetProperty("deltaY", out var d1) ? d1.GetDouble() : 0;
                double dx = root.TryGetProperty("deltaX", out var d2) ? d2.GetDouble() : 0;
                return SerializeFrame(reqId, session.HandleWheel(
                    x, y, dy, dx,
                    GetOptBool(root, "shift") == true,
                    GetOptBool(root, "ctrl") == true,
                    GetOptBool(root, "alt") == true,
                    GetOptBool(root, "meta") == true), null, null);
            }

            case "key":
            {
                if (!session.IsMounted) return JsonSerializer.Serialize(new { type = "noop", id = reqId });
                string kind = root.GetProperty("kind").GetString() ?? "down";
                string key = root.GetProperty("key").GetString() ?? string.Empty;
                return SerializeFrame(reqId, session.HandleKey(
                    kind, key,
                    GetOptBool(root, "shift") == true,
                    GetOptBool(root, "ctrl") == true,
                    GetOptBool(root, "alt") == true,
                    GetOptBool(root, "meta") == true), null, null);
            }

            case "text":
            {
                if (!session.IsMounted) return JsonSerializer.Serialize(new { type = "noop", id = reqId });
                string txt = root.GetProperty("text").GetString() ?? string.Empty;
                return SerializeFrame(reqId, session.HandleTextInput(txt), null, null);
            }

            case "stepAnimation":
            {
                if (!session.IsMounted) return JsonSerializer.Serialize(new { type = "noop", id = reqId });
                double ms = root.TryGetProperty("deltaMs", out var m) ? m.GetDouble() : 16.0;
                return SerializeFrame(reqId, session.StepAnimation(ms), null, null);
            }

            case "setProp":
            {
                string name = root.GetProperty("name").GetString() ?? string.Empty;
                string? val = null;
                if (root.TryGetProperty("value", out var v))
                {
                    val = v.ValueKind switch
                    {
                        JsonValueKind.String => v.GetString(),
                        JsonValueKind.Null or JsonValueKind.Undefined => null,
                        _ => v.GetRawText(),
                    };
                }
                return SerializeFrame(reqId, session.SetProp(name, val), null, session.GetProps());
            }

            case "inspect":
            {
                double x = root.GetProperty("x").GetDouble();
                double y = root.GetProperty("y").GetDouble();
                PreviewInspectResult info = session.InspectAt(x, y);
                return JsonSerializer.Serialize(new { type = "inspectResult", id = reqId, info });
            }

            case "highlight":
            {
                string? tag = root.TryGetProperty("tag", out var tg) && tg.ValueKind == JsonValueKind.String ? tg.GetString() : null;
                string? elId = root.TryGetProperty("elementId", out var ei) && ei.ValueKind == JsonValueKind.String ? ei.GetString() : null;
                string? cls = root.TryGetProperty("className", out var cl) && cl.ValueKind == JsonValueKind.String ? cl.GetString() : null;
                int occ = GetOptInt(root, "occurrence") ?? 0;
                PreviewInspectResult info = session.HighlightElement(tag, elId, cls, occ);
                return JsonSerializer.Serialize(new { type = "inspectResult", id = reqId, info });
            }

            case "tree":
            {
                PreviewVisualNode? tree = session.GetVisualTree();
                return JsonSerializer.Serialize(new { type = "visualTree", id = reqId, root = tree });
            }

            case "stylePatch":
            {
                string key = root.TryGetProperty("key", out var k) ? (k.GetString() ?? "preview") : "preview";
                string css = root.GetProperty("css").GetString() ?? string.Empty;
                bool isApp = GetOptBool(root, "isAppStyleSheet") == true;
                string? ct = root.TryGetProperty("componentTypeName", out var ctn) && ctn.ValueKind == JsonValueKind.String ? ctn.GetString() : null;
                bool isGlobal = GetOptBool(root, "isGlobalComponentStyle") == true;
                return SerializeFrame(reqId, session.ApplyStylePatch(key, css, isApp, ct, isGlobal), null, null);
            }

            case "componentPatch":
            {
                string targetType = root.GetProperty("targetTypeName").GetString() ?? string.Empty;
                string patchId = root.GetProperty("patchId").GetString() ?? Guid.NewGuid().ToString("N");
                byte[] dll = Convert.FromBase64String(root.GetProperty("dllBase64").GetString() ?? string.Empty);
                byte[]? pdb = root.TryGetProperty("pdbBase64", out var pb) && pb.ValueKind == JsonValueKind.String
                    ? Convert.FromBase64String(pb.GetString() ?? string.Empty)
                    : null;
                string? scoped = root.TryGetProperty("scopedCss", out var sc) && sc.ValueKind == JsonValueKind.String ? sc.GetString() : null;
                string? global = root.TryGetProperty("globalCss", out var gc) && gc.ValueKind == JsonValueKind.String ? gc.GetString() : null;
                bool overrideStyles = GetOptBool(root, "overrideStyles") == true;
                return SerializeFrame(reqId, session.ApplyComponentPatch(targetType, patchId, dll, pdb, scoped, global, overrideStyles), null, session.GetProps());
            }

            default:
                return JsonSerializer.Serialize(new { type = "error", id = reqId, error = $"Unknown command '{cmd}'." });
        }
    }

    static string SerializeFrame(
        string reqId,
        PreviewFrameOutput frame,
        IReadOnlyList<PreviewVariantDescriptor>? variants,
        IReadOnlyList<PreviewPropDescriptor>? props) =>
        JsonSerializer.Serialize(new
        {
            type = "frame",
            id = reqId,
            width = frame.Width,
            height = frame.Height,
            scale = frame.Scale,
            pngBase64 = Convert.ToBase64String(frame.PngBytes),
            cursor = frame.Cursor,
            frameMs = frame.FrameMs,
            damage = frame.DamageW is > 0 && frame.DamageH is > 0
                ? new { x = frame.DamageX, y = frame.DamageY, w = frame.DamageW, h = frame.DamageH }
                : null,
            error = frame.Error,
            variants,
            props,
        });

    static int? GetOptInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var e) && e.TryGetInt32(out int v) ? v : null;

    static double? GetOptDouble(JsonElement root, string name) =>
        root.TryGetProperty(name, out var e) && e.TryGetDouble(out double v) ? v : null;

    static bool? GetOptBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() : null;

    static IReadOnlyList<string>? ReadStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return null;
        var list = new List<string>(arr.GetArrayLength());
        foreach (JsonElement el in arr.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                list.Add(el.GetString()!);
        }
        return list.Count > 0 ? list : null;
    }
}
