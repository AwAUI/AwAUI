using System;
using System.Collections.Generic;
using AwAUI.Css.Animation;
using AwAUI.Css.Selectors;
using AwAUI.Css.Syntax;
using AwAUI.Css.Values;

namespace AwAUI.Css.Cascade;

public sealed partial class StyleEngine
{
    // The plan belongs to the matched declarations, NOT the computed value. A new rule can
    // produce the same color today but refer to a different custom property tomorrow.
    internal sealed class VariablePlan
    {
        internal static readonly VariablePlan Recalculate = new([], [], -1);
        internal readonly string[] Names;
        internal readonly (int Id, CssValue Value)[] Winners;
        internal readonly int Generation;

        internal VariablePlan(string[] names, (int, CssValue)[] winners, int generation)
            => (Names, Winners, Generation) = (names, winners, generation);

        internal bool OnlyColorInputs()
        {
            if (Names.Length == 0) return false;
            foreach (var (id, value) in Winners)
                if (value is UnparsedValue or PendingSubstitutionValue
                    && (CssPropertyId)id is not (CssPropertyId.Color or CssPropertyId.BackgroundColor)) return false;
            return true;
        }

        internal bool Affected(CustomPropertyMap before, CustomPropertyMap after)
        {
            if (ReferenceEquals(this, Recalculate)) return true;
            foreach (string name in Names)
            {
                before.TryGetValue(name, out var old);
                after.TryGetValue(name, out var current);
                if (!CustomPropertyMap.SameValue(old, current)) return true;
            }
            return false;
        }
    }

    internal bool TrackVariablePlans { get; set; }
    internal VariablePlan? LastVariablePlan { get; private set; }
    internal long MatchPasses { get; private set; }
    internal long BlockSorts { get; private set; }
    internal long ReplayedPlans { get; private set; }
    internal long SharedReplays { get; private set; }
    Dictionary<VariablePlan, (ComputedStyle Parent, ComputedStyle Result)>? _replays;
    readonly List<string> _variableNames = new();

    VariablePlan? CaptureVariablePlan(ComputedStyle result, ComputedStyle parent, bool isRoot)
    {
        // Local definitions (including cycles, typed values and aliases) form a new map.
        // Resolve those providers normally; only their effective differences flow downstream.
        if (isRoot || _customSlots.Count != 0 || _vars.NeedsMap || _usedContainer || _computer.UsedElement
            || result.IsAnimatedSample || !ReferenceEquals(result.CustomProperties, parent.CustomProperties)
            || (result.Flags & (ComputedStyleFlags.DependsOnContainer | ComputedStyleFlags.DependsOnHas)) != 0)
            return VariablePlan.Recalculate;

        _variableNames.Clear();
        int count = 0;
        foreach (int id in _touched)
        {
            ref var slot = ref _slots[id];
            if (slot.State != SlotState.Decided || slot.Value is null) continue;
            count++;
            var unparsed = slot.Value is PendingSubstitutionValue pending ? pending.Value : slot.Value as UnparsedValue;
            if (unparsed is not null && !CollectVariableNames(unparsed.Tokens, 0)) return VariablePlan.Recalculate;
        }
        if (_variableNames.Count == 0) return null;
        if (_blocksHaveLogicalInline || count > 64 || _vars.AttributeReads != 0 || _vars.UsedEnvironment)
            return VariablePlan.Recalculate;
        var winners = new (int, CssValue)[count];
        int index = 0;
        foreach (int id in _touched)
            if (_slots[id] is { State: SlotState.Decided, Value: { } value }) winners[index++] = (id, value);
        return new VariablePlan(_variableNames.ToArray(), winners, _inputGeneration);
    }

    // Include unresolved references and both fallback arms, even on substitution-cache hits.
    bool CollectVariableNames(IReadOnlyList<CssComponentValue> values, int depth)
    {
        if (depth > 32) return false;
        for (int i = 0; i < values.Count; i++)
        {
            var value = values[i];
            if (value is CssFunction f)
            {
                if (string.Equals(f.Name, "var", StringComparison.OrdinalIgnoreCase))
                {
                    var reader = new ValueReader(f.Arguments);
                    if (reader.Next() is not CssToken { Type: CssTokenType.Ident } name) return false;
                    if (!_variableNames.Contains(name.Value)) _variableNames.Add(name.Value);
                    if (_variableNames.Count > 16) return false;
                }
                else if (PropertyParsers.IsReferenceFunction(f.Name)) return false;
                if (!CollectVariableNames(f.Arguments, depth + 1)) return false;
            }
            else if (value is CssSimpleBlock block && !CollectVariableNames(block.Values, depth + 1)) return false;
        }
        return true;
    }

    // The UI calls this only for a clean child reached solely through a variable-map change.
    // A selector/state/structure invalidation must still run through ResolveCore.
    internal ComputedStyle? ReplayVariables(VariablePlan plan, StyleElement element, ComputedStyle previous, ComputedStyle parent)
    {
        if (_batchDepth == 0 || _dirty || plan.Generation != _inputGeneration || parent.IsAnimatedSample
            || parent.CustomProperties.NonInheritedNames is not null || ReferenceEquals(plan, VariablePlan.Recalculate)) return null;
        if (_replays is not null && _replays.TryGetValue(plan, out var hit) && ReferenceEquals(parent, hit.Parent))
        {
            SharedReplays++;
            return hit.Result;
        }
        try
        {
            _previous = previous;
            _usedContainer = _evaluatedHas = false;
            foreach (var (id, value) in plan.Winners)
            {
                _touched.Add(id);
                _slots[id] = new Slot { State = SlotState.Decided, Value = value };
            }
            var result = Compute(element, PseudoElementKind.None, parent, false, null, -1);
            if (CssAnimator.HasAnimationDeclarations(result) || _computer.UsedElement || _vars.AttributeReads != 0
                || (result.Flags & ComputedStyleFlags.DependsOnContainer) != 0) return null;
            ReplayedPlans++;
            (_replays ??= new())[plan] = (parent, result);
            return result;
        }
        finally
        {
            _previous = null;
            _containerSource.End();
            ResetSlots();
        }
    }
}
