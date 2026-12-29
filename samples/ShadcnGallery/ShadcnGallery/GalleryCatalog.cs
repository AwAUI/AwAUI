using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AwAUI.Shadcn;
using AwAUI.UI;
using ShadcnGallery.Examples;

#if DEBUG
[assembly: System.Reflection.Metadata.MetadataUpdateHandler(typeof(ShadcnGallery.GalleryCatalog))]
#endif

namespace ShadcnGallery;

/// <summary>AOT-friendly static page metadata binding each live component factory to its embedded .awaui source.</summary>
public sealed record GalleryPage(
    string Id,
    string Group,
    string Category,
    string Title,
    string Description,
    string SourceFile,
    IReadOnlyList<string> Sections,
    Func<ToastStore, Action<string>, Node> Build,
    bool Wide = false,
    string? RelatedPage = null)
{
    public IReadOnlyList<GalleryVariant> Variants { get; init; } = [];
    public string UsageSourceFile => Id switch
    {
        "ai-chat" or "ai-prompt-input" or "ai-model-selector" or "ai-suggestion" => "AiComposer.awaui",
        "ai-chain-of-thought" or "ai-plan" or "ai-queue" or "ai-reasoning" or "ai-sources" or "ai-stack-trace"
            or "ai-subagent" or "ai-task" or "ai-terminal" or "ai-test-results" or "ai-tool" => "AiReplay.awaui",
        _ => Variants.FirstOrDefault(v => v.Title == "Basic")?.SourceFile ?? SourceFile,
    };
    public string? Composition => GalleryReference.Composition(Id);
    public string? ReferencePath => Id switch
    {
        "installation" or "components" => "/docs/" + Id,
        "introduction" => "/docs",
        "ai" => "/docs/ai-elements",
        "form" => null,
        _ when Group == "Components" => "/docs/components/radix/" + Id,
        _ when Group == "AI Elements" && Id is not ("ai-artifact" or "ai-shimmer" or "ai-message-actions") =>
            "/docs/ai-elements/radix/" + Id[3..],
        _ => null,
    };

    public string Markdown()
    {
        var result = new StringBuilder().Append("# ").AppendLine(Title).AppendLine().AppendLine(Description);
        if (ReferencePath is { } path)
            result.AppendLine().Append("https://ui.shadcn.com").AppendLine(path);
        AppendExample(Title, SourceFile);
        if (RelatedPage is not null)
        {
            result.AppendLine().AppendLine("## Installation").AppendLine()
                .AppendLine("```shell").AppendLine("dotnet add package AwAUI.Shadcn").AppendLine("```");
            if (UsageSourceFile != SourceFile) AppendExample("Usage", UsageSourceFile);
            if (Composition is { } composition)
                result.AppendLine().AppendLine("## Composition").AppendLine()
                    .AppendLine("```text").AppendLine(composition).AppendLine("```");
        }
        foreach (var variant in Variants)
            if (variant.SourceFile != UsageSourceFile) AppendExample(variant.Title, variant.SourceFile);
        return result.ToString();

        void AppendExample(string title, string source)
        {
            result.AppendLine().Append("## ").AppendLine(title).AppendLine()
                .AppendLine("````awaui").AppendLine(GalleryCatalog.ReadSource(source)).AppendLine("````");
        }
    }
}

public sealed record GalleryPageGroup(string Name, IReadOnlyList<GalleryPage> Pages);

public sealed record SidebarEntry(string Key, string Label, string PageId)
{
    public bool IsExternal => PageId.StartsWith("/docs/", StringComparison.Ordinal);
}

public sealed record SidebarGroup(string Name, IReadOnlyList<SidebarEntry> Items);

public static class GalleryCatalog
{
    // Publish one coherent set of page factories, section titles and navigation links.
    sealed class Catalog
    {
        public IReadOnlyList<GalleryPage> Components { get; } = BuildComponents();
        public IReadOnlyList<GalleryPage> AiElements { get; } = BuildAiElements();
        public IReadOnlyList<GalleryPage> Pages { get; }
        public IReadOnlyList<GalleryPageGroup> Groups { get; }
        public IReadOnlyList<SidebarGroup> Sidebar { get; }

        public Catalog()
        {
            Pages = BuildPages(Components, AiElements);
            Groups = BuildGroups(Pages);
            Sidebar = BuildSidebar(Components, AiElements, Pages);
        }
    }

    static Catalog? s_catalog;
    static Catalog Current => LazyInitializer.EnsureInitialized(ref s_catalog, static () => new Catalog());

    public static IReadOnlyList<GalleryPage> Components => Current.Components;
    public static IReadOnlyList<GalleryPage> AiElements => Current.AiElements;
    public static IReadOnlyList<GalleryPage> Pages => Current.Pages;
    public static IReadOnlyList<GalleryPageGroup> GroupedPages => Current.Groups;
    public static IReadOnlyList<SidebarGroup> SidebarGroups => Current.Sidebar;

    static GalleryPage Preview(string id, string title, string description, string file, string relatedPage,
        Func<ToastStore, Action<string>, Node> build)
    {
        var variants = GalleryVariants.For(id);
        bool ai = id.StartsWith("ai-", StringComparison.Ordinal);
        var sections = new List<string> { "Installation", "Usage" };
        if (GalleryReference.Composition(id) is not null) sections.Add("Composition");
        sections.AddRange(variants.Select(v => v.Title));
        if ((!ai && id != "form") || id is "ai-chain-of-thought" or "ai-plan" or "ai-queue" or "ai-reasoning"
            or "ai-sources" or "ai-stack-trace" or "ai-subagent" or "ai-task" or "ai-terminal" or "ai-test-results" or "ai-tool")
            sections.Add("API Reference");
        return new(id, ai ? "AI Elements" : "Components",
            "Preview", title, description, file, sections,
            build, RelatedPage: relatedPage) { Variants = variants };
    }

    static IReadOnlyList<GalleryPage> BuildComponents() =>
    [
        Preview("accordion", "Accordion", "Expand or collapse sections of content by selecting their headings.",
            "AccordionPreview.awaui", "navigation", (_, _) => new AccordionPreview()),
        Preview("alert", "Alert", "Draw attention to an important message without interrupting a task.",
            "AlertPreview.awaui", "cards", (_, _) => new AlertPreview()),
        Preview("alert-dialog", "Alert Dialog", "Ask for confirmation before continuing with an action.",
            "AlertDialogPreview.awaui", "overlays", (_, _) => new AlertDialogPreview()),
        Preview("aspect-ratio", "Aspect Ratio", "Keep media at a fixed width-to-height ratio as the container resizes.",
            "AspectRatioPreview.awaui", "cards", (_, _) => new AspectRatioPreview()),
        Preview("attachment", "Attachment", "Show a file, its size, and the status of an upload.",
            "AttachmentPreview.awaui", "ai", (_, _) => new AttachmentPreview()),
        Preview("avatar", "Avatar", "Display a profile image with initials as a fallback.",
            "AvatarPreview.awaui", "cards", (_, _) => new AvatarPreview()),
        Preview("badge", "Badge", "Highlight a label, status, or count.",
            "BadgePreview.awaui", "buttons", (_, _) => new BadgePreview()),
        Preview("breadcrumb", "Breadcrumb", "Show the path to the current page with links to its parents.",
            "BreadcrumbPreview.awaui", "navigation", (_, navigate) => new BreadcrumbPreview { Navigate = navigate }),
        Preview("bubble", "Bubble", "Group the contents of a single chat reply.",
            "BubblePreview.awaui", "ai", (_, _) => new BubblePreview()),
        Preview("button", "Button", "Trigger an action with a label, an icon, or both.",
            "ButtonPreview.awaui", "buttons", (_, _) => new ButtonPreview()),
        Preview("button-group", "Button Group", "Combine related buttons and menu triggers into a single control.",
            "ButtonGroupPreview.awaui", "buttons", (_, _) => new ButtonGroupPreview()),
        Preview("calendar", "Calendar", "Choose a date or jump to a different month or year.",
            "CalendarPreview.awaui", "data", (_, _) => new CalendarPreview()),
        Preview("card", "Card", "Arrange related information and actions in a bordered panel.",
            "CardPreview.awaui", "cards", (_, _) => new CardPreview()),
        Preview("carousel", "Carousel", "Move through a collection of slides with buttons or arrow keys.",
            "CarouselPreview.awaui", "data", (_, _) => new CarouselPreview()),
        Preview("chart", "Chart", "Switch between desktop and mobile traffic and hover over a day to see its total.",
            "ChartPreview.awaui", "charts-showcase", (_, _) => new ChartPreview()),
        Preview("checkbox", "Checkbox", "Turn an option on or off independently of other options.",
            "CheckboxPreview.awaui", "forms", (_, _) => new CheckboxPreview()),
        Preview("code-block", "Code Block", "Display formatted source code with line numbers and a copy action.",
            "CodeBlockPreview.awaui", "data", (_, _) => new CodeBlockPreview()),
        Preview("collapsible", "Collapsible", "Show or hide additional content with a single button.",
            "CollapsiblePreview.awaui", "navigation", (_, _) => new CollapsiblePreview()),
        Preview("combobox", "Combobox", "Search a list of options and select a matching value.",
            "ComboboxPreview.awaui", "forms", (_, _) => new ComboboxPreview()),
        Preview("command", "Command", "Filter commands and run a selection from the keyboard.",
            "CommandPreview.awaui", "overlays", (_, _) => new CommandPreview()),
        Preview("context-menu", "Context Menu", "Right-click the target to open a menu at the pointer.",
            "ContextMenuPreview.awaui", "overlays", (_, _) => new ContextMenuPreview()),
        Preview("data-table", "Data Table", "Filter, sort, select, and paginate rows or choose which columns to display.",
            "DataTablePreview.awaui", "data", (_, _) => new DataTablePreview()),
        Preview("date-picker", "Date Picker", "Choose a date from a calendar in a popover.",
            "DatePickerPreview.awaui", "forms", (_, _) => new DatePickerPreview()),
        Preview("dialog", "Dialog", "Edit a profile in a modal window over the current page.",
            "DialogPreview.awaui", "overlays", (_, _) => new DialogPreview()),
        Preview("direction", "Direction", "Set the reading direction for a group of controls.",
            "DirectionPreview.awaui", "layout-panels", (_, _) => new DirectionPreview()),
        Preview("drawer", "Drawer", "Adjust a daily goal in a panel that slides up from the bottom edge.",
            "DrawerPreview.awaui", "overlays", (_, _) => new DrawerPreview()),
        Preview("dropdown-menu", "Dropdown Menu", "Open a list of actions and nested menus from a button.",
            "DropdownMenuPreview.awaui", "overlays", (_, _) => new DropdownMenuPreview()),
        Preview("empty", "Empty", "Explain why a view has no content and offer a next step.",
            "EmptyPreview.awaui", "cards", (_, _) => new EmptyPreview()),
        Preview("field", "Field", "Combine labels, inputs, and descriptions into a form.",
            "FieldPreview.awaui", "forms", (toasts, _) => new FieldPreview { Toasts = toasts }),
        Preview("form", "Form", "Validate input on submission and show errors next to each field.",
            "FormPreview.awaui", "forms", (toasts, _) => new FormPreview { Toasts = toasts }),
        Preview("hover-card", "Hover Card", "Hover over a link to preview its content.",
            "HoverCardPreview.awaui", "overlays", (_, _) => new HoverCardPreview()),
        Preview("input", "Input", "Enter a single line of text.",
            "InputPreview.awaui", "forms", (_, _) => new InputPreview()),
        Preview("input-group", "Input Group", "Add text, icons, or actions to a text field.",
            "InputGroupPreview.awaui", "forms", (_, _) => new InputGroupPreview()),
        Preview("input-otp", "Input OTP", "Enter a one-time code across a group of connected slots.",
            "InputOTPPreview.awaui", "forms", (_, _) => new InputOTPPreview()),
        Preview("item", "Item", "Present an entry with a title, description, and optional actions.",
            "ItemPreview.awaui", "cards", (_, _) => new ItemPreview()),
        Preview("kbd", "Kbd", "Display a key or keyboard shortcut.",
            "KbdPreview.awaui", "buttons", (_, _) => new KbdPreview()),
        Preview("label", "Label", "Associate a text label with a form control.",
            "LabelPreview.awaui", "forms", (_, _) => new LabelPreview()),
        Preview("marker", "Marker", "Separate groups of messages in a conversation.",
            "MarkerPreview.awaui", "ai", (_, _) => new MarkerPreview()),
        Preview("menubar", "Menubar", "Access commands from a persistent row of desktop menus.",
            "MenubarPreview.awaui", "navigation", (_, _) => new MenubarPreview()),
        Preview("message", "Message", "Arrange the content and attachments of a conversation turn.",
            "MessagePreview.awaui", "ai", (_, _) => new MessagePreview()),
        Preview("message-scroller", "Message Scroller", "Scroll through messages and jump back to the latest reply.",
            "MessageScrollerPreview.awaui", "ai", (_, _) => new MessageScrollerPreview()),
        Preview("native-select", "Native Select", "Choose one status from a compact list.",
            "NativeSelectPreview.awaui", "forms", (_, _) => new NativeSelectPreview()),
        Preview("navigation-menu", "Navigation Menu", "Explore grouped links using a horizontal navigation bar.",
            "NavigationMenuPreview.awaui", "navigation", (_, navigate) => new NavigationMenuPreview { Navigate = navigate }),
        Preview("pagination", "Pagination", "Move between pages using numbered links and previous or next controls.",
            "PaginationPreview.awaui", "navigation", (_, _) => new PaginationPreview()),
        Preview("popover", "Popover", "Adjust settings in a floating panel anchored to a button.",
            "PopoverPreview.awaui", "overlays", (_, _) => new PopoverPreview()),
        Preview("progress", "Progress", "Show how much of a task has finished.",
            "ProgressPreview.awaui", "cards", (_, _) => new ProgressPreview()),
        Preview("questionnaire", "Questionnaire", "Collect single-choice, multiple-choice, and freeform responses.",
            "QuestionnairePreview.awaui", "ai-workflows", (toasts, _) => new QuestionnairePreview { Toasts = toasts }),
        Preview("radio-group", "Radio Group", "Select one option from a set of alternatives.",
            "RadioGroupPreview.awaui", "forms", (_, _) => new RadioGroupPreview()),
        Preview("resizable", "Resizable", "Drag a divider to resize adjacent panels.",
            "ResizablePreview.awaui", "layout-panels", (_, _) => new ResizablePreview()),
        Preview("scroll-area", "Scroll Area", "Scroll through a list inside a fixed viewport.",
            "ScrollAreaPreview.awaui", "navigation", (_, _) => new ScrollAreaPreview()),
        Preview("select", "Select", "Choose a value from a list opened by a trigger.",
            "SelectPreview.awaui", "forms", (_, _) => new SelectPreview()),
        Preview("separator", "Separator", "Divide sections horizontally or vertically.",
            "SeparatorPreview.awaui", "cards", (_, _) => new SeparatorPreview()),
        Preview("sheet", "Sheet", "Open a panel along the edge of the window.",
            "SheetPreview.awaui", "overlays", (_, _) => new SheetPreview()),
        Preview("sidebar", "Sidebar", "Switch views or collapse the navigation to icons.",
            "SidebarPreview.awaui", "layout-panels", (_, _) => new SidebarPreview()),
        Preview("skeleton", "Skeleton", "Reserve space for content while it loads.",
            "SkeletonPreview.awaui", "cards", (_, _) => new SkeletonPreview()),
        Preview("slider", "Slider", "Select a number by dragging the thumb along a track.",
            "SliderPreview.awaui", "forms", (_, _) => new SliderPreview()),
        Preview("sonner", "Sonner", "Show notifications with actions, status icons and custom positions.",
            "SonnerPreview.awaui", "overlays", (toasts, _) => new SonnerPreview { Toasts = toasts }),
        Preview("spinner", "Spinner", "Indicate that an operation is still in progress.",
            "SpinnerPreview.awaui", "cards", (_, _) => new SpinnerPreview()),
        Preview("switch", "Switch", "Toggle a setting between two states.",
            "SwitchPreview.awaui", "forms", (_, _) => new SwitchPreview()),
        Preview("table", "Table", "Display a list of invoices with column headings and a total.",
            "TablePreview.awaui", "data", (_, _) => new TablePreview()),
        Preview("tabs", "Tabs", "Switch between panels while keeping their controls in one place.",
            "TabsPreview.awaui", "navigation", (_, _) => new TabsPreview()),
        Preview("textarea", "Textarea", "Enter and edit multiple lines of text.",
            "TextareaPreview.awaui", "forms", (_, _) => new TextareaPreview()),
        Preview("toast", "Toast", "Show a brief notification without interrupting the current task.",
            "ToastPreview.awaui", "overlays", (toasts, _) => new ToastPreview { Toasts = toasts }),
        Preview("toggle", "Toggle", "Switch a button between pressed and unpressed states.",
            "TogglePreview.awaui", "buttons", (_, _) => new TogglePreview()),
        Preview("toggle-group", "Toggle Group", "Combine independent formatting options in a toolbar.",
            "ToggleGroupPreview.awaui", "buttons", (_, _) => new ToggleGroupPreview()),
        Preview("tooltip", "Tooltip", "Hover over or focus a button to show a short hint.",
            "TooltipPreview.awaui", "overlays", (_, _) => new TooltipPreview()),
        Preview("trace", "Trace", "Inspect the status and duration of individual steps.",
            "TracePreview.awaui", "ai", (_, _) => new TracePreview()),
        new("typography", "Components", "Typography", "Typography",
            "Styles for headings, paragraphs, blockquotes, lists, inline code, and supporting text scales.",
            "TypographyExample.awaui",
            ["Headings & Lead", "Body, Blockquote & Inline Code", "Lists & Text Scale"],
            (_, _) => new TypographyExample()),
    ];

    static IReadOnlyList<GalleryPage> BuildAiElements() =>
    [
        Preview("ai-artifact", "Artifact", "Review generated content and copy it to the clipboard.",
            "AiArtifactPreview.awaui", "ai", (_, _) => new AiArtifactPreview()),
        Preview("ai-chain-of-thought", "Chain of Thought", "Inspect the progress of a sequence of steps.",
            "AiChainofThoughtPreview.awaui", "ai-workflows", (_, _) => new AiChainofThoughtPreview()),
        Preview("ai-chat", "Chat", "Try the conversation layout with local sample replies.",
            "AiChatPreview.awaui", "ai", (_, _) => new AiChatPreview()),
        Preview("ai-checkpoint", "Checkpoint", "Return to a previous point in a conversation.",
            "AiCheckpointPreview.awaui", "ai-workflows", (_, _) => new AiCheckpointPreview()),
        Preview("ai-confirmation", "Confirmation", "Approve or reject a proposed action.",
            "AiConfirmationPreview.awaui", "ai-workflows", (_, _) => new AiConfirmationPreview()),
        Preview("ai-context", "Context", "Compare token usage with the available context window.",
            "AiContextPreview.awaui", "ai-workflows", (_, _) => new AiContextPreview()),
        Preview("ai-file-tree", "File Tree", "Expand a folder and select a file.",
            "AiFileTreePreview.awaui", "ai-workflows", (_, _) => new AiFileTreePreview()),
        Preview("ai-inline-citation", "Inline Citation", "Preview a reference without leaving the message.",
            "AiInlineCitationPreview.awaui", "ai", (_, _) => new AiInlineCitationPreview()),
        Preview("ai-message", "Message", "Arrange the content and attachments of a conversation turn.",
            "AiMessagePreview.awaui", "ai", (_, _) => new AiMessagePreview()),
        Preview("ai-message-actions", "Message Actions", "Copy a reply or rate its usefulness.",
            "AiMessageActionsPreview.awaui", "ai", (_, _) => new AiMessageActionsPreview()),
        Preview("ai-model-selector", "Model Selector", "Choose a model from a list of providers.",
            "AiModelSelectorPreview.awaui", "ai", (_, _) => new AiModelSelectorPreview()),
        Preview("ai-plan", "Plan", "Expand a plan to review tasks and checkpoints.",
            "AiPlanPreview.awaui", "ai-workflows", (_, _) => new AiPlanPreview()),
        Preview("ai-prompt-input", "Prompt Input", "Compose a message and press Enter to submit it locally.",
            "AiPromptInputPreview.awaui", "ai", (_, _) => new AiPromptInputPreview()),
        Preview("ai-queue", "Queue", "Track completed and pending tasks.",
            "AiQueuePreview.awaui", "ai-workflows", (_, _) => new AiQueuePreview()),
        Preview("ai-reasoning", "Reasoning", "Expand a summary to see more detail.",
            "AiReasoningPreview.awaui", "ai", (_, _) => new AiReasoningPreview()),
        Preview("ai-shimmer", "Shimmer", "Animate text while a response is pending.",
            "AiShimmerPreview.awaui", "ai", (_, _) => new AiShimmerPreview()),
        Preview("ai-sources", "Sources", "Review references for a response.",
            "AiSourcesPreview.awaui", "ai", (_, _) => new AiSourcesPreview()),
        Preview("ai-stack-trace", "Stack Trace", "Expand an error to inspect its stack frames.",
            "AiStackTracePreview.awaui", "ai-workflows", (_, _) => new AiStackTracePreview()),
        Preview("ai-subagent", "Subagent", "Show a delegated task and its status.",
            "AiSubagentPreview.awaui", "ai-workflows", (_, _) => new AiSubagentPreview()),
        Preview("ai-suggestion", "Suggestion", "Choose a prompt to start a conversation.",
            "AiSuggestionPreview.awaui", "ai", (_, _) => new AiSuggestionPreview()),
        Preview("ai-task", "Task", "Review the files associated with a task.",
            "AiTaskPreview.awaui", "ai-workflows", (_, _) => new AiTaskPreview()),
        Preview("ai-terminal", "Terminal", "Present command output in a terminal panel.",
            "AiTerminalPreview.awaui", "ai-workflows", (_, _) => new AiTerminalPreview()),
        Preview("ai-test-results", "Test Results", "Inspect the results and duration of individual tests.",
            "AiTestResultsPreview.awaui", "ai-workflows", (_, _) => new AiTestResultsPreview()),
        Preview("ai-tool", "Tool", "Inspect the input and output of a tool call.",
            "AiToolPreview.awaui", "ai-workflows", (_, _) => new AiToolPreview()),
    ];

    static IReadOnlyList<GalleryPage> BuildPages(
        IReadOnlyList<GalleryPage> components, IReadOnlyList<GalleryPage> aiElements) =>
    [
        // Get Started
        new("installation", "Get Started", "Docs", "Installation",
            "How to install dependencies and structure your app.",
            "InstallationDoc.awaui",
            ["Quick Start", "Add Package Reference", "Register Theme", "Start Building"],
            (_, navigate) => new InstallationDoc { Navigate = navigate }),

        new("introduction", "Get Started", "Docs", "Introduction",
            "New York v4 shadcn/ui components built natively for AwAUI with Tailwind CSS v4.",
            "IntroductionDoc.awaui",
            ["Design Principles", "Coverage Matrix", "Theme Tokens"],
            (_, navigate) => new IntroductionDoc { Navigate = navigate }),

        new("components", "Get Started", "Docs", "Components",
            "Browse the components available in AwAUI.Shadcn. Select a component to try it and view its source.",
            "ComponentsIndexDoc.awaui",
            ["Components", "AI Elements"],
            (_, navigate) => new ComponentsIndexDoc { Navigate = navigate }),

        .. components,
        .. aiElements,

        // Official Blocks & Charts
        new("blocks-dashboard", "Blocks", "Blocks", "Dashboard-01",
            "Official shadcn/ui v4 dashboard block: collapsible Icon Sidebar, KPI cards, interactive Area Chart, and DataTable with column visibility.",
            "BlocksDashboardExample.awaui",
            ["Dashboard-01", "Total Visitors", "Document Outline"],
            (toasts, _) => new BlocksDashboardExample { Toasts = toasts },
            Wide: true),

        new("blocks-auth", "Blocks", "Blocks", "Authentication Blocks",
            "Official Login-01 card, Login-02 split-screen sign-up, and OTP-01 two-factor verification flow.",
            "BlocksAuthExample.awaui",
            ["Login-01 (Minimal Auth Card)", "Login-02 (Split Screen Auth)", "OTP-01 (Two-Factor Verification)"],
            (toasts, _) => new BlocksAuthExample { Toasts = toasts }),

        new("charts-showcase", "Blocks", "Charts", "Charts Showcase",
            "Official shadcn/ui v4 charts: curved stacked Area, stacked Bar, curved Line, Donut, Radar, and composable tooltips.",
            "ChartsShowcaseExample.awaui",
            ["Interactive Area Chart (Curved & Stacked)", "Stacked Bar Chart", "Curved Line Chart", "Donut & Pie Chart", "Radar Chart", "Composable Tooltip & Legend Parts"],
            (_, _) => new ChartsShowcaseExample(),
            Wide: true),

        new("blocks-tasks-cards", "Blocks", "Blocks", "Tasks & Cards Grid",
            "Official shadcn/ui Cards examples (Team Members, Cookie Settings) and interactive Tasks tracker.",
            "BlocksTasksCardsExample.awaui",
            ["Team Members", "Cookie & Notification Settings", "Tasks Workspace"],
            (toasts, _) => new BlocksTasksCardsExample { Toasts = toasts },
            Wide: true),

        // Multi-component examples
        new("buttons", "Examples", "Basics", "Buttons & Badges",
            "Button variants & sizes, ButtonGroup, Badge, Toggle, ToggleGroup, and keyboard hints (Kbd).",
            "ButtonsExample.awaui",
            ["Button Variants & Sizes", "Button Group", "Badges, Toggle, Toggle Group & Kbd"],
            (toasts, _) => new ButtonsExample { Toasts = toasts }),

        new("cards", "Examples", "Display", "Cards, Alerts & Status",
            "Card composition, Alert, Avatar, AspectRatio, Item, Empty state, Separator, Progress, Skeleton, and Spinner.",
            "CardsExample.awaui",
            ["Workspace Deployment", "Alerts & Skeleton", "Item List", "Aspect Ratio", "Empty State"],
            (_, _) => new CardsExample()),

        new("forms", "Examples", "Forms", "Forms & Inputs",
            "Input, InputGroup, Label, Textarea, Checkbox, Switch, RadioGroup, Slider, Select, NativeSelect, Combobox, DatePicker, InputOTP, Field, and Form.",
            "FormsExample.awaui",
            ["Profile Settings", "Input Group & Native Select", "Combobox & Date Picker", "Field & Validated Form"],
            (toasts, _) => new FormsExample { Toasts = toasts }),

        new("overlays", "Examples", "Overlays", "Dialogs, Sheets & Menus",
            "Dialog, AlertDialog, Sheet, Drawer, Popover, HoverCard, Tooltip, DropdownMenu, ContextMenu, Command, and Sonner toasts.",
            "OverlaysExample.awaui",
            ["Dialogs, Alert Dialog, Sheet & Drawer", "Popover, Hover Card, Tooltip, Rich Menus & Sonner", "Command Palette"],
            (toasts, _) => new OverlaysExample { Toasts = toasts }),

        new("navigation", "Examples", "Navigation", "Tabs, Accordion & Menus",
            "Tabs, Accordion, Collapsible, Breadcrumb, Menubar, NavigationMenu, Pagination, and ScrollArea.",
            "NavigationExample.awaui",
            ["Tabs & Accordion", "Menubar & Navigation Menu", "Breadcrumb & Pagination", "Collapsible & Scroll Area"],
            (toasts, _) => new NavigationExample { Toasts = toasts }),

        new("data", "Examples", "Data", "DataTable, Charts & Calendar",
            "Sortable DataTable, semantic Table, SVG Charts, Calendar, Carousel, and syntax-ready CodeBlock.",
            "DataExample.awaui",
            ["Render Frame Times (SVG Chart)", "Release Schedule (Calendar)", "Packages (DataTable)", "Semantic Table", "Carousel", "Code Block"],
            (_, _) => new DataExample()),

        new("layout-panels", "Examples", "Layout", "Sidebar, Resizable & Direction",
            "Collapsible Sidebar layout, draggable Resizable panels, and scoped DirectionProvider (LTR / RTL).",
            "LayoutPanelsExample.awaui",
            ["Resizable Panels", "Sidebar Component", "Direction Provider"],
            (_, _) => new LayoutPanelsExample()),

        // AI Elements
        new("ai", "Examples", "AI Conversation", "AI Conversation & Elements",
            "Chat, Bubble, Message, MessageActions, MessageScroller, Attachment, Marker, PromptInput, Suggestions, ModelSelector, Reasoning, Sources, InlineCitation, Trace, Artifact, and Shimmer.",
            "AiExample.awaui",
            ["Execution Trace", "Artifact & Shimmer"],
            (toasts, _) => new AiExample { Toasts = toasts }),

        new("ai-workflows", "Examples", "AI Agents", "AI Workflows & Tools",
            "ChainOfThought, Tool, Plan, Confirmation, Checkpoint, AiContext, AiTask, Queue, FileTree, Terminal, StackTrace, TestResults, Subagent, and Questionnaire.",
            "AiWorkflowsExample.awaui",
            ["Chain of Thought & Tool Invocation", "Plan, Confirmation & Queue", "File Tree & Terminal", "Test Results, Subagent & Stack Trace", "Interactive Questionnaire"],
            (toasts, _) => new AiWorkflowsExample { Toasts = toasts }),

        // Extras
        new("tailwind", "Extras", "Tailwind v4", "Tailwind Playground",
            "Live Tailwind v4 utility compilation with TailwindRuntime.BindIncremental and AW2001 diagnostics.",
            "TailwindPlayground.awaui",
            ["Tailwind v4 Runtime Completion"],
            (_, _) => new TailwindPlayground()),

        new("glass", "Extras", "Effects", "Apple Glass & Transparency",
            "Liquid Glass backdrop-filter vibrancy, RGBA translucency, opacity layers, and mix-blend-mode stress test.",
            "GlassExample.awaui",
            [],
            (_, _) => new GlassExample()),
    ];

    static SidebarEntry Guide(string id, string label, string path) => new("docs:" + id, label, path);

    static IReadOnlyList<SidebarGroup> BuildSidebar(IReadOnlyList<GalleryPage> components,
        IReadOnlyList<GalleryPage> aiElements, IReadOnlyList<GalleryPage> pages) =>
    [
        new("Sections",
        [
            new("sec:introduction", "Introduction", "introduction"),
            new("sec:components", "Components", "components"),
            new("sec:ai", "AI Elements", "ai"),
            new("sec:installation", "Installation", "installation"),
            Guide("sec-theming", "Theming", "/docs/theming"),
            Guide("sec-cli", "CLI", "/docs/cli"),
            Guide("sec-typeset", "Typeset", "/docs/typeset"),
            Guide("sec-skills", "Skills", "/docs/skills"),
            Guide("sec-registry", "Registry", "/docs/registry"),
            Guide("sec-changelog", "Changelog", "/docs/changelog"),
        ]),
        new("Components", components.Select(p => new SidebarEntry("comp:" + p.Id, p.Title, p.Id)).ToArray()),
        new("AI Elements", aiElements.Select(p => new SidebarEntry("ai:" + p.Id[3..], p.Title, p.Id)).ToArray()),
        new("Get Started",
        [
            Guide("group-components-json", "components.json", "/docs/components-json"),
            Guide("group-package-imports", "Package Imports", "/docs/package-imports"),
            Guide("group-dark-mode", "Dark Mode", "/docs/dark-mode"),
            Guide("group-monorepo", "Monorepo", "/docs/monorepo"),
            Guide("group-javascript", "JavaScript", "/docs/javascript"),
            Guide("group-figma", "Figma", "/docs/figma"),
            Guide("group-legacy", "Legacy Docs", "/docs/legacy"),
        ]),
        new("@shadcn/react",
        [
            Guide("group-react-message-scroller", "Message Scroller", "/docs/react/message-scroller"),
            Guide("group-react-questionnaire", "Questionnaire", "/docs/react/questionnaire"),
        ]),
        new("@shadcn/helpers",
        [
            Guide("group-helpers-ai-sdk", "AI SDK", "/docs/helpers/ai-sdk"),
            Guide("group-helpers-tanstack-ai", "TanStack AI", "/docs/helpers/tanstack-ai"),
        ]),
        new("Forms",
        [
            Guide("group-forms-react-hook-form", "React Hook Form", "/docs/forms/react-hook-form"),
            Guide("group-forms-tanstack-form", "TanStack Form", "/docs/forms/tanstack-form"),
            Guide("group-forms-formisch", "Formisch", "/docs/forms/formisch"),
        ]),
        new("Utilities",
        [
            Guide("group-utils-scroll-fade", "scroll-fade", "/docs/utils/scroll-fade"),
            Guide("group-utils-shimmer", "shimmer", "/docs/utils/shimmer"),
        ]),
        new("Registry",
        [
            Guide("group-registry-getting-started", "Getting Started", "/docs/registry/getting-started"),
            Guide("group-registry-github", "GitHub Registries", "/docs/registry/github"),
            Guide("group-registry-registry-index", "Registry Directory", "/docs/registry/registry-index"),
            Guide("group-registry-health", "Registry Health", "/docs/registry/health"),
            Guide("group-registry-examples", "Examples", "/docs/registry/examples"),
            Guide("group-registry-namespace", "Namespaces", "/docs/registry/namespace"),
            Guide("group-registry-authentication", "Authentication", "/docs/registry/authentication"),
            Guide("group-registry-dynamic-search", "Dynamic Search", "/docs/registry/dynamic-search"),
            Guide("group-registry-mcp", "MCP Server", "/docs/registry/mcp"),
            Guide("group-registry-open-in-v0", "Open in v0", "/docs/registry/open-in-v0"),
            Guide("group-registry-faq", "FAQ", "/docs/registry/faq"),
            Guide("group-registry-api-reference", "API Reference", "/docs/registry/api-reference"),
            Guide("group-registry-registry-json", "registry.json", "/docs/registry/registry-json"),
            Guide("group-registry-registry-item-json", "registry-item.json", "/docs/registry/registry-item-json"),
        ]),
        new("Blocks",
        [
            new("blk:dashboard", "Dashboard-01", "blocks-dashboard"),
            new("blk:auth", "Auth & OTP", "blocks-auth"),
            new("blk:charts", "Charts Showcase", "charts-showcase"),
            new("blk:tasks-cards", "Tasks & Cards", "blocks-tasks-cards"),
        ]),
        new("Examples", pages.Where(p => p.Group == "Examples" && p.Id != "ai")
            .Select(p => new SidebarEntry("ex:" + p.Id, p.Title, p.Id)).ToArray()),
        new("Extras",
        [
            new("sec:tailwind", "Tailwind Playground", "tailwind"),
            new("sec:glass", "Glass Effects", "glass"),
        ]),
    ];

    static readonly ConcurrentDictionary<string, string> s_sourceCache = new(StringComparer.Ordinal);

#if DEBUG
    // The runtime updates methods but does not re-run static initializers or replace resources.
    public static void ClearCache(Type[]? updatedTypes)
    {
        Interlocked.Exchange(ref s_catalog, null);
        s_sourceCache.Clear();
        GalleryImages.ClearCache();
    }

    static string? LiveSource(string name, [System.Runtime.CompilerServices.CallerFilePath] string file = "")
    {
        if (!AwAUI.UI.HotReload.HotReloadFeature.IsEnabled || Path.GetFileName(name) != name ||
            !name.EndsWith(".awaui", StringComparison.Ordinal) || Path.GetDirectoryName(file) is not { } directory)
            return null;
        var path = Path.Combine(directory, "Examples",
            name.StartsWith("Demo", StringComparison.Ordinal) ? "Variants" : "", name);
        try { return File.Exists(path) ? File.ReadAllText(path).TrimEnd() : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
#endif

    public static string ReadSource(string fileName) =>
        s_sourceCache.GetOrAdd(fileName, static name =>
        {
#if DEBUG
            if (LiveSource(name) is { } live) return live;
#endif
            string resourceName = "ShadcnGallery.Examples." + name;
            using var stream = typeof(GalleryCatalog).Assembly.GetManifestResourceStream(resourceName);
            if (stream is null) return $"// Source resource not found: {resourceName}";
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().TrimEnd();
        });

    static IReadOnlyList<GalleryPageGroup> BuildGroups(IReadOnlyList<GalleryPage> pages)
    {
        var order = new List<string>();
        var map = new Dictionary<string, List<GalleryPage>>(StringComparer.Ordinal);
        foreach (var page in pages)
        {
            if (!map.TryGetValue(page.Group, out var list))
            {
                list = [];
                map[page.Group] = list;
                order.Add(page.Group);
            }
            list.Add(page);
        }
        return order.Select(name => new GalleryPageGroup(name, map[name])).ToArray();
    }
}
