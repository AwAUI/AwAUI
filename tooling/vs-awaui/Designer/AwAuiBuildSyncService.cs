using System;
using System.Collections.Generic;
using EnvDTE;
using Microsoft.VisualStudio.Shell;

namespace AwAUI.VisualStudio.Designer
{
    /// <summary>
    /// Tracks all active <see cref="AwAuiDesignSurface"/> instances (Split Editors + Preview ToolWindow)
    /// and automatically reloads their collectible ALCs whenever a Visual Studio project build succeeds,
    /// mirroring WPF XAML Designer's post-build refresh behavior.
    /// </summary>
    public sealed class AwAuiBuildSyncService : IDisposable
    {
        static readonly object s_lock = new object();
        static readonly List<WeakReference<AwAuiDesignSurface>> s_surfaces = new List<WeakReference<AwAuiDesignSurface>>();

        readonly AwAuiPackage _package;
        readonly DTE? _dte;
        readonly BuildEvents? _buildEvents;

        public AwAuiBuildSyncService(AwAuiPackage package, DTE? dte)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _package = package;
            _dte = dte;
            if (_dte?.Events is not null)
            {
                _buildEvents = _dte.Events.BuildEvents;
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

        public static void TriggerBuild(DTE? dte)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                dte?.Solution?.SolutionBuild?.Build(WaitForBuildToFinish: false);
            }
            catch { }
        }

        void OnBuildDone(vsBuildScope scope, vsBuildAction action)
        {
            if (action is not (vsBuildAction.vsBuildActionBuild or vsBuildAction.vsBuildActionRebuildAll))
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
                _buildEvents.OnBuildDone -= OnBuildDone;
        }
    }
}
