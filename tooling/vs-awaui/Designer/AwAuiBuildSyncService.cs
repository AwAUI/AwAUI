using System;
using System.Collections.Generic;
using System.IO;
using AwAUI.VisualStudio.Lsp;
using EnvDTE;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;

namespace AwAUI.VisualStudio.Designer
{
    /// <summary>
    /// Tracks all active <see cref="AwAuiDesignSurface"/> instances (Split Editors + Preview ToolWindow)
    /// and open <see cref="ITextBuffer"/> documents, automatically reloading collectible ALCs on build
    /// and broadcasting live unsaved buffer edits to pop-out/pinned preview windows.
    /// </summary>
    public sealed class AwAuiBuildSyncService : IDisposable
    {
        static readonly object s_lock = new object();
        static readonly List<WeakReference<AwAuiDesignSurface>> s_surfaces = new List<WeakReference<AwAuiDesignSurface>>();
        static readonly Dictionary<string, WeakReference<ITextBuffer>> s_buffers = new Dictionary<string, WeakReference<ITextBuffer>>(StringComparer.OrdinalIgnoreCase);

        readonly AwAuiPackage _package;
        readonly DTE? _dte;
        readonly BuildEvents? _buildEvents;
        bool _hadBuildFailure;

        public AwAuiBuildSyncService(AwAuiPackage package, DTE? dte)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _package = package;
            _dte = dte;
            if (_dte?.Events is not null)
            {
                _buildEvents = _dte.Events.BuildEvents;
                _buildEvents.OnBuildBegin += OnBuildBegin;
                _buildEvents.OnBuildProjConfigDone += OnBuildProjConfigDone;
                _buildEvents.OnBuildDone += OnBuildDone;
            }
        }

        public static void Register(AwAuiDesignSurface surface)
        {
            lock (s_lock)
            {
                PruneLocked();
                s_surfaces.Add(new WeakReference<AwAuiDesignSurface>(surface));
            }
        }

        public static void Unregister(AwAuiDesignSurface surface)
        {
            lock (s_lock)
            {
                for (int i = s_surfaces.Count - 1; i >= 0; i--)
                {
                    if (!s_surfaces[i].TryGetTarget(out var target) || ReferenceEquals(target, surface))
                        s_surfaces.RemoveAt(i);
                }
            }
        }

        public static void RegisterBuffer(string filePath, ITextBuffer buffer)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            string key = NormalizePath(filePath);
            lock (s_lock)
            {
                s_buffers[key] = new WeakReference<ITextBuffer>(buffer);
            }
        }

        public static void UnregisterBuffer(string filePath, ITextBuffer buffer)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            string key = NormalizePath(filePath);
            lock (s_lock)
            {
                if (s_buffers.TryGetValue(key, out var wr))
                {
                    if (!wr.TryGetTarget(out var existing) || ReferenceEquals(existing, buffer))
                        s_buffers.Remove(key);
                }
            }
        }

        public static string? TryGetOpenBufferText(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return null;
            string key = NormalizePath(filePath);
            ITextBuffer? buf = null;
            lock (s_lock)
            {
                if (s_buffers.TryGetValue(key, out var wr) && wr.TryGetTarget(out var target))
                    buf = target;
            }
            try
            {
                return buf?.CurrentSnapshot?.GetText();
            }
            catch
            {
                return null;
            }
        }

        public static void NotifyBufferChanged(string filePath, string unsavedText, AwAuiDesignSurface? excludeSurface = null)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            if (AwAuiPackage.Current?.Options.LiveUpdateWhileTyping == false) return;

            string normalizedChanged = NormalizePath(filePath);
            List<AwAuiDesignSurface> live;
            lock (s_lock)
            {
                PruneLocked();
                live = new List<AwAuiDesignSurface>(s_surfaces.Count);
                foreach (var wr in s_surfaces)
                {
                    if (wr.TryGetTarget(out var s) && !ReferenceEquals(s, excludeSurface))
                        live.Add(s);
                }
            }

            foreach (AwAuiDesignSurface surface in live)
            {
                string? current = surface.CurrentFilePath;
                if (string.IsNullOrWhiteSpace(current)) continue;

                bool isPinned = surface.Dispatcher.CheckAccess() && surface.IsPinned;
                if (isPinned || string.Equals(NormalizePath(current!), normalizedChanged, StringComparison.OrdinalIgnoreCase))
                {
                    surface.ScheduleLiveUpdate(filePath, unsavedText, debounceMs: 150);
                }
            }
        }

        public static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try
            {
                return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return path;
            }
        }

        public static void TriggerBuild(DTE? dte)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                dte?.Solution?.SolutionBuild?.Build(WaitForBuildToFinish: false);
            }
            catch { }
        }

        void OnBuildBegin(vsBuildScope scope, vsBuildAction action)
        {
            _hadBuildFailure = false;
        }

        void OnBuildProjConfigDone(string project, string projectConfig, string platform, string solutionConfig, bool success)
        {
            if (!success)
                _hadBuildFailure = true;
        }

        void OnBuildDone(vsBuildScope scope, vsBuildAction action)
        {
            if (action is not (vsBuildAction.vsBuildActionBuild or vsBuildAction.vsBuildActionRebuildAll))
                return;
            if (_hadBuildFailure)
                return;

            List<AwAuiDesignSurface> live;
            lock (s_lock)
            {
                PruneLocked();
                live = new List<AwAuiDesignSurface>(s_surfaces.Count);
                foreach (var wr in s_surfaces)
                {
                    if (wr.TryGetTarget(out var s)) live.Add(s);
                }
            }

            if (live.Count > 0)
                AwAuiOutputLog.Info("BuildSync", $"Build succeeded; reloading {live.Count} active AwAUI preview surface(s).");

            foreach (AwAuiDesignSurface surface in live)
            {
                _ = surface.ReloadAsync();
            }
        }

        static void PruneLocked()
        {
            for (int i = s_surfaces.Count - 1; i >= 0; i--)
            {
                if (!s_surfaces[i].TryGetTarget(out _))
                    s_surfaces.RemoveAt(i);
            }
        }

        public void Dispose()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_buildEvents is not null)
            {
                _buildEvents.OnBuildBegin -= OnBuildBegin;
                _buildEvents.OnBuildProjConfigDone -= OnBuildProjConfigDone;
                _buildEvents.OnBuildDone -= OnBuildDone;
            }
        }
    }
}
