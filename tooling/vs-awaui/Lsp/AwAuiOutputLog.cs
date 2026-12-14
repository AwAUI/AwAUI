using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace AwAUI.VisualStudio.Lsp
{
    /// <summary>
    /// Thread-safe Visual Studio Output Window logger backed by a dedicated <c>AwAUI</c> pane
    /// (<c>输出 → 显示输出源 → AwAUI</c>), recording LSP startup/stderr, Live Preview RPCs/frames/errors,
    /// Build Sync, and F5 Hot Reload events so users can easily copy diagnostic logs when reporting issues.
    /// </summary>
    internal static class AwAuiOutputLog
    {
        public static readonly Guid PaneGuid = new Guid("8b5a2f34-9c41-4e67-a8b3-6e2f9d4c1b7a");
        public const string PaneTitle = "AwAUI";
        const int MaxBufferedLines = 300;

        static readonly object s_gate = new object();
        static readonly Queue<string> s_pending = new Queue<string>();
        static IVsOutputWindowPane? s_pane;
        static bool s_flushScheduled;

        public static async Task InitializeAsync(AsyncPackage package)
        {
            await package.JoinableTaskFactory.SwitchToMainThreadAsync();
            EnsurePaneOnUIThread(package);
            FlushPendingOnUIThread();
        }

        public static void Info(string category, string message) => Write("INFO", category, message);

        public static void Warn(string category, string message) => Write("WARN", category, message);

        public static void Error(string category, string message) => Write("ERR ", category, message);

        public static void Error(string category, string message, Exception ex)
        {
            if (ex is null)
            {
                Error(category, message);
                return;
            }
            Write("ERR ", category, $"{message} ({ex.GetType().Name}: {ex.Message})");
        }

        static void Write(string level, string category, string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            string line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] [{category}] {message}{Environment.NewLine}";

            bool needSchedule;
            lock (s_gate)
            {
                if (s_pending.Count >= MaxBufferedLines)
                    s_pending.Dequeue();
                s_pending.Enqueue(line);
                needSchedule = !s_flushScheduled;
                if (needSchedule)
                    s_flushScheduled = true;
            }

            if (needSchedule)
            {
                try
                {
                    _ = ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                    {
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                        FlushPendingOnUIThread();
                    });
                }
                catch
                {
                    lock (s_gate) { s_flushScheduled = false; }
                }
            }
        }

        static void EnsurePaneOnUIThread(IServiceProvider? serviceProvider)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (s_pane is not null) return;

            IVsOutputWindow? outputWindow = null;
            if (serviceProvider is not null)
                outputWindow = serviceProvider.GetService(typeof(SVsOutputWindow)) as IVsOutputWindow;
            outputWindow ??= Package.GetGlobalService(typeof(SVsOutputWindow)) as IVsOutputWindow;
            if (outputWindow is null) return;

            Guid guid = PaneGuid;
            if (ErrorHandler.Failed(outputWindow.GetPane(ref guid, out IVsOutputWindowPane? pane)) || pane is null)
            {
                outputWindow.CreatePane(ref guid, PaneTitle, fInitVisible: 1, fClearWithSolution: 0);
                outputWindow.GetPane(ref guid, out pane);
            }
            s_pane = pane;
        }

        static void FlushPendingOnUIThread()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EnsurePaneOnUIThread(AwAuiPackage.Current);

            List<string>? batch = null;
            lock (s_gate)
            {
                s_flushScheduled = false;
                if (s_pane is null || s_pending.Count == 0) return;
                batch = new List<string>(s_pending.Count);
                while (s_pending.Count > 0)
                    batch.Add(s_pending.Dequeue());
            }

            IVsOutputWindowPane? pane = s_pane;
            if (pane is null || batch is null) return;

            foreach (string line in batch)
            {
                try { pane.OutputStringThreadSafe(line); }
                catch { break; }
            }
        }
    }
}
