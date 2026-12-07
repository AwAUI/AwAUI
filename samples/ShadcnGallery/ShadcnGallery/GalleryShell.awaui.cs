using System;
using AwAUI.Shadcn;
using AwAUI.UI;

namespace ShadcnGallery;

public partial class GalleryShell
{
    const string PageInstallation = "installation";
    const string PageIntroduction = "introduction";
    const string PageComponents = "components";
    const string PageAi = "ai";
    const string PageData = "data";
    const string PageTypography = "typography";
    const string PageTailwind = "tailwind";

    readonly State<string?> _pageId = new((string?)null);
    readonly State<string?> _selectedSidebarKey = new((string?)null);
    readonly State<bool?> _dark = new((bool?)null);
    readonly State<bool?> _rtl = new((bool?)null);
    readonly State<bool> _showCode = new(false);
    readonly State<bool> _mobileOpen = new(false);
    readonly State<bool> _searchOpen = new(false);
    readonly ToastStore _toasts = new();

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

    protected override void OnMount() => ApplyRootPreferences();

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

    string SidebarItemClass(SidebarEntry item) =>
        ActiveSidebarKey == item.Key ? "sg-nav-btn sg-nav-btn-active" : "sg-nav-btn";

    void SelectPage(string id)
    {
        _pageId.Value = id;
        _selectedSidebarKey.Value = null;
        _mobileOpen.Value = false;
    }

    void SelectSidebarItem(SidebarEntry item)
    {
        _pageId.Value = item.PageId;
        _selectedSidebarKey.Value = item.Key;
        _mobileOpen.Value = false;
    }

    void JumpFromSearch(SidebarEntry item)
    {
        _pageId.Value = item.PageId;
        _selectedSidebarKey.Value = item.Key;
        _searchOpen.Value = false;
        _mobileOpen.Value = false;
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

    void ApplyRootPreferences()
    {
        if (Root is not { } root) return;
        ShadcnTheme.SetDark(root, IsDark);
        root.RootElement.SetAttributeOverride("dir", IsRtl ? "rtl" : "ltr");
    }
}
