using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Controls.DataGrid;

/// <summary>Base class for columns displayed in a <see cref="TreeDataGrid"/>.</summary>
public abstract class TreeDataGridColumn
{
    public object? Header { get; set; }
    public DataGridLength? Width { get; set; }
    public double MinWidth { get; set; } = 24;
    public double MaxWidth { get; set; } = double.PositiveInfinity;
    public bool CanUserSort { get; set; } = true;
    public DataGridSortDirection SortDirection { get; set; }
    public double ActualWidth { get; internal set; }

    internal abstract Node BuildCell(TreeDataGrid grid, TreeDataGridRowModel row, int rowIndex, int columnIndex);
    internal abstract int Compare(object? left, object? right);
    internal virtual string GetCellText(object? model) => "";

    internal string GetHeaderText()
    {
        if (Header is Node) return "";
        return Convert.ToString(Header, CultureInfo.CurrentCulture) ?? "";
    }

    internal Node BuildHeaderContent() => Header is Node node ? node : new UIText(GetHeaderText());
}

/// <summary>A <see cref="TreeDataGrid"/> column that displays formatted text from a model selector.</summary>
public sealed class TextColumn<T> : TreeDataGridColumn
{
    public TextColumn() { }

    public TextColumn(object? header, Func<T, object?> selector, DataGridLength? width = null)
    {
        Header = header;
        Selector = selector;
        Width = width;
    }

    public Func<T, object?>? Selector { get; set; }
    public string? FormatString { get; set; }
    public Func<object?, string?>? Formatter { get; set; }
    public IComparer<T>? Comparer { get; set; }

    internal override string GetCellText(object? model)
    {
        if (Selector is null || model is not T typed) return "";
        var value = Selector(typed);
        if (Formatter is not null) return Formatter(value) ?? "";
        if (value is IFormattable formattable && !string.IsNullOrEmpty(FormatString))
            return formattable.ToString(FormatString, CultureInfo.CurrentCulture);
        return Convert.ToString(value, CultureInfo.CurrentCulture) ?? "";
    }

    internal override Node BuildCell(TreeDataGrid grid, TreeDataGridRowModel row, int rowIndex, int columnIndex)
    {
        var text = new UIText(GetCellText(row.Model));
        text.Attributes["part"] = "cell-text";
        return text;
    }

    internal override int Compare(object? left, object? right)
    {
        if (Comparer is not null && left is T lt && right is T rt)
            return Comparer.Compare(lt, rt);

        object? lv = Selector is not null && left is T l ? Selector(l) : left;
        object? rv = Selector is not null && right is T r ? Selector(r) : right;
        return TreeDataGridComparison.CompareValues(lv, rv);
    }
}

/// <summary>A <see cref="TreeDataGrid"/> column whose cells are built by a custom template delegate.</summary>
public sealed class TemplateColumn<T> : TreeDataGridColumn
{
    public TemplateColumn() { }

    public TemplateColumn(object? header, Func<T, Node> cellTemplate, DataGridLength? width = null)
    {
        Header = header;
        CellTemplate = cellTemplate;
        Width = width;
    }

    public Func<T, Node>? CellTemplate { get; set; }
    public Func<T, object?>? SortBy { get; set; }
    public IComparer<T>? Comparer { get; set; }

    internal override Node BuildCell(TreeDataGrid grid, TreeDataGridRowModel row, int rowIndex, int columnIndex)
    {
        if (CellTemplate is not null && row.Model is T typed)
            return CellTemplate(typed);
        return Node.From(row.Model) ?? new UIText("");
    }

    internal override int Compare(object? left, object? right)
    {
        if (Comparer is not null && left is T lt && right is T rt)
            return Comparer.Compare(lt, rt);

        if (SortBy is not null)
        {
            object? lv = left is T l ? SortBy(l) : null;
            object? rv = right is T r ? SortBy(r) : null;
            return TreeDataGridComparison.CompareValues(lv, rv);
        }

        return TreeDataGridComparison.CompareValues(left, right);
    }
}

/// <summary>Wraps an inner column with hierarchical indentation and an expand/collapse toggle button.</summary>
public sealed class HierarchicalExpanderColumn<T> : TreeDataGridColumn
{
    public HierarchicalExpanderColumn(TreeDataGridColumn inner)
    {
        Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        Header = inner.Header;
        Width = inner.Width;
        MinWidth = inner.MinWidth;
        MaxWidth = inner.MaxWidth;
        CanUserSort = inner.CanUserSort;
    }

    public TreeDataGridColumn Inner { get; }
    public double IndentSize { get; set; } = 16;

    internal override string GetCellText(object? model) => Inner.GetCellText(model);

    internal override Node BuildCell(TreeDataGrid grid, TreeDataGridRowModel row, int rowIndex, int columnIndex)
    {
        var container = new Div
        {
            Style = string.Format(
                CultureInfo.InvariantCulture,
                "display:flex;align-items:center;gap:4px;min-width:0;padding-left:{0:0.##}px;",
                row.Level * Math.Max(0, IndentSize)),
        };

        if (row.HasChildren)
        {
            var expander = new UIButton
            {
                Class = "aw-treedatagrid-expander",
                AriaLabel = row.IsExpanded ? "Collapse" : "Expand",
                TabIndex = -1,
                Children = [new UIText(row.IsExpanded ? "▾" : "▸")],
                OnClick = e =>
                {
                    e.StopPropagation();
                    grid.ToggleRowExpand(rowIndex);
                },
            };
            expander.Attributes["part"] = "expander";
            expander.Attributes["aria-expanded"] = row.IsExpanded ? "true" : "false";
            expander.Attributes["data-expanded"] = row.IsExpanded ? "true" : "false";
            container.Children.Add(expander);
        }
        else
        {
            var spacer = new Div { Style = "width:18px;height:18px;flex-shrink:0;" };
            spacer.Attributes["part"] = "expander-spacer";
            spacer.Attributes["aria-hidden"] = "true";
            container.Children.Add(spacer);
        }

        container.Children.Add(Inner.BuildCell(grid, row, rowIndex, columnIndex));
        return container;
    }

    internal override int Compare(object? left, object? right) => Inner.Compare(left, right);
}

internal static class TreeDataGridComparison
{
    public static int CompareValues(object? left, object? right)
    {
        if (ReferenceEquals(left, right)) return 0;
        if (left is null) return -1;
        if (right is null) return 1;
        if (left is IComparable comparable)
        {
            try
            {
                return comparable.CompareTo(right);
            }
            catch (ArgumentException)
            {
            }
        }
        if (right is IComparable reverse)
        {
            try
            {
                return -reverse.CompareTo(left);
            }
            catch (ArgumentException)
            {
            }
        }
        return string.Compare(
            Convert.ToString(left, CultureInfo.InvariantCulture),
            Convert.ToString(right, CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }
}
