using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AwAUI.Shadcn;
using AwAUI.UI;
using ShadcnGallery.Examples;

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
    bool Wide = false);

public sealed record GalleryPageGroup(string Name, IReadOnlyList<GalleryPage> Pages);

public sealed record SidebarEntry(string Key, string Label, string PageId);

public sealed record SidebarGroup(string Name, IReadOnlyList<SidebarEntry> Items);

public static class GalleryCatalog
{
    public static readonly IReadOnlyList<GalleryPage> Pages =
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
            "Complete directory of all 67 core shadcn/ui components and 21 AI Elements in AwAUI.Shadcn.",
            "ComponentsIndexDoc.awaui",
            ["Core Components (67)", "AI Elements (21)"],
            (_, navigate) => new ComponentsIndexDoc { Navigate = navigate }),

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
            ["Interactive Area Chart (Curved & Stacked)", "Stacked Bar Chart", "Donut Chart", "Radar Chart", "Composable Tooltip & Legend Parts"],
            (_, _) => new ChartsShowcaseExample(),
            Wide: true),

        new("blocks-tasks-cards", "Blocks", "Blocks", "Tasks & Cards Grid",
            "Official shadcn/ui Cards examples (Team Members, Cookie Settings) and interactive Tasks tracker.",
            "BlocksTasksCardsExample.awaui",
            ["Team Members", "Cookie & Notification Settings", "Tasks Workspace"],
            (toasts, _) => new BlocksTasksCardsExample { Toasts = toasts },
            Wide: true),

        // Components
        new("buttons", "Components", "Basics", "Buttons & Badges",
            "Button variants & sizes, ButtonGroup, Badge, Toggle, ToggleGroup, and keyboard hints (Kbd).",
            "ButtonsExample.awaui",
            ["Button Variants & Sizes", "Button Group", "Badges & Kbd", "Toggle & Toggle Group"],
            (toasts, _) => new ButtonsExample { Toasts = toasts }),

        new("cards", "Components", "Display", "Cards, Alerts & Status",
            "Card composition, Alert, Avatar, AspectRatio, Item, Empty state, Separator, Progress, Skeleton, and Spinner.",
            "CardsExample.awaui",
            ["Workspace Deployment", "Alerts & Skeleton", "Item List", "Aspect Ratio", "Empty State"],
            (_, _) => new CardsExample()),

        new("forms", "Components", "Forms", "Forms & Inputs",
            "Input, InputGroup, Label, Textarea, Checkbox, Switch, RadioGroup, Slider, Select, NativeSelect, Combobox, DatePicker, InputOTP, Field, and Form.",
            "FormsExample.awaui",
            ["Profile Settings", "Input Group & Native Select", "Combobox & Date Picker", "Field & Validated Form"],
            (toasts, _) => new FormsExample { Toasts = toasts }),

        new("overlays", "Components", "Overlays", "Dialogs, Sheets & Menus",
            "Dialog, AlertDialog, Sheet, Drawer, Popover, HoverCard, Tooltip, DropdownMenu, ContextMenu, Command, and Sonner toasts.",
            "OverlaysExample.awaui",
            ["Dialogs, Alert Dialog, Sheet & Drawer", "Popover, Hover Card, Tooltip, Rich Menus & Sonner", "Command Palette"],
            (toasts, _) => new OverlaysExample { Toasts = toasts }),

        new("navigation", "Components", "Navigation", "Tabs, Accordion & Menus",
            "Tabs, Accordion, Collapsible, Breadcrumb, Menubar, NavigationMenu, Pagination, and ScrollArea.",
            "NavigationExample.awaui",
            ["Tabs & Accordion", "Menubar & Navigation Menu", "Breadcrumb & Pagination", "Collapsible & Scroll Area"],
            (toasts, _) => new NavigationExample { Toasts = toasts }),

        new("data", "Components", "Data", "DataTable, Charts & Calendar",
            "Sortable DataTable, semantic Table, SVG Charts, Calendar, Carousel, and syntax-ready CodeBlock.",
            "DataExample.awaui",
            ["Render Frame Times (SVG Chart)", "Packages (DataTable)", "Semantic Table", "Carousel", "Code Block"],
            (_, _) => new DataExample()),

        new("layout-panels", "Components", "Layout", "Sidebar, Resizable & Direction",
            "Collapsible Sidebar layout, draggable Resizable panels, and scoped DirectionProvider (LTR / RTL).",
            "LayoutPanelsExample.awaui",
            ["Resizable Panels", "Sidebar Component", "Direction Provider"],
            (_, _) => new LayoutPanelsExample()),

        new("typography", "Components", "Typography", "Typography",
            "Styles for headings, paragraphs, blockquotes, lists, inline code, and supporting text scales.",
            "TypographyExample.awaui",
            ["Headings & Lead", "Body, Blockquote & Code", "Lists & Text Scale"],
            (_, _) => new TypographyExample()),

        // AI Elements
        new("ai", "AI Elements", "AI Conversation", "AI Conversation & Elements",
            "Chat, Bubble, Message, MessageScroller, Attachment, Marker, PromptInput, Suggestions, ModelSelector, Reasoning, Sources, InlineCitation, and Trace.",
            "AiExample.awaui",
            ["AwAUI Assistant", "Execution Trace"],
            (toasts, _) => new AiExample { Toasts = toasts }),

        new("ai-workflows", "AI Elements", "AI Agents", "AI Workflows & Tools",
            "ChainOfThought, Tool, Plan, Confirmation, Checkpoint, AiContext, AiTask, Queue, FileTree, Terminal, StackTrace, TestResults, Subagent, and Questionnaire.",
            "AiWorkflowsExample.awaui",
            ["Chain of Thought & Tool", "Plan, Confirmation & Queue", "File Tree & Terminal", "Diagnostics & Questionnaire"],
            (toasts, _) => new AiWorkflowsExample { Toasts = toasts }),

        // Extras
        new("tailwind", "Extras", "Tailwind v4", "Tailwind Playground",
            "Live Tailwind v4 utility compilation with TailwindRuntime.BindIncremental and AW2001 diagnostics.",
            "TailwindPlayground.awaui",
            ["Utility Editor", "Live Preview", "Diagnostics"],
            (_, _) => new TailwindPlayground()),

        new("glass", "Extras", "Effects", "Apple Glass & Transparency",
            "Liquid Glass backdrop-filter vibrancy, RGBA translucency, opacity layers, and mix-blend-mode stress test.",
            "GlassExample.awaui",
            ["Liquid Glass", "Opacity Layers", "Mix Blend Modes"],
            (_, _) => new GlassExample()),
    ];

    public static readonly IReadOnlyList<GalleryPageGroup> GroupedPages = BuildGroups(Pages);

    /// <summary>Official shadcn/ui documentation sidebar hierarchy (Sections, Blocks, 67 Components, 21 AI Elements).</summary>
    public static readonly IReadOnlyList<SidebarGroup> SidebarGroups =
    [
        new("Sections",
        [
            new("sec:introduction", "Introduction", "introduction"),
            new("sec:components", "Components", "components"),
            new("sec:ai", "AI Elements", "ai"),
            new("sec:installation", "Installation", "installation"),
            new("sec:typography", "Typography", "typography"),
            new("sec:tailwind", "Tailwind Playground", "tailwind"),
            new("sec:glass", "Glass Effects", "glass"),
        ]),
        new("Blocks",
        [
            new("blk:dashboard", "Dashboard-01", "blocks-dashboard"),
            new("blk:auth", "Auth & OTP", "blocks-auth"),
            new("blk:charts", "Charts Showcase", "charts-showcase"),
            new("blk:tasks-cards", "Tasks & Cards", "blocks-tasks-cards"),
        ]),
        new("Components",
        [
            new("comp:accordion", "Accordion", "navigation"),
            new("comp:alert", "Alert", "cards"),
            new("comp:alert-dialog", "Alert Dialog", "overlays"),
            new("comp:aspect-ratio", "Aspect Ratio", "cards"),
            new("comp:attachment", "Attachment", "ai"),
            new("comp:avatar", "Avatar", "cards"),
            new("comp:badge", "Badge", "buttons"),
            new("comp:breadcrumb", "Breadcrumb", "navigation"),
            new("comp:bubble", "Bubble", "ai"),
            new("comp:button", "Button", "buttons"),
            new("comp:button-group", "Button Group", "buttons"),
            new("comp:calendar", "Calendar", "data"),
            new("comp:card", "Card", "cards"),
            new("comp:carousel", "Carousel", "data"),
            new("comp:chart", "Chart", "charts-showcase"),
            new("comp:checkbox", "Checkbox", "forms"),
            new("comp:code-block", "Code Block", "data"),
            new("comp:collapsible", "Collapsible", "navigation"),
            new("comp:combobox", "Combobox", "forms"),
            new("comp:command", "Command", "overlays"),
            new("comp:context-menu", "Context Menu", "overlays"),
            new("comp:data-table", "Data Table", "data"),
            new("comp:date-picker", "Date Picker", "forms"),
            new("comp:dialog", "Dialog", "overlays"),
            new("comp:direction", "Direction", "layout-panels"),
            new("comp:drawer", "Drawer", "overlays"),
            new("comp:dropdown-menu", "Dropdown Menu", "overlays"),
            new("comp:empty", "Empty", "cards"),
            new("comp:field", "Field", "forms"),
            new("comp:form", "Form", "forms"),
            new("comp:hover-card", "Hover Card", "overlays"),
            new("comp:input", "Input", "forms"),
            new("comp:input-group", "Input Group", "forms"),
            new("comp:input-otp", "Input OTP", "forms"),
            new("comp:item", "Item", "cards"),
            new("comp:kbd", "Kbd", "buttons"),
            new("comp:label", "Label", "forms"),
            new("comp:marker", "Marker", "ai"),
            new("comp:menubar", "Menubar", "navigation"),
            new("comp:message", "Message", "ai"),
            new("comp:message-scroller", "Message Scroller", "ai"),
            new("comp:native-select", "Native Select", "forms"),
            new("comp:navigation-menu", "Navigation Menu", "navigation"),
            new("comp:pagination", "Pagination", "navigation"),
            new("comp:popover", "Popover", "overlays"),
            new("comp:progress", "Progress", "cards"),
            new("comp:questionnaire", "Questionnaire", "ai-workflows"),
            new("comp:radio-group", "Radio Group", "forms"),
            new("comp:resizable", "Resizable", "layout-panels"),
            new("comp:scroll-area", "Scroll Area", "navigation"),
            new("comp:select", "Select", "forms"),
            new("comp:separator", "Separator", "cards"),
            new("comp:sheet", "Sheet", "overlays"),
            new("comp:sidebar", "Sidebar", "layout-panels"),
            new("comp:skeleton", "Skeleton", "cards"),
            new("comp:slider", "Slider", "forms"),
            new("comp:spinner", "Spinner", "cards"),
            new("comp:switch", "Switch", "forms"),
            new("comp:table", "Table", "data"),
            new("comp:tabs", "Tabs", "navigation"),
            new("comp:textarea", "Textarea", "forms"),
            new("comp:toast", "Toast", "overlays"),
            new("comp:toggle", "Toggle", "buttons"),
            new("comp:toggle-group", "Toggle Group", "buttons"),
            new("comp:tooltip", "Tooltip", "overlays"),
            new("comp:trace", "Trace", "ai"),
            new("comp:typography", "Typography", "typography"),
        ]),
        new("AI Elements",
        [
            new("ai:intro", "Introduction", "ai"),
            new("ai:chain-of-thought", "Chain of Thought", "ai-workflows"),
            new("ai:chat", "Chat", "ai"),
            new("ai:checkpoint", "Checkpoint", "ai-workflows"),
            new("ai:confirmation", "Confirmation", "ai-workflows"),
            new("ai:context", "Context", "ai-workflows"),
            new("ai:file-tree", "File Tree", "ai-workflows"),
            new("ai:inline-citation", "Inline Citation", "ai"),
            new("ai:message", "Message", "ai"),
            new("ai:model-selector", "Model Selector", "ai"),
            new("ai:plan", "Plan", "ai-workflows"),
            new("ai:prompt-input", "Prompt Input", "ai"),
            new("ai:queue", "Queue", "ai-workflows"),
            new("ai:reasoning", "Reasoning", "ai"),
            new("ai:sources", "Sources", "ai"),
            new("ai:stack-trace", "Stack Trace", "ai-workflows"),
            new("ai:subagent", "Subagent", "ai-workflows"),
            new("ai:suggestion", "Suggestion", "ai"),
            new("ai:task", "Task", "ai-workflows"),
            new("ai:terminal", "Terminal", "ai-workflows"),
            new("ai:test-results", "Test Results", "ai-workflows"),
            new("ai:tool", "Tool", "ai-workflows"),
        ]),
    ];

    static readonly ConcurrentDictionary<string, string> s_sourceCache = new(StringComparer.Ordinal);

    public static string ReadSource(string fileName) =>
        s_sourceCache.GetOrAdd(fileName, static name =>
        {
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
