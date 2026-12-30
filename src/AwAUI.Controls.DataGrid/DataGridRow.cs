using AwAUI.UI;

namespace AwAUI.Controls.DataGrid;

/// <summary>
/// One realized row of a <see cref="DataGrid"/>. The grid creates these only for the rows in and near the viewport;
/// <see cref="RowIndex"/> is the position in the displayed (sorted) row order.
/// </summary>
public sealed partial class DataGridRow : Component
{
    internal DataGrid Grid { get; set; } = null!;

    /// <summary>The displayed row index (0-based).</summary>
    public int RowIndex { get; set; }

    /// <summary>The row object.</summary>
    public object? Item { get; set; }

    /// <summary>The absolute vertical position inside the scroll content, in logical pixels.</summary>
    public double Top { get; set; }

    /// <summary>Whether the row is selected.</summary>
    public bool IsSelected { get; set; }

    /// <summary>Whether this row is the grid's current row.</summary>
    public bool IsCurrentRow { get; set; }

    /// <summary>The current column index when this row is current, or -1.</summary>
    public int CurrentColumn { get; set; } = -1;

    /// <summary>The column index currently being edited in this row, or -1.</summary>
    public int EditColumn { get; set; } = -1;

    /// <summary>Whether the active editor in this row is marked invalid.</summary>
    public bool IsEditInvalid { get; set; }

    /// <summary>Monotonic revision for in-place editor draft updates on this row (0 when not editing).</summary>
    public long EditRevision { get; set; }

    /// <summary>
    /// Changes on grid-wide invalidations (data, columns, layout) so realized rows rebuild when grid-level inputs change.
    /// Per-row selection, current cell, and edit state are carried by dedicated row props.
    /// </summary>
    public long Revision { get; set; }

    protected override Node Build() => Grid.BuildRowNode(this);
}

/// <summary>One cell of a realized <see cref="DataGrid"/> row.</summary>
public sealed partial class DataGridCell : Component
{
    internal DataGrid Grid { get; set; } = null!;

    /// <summary>The displayed row index (0-based).</summary>
    public int RowIndex { get; set; }

    /// <summary>The column index (0-based).</summary>
    public int ColumnIndex { get; set; }

    /// <summary>The column description.</summary>
    public DataGridColumn? Column { get; set; }

    /// <summary>The row object.</summary>
    public object? Item { get; set; }

    /// <summary>The absolute horizontal position inside the scroll content, in logical pixels.</summary>
    public double Left { get; set; }

    /// <summary>The assigned column width, in logical pixels.</summary>
    public double Width { get; set; }

    /// <summary>Whether the row is selected.</summary>
    [PropIgnore]
    public bool IsSelected
    {
        // The row updates the wrapper without rebuilding this content component.
        get => Grid is null ? field : Grid.IsRowSelected(RowIndex);
        set;
    }

    /// <summary>Whether this cell is the grid's current cell.</summary>
    [PropIgnore]
    public bool IsCurrent
    {
        get => Grid is null ? field : Grid.CurrentRowIndex == RowIndex && Grid.CurrentColumnIndex == ColumnIndex;
        set;
    }

    /// <summary>Whether this cell is in edit mode.</summary>
    public bool IsEditing { get; set; }

    /// <summary>Whether the last edit attempt failed and marked this cell invalid.</summary>
    public bool IsInvalid { get; set; }

    /// <summary>Monotonic revision for in-place editor draft updates on this cell (0 when not editing).</summary>
    public long EditRevision { get; set; }

    /// <summary>Changes on grid-wide invalidations so realized cells rebuild when grid-level inputs change.</summary>
    public long Revision { get; set; }

    protected override Node Build() => Grid.BuildCellContent(this);
}
