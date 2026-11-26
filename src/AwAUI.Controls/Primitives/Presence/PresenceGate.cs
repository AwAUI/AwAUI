using System;
using System.Collections.Generic;
using AwAUI.Css.Animation;
using AwAUI.UI;

namespace AwAUI.Controls.Primitives;

/// <summary>
/// Keeps its children mounted during finite CSS motion started on their root elements when <see cref="Present"/> becomes false.
/// Children should render their closed styles as soon as <see cref="Present"/> changes. Without a clock, closing unmounts immediately.
/// <see cref="ForceMount"/> keeps the children mounted regardless of <see cref="Present"/>.
/// </summary>
public sealed partial class PresenceGate : Component
{
    sealed class ExitWatch
    {
        public ExitWatch(UIRoot root, UIClock clock, List<Element> targets, HashSet<CssPendingMotion> motion)
        {
            Root = root;
            Clock = clock;
            Targets = targets;
            Motion = motion;
        }

        public readonly UIRoot Root;
        public readonly UIClock Clock;
        public readonly List<Element> Targets;
        public HashSet<CssPendingMotion> Motion;
        public IDisposable? Deadline;
    }

    Presence? _presence;
    ExitWatch? _exit;

    public bool Present { get; set; }

    public bool ForceMount { get; set; }

    public NodeList? Children { get; set; }

    /// <summary>Optional content to mount after the exit finishes, or while initially absent.</summary>
    public Node? Fallback { get; set; }

    /// <summary>当前的状态（测试与诊断）。</summary>
    public PresenceState State => _presence?.State ?? PresenceState.Unmounted;

    protected override Node Build()
    {
        _presence ??= new Presence(Present);
        if (Present || ForceMount || Root is not { Clock: { } clock, Pipeline: RenderPipeline pipeline } root)
        {
            StopWatchingExit();
            if (Present) _presence.SetPresent(true, default, TimeSpan.Zero);
            else _presence.FinishExit();
        }
        else if (_presence.State == PresenceState.Mounted && _exit is null)
        {
            // Capture the live elements and their motion before the closed styles are resolved.
            var targets = new List<Element>();
            AddTargets(GetRootElements(), targets);
            // GetRootElements omits portals. Include only those emitted directly by this gate.
            foreach (var layer in root.Overlay.Layers)
                if (ReferenceEquals(layer.Owner, this)) AddTargets(layer.Children, targets);

            if (targets.Count == 0) _presence.FinishExit();
            else
            {
                _exit = new ExitWatch(root, clock, targets, new HashSet<CssPendingMotion>(PendingMotion(pipeline, targets)));
                root.LayoutCompleted += ObserveExit;
            }
        }

        if (!ForceMount && !_presence.IsPresent) return new Fragment { Children = [Fallback] };
        return new Fragment(Children ?? new NodeList());
    }

    static void AddTargets(IReadOnlyList<Element> roots, List<Element> targets)
    {
        foreach (var element in roots)
        {
            if (element.IsTextNode) continue;
            // Popper positions a wrapper; the inner element owns the authored styles and data-state.
            var target = element.Owner is PopperContent && element.GetAttribute("data-aw-popper-content-wrapper") is not null
                && element.ElementChildren.Count > 0 ? element.ElementChildren[0] : element;
            targets.Add(target);
        }
    }

    static IEnumerable<CssPendingMotion> PendingMotion(RenderPipeline pipeline, List<Element> targets)
    {
        foreach (var target in targets)
            if (target.IsRendered && pipeline.GetAnimationState(target) is { } state)
                foreach (var motion in state.PendingFiniteMotion) yield return motion;
    }

    void ObserveExit(UIRoot root)
    {
        if (_exit is not { } exit) return;
        if (root.Pipeline is not RenderPipeline pipeline || root.Clock is not { } clock || !ReferenceEquals(clock, exit.Clock))
        {
            CompleteExit();
            return;
        }

        if (_presence!.Tick(clock.Now))
        {
            StopWatchingExit();
            Invalidate();
            return;
        }

        // Focus and positioning callbacks can request another style pass in this frame.
        foreach (var target in exit.Targets)
        {
            if (!ReferenceEquals(target.Root, root)) continue;
            for (Element? e = target; e is not null; e = e.Parent)
                if ((e.DirtyFlags & ElementDirtyFlags.Style) != 0)
                {
                    Invalidate();
                    return;
                }
        }

        if (_presence.State == PresenceState.Mounted)
        {
            var exits = new HashSet<CssPendingMotion>();
            var now = clock.Now;
            double longest = 0;
            foreach (var motion in PendingMotion(pipeline, exit.Targets))
            {
                if (exit.Motion.Contains(motion)) continue;
                exits.Add(motion);
                longest = Math.Max(longest, motion.EndTime - now.TotalSeconds);
            }
            if (exits.Count != 0)
            {
                exit.Motion = exits;
                var duration = longest >= TimeSpan.MaxValue.TotalSeconds ? TimeSpan.MaxValue : TimeSpan.FromSeconds(longest);
                _presence.SuspendExit(duration, now);
                ScheduleDeadline(exit, exits);
                return;
            }
        }
        else
        {
            // Settled and cancelled instances disappear from the runtime's pending set.
            // Matching by identity also ignores replacements and events from descendants.
            foreach (var motion in PendingMotion(pipeline, exit.Targets))
                if (exit.Motion.Contains(motion)) return;
        }
        CompleteExit();
    }

    void ScheduleDeadline(ExitWatch exit, HashSet<CssPendingMotion> exits)
    {
        var remaining = _presence!.Deadline - exit.Clock.Now;
        if (remaining <= TimeSpan.Zero)
        {
            // Let the pipeline sample the final frame and dispatch its events before removing the targets.
            Invalidate();
            return;
        }
        exit.Deadline = exit.Clock.Schedule(remaining, () =>
        {
            // A system clock callback may already have been posted when an exit is cancelled.
            if (!ReferenceEquals(_exit, exit) || !ReferenceEquals(exit.Motion, exits)) return;
            ScheduleDeadline(exit, exits);
        });
    }

    void CompleteExit()
    {
        StopWatchingExit();
        _presence!.FinishExit();
        Invalidate();
    }

    void StopWatchingExit()
    {
        if (_exit is not { } exit) return;
        _exit = null;
        exit.Root.LayoutCompleted -= ObserveExit;
        exit.Deadline?.Dispose();
    }

    protected override void OnUnmount()
    {
        StopWatchingExit();
        _presence = null;
    }
}
