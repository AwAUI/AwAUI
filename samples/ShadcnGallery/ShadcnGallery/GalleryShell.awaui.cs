using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;

namespace ShadcnGallery;

public partial class GalleryShell
{
    const string PageInstallation = "installation";
    const string PageIntroduction = "introduction";
    const string PageComponents = "components";
    const string PageBlocksDashboard = "blocks-dashboard";
    const string PageChartsShowcase = "charts-showcase";
    const string PageAi = "ai";
    const string PageData = "data";
    const string PageTypography = "typography";
    const string PageTailwind = "tailwind";

    sealed record BaseOption(ShadcnBaseColor Value, string Label);
    sealed record AccentOption(ShadcnAccentColor Value, string Label, string Swatch);
    sealed record RadiusOption(ShadcnRadius Value, string Label);

    static readonly IReadOnlyList<BaseOption> BaseColorOptions =
    [
        new(ShadcnBaseColor.Neutral, "Neutral"),
        new(ShadcnBaseColor.Zinc, "Zinc"),
        new(ShadcnBaseColor.Slate, "Slate"),
        new(ShadcnBaseColor.Stone, "Stone"),
        new(ShadcnBaseColor.Gray, "Gray"),
    ];

    static readonly IReadOnlyList<AccentOption> AccentColorOptions =
    [
        new(ShadcnAccentColor.Default, "Default", "var(--foreground)"),
        new(ShadcnAccentColor.Red, "Red", "oklch(0.577 0.245 27.325)"),
        new(ShadcnAccentColor.Rose, "Rose", "oklch(0.645 0.246 16.439)"),
        new(ShadcnAccentColor.Orange, "Orange", "oklch(0.705 0.213 47.604)"),
        new(ShadcnAccentColor.Green, "Green", "oklch(0.723 0.219 149.579)"),
        new(ShadcnAccentColor.Blue, "Blue", "oklch(0.623 0.214 259.815)"),
        new(ShadcnAccentColor.Yellow, "Yellow", "oklch(0.795 0.184 86.047)"),
        new(ShadcnAccentColor.Violet, "Violet", "oklch(0.606 0.25 292.717)"),
    ];

    static readonly IReadOnlyList<RadiusOption> RadiusOptions =
    [
        new(ShadcnRadius.None, "0"),
        new(ShadcnRadius.Sm, "0.3"),
        new(ShadcnRadius.Md, "0.5"),
        new(ShadcnRadius.Default, "0.625"),
        new(ShadcnRadius.Lg, "0.75"),
        new(ShadcnRadius.Xl, "1.0"),
    ];

    readonly State<string?> _pageId = new((string?)null);
    readonly State<string?> _selectedSidebarKey = new((string?)null);
    readonly State<string?> _activeSection = new((string?)null);
    readonly State<bool?> _dark = new((bool?)null);
    readonly State<bool?> _rtl = new((bool?)null);
    readonly State<ShadcnBaseColor> _baseColor = new(ShadcnBaseColor.Neutral);
    readonly State<ShadcnAccentColor> _accentColor = new(ShadcnAccentColor.Default);
    readonly State<ShadcnRadius> _radius = new(ShadcnRadius.Default);
    readonly State<bool> _reducedMotion = new(false);
    readonly State<bool> _showCode = new(false);
    readonly State<bool> _copiedPage = new(false);
    readonly State<bool> _mobileOpen = new(false);
    readonly State<bool> _searchOpen = new(false);
    readonly State<bool> _themesOpen = new(false);
    readonly ToastStore _toasts = new();
    readonly Ref<Element> _bodyRef = new();
    UIRoot? _root;
    ScrollController? _scrollSpyController;
    IDisposable? _copyTimer;

    public string? InitialPage { get; set; }
    public bool InitialDark { get; set; }
    public bool InitialRtl { get; set; }

    string ActivePageId => _pageId.Value ?? ResolveInitialPage();
    bool IsDark => _dark.Value ?? InitialDark;
    bool IsRtl => _rtl.Value ?? InitialRtl;

    string ResolveInitialPage()
    {
        if (!string.IsNullOrEmpty(InitialPage))
        {
            var pages = GalleryCatalog.Pages;
            for (int i = 0; i < pages.Count; i++)
                if (pages[i].Id == InitialPage) return InitialPage!;
        }
        return PageInstallation;
    }

    protected override void OnMount()
    {
        _root = Root;
        if (_root is not null) _root.Input.PreviewKeyDown += OnGlobalKeyDown;
        AttachScrollSpy();
        ApplyRootPreferences();
    }

    protected override void OnUnmount()
    {
        if (_root is not null) _root.Input.PreviewKeyDown -= OnGlobalKeyDown;
        DetachScrollSpy();
        _root = null;
        _copyTimer?.Dispose();
        _copyTimer = null;
    }

    void AttachScrollSpy()
    {
        var controller = _bodyRef.Current?.ScrollController;
        if (ReferenceEquals(_scrollSpyController, controller)) return;
        DetachScrollSpy();
        _scrollSpyController = controller;
        if (_scrollSpyController is not null) _scrollSpyController.Scrolled += OnBodyScrolled;
    }

    void DetachScrollSpy()
    {
        if (_scrollSpyController is not null) _scrollSpyController.Scrolled -= OnBodyScrolled;
        _scrollSpyController = null;
    }

    void OnBodyScrolled(ScrollEvent _)
    {
        var body = _bodyRef.Current;
        var sections = CurrentPage.Sections;
        if (body is null || sections.Count == 0) return;
        float topThreshold = body.GetBoundingClientRect().Y + 84f;
        string? best = null;
        for (int i = 0; i < sections.Count; i++)
        {
            var el = FindSectionHeading(body, sections[i]);
            if (el is null) continue;
            float y = el.GetBoundingClientRect().Y;
            if (y <= topThreshold) best = sections[i];
            else if (best is null) { best = sections[i]; break; }
        }
        if (best is not null && !string.Equals(_activeSection.Peek(), best, StringComparison.Ordinal))
            _activeSection.Value = best;
    }

    void OnGlobalKeyDown(KeyEvent e)
    {
        if (e.DefaultPrevented) return;
        if ((e.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
        if ((e.Modifiers & KeyModifiers.Alt) != 0) return;
        if (!string.Equals(e.Key, "k", StringComparison.OrdinalIgnoreCase)) return;
        e.PreventDefault();
        _searchOpen.Value = !_searchOpen.Value;
    }

    int CurrentPageIndex
    {
        get
        {
            string id = ActivePageId;
            var pages = GalleryCatalog.Pages;
            for (int i = 0; i < pages.Count; i++)
                if (pages[i].Id == id) return i;
            return 0;
        }
    }

    GalleryPage CurrentPage => GalleryCatalog.Pages[CurrentPageIndex];

    GalleryPage? PreviousPage
    {
        get
        {
            int idx = CurrentPageIndex;
            return idx > 0 ? GalleryCatalog.Pages[idx - 1] : null;
        }
    }

    GalleryPage? NextPage
    {
        get
        {
            int idx = CurrentPageIndex;
            return idx + 1 < GalleryCatalog.Pages.Count ? GalleryCatalog.Pages[idx + 1] : null;
        }
    }

    string ActiveSidebarKey
    {
        get
        {
            if (_selectedSidebarKey.Value is { } explicitKey) return explicitKey;
            return ActivePageId switch
            {
                "installation" => "sec:installation",
                "introduction" => "sec:introduction",
                "components" => "sec:components",
                "blocks-dashboard" => "blk:dashboard",
                "blocks-auth" => "blk:auth",
                "charts-showcase" => "blk:charts",
                "blocks-tasks-cards" => "blk:tasks-cards",
                "typography" => "sec:typography",
                "tailwind" => "sec:tailwind",
                "glass" => "sec:glass",
                "ai" => "sec:ai",
                "ai-workflows" => "ai:chain-of-thought",
                "buttons" => "comp:button",
                "cards" => "comp:card",
                "forms" => "comp:input",
                "overlays" => "comp:dialog",
                "navigation" => "comp:tabs",
                "data" => "comp:data-table",
                "layout-panels" => "comp:sidebar",
                _ => "sec:installation",
            };
        }
    }

    string TopNavClass(string group)
    {
        string id = ActivePageId;
        bool active = group switch
        {
            "docs" => id is "installation" or "introduction",
            "components" => id is "components" or "buttons" or "cards" or "forms" or "overlays" or "navigation" or "data" or "layout-panels" or "typography",
            "blocks" => id is "blocks-dashboard" or "blocks-auth" or "blocks-tasks-cards",
            "charts" => id == "charts-showcase",
            "ai" => id is "ai" or "ai-workflows",
            "create" => id is "tailwind" or "glass",
            _ => false,
        };
        return active ? "sg-top-link sg-top-link-active" : "sg-top-link";
    }

    string SidebarItemClass(SidebarEntry item) =>
        ActiveSidebarKey == item.Key ? "sg-nav-btn sg-nav-btn-active" : "sg-nav-btn";

    string TocItemClass(string heading)
    {
        string? active = _activeSection.Value ?? (CurrentPage.Sections.Count > 0 ? CurrentPage.Sections[0] : null);
        return string.Equals(active, heading, StringComparison.Ordinal)
            ? "sg-toc-btn sg-toc-btn-active"
            : "sg-toc-btn";
    }

    void SelectPage(string id)
    {
        _pageId.Value = id;
        _selectedSidebarKey.Value = null;
        _activeSection.Value = null;
        _mobileOpen.Value = false;
        _bodyRef.Current?.ScrollController.JumpTo(0, 0);
    }

    void SelectSidebarItem(SidebarEntry item)
    {
        bool samePage = string.Equals(ActivePageId, item.PageId, StringComparison.Ordinal);
        _pageId.Value = item.PageId;
        _selectedSidebarKey.Value = item.Key;
        _activeSection.Value = item.Anchor;
        _mobileOpen.Value = false;
        if (!samePage) _bodyRef.Current?.ScrollController.JumpTo(0, 0);
        if (!string.IsNullOrEmpty(item.Anchor))
        {
            string anchor = item.Anchor!;
            if (Root is { } root) root.RequestAfterLayout(() => ScrollToSection(anchor));
            else ScrollToSection(anchor);
        }
        else if (samePage)
        {
            _bodyRef.Current?.ScrollController.JumpTo(0, 0);
        }
    }

    void JumpFromSearch(SidebarEntry item)
    {
        _searchOpen.Value = false;
        SelectSidebarItem(item);
    }

    void ScrollToSection(string heading)
    {
        _activeSection.Value = heading;
        var body = _bodyRef.Current;
        if (body is null) return;
        var match = FindSectionHeading(body, heading);
        if (match is null) return;
        var container = FindEnclosingSection(match, body) ?? match;
        _ = body.ScrollController.ScrollIntoView(container, ScrollAlignment.Start);
    }

    static Element? FindEnclosingSection(Element heading, Element stopAt)
    {
        for (var cur = heading; cur is not null && !ReferenceEquals(cur, stopAt); cur = cur.Parent)
        {
            string? slot = cur.GetAttribute("data-slot");
            if (slot is "card" or "demo-card") return cur;
        }
        return null;
    }

    static Element? FindSectionHeading(Element root, string heading)
    {
        string needle = heading.Trim();
        Element? partial = null;
        var stack = new Stack<Element>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            string? slot = current.GetAttribute("data-slot");
            string cls = current.GetAttribute("class") ?? "";
            if (slot is "card-title" or "demo-title" or "typography-h2" or "alert-title"
                || cls.Contains("ex-section-title", StringComparison.Ordinal))
            {
                string text = (current.TextContent ?? "").Trim();
                if (string.Equals(text, needle, StringComparison.OrdinalIgnoreCase)) return current;
                if (partial is null && (text.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || needle.Contains(text, StringComparison.OrdinalIgnoreCase)))
                {
                    partial = current;
                }
            }
            var children = current.ElementChildren;
            for (int i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
        }
        return partial;
    }

    void CopyPageSource()
    {
        string source = GalleryCatalog.ReadSource(CurrentPage.SourceFile);
        if (Root?.Input.Clipboard is { } clipboard) _ = clipboard.SetTextAsync(source);
        _toasts.Success("Copied page source", CurrentPage.SourceFile);
        _copiedPage.Value = true;
        _copyTimer?.Dispose();
        if (Root?.Clock is { } clock)
        {
            _copyTimer = clock.Schedule(TimeSpan.FromMilliseconds(1500), () =>
            {
                _copyTimer = null;
                _copiedPage.Value = false;
            });
        }
    }

    void CopyThemeCss()
    {
        string css = ShadcnTheme.GenerateCss(_baseColor.Value, _accentColor.Value, _radius.Value);
        if (Root?.Input.Clipboard is { } clipboard) _ = clipboard.SetTextAsync(css);
        _toasts.Success("Theme CSS copied", $"{_baseColor.Value} / {_accentColor.Value} / {ShadcnTheme.RadiusCssValue(_radius.Value)}");
    }

    void GoPrevious()
    {
        if (PreviousPage is { } prev) SelectPage(prev.Id);
    }

    void GoNext()
    {
        if (NextPage is { } next) SelectPage(next.Id);
    }

    void ToggleTheme()
    {
        _dark.Value = !IsDark;
        ApplyRootPreferences();
    }

    void ToggleRtl()
    {
        _rtl.Value = !IsRtl;
        ApplyRootPreferences();
    }

    void SetBaseColor(ShadcnBaseColor value)
    {
        _baseColor.Value = value;
        ApplyRootPreferences();
    }

    void SetAccentColor(ShadcnAccentColor value)
    {
        _accentColor.Value = value;
        ApplyRootPreferences();
    }

    void SetRadius(ShadcnRadius value)
    {
        _radius.Value = value;
        ApplyRootPreferences();
    }

    void SetReducedMotion(bool value)
    {
        _reducedMotion.Value = value;
        ApplyRootPreferences();
    }

    void ResetTheme()
    {
        _baseColor.Value = ShadcnBaseColor.Neutral;
        _accentColor.Value = ShadcnAccentColor.Default;
        _radius.Value = ShadcnRadius.Default;
        _reducedMotion.Value = false;
        ApplyRootPreferences();
    }

    void ApplyRootPreferences()
    {
        if (Root is not { } root) return;
        ShadcnTheme.Apply(root, IsDark, _baseColor.Value, _accentColor.Value, _radius.Value, _reducedMotion.Value);
        root.RootElement.SetAttributeOverride("dir", IsRtl ? "rtl" : "ltr");
    }
}
