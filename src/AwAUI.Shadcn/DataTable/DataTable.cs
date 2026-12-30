using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AwAUI.Controls.Primitives;
using AwAUI.Icons.Lucide;
using AwAUI.Platform;
using AwAUI.UI;
using CheckboxPart = AwAUI.Shadcn.Checkbox;
using InputPart = AwAUI.Shadcn.Input;
using SvgDocument = AwAUI.Svg.SvgDocument;
using UIText = AwAUI.UI.Text;
using UISvg = AwAUI.UI.Svg;

namespace AwAUI.Shadcn;

/// <summary>
/// Data table rendered with the shadcn table parts, optional filter input, sortable headers,
/// checkbox selection across the filtered row set, and a pagination footer with a polite live summary.
/// <para>
/// Supply <see cref="Model"/> to control the state from outside, or set <see cref="Rows"/> and
/// <see cref="Columns"/> to let the component own a <see cref="DataTableModel{T}"/>. Every state change
/// is reported through <see cref="StateChanged"/> / <see cref="OnStateChange"/>.
/// </para>
/// </summary>
public sealed partial class DataTable<T> : Component
{
    static readonly T[] NoRows = Array.Empty<T>();
    static readonly DataTableColumn<T>[] NoColumns = Array.Empty<DataTableColumn<T>>();

    readonly string _id = TabsParts.NextId("data-table");
    ReorderBehavior<string>? _rowDrag;
    ReorderBehavior<string>? _columnDrag;

    /// <summary>Request a row move using stable row keys, including when the visible page is filtered.</summary>
    public Action<ReorderRequest<string>>? OnRowReorder { get; set; }

    /// <summary>Request a column move using column keys. The application owns the column order.</summary>
    public Action<ReorderRequest<string>>? OnColumnReorder { get; set; }
    DataTableModel<T>? _internalModel;
    DataTableModel<T>? _activeModel;
    int _appliedPageSize;
    string? _lastClickKey;
    TimeSpan _lastClickTime;

    /// <summary>Source rows for the self-contained model. Ignored when <see cref="Model"/> is set.</summary>
    public IReadOnlyList<T>? Rows { get; set; }

    /// <summary>Column definitions for the self-contained model. Ignored when <see cref="Model"/> is set.</summary>
    public IReadOnlyList<DataTableColumn<T>>? Columns { get; set; }

    /// <summary>External model. When set, the component renders its rows, columns, and state.</summary>
    public DataTableModel<T>? Model { get; set; }

    /// <summary>Row identity used by the self-contained model. Required for stable selection across sorting and filtering.</summary>
    public Func<T, string>? RowKey { get; set; }

    /// <summary>Initial page size of the self-contained model.</summary>
    public int PageSize { get; set; } = 10;

    /// <summary>Page sizes offered by the footer buttons. Use an empty array to hide them.</summary>
    public int[]? PageSizes { get; set; } = new[] { 10, 20, 50 };

    /// <summary>Optional table caption (the accessible name is <see cref="Label"/>).</summary>
    public string? Caption { get; set; }

    /// <summary>Accessible name of the table. Defaults to "Data table".</summary>
    public string? Label { get; set; }

    /// <summary>Placeholder of the global filter input.</summary>
    public string? FilterPlaceholder { get; set; } = "Filter rows...";

    /// <summary>Shows the global filter input.</summary>
    public bool Filterable { get; set; } = true;

    /// <summary>Shows the pagination footer and limits body rows to one page.</summary>
    public bool Paginated { get; set; } = true;

    /// <summary>Shows the selection column and header select-all checkbox.</summary>
    public bool Selectable { get; set; } = true;

    /// <summary>
    /// Scope of the header select-all checkbox. Defaults to <see cref="DataTableSelectionScope.Global"/>:
    /// the header selects every row that survives the current filters, spanning pages. Set
    /// <see cref="DataTableSelectionScope.Page"/> for a page-scoped affordance; the page-scoped model
    /// helpers (<see cref="DataTableModel{T}.IsPageAllSelected"/> etc.) remain available either way.
    /// </summary>
    public DataTableSelectionScope SelectAllScope { get; set; } = DataTableSelectionScope.Global;

    public string? Class { get; set; }

    public Ref<Element>? Ref { get; set; }

    /// <summary>Called with the current model after every table state change.</summary>
    public Action<DataTableModel<T>>? StateChanged { get; set; }

    /// <summary>Alternative spelling of <see cref="StateChanged"/>.</summary>
    public Action<DataTableModel<T>>? OnStateChange { get; set; }

    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var model = ResolveModel();
        var changed = StateChanged + OnStateChange;

        UseEffect(() =>
        {
            Action handler = () =>
            {
                if (!ReferenceEquals(_activeModel, model)) return;
                changed?.Invoke(model);
                Invalidate();
            };
            model.Changed += handler;
            return () => model.Changed -= handler;
        }, model, changed);

        return BuildShell(model);
    }

    DataTableModel<T> ResolveModel()
    {
        if (Model is not null)
        {
            _activeModel = Model;
            return Model;
        }

        var rows = Rows ?? NoRows;
        var columns = Columns ?? NoColumns;
        var model = _internalModel;
        if (model is null)
        {
            model = new DataTableModel<T>(rows, columns, RowKey, PageSize);
            _internalModel = model;
            _appliedPageSize = PageSize;
        }
        else
        {
            model.SyncSource(rows, columns, RowKey);
            if (PageSize != _appliedPageSize)
            {
                model.SyncPageSize(PageSize);
                _appliedPageSize = PageSize;
            }
        }

        _activeModel = model;
        return model;
    }

    public bool ShowColumnVisibility { get; set; }
    /// <summary>When true, renders per-column filter inputs below the header row.</summary>
    public bool ShowColumnFilters { get; set; }
    public string ColumnsLabel { get; set; } = "Columns";
    public NodeList? ToolbarContent { get; set; }
    public Node? EmptyContent { get; set; }
    /// <summary>When true, renders skeleton rows (or <see cref="LoadingContent"/>) in place of body rows.</summary>
    public bool Loading { get; set; }
    /// <summary>Optional custom loading placeholder rendered while <see cref="Loading"/> is true.</summary>
    public Node? LoadingContent { get; set; }
    /// <summary>Invoked when a body row is clicked (excluding clicks on nested interactive controls).</summary>
    public Action<T>? OnRowClick { get; set; }
    /// <summary>Invoked when a body row is double-clicked (excluding clicks on nested interactive controls).</summary>
    public Action<T>? OnRowDoubleClick { get; set; }

    Node BuildShell(DataTableModel<T> model)
    {
        var content = new NodeList();
        if (Filterable || ShowColumnVisibility || ToolbarContent is { Count: > 0 })
            content.Add(BuildToolbar(model));
        content.Add(BuildTable(model));
        if (Paginated || Selectable) content.Add(BuildFooter(model));

        return TabsParts.Style(new Div { Ref = Ref, Children = content }, "data-table",
            "w-full space-y-4", Class, Rest);
    }

    Node BuildToolbar(DataTableModel<T> model)
    {
        var toolbar = new Div { Class = "flex flex-wrap items-center gap-2" };
        toolbar.Attributes["data-slot"] = "data-table-toolbar";

        if (Filterable)
        {
            toolbar.Children.Add(new InputPart
            {
                Id = _id + "-filter",
                Value = model.GlobalFilter,
                Placeholder = FilterPlaceholder,
                ValueChanged = value => model.SetGlobalFilter(value),
                Class = "max-w-sm",
                Rest = new AttributeDictionary { ["aria-label"] = "Filter rows" },
            });
        }

        if (ToolbarContent is { Count: > 0 }) toolbar.Children.AddRange(ToolbarContent);

        if (ShowColumnVisibility)
        {
            var menuItems = new NodeList();
            foreach (var column in model.Columns)
            {
                if (!column.EnableHiding) continue;
                string key = column.Key;
                bool visible = model.VisibleColumns.Any(c => string.Equals(c.Key, key, StringComparison.Ordinal));
                menuItems.Add(new DropdownMenuCheckboxItem
                {
                    Key = key,
                    Checked = visible,
                    CheckedChanged = next => model.SetColumnVisibility(key, next),
                    OnSelect = e => e.PreventDefault(),
                    Children = [new UIText(column.Header ?? column.Key)],
                });
            }
            if (menuItems.Count > 0)
            {
                var viewOptions = new Div
                {
                    Class = "ml-auto",
                    Children =
                    [
                        new DropdownMenu
                        {
                            Children =
                            [
                                new DropdownMenuTrigger
                                {
                                    AsChild = true,
                                    Children =
                                    [
                                        new Button
                                        {
                                            Variant = ButtonVariant.Outline,
                                            Size = ButtonSize.Sm,
                                            Children =
                                            [
                                                new UIText(ColumnsLabel),
                                                SelectParts.Glyph(LucideIcons.ChevronDown, "data-table-columns-icon", "size-4"),
                                            ],
                                        },
                                    ],
                                },
                                new DropdownMenuContent { Align = PopperAlign.End, Children = menuItems },
                            ],
                        },
                    ],
                };
                viewOptions.Attributes["data-slot"] = "data-table-view-options";
                toolbar.Children.Add(viewOptions);
            }
        }

        return toolbar;
    }

    Node BuildTable(DataTableModel<T> model)
    {
        var columns = model.VisibleColumns;
        var children = new NodeList();
        string? caption = Caption;
        if (!string.IsNullOrEmpty(caption))
            children.Add(new TableCaption { Children = [new UIText(caption!)] });
        var headerRows = new NodeList { BuildHeaderRow(model) };
        if (ShowColumnFilters) headerRows.Add(BuildColumnFilterRow(model));
        children.Add(new TableHeader { Children = headerRows });
        children.Add(new TableBody { Children = BuildBodyRows(model) });

        string? label = Label;
        var tableRest = new AttributeDictionary
        {
            ["aria-label"] = string.IsNullOrWhiteSpace(label) ? "Data table" : label!,
        };
        if (Loading) tableRest["aria-busy"] = "true";
        return new Table
        {
            Columns = BuildGridTemplate(columns),
            Rest = tableRest,
            Children = children,
        };
    }

    Node BuildColumnFilterRow(DataTableModel<T> model)
    {
        var cells = new NodeList();
        if (Selectable)
        {
            cells.Add(new TableHead
            {
                Rest = new AttributeDictionary { ["style"] = "width: 2.5rem" },
            });
        }

        var columns = model.VisibleColumns;
        for (int i = 0; i < columns.Count; i++)
        {
            var column = columns[i];
            string colKey = column.Key;
            string colTitle = column.Header ?? colKey;
            var rest = new AttributeDictionary { ["data-column-key"] = colKey };
            if (!string.IsNullOrWhiteSpace(column.Width)) rest["style"] = "width: " + column.Width!.Trim();
            if (column.Filter is not null || column.FilterValue is not null || column.Value is not null)
            {
                cells.Add(new TableHead
                {
                    Class = "h-auto py-1.5",
                    Rest = rest,
                    Children =
                    [
                        new InputPart
                        {
                            Id = TabsParts.ValueId(_id + "-col-filter", colKey),
                            Value = model.GetColumnFilter(colKey),
                            Placeholder = "Filter " + colTitle + "...",
                            ValueChanged = v => model.SetColumnFilter(colKey, v),
                            Class = "h-8 text-xs",
                            Rest = new AttributeDictionary
                            {
                                ["aria-label"] = "Filter " + colTitle,
                                ["data-column-filter"] = colKey,
                            },
                        },
                    ],
                });
            }
            else
            {
                cells.Add(new TableHead { Class = "h-auto py-1.5", Rest = rest });
            }
        }
        return new TableRow
        {
            Class = "motion-reduce:transition-none",
            Rest = new AttributeDictionary { ["data-slot"] = "data-table-column-filters" },
            Children = cells,
        };
    }

    string BuildGridTemplate(IReadOnlyList<DataTableColumn<T>> columns)
    {
        var tracks = new List<string>(columns.Count + 1);
        if (Selectable) tracks.Add("2.5rem");
        for (int i = 0; i < columns.Count; i++)
        {
            string? width = columns[i].Width;
            tracks.Add(string.IsNullOrWhiteSpace(width) ? "minmax(0,1fr)" : width!.Trim());
        }
        if (tracks.Count == 0) tracks.Add("minmax(0,1fr)");
        return string.Join(" ", tracks);
    }

    Node BuildHeaderRow(DataTableModel<T> model)
    {
        var cells = new NodeList();
        if (Selectable)
        {
            bool globalScope = SelectAllScope == DataTableSelectionScope.Global;
            var checkbox = new CheckboxPart
            {
                Id = _id + "-select-all",
                Checked = globalScope ? model.IsAllRowsSelected : model.IsPageAllSelected,
                Indeterminate = globalScope ? model.IsSomeRowsSelected : model.IsPageIndeterminate,
                CheckedChanged = selected =>
                {
                    if (!globalScope)
                    {
                        model.SetPageSelected(selected);
                        return;
                    }
                    if (selected) model.SelectAll();
                    else model.ClearSelection();
                },
                Rest = new AttributeDictionary
                {
                    ["aria-label"] = globalScope ? "Select all rows" : "Select all rows on this page",
                },
            };
            cells.Add(new TableHead
            {
                Rest = new AttributeDictionary { ["style"] = "width: 2.5rem" },
                Children = [checkbox],
            });
        }

        var columns = model.VisibleColumns;
        for (int i = 0; i < columns.Count; i++) cells.Add(BuildHeaderCell(model, columns[i]));
        return new TableRow { Class = "motion-reduce:transition-none", Children = cells };
    }

    Node BuildHeaderCell(DataTableModel<T> model, DataTableColumn<T> column)
    {
        var direction = model.GetSortDirection(column.Key);
        bool sorted = direction != DataTableSortDirection.None;

        var rest = new AttributeDictionary { ["data-column-key"] = column.Key };
        if (OnColumnReorder is { } move)
            foreach (var pair in (_columnDrag ??= new()).Handlers(column.Key, move, horizontal: true, allowFromButton: true))
                rest[pair.Key] = pair.Value;
        if (column.EnableSorting)
            rest["aria-sort"] = sorted
                ? direction == DataTableSortDirection.Ascending ? "ascending" : "descending"
                : "none";
        if (!string.IsNullOrWhiteSpace(column.Width)) rest["style"] = "width: " + column.Width!.Trim();

        var content = new NodeList();
        if (column.HeaderRenderer is { } headerRenderer) content.Add(headerRenderer());
        else content.Add(new UIText(column.Header ?? column.Key));

        var classes = AwAUI.Tailwind.TailwindMerge.Cn(AlignHead(column.Align), column.HeaderClass);
        if (!column.EnableSorting)
            return new TableHead { Class = classes, Rest = rest, Children = content };

        var buttonChildren = new NodeList();
        foreach (var node in content) buttonChildren.Add(node);
        buttonChildren.Add(BuildSortIcon(sorted, direction));
        if (sorted && model.SortDescriptors.Count > 1)
        {
            int precedence = model.GetSortPrecedence(column.Key);
            if (precedence >= 0)
            {
                var badge = new Span((precedence + 1).ToString(CultureInfo.InvariantCulture))
                {
                    Class = "ml-0.5 inline-flex size-4 items-center justify-center rounded-full bg-muted text-[10px] font-semibold text-muted-foreground tabular-nums",
                };
                badge.Attributes["data-slot"] = "data-table-sort-precedence";
                buttonChildren.Add(badge);
            }
        }

        var button = new Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ButtonSize.Sm,
            Class = "-ml-2 h-8 gap-1 font-medium motion-reduce:transition-none",
            OnClick = e => model.ToggleSort(column.Key, (e.Modifiers & KeyModifiers.Shift) != 0),
            Children = buttonChildren,
        };

        return new TableHead { Class = classes, Rest = rest, Children = [button] };
    }

    Node BuildSortIcon(bool sorted, DataTableSortDirection direction)
    {
        var document = !sorted
            ? LucideIcons.ChevronsUpDown
            : direction == DataTableSortDirection.Ascending ? LucideIcons.ChevronUp : LucideIcons.ChevronDown;
        var icon = new UISvg(document) { Class = "size-3.5 shrink-0 text-muted-foreground" };
        icon.Attributes["aria-hidden"] = "true";
        icon.Attributes["data-slot"] = "data-table-sort-icon";
        return icon;
    }

    NodeList BuildBodyRows(DataTableModel<T> model)
    {
        var rows = new NodeList();
        if (Loading)
        {
            int columnCount = (Selectable ? 1 : 0) + model.VisibleColumns.Count;
            if (LoadingContent is not null)
            {
                var cell = new TableCell
                {
                    Class = "py-8 text-center text-muted-foreground",
                    Rest = new AttributeDictionary
                    {
                        ["style"] = "grid-column: 1 / -1",
                        ["colspan"] = columnCount < 1 ? 1 : columnCount,
                        ["data-slot"] = "data-table-loading",
                    },
                    Children = [LoadingContent],
                };
                rows.Add(new TableRow { Key = "loading", Class = "motion-reduce:transition-none", Children = [cell] });
                return rows;
            }

            int skeletonCount = Math.Clamp(Paginated ? model.PageSize : 5, 1, 5);
            var columns = model.VisibleColumns;
            for (int r = 0; r < skeletonCount; r++)
            {
                var cells = new NodeList();
                if (Selectable)
                {
                    cells.Add(new TableCell
                    {
                        Rest = new AttributeDictionary { ["style"] = "width: 2.5rem" },
                        Children = [new Skeleton { Class = "size-4 rounded-[4px]" }],
                    });
                }
                for (int c = 0; c < columns.Count; c++)
                {
                    var cellRest = new AttributeDictionary { ["data-column-key"] = columns[c].Key };
                    if (!string.IsNullOrWhiteSpace(columns[c].Width)) cellRest["style"] = "width: " + columns[c].Width!.Trim();
                    cells.Add(new TableCell
                    {
                        Rest = cellRest,
                        Children = [new Skeleton { Class = "h-4 w-full" }],
                    });
                }
                rows.Add(new TableRow
                {
                    Key = "loading-" + r.ToString(CultureInfo.InvariantCulture),
                    Class = "motion-reduce:transition-none",
                    Rest = new AttributeDictionary { ["data-slot"] = "data-table-loading-row", ["aria-busy"] = "true" },
                    Children = cells,
                });
            }
            return rows;
        }

        var visible = Paginated ? model.PageRows : model.SortedRows;
        if (visible.Count == 0)
        {
            int columnCount = (Selectable ? 1 : 0) + model.VisibleColumns.Count;
            Node emptyNode = EmptyContent ?? new UIText(model.HasActiveFilters ? "No results." : "No data.");
            var empty = new TableCell
            {
                Class = "py-8 text-center text-muted-foreground",
                Rest = new AttributeDictionary
                {
                    ["style"] = "grid-column: 1 / -1",
                    ["colspan"] = columnCount < 1 ? 1 : columnCount,
                },
                Children = [emptyNode],
            };
            rows.Add(new TableRow { Class = "motion-reduce:transition-none", Children = [empty] });
            return rows;
        }

        for (int i = 0; i < visible.Count; i++) rows.Add(BuildRow(model, visible[i], i));
        return rows;
    }

    Node BuildRow(DataTableModel<T> model, T item, int index)
    {
        string key = model.KeyOf(item);
        bool selected = model.IsSelected(key);
        var cells = new NodeList();

        if (Selectable)
        {
            var checkbox = new CheckboxPart
            {
                Id = TabsParts.ValueId(_id + "-select", key),
                Checked = selected,
                CheckedChanged = value => model.SetSelected(key, value),
                Rest = new AttributeDictionary
                {
                    ["aria-label"] = "Select row " + (index + 1).ToString(CultureInfo.InvariantCulture),
                    ["data-row-key"] = key,
                },
            };
            cells.Add(new TableCell
            {
                Rest = new AttributeDictionary { ["style"] = "width: 2.5rem" },
                Children = [checkbox],
            });
        }

        var columns = model.VisibleColumns;
        for (int i = 0; i < columns.Count; i++) cells.Add(BuildCell(item, columns[i]));

        var rowRest = new AttributeDictionary { ["data-row-key"] = key };
        if (OnRowReorder is { } move)
            foreach (var pair in (_rowDrag ??= new()).Handlers(key, move))
                rowRest[pair.Key] = pair.Value;
        if (selected) rowRest["data-state"] = "selected";
        bool clickable = OnRowClick is not null || OnRowDoubleClick is not null;
        if (clickable)
        {
            rowRest["onclick"] = (Action<PointerEvent>)(e =>
            {
                if (e.DefaultPrevented || IsInteractiveDescendant(e.Target, e.CurrentTarget)) return;
                OnRowClick?.Invoke(item);
                if (OnRowDoubleClick is not null)
                {
                    var now = e.Timestamp;
                    bool isDouble = string.Equals(_lastClickKey, key, StringComparison.Ordinal)
                        && (now - _lastClickTime).TotalMilliseconds <= 400d;
                    if (isDouble)
                    {
                        _lastClickKey = null;
                        OnRowDoubleClick.Invoke(item);
                    }
                    else
                    {
                        _lastClickKey = key;
                        _lastClickTime = now;
                    }
                }
            });
        }
        return new TableRow
        {
            Key = key,
            Class = clickable ? "cursor-pointer motion-reduce:transition-none" : "motion-reduce:transition-none",
            Rest = rowRest,
            Children = cells,
        };
    }

    static bool IsInteractiveDescendant(Element? target, Element? row)
    {
        for (var el = target; el is not null && !ReferenceEquals(el, row); el = el.Parent)
        {
            if (el.IsFocusable) return true;
            if (el.Role is Role.Button or Role.CheckBox or Role.Link or Role.TextBox or Role.ComboBox or Role.Switch)
                return true;
        }
        return false;
    }

    Node BuildCell(T item, DataTableColumn<T> column)
    {
        var rest = new AttributeDictionary { ["data-column-key"] = column.Key };
        if (!string.IsNullOrWhiteSpace(column.Width)) rest["style"] = "width: " + column.Width!.Trim();

        Node content;
        if (column.Cell is { } cellRenderer)
            content = cellRenderer(item);
        else
            content = new UIText(DataTableValueComparer.ToText(column.Value is { } accessor ? accessor(item) : null));

        return new TableCell
        {
            Class = AwAUI.Tailwind.TailwindMerge.Cn(AlignCell(column.Align), column.Class),
            Rest = rest,
            Children = [content],
        };
    }

    Node BuildFooter(DataTableModel<T> model)
    {
        var status = new Div { Role = Role.Status, Class = "text-sm text-muted-foreground" };
        status.Attributes["aria-live"] = "polite";
        status.Attributes["aria-atomic"] = "true";
        status.Attributes["data-slot"] = "data-table-status";
        status.Children.Add(new UIText(BuildStatus(model)));

        var footerChildren = new NodeList { status };
        if (Paginated) footerChildren.Add(BuildPager(model));
        var footer = new Div
        {
            Class = "flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between",
            Children = footerChildren,
        };
        footer.Attributes["data-slot"] = "data-table-footer";
        return footer;
    }

    string BuildStatus(DataTableModel<T> model)
    {
        var parts = new List<string>(3);
        if (Paginated)
        {
            parts.Add(model.PageCount == 0
                ? "No results"
                : FormattableString.Invariant($"Page {model.PageIndex + 1} of {model.PageCount}"));
        }
        else
        {
            int count = model.FilteredCount;
            parts.Add(count == 1
                ? "1 row"
                : FormattableString.Invariant($"{count} rows"));
        }
        if (Selectable)
            parts.Add(FormattableString.Invariant($"{model.SelectedCount} selected"));
        return string.Join(" · ", parts);
    }

    Node BuildPager(DataTableModel<T> model)
    {
        var pager = new Div { Class = "flex flex-wrap items-center gap-2" };
        pager.Attributes["data-slot"] = "data-table-pagination";

        var sizes = PageSizes;
        if (sizes is not null && sizes.Length > 0)
        {
            var group = new Div { Role = Role.Group, Class = "flex items-center gap-1" };
            group.Attributes["aria-label"] = "Rows per page";
            group.Attributes["data-slot"] = "data-table-page-sizes";
            foreach (int offered in sizes)
            {
                if (offered <= 0) continue;
                int size = offered;
                group.Children.Add(new Button
                {
                    Variant = size == model.PageSize ? ButtonVariant.Default : ButtonVariant.Outline,
                    Size = ButtonSize.Sm,
                    Class = "motion-reduce:transition-none",
                    OnClick = _ => model.SetPageSize(size),
                    Rest = new AttributeDictionary
                    {
                        ["aria-label"] = FormattableString.Invariant($"Show {size} rows"),
                        ["aria-pressed"] = size == model.PageSize ? "true" : "false",
                    },
                    Children = [new UIText(size.ToString(CultureInfo.InvariantCulture))],
                });
            }
            pager.Children.Add(group);
        }

        pager.Children.Add(BuildPagerIconButton("Go to first page", DataTableIcons.ChevronsLeft, !model.CanPrevious, model.FirstPage));
        pager.Children.Add(BuildPagerIconButton("Go to previous page", LucideIcons.ChevronLeft, !model.CanPrevious, model.PreviousPage));
        pager.Children.Add(BuildPagerIconButton("Go to next page", LucideIcons.ChevronRight, !model.CanNext, model.NextPage));
        pager.Children.Add(BuildPagerIconButton("Go to last page", DataTableIcons.ChevronsRight, !model.CanNext, model.LastPage));
        return pager;
    }

    static class DataTableIcons
    {
        internal static readonly SvgDocument ChevronsLeft = SvgDocument.Parse(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><path d=\"m11 17-5-5 5-5\"/><path d=\"m18 17-5-5 5-5\"/></svg>");
        internal static readonly SvgDocument ChevronsRight = SvgDocument.Parse(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><path d=\"m6 17 5-5-5-5\"/><path d=\"m13 17 5-5-5-5\"/></svg>");
    }

    static Button BuildPagerIconButton(string label, SvgDocument document, bool disabled, Action activate)
    {
        var icon = new UISvg(document) { Class = "size-4" };
        icon.Attributes["aria-hidden"] = "true";
        return new Button
        {
            Variant = ButtonVariant.Outline,
            Size = ButtonSize.IconSm,
            Disabled = disabled,
            Class = "motion-reduce:transition-none",
            OnClick = _ => activate(),
            Rest = new AttributeDictionary { ["aria-label"] = label },
            Children = [icon],
        };
    }

    static string AlignHead(DataTableColumnAlign align) => align switch
    {
        DataTableColumnAlign.Center => "justify-center text-center",
        DataTableColumnAlign.End => "justify-end text-end",
        _ => "",
    };

    static string AlignCell(DataTableColumnAlign align) => align switch
    {
        DataTableColumnAlign.Center => "text-center",
        DataTableColumnAlign.End => "text-end",
        _ => "",
    };
}
