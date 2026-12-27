using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Controls.Primitives;
using AwAUI.Icons.Lucide;
using AwAUI.Platform;
using AwAUI.Tailwind;
using AwAUI.UI;
using PopoverPrimitive = AwAUI.Controls.Primitives.Popover;
using UIButton = AwAUI.UI.Button;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn;

/// <summary>
/// An autocomplete built from a popover, a command list and a trigger input. The input stays focused while
/// the list is open; typing filters it, the arrow keys move the active option and Enter commits it.
/// <para>
/// Compose the list declaratively with <see cref="ComboboxGroup"/>, <see cref="ComboboxItem"/>,
/// <see cref="ComboboxSeparator"/> and <see cref="ComboboxEmpty"/>. Plain <see cref="CommandItem"/>,
/// <see cref="CommandGroup"/>, <see cref="CommandSeparator"/> and <see cref="CommandEmpty"/> children keep
/// working and are treated as the corresponding combobox parts.
/// </para>
/// </summary>
public sealed partial class Combobox : Component
{
    const string InputClass =
        "h-9 w-full min-w-0 rounded-md border border-input bg-transparent px-3 py-1 pr-8 text-base shadow-xs " +
        "transition-[color,box-shadow] outline-none selection:bg-primary selection:text-primary-foreground " +
        "file:inline-flex file:h-7 file:border-0 file:bg-transparent file:text-sm file:font-medium file:text-foreground " +
        "placeholder:text-muted-foreground " +
        "disabled:pointer-events-none disabled:cursor-not-allowed disabled:opacity-50 md:text-sm dark:bg-input/30 " +
        "focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 " +
        "aria-invalid:border-destructive aria-invalid:ring-destructive/20 dark:aria-invalid:ring-destructive/40";

    const string ChipClass =
        "inline-flex items-center gap-1 rounded-sm bg-secondary px-1.5 py-0.5 text-xs font-medium text-secondary-foreground";
    const string ChipRemoveClass =
        "inline-flex size-3.5 items-center justify-center rounded-xs text-muted-foreground hover:bg-accent hover:text-foreground outline-none";
    const string ClearButtonClass =
        "absolute top-1/2 right-7 inline-flex size-5 -translate-y-1/2 items-center justify-center rounded-xs text-muted-foreground hover:text-foreground outline-none";

    readonly ComboboxScope _scope = new();
    readonly ControllableState<bool> _open = new();

    public string? Value { get; set; }
    public string? DefaultValue { get; set; }
    public Action<string?>? ValueChanged { get; set; }
    public Action<string?>? OnValueChange { get; set; }

    /// <summary>Enables multi-select mode with removable chips for each selected value.</summary>
    public bool Multiple { get; set; }
    public IReadOnlyList<string>? Values { get; set; }
    public IReadOnlyList<string>? DefaultValues { get; set; }
    public Action<IReadOnlyList<string>>? ValuesChanged { get; set; }
    public Action<IReadOnlyList<string>>? OnValuesChange { get; set; }

    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; }
    public Action<bool>? OpenChanged { get; set; }
    public Action<bool>? OnOpenChange { get; set; }

    public string? Placeholder { get; set; } = "Select...";
    public bool Disabled { get; set; }
    public bool Invalid { get; set; }

    /// <summary>Shows an inline clear button when a selection is present.</summary>
    public bool Clearable { get; set; }

    /// <summary>Alias for <see cref="Clearable"/>.</summary>
    public bool ShowClear { get; set; }

    /// <summary>Whether <c>ArrowDown</c> / <c>ArrowUp</c> wrap around at the ends. Defaults to true.</summary>
    public bool Loop { get; set; } = true;

    public Side Side { get; set; } = Side.Bottom;
    public PopperAlign Align { get; set; } = PopperAlign.Start;
    public float SideOffset { get; set; } = 4;

    /// <summary>
    /// Custom match function: <c>(query, searchText) =&gt; bool</c>. <c>searchText</c> is the item label joined
    /// with its <see cref="ComboboxItem.Keywords"/>. When null, a case-insensitive <c>Contains</c> over
    /// <c>searchText</c> is used.
    /// </summary>
    public Func<string, string, bool>? Filter { get; set; }

    public string? Id { get; set; }
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }

    /// <summary>Classes for the popup list, not the input.</summary>
    public string? PopupClass { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        _scope.Filter = Filter;
        _scope.Loop = Loop;
        _scope.Multiple = Multiple;
        _scope.SetChildren(Children);

        bool requestedOpen = _open.Sync(Open, DefaultOpen && !Disabled, OpenChanged + OnOpenChange);
        bool open = !Disabled && requestedOpen;

        bool valueControlled = Value is not null || (_scope.Value.IsControlled && (ValueChanged is not null || OnValueChange is not null));
        string? value = _scope.Value.Sync(valueControlled, Value, DefaultValue,
            ValueChanged is null && OnValueChange is null
                ? null
                : v => { ValueChanged?.Invoke(v); OnValueChange?.Invoke(v); });

        bool valuesControlled = Values is not null || (_scope.Values.IsControlled && (ValuesChanged is not null || OnValuesChange is not null));
        IReadOnlyList<string> values = _scope.Values.Sync(
            valuesControlled,
            Values ?? Array.Empty<string>(),
            DefaultValues ?? Array.Empty<string>(),
            ValuesChanged + OnValuesChange);

        var (selectedValue, selectedLabel) = _scope.Selection.Value;
        string? label = string.IsNullOrEmpty(value)
            ? null
            : string.Equals(selectedValue, value, StringComparison.Ordinal) && selectedLabel is not null
                ? selectedLabel
                : _scope.FindLabel(value!);

        bool isSearching = _scope.IsSearching.Value;
        string closedText = Multiple ? "" : (label ?? value ?? "");
        string display = Multiple
            ? _scope.Query.Value
            : (open && isSearching ? _scope.Query.Value : closedText);

        _scope.RequestClose = () => _open.Set(false);
        var inputRef = Ref ?? _scope.InputRef;
        _scope.ActiveInputRef = inputRef;

        // Close uncontrolled popup when disabled becomes true.
        UseEffect(() =>
        {
            if (Disabled && !_open.IsControlled) _open.Set(false);
            return null;
        }, Disabled, Open.HasValue);

        // A controlled open (or DefaultOpen) must highlight the first enabled option even before any key press.
        UseEffect(() =>
        {
            if (open) _scope.SelectFirst();
            return null;
        }, open);

        // Keep the active option across parent re-renders when it is still navigable; otherwise fall back to the first.
        string? firstNavigableId = open ? _scope.FirstNavigableId() : null;
        string? currentActive = _scope.Active.Peek();
        bool activeValid = open && currentActive is not null && _scope.HasNavigable(currentActive);
        UseEffect(() =>
        {
            if (!open) return null;
            var current = _scope.Active.Peek();
            if (current is null || !_scope.HasNavigable(current))
                _scope.SelectFirst();
            return null;
        }, open, firstNavigableId, currentActive, activeValid);

        // Keep the active option scrolled into view during keyboard navigation.
        string? activeId = open ? _scope.ActiveId : null;
        UseEffect(() =>
        {
            if (open && activeId is not null && _scope.TryGetItemElement(activeId, out var activeEl))
                _ = _scope.ScrollController.ScrollIntoView(activeEl, ScrollAlignment.Nearest);
            return null;
        }, open, activeId);

        bool hasSelection = Multiple ? values.Count > 0 : !string.IsNullOrEmpty(value);
        bool showClear = (Clearable || ShowClear) && !Disabled && hasSelection;

        var input = TabsParts.Style(new UI.Input
        {
            Id = Id ?? _scope.InputId,
            Value = display,
            Placeholder = Multiple && values.Count > 0 ? "" : Placeholder,
            Disabled = Disabled,
            Ref = inputRef,
        }, "combobox-input", showClear ? TailwindMerge.Cn(InputClass, "pr-14") : InputClass, Class, Rest);

        if (Invalid) input.Attributes["aria-invalid"] = "true";

        // Popover.Trigger supplies aria-expanded, aria-controls and the anchor; the overrides below are
        // combobox semantics rather than the dialog semantics of a generic popover trigger.
        input.Role = Role.ComboBox;
        input.Attributes["aria-expanded"] = TabsParts.Bool(open);
        input.Attributes["aria-haspopup"] = "listbox";
        input.Attributes["aria-autocomplete"] = "list";
        input.Attributes["aria-activedescendant"] = activeId;
        input.Attributes["autocomplete"] = "off";
        input.Attributes["spellcheck"] = "false";

        input.OnClick = EventComposition.Chain(input.OnClick, e =>
        {
            if (e.DefaultPrevented) return;
            e.PreventDefault();
            if (!Disabled && !open) OpenList();
        });
        input.OnFocusIn = EventComposition.Chain(input.OnFocusIn, e =>
        {
            if (e.DefaultPrevented || Disabled || open) return;
            OpenList();
        });
        input.OnBlur = EventComposition.Chain(input.OnBlur, e =>
        {
            if (!e.DefaultPrevented && e.RelatedTarget is null) _open.Set(false);
        });
        input.OnInput = EventComposition.Chain(input.OnInput, e =>
        {
            if (e.DefaultPrevented || Disabled) return;
            string typed = e.Value;
            if (!Multiple && (!open || !_scope.IsSearching.Peek()) && closedText.Length > 0)
            {
                if (typed.StartsWith(closedText, StringComparison.Ordinal))
                    typed = typed.Substring(closedText.Length);
                else if (typed.EndsWith(closedText, StringComparison.Ordinal))
                    typed = typed.Substring(0, typed.Length - closedText.Length);
            }
            _scope.StartSearch(typed);
            if (!open) _open.Set(true);
        });
        input.OnKeyDown = EventComposition.Chain(input.OnKeyDown, e => HandleKey(e, open));

        var trigger = new PopoverPrimitive.Trigger { AsChild = true, Children = [input] };
        var triggerWrapper = new Div { Class = "relative w-full" };
        triggerWrapper.Attributes["data-slot"] = "combobox-input-wrapper";
        triggerWrapper.Children.Add(trigger);
        if (showClear)
        {
            var clearButton = new UIButton
            {
                Class = ClearButtonClass,
                AriaLabel = "Clear",
                TabIndex = -1,
                Children = [SelectParts.Glyph(LucideIcons.X, "combobox-clear-icon", "size-3.5")],
                OnPointerDown = e => { e.PreventDefault(); e.StopPropagation(); },
                OnClick = e =>
                {
                    if (e.DefaultPrevented || Disabled) return;
                    e.PreventDefault();
                    e.StopPropagation();
                    _scope.Clear();
                },
            };
            clearButton.Attributes["type"] = "button";
            clearButton.Attributes["data-slot"] = "combobox-clear";
            triggerWrapper.Children.Add(clearButton);
        }
        triggerWrapper.Children.Add(SelectParts.Glyph(LucideIcons.ChevronsUpDown, "combobox-trigger-icon",
            "pointer-events-none absolute top-1/2 right-2.5 size-4 -translate-y-1/2 text-muted-foreground opacity-50"));

        Node triggerNode = triggerWrapper;
        if (Multiple && values.Count > 0)
        {
            var chips = new Div { Class = "mb-1.5 flex flex-wrap items-center gap-1" };
            chips.Attributes["data-slot"] = "combobox-chips";
            foreach (var selectedItem in values)
            {
                string itemVal = selectedItem;
                string chipLabel = _scope.FindLabel(itemVal) ?? itemVal;
                var removeButton = new UIButton
                {
                    Class = ChipRemoveClass,
                    Disabled = Disabled,
                    AriaLabel = "Remove " + chipLabel,
                    TabIndex = -1,
                    Children = [SelectParts.Glyph(LucideIcons.X, "combobox-chip-remove-icon", "size-3")],
                    OnPointerDown = e => { e.PreventDefault(); e.StopPropagation(); },
                    OnClick = e =>
                    {
                        if (e.DefaultPrevented || Disabled) return;
                        e.PreventDefault();
                        e.StopPropagation();
                        _scope.RemoveValue(itemVal);
                    },
                };
                removeButton.Attributes["type"] = "button";
                removeButton.Attributes["data-slot"] = "combobox-chip-remove";

                var chip = new Div
                {
                    Class = ChipClass,
                    Children = [new UIText(chipLabel), removeButton],
                };
                chip.Attributes["data-slot"] = "combobox-chip";
                chip.Attributes["data-value"] = itemVal;
                chips.Children.Add(chip);
            }
            var host = new Div { Class = "flex w-full flex-col", Children = [chips, triggerWrapper] };
            host.Attributes["data-slot"] = "combobox-multi-wrapper";
            triggerNode = host;
        }

        var popup = new ComboboxPopup
        {
            Scope = _scope,
            Children = Children,
            Class = PopupClass,
            LabelId = Id ?? _scope.InputId,
            Side = Side,
            Align = Align,
            SideOffset = SideOffset,
        };

        return new PopoverPrimitive.Root
        {
            Open = open,
            OnOpenChange = next => { if (!next || !Disabled) _open.Set(next); },
            Children = [Context.Provide(_scope, Context.Provide(new ComboboxTreeRevision(_scope.TreeVersion), new Fragment { Children = [triggerNode, popup] }))],
        };
    }

    void OpenList()
    {
        _scope.ResetSearch();
        _scope.SelectFirst();
        _open.Set(true);
    }

    void HandleKey(KeyEvent e, bool open)
    {
        if (Disabled || e.DefaultPrevented) return;
        switch (e.Key)
        {
            case "ArrowDown":
                e.PreventDefault();
                if (open) _scope.Move(1);
                else OpenList();
                break;
            case "ArrowUp":
                e.PreventDefault();
                if (open) _scope.Move(-1);
                else
                {
                    OpenList();
                    _scope.Move(-1);
                }
                break;
            case "Home" when open && _scope.Query.Peek().Length == 0:
                e.PreventDefault();
                _scope.MoveToEdge(last: false);
                break;
            case "End" when open && _scope.Query.Peek().Length == 0:
                e.PreventDefault();
                _scope.MoveToEdge(last: true);
                break;
            case "Backspace" when Multiple && _scope.Query.Peek().Length == 0 && _scope.Values.Value.Count > 0:
                e.PreventDefault();
                _scope.RemoveLastValue();
                break;
            case "Enter":
                if (!open) _open.Set(true);
                else if (_scope.ActivateActive()) e.PreventDefault();
                break;
            case "Escape" when open:
                e.PreventDefault();
                _scope.Close();
                break;
            case "Tab" when open:
                _open.Set(false);
                break;
        }
    }
}

/// <summary>Selection, filtering and navigation state shared by the trigger input, the popup and the items.</summary>
internal sealed class ComboboxScope
{
    /// <summary>Shadcn command surface classes, used by the popup body.</summary>
    internal const string RootClass =
        "flex max-h-[300px] w-full flex-col scroll-py-1 overflow-x-hidden overflow-y-auto rounded-md bg-popover text-popover-foreground";

    internal readonly State<string> Query = new(string.Empty);
    internal readonly State<bool> IsSearching = new(false);
    internal readonly State<string?> Active = new((string?)null);
    internal readonly ControllableState<string?> Value = new(StringComparer.Ordinal);
    internal readonly ControllableState<IReadOnlyList<string>> Values = new(ValuesComparer.Instance);
    internal readonly State<(string? Value, string? Label)> Selection = new((null, null));
    internal readonly Ref<Element> InputRef = new();
    internal readonly ScrollController ScrollController = new();
    internal readonly string InputId = TabsParts.NextId("combobox-input");
    internal readonly string ItemIdPrefix = TabsParts.NextId("combobox-item");

    internal Ref<Element>? ActiveInputRef;
    internal Func<string, string, bool>? Filter;
    internal bool Loop = true;
    internal bool Multiple;
    internal Action? RequestClose;

    List<ComboboxRecord> _records = new();
    Dictionary<string, ComboboxRecord> _byId = new(StringComparer.Ordinal);
    readonly Dictionary<object, string?> _itemIds = new();
    readonly Dictionary<string, Ref<Element>> _itemRefs = new(StringComparer.Ordinal);

    internal string? ActiveId => Active.Value;

    internal void RegisterItemRef(string id, Ref<Element> itemRef) => _itemRefs[id] = itemRef;

    internal void UnregisterItemRef(string id, Ref<Element> itemRef)
    {
        if (_itemRefs.TryGetValue(id, out var current) && ReferenceEquals(current, itemRef))
            _itemRefs.Remove(id);
    }

    internal string ResolveItemId(ComboboxItem item)
    {
        if (!string.IsNullOrEmpty(item.Id)) return item.Id!;
        if (item.Key is not null && _itemIds.TryGetValue(item.Key, out var mapped) && mapped is not null)
            return mapped;
        if (item.ResolvedId is { Length: > 0 } resolved) return resolved;
        return item.FallbackId;
    }

    internal bool TryGetItemElement(string id, out Element element)
    {
        if (_itemRefs.TryGetValue(id, out var itemRef) && itemRef.Current is { } el)
        {
            element = el;
            return true;
        }
        element = null!;
        return false;
    }

    internal bool IsSelected(string selectionValue)
    {
        if (string.IsNullOrEmpty(selectionValue)) return false;
        if (Multiple)
        {
            var selected = Values.Value;
            for (int i = 0; i < selected.Count; i++)
                if (string.Equals(selected[i], selectionValue, StringComparison.Ordinal))
                    return true;
            return false;
        }
        string? currentValue = Value.Value;
        return !string.IsNullOrEmpty(currentValue)
            && string.Equals(currentValue, selectionValue, StringComparison.Ordinal);
    }

    int _treeVersion;
    internal int TreeVersion => _treeVersion;

    /// <summary>Re-collects the composition into ordered item and separator records. Does not touch selection.</summary>
    internal void SetChildren(NodeList? children)
    {
        var records = new List<ComboboxRecord>();
        var state = new CollectState(ItemIdPrefix);
        PrecollectExplicitIdentities(children, state);
        Collect(children, records, state);
        _records = records;
        _itemIds.Clear();
        var byId = new Dictionary<string, ComboboxRecord>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            if (record.IsSeparator) continue;
            if (record.Id.Length > 0 && !byId.ContainsKey(record.Id))
                byId[record.Id] = record;
            if (record.ItemKey is not null)
            {
                if (_itemIds.ContainsKey(record.ItemKey))
                    _itemIds[record.ItemKey] = null;
                else
                    _itemIds[record.ItemKey] = record.Id;
            }
        }
        _byId = byId;
        _treeVersion++;
    }

    internal ComboboxRecord? GetRecord(string id) => _byId.TryGetValue(id, out var record) ? record : null;

    internal bool Matches(ComboboxRecord record, string query)
    {
        string search = query.Trim();
        if (search.Length == 0) return true;
        return Filter is { } filter
            ? filter(search, record.Search)
            : record.Search.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    internal int VisibleCount
    {
        get
        {
            string query = Query.Value;
            int count = 0;
            foreach (var record in _records)
                if (!record.IsSeparator && Matches(record, query)) count++;
            return count;
        }
    }

    /// <summary>Matching items that can receive the active highlight, in document order.</summary>
    internal List<ComboboxRecord> Navigable
    {
        get
        {
            string query = Query.Value;
            var list = new List<ComboboxRecord>();
            foreach (var record in _records)
                if (!record.IsSeparator && !record.Disabled && Matches(record, query))
                    list.Add(record);
            return list;
        }
    }

    internal ComboboxRecord? ActiveRecord
    {
        get
        {
            string? id = Active.Value;
            if (id is null) return null;
            foreach (var record in Navigable)
                if (string.Equals(record.Id, id, StringComparison.Ordinal))
                    return record;
            return null;
        }
    }

    internal bool HasNavigable(string id)
    {
        foreach (var record in Navigable)
            if (string.Equals(record.Id, id, StringComparison.Ordinal))
                return true;
        return false;
    }

    internal string? FirstNavigableId()
    {
        var navigable = Navigable;
        return navigable.Count == 0 ? null : navigable[0].Id;
    }

    /// <summary>Resets query without entering active search mode (preserves displayed selection label on focus).</summary>
    internal void ResetSearch()
    {
        if (!string.Equals(Query.Peek(), string.Empty, StringComparison.Ordinal)) Query.Value = string.Empty;
        if (IsSearching.Peek()) IsSearching.Value = false;
    }

    /// <summary>Enters active search mode with the typed query and highlights the first remaining enabled item.</summary>
    internal void StartSearch(string? value)
    {
        if (!IsSearching.Peek()) IsSearching.Value = true;
        SetQuery(value);
    }

    /// <summary>Replaces the query and highlights the first remaining enabled item.</summary>
    internal void SetQuery(string? value)
    {
        string next = value ?? string.Empty;
        if (!string.Equals(Query.Value, next, StringComparison.Ordinal)) Query.Value = next;
        Active.Value = FirstNavigableId();
    }

    internal void SelectFirst() => Active.Value = FirstNavigableId();

    internal void Move(int delta)
    {
        var navigable = Navigable;
        if (navigable.Count == 0)
        {
            Active.Value = null;
            return;
        }

        int current = IndexOf(navigable);
        int next;
        if (current < 0)
        {
            next = delta >= 0 ? 0 : navigable.Count - 1;
        }
        else
        {
            int raw = current + delta;
            next = Loop
                ? ((raw % navigable.Count) + navigable.Count) % navigable.Count
                : raw < 0 ? 0 : raw > navigable.Count - 1 ? navigable.Count - 1 : raw;
        }
        Active.Value = navigable[next].Id;
    }

    internal void MoveToEdge(bool last)
    {
        var navigable = Navigable;
        if (navigable.Count == 0)
        {
            Active.Value = null;
            return;
        }
        Active.Value = navigable[last ? navigable.Count - 1 : 0].Id;
    }

    internal void SetActive(string? id) => Active.Value = id;

    /// <summary>Invokes the active item. Returns false when nothing is active.</summary>
    internal bool ActivateActive()
    {
        var record = ActiveRecord;
        if (record is null) return false;
        Activate(record);
        return true;
    }

    internal void Activate(ComboboxRecord record, PointerEvent? pointer = null)
    {
        if (record.Disabled) return;
        var e = pointer ?? new PointerEvent("click");
        record.OnSelect?.Invoke(e);
        if (e.DefaultPrevented) return;
        Commit(record.SelectionValue, record.Label);
    }

    internal void Commit(string? value, string? label)
    {
        if (Multiple)
        {
            if (!string.IsNullOrEmpty(value)) ToggleValue(value!);
            Query.Value = string.Empty;
            ActiveInputRef?.Current?.Focus();
            return;
        }
        Selection.Value = (value, label);
        Value.Set(value ?? "");
        ResetSearch();
        RequestClose?.Invoke();
        // Focus returns to the input so typing can continue immediately.
        ActiveInputRef?.Current?.Focus();
    }

    internal void ToggleValue(string value)
    {
        var current = Values.Value;
        var next = new List<string>(current.Count + 1);
        bool removed = false;
        for (int i = 0; i < current.Count; i++)
        {
            if (string.Equals(current[i], value, StringComparison.Ordinal)) removed = true;
            else next.Add(current[i]);
        }
        if (!removed) next.Add(value);
        Values.Set(next);
    }

    internal void RemoveValue(string value)
    {
        var current = Values.Value;
        var next = new List<string>(current.Count);
        bool removed = false;
        for (int i = 0; i < current.Count; i++)
        {
            if (string.Equals(current[i], value, StringComparison.Ordinal)) removed = true;
            else next.Add(current[i]);
        }
        if (removed) Values.Set(next);
        ActiveInputRef?.Current?.Focus();
    }

    internal void RemoveLastValue()
    {
        var current = Values.Value;
        if (current.Count == 0) return;
        var next = new List<string>(current.Count - 1);
        for (int i = 0; i < current.Count - 1; i++) next.Add(current[i]);
        Values.Set(next);
    }

    internal void Clear()
    {
        ResetSearch();
        if (Multiple)
        {
            Values.Set(Array.Empty<string>());
        }
        else
        {
            Selection.Value = (null, null);
            Value.Set(null);
        }
        ActiveInputRef?.Current?.Focus();
    }

    internal void Close()
    {
        ResetSearch();
        RequestClose?.Invoke();
        ActiveInputRef?.Current?.Focus();
    }

    internal string? FindLabel(string value)
    {
        foreach (var record in _records)
            if (!record.IsSeparator && string.Equals(record.SelectionValue, value, StringComparison.Ordinal))
                return record.Label.Length == 0 ? null : record.Label;
        return null;
    }

    /// <summary>
    /// A separator renders only when visible items exist on both sides of it. Adjacent separators that collapse
    /// onto the same pair of neighbours render once, so hiding a group never leaves a stray rule.
    /// </summary>
    internal bool SeparatorVisible(ComboboxSeparator separator)
    {
        object source = separator.Source ?? separator;
        ComboboxRecord? found = null;
        foreach (var record in _records)
        {
            if (!record.IsSeparator || !ReferenceEquals(record.Source, source)) continue;
            found = record;
            break;
        }
        if (found is null && separator.Key is not null)
        {
            foreach (var record in _records)
            {
                if (record.IsSeparator && Equals(record.SeparatorKey, separator.Key))
                {
                    found = record;
                    break;
                }
            }
        }
        if (found is null) return false;

        string query = Query.Value;
        ComboboxRecord? previous = null;
        foreach (var record in _records)
            if (!record.IsSeparator && record.Order < found.Order && Matches(record, query))
                previous = record;

        ComboboxRecord? next = null;
        foreach (var record in _records)
            if (!record.IsSeparator && record.Order > found.Order && Matches(record, query))
            {
                next = record;
                break;
            }

        if (previous is null || next is null) return false;

        // Collapse duplicate separators that end up between the same two visible neighbours.
        foreach (var record in _records)
            if (record.IsSeparator && record.Order > previous.Order && record.Order < next.Order && record.Order < found.Order)
                return false;

        return true;
    }

    /// <summary>Collects a subtree to decide whether a group still has matching items.</summary>
    internal (bool HasItems, bool AnyVisible) Inspect(NodeList? children, string query)
    {
        var records = new List<ComboboxRecord>();
        Collect(children, records, state: null);
        bool hasItems = false;
        foreach (var record in records)
        {
            if (record.IsSeparator) continue;
            hasItems = true;
            if (Matches(record, query)) return (true, true);
        }
        return (hasItems, false);
    }

    int IndexOf(IReadOnlyList<ComboboxRecord> records)
    {
        string? id = Active.Value;
        if (id is null) return -1;
        for (int i = 0; i < records.Count; i++)
            if (string.Equals(records[i].Id, id, StringComparison.Ordinal))
                return i;
        return -1;
    }

    void Collect(NodeList? children, List<ComboboxRecord> list, CollectState? state)
    {
        if (children is null) return;
        foreach (var node in children) CollectNode(node, list, state);
    }

    void CollectNode(Node? node, List<ComboboxRecord> list, CollectState? state)
    {
        switch (node)
        {
            case null:
                return;
            case ComboboxGroup comboboxGroup:
                Collect(comboboxGroup.Children, list, state);
                return;
            case CommandGroup commandGroup:
                Collect(commandGroup.Children, list, state);
                return;
            case ComboboxItem item:
            {
                string label = ComboboxTree.Text(item.Children);
                string id;
                if (state is not null)
                {
                    id = AssignIdentity(item, item.Id, item.Value, label, state);
                    item.ResolvedId = id;
                }
                else
                {
                    id = item.ElementId;
                }
                AddItem(list, id, item.Key, label, item.Value, item.Keywords, item.Disabled, item.OnSelect);
                return;
            }
            case CommandItem commandItem:
            {
                string label = CommandTree.Text(commandItem);
                string id;
                if (state is not null)
                {
                    id = AssignIdentity(commandItem, commandItem.Id, commandItem.Value, label, state);
                    commandItem.ResolvedId = id;
                }
                else
                {
                    id = commandItem.ElementId;
                }
                AddItem(list, id, commandItem.Key, label, commandItem.Value, commandItem.Keywords,
                    commandItem.Disabled, commandItem.OnSelect);
                return;
            }
            case ComboboxSeparator separator:
            {
                object? sepKey = state is not null ? AssignSeparatorKey(separator, state) : separator.Key;
                list.Add(new ComboboxRecord { IsSeparator = true, Source = separator, SeparatorKey = sepKey, Order = list.Count });
                return;
            }
            case CommandSeparator commandSeparator:
            {
                object? sepKey = state is not null ? AssignSeparatorKey(commandSeparator, state) : commandSeparator.Key;
                list.Add(new ComboboxRecord { IsSeparator = true, Source = commandSeparator, SeparatorKey = sepKey, Order = list.Count });
                return;
            }
            case CommandList commandList:
                Collect(commandList.Children, list, state);
                return;
            case Fragment fragment:
                Collect(fragment.Children, list, state);
                return;
            case ElementNode element:
                Collect(element.Children, list, state);
                return;
        }
    }

    static void PrecollectExplicitIdentities(NodeList? children, CollectState state)
    {
        if (children is null) return;
        foreach (var node in children)
        {
            switch (node)
            {
                case null:
                    break;
                case ComboboxGroup comboboxGroup:
                    PrecollectExplicitIdentities(comboboxGroup.Children, state);
                    break;
                case CommandGroup commandGroup:
                    PrecollectExplicitIdentities(commandGroup.Children, state);
                    break;
                case ComboboxItem item:
                    if (item.Key is not null) state.UsedKeys.Add(item.Key);
                    if (!string.IsNullOrEmpty(item.Id)) state.UsedIds.Add(item.Id!);
                    break;
                case CommandItem commandItem:
                    if (commandItem.Key is not null) state.UsedKeys.Add(commandItem.Key);
                    if (!string.IsNullOrEmpty(commandItem.Id)) state.UsedIds.Add(commandItem.Id!);
                    break;
                case ComboboxSeparator separator:
                    if (separator.Key is not null) state.UsedSeparatorKeys.Add(separator.Key);
                    break;
                case CommandSeparator commandSeparator:
                    if (commandSeparator.Key is not null) state.UsedSeparatorKeys.Add(commandSeparator.Key);
                    break;
                case CommandList commandList:
                    PrecollectExplicitIdentities(commandList.Children, state);
                    break;
                case Fragment fragment:
                    PrecollectExplicitIdentities(fragment.Children, state);
                    break;
                case ElementNode element:
                    PrecollectExplicitIdentities(element.Children, state);
                    break;
            }
        }
    }

    static string AssignIdentity(Node node, string? explicitId, string? value, string label, CollectState state)
    {
        int index = state.ItemIndex++;
        if (node.Key is null)
        {
            string baseKey = !string.IsNullOrEmpty(explicitId) ? explicitId!
                : (!string.IsNullOrEmpty(value) ? value! : label);
            string candidate = baseKey.Length > 0 ? "cb:" + baseKey : "cb:#" + index;
            int suffix = 1;
            while (!state.UsedKeys.Add(candidate))
                candidate = "cb:" + baseKey + "#" + suffix++;
            node.Key = candidate;
        }

        if (!string.IsNullOrEmpty(explicitId))
            return explicitId!;

        string keyStr = Convert.ToString(node.Key, CultureInfo.InvariantCulture) ?? ("#" + index);
        string candidateId = TabsParts.ValueId(state.IdPrefix, keyStr);
        int idSuffix = 1;
        while (!state.UsedIds.Add(candidateId))
            candidateId = TabsParts.ValueId(state.IdPrefix, keyStr + "#" + idSuffix++);
        return candidateId;
    }

    static object AssignSeparatorKey(Node node, CollectState state)
    {
        int index = state.SeparatorIndex;
        if (node.Key is null)
        {
            string candidate = "cb-sep:#" + index;
            while (!state.UsedSeparatorKeys.Add(candidate))
                candidate = "cb-sep:#" + (++index);
            node.Key = candidate;
        }
        state.SeparatorIndex = index + 1;
        return node.Key;
    }

    static void AddItem(List<ComboboxRecord> list, string id, object? itemKey, string label, string? value, string? keywords,
        bool disabled, Action<PointerEvent>? onSelect)
    {
        string search = string.IsNullOrWhiteSpace(keywords) ? label : label + " " + keywords;
        list.Add(new ComboboxRecord
        {
            Id = id,
            ItemKey = itemKey,
            Label = label,
            Search = search,
            SelectionValue = string.IsNullOrEmpty(value) ? label : value!,
            Disabled = disabled,
            OnSelect = onSelect,
            Order = list.Count,
        });
    }

    sealed class CollectState(string idPrefix)
    {
        internal readonly string IdPrefix = idPrefix;
        internal readonly HashSet<object> UsedKeys = new();
        internal readonly HashSet<string> UsedIds = new(StringComparer.Ordinal);
        internal readonly HashSet<object> UsedSeparatorKeys = new();
        internal int ItemIndex;
        internal int SeparatorIndex;
    }

    sealed class ValuesComparer : IEqualityComparer<IReadOnlyList<string>>
    {
        internal static readonly ValuesComparer Instance = new();

        public bool Equals(IReadOnlyList<string>? x, IReadOnlyList<string>? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null || x.Count != y.Count) return false;
            for (int i = 0; i < x.Count; i++)
                if (!string.Equals(x[i], y[i], StringComparison.Ordinal)) return false;
            return true;
        }

        public int GetHashCode(IReadOnlyList<string> values)
        {
            unchecked
            {
                int hash = 17;
                for (int i = 0; i < values.Count; i++)
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(values[i]);
                return hash;
            }
        }
    }
}

/// <summary>One item or separator in document order, used for filtering, navigation and separator collapsing.</summary>
internal sealed class ComboboxRecord
{
    internal bool IsSeparator;
    internal string Id = "";
    internal object? ItemKey;
    internal object? SeparatorKey;
    internal string Label = "";
    internal string Search = "";
    internal string SelectionValue = "";
    internal bool Disabled;
    internal object Source = null!;
    internal Action<PointerEvent>? OnSelect;
    internal int Order;
}

/// <summary>The popover listbox. Its own element owns the listbox role so focus can stay in the trigger input.</summary>
internal sealed partial class ComboboxPopup : Component
{
    const string ContentClass =
        "z-50 w-[var(--aw-popper-anchor-width,14rem)] overflow-hidden rounded-md border bg-popover p-0 " +
        "text-popover-foreground shadow-md outline-hidden " + PopupMotion.Classes;

    public ComboboxScope? Scope { get; set; }
    public NodeList? Children { get; set; }
    public string? Class { get; set; }
    public string? LabelId { get; set; }
    public Side Side { get; set; } = Side.Bottom;
    public PopperAlign Align { get; set; } = PopperAlign.Start;
    public float SideOffset { get; set; } = 4;
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var popup = Use<PopoverPrimitive.Context>();
        var shared = popup.Shared;
        var scope = Scope!;
        TryUse<DirectionScope>(out var dirScope);
        var attributes = DialogAttributes.ForPart("combobox-content", Rest, Class, ContentClass);
        DirectionProvider.ApplyInheritedDirection(dirScope, attributes);
        attributes["data-state"] = TabsParts.OpenState(popup.Open);
        if (attributes["aria-label"] is null && attributes["aria-labelledby"] is null)
            attributes["aria-labelledby"] = LabelId;
        if (!popup.Open) attributes["aria-hidden"] = "true";

        var shell = TabsParts.Style(new Div
        {
            ScrollController = scope.ScrollController,
            Children = ComboboxTree.NormalizeList(Children),
        }, "combobox", ComboboxScope.RootClass, null, null);
        var content = new PopperContent
        {
            Id = shared.ContentId,
            Role = Role.ListBox,
            TabIndex = -1,
            Side = Side,
            SideOffset = SideOffset,
            Align = Align,
            AvoidCollisions = true,
            CollisionPadding = 8,
            Attributes = attributes,
            Children = [Context.Provide(scope, shell)],
        };

        var layer = new DismissableLayer
        {
            Active = popup.Open,
            // Interacting with the trigger must not be treated as an outside dismissal.
            OnPointerDownOutside = e =>
            {
                if (shared.TriggerElement is { } trigger && e.Target is { } target
                    && trigger.IsInclusiveAncestorOf(target))
                    e.PreventDefault();
            },
            OnFocusOutside = e =>
            {
                if (shared.TriggerElement is { } trigger && e.Target is { } target
                    && trigger.IsInclusiveAncestorOf(target))
                    e.PreventDefault();
            },
            OnDismiss = _ => shared.SetOpen(false),
            Children = [content],
        };

        return new PopoverPrimitive.Portal { Children = [layer] };
    }
}

/// <summary>A labeled section of combobox items. The whole group (label included) disappears when no item matches.</summary>
public sealed partial class ComboboxGroup : Component
{
    const string GroupClass = "overflow-hidden p-1 text-foreground";
    const string LabelClass = "px-2 py-1.5 text-xs font-medium text-muted-foreground";

    readonly string _labelId = TabsParts.NextId("combobox-label");

    /// <summary>Heading rendered above the group's items.</summary>
    public string? Label { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<ComboboxScope>();
        _ = Use<ComboboxTreeRevision>();
        string query = scope.Query.Value;
        var (hasItems, anyVisible) = scope.Inspect(Children, query);
        if (hasItems && !anyVisible) return new Fragment();

        var children = new NodeList();
        if (!string.IsNullOrEmpty(Label))
        {
            var label = TabsParts.Style(new Div { Children = [Label] }, "combobox-label", LabelClass, null, null);
            label.Id = _labelId;
            children.Add(label);
        }
        children.AddRange(ComboboxTree.NormalizeList(Children));

        var group = TabsParts.Style(new Div { Role = Role.Group, Children = children },
            "combobox-group", GroupClass, Class, Rest);
        if (!string.IsNullOrEmpty(Label)) group.Attributes["aria-labelledby"] = _labelId;
        return group;
    }
}

/// <summary>A selectable option. <see cref="Value"/> is committed; the visible text is shown in the input when closed.</summary>
public sealed partial class ComboboxItem : Component
{
    const string ItemClass =
        "relative flex cursor-default items-center gap-2 rounded-sm px-2 py-1.5 text-sm outline-hidden select-none " +
        "data-[disabled=true]:pointer-events-none data-[disabled=true]:opacity-50 " +
        "data-[selected=true]:bg-accent data-[selected=true]:text-accent-foreground " +
        "[&_svg]:pointer-events-none [&_svg]:shrink-0 [&_svg:not([class*='size-'])]:size-4 " +
        "[&_svg:not([class*='text-'])]:text-muted-foreground";

    string? _fallbackId;
    ComboboxScope? _registeredScope;
    string? _registeredId;
    readonly Ref<Element> _elementRef = new();

    /// <summary>Value committed to the combobox. Defaults to the item's visible text.</summary>
    public string? Value { get; set; }

    /// <summary>Extra words that also match the query.</summary>
    public string? Keywords { get; set; }

    public bool Disabled { get; set; }
    public string? Id { get; set; }
    public string? Class { get; set; }
    public Action<PointerEvent>? OnSelect { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    internal string? ResolvedId { get; set; }

    internal string FallbackId => _fallbackId ??= TabsParts.NextId("combobox-item");

    internal string ElementId => !string.IsNullOrEmpty(Id) ? Id! : (ResolvedId ?? FallbackId);

    protected override Node Build()
    {
        var scope = Use<ComboboxScope>();
        _ = Use<ComboboxTreeRevision>();
        string elementId = scope.ResolveItemId(this);
        var record = scope.GetRecord(elementId);
        if (record is null) return new Fragment();
        string query = scope.Query.Value;
        if (!scope.Matches(record, query)) return new Fragment();

        if (!ReferenceEquals(_registeredScope, scope) || !string.Equals(_registeredId, elementId, StringComparison.Ordinal))
        {
            if (_registeredScope is not null && _registeredId is not null)
                _registeredScope.UnregisterItemRef(_registeredId, _elementRef);
            _registeredScope = scope;
            _registeredId = elementId;
            scope.RegisterItemRef(elementId, _elementRef);
        }

        bool active = string.Equals(scope.ActiveId, elementId, StringComparison.Ordinal);
        bool isCommitted = scope.IsSelected(record.SelectionValue);

        var children = new NodeList(Children);
        children.Add(SelectParts.Glyph(LucideIcons.Check, "combobox-item-indicator",
            isCommitted ? "ml-auto size-4 opacity-100" : "ml-auto size-4 opacity-0"));

        var item = TabsParts.Style(new Div
        {
            Id = elementId,
            Ref = _elementRef,
            Role = Role.Option,
            Children = children,
        }, "combobox-item", ItemClass, Class, Rest);

        item.Attributes["data-selected"] = TabsParts.Bool(active);
        item.Attributes["data-checked"] = isCommitted ? "true" : null;
        item.Attributes["data-disabled"] = Disabled ? "true" : null;
        item.Attributes["data-value"] = record.SelectionValue;
        item.Attributes["aria-selected"] = TabsParts.Bool(scope.Multiple ? isCommitted : active);
        item.Attributes["aria-disabled"] = Disabled ? "true" : null;

        item.OnPointerDown = EventComposition.Chain(item.OnPointerDown, e =>
        {
            // Keep focus in the search input: a non-focusable press target would otherwise clear it.
            if (!e.DefaultPrevented && !Disabled) e.PreventDefault();
        });
        item.OnPointerMove = EventComposition.Chain(item.OnPointerMove, e =>
        {
            if (!e.DefaultPrevented && !Disabled && e.PointerType == PointerType.Mouse)
                scope.SetActive(elementId);
        });
        item.OnClick = EventComposition.Chain(item.OnClick, e =>
        {
            if (e.DefaultPrevented) return;
            if (scope.GetRecord(elementId) is { } current)
                scope.Activate(current, e);
        });
        return item;
    }

    protected override void OnUnmount()
    {
        if (_registeredScope is not null && _registeredId is not null)
            _registeredScope.UnregisterItemRef(_registeredId, _elementRef);
        _registeredScope = null;
        _registeredId = null;
    }
}

/// <summary>A rule between groups. It renders only when visible groups exist on both sides of it.</summary>
public sealed partial class ComboboxSeparator : Component
{
    /// <summary>The part this separator was translated from (legacy <see cref="CommandSeparator"/>).</summary>
    internal object? Source { get; set; }

    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<ComboboxScope>();
        _ = Use<ComboboxTreeRevision>();
        if (!scope.SeparatorVisible(this)) return new Fragment();
        return TabsParts.Style(new Div { Role = Role.Separator },
            "combobox-separator", "-mx-1 h-px bg-border", Class, Rest);
    }
}

/// <summary>Shown only while the current query matches no item.</summary>
public sealed partial class ComboboxEmpty : Component
{
    const string EmptyClass = "py-6 text-center text-sm";

    /// <summary>Shortcut for a text-only empty state; the content is also composed from <see cref="Children"/>.</summary>
    public string? Text { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<ComboboxScope>();
        _ = Use<ComboboxTreeRevision>();
        if (scope.VisibleCount != 0) return new Fragment();

        var children = new NodeList();
        if (Text is not null) children.Add(Text);
        children.AddRange(Children);

        return TabsParts.Style(new Div { Role = Role.Presentation, Children = children },
            "combobox-empty", EmptyClass, Class, Rest);
    }
}

internal sealed record ComboboxTreeRevision(int Version);

/// <summary>Composition helpers shared by the combobox parts.</summary>
internal static class ComboboxTree
{
    /// <summary>
    /// Copies a composition into combobox parts. Legacy command parts are translated so a plain
    /// <see cref="CommandItem"/> list keeps working; native combobox parts pass through unchanged.
    /// </summary>
    internal static NodeList NormalizeList(NodeList? children)
    {
        var list = new NodeList();
        if (children is null) return list;
        foreach (var node in children)
            if (node is not null)
                list.Add(Normalize(node));
        return list;
    }

    internal static Node Normalize(Node node) => node switch
    {
        CommandItem item => new ComboboxItem
        {
            Key = item.Key,
            Id = item.Id,
            Value = item.Value,
            Keywords = item.Keywords,
            Disabled = item.Disabled,
            Class = item.Class,
            OnSelect = item.OnSelect,
            Children = item.Children,
            Rest = item.Rest,
            ResolvedId = item.ResolvedId,
        },
        CommandGroup group => new ComboboxGroup
        {
            Key = group.Key,
            Label = group.Heading,
            Class = group.Class,
            Children = NormalizeList(group.Children),
            Rest = group.Rest,
        },
        CommandSeparator separator => new ComboboxSeparator
        {
            Key = separator.Key,
            Source = separator,
            Class = separator.Class,
            Rest = separator.Rest,
        },
        CommandEmpty empty => new ComboboxEmpty
        {
            Key = empty.Key,
            Children = empty.Children,
            Class = empty.Class,
            Rest = empty.Rest,
        },
        CommandList list => new Fragment { Key = list.Key, Children = NormalizeList(list.Children) },
        Fragment fragment => new Fragment { Key = fragment.Key, Children = NormalizeList(fragment.Children) },
        _ => node,
    };

    /// <summary>Visible text of an item, excluding any shortcut.</summary>
    internal static string Text(NodeList? children)
    {
        var text = new StringBuilder();
        Append(children, text);
        return text.ToString();
    }

    static void Append(NodeList? children, StringBuilder text)
    {
        if (children is null) return;
        foreach (var child in children) Append(child, text);
    }

    static void Append(Node? node, StringBuilder text)
    {
        switch (node)
        {
            case null:
                return;
            case TextNode textNode:
                text.Append(textNode.Text);
                return;
            case UI.Text element:
                if (element.Content is { } content) text.Append(content);
                Append(element.Children, text);
                return;
            case CommandShortcut:
                return;
            case Fragment fragment:
                Append(fragment.Children, text);
                return;
            case ElementNode element:
                string slot = Convert.ToString(element.Attributes["data-slot"], CultureInfo.InvariantCulture) ?? "";
                if (string.Equals(slot, "command-shortcut", StringComparison.Ordinal)
                    || string.Equals(slot, "combobox-shortcut", StringComparison.Ordinal))
                    return;
                Append(element.Children, text);
                return;
        }
    }
}
