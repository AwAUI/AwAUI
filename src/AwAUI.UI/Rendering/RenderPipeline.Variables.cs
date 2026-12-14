using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Css.Animation;
using AwAUI.Css.Values;
using VariablePlan = AwAUI.Css.Cascade.StyleEngine.VariablePlan;

namespace AwAUI.UI;

public sealed partial class RenderPipeline
{
    // Only wide parents that actually changed their variable map acquire an index. Weak keys
    // keep a detached subtree out of the lifetime of its old pipeline, including indexed children.
    ConditionalWeakTable<Element, VariableChildren>? _variableChildren;
    internal long VariableIndexBuilds { get; private set; }
    internal int VariableRunCount(Element parent) =>
        _variableChildren is not null && _variableChildren.TryGetValue(parent, out var index) ? index.Runs.Count : 0;
    internal long VariableBranches { get; private set; }
    internal bool IncrementalVariables { get; set; } = true;

    bool CanDispatchVariables(ComputedStyle old, ComputedStyle next) => IncrementalVariables
        && ComputedStyleChanged is null && !_engine.HasContainerQueries
        && !old.IsAnimatedSample && !next.IsAnimatedSample
        && old.CustomProperties.NonInheritedNames is null && next.CustomProperties.NonInheritedNames is null
        && old.RootFontSize == next.RootFontSize && old.RootLineHeight == next.RootLineHeight
        && ReferenceEquals(old.FontGroup, next.FontGroup) && ReferenceEquals(old.TextGroup, next.TextGroup)
        && ReferenceEquals(old.InteractionGroup, next.InteractionGroup);

    void NoteVariablePlan(Element e, RenderBox box, ComputedStyle next, VariablePlan? plan, bool full)
    {
        if (next.IsAnimatedSample || (CssAnimationFeatures.IsEnabled && (CssAnimator.HasAnimationDeclarations(next) || (_cssAnimations.Count != 0 && _cssAnimations.ContainsKey(e))))
            || e is InputElement || next.Display == CssDisplay.ListItem || (_invalidation.UsesGeneratedContent && _invalidation.MayGenerateContent(e))
            || _invalidation.UsesFirstLine || _invalidation.UsesFirstLetter)
            plan = VariablePlan.Recalculate;
        if (!full && !ReferenceEquals(box.VariablePlan, plan)) ForgetVariableChildren(e.Parent);
        box.VariablePlan = plan;
    }

    void ForgetVariableChildren(Element? e)
    {
        if (e is not null) _variableChildren?.Remove(e);
    }

    // Store runs in tree order, not a hash-set of subscriptions. The many equal rows in
    // tables/lists share a single comparison, including rows that read an unrelated token.
    sealed class VariableChildren
    {
        // Empty slots need no subscription. A stride keeps alternating consumers in one
        // run without ever spanning a different plan or dispatching to an empty slot.
        internal readonly List<(int First, int Last, int Stride, VariablePlan Plan)> Runs = new();

        internal VariableChildren(IReadOnlyList<Element> children)
        {
            for (int i = 0; i < children.Count; i++)
            {
                var c = children[i];
                if (c.IsTextNode) continue;
                var plan = c.Render?.VariablePlan;
                // Always visit intermediate nodes: a grandchild may read a variable its parent doesn't.
                if (!Terminal(c)) plan = VariablePlan.Recalculate;
                if (plan is null) continue;
                if (Runs.Count > 0 && Runs[^1] is var last && ReferenceEquals(last.Plan, plan)
                    && (last.First == last.Last || i - last.Last == last.Stride))
                    Runs[^1] = (last.First, i, i - last.Last, plan);
                else Runs.Add((i, i, 1, plan));
            }
        }
    }

    static bool Terminal(Element e) => e.Children.Count == 0 || (e.Children.Count == 1 && e.Children[0].IsTextNode);

    // Identical, childless consumers require one replay and one diff. No changes are
    // committed until the entire range passes the identity and paint-only checks.
    bool TryPaintRun(IReadOnlyList<Element> children, int first, int end, VariablePlan plan, ComputedStyle parent)
    {
        if (end - first < 16 || !plan.OnlyColorInputs()) return false;
        var head = children[first].Render!;
        var old = head.Style!;
        for (int i = first; i < end; i++)
        {
            var e = children[i];
            if (e.Children.Count != 0 || e.Render is not { RestyleSubtree: false, RestyleChildren: false } leaf
                || !ReferenceEquals(leaf.Style, old) || !ReferenceEquals(leaf.VariablePlan, plan)) return false;
        }
        var next = _engine.ReplayVariables(plan, head.GetView(this), old, parent);
        if (next is null || ComputedStyle.Diff(old, next) != (StyleDifference.Paint | StyleDifference.CustomProperties)
            || AffectsLayering(old, next)) return false;
        for (int i = first; i < end; i++)
        {
            var e = children[i];
            e.Render!.Style = next;
            e.MarkDirty(ElementDirtyFlags.Paint);
        }
        VariableBranches += end - first;
        return true;
    }

    int DispatchVariables(RenderBox box, ComputedStyle parent)
    {
        var e = box.Element;
        var children = e.Children;
        if (children.Count == 0) return 0;
        box.DeferredChildMaps = true;
        if (children.Count >= 32)
        {
            _variableChildren ??= new();
            if (!_variableChildren.TryGetValue(e, out var index))
            {
                _variableChildren.Add(e, index = new VariableChildren(children));
                VariableIndexBuilds++;
            }
            int applied = 0;
            for (int r = index.Runs.Count - 1; r >= 0; r--)
            {
                var run = index.Runs[r];
                if (!run.Plan.Affected(children[run.First].Render!.Style!.CustomProperties, parent.CustomProperties)) continue;
                if (run.Stride == 1 && TryPaintRun(children, run.First, run.Last + 1, run.Plan, parent))
                {
                    applied += run.Last - run.First + 1;
                    continue;
                }
                for (int i = run.Last; i >= run.First; i -= run.Stride) PushVariableChild(children[i], parent);
            }
            return applied;
        }
        for (int i = children.Count - 1; i >= 0; i--)
        {
            var child = children[i];
            if (child.IsTextNode) continue;
            if (Terminal(child) && child.Render is { Style: { } old } leaf
                && (leaf.VariablePlan is null || !leaf.VariablePlan.Affected(old.CustomProperties, parent.CustomProperties))) continue;
            PushVariableChild(child, parent);
        }
        return 0;
    }

    void PushVariableChild(Element child, ComputedStyle parent)
    {
        VariableBranches++;
        _styleStack.Push(new StyleWork { Element = child, Parent = parent, Mode = 3 });
    }
}
