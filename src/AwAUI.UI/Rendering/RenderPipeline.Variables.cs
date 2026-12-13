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
        if (next.IsAnimatedSample || CssAnimator.HasAnimationDeclarations(next) || (_cssAnimations.Count != 0 && _cssAnimations.ContainsKey(e))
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
        internal readonly List<(int First, int End, VariablePlan Plan)> Runs = new();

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
                if (Runs.Count > 0 && Runs[^1] is var last && last.End == i && ReferenceEquals(last.Plan, plan))
                    Runs[^1] = (last.First, i + 1, plan);
                else Runs.Add((i, i + 1, plan));
            }
        }
    }

    static bool Terminal(Element e) => e.Children.Count == 0 || (e.Children.Count == 1 && e.Children[0].IsTextNode);

    void DispatchVariables(RenderBox box, ComputedStyle parent)
    {
        var e = box.Element;
        var children = e.Children;
        if (children.Count == 0) return;
        box.DeferredChildMaps = true;
        if (children.Count >= 32)
        {
            _variableChildren ??= new();
            if (!_variableChildren.TryGetValue(e, out var index))
            {
                _variableChildren.Add(e, index = new VariableChildren(children));
                VariableIndexBuilds++;
            }
            for (int r = index.Runs.Count - 1; r >= 0; r--)
            {
                var run = index.Runs[r];
                if (!run.Plan.Affected(children[run.First].Render!.Style!.CustomProperties, parent.CustomProperties)) continue;
                for (int i = run.End - 1; i >= run.First; i--) PushVariableChild(children[i], parent);
            }
            return;
        }
        for (int i = children.Count - 1; i >= 0; i--)
        {
            var child = children[i];
            if (child.IsTextNode) continue;
            if (Terminal(child) && child.Render is { Style: { } old } leaf
                && (leaf.VariablePlan is null || !leaf.VariablePlan.Affected(old.CustomProperties, parent.CustomProperties))) continue;
            PushVariableChild(child, parent);
        }
    }

    void PushVariableChild(Element child, ComputedStyle parent)
    {
        VariableBranches++;
        _styleStack.Push(new StyleWork { Element = child, Parent = parent, Mode = 3 });
    }
}
