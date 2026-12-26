using System;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Controls.DataGrid;

/// <summary>
/// Describes one column of a <see cref="DataGrid"/>: its header, width, sort behavior, and cell content.
/// Derive from <see cref="DataGridTextColumn"/>, <see cref="DataGridCheckBoxColumn"/>, or
/// <see cref="DataGridTemplateColumn"/> for the built-in cell kinds.
/// </summary>
public closed class DataGridColumn
{
    /// <summary>The header content: a <see cref="Node"/> or a value formatted as text.</summary>
    public object? Header
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            Owner?.OnColumnContentChanged(this);
        }
    }

    string? _binding;
    string? _sortMemberPath;
    ReflectionBindingAccessor? _bindingAccessor;
    Func<object?, object?>? _sortPathGetter;

    /// <summary>
    /// Property path used to read and write the cell value (for example <c>"Name"</c> or <c>"Address.City"</c>).
    /// The path is resolved against each row object with public instance properties (reflection; for NativeAOT use
    /// <see cref="ValueGetter"/>/<see cref="ValueSetter"/> or <see cref="DataGridTextColumn.Create{TRow, TValue}"/>).
    /// </summary>
    public string? Binding
    {
        get => _binding;
        [RequiresUnreferencedCode(DataGridTrimMessages.ReflectionBinding)]
        set
        {
            if (_binding == value) return;
            _binding = value;
            _bindingAccessor = string.IsNullOrEmpty(value) ? null : ReflectionBindingAccessor.Create(value!);
            Owner?.OnColumnContentChanged(this);
        }
    }

    internal void SetAutoBinding(string path, ReflectionBindingAccessor accessor)
    {
        _binding = path;
        _bindingAccessor = accessor;
    }

    /// <summary>
    /// The property path used for sorting; defaults to <see cref="Binding"/> when null.
    /// For NativeAOT, use <see cref="SortValueGetter"/> or <see cref="ValueGetter"/> instead.
    /// </summary>
    public string? SortMemberPath
    {
        get => _sortMemberPath;
        [RequiresUnreferencedCode(DataGridTrimMessages.ReflectionBinding)]
        set
        {
            if (_sortMemberPath == value) return;
            _sortMemberPath = value;
            _sortPathGetter = string.IsNullOrEmpty(value) ? null : item => DataGridBinding.Get(item, value);
            Owner?.OnColumnLayoutChanged();
        }
    }

    /// <summary>
    /// Trim- and NativeAOT-safe value reader. When set, takes precedence over <see cref="Binding"/> without reflection.
    /// </summary>
    public Func<object?, object?>? ValueGetter
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Owner?.OnColumnContentChanged(this);
        }
    }

    /// <summary>
    /// Trim- and NativeAOT-safe value writer. When set, takes precedence over <see cref="Binding"/> without reflection.
    /// </summary>
    public Action<object?, object?>? ValueSetter { get; set; }

    /// <summary>
    /// Trim- and NativeAOT-safe sort key selector. When set, takes precedence over <see cref="SortMemberPath"/> and <see cref="Binding"/>.
    /// </summary>
    public Func<object?, object?>? SortValueGetter
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Owner?.OnColumnLayoutChanged();
        }
    }

    /// <summary>
    /// Optional target value type used to parse edited cell drafts when <see cref="ValueGetter"/>/<see cref="ValueSetter"/> is used without reflection.
    /// </summary>
    public Type? ValueType { get; set; }

    DataGridLength? _width;
    DataGridSortDirection _sortDirection;

    /// <summary>The grid that currently displays this column; used to rebuild when a column property changes.</summary>
    internal DataGrid? Owner { get; set; }

    /// <summary>This column's width; when null the grid's <see cref="DataGrid.ColumnWidth"/> applies.</summary>
    public DataGridLength? Width
    {
        get => _width;
        set
        {
            if (_width.HasValue == value.HasValue && (!value.HasValue || _width!.Value.Equals(value.Value))) return;
            _width = value;
            Owner?.OnColumnLayoutChanged();
        }
    }

    /// <summary>The smallest width this column can receive, in logical pixels.</summary>
    public double MinWidth { get; set; } = 24;

    /// <summary>The largest width this column can receive, in logical pixels.</summary>
    public double MaxWidth { get; set; } = double.PositiveInfinity;

    /// <summary>Whether clicking the header may sort by this column.</summary>
    public bool CanUserSort { get; set; } = true;

    /// <summary>The current sort direction of this column (managed by the grid when its header is clicked).</summary>
    public DataGridSortDirection SortDirection
    {
        get => _sortDirection;
        set
        {
            if (_sortDirection == value) return;
            _sortDirection = value;
            Owner?.OnColumnLayoutChanged();
        }
    }

    /// <summary>An optional comparer used for sorting; when null the values are compared through <see cref="IComparable"/>.</summary>
    public IComparer? Comparer
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            Owner?.OnColumnLayoutChanged();
        }
    }

    /// <summary>Whether this column's cells are read-only even when the grid is editable.</summary>
    public bool IsReadOnly { get; set; }

    /// <summary>The width assigned by the most recent layout, in logical pixels.</summary>
    public double ActualWidth { get; internal set; }

    /// <summary>True when this column was produced by <see cref="DataGrid.AutoGenerateColumns"/>.</summary>
    internal bool IsAutoGenerated { get; set; }

    /// <summary>Whether cells in this column can enter edit mode.</summary>
    public virtual bool CanEdit => !IsReadOnly && !(ValueGetter is not null && ValueSetter is null && string.IsNullOrEmpty(_binding));

    /// <summary>Builds the cell content shown when the cell is not being edited.</summary>
    internal abstract Node BuildDisplay(DataGridCell cell);

    /// <summary>Builds the editor shown while the cell is being edited, or null when the column cannot be edited.</summary>
    internal virtual Node? BuildEditor(DataGridCell cell) => null;

    /// <summary>Parses editor text into the property type of <paramref name="item"/>.</summary>
    internal virtual bool TryParseDraft(object? item, string? draft, out object? value, out string? error)
    {
        Type? targetType = ValueType;
        if (targetType is null)
        {
            if (ValueGetter is not null)
                targetType = ValueGetter(item)?.GetType() ?? typeof(string);
            else
                targetType = _bindingAccessor?.GetValueType(item);
        }
        return DataGridBinding.TryConvert(draft, targetType, out value, out error);
    }

    /// <summary>Reads this column's value from a row.</summary>
    internal bool TryGetValue(object? item, out object? value)
    {
        if (ValueGetter is not null)
        {
            value = item is null ? null : ValueGetter(item);
            return value is not null;
        }
        if (_bindingAccessor is not null)
        {
            value = _bindingAccessor.Get(item);
            return value is not null;
        }
        value = null;
        return false;
    }

    /// <summary>Reads this column's value, or null when it cannot be read.</summary>
    internal object? GetValue(object? item)
    {
        if (ValueGetter is not null)
            return item is null ? null : ValueGetter(item);
        return _bindingAccessor?.Get(item);
    }

    /// <summary>Writes this column's value back to the row through its setter or property path.</summary>
    internal bool TrySetValue(object? item, object? value, out string? error)
    {
        if (ValueSetter is not null)
        {
            error = null;
            if (item is null)
            {
                error = "The row is null.";
                return false;
            }
            try
            {
                ValueSetter(item, value);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.InnerException?.Message ?? ex.Message;
                return false;
            }
        }
        if (ValueGetter is not null && string.IsNullOrEmpty(_binding))
        {
            error = "The column is read-only.";
            return false;
        }
        if (_bindingAccessor is not null)
            return _bindingAccessor.TrySet(item, value, out error);
        error = item is null ? "The row is null." : "The column has no binding.";
        return false;
    }

    /// <summary>The value used for sorting (<see cref="SortValueGetter"/> / <see cref="SortMemberPath"/> when supplied).</summary>
    internal object? GetSortValue(object? item)
    {
        if (SortValueGetter is not null)
            return item is null ? null : SortValueGetter(item);
        if (_sortPathGetter is not null)
            return _sortPathGetter(item);
        if (ValueGetter is not null)
            return item is null ? null : ValueGetter(item);
        return _bindingAccessor?.Get(item);
    }

    internal Type? GetBindingValueType(object? item) => _bindingAccessor?.GetValueType(item);

    /// <summary>The text used by <see cref="DataGridLengthUnitType.Auto"/> width estimation.</summary>
    internal virtual string GetCellText(object? item)
    {
        var value = GetValue(item);
        return Convert.ToString(value, CultureInfo.CurrentCulture) ?? "";
    }

    /// <summary>The header text used for auto sizing and the accessibility name.</summary>
    internal string GetHeaderText()
    {
        if (Header is Node) return "";
        return Convert.ToString(Header, CultureInfo.CurrentCulture) ?? "";
    }

    internal Node BuildHeaderContent()
    {
        if (Header is Node node) return node;
        return new UIText(GetHeaderText());
    }
}

/// <summary>A column whose cells show and edit a formatted text value.</summary>
public sealed class DataGridTextColumn : DataGridColumn
{
    /// <summary>An optional formatter; when null the value is formatted with the current culture.</summary>
    public Func<object?, string?>? Formatter
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Owner?.OnColumnContentChanged(this);
        }
    }

    /// <summary>An optional composite format string passed to <see cref="IFormattable"/>.</summary>
    public string? FormatString
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Owner?.OnColumnContentChanged(this);
        }
    }

    /// <summary>Formats a row value for display.</summary>
    internal string Format(object? item)
    {
        if (!TryGetValue(item, out var value)) return "";
        if (Formatter is not null) return Formatter(value) ?? "";
        if (value is IFormattable formattable && !string.IsNullOrEmpty(FormatString))
            return formattable.ToString(FormatString, CultureInfo.CurrentCulture);
        return Convert.ToString(value, CultureInfo.CurrentCulture) ?? "";
    }

    /// <summary>
    /// Creates a trim- and NativeAOT-safe text column backed by compiled delegates instead of reflection.
    /// </summary>
    public static DataGridTextColumn Create<TRow, TValue>(
        object? header,
        Func<TRow, TValue> getter,
        Action<TRow, TValue>? setter = null,
        Func<TRow, object?>? sortKey = null,
        string? formatString = null,
        Func<TValue, string?>? formatter = null)
    {
        if (getter is null) throw new ArgumentNullException(nameof(getter));
        return new DataGridTextColumn
        {
            Header = header,
            ValueGetter = item => item is TRow row ? getter(row) : null,
            ValueSetter = setter is null ? null : (item, val) =>
            {
                if (item is TRow row)
                    setter(row, val is null ? default! : (TValue)val);
            },
            SortValueGetter = sortKey is null ? null : item => item is TRow row ? sortKey(row) : null,
            ValueType = typeof(TValue),
            IsReadOnly = setter is null,
            FormatString = formatString,
            Formatter = formatter is null ? null : val => val is TValue typed ? formatter(typed) : Convert.ToString(val, CultureInfo.CurrentCulture),
        };
    }

    internal override Node BuildDisplay(DataGridCell cell) => new UIText(Format(cell.Item));

    internal override Node? BuildEditor(DataGridCell cell) => cell.Grid.BuildTextEditor();

    internal override string GetCellText(object? item) => Format(item);
}

/// <summary>A column whose cells show a check box and toggle a boolean value.</summary>
public sealed class DataGridCheckBoxColumn : DataGridColumn
{
    /// <summary>Whether the value currently shown by the row is checked.</summary>
    internal bool IsChecked(object? item)
    {
        var value = GetValue(item);
        if (value is bool flag) return flag;
        if (value is null) return false;
        try
        {
            return Convert.ToBoolean(value, CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates a trim- and NativeAOT-safe checkbox column backed by compiled delegates instead of reflection.
    /// </summary>
    public static DataGridCheckBoxColumn Create<TRow>(
        object? header,
        Func<TRow, bool> getter,
        Action<TRow, bool>? setter = null)
    {
        if (getter is null) throw new ArgumentNullException(nameof(getter));
        return new DataGridCheckBoxColumn
        {
            Header = header,
            ValueGetter = item => item is TRow row ? getter(row) : false,
            ValueSetter = setter is null ? null : (item, val) =>
            {
                if (item is TRow row)
                    setter(row, val is bool b ? b : Convert.ToBoolean(val, CultureInfo.InvariantCulture));
            },
            ValueType = typeof(bool),
            IsReadOnly = setter is null,
        };
    }

    internal override Node BuildDisplay(DataGridCell cell) => cell.Grid.BuildCheckBox(cell, IsChecked(cell.Item), editable: false);

    internal override Node? BuildEditor(DataGridCell cell) =>
        cell.Grid.BuildCheckBox(cell, cell.Grid.EditBoolDraft, editable: true);

    internal override bool TryParseDraft(object? item, string? draft, out object? value, out string? error) =>
        DataGridBinding.TryConvert(draft, ValueType ?? (ValueGetter is not null ? typeof(bool) : GetBindingValueType(item)) ?? typeof(bool), out value, out error);

    internal override string GetCellText(object? item) => IsChecked(item) ? "true" : "false";
}

/// <summary>A read-only column whose cells come from a template.</summary>
public sealed class DataGridTemplateColumn : DataGridColumn
{
    /// <summary>Builds the content of a cell from its row item. Null shows the item through <see cref="Node.From"/>.</summary>
    public Func<object?, Node>? CellTemplate { get; set; }

    /// <inheritdoc />
    public override bool CanEdit => false;

    internal override Node BuildDisplay(DataGridCell cell) =>
        CellTemplate?.Invoke(cell.Item) ?? Node.From(cell.Item) ?? new UIText("");
}

/// <summary>
/// Captures reflection-based binding delegates behind a <see cref="RequiresUnreferencedCodeAttribute"/> factory so
/// callers that only use typed delegates never reach <see cref="DataGridBinding"/> reflection helpers during trimming.
/// </summary>
internal sealed class ReflectionBindingAccessor
{
    public delegate bool TrySetDelegate(object? item, object? value, out string? error);

    public required Func<object?, object?> Get { get; init; }
    public required Func<object?, Type?> GetValueType { get; init; }
    public required TrySetDelegate TrySet { get; init; }

    [RequiresUnreferencedCode(DataGridTrimMessages.ReflectionBinding)]
    public static ReflectionBindingAccessor Create(string path) => new()
    {
        Get = item => DataGridBinding.Get(item, path),
        GetValueType = item => DataGridBinding.GetValueType(item, path),
        TrySet = (object? item, object? value, out string? error) => DataGridBinding.TrySet(item, path, value, out error),
    };
}
