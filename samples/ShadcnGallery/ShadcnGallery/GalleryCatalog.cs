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

public sealed record SidebarEntry(string Key, string Label, string PageId, string? Anchor = null);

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
            "Complete directory of all 67 core shadcn/ui components and 24 AI Elements in AwAUI.Shadcn.",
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
            ["Interactive Area Chart (Curved & Stacked)", "Stacked Bar Chart", "Curved Line Chart", "Donut & Pie Chart", "Radar Chart", "Composable Tooltip & Legend Parts"],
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
            ["Button Variants & Sizes", "Button Group", "Badges, Toggle, Toggle Group & Kbd"],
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
            ["Render Frame Times (SVG Chart)", "Release Schedule (Calendar)", "Packages (DataTable)", "Semantic Table", "Carousel", "Code Block"],
            (_, _) => new DataExample()),

        new("layout-panels", "Components", "Layout", "Sidebar, Resizable & Direction",
            "Collapsible Sidebar layout, draggable Resizable panels, and scoped DirectionProvider (LTR / RTL).",
            "LayoutPanelsExample.awaui",
            ["Resizable Panels", "Sidebar Component", "Direction Provider"],
            (_, _) => new LayoutPanelsExample()),

        new("typography", "Components", "Typography", "Typography",
            "Styles for headings, paragraphs, blockquotes, lists, inline code, and supporting text scales.",
            "TypographyExample.awaui",
            ["Headings & Lead", "Body, Blockquote & Inline Code", "Lists & Text Scale"],
            (_, _) => new TypographyExample()),

        // AI Elements
        new("ai", "AI Elements", "AI Conversation", "AI Conversation & Elements",
            "Chat, Bubble, Message, MessageActions, MessageScroller, Attachment, Marker, PromptInput, Suggestions, ModelSelector, Reasoning, Sources, InlineCitation, Trace, Artifact, and Shimmer.",
            "AiExample.awaui",
            ["Execution Trace", "Artifact & Shimmer"],
            (toasts, _) => new AiExample { Toasts = toasts }),

        new("ai-workflows", "AI Elements", "AI Agents", "AI Workflows & Tools",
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

    public static readonly IReadOnlyList<GalleryPageGroup> GroupedPages = BuildGroups(Pages);

    /// <summary>Official shadcn/ui documentation sidebar hierarchy (Sections, Blocks, 67 Components, 24 AI Elements).</summary>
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
            new("comp:accordion", "Accordion", "navigation", "Tabs & Accordion"),
            new("comp:alert", "Alert", "cards", "Alerts & Skeleton"),
            new("comp:alert-dialog", "Alert Dialog", "overlays", "Dialogs, Alert Dialog, Sheet & Drawer"),
            new("comp:aspect-ratio", "Aspect Ratio", "cards", "Aspect Ratio"),
            new("comp:attachment", "Attachment", "ai"),
            new("comp:avatar", "Avatar", "cards", "Workspace Deployment"),
            new("comp:badge", "Badge", "buttons", "Badges, Toggle, Toggle Group & Kbd"),
            new("comp:breadcrumb", "Breadcrumb", "navigation", "Breadcrumb & Pagination"),
            new("comp:bubble", "Bubble", "ai"),
            new("comp:button", "Button", "buttons", "Button Variants & Sizes"),
            new("comp:button-group", "Button Group", "buttons", "Button Group"),
            new("comp:calendar", "Calendar", "data", "Release Schedule (Calendar)"),
            new("comp:card", "Card", "cards", "Workspace Deployment"),
            new("comp:carousel", "Carousel", "data", "Carousel"),
            new("comp:chart", "Chart", "charts-showcase", "Interactive Area Chart (Curved & Stacked)"),
            new("comp:checkbox", "Checkbox", "forms", "Profile Settings"),
            new("comp:code-block", "Code Block", "data", "Code Block"),
            new("comp:collapsible", "Collapsible", "navigation", "Collapsible & Scroll Area"),
            new("comp:combobox", "Combobox", "forms", "Combobox & Date Picker"),
            new("comp:command", "Command", "overlays", "Command Palette"),
            new("comp:context-menu", "Context Menu", "overlays", "Popover, Hover Card, Tooltip, Rich Menus & Sonner"),
            new("comp:data-table", "Data Table", "data", "Packages (DataTable)"),
            new("comp:date-picker", "Date Picker", "forms", "Combobox & Date Picker"),
            new("comp:dialog", "Dialog", "overlays", "Dialogs, Alert Dialog, Sheet & Drawer"),
            new("comp:direction", "Direction", "layout-panels", "Direction Provider"),
            new("comp:drawer", "Drawer", "overlays", "Dialogs, Alert Dialog, Sheet & Drawer"),
            new("comp:dropdown-menu", "Dropdown Menu", "overlays", "Popover, Hover Card, Tooltip, Rich Menus & Sonner"),
            new("comp:empty", "Empty", "cards", "Empty State"),
            new("comp:field", "Field", "forms", "Field & Validated Form"),
            new("comp:form", "Form", "forms", "Field & Validated Form"),
            new("comp:hover-card", "Hover Card", "overlays", "Popover, Hover Card, Tooltip, Rich Menus & Sonner"),
            new("comp:input", "Input", "forms", "Profile Settings"),
            new("comp:input-group", "Input Group", "forms", "Input Group & Native Select"),
            new("comp:input-otp", "Input OTP", "forms", "Profile Settings"),
            new("comp:item", "Item", "cards", "Item List"),
            new("comp:kbd", "Kbd", "buttons", "Badges, Toggle, Toggle Group & Kbd"),
            new("comp:label", "Label", "forms", "Profile Settings"),
            new("comp:marker", "Marker", "ai"),
            new("comp:menubar", "Menubar", "navigation", "Menubar & Navigation Menu"),
            new("comp:message", "Message", "ai"),
            new("comp:message-scroller", "Message Scroller", "ai"),
            new("comp:native-select", "Native Select", "forms", "Input Group & Native Select"),
            new("comp:navigation-menu", "Navigation Menu", "navigation", "Menubar & Navigation Menu"),
            new("comp:pagination", "Pagination", "navigation", "Breadcrumb & Pagination"),
            new("comp:popover", "Popover", "overlays", "Popover, Hover Card, Tooltip, Rich Menus & Sonner"),
            new("comp:progress", "Progress", "cards", "Workspace Deployment"),
            new("comp:questionnaire", "Questionnaire", "ai-workflows", "Interactive Questionnaire"),
            new("comp:radio-group", "Radio Group", "forms", "Profile Settings"),
            new("comp:resizable", "Resizable", "layout-panels", "Resizable Panels"),
            new("comp:scroll-area", "Scroll Area", "navigation", "Collapsible & Scroll Area"),
            new("comp:select", "Select", "forms", "Profile Settings"),
            new("comp:separator", "Separator", "cards", "Workspace Deployment"),
            new("comp:sheet", "Sheet", "overlays", "Dialogs, Alert Dialog, Sheet & Drawer"),
            new("comp:sidebar", "Sidebar", "layout-panels", "Sidebar Component"),
            new("comp:skeleton", "Skeleton", "cards", "Alerts & Skeleton"),
            new("comp:slider", "Slider", "forms", "Profile Settings"),
            new("comp:spinner", "Spinner", "cards", "Workspace Deployment"),
            new("comp:switch", "Switch", "forms", "Profile Settings"),
            new("comp:table", "Table", "data", "Semantic Table"),
            new("comp:tabs", "Tabs", "navigation", "Tabs & Accordion"),
            new("comp:textarea", "Textarea", "forms", "Profile Settings"),
            new("comp:toast", "Toast", "overlays", "Popover, Hover Card, Tooltip, Rich Menus & Sonner"),
            new("comp:toggle", "Toggle", "buttons", "Badges, Toggle, Toggle Group & Kbd"),
            new("comp:toggle-group", "Toggle Group", "buttons", "Badges, Toggle, Toggle Group & Kbd"),
            new("comp:tooltip", "Tooltip", "overlays", "Popover, Hover Card, Tooltip, Rich Menus & Sonner"),
            new("comp:trace", "Trace", "ai", "Execution Trace"),
            new("comp:typography", "Typography", "typography", "Headings & Lead"),
        ]),
        new("AI Elements",
        [
            new("ai:intro", "Introduction", "ai"),
            new("ai:artifact", "Artifact", "ai", "Artifact & Shimmer"),
            new("ai:chain-of-thought", "Chain of Thought", "ai-workflows", "Chain of Thought & Tool Invocation"),
            new("ai:chat", "Chat", "ai"),
            new("ai:checkpoint", "Checkpoint", "ai-workflows", "Plan, Confirmation & Queue"),
            new("ai:confirmation", "Confirmation", "ai-workflows", "Plan, Confirmation & Queue"),
            new("ai:context", "Context", "ai-workflows", "Plan, Confirmation & Queue"),
            new("ai:file-tree", "File Tree", "ai-workflows", "File Tree & Terminal"),
            new("ai:inline-citation", "Inline Citation", "ai"),
            new("ai:message", "Message", "ai"),
            new("ai:message-actions", "Message Actions", "ai"),
            new("ai:model-selector", "Model Selector", "ai"),
            new("ai:plan", "Plan", "ai-workflows", "Plan, Confirmation & Queue"),
            new("ai:prompt-input", "Prompt Input", "ai"),
            new("ai:queue", "Queue", "ai-workflows", "Plan, Confirmation & Queue"),
            new("ai:reasoning", "Reasoning", "ai"),
            new("ai:shimmer", "Shimmer", "ai", "Artifact & Shimmer"),
            new("ai:sources", "Sources", "ai"),
            new("ai:stack-trace", "Stack Trace", "ai-workflows", "Test Results, Subagent & Stack Trace"),
            new("ai:subagent", "Subagent", "ai-workflows", "Test Results, Subagent & Stack Trace"),
            new("ai:suggestion", "Suggestion", "ai"),
            new("ai:task", "Task", "ai-workflows", "Plan, Confirmation & Queue"),
            new("ai:terminal", "Terminal", "ai-workflows", "File Tree & Terminal"),
            new("ai:test-results", "Test Results", "ai-workflows", "Test Results, Subagent & Stack Trace"),
            new("ai:tool", "Tool", "ai-workflows", "Chain of Thought & Tool Invocation"),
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
