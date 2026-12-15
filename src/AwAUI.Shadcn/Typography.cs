using AwAUI.UI;

namespace AwAUI.Shadcn;

/// <summary>
/// Container for long-form prose and documentation typography following the shadcn/ui typography scale.
/// </summary>
public sealed partial class Typography : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "typography",
        "flex flex-col text-foreground", Class, Rest);
}

/// <summary>Primary display heading (H1).</summary>
public sealed partial class TypographyH1 : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("h1") { Children = Children ?? new NodeList() },
        "typography-h1", "scroll-m-20 text-4xl font-extrabold tracking-tight text-balance", Class, Rest);
}

/// <summary>Section heading with bottom rule (H2).</summary>
public sealed partial class TypographyH2 : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("h2") { Children = Children ?? new NodeList() },
        "typography-h2", "scroll-m-20 border-b border-border pb-2 text-3xl font-semibold tracking-tight first:mt-0", Class, Rest);
}

/// <summary>Subsection heading (H3).</summary>
public sealed partial class TypographyH3 : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("h3") { Children = Children ?? new NodeList() },
        "typography-h3", "scroll-m-20 text-2xl font-semibold tracking-tight", Class, Rest);
}

/// <summary>Minor heading (H4).</summary>
public sealed partial class TypographyH4 : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("h4") { Children = Children ?? new NodeList() },
        "typography-h4", "scroll-m-20 text-xl font-semibold tracking-tight", Class, Rest);
}

/// <summary>Standard body paragraph.</summary>
public sealed partial class TypographyP : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("p") { Children = Children ?? new NodeList() },
        "typography-p", "leading-7 not-first:mt-4", Class, Rest);
}

/// <summary>Indented blockquote with left border accent.</summary>
public sealed partial class TypographyBlockquote : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("blockquote") { Children = Children ?? new NodeList() },
        "typography-blockquote", "mt-6 border-l-2 border-border pl-6 italic text-muted-foreground", Class, Rest);
}

/// <summary>Unordered prose list.</summary>
public sealed partial class TypographyList : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("ul") { Children = Children ?? new NodeList() },
        "typography-list", "my-4 ml-6 flex flex-col gap-2 list-disc", Class, Rest);
}

/// <summary>Ordered prose list.</summary>
public sealed partial class TypographyOl : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("ol") { Children = Children ?? new NodeList() },
        "typography-ol", "my-6 ml-6 list-decimal [&>li]:mt-2", Class, Rest);
}

/// <summary>Item inside a <see cref="TypographyList"/>.</summary>
public sealed partial class TypographyListItem : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("li") { Children = Children ?? new NodeList() },
        "typography-list-item", "leading-7", Class, Rest);
}

/// <summary>Inline monospace code snippet.</summary>
public sealed partial class TypographyInlineCode : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("code") { Children = Children ?? new NodeList() },
        "typography-inline-code", "relative rounded bg-muted px-1.5 py-0.5 font-mono text-sm font-semibold", Class, Rest);
}

/// <summary>Introductory lead paragraph.</summary>
public sealed partial class TypographyLead : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("p") { Children = Children ?? new NodeList() },
        "typography-lead", "text-xl text-muted-foreground", Class, Rest);
}

/// <summary>Emphasized large body text.</summary>
public sealed partial class TypographyLarge : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Div { Children = Children ?? new NodeList() },
        "typography-large", "text-lg font-semibold", Class, Rest);
}

/// <summary>Compact secondary label text.</summary>
public sealed partial class TypographySmall : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new Span { Children = Children ?? new NodeList() },
        "typography-small", "text-sm leading-none font-medium", Class, Rest);
}

/// <summary>De-emphasized supporting text.</summary>
public sealed partial class TypographyMuted : Component
{
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => StaticParts.Style(new StaticParts.TagElement("p") { Children = Children ?? new NodeList() },
        "typography-muted", "text-sm text-muted-foreground", Class, Rest);
}
