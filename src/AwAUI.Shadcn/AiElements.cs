using System;
using System.Collections.Generic;
using System.Globalization;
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

/// <summary>Composer container for AI prompts with body, tool row, and submit button.</summary>
public sealed partial class PromptInput : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "prompt-input",
        "flex flex-col overflow-hidden rounded-xl border border-input bg-background shadow-xs focus-within:ring-2 focus-within:ring-ring/40",
        Class, Rest);
}

public sealed partial class PromptInputBody : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "prompt-input-body",
        "flex flex-col p-3 pb-2", Class, Rest);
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
    public string? Class { get; set; }
    public Action<PointerEvent>? OnClick { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var content = Children is { Count: > 0 }
            ? Children
            : new NodeList
            {
                StaticParts.Glyph(Streaming ? LucideIcons.LoaderCircle : LucideIcons.ArrowRight,
                    Streaming ? "size-4 animate-spin" : "size-4"),
            };

        return new Button
        {
            Variant = ButtonVariant.Default,
            Size = ButtonSize.IconSm,
            Disabled = Disabled,
            Class = TailwindMerge.Cn("rounded-lg", Class),
            OnClick = OnClick,
            Rest = Rest,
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
                if (Text is not null) OnSelect?.Invoke(Text);
            },
            Rest = Rest,
            Children = children,
        };
    }
}

// --- Reasoning ---

/// <summary>Collapsible panel showing model thinking/reasoning duration and trace.</summary>
public sealed partial class Reasoning : Component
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
        Class = TailwindMerge.Cn("flex flex-col gap-2", Class),
        Rest = Rest,
        Children = Children ?? new NodeList(),
    };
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
        string label = IsStreaming
            ? "Thinking..."
            : DurationSeconds is { } sec
                ? string.Format(CultureInfo.InvariantCulture, "Thought for {0}s", sec)
                : Title;
        var children = Children is { Count: > 0 }
            ? Children
            : new NodeList
            {
                StaticParts.Glyph(IsStreaming ? LucideIcons.LoaderCircle : LucideIcons.Info,
                    IsStreaming ? "size-3.5 animate-spin text-muted-foreground" : "size-3.5 text-muted-foreground"),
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
        Class = TailwindMerge.Cn("mt-2 flex flex-col gap-2.5 border-l border-border pl-4", Class),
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
        var body = new NodeList
        {
            new Div
            {
                Class = "flex items-center gap-2 text-xs font-medium text-foreground",
                Children = new NodeList
                {
                    new TraceStatus { Status = Status },
                    new Span { Children = new NodeList { new TextNode(Label) } },
                },
            },
        };
        if (!string.IsNullOrEmpty(Description))
        {
            body.Add(new Div { Class = "pl-5 text-xs text-muted-foreground", Children = new NodeList { new TextNode(Description!) } });
        }
        if (Children is { Count: > 0 })
        {
            body.Add(new Div { Class = "pl-5 flex flex-wrap gap-1.5", Children = Children });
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
            "inline-flex items-center gap-2 rounded-md border border-border bg-background px-2.5 py-1.5 text-foreground hover:bg-accent transition-colors",
            Href, false, Class, Rest, content, OnClick, null);
    }
}

public sealed partial class InlineCitation : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "inline-citation",
        "inline-flex flex-wrap items-center gap-1.5 text-sm", Class, Rest);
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
        (string badgeText, BadgeVariant badgeVariant) = State switch
        {
            ToolState.InputStreaming => ("Pending", BadgeVariant.Secondary),
            ToolState.InputAvailable => ("Running", BadgeVariant.Secondary),
            ToolState.OutputError => ("Error", BadgeVariant.Destructive),
            _ => ("Completed", BadgeVariant.Outline),
        };
        var content = new NodeList
        {
            new Div
            {
                Class = "flex items-center gap-2 min-w-0",
                Children = new NodeList
                {
                    StaticParts.Glyph(LucideIcons.Settings, "size-3.5 text-muted-foreground shrink-0"),
                    new Span { Class = "truncate font-mono text-xs font-medium text-foreground", Children = new NodeList { new TextNode(Name) } },
                    new Badge { Variant = badgeVariant, Children = new NodeList { new TextNode(badgeText) } },
                },
            },
            StaticParts.Glyph(LucideIcons.ChevronDown, "size-3.5 text-muted-foreground shrink-0 transition-transform duration-200 group-data-[state=open]/collapsible-trigger:rotate-180 motion-reduce:transition-none"),
        };
        return new CollapsibleTrigger
        {
            Class = TailwindMerge.Cn("flex w-full items-center justify-between gap-2 px-3 py-2.5 text-left hover:bg-muted/40 cursor-pointer", Class),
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
            new Div { Class = "rounded-md bg-muted/60 p-2.5 font-mono text-xs text-foreground", Children = new NodeList { new TextNode(Payload ?? "{}") } },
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
                        ? "rounded-md bg-destructive/10 p-2.5 font-mono text-xs text-destructive"
                        : "rounded-md bg-muted/60 p-2.5 font-mono text-xs text-foreground",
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

public sealed partial class Confirmation : Component
{
    public ConfirmationState State { get; set; } = ConfirmationState.ApprovalRequested;
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var el = StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "confirmation",
            "flex flex-col gap-3 rounded-lg border border-border bg-card p-3.5 text-sm shadow-xs", Class, Rest);
        el.Attributes["data-state"] = State.ToString().ToLowerInvariant();
        return el;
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
        double pct = MaxTokens > 0 ? Math.Clamp(UsedTokens * 100.0 / MaxTokens, 0, 100) : 0;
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
                        Class = "font-mono text-muted-foreground",
                        Children = new NodeList
                        {
                            new TextNode(string.Format(CultureInfo.InvariantCulture, "{0:N0} / {1:N0} ({2:0}%)", UsedTokens, MaxTokens, pct)),
                        },
                    },
                },
            },
            new Progress { Value = pct },
        };
        if (Children is { Count: > 0 })
        {
            nodes.Add(new Div { Class = "flex flex-col gap-1 mt-1", Children = Children });
        }
        return StaticParts.Style(new Div { Children = nodes }, "ai-context",
            "flex flex-col gap-2 rounded-lg border border-border bg-card p-3", Class, Rest);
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
        Class = TailwindMerge.Cn("flex flex-col gap-1.5 border-l-2 border-muted pl-3.5", Class),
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

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "file-tree",
        "flex flex-col gap-0.5 rounded-lg border border-border bg-card p-2 font-mono text-xs", Class, Rest);
}

public sealed partial class FileTreeFolder : Component
{
    public string Name { get; set; } = string.Empty;
    public bool DefaultOpen { get; set; } = true;
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new Collapsible
    {
        DefaultOpen = DefaultOpen,
        Class = TailwindMerge.Cn("flex flex-col", Class),
        Rest = Rest,
        Children = new NodeList
        {
            new CollapsibleTrigger
            {
                Class = "flex w-full items-center gap-1.5 rounded-md px-2 py-1 text-left text-foreground hover:bg-accent cursor-pointer",
                Children = new NodeList
                {
                    StaticParts.Glyph(LucideIcons.ChevronRight, "size-3.5 text-muted-foreground transition-transform duration-200 group-data-[state=open]/collapsible-trigger:rotate-90 motion-reduce:transition-none"),
                    StaticParts.Glyph(LucideIcons.Folder, "size-3.5 text-muted-foreground"),
                    new Span { Children = new NodeList { new TextNode(Name) } },
                },
            },
            new CollapsibleContent
            {
                Class = "ml-4 flex flex-col gap-0.5 border-l border-border pl-2",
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
            OnClick = OnClick,
            Children = new NodeList
            {
                StaticParts.Glyph(FileTextIcon, "size-3.5 text-muted-foreground shrink-0"),
                new Span { Children = new NodeList { new TextNode(Name) } },
            },
        };
        var styled = StaticParts.Style(btn, "file-tree-file",
            Selected
                ? "flex w-full items-center justify-start gap-1.5 rounded-md bg-accent px-2 py-1 text-left font-medium text-accent-foreground"
                : "flex w-full items-center justify-start gap-1.5 rounded-md px-2 py-1 text-left text-muted-foreground hover:bg-accent hover:text-foreground",
            Class, Rest);
        styled.Attributes["aria-selected"] = Selected ? "true" : "false";
        if (Selected) styled.Attributes["data-selected"] = "true";
        return styled;
    }
}

// --- Terminal ---

public sealed partial class Terminal : Component
{
    readonly State<bool> _copied = new(false);

    public string Title { get; set; } = "Terminal";
    public string? Output { get; set; }
    public bool Streaming { get; set; }
    public int? ExitCode { get; set; } = 0;
    public bool ShowCopy { get; set; } = true;
    public Action<string>? OnCopy { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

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
            : ExitCode is > 0 ? BadgeVariant.Destructive : BadgeVariant.Outline;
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
        if (ShowCopy && !string.IsNullOrEmpty(Output))
        {
            actions.Children.Add(new Button
            {
                Variant = ButtonVariant.Ghost,
                Size = ButtonSize.IconXs,
                Class = "size-6 text-muted-foreground hover:text-foreground",
                Rest = new AttributeDictionary { ["aria-label"] = _copied.Value ? "Copied" : "Copy output" },
                OnClick = e =>
                {
                    var text = Output ?? string.Empty;
                    if (Root?.Input.Clipboard is { } cb) _ = cb.SetTextAsync(text);
                    OnCopy?.Invoke(text);
                    _copied.Value = true;
                    Root?.Clock?.Schedule(TimeSpan.FromMilliseconds(1500), () => _copied.Value = false);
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
    public string ErrorType { get; set; } = "Exception";
    public string Message { get; set; } = string.Empty;
    public IReadOnlyList<string>? Frames { get; set; }
    public bool DefaultOpen { get; set; } = true;
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var frameNodes = new NodeList();
        if (Frames is not null)
        {
            for (int i = 0; i < Frames.Count; i++)
            {
                frameNodes.Add(new Div
                {
                    Class = "rounded px-2 py-1 font-mono text-xs text-muted-foreground hover:bg-muted/50",
                    Children = new NodeList { new TextNode(Frames[i]) },
                });
            }
        }
        return new Collapsible
        {
            DefaultOpen = DefaultOpen,
            Class = TailwindMerge.Cn("overflow-hidden rounded-lg border border-destructive/30 bg-card", Class),
            Rest = Rest,
            Children = new NodeList
            {
                new CollapsibleTrigger
                {
                    Class = "flex w-full items-center justify-between gap-2 bg-destructive/10 px-3 py-2.5 text-left cursor-pointer",
                    Children = new NodeList
                    {
                        new Div
                        {
                            Class = "flex items-center gap-2 min-w-0",
                            Children = new NodeList
                            {
                                StaticParts.Glyph(LucideIcons.OctagonX, "size-4 text-destructive shrink-0"),
                                new Span { Class = "font-mono text-xs font-semibold text-destructive", Children = new NodeList { new TextNode(ErrorType) } },
                                new Span { Class = "truncate text-xs text-foreground", Children = new NodeList { new TextNode(Message) } },
                            },
                        },
                        StaticParts.Glyph(LucideIcons.ChevronDown, "size-3.5 text-muted-foreground shrink-0 transition-transform duration-200 group-data-[state=open]/collapsible-trigger:rotate-180 motion-reduce:transition-none"),
                    },
                },
                new CollapsibleContent
                {
                    Class = "flex flex-col gap-0.5 border-t border-border p-2",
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
                        Children = new NodeList
                        {
                            State switch
                            {
                                SubagentState.Running => StaticParts.Glyph(LucideIcons.LoaderCircle, "size-3.5 animate-spin text-muted-foreground"),
                                SubagentState.Completed => StaticParts.Glyph(LucideIcons.CircleCheck, "size-3.5 text-foreground"),
                                SubagentState.Failed => StaticParts.Glyph(LucideIcons.OctagonX, "size-3.5 text-destructive"),
                                _ => StaticParts.Glyph(LucideIcons.Circle, "size-3.5 text-muted-foreground"),
                            },
                            new Span { Class = "text-xs font-semibold text-foreground", Children = new NodeList { new TextNode(Name) } },
                            !string.IsNullOrEmpty(Role)
                                ? new Span { Class = "text-xs text-muted-foreground", Children = new NodeList { new TextNode(Role!) } }
                                : new Span(),
                        },
                    },
                    new Badge { Variant = variant, Children = new NodeList { new TextNode(label) } },
                },
            },
        };
        if (Children is { Count: > 0 })
        {
            nodes.Add(new Div { Class = "text-xs text-muted-foreground", Children = Children });
        }
        return StaticParts.Style(new Div { Children = nodes }, "subagent",
            "flex flex-col gap-2 rounded-lg border border-border bg-card p-3 shadow-xs", Class, Rest);
    }
}

// --- ModelSelector ---

public sealed partial class ModelSelector : Component
{
    public IReadOnlyList<ModelOption> Models { get; set; } = Array.Empty<ModelOption>();
    public string? Value { get; set; }
    public Action<string>? ValueChanged { get; set; }
    public string Placeholder { get; set; } = "Select model";
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var items = new NodeList();
        for (int i = 0; i < Models.Count; i++)
        {
            var m = Models[i];
            items.Add(new SelectItem
            {
                Value = m.Id,
                Children = new NodeList
                {
                    new TextNode(string.IsNullOrEmpty(m.Badge) ? $"{m.Name} ({m.Provider})" : $"{m.Name} · {m.Badge}"),
                },
            });
        }

        return new Select
        {
            Value = Value,
            ValueChanged = ValueChanged,
            Children = new NodeList
            {
                new SelectTrigger
                {
                    Class = TailwindMerge.Cn("w-64", Class),
                    Rest = Rest,
                    Children = new NodeList { new SelectValue { Placeholder = Placeholder } },
                },
                new SelectContent { Children = items },
            },
        };
    }
}
