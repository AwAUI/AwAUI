using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Controls.Primitives;
using AwAUI.Icons.Lucide;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.Tailwind;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;

namespace AwAUI.Shadcn;

// ---------------------------------------------------------------------------
// AI Elements: composable primitives aligned with ui.shadcn.com/docs/ai-elements
// ---------------------------------------------------------------------------

/// <summary>Lifecycle state of a <see cref="Tool"/> call.</summary>
public enum ToolState { InputStreaming, InputAvailable, OutputAvailable, OutputError }

/// <summary>Decision state of a <see cref="Confirmation"/> request.</summary>
public enum ConfirmationState { ApprovalRequested, Approved, Rejected }

/// <summary>Status of an individual <see cref="TestCase"/>.</summary>
public enum TestCaseStatus { Passed, Failed, Skipped, Running }

/// <summary>Execution state of a <see cref="Subagent"/> card.</summary>
public enum SubagentState { Pending, Running, Completed, Failed }

/// <summary>Submission lifecycle state of a <see cref="PromptInputSubmit"/> button.</summary>
public enum PromptSubmitStatus { Ready, Submitted, Streaming, Error }

/// <summary>Selectable model metadata for <see cref="ModelSelector"/>.</summary>
public sealed record ModelOption(string Id, string Name, string Provider, string? Badge = null);

// --- Chat ---

/// <summary>Top-level layout container for an AI chat experience.</summary>
public sealed partial class Chat : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "chat",
        "flex flex-col overflow-hidden rounded-xl border border-border bg-card text-card-foreground shadow-xs", Class, Rest);
}

public sealed partial class ChatHeader : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "chat-header",
        "flex items-center justify-between gap-2 border-b border-border px-4 py-3", Class, Rest);
}

public sealed partial class ChatMessages : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "chat-messages",
        "flex flex-col gap-4 overflow-y-auto p-4", Class, Rest);
}

public sealed partial class ChatFooter : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "chat-footer",
        "border-t border-border p-3", Class, Rest);
}

// --- PromptInput ---

internal sealed record PromptInputScope(Action? Submit);

/// <summary>Composer container for AI prompts with body, tool row, and submit button.</summary>
public sealed partial class PromptInput : Component
{
    public Action? OnSubmit { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var root = StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "prompt-input",
            "flex flex-col overflow-hidden rounded-xl border border-input bg-background shadow-xs focus-within:ring-2 focus-within:ring-ring/40",
            Class, Rest);
        return Provide(new PromptInputScope(OnSubmit), root);
    }
}

public sealed partial class PromptInputBody : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "prompt-input-body",
        "flex flex-col px-3 pt-3 pb-2", Class, Rest);
}

/// <summary>Multiline prompt textarea that submits on Enter and inserts a newline on Shift+Enter.</summary>
public sealed partial class PromptInputTextarea : Component
{
    public string? Id { get; set; }
    public string? Value { get; set; }
    public Action<string>? ValueChanged { get; set; }
    public string? Placeholder { get; set; }
    public bool Disabled { get; set; }
    public bool ReadOnly { get; set; }
    public Action? OnSubmit { get; set; }
    public Action<InputEvent>? OnInput { get; set; }
    public Action<InputEvent>? OnChange { get; set; }
    public string? Class { get; set; }
    public Ref<Element>? Ref { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        TryUse<PromptInputScope>(out var scope);
        var submit = OnSubmit ?? scope?.Submit;
        var editor = new AwAUI.UI.TextArea
        {
            Id = Id,
            Value = Value,
            Placeholder = Placeholder,
            Disabled = Disabled,
            ReadOnly = ReadOnly,
            Ref = Ref,
            Role = Role.TextBox,
            OnInput = OnInput,
            OnChange = OnChange,
        };
        editor.Attributes["data-slot"] = "prompt-input-textarea";
        editor.MergeAttributes(Rest);
        editor.Class = TailwindMerge.Cn(
            "flex field-sizing-content min-h-12 max-h-48 w-full resize-none border-0 bg-transparent px-0 py-1 text-sm " +
            "text-foreground outline-none placeholder:text-muted-foreground disabled:cursor-not-allowed disabled:opacity-50",
            editor.Class.Text, Class);
        if (ValueChanged is { } changed)
        {
            var onInput = editor.OnInput;
            editor.OnInput = e => { changed(e.Value); onInput?.Invoke(e); };
        }
        var onKeyDown = editor.OnKeyDown;
        editor.OnKeyDown = e =>
        {
            onKeyDown?.Invoke(e);
            if (e.DefaultPrevented || Disabled || ReadOnly) return;
            if ((e.Key == "Enter" || e.PhysicalKey is PhysicalKey.Enter or PhysicalKey.NumpadEnter)
                && (e.Modifiers & (KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Meta)) == 0)
            {
                e.PreventDefault();
                submit?.Invoke();
            }
        };
        return editor;
    }
}

public sealed partial class PromptInputFooter : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "prompt-input-footer",
        "flex items-center justify-between gap-2 px-3 pb-2.5", Class, Rest);
}

public sealed partial class PromptInputTools : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "prompt-input-tools",
        "flex items-center gap-1.5", Class, Rest);
}

public sealed partial class PromptInputSubmit : Component
{
    public bool Disabled { get; set; }
    public bool Streaming { get; set; }
    public PromptSubmitStatus? Status { get; set; }
    public string? Class { get; set; }
    public Action<PointerEvent>? OnClick { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        TryUse<PromptInputScope>(out var scope);
        var status = Status ?? (Streaming ? PromptSubmitStatus.Streaming : PromptSubmitStatus.Ready);
        string defaultLabel = status switch
        {
            PromptSubmitStatus.Streaming => "Stop generating",
            PromptSubmitStatus.Submitted => "Submitting",
            PromptSubmitStatus.Error => "Retry submit",
            _ => "Submit",
        };
        var content = Children is { Count: > 0 }
            ? Children
            : new NodeList
            {
                status switch
                {
                    PromptSubmitStatus.Streaming => StaticParts.Glyph(AiElementParts.StopSquareIcon, "size-3.5"),
                    PromptSubmitStatus.Submitted => new Spinner { Class = "size-4" },
                    PromptSubmitStatus.Error => StaticParts.Glyph(LucideIcons.TriangleAlert, "size-4"),
                    _ => StaticParts.Glyph(LucideIcons.ArrowRight, "size-4"),
                },
            };

        var attrs = new AttributeDictionary(Rest);
        attrs["aria-label"] ??= defaultLabel;
        attrs["data-status"] ??= status.ToString().ToLowerInvariant();

        Action<PointerEvent>? clickHandler = OnClick is not null || scope?.Submit is not null
            ? e =>
            {
                OnClick?.Invoke(e);
                if (!e.DefaultPrevented && OnClick is null) scope?.Submit?.Invoke();
            }
            : null;

        return new Button
        {
            Variant = status == PromptSubmitStatus.Error ? ButtonVariant.Destructive : ButtonVariant.Default,
            Size = ButtonSize.IconSm,
            Disabled = Disabled,
            Class = TailwindMerge.Cn("rounded-lg", Class),
            OnClick = clickHandler,
            Rest = attrs,
            Children = content,
        };
    }
}

// --- Suggestions ---

/// <summary>Horizontal wrap row of quick-reply suggestion chips.</summary>
public sealed partial class Suggestions : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "suggestions",
        "flex flex-wrap items-center gap-2", Class, Rest);
}

/// <summary>Single clickable prompt suggestion chip.</summary>
public sealed partial class Suggestion : Component
{
    public string? Text { get; set; }
    public bool Disabled { get; set; }
    public string? Class { get; set; }
    public Action<string>? OnSelect { get; set; }
    public Action<PointerEvent>? OnClick { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var children = Children is { Count: > 0 }
            ? Children
            : new NodeList { new TextNode(Text ?? string.Empty) };
        return new Button
        {
            Variant = ButtonVariant.Outline,
            Size = ButtonSize.Sm,
            Disabled = Disabled,
            Class = TailwindMerge.Cn("rounded-full px-3.5 text-xs font-normal", Class),
            OnClick = e =>
            {
                OnClick?.Invoke(e);
                string? value = Text ?? AiElementParts.ExtractText(Children);
                if (value is not null) OnSelect?.Invoke(value);
            },
            Rest = Rest,
            Children = children,
        };
    }
}

// --- Reasoning ---

internal sealed record ReasoningScope(bool IsStreaming);

/// <summary>Collapsible panel showing model thinking/reasoning duration and trace.</summary>
public sealed partial class Reasoning : Component
{
    readonly ControllableState<bool> _open = new();

    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; }
    public bool IsStreaming { get; set; }
    public Action<bool>? OpenChanged { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        bool currentOpen = _open.Sync(Open, DefaultOpen || IsStreaming, OpenChanged);
        UseEffect(() =>
        {
            if (IsStreaming && Open is null && !_open.Value) _open.Set(true);
            return null;
        }, IsStreaming, Open.HasValue);

        var collapsible = new Collapsible
        {
            Open = currentOpen,
            OpenChanged = v => _open.Set(v),
            Class = TailwindMerge.Cn("flex flex-col gap-2", Class),
            Rest = Rest,
            Children = Children ?? new NodeList(),
        };
        return Provide(new ReasoningScope(IsStreaming), collapsible);
    }
}

public sealed partial class ReasoningTrigger : Component
{
    public string Title { get; set; } = "Thought process";
    public int? DurationSeconds { get; set; }
    public bool IsStreaming { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        bool streaming = IsStreaming || (TryUse<ReasoningScope>(out var scope) && scope.IsStreaming);
        string label = streaming
            ? "Thinking..."
            : DurationSeconds is { } sec
                ? string.Format(CultureInfo.InvariantCulture, "Thought for {0}s", sec)
                : Title;
        var children = Children is { Count: > 0 }
            ? Children
            : new NodeList
            {
                StaticParts.Glyph(streaming ? LucideIcons.LoaderCircle : AiElementParts.SparklesIcon,
                    streaming ? "size-3.5 animate-spin text-muted-foreground" : "size-3.5 text-muted-foreground"),
                new Span { Children = new NodeList { new TextNode(label) } },
                StaticParts.Glyph(LucideIcons.ChevronDown, "size-3.5 text-muted-foreground transition-transform duration-200 group-data-[state=open]/collapsible-trigger:rotate-180 motion-reduce:transition-none"),
            };

        return new CollapsibleTrigger
        {
            Class = TailwindMerge.Cn("inline-flex w-fit items-center gap-1.5 text-xs font-medium text-muted-foreground hover:text-foreground cursor-pointer", Class),
            Rest = Rest,
            Children = children,
        };
    }
}

public sealed partial class ReasoningContent : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new CollapsibleContent
    {
        Class = TailwindMerge.Cn("rounded-lg border border-border bg-muted/40 px-3.5 py-2.5 text-xs leading-relaxed text-muted-foreground", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
}

// --- ChainOfThought ---

public sealed partial class ChainOfThought : Component
{
    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; } = true;
    public Action<bool>? OpenChanged { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new Collapsible
    {
        Open = Open,
        DefaultOpen = DefaultOpen,
        OpenChanged = OpenChanged,
        Class = TailwindMerge.Cn("flex flex-col gap-2 rounded-lg border border-border bg-card p-3.5", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
}

public sealed partial class ChainOfThoughtHeader : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var content = new NodeList
        {
            StaticParts.Glyph(LucideIcons.ChevronDown, "size-3.5 text-muted-foreground transition-transform duration-200 group-data-[state=open]/collapsible-trigger:rotate-180 motion-reduce:transition-none"),
            new Span { Class = "text-xs font-medium text-foreground", Children = Children ?? new NodeList { new TextNode("Chain of Thought") } },
        };
        return new CollapsibleTrigger
        {
            Class = TailwindMerge.Cn("inline-flex w-fit items-center gap-1.5 cursor-pointer", Class),
            Rest = Rest,
            Children = content,
        };
    }
}

public sealed partial class ChainOfThoughtContent : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new CollapsibleContent
    {
        Class = TailwindMerge.Cn("mt-2 flex flex-col gap-2.5 border-s border-border ps-4", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
}

public sealed partial class ChainOfThoughtStep : Component
{
    public string Label { get; set; } = string.Empty;
    public string? Description { get; set; }
    public TraceStatusKind Status { get; set; } = TraceStatusKind.Complete;
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var icon = Status switch
        {
            TraceStatusKind.Error => StaticParts.Glyph(LucideIcons.OctagonX, "size-3.5 text-destructive shrink-0"),
            TraceStatusKind.Running => StaticParts.Glyph(LucideIcons.LoaderCircle, "size-3.5 animate-spin text-muted-foreground shrink-0"),
            TraceStatusKind.Pending => StaticParts.Glyph(LucideIcons.Circle, "size-3.5 text-muted-foreground shrink-0"),
            _ => StaticParts.Glyph(LucideIcons.CircleCheck, "size-3.5 text-foreground shrink-0"),
        };
        var body = new NodeList
        {
            new Div
            {
                Class = "flex items-center gap-2 text-xs font-medium text-foreground",
                Children = new NodeList
                {
                    icon,
                    new Span { Children = new NodeList { new TextNode(Label) } },
                },
            },
        };
        if (!string.IsNullOrEmpty(Description))
        {
            body.Add(new Div { Class = "ps-5 text-xs text-muted-foreground", Children = new NodeList { new TextNode(Description!) } });
        }
        if (Children is { Count: > 0 })
        {
            body.Add(new Div { Class = "ps-5 flex flex-wrap gap-1.5", Children = Children });
        }
        return StaticParts.Style(new Div { Children = body }, "chain-of-thought-step", "flex flex-col gap-1", Class, Rest);
    }
}

// --- Sources & InlineCitation ---

public sealed partial class Sources : Component
{
    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; }
    public Action<bool>? OpenChanged { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new Collapsible
    {
        Open = Open,
        DefaultOpen = DefaultOpen,
        OpenChanged = OpenChanged,
        Class = TailwindMerge.Cn("flex flex-col gap-1.5", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
}

public sealed partial class SourcesTrigger : Component
{
    public int Count { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var content = Children is { Count: > 0 }
            ? Children
            : new NodeList
            {
                new Span { Children = new NodeList { new TextNode(string.Format(CultureInfo.InvariantCulture, "Used {0} sources", Count)) } },
                StaticParts.Glyph(LucideIcons.ChevronDown, "size-3.5 transition-transform duration-200 group-data-[state=open]/collapsible-trigger:rotate-180 motion-reduce:transition-none"),
            };
        return new CollapsibleTrigger
        {
            Class = TailwindMerge.Cn("inline-flex w-fit items-center gap-1.5 text-xs font-medium text-muted-foreground hover:text-foreground cursor-pointer", Class),
            Rest = Rest,
            Children = content,
        };
    }
}

public sealed partial class SourcesContent : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new CollapsibleContent
    {
        Class = TailwindMerge.Cn("flex flex-col gap-1.5 mt-1", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
}

public sealed partial class Source : Component
{
    public string Title { get; set; } = string.Empty;
    public string? Href { get; set; }
    public string? Class { get; set; }
    public Action<PointerEvent>? OnClick { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var content = new NodeList
        {
            StaticParts.Glyph(LucideIcons.Folder, "size-3.5 text-muted-foreground shrink-0"),
            new Span { Class = "truncate text-xs font-medium", Children = new NodeList { new TextNode(Title) } },
        };
        if (!string.IsNullOrEmpty(Href))
        {
            content.Add(new Span { Class = "truncate text-xs text-muted-foreground", Children = new NodeList { new TextNode(Href!) } });
        }
        return StaticParts.Link("source",
            "inline-flex items-center justify-start gap-2 rounded-md border border-border bg-background px-2.5 py-1.5 text-foreground hover:bg-accent transition-colors",
            Href, false, Class, Rest, content, OnClick, null);
    }
}

public sealed partial class InlineCitation : Component
{
    public string? Title { get; set; }
    public string? Url { get; set; }
    public string? Snippet { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        bool hasPreview = !string.IsNullOrEmpty(Title) || !string.IsNullOrEmpty(Url) || !string.IsNullOrEmpty(Snippet);
        if (!hasPreview)
        {
            return StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "inline-citation",
                "inline-flex flex-wrap items-center gap-1.5 text-sm", Class, Rest);
        }

        var triggerContent = Children is { Count: > 0 }
            ? Children
            : new NodeList { new InlineCitationBadge { Label = "1" } };
        var triggerButton = new UIButton
        {
            Class = "inline-flex items-center gap-1 rounded-full bg-transparent p-0 text-sm cursor-pointer outline-none focus-visible:ring-2 focus-visible:ring-ring/50",
            Children = triggerContent,
        };
        triggerButton.Attributes["type"] = "button";

        var popover = new Popover
        {
            Children = new NodeList
            {
                new PopoverTrigger { AsChild = true, Children = new NodeList { triggerButton } },
                new PopoverContent
                {
                    Class = "w-80 p-3",
                    Children = new NodeList
                    {
                        new InlineCitationCard
                        {
                            Title = Title,
                            Url = Url,
                            Snippet = Snippet,
                        },
                    },
                },
            },
        };
        return StaticParts.Style(new Div { Children = new NodeList { popover } }, "inline-citation",
            "inline-flex flex-wrap items-center gap-1.5 text-sm", Class, Rest);
    }
}

/// <summary>Structured preview card for an <see cref="InlineCitation"/> source.</summary>
public sealed partial class InlineCitationCard : Component
{
    public string? Title { get; set; }
    public string? Url { get; set; }
    public string? Snippet { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var body = new NodeList();
        if (!string.IsNullOrEmpty(Title))
            body.Add(new Div { Class = "text-xs font-semibold leading-snug text-foreground", Children = new NodeList { new TextNode(Title!) } });
        if (!string.IsNullOrEmpty(Url))
            body.Add(new Div { Class = "truncate font-mono text-[11px] text-muted-foreground", Children = new NodeList { new TextNode(Url!) } });
        if (!string.IsNullOrEmpty(Snippet))
            body.Add(new Div { Class = "text-xs leading-relaxed text-muted-foreground", Children = new NodeList { new TextNode(Snippet!) } });
        if (Children is { Count: > 0 })
            body.AddRange(Children);
        return StaticParts.Style(new Div { Children = body }, "inline-citation-card",
            "flex flex-col gap-1.5", Class, Rest);
    }
}

public sealed partial class InlineCitationBadge : Component
{
    public string Label { get; set; } = "1";
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new Badge
    {
        Variant = BadgeVariant.Secondary,
        Class = TailwindMerge.Cn("rounded-full px-1.5 py-0 text-[11px] font-mono", Class),
        Rest = Rest,
        Children = new NodeList { new TextNode(Label) },
    };
}

// --- Tool ---

public sealed partial class Tool : Component
{
    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; }
    public Action<bool>? OpenChanged { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new Collapsible
    {
        Open = Open,
        DefaultOpen = DefaultOpen,
        OpenChanged = OpenChanged,
        Class = TailwindMerge.Cn("overflow-hidden rounded-lg border border-border bg-card", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
}

public sealed partial class ToolHeader : Component
{
    public string Name { get; set; } = string.Empty;
    public ToolState State { get; set; } = ToolState.OutputAvailable;
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        (string badgeText, BadgeVariant badgeVariant, Node icon) = State switch
        {
            ToolState.InputStreaming => ("Pending", BadgeVariant.Secondary, (Node)new Spinner { Class = "size-3.5 text-muted-foreground shrink-0" }),
            ToolState.InputAvailable => ("Running", BadgeVariant.Secondary, (Node)new Spinner { Class = "size-3.5 text-muted-foreground shrink-0" }),
            ToolState.OutputError => ("Error", BadgeVariant.Destructive, (Node)StaticParts.Glyph(LucideIcons.TriangleAlert, "size-3.5 text-destructive shrink-0")),
            ToolState.OutputAvailable => ("Completed", BadgeVariant.Outline, (Node)StaticParts.Glyph(LucideIcons.CircleCheck, "size-3.5 text-foreground shrink-0")),
            _ => ("Completed", BadgeVariant.Outline, (Node)StaticParts.Glyph(LucideIcons.Settings, "size-3.5 text-muted-foreground shrink-0")),
        };
        var content = new NodeList
        {
            new Div
            {
                Class = "flex items-center gap-2 min-w-0",
                Children = new NodeList
                {
                    icon,
                    new Span { Class = "truncate font-mono text-xs font-medium text-foreground", Children = new NodeList { new TextNode(Name) } },
                    new Badge { Variant = badgeVariant, Children = new NodeList { new TextNode(badgeText) } },
                },
            },
            StaticParts.Glyph(LucideIcons.ChevronDown, "size-3.5 text-muted-foreground shrink-0 transition-transform duration-200 group-data-[state=open]/collapsible-trigger:rotate-180 motion-reduce:transition-none"),
        };
        return new CollapsibleTrigger
        {
            Class = TailwindMerge.Cn("flex w-full items-center justify-between gap-2 px-3 py-2.5 text-start hover:bg-muted/40 cursor-pointer", Class),
            Rest = Rest,
            Children = content,
        };
    }
}

public sealed partial class ToolContent : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new CollapsibleContent
    {
        Class = TailwindMerge.Cn("flex flex-col gap-3 border-t border-border p-3 text-xs", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
}

public sealed partial class ToolInput : Component
{
    public string Label { get; set; } = "Parameters";
    public string? Payload { get; set; }
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div
    {
        Children = new NodeList
        {
            new Div { Class = "text-[11px] font-medium uppercase tracking-wide text-muted-foreground", Children = new NodeList { new TextNode(Label) } },
            new Div { Class = "rounded-md bg-muted/60 p-2.5 font-mono text-xs text-foreground whitespace-pre-wrap overflow-x-auto", Children = new NodeList { new TextNode(Payload ?? "{}") } },
        },
    }, "tool-input", "flex flex-col gap-1.5", Class, Rest);
}

public sealed partial class ToolOutput : Component
{
    public string Label { get; set; } = "Result";
    public string? Output { get; set; }
    public string? ErrorText { get; set; }
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        bool isError = !string.IsNullOrEmpty(ErrorText);
        return StaticParts.Style(new Div
        {
            Children = new NodeList
            {
                new Div { Class = "text-[11px] font-medium uppercase tracking-wide text-muted-foreground", Children = new NodeList { new TextNode(isError ? "Error" : Label) } },
                new Div
                {
                    Class = isError
                        ? "rounded-md bg-destructive/10 p-2.5 font-mono text-xs text-destructive whitespace-pre-wrap overflow-x-auto"
                        : "rounded-md bg-muted/60 p-2.5 font-mono text-xs text-foreground whitespace-pre-wrap overflow-x-auto",
                    Children = new NodeList { new TextNode(isError ? ErrorText! : Output ?? string.Empty) },
                },
            },
        }, "tool-output", "flex flex-col gap-1.5", Class, Rest);
    }
}

// --- Plan ---

public sealed partial class Plan : Component
{
    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; } = true;
    public Action<bool>? OpenChanged { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new Collapsible
    {
        Open = Open,
        DefaultOpen = DefaultOpen,
        OpenChanged = OpenChanged,
        Class = TailwindMerge.Cn("flex flex-col rounded-xl border border-border bg-card text-card-foreground shadow-xs", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
}

public sealed partial class PlanHeader : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "plan-header",
        "flex items-start justify-between gap-3 p-4", Class, Rest);
}

public sealed partial class PlanTitle : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "plan-title",
        "text-sm font-semibold leading-snug text-foreground", Class, Rest);
}

public sealed partial class PlanDescription : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "plan-description",
        "text-xs text-muted-foreground mt-1", Class, Rest);
}

/// <summary>Collapsible trigger button for expanding and collapsing a <see cref="Plan"/>.</summary>
public sealed partial class PlanTrigger : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var content = Children is { Count: > 0 }
            ? Children
            : new NodeList
            {
                StaticParts.Glyph(LucideIcons.ChevronDown,
                    "size-4 text-muted-foreground transition-transform duration-200 group-data-[state=open]/collapsible-trigger:rotate-180 motion-reduce:transition-none"),
            };
        var attrs = new AttributeDictionary(Rest);
        attrs["aria-label"] ??= "Toggle plan";
        return new CollapsibleTrigger
        {
            Class = TailwindMerge.Cn(
                "inline-flex size-7 shrink-0 items-center justify-center rounded-md text-muted-foreground hover:bg-accent hover:text-accent-foreground cursor-pointer",
                Class),
            Rest = attrs,
            Children = content,
        };
    }
}

public sealed partial class PlanContent : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new CollapsibleContent
    {
        Class = TailwindMerge.Cn("flex flex-col gap-2 border-t border-border px-4 py-3 text-sm", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
}

public sealed partial class PlanFooter : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "plan-footer",
        "flex items-center justify-end gap-2 border-t border-border px-4 py-2.5", Class, Rest);
}

// --- Confirmation ---

internal sealed record ConfirmationScope(ConfirmationState State);

public sealed partial class Confirmation : Component
{
    public ConfirmationState State { get; set; } = ConfirmationState.ApprovalRequested;
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        string tone = State switch
        {
            ConfirmationState.Approved => "border-emerald-500/40 bg-emerald-500/5",
            ConfirmationState.Rejected => "border-destructive/40 bg-destructive/5",
            _ => "border-amber-500/40 bg-amber-500/5",
        };
        var el = StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "confirmation",
            TailwindMerge.Cn("flex flex-col gap-3 rounded-lg border border-border bg-card p-3.5 text-sm shadow-xs transition-colors", tone),
            Class, Rest);
        el.Attributes["data-state"] = State.ToString().ToLowerInvariant();
        return Provide(new ConfirmationScope(State), el);
    }
}

public sealed partial class ConfirmationTitle : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "confirmation-title",
        "flex items-center gap-2 text-sm font-medium text-foreground", Class, Rest);
}

public sealed partial class ConfirmationActions : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "confirmation-actions",
        "flex items-center justify-end gap-2", Class, Rest);
}

/// <summary>Renders only while the enclosing <see cref="Confirmation"/> is awaiting approval.</summary>
public sealed partial class ConfirmationRequest : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        if (!TryUse<ConfirmationScope>(out var scope) || scope.State != ConfirmationState.ApprovalRequested)
            return new Fragment();
        return StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "confirmation-request",
            "flex flex-col gap-2 text-xs text-muted-foreground", Class, Rest);
    }
}

/// <summary>Renders only when the enclosing <see cref="Confirmation"/> is approved.</summary>
public sealed partial class ConfirmationAccepted : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        if (!TryUse<ConfirmationScope>(out var scope) || scope.State != ConfirmationState.Approved)
            return new Fragment();
        return StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "confirmation-accepted",
            "flex items-center gap-1.5 text-xs font-medium text-emerald-700 dark:text-emerald-400", Class, Rest);
    }
}

/// <summary>Renders only when the enclosing <see cref="Confirmation"/> is rejected.</summary>
public sealed partial class ConfirmationRejected : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        if (!TryUse<ConfirmationScope>(out var scope) || scope.State != ConfirmationState.Rejected)
            return new Fragment();
        return StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "confirmation-rejected",
            "flex items-center gap-1.5 text-xs font-medium text-destructive", Class, Rest);
    }
}

// --- Checkpoint ---

public sealed partial class Checkpoint : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "checkpoint",
        "flex items-center gap-2 text-xs text-muted-foreground", Class, Rest);
}

public sealed partial class CheckpointTrigger : Component
{
    public string Label { get; set; } = "Restore checkpoint";
    public string? Class { get; set; }
    public Action<PointerEvent>? OnClick { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new Button
    {
        Variant = ButtonVariant.Ghost,
        Size = ButtonSize.Sm,
        Class = TailwindMerge.Cn("h-7 gap-1.5 px-2 text-xs text-muted-foreground hover:text-foreground", Class),
        OnClick = OnClick,
        Rest = Rest,
        Children = new NodeList
        {
            StaticParts.Glyph(LucideIcons.RefreshCw, "size-3"),
            new TextNode(Label),
        },
    };
}

// --- AiContext (Context window usage meter) ---

public sealed partial class AiContext : Component
{
    public int UsedTokens { get; set; }
    public int MaxTokens { get; set; } = 128000;
    public string Label { get; set; } = "Context window";
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        int used = Math.Max(0, UsedTokens);
        int max = Math.Max(0, MaxTokens);
        double pct = max > 0 ? Math.Clamp(used * 100.0 / max, 0, 100) : 0;
        bool critical = pct >= 95;
        bool warning = !critical && pct >= 85;
        string meterTextClass = critical
            ? "font-mono font-medium text-destructive"
            : warning
                ? "font-mono font-medium text-amber-600 dark:text-amber-400"
                : "font-mono text-muted-foreground";
        string? progressClass = critical
            ? "bg-destructive/20 [&>[data-slot=progress-indicator]]:bg-destructive"
            : warning
                ? "bg-amber-500/20 [&>[data-slot=progress-indicator]]:bg-amber-500"
                : null;
        var nodes = new NodeList
        {
            new Div
            {
                Class = "flex items-center justify-between gap-2 text-xs",
                Children = new NodeList
                {
                    new Span { Class = "font-medium text-foreground", Children = new NodeList { new TextNode(Label) } },
                    new Span
                    {
                        Class = meterTextClass,
                        Children = new NodeList
                        {
                            new TextNode(string.Format(CultureInfo.InvariantCulture, "{0:N0} / {1:N0} ({2:0}%)", used, max, pct)),
                        },
                    },
                },
            },
            new Progress { Value = pct, Class = progressClass },
        };
        if (Children is { Count: > 0 })
        {
            nodes.Add(new Div { Class = "flex flex-col gap-1 mt-1", Children = Children });
        }
        var card = StaticParts.Style(new Div { Children = nodes }, "ai-context",
            "flex flex-col gap-2 rounded-lg border border-border bg-card p-3", Class, Rest);
        card.Attributes["data-level"] = critical ? "critical" : warning ? "warning" : "normal";
        return card;
    }
}

public sealed partial class AiContextRow : Component
{
    public string Label { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div
    {
        Children = new NodeList
        {
            new Span { Class = "text-xs text-muted-foreground", Children = new NodeList { new TextNode(Label) } },
            new Span { Class = "font-mono text-xs text-foreground", Children = new NodeList { new TextNode(Value) } },
        },
    }, "ai-context-row", "flex items-center justify-between gap-2", Class, Rest);
}

// --- AiTask ---

public sealed partial class AiTask : Component
{
    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; } = true;
    public Action<bool>? OpenChanged { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new Collapsible
    {
        Open = Open,
        DefaultOpen = DefaultOpen,
        OpenChanged = OpenChanged,
        Class = TailwindMerge.Cn("flex flex-col gap-1.5", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
}

public sealed partial class AiTaskTrigger : Component
{
    public string Title { get; set; } = string.Empty;
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new CollapsibleTrigger
    {
        Class = TailwindMerge.Cn("inline-flex w-fit items-center gap-1.5 text-xs font-medium text-muted-foreground hover:text-foreground cursor-pointer", Class),
        Rest = Rest,
        Children = new NodeList
        {
            StaticParts.Glyph(LucideIcons.Search, "size-3.5"),
            new Span { Children = new NodeList { new TextNode(Title) } },
            StaticParts.Glyph(LucideIcons.ChevronDown, "size-3.5 transition-transform duration-200 group-data-[state=open]/collapsible-trigger:rotate-180 motion-reduce:transition-none"),
        },
    };
}

public sealed partial class AiTaskContent : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new CollapsibleContent
    {
        Class = TailwindMerge.Cn("flex flex-col gap-1.5 border-s-2 border-muted ps-3.5", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
}

public sealed partial class AiTaskItem : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "ai-task-item",
        "flex flex-wrap items-center gap-1.5 text-xs text-muted-foreground", Class, Rest);
}

public sealed partial class AiTaskItemFile : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Span { Children = Children ?? new NodeList() }, "ai-task-item-file",
        "inline-flex items-center gap-1 rounded-md border border-border bg-secondary px-1.5 py-0.5 font-mono text-[11px] text-foreground", Class, Rest);
}

// --- Queue ---

public sealed partial class Queue : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "queue",
        "flex flex-col gap-2 rounded-xl border border-border bg-card p-3 shadow-xs", Class, Rest);
}

public sealed partial class QueueSectionLabel : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "queue-section-label",
        "px-1 text-xs font-medium text-muted-foreground", Class, Rest);
}

public sealed partial class QueueItem : Component
{
    public bool Completed { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var nodes = new NodeList
        {
            StaticParts.Glyph(Completed ? LucideIcons.CircleCheck : LucideIcons.Circle,
                Completed ? "size-3.5 text-foreground shrink-0" : "size-3.5 text-muted-foreground shrink-0"),
            new Div
            {
                Class = Completed ? "flex-1 text-xs text-muted-foreground line-through" : "flex-1 text-xs text-foreground",
                Children = Children ?? new NodeList(),
            },
        };
        return StaticParts.Style(new Div { Children = nodes }, "queue-item",
            "flex items-center gap-2 rounded-md px-2 py-1.5 hover:bg-muted/50", Class, Rest);
    }
}

// --- FileTree ---

public sealed partial class FileTree : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Role = Role.Tree, Children = Children ?? new NodeList() }, "file-tree",
        "flex flex-col gap-0.5 rounded-lg border border-border bg-card p-2 font-mono text-xs", Class, Rest);
}

public sealed partial class FileTreeFolder : Component
{
    public string Name { get; set; } = string.Empty;
    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; } = true;
    public Action<bool>? OpenChanged { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new Collapsible
    {
        Open = Open,
        DefaultOpen = DefaultOpen,
        OpenChanged = OpenChanged,
        Class = TailwindMerge.Cn("flex flex-col", Class),
        Rest = Rest,
        Children = new NodeList
        {
            new CollapsibleTrigger
            {
                Class = "flex w-full items-center justify-start gap-1.5 rounded-md px-2 py-1 text-start text-foreground hover:bg-accent cursor-pointer",
                Children = new NodeList
                {
                    StaticParts.Glyph(LucideIcons.ChevronRight, "size-3.5 text-muted-foreground transition-transform duration-200 rtl:rotate-180 group-data-[state=open]/collapsible-trigger:rotate-90 motion-reduce:transition-none"),
                    StaticParts.Glyph(LucideIcons.Folder, "size-3.5 text-muted-foreground"),
                    new Span { Children = new NodeList { new TextNode(Name) } },
                },
            },
            new CollapsibleContent
            {
                Class = "ms-4 flex flex-col gap-0.5 border-s border-border ps-2",
                Children = Children ?? new NodeList(),
            },
        },
    };
}

public sealed partial class FileTreeFile : Component
{
    static readonly SvgDocument FileTextIcon = SvgDocument.Parse(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><path d=\"M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z\"/><path d=\"M14 2v4a2 2 0 0 0 2 2h4\"/><path d=\"M10 9H8\"/><path d=\"M16 13H8\"/><path d=\"M16 17H8\"/></svg>");

    public string Name { get; set; } = string.Empty;
    public bool Selected { get; set; }
    public string? Class { get; set; }
    public Action<PointerEvent>? OnClick { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var btn = new UIButton
        {
            Role = Role.TreeItem,
            OnClick = OnClick,
            Children = new NodeList
            {
                StaticParts.Glyph(FileTextIcon, "size-3.5 text-muted-foreground shrink-0"),
                new Span { Children = new NodeList { new TextNode(Name) } },
            },
        };
        var styled = StaticParts.Style(btn, "file-tree-file",
            Selected
                ? "flex w-full items-center justify-start gap-1.5 rounded-md bg-accent px-2 py-1 text-start font-medium text-accent-foreground"
                : "flex w-full items-center justify-start gap-1.5 rounded-md px-2 py-1 text-start text-muted-foreground hover:bg-accent hover:text-foreground",
            Class, Rest);
        styled.Attributes["type"] = "button";
        styled.Attributes["aria-selected"] = Selected ? "true" : "false";
        if (Selected) styled.Attributes["data-selected"] = "true";
        return styled;
    }
}

// --- Terminal ---

public sealed partial class Terminal : Component
{
    readonly State<bool> _copied = new(false);
    IDisposable? _copyTimer;

    public string Title { get; set; } = "Terminal";
    public string? Output { get; set; }
    public string? CopyText { get; set; }
    public bool Streaming { get; set; }
    public int? ExitCode { get; set; } = 0;
    public bool ShowCopy { get; set; } = true;
    public Action<string>? OnCopy { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override void OnUnmount()
    {
        _copyTimer?.Dispose();
        _copyTimer = null;
    }

    protected override Node Build()
    {
        var bodyChildren = Children is { Count: > 0 }
            ? Children
            : new NodeList { new TextNode(Output ?? string.Empty) };
        string statusText = Streaming
            ? "Running"
            : ExitCode is { } code ? FormattableString.Invariant($"Exited {code}") : "Idle";
        BadgeVariant statusVariant = Streaming
            ? BadgeVariant.Secondary
            : ExitCode is not null and not 0 ? BadgeVariant.Destructive : BadgeVariant.Outline;
        var actions = new Div
        {
            Class = "flex items-center gap-1.5",
            Children = new NodeList
            {
                new Badge
                {
                    Variant = statusVariant,
                    Children = new NodeList { new TextNode(statusText) },
                },
            },
        };
        string? copyPayload = CopyText ?? Output ?? AiElementParts.ExtractText(Children);
        if (ShowCopy && !string.IsNullOrEmpty(copyPayload))
        {
            string payload = copyPayload!;
            actions.Children.Add(new Button
            {
                Variant = ButtonVariant.Ghost,
                Size = ButtonSize.IconXs,
                Class = "size-6 text-muted-foreground hover:text-foreground",
                Rest = new AttributeDictionary { ["aria-label"] = _copied.Value ? "Copied" : "Copy output" },
                OnClick = _ =>
                {
                    Root?.Input.Clipboard?.SetTextAsync(payload);
                    OnCopy?.Invoke(payload);
                    _copyTimer?.Dispose();
                    _copyTimer = null;
                    _copied.Value = true;
                    if (Root?.Clock is { } clock)
                    {
                        _copyTimer = clock.Schedule(TimeSpan.FromMilliseconds(1500), () =>
                        {
                            _copyTimer = null;
                            _copied.Value = false;
                        });
                    }
                },
                Children = new NodeList
                {
                    StaticParts.Glyph(_copied.Value ? LucideIcons.Check : LucideIcons.Copy, "size-3"),
                },
            });
        }
        var nodes = new NodeList
        {
            new Div
            {
                Class = "flex items-center justify-between gap-2 border-b border-border bg-muted/50 px-3 py-2",
                Children = new NodeList
                {
                    new Span { Class = "font-mono text-xs font-medium text-foreground", Children = new NodeList { new TextNode(Title) } },
                    actions,
                },
            },
            new Div
            {
                Class = "overflow-x-auto bg-background p-3 font-mono text-xs leading-relaxed text-foreground whitespace-pre",
                Children = bodyChildren,
            },
        };
        return StaticParts.Style(new Div { Children = nodes }, "terminal",
            "overflow-hidden rounded-lg border border-border shadow-xs", Class, Rest);
    }
}

// --- StackTrace ---

public sealed partial class StackTrace : Component
{
    readonly State<bool> _copied = new(false);
    IDisposable? _copyTimer;

    public string ErrorType { get; set; } = "Exception";
    public string Message { get; set; } = string.Empty;
    public IReadOnlyList<string>? Frames { get; set; }
    public bool? Open { get; set; }
    public bool DefaultOpen { get; set; } = true;
    public Action<bool>? OpenChanged { get; set; }
    public bool ShowCopy { get; set; } = true;
    public Action<string>? OnCopy { get; set; }
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override void OnUnmount()
    {
        _copyTimer?.Dispose();
        _copyTimer = null;
    }

    string FormatTraceText()
    {
        var sb = new StringBuilder();
        sb.Append(ErrorType);
        if (!string.IsNullOrEmpty(Message))
        {
            sb.Append(": ");
            sb.Append(Message);
        }
        if (Frames is { Count: > 0 })
        {
            for (int i = 0; i < Frames.Count; i++)
            {
                sb.Append('\n');
                sb.Append("  ");
                sb.Append(Frames[i]);
            }
        }
        return sb.ToString();
    }

    protected override Node Build()
    {
        var frameNodes = new NodeList();
        if (Frames is not null)
        {
            for (int i = 0; i < Frames.Count; i++)
            {
                frameNodes.Add(new Div
                {
                    Class = "rounded px-2 py-1 font-mono text-xs text-muted-foreground whitespace-nowrap hover:bg-muted/50",
                    Children = new NodeList { new TextNode(Frames[i]) },
                });
            }
        }
        var headerChildren = new NodeList
        {
            new CollapsibleTrigger
            {
                Class = "flex min-w-0 flex-1 items-center justify-between gap-2 text-start cursor-pointer",
                Children = new NodeList
                {
                    new Div
                    {
                        Class = "flex items-center gap-2 min-w-0",
                        Children = new NodeList
                        {
                            StaticParts.Glyph(LucideIcons.OctagonX, "size-4 text-destructive shrink-0"),
                            new Span { Class = "font-mono text-xs font-semibold text-destructive shrink-0", Children = new NodeList { new TextNode(ErrorType) } },
                            new Span { Class = "truncate text-xs text-foreground", Children = new NodeList { new TextNode(Message) } },
                        },
                    },
                    StaticParts.Glyph(LucideIcons.ChevronDown, "size-3.5 text-muted-foreground shrink-0 transition-transform duration-200 group-data-[state=open]/collapsible-trigger:rotate-180 motion-reduce:transition-none"),
                },
            },
        };
        if (ShowCopy)
        {
            headerChildren.Add(new Button
            {
                Variant = ButtonVariant.Ghost,
                Size = ButtonSize.IconXs,
                Class = "size-6 shrink-0 text-muted-foreground hover:text-foreground",
                Rest = new AttributeDictionary { ["aria-label"] = _copied.Value ? "Copied" : "Copy stack trace" },
                OnClick = _ =>
                {
                    string text = FormatTraceText();
                    Root?.Input.Clipboard?.SetTextAsync(text);
                    OnCopy?.Invoke(text);
                    _copyTimer?.Dispose();
                    _copyTimer = null;
                    _copied.Value = true;
                    if (Root?.Clock is { } clock)
                    {
                        _copyTimer = clock.Schedule(TimeSpan.FromMilliseconds(1500), () =>
                        {
                            _copyTimer = null;
                            _copied.Value = false;
                        });
                    }
                },
                Children = new NodeList
                {
                    StaticParts.Glyph(_copied.Value ? LucideIcons.Check : LucideIcons.Copy, "size-3"),
                },
            });
        }
        return new Collapsible
        {
            Open = Open,
            DefaultOpen = DefaultOpen,
            OpenChanged = OpenChanged,
            Class = TailwindMerge.Cn("overflow-hidden rounded-lg border border-destructive/30 bg-card", Class),
            Rest = Rest,
            Children = new NodeList
            {
                new Div
                {
                    Class = "flex items-center justify-between gap-2 bg-destructive/10 px-3 py-2.5",
                    Children = headerChildren,
                },
                new CollapsibleContent
                {
                    Class = "flex flex-col gap-0.5 overflow-x-auto border-t border-border p-2",
                    Children = frameNodes,
                },
            },
        };
    }
}

// --- TestResults ---

public sealed partial class TestResults : Component
{
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
    public string? Duration { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        int total = Passed + Failed + Skipped;
        double pct = total > 0 ? Passed * 100.0 / total : 0;
        var nodes = new NodeList
        {
            new Div
            {
                Class = "flex flex-wrap items-center justify-between gap-2 border-b border-border px-3.5 py-2.5",
                Children = new NodeList
                {
                    new Div
                    {
                        Class = "flex items-center gap-2",
                        Children = new NodeList
                        {
                            new Badge { Variant = BadgeVariant.Secondary, Children = new NodeList { new TextNode(string.Format(CultureInfo.InvariantCulture, "{0} passed", Passed)) } },
                            new Badge { Variant = Failed > 0 ? BadgeVariant.Destructive : BadgeVariant.Outline, Children = new NodeList { new TextNode(string.Format(CultureInfo.InvariantCulture, "{0} failed", Failed)) } },
                            new Badge { Variant = BadgeVariant.Outline, Children = new NodeList { new TextNode(string.Format(CultureInfo.InvariantCulture, "{0} skipped", Skipped)) } },
                        },
                    },
                    new Span { Class = "font-mono text-xs text-muted-foreground", Children = new NodeList { new TextNode(Duration ?? string.Empty) } },
                },
            },
            new Div
            {
                Class = "px-3.5 pt-2.5",
                Children = new NodeList { new Progress { Value = pct } },
            },
            new Div
            {
                Class = "flex flex-col gap-1 p-3",
                Children = Children ?? new NodeList(),
            },
        };
        return StaticParts.Style(new Div { Children = nodes }, "test-results",
            "overflow-hidden rounded-lg border border-border bg-card shadow-xs", Class, Rest);
    }
}

public sealed partial class TestCase : Component
{
    public string Name { get; set; } = string.Empty;
    public TestCaseStatus Status { get; set; } = TestCaseStatus.Passed;
    public string? Duration { get; set; }
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var icon = Status switch
        {
            TestCaseStatus.Failed => StaticParts.Glyph(LucideIcons.OctagonX, "size-3.5 text-destructive shrink-0"),
            TestCaseStatus.Running => StaticParts.Glyph(LucideIcons.LoaderCircle, "size-3.5 animate-spin text-muted-foreground shrink-0"),
            TestCaseStatus.Skipped => StaticParts.Glyph(LucideIcons.Circle, "size-3.5 text-muted-foreground shrink-0"),
            _ => StaticParts.Glyph(LucideIcons.CircleCheck, "size-3.5 text-foreground shrink-0"),
        };
        return StaticParts.Style(new Div
        {
            Children = new NodeList
            {
                new Div
                {
                    Class = "flex items-center gap-2 min-w-0",
                    Children = new NodeList
                    {
                        icon,
                        new Span { Class = "truncate font-mono text-xs text-foreground", Children = new NodeList { new TextNode(Name) } },
                    },
                },
                new Span { Class = "font-mono text-[11px] text-muted-foreground shrink-0", Children = new NodeList { new TextNode(Duration ?? string.Empty) } },
            },
        }, "test-case", "flex items-center justify-between gap-2 rounded-md px-2 py-1 hover:bg-muted/40", Class, Rest);
    }
}

// --- Subagent ---

public sealed partial class Subagent : Component
{
    public string Name { get; set; } = string.Empty;
    public string? Role { get; set; }
    public SubagentState State { get; set; } = SubagentState.Running;
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        (string label, BadgeVariant variant) = State switch
        {
            SubagentState.Completed => ("Completed", BadgeVariant.Outline),
            SubagentState.Failed => ("Failed", BadgeVariant.Destructive),
            SubagentState.Pending => ("Queued", BadgeVariant.Secondary),
            _ => ("Running", BadgeVariant.Secondary),
        };
        var titleChildren = new NodeList
        {
            State switch
            {
                SubagentState.Running => StaticParts.Glyph(LucideIcons.LoaderCircle, "size-3.5 animate-spin text-muted-foreground shrink-0"),
                SubagentState.Completed => StaticParts.Glyph(LucideIcons.CircleCheck, "size-3.5 text-foreground shrink-0"),
                SubagentState.Failed => StaticParts.Glyph(LucideIcons.OctagonX, "size-3.5 text-destructive shrink-0"),
                _ => StaticParts.Glyph(LucideIcons.Circle, "size-3.5 text-muted-foreground shrink-0"),
            },
            new Span { Class = "text-xs font-semibold text-foreground", Children = new NodeList { new TextNode(Name) } },
        };
        if (!string.IsNullOrEmpty(Role))
        {
            titleChildren.Add(new Span { Class = "text-xs text-muted-foreground", Children = new NodeList { new TextNode(Role!) } });
        }
        var nodes = new NodeList
        {
            new Div
            {
                Class = "flex items-center justify-between gap-2",
                Children = new NodeList
                {
                    new Div
                    {
                        Class = "flex items-center gap-2 min-w-0",
                        Children = titleChildren,
                    },
                    new Badge { Variant = variant, Children = new NodeList { new TextNode(label) } },
                },
            },
        };
        if (Children is { Count: > 0 })
        {
            nodes.Add(new Div { Class = "text-xs text-muted-foreground", Children = Children });
        }
        var card = StaticParts.Style(new Div { Children = nodes }, "subagent",
            "flex flex-col gap-2 rounded-lg border border-border bg-card p-3 shadow-xs", Class, Rest);
        card.Attributes["data-state"] = State.ToString().ToLowerInvariant();
        return card;
    }
}

// --- ModelSelector ---

public sealed partial class ModelSelector : Component
{
    public IReadOnlyList<ModelOption> Models { get; set; } = Array.Empty<ModelOption>();
    public string? Value { get; set; }
    public string DefaultValue { get; set; } = "";
    public bool Disabled { get; set; }
    public Action<string>? ValueChanged { get; set; }
    public string Placeholder { get; set; } = "Select model";
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    static string FormatOptionLabel(ModelOption m)
    {
        bool hasProvider = !string.IsNullOrEmpty(m.Provider);
        bool hasBadge = !string.IsNullOrEmpty(m.Badge);
        if (hasProvider && hasBadge) return $"{m.Name} ({m.Provider}) · {m.Badge}";
        if (hasProvider) return $"{m.Name} ({m.Provider})";
        if (hasBadge) return $"{m.Name} · {m.Badge}";
        return m.Name;
    }

    protected override Node Build()
    {
        var providerOrder = new List<string>();
        var byProvider = new Dictionary<string, List<ModelOption>>(StringComparer.Ordinal);
        for (int i = 0; i < Models.Count; i++)
        {
            var m = Models[i];
            string key = string.IsNullOrEmpty(m.Provider) ? "Other" : m.Provider;
            if (!byProvider.TryGetValue(key, out var list))
            {
                list = new List<ModelOption>();
                byProvider[key] = list;
                providerOrder.Add(key);
            }
            list.Add(m);
        }

        var contentChildren = new NodeList();
        if (providerOrder.Count > 1)
        {
            for (int g = 0; g < providerOrder.Count; g++)
            {
                if (g > 0) contentChildren.Add(new SelectSeparator());
                string provider = providerOrder[g];
                var groupItems = new NodeList
                {
                    new SelectLabel { Children = new NodeList { new TextNode(provider) } },
                };
                var list = byProvider[provider];
                for (int i = 0; i < list.Count; i++)
                {
                    var m = list[i];
                    groupItems.Add(new SelectItem
                    {
                        Value = m.Id,
                        Children = new NodeList { new TextNode(FormatOptionLabel(m)) },
                    });
                }
                contentChildren.Add(new SelectGroup { Children = groupItems });
            }
        }
        else
        {
            for (int i = 0; i < Models.Count; i++)
            {
                var m = Models[i];
                contentChildren.Add(new SelectItem
                {
                    Value = m.Id,
                    Children = new NodeList { new TextNode(FormatOptionLabel(m)) },
                });
            }
        }

        return new Select
        {
            Value = Value,
            DefaultValue = DefaultValue,
            Disabled = Disabled,
            ValueChanged = ValueChanged,
            Children = new NodeList
            {
                new SelectTrigger
                {
                    Class = TailwindMerge.Cn("w-64", Class),
                    Rest = Rest,
                    Children = new NodeList { new SelectValue { Placeholder = Placeholder } },
                },
                new SelectContent { Children = contentChildren },
            },
        };
    }
}

// --- MessageActions (copy / retry / feedback row under a message) ---

/// <summary>Row of small icon actions under a message, such as copy, retry, or feedback.</summary>
public sealed partial class MessageActions : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "message-actions",
        "flex items-center gap-1 group-data-[align=end]/message:justify-end", Class, Rest);
}

/// <summary>
/// One ghost icon button in <see cref="MessageActions"/>. <see cref="Label"/> becomes its accessible name and, unless
/// <see cref="ShowTooltip"/> is false, a tooltip.
/// </summary>
public sealed partial class MessageAction : Component
{
    public string? Label { get; set; }
    public bool ShowTooltip { get; set; } = true;
    public bool Disabled { get; set; }
    public ButtonVariant Variant { get; set; } = ButtonVariant.Ghost;
    public ButtonSize Size { get; set; } = ButtonSize.IconSm;
    public Action<PointerEvent>? OnClick { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var rest = new AttributeDictionary(Rest) { ["data-slot"] = "message-action" };
        if (!string.IsNullOrEmpty(Label) && !rest.ContainsKey("aria-label")) rest["aria-label"] = Label;
        var button = new Button
        {
            Variant = Variant,
            Size = Size,
            Disabled = Disabled,
            Class = TailwindMerge.Cn("relative size-8 text-muted-foreground hover:text-foreground [&_svg:not([class*='size-'])]:size-4", Class),
            OnClick = OnClick,
            Rest = rest,
            Children = Children ?? new NodeList(),
        };
        if (!ShowTooltip || string.IsNullOrEmpty(Label)) return button;
        return new Tooltip
        {
            Children =
            [
                new TooltipTrigger { AsChild = true, Children = [button] },
                new TooltipContent { Children = [new TextNode(Label!)] },
            ],
        };
    }
}

// --- Shimmer (animated placeholder text while a response streams) ---

/// <summary>Text that pulses while content is pending, such as "Thinking..." during streaming.</summary>
public sealed partial class Shimmer : Component
{
    public string? Text { get; set; }
    public bool Active { get; set; } = true;
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var children = Children is { Count: > 0 } ? Children : new NodeList { new TextNode(Text ?? string.Empty) };
        var span = StaticParts.Style(new Span { Children = children }, "shimmer",
            "inline-block text-muted-foreground " + (Active ? "shimmer" : "shimmer-none"), Class, Rest);
        span.Attributes["data-active"] = Active ? "true" : "false";
        return span;
    }
}

// --- Artifact (generated document / code panel) ---

/// <summary>A bordered panel that hosts a generated artifact such as a document, code file, or preview.</summary>
public sealed partial class Artifact : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "artifact",
        "flex min-w-0 flex-col overflow-hidden rounded-lg border border-border bg-background shadow-sm", Class, Rest);
}

/// <summary>Title row of an <see cref="Artifact"/>, with room for <see cref="ArtifactActions"/>.</summary>
public sealed partial class ArtifactHeader : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "artifact-header",
        "flex items-center justify-between gap-2 border-b border-border bg-muted/50 px-4 py-3", Class, Rest);
}

public sealed partial class ArtifactTitle : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "artifact-title",
        "truncate text-sm font-medium text-foreground", Class, Rest);
}

public sealed partial class ArtifactDescription : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "artifact-description",
        "truncate text-xs text-muted-foreground", Class, Rest);
}

public sealed partial class ArtifactActions : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "artifact-actions",
        "flex shrink-0 items-center gap-1", Class, Rest);
}

public sealed partial class ArtifactContent : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "artifact-content",
        "min-h-0 flex-1 overflow-auto p-4 text-sm", Class, Rest);
}

internal static class AiElementParts
{
    internal static readonly SvgDocument SparklesIcon = SvgDocument.Parse(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><path d=\"M9.937 15.5A2 2 0 0 0 8.5 14.063l-6.135-1.582a.5.5 0 0 1 0-.962L8.5 9.936A2 2 0 0 0 9.937 8.5l1.582-6.135a.5.5 0 0 1 .963 0L14.063 8.5A2 2 0 0 0 15.5 9.937l6.135 1.581a.5.5 0 0 1 0 .964L15.5 14.063a2 2 0 0 0-1.437 1.437l-1.582 6.135a.5.5 0 0 1-.963 0z\"/><path d=\"M20 3v4\"/><path d=\"M22 5h-4\"/><path d=\"M4 17v2\"/><path d=\"M5 18H3\"/></svg>");

    internal static readonly SvgDocument StopSquareIcon = SvgDocument.Parse(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\" fill=\"currentColor\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><rect width=\"14\" height=\"14\" x=\"5\" y=\"5\" rx=\"2\"/></svg>");

    internal static string? ExtractText(NodeList? nodes)
    {
        if (nodes is null || nodes.Count == 0) return null;
        var sb = new StringBuilder();
        AppendText(nodes, sb);
        string text = sb.ToString().Trim();
        return text.Length > 0 ? text : null;
    }

    static void AppendText(NodeList nodes, StringBuilder sb)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            switch (nodes[i])
            {
                case TextNode t:
                    sb.Append(t.Text);
                    break;
                case Fragment f:
                    if (f.Children.Count > 0) AppendText(f.Children, sb);
                    break;
                case ElementNode e:
                    if (e.Children.Count > 0) AppendText(e.Children, sb);
                    break;
            }
        }
    }
}
