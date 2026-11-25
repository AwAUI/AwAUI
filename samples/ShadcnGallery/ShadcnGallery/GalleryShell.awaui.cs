using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Shadcn;
using AwAUI.UI;

namespace ShadcnGallery;

public partial class GalleryShell
{
    readonly State<string?> _pageId = new((string?)null);
    readonly State<string> _query = new("");
    readonly State<bool?> _dark = new((bool?)null);
    readonly State<bool?> _rtl = new((bool?)null);
    readonly State<bool> _showCode = new(false);
    readonly State<bool> _mobileOpen = new(false);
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
        return "buttons";
    }

    protected override void OnMount() => ApplyRootPreferences();

    GalleryPage CurrentPage
    {
        get
        {
            string id = ActivePageId;
            var pages = GalleryCatalog.Pages;
            for (int i = 0; i < pages.Count; i++)
                if (pages[i].Id == id) return pages[i];
            return pages[0];
        }
    }

    IEnumerable<GalleryPage> FilteredPages
    {
        get
        {
            string q = _query.Value.Trim();
            if (q.Length == 0) return GalleryCatalog.Pages;
            return GalleryCatalog.Pages.Where(p =>
                p.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || p.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
                || p.Description.Contains(q, StringComparison.OrdinalIgnoreCase));
        }
    }

    void SelectPage(string id)
    {
        _pageId.Value = id;
        _mobileOpen.Value = false;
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
