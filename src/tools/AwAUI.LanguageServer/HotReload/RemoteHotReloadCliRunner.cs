using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.LanguageServer.HotReload;

/// <summary>
/// Standalone CLI remote hot-reload watcher (<c>awaui-lsp --hot-reload --project &lt;path&gt; --remote &lt;ws-url&gt;</c>):
/// watches <c>.awaui</c>, <c>.css</c>, and pure-C# component <c>.cs</c> files under a project directory,
/// compiles patches via <see cref="HotReloadCoordinator"/> / <see cref="HotPatchCompiler"/>, and pushes them
/// directly to a running remote <c>UseRemoteDevTools()</c> endpoint (such as an Android CoreCLR Debug app
/// forwarded via <c>adb forward tcp:9230 tcp:9230</c>).
/// </summary>
public static class RemoteHotReloadCliRunner
{
    static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(120);

    public static async Task<int> RunAsync(
        string projectOrDir,
        string remoteEndpoint,
        string? pairingToken,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        string fullTarget;
        try
        {
            fullTarget = Path.GetFullPath(projectOrDir);
        }
        catch (Exception ex)
        {
            error.WriteLine($"[awaui-hotreload] Invalid project path '{projectOrDir}': {ex.Message}");
            return 1;
        }

        string watchDir = File.Exists(fullTarget)
            ? (Path.GetDirectoryName(fullTarget) ?? Environment.CurrentDirectory)
            : fullTarget;
        if (!Directory.Exists(watchDir))
        {
            error.WriteLine($"[awaui-hotreload] Directory not found: {watchDir}");
            return 1;
        }

        var service = new AwAuiLanguageService();
        using var coordinator = new HotReloadCoordinator(service);

        output.WriteLine($"[awaui-hotreload] Connecting to remote DevTools endpoint: {remoteEndpoint}");
        RemoteHotReloadStatus status = await coordinator.ConnectRemoteAsync(remoteEndpoint, pairingToken, cancellationToken).ConfigureAwait(false);
        if (!status.Connected)
        {
            error.WriteLine($"[awaui-hotreload] Failed to connect to {remoteEndpoint}: {status.Error}");
            error.WriteLine("[awaui-hotreload] Ensure the app calls UseRemoteDevTools() in Debug and port forwarding is active (e.g. `adb forward tcp:9230 tcp:9230`).");
            return 1;
        }

        string appLabel = string.IsNullOrEmpty(status.AppName) ? "AwAUI app" : status.AppName!;
        output.WriteLine($"[awaui-hotreload] Connected to {appLabel} ({status.Endpoint}) — dynamicCode={status.DynamicCodeSupported}, enabled={status.Enabled}, roots={status.ActiveRoots}");
        if (!status.DynamicCodeSupported)
        {
            output.WriteLine("[awaui-hotreload] Warning: Target runtime reports DynamicCodeSupported=false (NativeAOT/AOT). CSS style patches will work, but .awaui/.cs component hot-swap requires a non-AOT Debug (CoreCLR JIT) build.");
        }

        // Pre-warm project workspace once so the first save is fast.
        if (File.Exists(fullTarget) && fullTarget.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            _ = service.Workspace.GetOrLoadProjectForFile(fullTarget);
        }

        var pending = new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        using var signal = new SemaphoreSlim(0, int.MaxValue);

        void Enqueue(string? path)
        {
            if (string.IsNullOrEmpty(path) || !IsWatchableSourceFile(path!))
                return;
            pending[Path.GetFullPath(path!)] = DateTime.UtcNow;
            if (signal.CurrentCount == 0)
                signal.Release();
        }

        using var watcher = new FileSystemWatcher(watchDir)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        watcher.Changed += (_, e) => Enqueue(e.FullPath);
        watcher.Created += (_, e) => Enqueue(e.FullPath);
        watcher.Renamed += (_, e) => Enqueue(e.FullPath);

        output.WriteLine($"[awaui-hotreload] Watching {watchDir} for .awaui / .css / .cs edits (Ctrl+C to stop)...");

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await signal.WaitAsync(cancellationToken).ConfigureAwait(false);
                await Task.Delay(DebounceDelay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var ready = new List<string>();
            DateTime now = DateTime.UtcNow;
            foreach (var kv in pending)
            {
                if (now - kv.Value >= TimeSpan.FromMilliseconds(60) && pending.TryRemove(kv.Key, out _))
                    ready.Add(kv.Key);
            }

            if (!pending.IsEmpty && signal.CurrentCount == 0)
                signal.Release();

            foreach (string filePath in ready)
            {
                if (!File.Exists(filePath)) continue;
                string rel = Path.GetRelativePath(watchDir, filePath);
                try
                {
                    string text = await ReadFileWithRetryAsync(filePath, cancellationToken).ConfigureAwait(false);
                    var res = await coordinator.ApplyFileAsync(new Uri(filePath).AbsoluteUri, text, cancellationToken).ConfigureAwait(false);
                    if (res.Ok && res.Channel == "enc-notify")
                    {
                        output.WriteLine($"[awaui-hotreload] Notified {rel} (enc-notify only; no IL applied by this watcher). Use IDE EnC or rebuild for code-behind and inlined constants.");
                    }
                    else if (res.Ok)
                    {
                        output.WriteLine($"[awaui-hotreload] Applied {rel} via {res.Channel} in {res.ElapsedMs}ms (targets={res.ClientsNotified})");
                    }
                    else
                    {
                        error.WriteLine($"[awaui-hotreload] Failed {rel} ({res.Channel}): {res.Error}");
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    error.WriteLine($"[awaui-hotreload] Error applying {rel}: {ex.Message}");
                }
            }
        }

        return 0;
    }

    internal static bool IsWatchableSourceFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string normalized = path.Replace('\\', '/');
        if (normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/.git/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/node_modules/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (normalized.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (normalized.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
            && !normalized.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
            && !normalized.EndsWith(".awaui.cs", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    static async Task<string> ReadFileWithRetryAsync(string path, CancellationToken ct)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            }
            catch (IOException) when (i < 4)
            {
                await Task.Delay(30, ct).ConfigureAwait(false);
            }
        }
        return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
    }
}
