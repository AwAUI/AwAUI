using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Controls.Primitives;
using AwAUI.Icons.Lucide;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.Tailwind;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn;

/// <summary>Tone of a toast. It maps to <c>data-variant</c> on the toast.</summary>
public enum ToastVariant { Default, Success, Info, Warning, Error, Loading }

/// <summary>Where the toaster stack is anchored in the window.</summary>
public enum ToasterPosition { TopLeft, TopCenter, TopRight, BottomLeft, BottomCenter, BottomRight }

/// <summary>Description of a toast shown by <see cref="ToastStore.Show(ToastOptions)"/>.</summary>
public sealed class ToastOptions
{
    /// <summary>Optional stable identity. When omitted the store creates one.</summary>
    public string? Id { get; set; }

    public string? Title { get; set; }

    public string? Description { get; set; }

    /// <summary>Label of the single action button. The action runs and then dismisses the toast.</summary>
    public string? ActionLabel { get; set; }

    public Action? OnAction { get; set; }

    /// <summary>Optional secondary cancel button label. Clicking it runs <see cref="OnCancel"/> and dismisses the toast.</summary>
    public string? CancelLabel { get; set; }

    public Action? OnCancel { get; set; }

    /// <summary>Optional custom content node rendered inside the toast body.</summary>
    public Node? Content { get; set; }

    /// <summary>Optional custom icon node rendered in place of the variant's default glyph.</summary>
    public Node? Icon { get; set; }

    /// <summary>Whether the user can dismiss this toast via swipe or close button. Defaults to true.</summary>
    public bool Dismissible { get; set; } = true;

    /// <summary>Overrides <see cref="Toaster.CloseButton"/> for this toast. Null inherits the toaster default.</summary>
    public bool? CloseButton { get; set; }

    /// <summary>
    /// Auto-dismiss delay in milliseconds. Null inherits <see cref="Toaster.Duration"/> (default 4000ms).
    /// Zero or negative keeps the toast until it is dismissed. A <see cref="ToastVariant.Loading"/> toast never auto-dismisses.
    /// </summary>
    public int? Duration { get; set; }

    public ToastVariant Variant { get; set; }

    /// <summary>Called once when the toast leaves the store, for any reason.</summary>
    public Action? OnDismiss { get; set; }

    /// <summary>Called when the toast dismisses automatically after <see cref="Duration"/> elapses.</summary>
    public Action? OnAutoClose { get; set; }
}

/// <summary>One immutable toast record. The store replaces its array on every change.</summary>
public sealed class ToastEntry
{
    internal ToastEntry(string id, ToastOptions options)
    {
        Id = id;
        Options = options;
    }

    public string Id { get; }

    public ToastOptions Options { get; }
}

/// <summary>
/// Observable FIFO toast queue owned by the application. Write from the UI thread (or let the root marshal the write):
/// <code>
/// var store = new ToastStore();
/// store.Show(new ToastOptions { Title = "Saved", Description = "Changes are stored.", ActionLabel = "Undo", OnAction = Undo });
/// // new Toaster { Store = store }
/// </code>
/// Reading <see cref="Toasts"/> subscribes the calling component, so a <see cref="Toaster"/> updates when toasts change.
/// </summary>
public sealed class ToastStore
{
    static long s_nextId;
    readonly State<ToastEntry[]> _entries = new(Array.Empty<ToastEntry>());
    internal event Action<ToastEntry>? EntryDismissed;

    /// <summary>Current toasts, oldest first. Reading registers a dependency on the calling component.</summary>
    public IReadOnlyList<ToastEntry> Toasts => _entries.Value;

    public int Count => _entries.Peek().Length;

    /// <summary>Adds a toast and returns its identity. A supplied id replaces the existing toast with the same id.</summary>
    public string Show(ToastOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        string id = string.IsNullOrEmpty(options.Id)
            ? "toast-" + Interlocked.Increment(ref s_nextId).ToString(CultureInfo.InvariantCulture)
            : options.Id!;
        var entry = new ToastEntry(id, options);
        var current = _entries.Peek();
        int index = Array.FindIndex(current, e => string.Equals(e.Id, id, StringComparison.Ordinal));
        if (index >= 0)
        {
            var replaced = (ToastEntry[])current.Clone();
            replaced[index] = entry;
            _entries.Value = replaced;
        }
        else
        {
            var next = new ToastEntry[current.Length + 1];
            Array.Copy(current, next, current.Length);
            next[next.Length - 1] = entry;
            _entries.Value = next;
        }
        return id;
    }

    /// <summary>Convenience overload for a title-only toast.</summary>
    public string Show(string title, string? description = null) =>
        Show(new ToastOptions { Title = title, Description = description });

    public string Success(string title, string? description = null) =>
        Show(new ToastOptions { Title = title, Description = description, Variant = ToastVariant.Success });

    public string Error(string title, string? description = null) =>
        Show(new ToastOptions { Title = title, Description = description, Variant = ToastVariant.Error });

    public string Info(string title, string? description = null) =>
        Show(new ToastOptions { Title = title, Description = description, Variant = ToastVariant.Info });

    public string Warning(string title, string? description = null) =>
        Show(new ToastOptions { Title = title, Description = description, Variant = ToastVariant.Warning });

    public string Loading(string title, string? description = null) =>
        Show(new ToastOptions { Title = title, Description = description, Variant = ToastVariant.Loading, Duration = 0 });

    /// <summary>
    /// Replaces the options of an existing toast, keeping its identity and position in the queue. Returns false when no
    /// toast with <paramref name="id"/> is present (dismissed or cleared), in which case nothing changes. A
    /// <see cref="ToastVariant.Loading"/> toast that gains a non-loading variant starts its auto-dismiss timer.
    /// </summary>
    public bool Update(string id, ToastOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrEmpty(id)) return false;
        var current = _entries.Peek();
        int index = Array.FindIndex(current, e => string.Equals(e.Id, id, StringComparison.Ordinal));
        if (index < 0) return false;
        var replaced = (ToastEntry[])current.Clone();
        replaced[index] = new ToastEntry(id, options);
        _entries.Value = replaced;
        return true;
    }

    /// <summary>
    /// Runs <paramref name="work"/> while showing a loading toast, then updates that same toast to the success or error
    /// options produced by <paramref name="success"/> / <paramref name="error"/>. The returned task yields the work's
    /// result (or rethrows its exception). If the loading toast is dismissed before the work finishes, the completion
    /// update is skipped. Loading toasts never auto-dismiss, regardless of the supplied duration.
    /// </summary>
    public async Task<T> Promise<T>(
        Task<T> work,
        ToastOptions loading,
        Func<T, ToastOptions> success,
        Func<Exception, ToastOptions> error)
    {
        if (work is null) throw new ArgumentNullException(nameof(work));
        if (loading is null) throw new ArgumentNullException(nameof(loading));
        if (success is null) throw new ArgumentNullException(nameof(success));
        if (error is null) throw new ArgumentNullException(nameof(error));

        bool dismissed = false;
        var loadingOptions = new ToastOptions
        {
            Id = loading.Id,
            Title = loading.Title,
            Description = loading.Description,
            ActionLabel = loading.ActionLabel,
            OnAction = loading.OnAction,
            CancelLabel = loading.CancelLabel,
            OnCancel = loading.OnCancel,
            Content = loading.Content,
            Icon = loading.Icon,
            Dismissible = loading.Dismissible,
            CloseButton = loading.CloseButton,
            Duration = 0,
            Variant = loading.Variant == ToastVariant.Default ? ToastVariant.Loading : loading.Variant,
            OnDismiss = () =>
            {
                dismissed = true;
                loading.OnDismiss?.Invoke();
            },
        };
        string id = Show(loadingOptions);

        T result;
        try
        {
            result = await work;
        }
        catch (Exception ex)
        {
            if (!dismissed)
            {
                var failure = error(ex);
                if (failure is not null) Update(id, failure);
            }
            throw;
        }

        if (!dismissed)
        {
            var completed = success(result);
            if (completed is not null) Update(id, completed);
        }
        return result;
    }

    /// <summary>Overload for fixed success and error options instead of factories.</summary>
    public Task<T> Promise<T>(Task<T> work, ToastOptions loading, ToastOptions success, ToastOptions error)
    {
        if (success is null) throw new ArgumentNullException(nameof(success));
        if (error is null) throw new ArgumentNullException(nameof(error));
        return Promise(work, loading, _ => success, _ => error);
    }

    /// <summary>Non-generic overload for a void <see cref="Task"/>.</summary>
    public async Task Promise(
        Task work,
        ToastOptions loading,
        Func<ToastOptions> success,
        Func<Exception, ToastOptions> error)
    {
        if (work is null) throw new ArgumentNullException(nameof(work));
        if (loading is null) throw new ArgumentNullException(nameof(loading));
        if (success is null) throw new ArgumentNullException(nameof(success));
        if (error is null) throw new ArgumentNullException(nameof(error));

        bool dismissed = false;
        var loadingOptions = new ToastOptions
        {
            Id = loading.Id,
            Title = loading.Title,
            Description = loading.Description,
            ActionLabel = loading.ActionLabel,
            OnAction = loading.OnAction,
            CancelLabel = loading.CancelLabel,
            OnCancel = loading.OnCancel,
            Content = loading.Content,
            Icon = loading.Icon,
            Dismissible = loading.Dismissible,
            CloseButton = loading.CloseButton,
            Duration = 0,
            Variant = loading.Variant == ToastVariant.Default ? ToastVariant.Loading : loading.Variant,
            OnDismiss = () =>
            {
                dismissed = true;
                loading.OnDismiss?.Invoke();
            },
        };
        string id = Show(loadingOptions);

        try
        {
            await work;
        }
        catch (Exception ex)
        {
            if (!dismissed)
            {
                var failure = error(ex);
                if (failure is not null) Update(id, failure);
            }
            throw;
        }

        if (!dismissed)
        {
            var completed = success();
            if (completed is not null) Update(id, completed);
        }
    }

    /// <summary>Non-generic overload with fixed success and error options.</summary>
    public Task Promise(Task work, ToastOptions loading, ToastOptions success, ToastOptions error)
    {
        if (success is null) throw new ArgumentNullException(nameof(success));
        if (error is null) throw new ArgumentNullException(nameof(error));
        return Promise(work, loading, () => success, _ => error);
    }

    /// <summary>Removes a toast and reports whether it was present. Runs the toast's <see cref="ToastOptions.OnDismiss"/>.</summary>
    public bool Dismiss(string id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        var current = _entries.Peek();
        int index = Array.FindIndex(current, e => string.Equals(e.Id, id, StringComparison.Ordinal));
        if (index < 0) return false;
        var next = new ToastEntry[current.Length - 1];
        if (index > 0) Array.Copy(current, 0, next, 0, index);
        if (index < current.Length - 1) Array.Copy(current, index + 1, next, index, current.Length - index - 1);
        var removed = current[index];
        _entries.Value = next;
        EntryDismissed?.Invoke(removed);
        removed.Options.OnDismiss?.Invoke();
        return true;
    }

    /// <summary>Removes every toast.</summary>
    public void Clear()
    {
        var current = _entries.Peek();
        if (current.Length == 0) return;
        _entries.Value = Array.Empty<ToastEntry>();
        foreach (var entry in current)
        {
            EntryDismissed?.Invoke(entry);
            entry.Options.OnDismiss?.Invoke();
        }
    }
}

/// <summary>
/// Viewport that renders the toasts of a <see cref="Store"/> in a polite live region. Stacks from the chosen
/// position, supports title, description, action and close button, pauses auto-dismiss while hovered, and respects
/// reduced motion. Place one at the root of the window.
/// </summary>
public sealed partial class Toaster : Component
{
    const string ViewportBase =
        "pointer-events-none fixed z-50 flex w-[356px] max-w-[calc(100vw-2rem)] flex-col gap-2 p-4";

    // 无通知时收缩为零尺寸，保留 role="status" 活动区域与 Alt+T 快捷键聚焦能力，但不覆盖右下角滚动视口（避免阻断纯滚动像素搬移快路径）。
    const string ViewportEmptyBase =
        "pointer-events-none fixed z-50 flex w-0 p-0";

    const int ExitDurationMs = 100;

    readonly State<bool> _expanded = new(false);
    readonly State<int> _exitVersion = new(0);
    readonly Ref<Element> _ownRef = new();
    readonly Dictionary<string, (ToastEntry Entry, IDisposable Timer)> _exiting = new(StringComparer.Ordinal);

    // Expansion is driven by either the pointer or keyboard focus; leaving one source must not collapse while the
    // other is still inside the region.
    bool _pointerInside;
    bool _focusInside;

    public ToastStore? Store { get; set; }
    public ToasterPosition Position { get; set; } = ToasterPosition.BottomRight;

    /// <summary>
    /// Maximum number of toasts shown while collapsed. Newer toasts are shown in front and older ones stack behind
    /// them; the region expands on hover or keyboard focus to show every toast. A non-positive value hides the
    /// collapsed stack until it expands. Defaults to 3, matching Sonner.
    /// </summary>
    public int VisibleToasts { get; set; } = 3;

    /// <summary>When true, toasts stay expanded rather than collapsing into a stack.</summary>
    public bool Expand { get; set; }

    /// <summary>Applies tinted variant colors to success, info, warning, and error toasts (Sonner <c>richColors</c>).</summary>
    public bool RichColors { get; set; }

    /// <summary>Global default close button visibility for toasts that do not override it.</summary>
    public bool CloseButton { get; set; }

    /// <summary>Optional global default auto-dismiss duration in milliseconds.</summary>
    public int? Duration { get; set; }

    /// <summary>
    /// Keyboard shortcut that focuses the toast region (making its actions reachable). Defaults to <c>Alt+T</c>,
    /// matching Sonner; an empty value disables it. See also <see cref="HotkeyEnabled"/>.
    /// </summary>
    public string? Hotkey { get; set; } = "Alt+T";

    /// <summary>Whether <see cref="Hotkey"/> is active. Defaults to true.</summary>
    public bool HotkeyEnabled { get; set; } = true;

    public string? Id { get; set; }
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var store = Store ?? throw new InvalidOperationException(
            "Toaster.Store must reference the ToastStore owned by the application.");
        var toasts = store.Toasts;
        _ = _exitVersion.Value;
        bool expanded = Expand || _expanded.Value;
        bool paused = _pointerInside || _focusInside;

        if (_exiting.Count > 0)
        {
            foreach (var entry in toasts)
            {
                if (_exiting.Remove(entry.Id, out var activeExit))
                    activeExit.Timer.Dispose();
            }
        }

        UseEffect(() =>
        {
            void HandleDismissed(ToastEntry entry)
            {
                bool reducedMotion = Root?.Pipeline is RenderPipeline pipeline
                    && pipeline.StyleEngine.Environment.Media.PrefersReducedMotion;
                var clock = reducedMotion ? null : Root?.Clock;
                if (clock is null) return;
                if (_exiting.Remove(entry.Id, out var existing)) existing.Timer.Dispose();
                string removedId = entry.Id;
                var timer = clock.Schedule(TimeSpan.FromMilliseconds(ExitDurationMs), () =>
                {
                    if (_exiting.Remove(removedId))
                        _exitVersion.Value = _exitVersion.Peek() + 1;
                });
                _exiting[removedId] = (entry, timer);
                _exitVersion.Value = _exitVersion.Peek() + 1;
            }

            store.EntryDismissed += HandleDismissed;
            return () => store.EntryDismissed -= HandleDismissed;
        }, store);

        int count = toasts.Count;
        int first = 0;
        if (!expanded && VisibleToasts > 0 && count > VisibleToasts)
            first = count - VisibleToasts;

        // Sonner renders the newest toast first; for bottom anchors the list is column-reverse so the newest toast
        // sits closest to the screen edge while older toasts peek out behind it.
        var items = new NodeList();
        int index = 0;
        for (int i = count - 1; i >= first; i--, index++)
        {
            var entry = toasts[i];
            items.Add(new ToastRow
            {
                Key = entry.Id,
                Entry = entry,
                Store = store,
                Position = Position,
                Index = index,
                Expanded = expanded,
                Paused = paused,
                RichColors = RichColors,
                DefaultCloseButton = CloseButton,
                DefaultDuration = Duration,
                Exiting = false,
            });
        }

        foreach (var pair in _exiting)
        {
            items.Add(new ToastRow
            {
                Key = pair.Key,
                Entry = pair.Value.Entry,
                Store = store,
                Position = Position,
                Index = index++,
                Expanded = expanded,
                Paused = true,
                RichColors = RichColors,
                DefaultCloseButton = CloseButton,
                DefaultDuration = Duration,
                Exiting = true,
            });
        }

        string listClass = "relative flex w-full flex-col gap-2" +
            (ToastRow.IsBottom(Position) ? " flex-col-reverse" : "");

        string viewportBase = items.Count > 0 ? ViewportBase : ViewportEmptyBase;
        var attributes = DialogAttributes.ForPart("sonner-toaster", Rest, Class, viewportBase + " " + PositionClass(Position));
        attributes["role"] = Role.Status;
        attributes["aria-live"] = "polite";
        attributes["aria-atomic"] = "false";
        attributes["aria-relevant"] = "additions text";
        attributes["aria-label"] = attributes["aria-label"] ?? "Notifications alt+T";
        attributes["data-position"] = PositionName(Position);
        attributes["data-expanded"] = expanded ? "true" : "false";

        var regionRef = Ref ?? _ownRef;
        UseEffect(() =>
        {
            if (Root is not { } root) return null;
            var branch = DismissableLayer.AddBranch(root, target => regionRef.Current?.IsInclusiveAncestorOf(target) == true);
            return () => branch.Dispose();
        }, Root, regionRef);

        var viewport = new Div
        {
            Id = Id,
            Ref = regionRef,
            TabIndex = -1,
            Children = [new Div { Role = Role.List, Class = listClass, Children = items }],
        };
        viewport.MergeAttributes(attributes);

        viewport.OnPointerEnter = e =>
        {
            if (e.PointerType != AwAUI.Platform.PointerType.Touch) SetPointerInside(true);
        };
        viewport.OnPointerLeave = e =>
        {
            if (e.PointerType != AwAUI.Platform.PointerType.Touch) SetPointerInside(false);
        };
        viewport.OnFocusIn = _ => SetFocusInside(true);
        viewport.OnFocusOut = e =>
        {
            var region = e.CurrentTarget;
            var next = e.RelatedTarget;
            SetFocusInside(next is not null && region is not null && region.IsInclusiveAncestorOf(next));
        };

        UseEffect(() =>
        {
            if (!HotkeyEnabled || string.IsNullOrWhiteSpace(Hotkey)) return null;
            if (!KeyGesture.TryParse(Hotkey, out var gesture)) return null;
            if (Root?.Input is not { } input) return null;

            void Handler(KeyEvent e)
            {
                if (e.DefaultPrevented || e.IsPropagationStopped) return;
                if (!gesture.Matches(e)) return;
                e.PreventDefault();
                if ((Ref ?? _ownRef).Current is { } region)
                    Root?.FocusManager.Focus(region, FocusOrigin.Keyboard);
            }

            input.PreviewKeyDown += Handler;
            return () => input.PreviewKeyDown -= Handler;
        }, Hotkey, HotkeyEnabled, Ref);

        return viewport;
    }

    protected override void OnUnmount()
    {
        foreach (var pair in _exiting) pair.Value.Timer.Dispose();
        _exiting.Clear();
    }

    void SetPointerInside(bool inside)
    {
        _pointerInside = inside;
        SyncExpanded();
    }

    void SetFocusInside(bool inside)
    {
        _focusInside = inside;
        SyncExpanded();
    }

    void SyncExpanded() => _expanded.Value = _pointerInside || _focusInside;

    static string PositionClass(ToasterPosition position) => position switch
    {
        ToasterPosition.TopLeft => "top-0 left-0 items-start",
        ToasterPosition.TopCenter => "top-0 left-1/2 -translate-x-1/2 items-center",
        ToasterPosition.TopRight => "top-0 right-0 items-end",
        ToasterPosition.BottomLeft => "bottom-0 left-0 items-start flex-col-reverse",
        ToasterPosition.BottomCenter => "bottom-0 left-1/2 -translate-x-1/2 items-center flex-col-reverse",
        _ => "bottom-0 right-0 items-end flex-col-reverse",
    };

    static string PositionName(ToasterPosition position) => position switch
    {
        ToasterPosition.TopLeft => "top-left",
        ToasterPosition.TopCenter => "top-center",
        ToasterPosition.TopRight => "top-right",
        ToasterPosition.BottomLeft => "bottom-left",
        ToasterPosition.BottomCenter => "bottom-center",
        _ => "bottom-right",
    };
}

/// <summary>One toast row. Owns its auto-dismiss timer so pause and resume stay local and deterministic.</summary>
internal sealed partial class ToastRow : Component
{
    const string ToastBase =
        "group pointer-events-auto relative flex w-full items-start gap-3 overflow-hidden rounded-md border bg-popover py-4 ps-4 " +
        "text-popover-foreground shadow-lg transition-[transform,opacity] duration-200 ease-out motion-reduce:animate-none! motion-reduce:transition-none " +
        "data-[variant=error]:border-destructive/50";

    const string RichColorsClasses =
        "data-[variant=success]:bg-emerald-50 data-[variant=success]:text-emerald-950 data-[variant=success]:border-emerald-200 " +
        "dark:data-[variant=success]:bg-emerald-950 dark:data-[variant=success]:text-emerald-50 dark:data-[variant=success]:border-emerald-800 " +
        "data-[variant=info]:bg-sky-50 data-[variant=info]:text-sky-950 data-[variant=info]:border-sky-200 " +
        "dark:data-[variant=info]:bg-sky-950 dark:data-[variant=info]:text-sky-50 dark:data-[variant=info]:border-sky-800 " +
        "data-[variant=warning]:bg-amber-50 data-[variant=warning]:text-amber-950 data-[variant=warning]:border-amber-200 " +
        "dark:data-[variant=warning]:bg-amber-950 dark:data-[variant=warning]:text-amber-50 dark:data-[variant=warning]:border-amber-800 " +
        "data-[variant=error]:bg-destructive/10 data-[variant=error]:text-destructive data-[variant=error]:border-destructive/40";

    readonly State<bool> _swiping = new(false);

    ToastStore _store = null!;
    ToastEntry _entry = null!;
    PointerDragSession<TimeSpan> _drag;
    Element? _swipeHost;
    float _liveSwipeX;

    IDisposable? _timer;
    int _version;
    bool _paused;
    bool _rowHover;
    int _effectiveDuration;
    int _remainingMs;
    TimeSpan _startedAt;

    public ToastEntry Entry { get; set; } = null!;
    public ToastStore Store { get; set; } = null!;
    public ToasterPosition Position { get; set; }

    /// <summary>0 is the newest toast (front of the stack).</summary>
    public int Index { get; set; }

    /// <summary>Whether the region is expanded; collapsed non-front toasts overlap behind the front one.</summary>
    public bool Expanded { get; set; }

    /// <summary>Whether the containing toaster region is hovered or focused, pausing all stacked toast timers.</summary>
    public bool Paused { get; set; }

    public bool RichColors { get; set; }
    public bool DefaultCloseButton { get; set; }
    public int? DefaultDuration { get; set; }
    public bool Exiting { get; set; }

    internal static bool IsBottom(ToasterPosition position) =>
        position is ToasterPosition.BottomLeft or ToasterPosition.BottomCenter or ToasterPosition.BottomRight;

    protected override Node Build()
    {
        _store = Store;
        _entry = Entry;
        var options = Entry.Options;
        bool showClose = options.Dismissible && (options.CloseButton ?? DefaultCloseButton);
        int effectiveDuration = options.Duration ?? DefaultDuration ?? 4000;
        _effectiveDuration = effectiveDuration;
        bool swiping = _swiping.Value;

        string classes = TailwindMerge.Cn(
            ToastBase,
            RichColors ? RichColorsClasses : null,
            swiping ? "transition-none" : null,
            showClose ? "pe-10" : "pe-4");
        var root = new Div { Class = classes, Style = StackStyle(_liveSwipeX) };
        root.Attributes["data-slot"] = "sonner-toast";
        root.Attributes["data-variant"] = VariantName(options.Variant);
        root.Attributes["data-state"] = Exiting ? "closed" : "open";
        root.Attributes["data-position"] = PositionName(Position);
        root.Attributes["data-index"] = Index.ToString(CultureInfo.InvariantCulture);
        root.Attributes["data-front"] = Index == 0 ? "true" : "false";
        root.Attributes["data-expanded"] = Expanded ? "true" : "false";
        if (swiping) root.Attributes["data-swiping"] = "true";
        if (options.Variant == ToastVariant.Error)
        {
            root.Role = Role.Alert;
            root.Attributes["aria-live"] = "assertive";
        }
        else
        {
            root.Role = Role.ListItem;
        }

        if (options.Icon is not null)
        {
            var iconWrap = new Span { Class = "mt-0.5 inline-flex size-4 shrink-0 items-center justify-center", Children = [options.Icon] };
            iconWrap.Attributes["data-slot"] = "sonner-icon";
            root.Children.Add(iconWrap);
        }
        else if (IconFor(options.Variant) is { } icon)
        {
            root.Children.Add(SelectParts.Glyph(icon,
                "sonner-icon",
                "mt-0.5 size-4 shrink-0" + (options.Variant == ToastVariant.Loading
                    ? " animate-spin motion-reduce:animate-none!"
                    : options.Variant == ToastVariant.Error ? " text-destructive" : " text-muted-foreground")));
        }

        var content = new Div { Class = "flex min-w-0 flex-1 flex-col gap-1" };
        if (!string.IsNullOrEmpty(options.Title))
        {
            var title = new UIText(options.Title) { Class = "text-sm font-semibold leading-none" };
            title.Attributes["data-title"] = "";
            content.Children.Add(title);
        }
        if (!string.IsNullOrEmpty(options.Description))
        {
            var description = new UIText(options.Description) { Class = "text-sm text-muted-foreground" };
            description.Attributes["data-description"] = "";
            content.Children.Add(description);
        }
        if (options.Content is not null)
            content.Children.Add(options.Content);
        root.Children.Add(content);

        if (!string.IsNullOrEmpty(options.CancelLabel))
        {
            var cancel = new UIButton
            {
                Role = Role.Button,
                Children = [new UIText(options.CancelLabel!)],
                Class = "inline-flex h-8 shrink-0 items-center justify-center rounded-md bg-muted px-3 text-sm font-medium text-muted-foreground " +
                    "transition-colors hover:bg-muted/80 focus-visible:outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50",
            };
            cancel.Attributes["data-slot"] = "sonner-cancel";
            cancel.Attributes["type"] = "button";
            cancel.OnClick = e =>
            {
                if (e.DefaultPrevented) return;
                options.OnCancel?.Invoke();
                Dismiss();
            };
            root.Children.Add(cancel);
        }

        if (!string.IsNullOrEmpty(options.ActionLabel))
        {
            var action = new UIButton
            {
                Role = Role.Button,
                Children = [new UIText(options.ActionLabel!)],
                Class = "inline-flex h-8 shrink-0 items-center justify-center rounded-md border bg-transparent px-3 text-sm font-medium " +
                    "transition-colors hover:bg-accent hover:text-accent-foreground focus-visible:outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50",
            };
            action.Attributes["data-slot"] = "sonner-action";
            action.Attributes["type"] = "button";
            action.OnClick = e =>
            {
                if (e.DefaultPrevented) return;
                options.OnAction?.Invoke();
                Dismiss();
            };
            root.Children.Add(action);
        }

        if (showClose)
        {
            var close = new UIButton
            {
                Role = Role.Button,
                Class = "absolute top-2 end-2 inline-flex size-6 items-center justify-center rounded-md opacity-70 " +
                    "transition-opacity hover:opacity-100 focus-visible:outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50",
                Children = [SelectParts.Glyph(LucideIcons.X, "sonner-close-icon", "size-3.5")],
            };
            close.Attributes["data-slot"] = "sonner-close";
            close.Attributes["type"] = "button";
            close.AriaLabel = "Close toast";
            close.OnClick = e =>
            {
                if (!e.DefaultPrevented) Dismiss();
            };
            root.Children.Add(close);
        }

        root.OnPointerEnter = e =>
        {
            if (e.PointerType != AwAUI.Platform.PointerType.Touch)
            {
                _rowHover = true;
                SyncPauseState();
            }
        };
        root.OnPointerLeave = e =>
        {
            if (e.PointerType != AwAUI.Platform.PointerType.Touch)
            {
                _rowHover = false;
                SyncPauseState();
            }
        };
        root.OnPointerDown = HandleSwipeDown;
        root.OnPointerMove = HandleSwipeMove;
        root.OnPointerUp = HandleSwipeUp;
        root.OnPointerCancel = HandleSwipeCancel;

        UseEffect(() =>
        {
            _remainingMs = effectiveDuration;
            _paused = Paused || _rowHover || Exiting;
            if (!Exiting) StartTimer();
            return CancelTimer;
        }, Entry.Id, Entry, effectiveDuration, Exiting);

        UseEffect(() =>
        {
            SyncPauseState();
            return null;
        }, Paused, Exiting);
        return root;
    }

    protected override void OnUnmount()
    {
        CancelTimer();
        _swipeHost?.SetStyleOverride("transform", null);
        _swipeHost = null;
        _drag.End();
    }

    void SyncPauseState()
    {
        bool shouldPause = Exiting || Paused || _rowHover || _swiping.Peek();
        if (shouldPause) Pause();
        else Resume();
    }

    void HandleSwipeDown(PointerEvent e)
    {
        if (Exiting || !_entry.Options.Dismissible || e.DefaultPrevented || e.Button != PointerButtons.Left) return;
        if (e.CurrentTarget is not Element host) return;
        for (var target = e.Target; target is not null && !ReferenceEquals(target, host); target = target.Parent)
            if (target.IsFocusable) return;
        _drag.Begin(host, e, e.Timestamp);
        _swipeHost = host;
        _liveSwipeX = 0f;
        _swiping.Value = true;
        SyncPauseState();
    }

    void HandleSwipeMove(PointerEvent e)
    {
        if (!_drag.IsActiveFor(e) || !_swiping.Peek()) return;
        float dx = e.Position.X - _drag.StartPosition.X;
        if (Position is ToasterPosition.TopRight or ToasterPosition.BottomRight)
            dx = Math.Max(0f, dx);
        else if (Position is ToasterPosition.TopLeft or ToasterPosition.BottomLeft)
            dx = Math.Min(0f, dx);
        _liveSwipeX = dx;
        if (_swipeHost is { } host)
        {
            if (dx == 0f) host.SetStyleOverride("transform", null);
            else if (!Expanded && Index > 0)
            {
                int offset = (IsBottom(Position) ? -1 : 1) * Index * 14;
                double scale = Math.Max(0.75, 1 - Index * 0.05);
                host.SetStyleOverride("transform", "translate3d(" + dx.ToString("0.###", CultureInfo.InvariantCulture) + "px, "
                    + offset.ToString(CultureInfo.InvariantCulture) + "px, 0) scale(" + scale.ToString("0.###", CultureInfo.InvariantCulture) + ")");
            }
            else
            {
                host.SetStyleOverride("transform", "translate3d(" + dx.ToString("0.###", CultureInfo.InvariantCulture) + "px, 0, 0)");
            }
        }
    }

    void HandleSwipeUp(PointerEvent e)
    {
        if (!_drag.EndIfMatches(e, out var startTime)) return;
        float dx = _liveSwipeX;
        _swipeHost?.SetStyleOverride("transform", null);
        _swipeHost = null;
        _swiping.Value = false;
        double elapsedMs = Math.Max(1d, (e.Timestamp - startTime).TotalMilliseconds);
        float absDx = Math.Abs(dx);
        if (absDx >= 48f || absDx / elapsedMs > 0.5f)
        {
            Dismiss();
        }
        else
        {
            _liveSwipeX = 0f;
            SyncPauseState();
        }
    }

    void HandleSwipeCancel(PointerEvent e)
    {
        if (!_drag.EndIfMatches(e)) return;
        _swipeHost?.SetStyleOverride("transform", null);
        _swipeHost = null;
        _swiping.Value = false;
        _liveSwipeX = 0f;
        SyncPauseState();
    }

    /// <summary>
    /// Stacking offsets, exposed as custom properties for styling, plus the literal transform that makes collapsed
    /// toasts overlap. Non-front toasts sit behind the front toast, peeking out by 14px each and scaling down slightly.
    /// </summary>
    string StackStyle(float swipeX)
    {
        int z = 200 - Index;
        var style = new StringBuilder();
        style.Append("--index:").Append(Index.ToString(CultureInfo.InvariantCulture));
        style.Append(";--toasts-before:").Append(Index.ToString(CultureInfo.InvariantCulture));
        style.Append(";--z-index:").Append(z.ToString(CultureInfo.InvariantCulture));
        style.Append(";--offset:").Append((Index * 14).ToString(CultureInfo.InvariantCulture)).Append("px;");
        style.Append("position:").Append(!Expanded && Index > 0 ? "absolute" : "relative").Append(';');
        style.Append("z-index:").Append(z.ToString(CultureInfo.InvariantCulture)).Append(';');
        if (!Expanded && Index > 0)
        {
            bool bottom = IsBottom(Position);
            int offset = (bottom ? -1 : 1) * Index * 14;
            double scale = Math.Max(0.75, 1 - Index * 0.05);
            style.Append("left:0;right:0;")
                .Append(bottom ? "bottom:0;" : "top:0;");
            if (swipeX == 0f)
                style.Append("transform:translateY(").Append(offset.ToString(CultureInfo.InvariantCulture))
                    .Append("px) scale(").Append(scale.ToString("0.###", CultureInfo.InvariantCulture)).Append(");");
            else
                style.Append("transform:translate3d(").Append(swipeX.ToString("0.###", CultureInfo.InvariantCulture))
                    .Append("px, ").Append(offset.ToString(CultureInfo.InvariantCulture))
                    .Append("px, 0) scale(").Append(scale.ToString("0.###", CultureInfo.InvariantCulture)).Append(");");
            style.Append("transform-origin:").Append(bottom ? "bottom center;" : "top center;");
        }
        else if (swipeX != 0f)
        {
            float exitX = swipeX >= 0f ? Math.Max(swipeX + 120f, 180f) : Math.Min(swipeX - 120f, -180f);
            style.Append("--aw-toast-exit-x:").Append(exitX.ToString("0.###", CultureInfo.InvariantCulture)).Append("px;")
                .Append("--aw-toast-exit-y:0px;")
                .Append("transform:translate3d(").Append(swipeX.ToString("0.###", CultureInfo.InvariantCulture)).Append("px, 0, 0);");
        }
        return style.ToString();
    }

    static SvgDocument? IconFor(ToastVariant variant) => variant switch
    {
        ToastVariant.Success => LucideIcons.CircleCheck,
        ToastVariant.Error => LucideIcons.OctagonX,
        ToastVariant.Info => LucideIcons.Info,
        ToastVariant.Warning => LucideIcons.TriangleAlert,
        ToastVariant.Loading => LucideIcons.LoaderCircle,
        _ => null,
    };

    static string VariantName(ToastVariant variant) => variant switch
    {
        ToastVariant.Success => "success",
        ToastVariant.Info => "info",
        ToastVariant.Warning => "warning",
        ToastVariant.Error => "error",
        ToastVariant.Loading => "loading",
        _ => "default",
    };

    static string PositionName(ToasterPosition position) => position switch
    {
        ToasterPosition.TopLeft => "top-left",
        ToasterPosition.TopCenter => "top-center",
        ToasterPosition.TopRight => "top-right",
        ToasterPosition.BottomLeft => "bottom-left",
        ToasterPosition.BottomCenter => "bottom-center",
        _ => "bottom-right",
    };

    void Dismiss() => _store.Dismiss(_entry.Id);

    void StartTimer()
    {
        CancelTimer();
        // Sonner keeps loading toasts open until they are dismissed or replaced by an updated toast.
        if (_entry.Options.Variant == ToastVariant.Loading) return;
        if (_remainingMs <= 0)
        {
            if (!_paused && _effectiveDuration > 0) Dismiss();
            return;
        }
        if (_paused) return;
        if (Root?.Clock is not { } clock) return;
        _startedAt = clock.Now;
        int version = _version;
        _timer = clock.Schedule(TimeSpan.FromMilliseconds(_remainingMs), () =>
        {
            if (version != _version) return;
            _timer = null;
            _entry.Options.OnAutoClose?.Invoke();
            Dismiss();
        });
    }

    void CancelTimer()
    {
        _version++;
        _timer?.Dispose();
        _timer = null;
    }

    void Pause()
    {
        if (_paused) return;
        _paused = true;
        if (_timer is null) return;
        if (Root?.Clock is { } clock)
        {
            double elapsed = (clock.Now - _startedAt).TotalMilliseconds;
            _remainingMs = Math.Max(0, _remainingMs - (int)Math.Round(elapsed));
        }
        CancelTimer();
    }

    void Resume()
    {
        if (!_paused) return;
        _paused = false;
        StartTimer();
    }
}
