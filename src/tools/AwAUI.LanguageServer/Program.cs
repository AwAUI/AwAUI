using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.LanguageServer.HotReload;
using AwAUI.LanguageServer.Preview;

namespace AwAUI.LanguageServer;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (TryParseRemoteHotReloadArgs(args, out string? projectPath, out string? remoteEndpoint, out string? pairingToken, out string? parseError))
        {
            if (parseError is not null)
            {
                Console.Error.WriteLine(parseError);
                return 1;
            }
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };
            return await RemoteHotReloadCliRunner.RunAsync(
                projectPath ?? Environment.CurrentDirectory,
                remoteEndpoint ?? "ws://127.0.0.1:9230/devtools",
                pairingToken,
                Console.Out,
                Console.Error,
                cts.Token).ConfigureAwait(false);
        }

        using Stream stdin = Console.OpenStandardInput();
        using Stream stdout = Console.OpenStandardOutput();
        using var transport = new JsonRpcTransport(stdin, stdout);
        var service = new AwAuiLanguageService();
        using var hotReload = new HotReloadCoordinator(service);
        using var preview = new PreviewOrchestrator(service);

        var server = new LanguageServer(transport, service);
        server.RegisterHandler(hotReload);
        server.RegisterHandler(preview);
        return await server.RunAsync().ConfigureAwait(false);
    }

    static bool TryParseRemoteHotReloadArgs(
        string[] args,
        out string? projectPath,
        out string? remoteEndpoint,
        out string? pairingToken,
        out string? error)
    {
        projectPath = null;
        remoteEndpoint = null;
        pairingToken = null;
        error = null;

        bool isHotReloadMode = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--hot-reload" or "--watch-remote")
            {
                isHotReloadMode = true;
                break;
            }
        }
        if (!isHotReloadMode)
            return false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--hot-reload":
                case "--watch-remote":
                    break;
                case "--project":
                    if (++i >= args.Length) { error = "awaui-lsp: --project requires a path."; return true; }
                    projectPath = args[i];
                    break;
                case "--remote":
                    if (++i >= args.Length) { error = "awaui-lsp: --remote requires a WebSocket URL (e.g. ws://127.0.0.1:9230/devtools)."; return true; }
                    remoteEndpoint = args[i];
                    break;
                case "--pairing-token":
                    if (++i >= args.Length) { error = "awaui-lsp: --pairing-token requires a value."; return true; }
                    pairingToken = args[i];
                    break;
                default:
                    if (!args[i].StartsWith("-", StringComparison.Ordinal) && projectPath is null)
                    {
                        projectPath = args[i];
                    }
                    else
                    {
                        error = $"awaui-lsp: unknown option '{args[i]}'. Usage: awaui-lsp --hot-reload --project <path> --remote ws://127.0.0.1:9230/devtools [--pairing-token <token>]";
                        return true;
                    }
                    break;
            }
        }

        return true;
    }
}
