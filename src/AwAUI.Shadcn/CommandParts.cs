using System;
using System.Globalization;
using AwAUI.Controls.Primitives;
using AwAUI.Icons.Lucide;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Shadcn;

public sealed partial class CommandInput : Component
{
    const string WrapperClass = "flex h-9 items-center gap-2 border-b px-3";
    const string InputClass =
        "flex h-10 w-full rounded-md bg-transparent py-3 text-sm outline-hidden placeholder:text-muted-foreground " +
        "disabled:cursor-not-allowed disabled:opacity-50";

    bool _defaultApplied;

    public string? Value { get; set; }
    public string? DefaultValue { get; set; }
    public Action<string>? ValueChanged { get; set; }
    public Action<string>? OnValueChange { get; set; }
    public string? Placeholder { get; set; }
    public bool Disabled { get; set; }
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<CommandScope>();
        var onChange = ValueChanged + OnValueChange;
        bool controlled = Value is not null;
        string displayValue = controlled
            ? Value!
            : (!_defaultApplied && !string.IsNullOrEmpty(DefaultValue) ? DefaultValue! : scope.Query.Value);

        UseEffect(() =>
        {
            if (Value is not null)
            {
                if (!string.Equals(scope.Query.Peek(), Value, StringComparison.Ordinal))
                    scope.SetQuery(Value);
            }
            else if (!_defaultApplied)
            {
                _defaultApplied = true;
                if (!string.IsNullOrEmpty(DefaultValue) && !string.Equals(scope.Query.Peek(), DefaultValue, StringComparison.Ordinal))
                    scope.SetQuery(DefaultValue);
            }
            return null;
        }, Value, DefaultValue, scope);

        var wrapper = TabsParts.Style(new Div(), "command-input-wrapper", WrapperClass, null, null);
        wrapper.Children.Add(SelectParts.Glyph(LucideIcons.Search, "command-input-icon", "size-4 shrink-0 opacity-50"));

        var input = TabsParts.Style(new UI.Input
        {
            Value = displayValue,
            Placeholder = Placeholder,
            Disabled = Disabled,
            Ref = Ref,
        }, "command-input", InputClass, Class, Rest);

        // The listbox and active option live on the input so focus never leaves the search field.
        input.Role = Role.ComboBox;
        input.Attributes["aria-autocomplete"] = "list";
        input.Attributes["aria-expanded"] = "true";
        input.Attributes["aria-controls"] = scope.ListId;
        input.Attributes["aria-activedescendant"] = scope.ActiveId;
        input.Attributes["autocomplete"] = "off";
        input.Attributes["spellcheck"] = "false";

        input.OnInput = EventComposition.Chain(input.OnInput, e =>
        {
            if (e.DefaultPrevented || Disabled) return;
            string next = e.Value ?? string.Empty;
            if (!controlled) scope.SetQuery(next);
            onChange?.Invoke(next);
        });
        input.OnKeyDown = EventComposition.Chain(input.OnKeyDown, e => HandleKey(scope, e, controlled, displayValue, onChange));

        wrapper.Children.Add(input);
        return wrapper;
    }

    void HandleKey(CommandScope scope, KeyEvent e, bool controlled, string currentValue, Action<string>? onChange)
    {
        if (Disabled || e.DefaultPrevented) return;
        var modifiers = e.Modifiers & ~KeyModifiers.Shift;
        if (scope.VimBindings && modifiers == KeyModifiers.Control)
        {
            // cmdk vimBindings: Ctrl+N / Ctrl+J next, Ctrl+P / Ctrl+K previous.
            int vim = e.PhysicalKey switch
            {
                PhysicalKey.KeyN or PhysicalKey.KeyJ => 1,
                PhysicalKey.KeyP or PhysicalKey.KeyK => -1,
                _ => e.Key.ToLowerInvariant() switch { "n" or "j" => 1, "p" or "k" => -1, _ => 0 },
            };
            if (vim != 0)
            {
                e.PreventDefault();
                scope.Move(vim);
                return;
            }
        }
        switch (e.Key)
        {
            case "ArrowDown":
            case "ArrowUp":
            {
                e.PreventDefault();
                int delta = e.Key == "ArrowDown" ? 1 : -1;
                // cmdk: Meta jumps to the last / first item, Alt moves between groups.
                if ((modifiers & KeyModifiers.Meta) != 0) scope.MoveToEdge(last: delta > 0);
                else if ((modifiers & KeyModifiers.Alt) != 0) scope.MoveGroup(delta);
                else scope.Move(delta);
                break;
            }
            case "Home":
                e.PreventDefault();
                scope.MoveToEdge(last: false);
                break;
            case "End":
                e.PreventDefault();
                scope.MoveToEdge(last: true);
                break;
            case "Enter":
                if (scope.ActivateActive()) e.PreventDefault();
                break;
            case "Escape":
                if (!scope.InsideDialog && currentValue.Length > 0)
                {
                    e.PreventDefault();
                    if (!controlled) scope.SetQuery(string.Empty);
                    onChange?.Invoke(string.Empty);
                }
                break;
        }
    }
}

public sealed partial class CommandList : Component
{
    const string ListClass = "max-h-[300px] scroll-py-1 overflow-x-hidden overflow-y-auto";

    public string? Id { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<CommandScope>();
        var node = TabsParts.Style(new Div { Children = scope.OrderChildren(Children) },
            "command-list", ListClass, Class, Rest);
        node.Id = Id;
        if (!scope.SuppressListRole)
        {
            node.Role = Role.ListBox;
            node.Id ??= scope.ListId;
        }
        return node;
    }
}

/// <summary>Shown only while the current query matches no command item.</summary>
public sealed partial class CommandEmpty : Component
{
    const string EmptyClass = "py-6 text-center text-sm";

    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<CommandScope>();
        _ = Use<CommandTreeRevision>();
        if (scope.Visible.Count != 0) return new Fragment();
        return TabsParts.Style(new Div { Role = Role.Presentation, Children = Children ?? new NodeList() },
            "command-empty", EmptyClass, Class, Rest);
    }
}

/// <summary>Shown while asynchronous command results are loading (cmdk <c>Command.Loading</c>).</summary>
public sealed partial class CommandLoading : Component
{
    const string LoadingClass = "py-6 text-center text-sm text-muted-foreground";

    /// <summary>Optional numeric progress value between 0 and 100.</summary>
    public double? Progress { get; set; }

    /// <summary>Accessible label (and default text when <see cref="Children"/> is empty).</summary>
    public string? Label { get; set; } = "Loading...";

    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var children = Children is { Count: > 0 }
            ? Children
            : (!string.IsNullOrEmpty(Label) ? new NodeList { Label! } : new NodeList());
        var node = TabsParts.Style(new Div { Role = Role.ProgressBar, Children = children },
            "command-loading", LoadingClass, Class, Rest);
        node.Attributes["aria-busy"] = "true";
        if (!string.IsNullOrEmpty(Label)) node.Attributes["aria-label"] = Label;
        if (Progress is { } progress && !double.IsNaN(progress) && !double.IsInfinity(progress))
        {
            node.Attributes["aria-valuemin"] = "0";
            node.Attributes["aria-valuemax"] = "100";
            node.Attributes["aria-valuenow"] = Math.Clamp(progress, 0, 100).ToString("G", CultureInfo.InvariantCulture);
        }
        return node;
    }
}

public sealed partial class CommandGroup : Component
{
    const string GroupClass =
        "overflow-hidden p-1 text-foreground [&_[data-slot=command-group-heading]]:px-2 " +
        "[&_[data-slot=command-group-heading]]:py-1.5 [&_[data-slot=command-group-heading]]:text-xs " +
        "[&_[data-slot=command-group-heading]]:font-medium [&_[data-slot=command-group-heading]]:text-muted-foreground";
    const string HeadingClass = "px-2 py-1.5 text-xs font-medium text-muted-foreground";

    readonly string _headingId = TabsParts.NextId("command-group-heading");

    /// <summary>Optional heading rendered above the items.</summary>
    public string? Heading { get; set; }

    /// <summary>When true, keeps the group mounted even when no child item matches the filter.</summary>
    public bool ForceMount { get; set; }

    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<CommandScope>();
        _ = Use<CommandTreeRevision>();
        string query = scope.Query.Value;
        var items = CommandTree.CollectItems(Children);
        if (!ForceMount && items.Count > 0)
        {
            bool anyVisible = false;
            foreach (var item in items)
            {
                if (!scope.Matches(item, query)) continue;
                anyVisible = true;
                break;
            }
            if (!anyVisible) return new Fragment();
        }

        var children = new NodeList();
        if (Heading is not null)
        {
            var heading = TabsParts.Style(new Div { Children = [Heading] },
                "command-group-heading", HeadingClass, null, null);
            heading.Id = _headingId;
            children.Add(heading);
        }
        children.AddRange(scope.OrderChildren(Children));

        var node = TabsParts.Style(new Div { Role = Role.Group, Children = children },
            "command-group", GroupClass, Class, Rest);
        if (Heading is not null) node.Attributes["aria-labelledby"] = _headingId;
        return node;
    }
}

public sealed partial class CommandSeparator : Component
{
    /// <summary>When true, keeps the separator rendered even while filtering.</summary>
    public bool AlwaysRender { get; set; }

    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<CommandScope>();
        _ = Use<CommandTreeRevision>();
        if (!scope.SeparatorVisible(this)) return new Fragment();
        return TabsParts.Style(new Div { Role = Role.Separator }, "command-separator", "-mx-1 h-px bg-border", Class, Rest);
    }
}

public sealed partial class CommandItem : Component
{
    const string ItemClass =
        "relative flex cursor-default items-center gap-2 rounded-sm px-2 py-1.5 text-sm outline-hidden select-none " +
        "data-[disabled=true]:pointer-events-none data-[disabled=true]:opacity-50 " +
        "data-[selected=true]:bg-accent data-[selected=true]:text-accent-foreground " +
        "[&_svg]:pointer-events-none [&_svg]:shrink-0 [&_svg:not([class*='size-'])]:size-4 " +
        "[&_svg:not([class*='text-'])]:text-muted-foreground";

    string? _fallbackId;
    CommandScope? _registeredScope;
    string? _registeredId;
    readonly Ref<Element> _itemRef = new();

    /// <summary>Filter value used instead of the visible text. Also the value committed by a combobox.</summary>
    public string? Value { get; set; }

    /// <summary>Extra words that also match the query.</summary>
    public string? Keywords { get; set; }

    /// <summary>When true, keeps this item visible even when it does not match the current filter.</summary>
    public bool ForceMount { get; set; }

    public bool Disabled { get; set; }
    public string? Id { get; set; }
    public string? Class { get; set; }
    public Action<PointerEvent>? OnSelect { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    internal int Order { get; set; }

    internal string? ResolvedId { get; set; }

    internal string FallbackId => _fallbackId ??= TabsParts.NextId("command-item");

    internal string ElementId => !string.IsNullOrEmpty(Id) ? Id! : (ResolvedId ?? FallbackId);

    internal string SelectionValue => string.IsNullOrEmpty(Value) ? CommandTree.Text(this) : Value!;

    protected override Node Build()
    {
        var scope = Use<CommandScope>();
        _ = Use<CommandTreeRevision>();
        string elementId = scope.ItemId(this);
        if (!ReferenceEquals(_registeredScope, scope) || !string.Equals(_registeredId, elementId, StringComparison.Ordinal))
        {
            if (_registeredScope is not null && _registeredId is not null)
                _registeredScope.UnregisterLiveItem(_registeredId, this);
            _registeredScope = scope;
            _registeredId = elementId;
            scope.RegisterLiveItem(elementId, this);
        }

        string query = scope.Query.Value;
        bool matches = scope.Matches(this, query);
        bool active = string.Equals(scope.ActiveId, elementId, StringComparison.Ordinal);

        UseEffect(() =>
        {
            if (active && scope.LastActiveFromKeyboard && _itemRef.Current is { } el)
                el.GetScrollContainer()?.ScrollIntoView(el);
            return null;
        }, active);

        if (!matches) return new Fragment();

        var button = TabsParts.Style(new Div
        {
            Id = elementId,
            Ref = _itemRef,
            Role = Role.Option,
            Children = Children ?? new NodeList(),
        }, "command-item", ItemClass, Class, Rest);

        button.Attributes["data-selected"] = TabsParts.Bool(active);
        button.Attributes["data-disabled"] = Disabled ? "true" : null;
        button.Attributes["data-value"] = CommandTree.FilterText(this);
        button.Attributes["aria-selected"] = TabsParts.Bool(active);
        button.Attributes["aria-disabled"] = Disabled ? "true" : null;

        button.OnPointerDown = EventComposition.Chain(button.OnPointerDown, e =>
        {
            // Keep focus in the search input: a non-focusable press target would otherwise clear it.
            if (!e.DefaultPrevented && !Disabled) e.PreventDefault();
        });
        button.OnPointerMove = EventComposition.Chain(button.OnPointerMove, e =>
        {
            if (!e.DefaultPrevented && !Disabled && e.PointerType == PointerType.Mouse
                && !active && !string.Equals(scope.Active.Peek(), elementId, StringComparison.Ordinal))
            {
                scope.SetActive(elementId, fromKeyboard: false);
            }
        });
        button.OnClick = EventComposition.Chain(button.OnClick, e =>
        {
            if (e.DefaultPrevented || Disabled) return;
            Activate(e);
        });
        return button;
    }

    protected override void OnUnmount()
    {
        if (_registeredScope is not null && _registeredId is not null)
            _registeredScope.UnregisterLiveItem(_registeredId, this);
        _registeredScope = null;
        _registeredId = null;
    }

    internal bool Activate(PointerEvent? pointer = null)
    {
        if (Disabled) return false;
        var e = pointer ?? new PointerEvent("click");
        OnSelect?.Invoke(e);
        if (!e.DefaultPrevented && TryUse<ComboboxScope>(out var combobox))
            combobox.Commit(SelectionValue, CommandTree.Text(this));
        return true;
    }
}

public sealed partial class CommandShortcut : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() =>
        TabsParts.Style(new Span { Children = Children ?? new NodeList() },
            "command-shortcut", "ml-auto text-xs tracking-widest text-muted-foreground", Class, Rest);
}
