using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using AwAUI.Shadcn;
using AwAUI.UI;
using ShadcnGallery.Examples;

namespace ShadcnGallery;

/// <summary>AOT 友好的静态页面元数据：同时绑定真实组件工厂与同源 .awaui 嵌入资源名。</summary>
public sealed record GalleryPage(
    string Id,
    string Category,
    string Title,
    string Description,
    string SourceFile,
    Func<ToastStore, Node> Build);

public static class GalleryCatalog
{
    public static readonly IReadOnlyList<GalleryPage> Pages =
    [
        new("buttons", "Basics", "Buttons & Badges",
            "Button variants & sizes, Badge, Toggle, ToggleGroup, and keyboard hints (Kbd).",
            "ButtonsExample.awaui",
            toasts => new ButtonsExample { Toasts = toasts }),

        new("cards", "Display", "Cards, Alerts & Status",
            "Card composition, Alert variants, Avatar, Separator, Progress, Skeleton, Spinner, and Empty state.",
            "CardsExample.awaui",
            _ => new CardsExample()),

        new("forms", "Forms", "Forms & Inputs",
            "Input, Label, Textarea, Checkbox, Switch, RadioGroup, Slider, Select, and InputOTP.",
            "FormsExample.awaui",
            toasts => new FormsExample { Toasts = toasts }),

        new("overlays", "Overlays", "Dialogs, Sheets & Menus",
            "Modal Dialog, AlertDialog, slide-out Sheet, Popover, Tooltip, DropdownMenu, and Sonner toasts.",
            "OverlaysExample.awaui",
            toasts => new OverlaysExample { Toasts = toasts }),

        new("navigation", "Layout", "Tabs, Accordion & Navigation",
            "Tabs, Accordion, Collapsible, Breadcrumb, and ScrollArea.",
            "NavigationExample.awaui",
            _ => new NavigationExample()),

        new("data", "Data", "DataTable, Charts & Calendar",
            "Sortable/filterable DataTable, SVG Charts (Bar / Line), Calendar, and CodeBlock.",
            "DataExample.awaui",
            _ => new DataExample()),

        new("ai", "AI Elements", "AI Conversation & Trace",
            "Bubble, Message, Attachment, and execution Trace components for AI interfaces.",
            "AiExample.awaui",
            _ => new AiExample()),

        new("tailwind", "Tailwind v4", "Tailwind Runtime Playground",
            "Live Tailwind v4 utility compilation with TailwindRuntime.BindIncremental and AW2001 diagnostics.",
            "TailwindPlayground.awaui",
            _ => new TailwindPlayground()),

        new("glass", "Effects", "Apple Glass & Transparency",
            "Liquid Glass backdrop-filter vibrancy, RGBA translucency, opacity layers, and mix-blend-mode stress test.",
            "GlassExample.awaui",
            _ => new GlassExample()),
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
}
