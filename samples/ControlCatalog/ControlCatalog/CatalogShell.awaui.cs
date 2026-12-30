using System;
using System.Collections.Generic;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace ControlCatalog;

public sealed record CatalogPageInfo(string Id, string Title, string Description);

public static class CatalogPages
{
    public static readonly IReadOnlyList<CatalogPageInfo> All =
    [
        new("buttons", "Buttons & Toggles", "Button, Accent, ToggleButton, RepeatButton, HyperlinkButton, CheckBox, ToggleSwitch, RadioButton"),
        new("inputs", "Inputs & Progress", "FileUpload, DropZone, TextBox, NumericUpDown, AutoCompleteBox, Slider, ProgressBar, ProgressRing"),
        new("selection", "Lists, Tree & Virtualization", "ComboBox, 10,000-row virtualized ListBox, lazy-loading TreeView, 4-column ItemsRepeater grid"),
        new("layout", "Panels, Split & Tabs", "StackPanel, WrapPanel, Grid, DockPanel, GridSplitter, SplitView, Expander, TabControl"),
        new("overlays", "Overlays & Feedback", "Flyout, MenuFlyout, DialogHost, Popup, ToolTip, InfoBar"),
        new("pickers", "Date & Time", "Calendar, DatePicker, TimePicker"),
        new("colors", "ColorPicker & ColorView", "ColorView, ColorPicker: live color preview, alpha/hex toggle, preset palette"),
        new("datagrid", "DataGrid", "AwAUI.Controls.DataGrid: sorting, selection, inline editing, text and checkbox columns"),
        new("treedatagrid", "TreeDataGrid", "AwAUI.Controls.DataGrid: hierarchical tree rows, expand/collapse, sorting, selection"),
        new("charts", "Charts", "AwAUI.Charts: LineChart, BarChart, PieChart / donut with interactive series"),
        new("mvvm", "MVVM & CollectionView", "AwAUI.Mvvm: ObservableObject, ObservableStateAdapter, CollectionView sorting and filtering"),
    ];
}

public partial class CatalogShell
{
    readonly State<string?> _pageId = new((string?)null);
    readonly State<FluentThemeVariant?> _theme = new((FluentThemeVariant?)null);
    readonly State<bool?> _compact = new((bool?)null);

    public string? InitialPage { get; set; }
    public FluentThemeVariant InitialTheme { get; set; } = FluentThemeVariant.System;
    public bool InitialCompact { get; set; }

    string ActivePageId => _pageId.Value ?? ResolveInitialPage();
    FluentThemeVariant ActiveTheme => _theme.Value ?? InitialTheme;
    bool IsCompact => _compact.Value ?? InitialCompact;

    string ResolveInitialPage()
    {
        if (!string.IsNullOrEmpty(InitialPage))
        {
            var pages = CatalogPages.All;
            for (int i = 0; i < pages.Count; i++)
                if (pages[i].Id == InitialPage) return InitialPage!;
        }
        return "buttons";
    }

    protected override void OnMount() => ApplyTheme();

    CatalogPageInfo CurrentPage
    {
        get
        {
            string id = ActivePageId;
            var pages = CatalogPages.All;
            for (int i = 0; i < pages.Count; i++)
                if (pages[i].Id == id) return pages[i];
            return pages[0];
        }
    }

    string ThemeLabel => ActiveTheme switch
    {
        FluentThemeVariant.Light => "Light",
        FluentThemeVariant.Dark => "Dark",
        FluentThemeVariant.HighContrast => "High Contrast",
        _ => "System",
    };

    void SelectPage(string id) => _pageId.Value = id;

    void CycleTheme()
    {
        _theme.Value = ActiveTheme switch
        {
            FluentThemeVariant.System => FluentThemeVariant.Light,
            FluentThemeVariant.Light => FluentThemeVariant.Dark,
            FluentThemeVariant.Dark => FluentThemeVariant.HighContrast,
            _ => FluentThemeVariant.System,
        };
        ApplyTheme();
    }

    void SetCompact(bool? value)
    {
        _compact.Value = value == true;
        ApplyTheme();
    }

    void ApplyTheme()
    {
        if (Root is not { } root) return;
        FluentTheme.SetVariant(root, ActiveTheme);
        FluentTheme.SetCompact(root, IsCompact);
    }
}
