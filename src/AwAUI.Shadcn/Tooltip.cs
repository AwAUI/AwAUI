using System;
using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.UI;
using PopoverPrimitive = AwAUI.Controls.Primitives.Popover;
using UIButton = AwAUI.UI.Button;

namespace AwAUI.Shadcn;

/// <summary>Sets default hover delays and skip-delay warm window for descendant tooltips, in milliseconds.</summary>
public sealed partial class TooltipProvider : Component
{
    readonly SkipDelayState _skipDelay = new();

    public int DelayDuration { get; set; }
    public int CloseDelayDuration { get; set; } = 150;

    /// <summary>
    /// Time in milliseconds after one tooltip closes during which another tooltip opens without waiting for
    /// <see cref="DelayDuration"/>. Defaults to 300ms, matching Radix / shadcn.
    /// </summary>
    public int SkipDelayDuration { get; set; } = 300;

    /// <summary>When true, hovering the tooltip content does not keep it open.</summary>
    public bool DisableHoverableContent { get; set; }

    public NodeList? Children { get; set; }

    internal sealed class SkipDelayState
    {
        TimeSpan? _closedAt;
        TooltipInteraction? _activeInteraction;
        OpenableShared? _activeShared;

        internal void NoteOpened(TooltipInteraction interaction, OpenableShared shared)
        {
            if (_activeInteraction is not null && !ReferenceEquals(_activeInteraction, interaction))
            {
                var prevInteraction = _activeInteraction;
                var prevShared = _activeShared;
                _activeInteraction = interaction;
                _activeShared = shared;
                if (prevShared is not null) prevInteraction.Dismiss(prevShared);
                return;
            }
            _activeInteraction = interaction;
            _activeShared = shared;
        }

        internal void NoteClosed(UIClock? clock, TooltipInteraction? interaction = null)
        {
            if (clock is not null) _closedAt = clock.Now;
            if (interaction is not null && ReferenceEquals(_activeInteraction, interaction))
            {
                _activeInteraction = null;
                _activeShared = null;
            }
        }

        internal void Release(TooltipInteraction interaction)
        {
            if (ReferenceEquals(_activeInteraction, interaction))
            {
                _activeInteraction = null;
                _activeShared = null;
            }
        }

        internal bool ShouldSkipDelay(UIClock? clock, int skipDelayMs) =>
            clock is not null && skipDelayMs > 0 && (_activeShared is { IsOpen: true }
                || _closedAt is { } at && (clock.Now - at).TotalMilliseconds <= skipDelayMs);
    }

    internal readonly struct Delays(int open, int close, int skipDelay, bool disableHoverableContent, SkipDelayState skipState)
    {
        internal int Open { get; } = open;
        internal int Close { get; } = close;
        internal int SkipDelay { get; } = skipDelay;
        internal bool DisableHoverableContent { get; } = disableHoverableContent;
        internal SkipDelayState SkipState { get; } = skipState;
    }

    protected override Node Build() => Provide(
        new Delays(DelayDuration, CloseDelayDuration, SkipDelayDuration, DisableHoverableContent, _skipDelay),
        new Fragment(Children ?? new NodeList()));
}

/// <summary>Shows a description on pointer hover or keyboard focus without moving focus.</summary>
public sealed partial class Tooltip : Component
{
    readonly TooltipInteraction _interaction = new();
    readonly TriggerSlot _trigger = new();

    internal sealed class TriggerSlot
    {
        internal Component? Component;

        internal Element? Element
        {
            get
            {
                if (Component is not { IsMounted: true } c) return null;
                foreach (var e in c.GetRootElements())
                    if (!e.IsTextNode) return e;
                return null;
            }
        }
    }

    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; }
    public Action<bool>? OnOpenChange { get; set; }
    public Action<bool>? OpenChanged { get; set; }
    public int? DelayDuration { get; set; }
    public int? CloseDelayDuration { get; set; }
    public bool? DisableHoverableContent { get; set; }
    public NodeList? Children { get; set; }

    internal readonly struct Scope(TooltipInteraction interaction, int openDelay, int closeDelay, int skipDelay,
        bool disableHoverableContent, TooltipProvider.SkipDelayState? skipState, TriggerSlot trigger)
    {
        internal TooltipInteraction Interaction { get; } = interaction;
        internal int OpenDelay { get; } = openDelay;
        internal int CloseDelay { get; } = closeDelay;
        internal int SkipDelay { get; } = skipDelay;
        internal bool DisableHoverableContent { get; } = disableHoverableContent;
        internal TooltipProvider.SkipDelayState? SkipState { get; } = skipState;
        internal TriggerSlot Trigger { get; } = trigger;
    }

    protected override Node Build()
    {
        bool hasProvider = TryUse<TooltipProvider.Delays>(out var delays);
        int openDelay = DelayDuration ?? (hasProvider ? delays.Open : 0);
        int closeDelay = CloseDelayDuration ?? (hasProvider ? delays.Close : 150);
        int skipDelay = hasProvider ? delays.SkipDelay : 0;
        bool disableHoverable = DisableHoverableContent ?? (hasProvider && delays.DisableHoverableContent);
        var skipState = hasProvider ? delays.SkipState : null;
        return Provide(new Scope(_interaction, openDelay, closeDelay, skipDelay, disableHoverable, skipState, _trigger),
            new PopoverPrimitive.Root
            {
                Open = Open,
                DefaultOpen = DefaultOpen,
                OnOpenChange = OpenChanged + OnOpenChange,
                Children = Children,
            });
    }

    protected override void OnUnmount() => _interaction.Reset();
}

public sealed partial class TooltipTrigger : Component
{
    TooltipInteraction? _interaction;
    Tooltip.TriggerSlot? _triggerSlot;

    public bool AsChild { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<Tooltip.Scope>();
        var context = Use<PopoverPrimitive.Context>();
        var interaction = _interaction = scope.Interaction;
        _triggerSlot = scope.Trigger;
        scope.Trigger.Component = this;
        var shared = context.Shared;
        var button = new UIButton { Children = Children ?? new NodeList() };
        button.MergeAttributes(DialogAttributes.ForPart("tooltip-trigger", Rest, Class));
        button.Attributes["data-state"] = interaction.StateName(context.Open);
        if (context.Open)
        {
            var description = button.Attributes["aria-describedby"];
            button.Attributes["aria-describedby"] = string.IsNullOrWhiteSpace(description)
                ? shared.ContentId : description + " " + shared.ContentId;
        }

        button.OnPointerEnter = EventComposition.Chain(button.OnPointerEnter, e =>
        {
            if (!e.DefaultPrevented && e.PointerType != PointerType.Touch && e.Buttons == PointerButtons.None
                && e.CurrentTarget is { IsDisabled: false })
            {
                int effectiveOpenDelay = scope.SkipState?.ShouldSkipDelay(Root?.Clock, scope.SkipDelay) == true ? 0 : scope.OpenDelay;
                interaction.SetHover(shared, Root?.Clock, true, false, effectiveOpenDelay, scope.CloseDelay, scope.SkipState);
            }
        });
        button.OnPointerLeave = EventComposition.Chain(button.OnPointerLeave, e =>
        {
            if (e.PointerType != PointerType.Touch)
                interaction.SetHover(shared, Root?.Clock, false, false, scope.OpenDelay, scope.CloseDelay, scope.SkipState);
        });
        button.OnFocusIn = EventComposition.Chain(button.OnFocusIn, e =>
        {
            if (!e.DefaultPrevented && e.Origin != FocusOrigin.Pointer)
                interaction.SetFocus(shared, true, Root?.Clock, scope.SkipState);
        });
        button.OnFocusOut = EventComposition.Chain(button.OnFocusOut, e =>
        {
            if (e.CurrentTarget?.IsInclusiveAncestorOf(e.RelatedTarget) != true)
                interaction.SetFocus(shared, false, Root?.Clock, scope.SkipState);
        });
        button.OnPointerDown = EventComposition.Chain(button.OnPointerDown, e =>
        {
            // The mounted dismissable layer handles pointer presses while open.
            if (!e.DefaultPrevented && !shared.IsOpen) interaction.Reset();
        });
        button.OnClick = EventComposition.Chain(button.OnClick, e =>
        {
            if (!e.DefaultPrevented && e.PointerId == -1) interaction.Dismiss(shared, Root?.Clock, scope.SkipState);
        });

        Node anchor = AsChild ? Slot.Merge(button, Slot.SingleChild(Children)) : button;
        return new PopoverPrimitive.Anchor { AsChild = true, Children = [anchor] };
    }

    protected override void OnUnmount()
    {
        if (_triggerSlot is { } slot && ReferenceEquals(slot.Component, this)) slot.Component = null;
        _triggerSlot = null;
        _interaction?.Reset();
    }
}

public sealed partial class TooltipContent : Component
{
    const string ContentClass = "relative z-50 w-fit rounded-md bg-foreground px-3 py-1.5 text-xs text-balance text-background " + PopupMotion.Classes;
    const string ArrowClass = "pointer-events-none z-50 size-2.5 rotate-45 rounded-[2px] bg-foreground fill-foreground";

    public Side Side { get; set; } = Side.Top;
    public float SideOffset { get; set; }
    public PopperAlign Align { get; set; } = PopperAlign.Center;
    public float AlignOffset { get; set; }
    public bool AvoidCollisions { get; set; } = true;
    public float CollisionPadding { get; set; }
    public float ArrowPadding { get; set; }
    public PopperSticky Sticky { get; set; } = PopperSticky.Partial;
    public bool HideWhenDetached { get; set; }
    public bool ShowArrow { get; set; } = true;
    public int ZOrder { get; set; }
    public Action<DismissableLayerEvent<Element>>? OnEscapeKeyDown { get; set; }
    public Action<DismissableLayerEvent<Element>>? OnPointerDownOutside { get; set; }
    public Action<DismissableLayerEvent<Element>>? OnFocusOutside { get; set; }
    public Action<DismissableLayerEvent<Element>>? OnInteractOutside { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var scope = Use<Tooltip.Scope>();
        var context = Use<PopoverPrimitive.Context>();
        var interaction = scope.Interaction;
        var shared = context.Shared;
        TryUse<DirectionScope>(out var dirScope);
        var attributes = DialogAttributes.ForPart("tooltip-content", Rest, Class, ContentClass);
        DirectionProvider.ApplyInheritedDirection(dirScope, attributes, scope.Trigger.Element ?? shared.TriggerElement);
        attributes["data-state"] = interaction.StateName(context.Open);
        if (!context.Open) attributes["aria-hidden"] = "true";
        attributes["onpointerenter"] = ComposePointer(attributes["onpointerenter"], e =>
        {
            if (!e.DefaultPrevented && !scope.DisableHoverableContent && shared.IsOpen && e.PointerType != PointerType.Touch)
                interaction.SetHover(shared, Root?.Clock, true, true, scope.OpenDelay, scope.CloseDelay, scope.SkipState);
        });
        attributes["onpointerleave"] = ComposePointer(attributes["onpointerleave"], e =>
        {
            if (!scope.DisableHoverableContent && e.PointerType != PointerType.Touch)
                interaction.SetHover(shared, Root?.Clock, false, true, scope.OpenDelay, scope.CloseDelay, scope.SkipState);
        });

        var children = Children;
        if (ShowArrow)
        {
            // A square position box keeps the diamond centered after Popper flips sides.
            children = new NodeList(Children)
            {
                new PopperArrow
                {
                    Width = 10,
                    Height = 10,
                    Class = "pointer-events-none group/tooltip-arrow",
                    Children =
                    [
                        new Div
                        {
                            Class = ArrowClass + " absolute group-data-[side=bottom]/tooltip-arrow:top-[5px] group-data-[side=top]/tooltip-arrow:bottom-[5px] group-data-[side=right]/tooltip-arrow:left-[5px] group-data-[side=left]/tooltip-arrow:right-[5px]",
                        },
                    ],
                },
            };
        }

        // A tooltip shares Popover's overlay and positioning, without the dialog autofocus scope.
        return new PopoverPrimitive.Portal
        {
            ZOrder = ZOrder,
            Children =
            [
                new DismissableLayer
                {
                    Active = context.Open,
                    OnEscapeKeyDown = context.Open ? OnEscapeKeyDown : null,
                    OnPointerDownOutside = context.Open ? OnPointerDownOutside : null,
                    // The trigger's focus handlers own closing, so the layer never closes on focus alone.
                    OnFocusOutside = e =>
                    {
                        OnFocusOutside?.Invoke(e);
                        e.PreventDefault();
                    },
                    OnInteractOutside = OnInteractOutside,
                    OnDismiss = context.Open ? _ => interaction.Dismiss(shared, Root?.Clock, scope.SkipState) : null,
                    Children =
                    [
                        new PopperContent
                        {
                            Id = shared.ContentId,
                            Role = Role.Tooltip,
                            Side = Side,
                            SideOffset = SideOffset,
                            Align = Align,
                            AlignOffset = AlignOffset,
                            AvoidCollisions = AvoidCollisions,
                            CollisionPadding = CollisionPadding,
                            ArrowPadding = ArrowPadding,
                            Sticky = Sticky,
                            HideWhenDetached = HideWhenDetached,
                            Attributes = attributes,
                            Children = children,
                        },
                    ],
                },
            ],
        };
    }

    static Action<PointerEvent> ComposePointer(object? handler, Action<PointerEvent> own) => handler switch
    {
        Action<PointerEvent> typed => e => { typed(e); own(e); },
        Action plain => e => { plain(); own(e); },
        null => own,
        _ => throw new ArgumentException("Pointer handlers must be Action<PointerEvent> or Action."),
    };
}

// Manages only tooltip input and timing. The Popover root owns the open state and its callbacks.
internal sealed class TooltipInteraction
{
    bool _triggerHovered;
    bool _contentHovered;
    bool _focused;
    bool _delayedOpen;
    IDisposable? _timer;
    int _timerVersion;
    TooltipProvider.SkipDelayState? _lastSkipState;

    bool IsHovered => _triggerHovered || _contentHovered;

    internal string StateName(bool open) => !open ? "closed" : _delayedOpen ? "delayed-open" : "instant-open";

    internal void SetHover(OpenableShared shared, UIClock? clock, bool hovered, bool content, int openDelay, int closeDelay,
        TooltipProvider.SkipDelayState? skipState = null)
    {
        if (skipState is not null) _lastSkipState = skipState;
        bool wasHovered = IsHovered;
        if (content) _contentHovered = hovered;
        else _triggerHovered = hovered;
        if (wasHovered == IsHovered || _focused) return;
        Schedule(shared, clock, IsHovered, IsHovered ? openDelay : closeDelay, skipState);
    }

    internal void SetFocus(OpenableShared shared, bool focused, UIClock? clock = null,
        TooltipProvider.SkipDelayState? skipState = null)
    {
        if (skipState is not null) _lastSkipState = skipState;
        if (_focused == focused) return;
        _focused = focused;
        if (focused || !IsHovered) Schedule(shared, clock, focused, 0, skipState);
    }

    /// <summary>Cancels a pending open/close timer without changing the open state.</summary>
    internal void CancelPending() => CancelTimer();

    internal void Dismiss(OpenableShared shared, UIClock? clock = null, TooltipProvider.SkipDelayState? skipState = null)
    {
        var state = skipState ?? _lastSkipState;
        Reset();
        if (shared.IsOpen) state?.NoteClosed(clock, this);
        shared.SetOpen(false);
    }

    internal void Reset()
    {
        CancelTimer();
        _triggerHovered = false;
        _contentHovered = false;
        _focused = false;
        _lastSkipState?.Release(this);
    }

    void Schedule(OpenableShared shared, UIClock? clock, bool open, int delay, TooltipProvider.SkipDelayState? skipState)
    {
        CancelTimer();
        if (shared.IsOpen == open) return;
        if (clock is null || delay <= 0)
        {
            SetOpen(shared, open, false, clock, skipState);
            return;
        }

        int version = _timerVersion;
        _timer = clock.Schedule(TimeSpan.FromMilliseconds(delay), () =>
        {
            if (version != _timerVersion) return;
            _timer = null;
            SetOpen(shared, open, open, clock, skipState);
        });
    }

    void SetOpen(OpenableShared shared, bool open, bool delayed, UIClock? clock, TooltipProvider.SkipDelayState? skipState)
    {
        if (open)
        {
            _delayedOpen = delayed;
            skipState?.NoteOpened(this, shared);
        }
        else
        {
            skipState?.NoteClosed(clock, this);
        }
        shared.SetOpen(open);
    }

    void CancelTimer()
    {
        _timerVersion++;
        _timer?.Dispose();
        _timer = null;
    }
}
