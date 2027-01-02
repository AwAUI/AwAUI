using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;
using AwAUI.Svg;

namespace ShadcnGallery;

public partial class GalleryShell
{
    const string PageInstallation = "installation";
    const string PageIntroduction = "introduction";
    const string PageComponents = "components";
    const string PageBlocksDashboard = "blocks-dashboard";
    const string PageChartsShowcase = "charts-showcase";
    const string DirectoryPath = "/docs/directory";
    const string TypesetPath = "/typeset";
    const string BaseLibrary = "base";
    const string AriaLibrary = "aria";
    const string Site = "https://ui.shadcn.com";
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
    static readonly SvgDocument Logo = SvgDocument.Parse(
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round"><path d="M22 11.4 11.4 22M20 2 2 20"/></svg>""");
    readonly Ref<Element> _sidebarRef = new();
    Ref<Element>? _tocLinks;
    Ref<Element> TocLinks => _tocLinks ??= new();
    Element? Outline => TocLinks.Current?.Parent?.Parent;
    string? _endAnchor;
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
    readonly Ref<Element> _shellRef = new();
    readonly Ref<Element> _topbarRef = new();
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
        RevealActiveLink();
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
        var controller = _shellRef.Current?.ScrollController;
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

    void OnBodyScrolled(ScrollEvent scroll)
    {
        var body = _bodyRef.Current;
        var sections = CurrentPage.Sections;
        if (body is null || sections.Count == 0) return;
        float topThreshold = (_topbarRef.Current?.GetBoundingClientRect().Height ?? 64f) + 20f;
        string? best = null;
        // Preview headings are direct article children. Avoid walking through every demo
        // and syntax-highlighted source node on every scroll event.
        if (CurrentPage.RelatedPage is not null && body.ElementChildren.Count > 0)
        {
            best = sections[0];
            foreach (var section in body.ElementChildren[0].ElementChildren)
            {
                if (section.GetAttribute("data-section") is not { } title) continue;
                if (section.GetBoundingClientRect().Y > topThreshold) break;
                best = title;
            }
        }
        else
        {
            foreach (var title in sections)
            {
                var el = FindSectionHeading(body, title);
                if (el is null) continue;
                if (el.GetBoundingClientRect().Y <= topThreshold) best = title;
                else if (best is null) { best = title; break; }
            }
        }
        // Several short sections can share the final scroll position. Keep the one
        // explicitly chosen in the outline, or select the last item on a manual scroll.
        if (_shellRef.Current?.ScrollController is not { } shell) return;
        float max = shell.MaxOffset.Y;
        if (max > 0 && scroll.Offset.Y >= max - 1)
            best = _endAnchor ?? sections[^1];
        else if (scroll.Delta.Y < 0)
            _endAnchor = null;

        if (best is null || _activeSection.Peek() == best) return;
        _activeSection.Value = best;
        if (TocLinks.Current is not { } links || Outline is not { } outline || outline.ScrollController.MaxOffset.Y == 0) return;
        foreach (var link in links.ElementChildren)
        {
            if (link.GetAttribute("data-heading") != best) continue;
            _ = outline.ScrollController.ScrollIntoView(link, ScrollAlignment.Nearest);
            break;
        }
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

    void RevealActiveLink()
    {
        Root?.RequestAfterLayout(() =>
        {
            if (_sidebarRef.Current is not { } sidebar) return;
            foreach (var group in sidebar.ElementChildren)
                foreach (var list in group.ElementChildren)
                    foreach (var link in list.ElementChildren)
                        if (link.GetAttribute("aria-current") == "page")
                        {
                            _ = sidebar.ScrollController.ScrollIntoView(link, ScrollAlignment.Nearest);
                            return;
                        }
        });
    }

    string TopNavClass(string group)
    {
        string id = ActivePageId;
        bool active = group switch
        {
            "docs" => id is "installation" or "introduction",
            "components" => CurrentPage.Group == "Components" || id is "components" or "buttons" or "cards" or "forms" or "overlays" or "navigation" or "data" or "layout-panels" or "typography",
            "blocks" => id is "blocks-dashboard" or "blocks-auth" or "blocks-tasks-cards",
            "charts" => id == "charts-showcase",
            "create" => id is "tailwind" or "glass",
            _ => false,
        };
        return active ? "sg-top-link sg-top-link-active" : "sg-top-link";
    }

    string SidebarItemClass(SidebarEntry item) =>
        ActivePageId == item.PageId ? "sg-nav-btn sg-nav-btn-active" : "sg-nav-btn";

    string? ActiveHeading => _activeSection.Value ?? CurrentPage.Sections.FirstOrDefault();

    string TocItemClass(string heading) =>
        ActiveHeading == heading ? "sg-toc-btn sg-toc-btn-active" : "sg-toc-btn";

    void SelectPage(string id)
    {
        _pageId.Value = id;
        _showCode.Value = false;
        _copiedPage.Value = false;
        _copyTimer?.Dispose();
        _copyTimer = null;
        RevealActiveLink();
        _activeSection.Value = null;
        _endAnchor = null;
        Outline?.ScrollController.JumpTo(0, 0);
        _mobileOpen.Value = false;
        _shellRef.Current?.ScrollController.JumpTo(0, 0);
    }

    void SelectSidebarItem(SidebarEntry item)
    {
        if (item.IsExternal)
        {
            _mobileOpen.Value = false;
            OpenOfficial(item.PageId);
        }
        else SelectPage(item.PageId);
    }

    void OpenLibrary(string library)
    {
        if (CurrentPage.ReferencePath is { } path)
            OpenOfficial(path.Replace("/radix/", $"/{library}/", StringComparison.Ordinal));
    }
    void OpenApi(string path) => OpenOfficial(path + "#api-reference");
    void OpenOfficial(string path) => _ = OpenOfficialAsync(path);

    async Task OpenOfficialAsync(string path)
    {
        var uri = new Uri(Site + path);
        var dispatcher = Reactive.CurrentThreadDispatcher;
        if (Platform.Launcher is { IsSupported: true } launcher)
        {
            try
            {
                if (await launcher.LaunchUriAsync(uri)) return;
            }
            catch (Exception) { /* Fall back to a readable URL on hosts without a browser. */ }
        }
        void ShowAddress()
        {
            if (_root is not null) _toasts.Info("Open this link in your browser", uri.AbsoluteUri);
        }
        if (dispatcher is null || dispatcher.CheckAccess()) ShowAddress();
        else dispatcher.Post(ShowAddress);
    }

    // The title wins over acronyms and other subsequences, e.g. Chat vs Chain of Thought.
    static double RankPage(string value, string query)
    {
        int split = value.IndexOf('\t');
        string title = split < 0 ? value : value[..split];
        if (title.Equals(query, StringComparison.OrdinalIgnoreCase)) return 5;
        if (title.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 4;
        if (title.Contains(query, StringComparison.OrdinalIgnoreCase)) return 3;
        if (value.Contains(query, StringComparison.OrdinalIgnoreCase)) return 2;

        int matched = 0;
        foreach (char c in title)
        {
            if (char.ToUpperInvariant(c) != char.ToUpperInvariant(query[matched])) continue;
            if (++matched == query.Length) return 1;
        }
        return 0;
    }

    void JumpFromSearch(SidebarEntry item)
    {
        _searchOpen.Value = false;
        SelectSidebarItem(item);
    }

    void ScrollToSection(string heading)
    {
        if (_bodyRef.Current is not { } body || body.ElementChildren.Count == 0) return;
        var match = CurrentPage.RelatedPage is not null
            ? body.ElementChildren[0].ElementChildren.FirstOrDefault(e => e.GetAttribute("data-section") == heading)
            : FindSectionHeading(body, heading);
        if (match is null) return;
        var container = FindEnclosingSection(match, body) ?? match;
        _activeSection.Value = heading;
        if (_shellRef.Current?.ScrollController is not { } shell) return;
        float offset = shell.Offset.Y + container.GetBoundingClientRect().Y;
        _endAnchor = offset >= shell.MaxOffset.Y - 1 ? heading : null;
        _ = shell.ScrollIntoView(container, ScrollAlignment.Start);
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
            if (current.GetAttribute("data-section") == heading) return current;
            if (slot is "card-title" or "demo-title" or "typography-h2" or "alert-title"
                || cls.Contains("ex-section-title", StringComparison.Ordinal))
            {
                string text = (current.TextContent ?? "").Trim();
                if (string.Equals(text, needle, StringComparison.OrdinalIgnoreCase)) return current;
                if (text.Length != 0 && partial is null && (text.Contains(needle, StringComparison.OrdinalIgnoreCase)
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

    void ToggleSource()
    {
        _showCode.Value = !_showCode.Value;
        if (!_showCode.Value) return;
        Root?.RequestAfterLayout(() =>
        {
            if (_bodyRef.Current is not { } body || body.ElementChildren.Count == 0) return;
            foreach (var section in body.ElementChildren[0].ElementChildren)
            {
                if (section.Id != "sg-source-panel" && !section.ElementChildren.Any(e => e.Id == "sg-source-panel")) continue;
                _ = _shellRef.Current?.ScrollController.ScrollIntoView(section, ScrollAlignment.Start);
                return;
            }
        });
    }

    void CopyPage() => _ = CopyAsync(CurrentPage.Markdown(), "Page copied as Markdown", CurrentPage.Title);
    void CopyPageSource() => _ = CopyAsync(GalleryCatalog.ReadSource(CurrentPage.SourceFile), "Copied page source", CurrentPage.SourceFile);
    void CopyReference(string path) => _ = CopyAsync(Site + path, "Official link copied", CurrentPage.Title);

    async Task CopyAsync(string text, string message, string detail, bool page = true)
    {
        var dispatcher = Reactive.CurrentThreadDispatcher;
        string pageId = ActivePageId;
        bool copied = false;
        try
        {
            if (Root?.Input.Clipboard is { } clipboard) copied = await clipboard.SetTextAsync(text);
        }
        catch (Exception) { /* Hosts can reject clipboard writes. */ }
        void Report()
        {
            if (_root is null) return;
            if (!copied)
            {
                _toasts.Error("Clipboard unavailable");
                return;
            }
            _toasts.Success(message, detail);
            if (page && ActivePageId == pageId) MarkCopied();
        }
        if (dispatcher is null || dispatcher.CheckAccess()) Report();
        else dispatcher.Post(Report);
    }

    void MarkCopied()
    {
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
        _ = CopyAsync(css, "Theme CSS copied", $"{_baseColor.Value} / {_accentColor.Value} / {ShadcnTheme.RadiusCssValue(_radius.Value)}", page: false);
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
