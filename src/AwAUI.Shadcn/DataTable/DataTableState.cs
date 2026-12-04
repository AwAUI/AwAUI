using System;

namespace AwAUI.Shadcn;

/// <summary>
/// Per-column filter comparison for <see cref="DataTableColumn{T}.FilterFn"/> (C# 15 closed hierarchy).
/// <para>
/// The built-in values are <see cref="Contains"/>, <see cref="Equals"/> and <see cref="StartsWith"/>.
/// <see cref="Custom"/> wraps a delegate that receives the cell value and the filter text.
/// </para>
/// </summary>
public closed class DataTableFilterFn
{
    /// <summary>Case-insensitive substring match (the default).</summary>
    public static DataTableFilterFn Contains { get; } = new ContainsFilterFn();

    /// <summary>Case-insensitive whole-text match.</summary>
    public static new DataTableFilterFn Equals { get; } = new EqualsFilterFn();

    /// <summary>Case-insensitive prefix match.</summary>
    public static DataTableFilterFn StartsWith { get; } = new StartsWithFilterFn();

    /// <summary>Creates a custom comparison over the cell value and the filter text.</summary>
    public static CustomDataTableFilterFn Custom(Func<object?, string, bool> predicate) =>
        new(predicate ?? throw new ArgumentNullException(nameof(predicate)));

    /// <summary>Tests a formatted cell value against the filter text.</summary>
    public bool IsMatch(object? value, string filter)
    {
        string text = DataTableValueComparer.ToText(value);
        return this switch
        {
            ContainsFilterFn => text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0,
            EqualsFilterFn => string.Equals(text, filter, StringComparison.OrdinalIgnoreCase),
            StartsWithFilterFn => text.StartsWith(filter, StringComparison.OrdinalIgnoreCase),
            CustomDataTableFilterFn c => c.Predicate(value, filter),
        };
    }

    /// <summary>True when the comparison is a custom delegate.</summary>
    public bool IsCustom => this is CustomDataTableFilterFn;
}

/// <summary>Built-in case-insensitive substring filter.</summary>
public sealed class ContainsFilterFn : DataTableFilterFn;

/// <summary>Built-in case-insensitive whole-text filter.</summary>
public sealed class EqualsFilterFn : DataTableFilterFn;

/// <summary>Built-in case-insensitive prefix filter.</summary>
public sealed class StartsWithFilterFn : DataTableFilterFn;

/// <summary>Custom predicate filter over cell value and filter text.</summary>
public sealed class CustomDataTableFilterFn(Func<object?, string, bool> predicate) : DataTableFilterFn
{
    public Func<object?, string, bool> Predicate { get; } = predicate;
}

/// <summary>One active sort of a <see cref="DataTableModel{T}"/>.</summary>
public readonly struct DataTableSortDescriptor
{
    /// <summary>Creates a descriptor.</summary>
    public DataTableSortDescriptor(string columnKey, DataTableSortDirection direction, int precedence)
    {
        ColumnKey = columnKey;
        Direction = direction;
        Precedence = precedence;
    }

    /// <summary>Key of the sorted column.</summary>
    public string ColumnKey { get; }

    /// <summary>Ascending or descending (never <see cref="DataTableSortDirection.None"/>).</summary>
    public DataTableSortDirection Direction { get; }

    /// <summary>Zero-based precedence; zero is the primary sort.</summary>
    public int Precedence { get; }
}

/// <summary>Scope of the header select-all affordance of <see cref="DataTable{T}"/>.</summary>
public enum DataTableSelectionScope : byte
{
    /// <summary>Select every row that survives the current filters.</summary>
    Global,
    /// <summary>Select only the rows on the current page.</summary>
    Page,
}
