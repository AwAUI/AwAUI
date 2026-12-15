using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AwAUI.Controls.Primitives;
using AwAUI.Icons.Lucide;
using AwAUI.Layout;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn;

/// <summary>A quick-select preset shown alongside the <see cref="DatePicker"/> calendar.</summary>
public sealed record DatePickerPreset(string Label, DateTime? Date = null, CalendarRange? Range = null);

/// <summary>
/// A button that shows the selected date (or range) and opens a <see cref="Calendar"/> in a popover.
/// Selection is controlled through <see cref="SelectedDate"/> / <see cref="SelectedDateChanged"/> (single mode) or
/// <see cref="RangeStart"/> / <see cref="RangeEnd"/> / <see cref="RangeChanged"/> (range mode), and uncontrolled through the
/// corresponding <c>Default…</c> values. The popover closes after a complete selection unless <see cref="CloseOnSelect"/> is
/// false; in range mode it stays open after the first click and closes when the second endpoint is chosen.
/// The trigger is keyboard operable (Enter/Space toggle, ArrowDown/ArrowUp open) and exposes
/// <c>aria-haspopup="dialog"</c> and <c>aria-expanded</c>.
/// </summary>
public sealed partial class DatePicker : Component
{
    const string TriggerClass =
        "w-full min-w-0 justify-start gap-2 px-3 py-2 text-left font-normal " +
        "aria-invalid:border-destructive aria-invalid:ring-destructive/20 dark:aria-invalid:ring-destructive/40";
    const string PlaceholderClass = "text-muted-foreground";
    const string ContentClass = "w-auto p-0";
    const string FooterClass = "flex items-center justify-end border-t p-2";
    const string ClearClass =
        "inline-flex h-8 items-center justify-center rounded-md px-2 text-sm font-medium text-muted-foreground " +
        "hover:bg-accent hover:text-accent-foreground focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 " +
        "disabled:pointer-events-none disabled:opacity-50";
    const string InlineClearClass =
        "absolute top-1/2 right-2 inline-flex size-5 -translate-y-1/2 items-center justify-center rounded-xs text-muted-foreground " +
        "hover:bg-accent hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50 outline-none";
    const string PresetsClass = "flex flex-col gap-1 border-b p-2 sm:border-r sm:border-b-0";
    const string PresetButtonClass =
        "inline-flex h-8 w-full items-center justify-start rounded-md px-2.5 text-sm font-normal whitespace-nowrap " +
        "hover:bg-accent hover:text-accent-foreground focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50 outline-none";

    readonly ControllableState<DateTime?> _selected = new();
    readonly ControllableState<CalendarRange?> _range = new();
    readonly ControllableState<IReadOnlyList<DateTime>?> _multiple = new();
    readonly ControllableState<bool> _open = new();

    /// <summary>Selection model. <see cref="CalendarSelectionMode.Single"/> (default), <see cref="CalendarSelectionMode.Range"/>, or <see cref="CalendarSelectionMode.Multiple"/>.</summary>
    public CalendarSelectionMode Mode { get; set; } = CalendarSelectionMode.Single;

    // ---------------------------------------------------------------- single mode

    /// <summary>Controlled selection. A value only takes effect when non-null or <see cref="IsSelectedDateControlled"/> is set.</summary>
    public DateTime? SelectedDate { get; set; }

    /// <summary>Selection used before the user picks a date (uncontrolled).</summary>
    public DateTime? DefaultSelectedDate { get; set; }

    /// <summary>Treats <see cref="SelectedDate"/> as controlled even when it is <c>null</c> (no selection).</summary>
    public bool IsSelectedDateControlled { get; set; }

    /// <summary>Receives each selection and supports <c>@bind-SelectedDate</c>.</summary>
    public Action<DateTime?>? SelectedDateChanged { get; set; }

    /// <summary>Alias for <see cref="SelectedDateChanged"/>.</summary>
    public Action<DateTime?>? OnSelectedDateChange { get; set; }

    /// <summary>Alias for <see cref="SelectedDateChanged"/>.</summary>
    public Action<DateTime?>? OnSelect { get; set; }

    // ---------------------------------------------------------------- multiple mode

    /// <summary>Controlled set of selected dates in <see cref="CalendarSelectionMode.Multiple"/>.</summary>
    public IReadOnlyList<DateTime>? SelectedDates { get; set; }

    /// <summary>Initially selected dates in <see cref="CalendarSelectionMode.Multiple"/> (uncontrolled).</summary>
    public IReadOnlyList<DateTime>? DefaultSelectedDates { get; set; }

    /// <summary>Treats <see cref="SelectedDates"/> as controlled even when it is <c>null</c>.</summary>
    public bool IsSelectedDatesControlled { get; set; }

    /// <summary>Receives the sorted selected dates in <see cref="CalendarSelectionMode.Multiple"/>.</summary>
    public Action<IReadOnlyList<DateTime>>? SelectedDatesChanged { get; set; }

    /// <summary>Alias for <see cref="SelectedDatesChanged"/>.</summary>
    public Action<IReadOnlyList<DateTime>>? OnSelectedDatesChange { get; set; }

    // ---------------------------------------------------------------- range mode

    /// <summary>Controlled range start (null while no range is selected).</summary>
    public DateTime? RangeStart { get; set; }

    /// <summary>Controlled range end; null while only the first endpoint has been chosen.</summary>
    public DateTime? RangeEnd { get; set; }

    /// <summary>Range used before the user picks dates (uncontrolled).</summary>
    public DateTime? DefaultRangeStart { get; set; }

    /// <summary>Second endpoint of the uncontrolled default range.</summary>
    public DateTime? DefaultRangeEnd { get; set; }

    /// <summary>Treats <see cref="RangeStart"/> / <see cref="RangeEnd"/> as controlled even when both are <c>null</c>.</summary>
    public bool IsRangeControlled { get; set; }

    /// <summary>Receives each range change as (start, end); end is null while only the first endpoint is chosen.</summary>
    public Action<DateTime?, DateTime?>? RangeChanged { get; set; }

    /// <summary>Alias for <see cref="RangeChanged"/>.</summary>
    public Action<DateTime?, DateTime?>? OnRangeChange { get; set; }

    /// <summary>Text shown while no range is selected. Falls back to <see cref="Placeholder"/>.</summary>
    public string? RangePlaceholder { get; set; }

    /// <summary>Format string for each endpoint of a range. Defaults to <c>MMM d, yyyy</c>.</summary>
    public string? RangeFormat { get; set; } = "MMM d, yyyy";

    /// <summary>Text between the two formatted endpoints. Defaults to <c>" - "</c>.</summary>
    public string RangeSeparator { get; set; } = " - ";

    // ---------------------------------------------------------------- popover

    /// <summary>Controlled popover state; null leaves it uncontrolled.</summary>
    public bool? Open { get; set; }

    public bool DefaultOpen { get; set; }

    public Action<bool>? OpenChanged { get; set; }

    public Action<bool>? OnOpenChange { get; set; }

    /// <summary>Text shown while no date is selected.</summary>
    public string? Placeholder { get; set; } = "Pick a date";

    /// <summary>Standard date format string used for the single-mode trigger label. Defaults to the short date pattern.</summary>
    public string? Format { get; set; } = "d";

    /// <summary>Culture used for the label and the calendar. Defaults to <see cref="CultureInfo.CurrentCulture"/>.</summary>
    public CultureInfo? Culture { get; set; }

    public DateTime? MinDate { get; set; }

    public DateTime? MaxDate { get; set; }

    /// <summary>Alias for <see cref="MinDate"/>.</summary>
    public DateTime? FromDate { get; set; }

    /// <summary>Alias for <see cref="MaxDate"/>.</summary>
    public DateTime? ToDate { get; set; }

    public Func<DateTime, bool>? DisabledDates { get; set; }

    /// <summary>Alias for <see cref="DisabledDates"/>.</summary>
    public Func<DateTime, bool>? IsDateDisabled { get; set; }

    public DayOfWeek? FirstDayOfWeek { get; set; }

    /// <summary>First day of the week as 0 = Sunday … 6 = Saturday.</summary>
    public int? WeekStartsOn { get; set; }

    /// <summary>Number of consecutive months shown in the popover. Default 1.</summary>
    public int NumberOfMonths { get; set; } = 1;

    /// <summary>Controlled visible month of the popover calendar.</summary>
    public DateTime? Month { get; set; }

    /// <summary>Receives month navigation from the popover calendar.</summary>
    public Action<DateTime>? MonthChanged { get; set; }

    /// <summary>Month shown when the popover first opens without a selection. Defaults to the selection, then today.</summary>
    public DateTime? DefaultDisplayDate { get; set; }

    public bool ShowOutsideDays { get; set; } = true;

    public bool ShowWeekNumbers { get; set; }

    public CalendarCaptionLayout CaptionLayout { get; set; }

    public bool ShowYearNavigation { get; set; }

    /// <summary>Optional start year forwarded to the calendar's dropdown year selector.</summary>
    public int? FromYear { get; set; }

    /// <summary>Optional end year forwarded to the calendar's dropdown year selector.</summary>
    public int? ToYear { get; set; }

    /// <summary>Optional quick-select presets rendered beside the calendar.</summary>
    public IReadOnlyList<DatePickerPreset>? Presets { get; set; }

    public string? Id { get; set; }

    public bool Invalid { get; set; }

    /// <summary>Adds a Clear action to the popover footer.</summary>
    public bool ShowClear { get; set; }

    /// <summary>Text of the Clear action.</summary>
    public string ClearLabel { get; set; } = "Clear";

    /// <summary>Accessible name of the popover dialog.</summary>
    public string ContentLabel { get; set; } = "Choose date";

    /// <summary>Closes the popover after a date is selected. Default true.</summary>
    public bool CloseOnSelect { get; set; } = true;

    public Side Side { get; set; } = Side.Bottom;

    public PopperAlign Align { get; set; } = PopperAlign.Start;

    public float SideOffset { get; set; } = 4;

    public float CollisionPadding { get; set; } = 8;

    public Direction? Dir { get; set; }

    public bool Disabled { get; set; }

    /// <summary>Extra classes for the trigger button.</summary>
    public string? Class { get; set; }

    public Ref<Element>? Ref { get; set; }

    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var culture = Culture ?? CultureInfo.CurrentCulture;
        bool rangeMode = Mode == CalendarSelectionMode.Range;
        bool multipleMode = Mode == CalendarSelectionMode.Multiple;

        var singleChanged = SelectedDateChanged + OnSelect + OnSelectedDateChange;
        bool isSingleControlled = IsSelectedDateControlled
            || SelectedDate is not null
            || (_selected.IsControlled && singleChanged is not null);
        DateTime? selected = _selected.Sync(
            isSingleControlled,
            SelectedDate,
            DefaultSelectedDate,
            singleChanged);
        selected = selected?.Date;

        CalendarRange? controlledRange = ControlledRange();
        CalendarRange? defaultRange = DefaultRange();
        var rangeHandler = RangeChanged + OnRangeChange;
        bool isRangeControlled = IsRangeControlled
            || controlledRange is not null
            || (_range.IsControlled && rangeHandler is not null);
        CalendarRange? range = _range.Sync(
            isRangeControlled,
            controlledRange,
            defaultRange,
            changed =>
            {
                if (rangeHandler is null) return;
                if (changed is { } value) rangeHandler(value.Start, value.End);
                else rangeHandler(null, null);
            });

        IReadOnlyList<DateTime>? controlledDates = NormalizeDates(SelectedDates);
        IReadOnlyList<DateTime>? defaultDates = NormalizeDates(DefaultSelectedDates);
        var multipleHandler = SelectedDatesChanged + OnSelectedDatesChange;
        bool isMultipleControlled = IsSelectedDatesControlled
            || controlledDates is not null
            || (_multiple.IsControlled && multipleHandler is not null);
        IReadOnlyList<DateTime>? multiple = _multiple.Sync(
            isMultipleControlled,
            controlledDates,
            defaultDates,
            dates => multipleHandler?.Invoke(dates ?? Array.Empty<DateTime>()));

        bool open = _open.Sync(Open, DefaultOpen, OpenChanged + OnOpenChange);
        bool empty = rangeMode
            ? range is null
            : multipleMode
                ? (multiple is null || multiple.Count == 0)
                : selected is null;
        bool showInlineClear = ShowClear && !empty && !Disabled;

        var trigger = TabsParts.Style(new UIButton { Id = Id, Disabled = Disabled, Ref = Ref },
            "date-picker-trigger",
            Button.VariantsClass(ButtonVariant.Outline, ButtonSize.Default,
                TriggerClass + (empty ? " " + PlaceholderClass : "") + (showInlineClear ? " pr-8" : "")),
            Class, Rest);
        trigger.Attributes["type"] = "button";
        trigger.Attributes["data-state"] = open ? "open" : "closed";
        trigger.Attributes["data-placeholder"] = empty ? "" : null;
        trigger.Attributes["data-empty"] = empty ? "true" : null;
        trigger.Attributes["data-disabled"] = Disabled ? "" : null;
        trigger.Attributes["data-selection-mode"] = rangeMode ? "range" : multipleMode ? "multiple" : "single";
        trigger.Attributes["aria-disabled"] = TabsParts.Bool(Disabled);
        if (Invalid) trigger.Attributes["aria-invalid"] = "true";
        trigger.Children.Add(SelectParts.Glyph(LucideIcons.Calendar, "date-picker-icon", "size-4 shrink-0 text-muted-foreground"));
        trigger.Children.Add(new UIText(Label(selected, range, multiple, culture)));
        trigger.OnKeyDown = EventComposition.Compose(trigger.OnKeyDown, e =>
        {
            if (e.DefaultPrevented || Disabled || open) return;
            if (e.Key is "ArrowDown" or "ArrowUp")
            {
                e.PreventDefault();
                _open.Set(true);
            }
        });

        DateTime? firstMultiple = multiple is { Count: > 0 } ? multiple[0] : (DateTime?)null;
        var calendar = new Calendar
        {
            SelectionMode = Mode,
            SelectedDate = !rangeMode && !multipleMode ? selected : null,
            IsSelectedDateControlled = !rangeMode && !multipleMode,
            SelectedDateChanged = !rangeMode && !multipleMode ? OnDateSelected : null,
            RangeStart = rangeMode ? range?.Start : null,
            RangeEnd = rangeMode ? range?.End : null,
            IsRangeControlled = rangeMode,
            RangeChanged = rangeMode ? OnCalendarRange : null,
            SelectedDates = multipleMode ? multiple : null,
            IsSelectedDatesControlled = multipleMode,
            SelectedDatesChanged = multipleMode ? OnCalendarMultiple : null,
            DisplayDate = Month,
            DisplayDateChanged = MonthChanged,
            DefaultDisplayDate = DefaultDisplayDate ?? selected ?? range?.Start ?? firstMultiple,
            NumberOfMonths = NumberOfMonths,
            MinDate = MinDate ?? FromDate,
            MaxDate = MaxDate ?? ToDate,
            DisabledDates = DisabledDates,
            IsDateDisabled = IsDateDisabled,
            FirstDayOfWeek = FirstDayOfWeek,
            WeekStartsOn = WeekStartsOn,
            ShowOutsideDays = ShowOutsideDays,
            ShowWeekNumbers = ShowWeekNumbers,
            CaptionLayout = CaptionLayout,
            ShowYearNavigation = ShowYearNavigation,
            FromYear = FromYear,
            ToYear = ToYear,
            Dir = Dir,
            Disabled = Disabled,
            Culture = culture,
            Class = "bg-transparent",
        };

        var contentChildren = new NodeList();
        if (Presets is { Count: > 0 } presets)
        {
            var presetList = new Div { Class = PresetsClass };
            presetList.Attributes["data-slot"] = "date-picker-presets";
            foreach (var preset in presets)
            {
                var currentPreset = preset;
                var presetButton = TabsParts.Style(new UIButton { Disabled = Disabled },
                    "date-picker-preset", PresetButtonClass, null, null);
                presetButton.Attributes["type"] = "button";
                presetButton.Children.Add(new UIText(currentPreset.Label));
                presetButton.OnClick = EventComposition.Compose(presetButton.OnClick, e =>
                {
                    if (e.DefaultPrevented || Disabled) return;
                    ApplyPreset(currentPreset);
                });
                presetList.Children.Add(presetButton);
            }
            var body = new Div { Class = "flex flex-col sm:flex-row", Children = new NodeList { presetList, calendar } };
            contentChildren.Add(body);
        }
        else
        {
            contentChildren.Add(calendar);
        }

        if (ShowClear)
        {
            var footer = new Div { Children = new NodeList { BuildClearButton() } };
            footer.Attributes["data-slot"] = "date-picker-footer";
            footer.Class = FooterClass;
            contentChildren.Add(footer);
        }

        var content = new PopoverContent
        {
            Side = Side,
            Align = Align,
            SideOffset = SideOffset,
            CollisionPadding = CollisionPadding,
            Class = ContentClass,
            Children = contentChildren,
            Rest = new AttributeDictionary { ["aria-label"] = ContentLabel },
        };

        Node triggerNode = new PopoverTrigger { AsChild = true, Children = new NodeList { trigger } };
        if (showInlineClear)
        {
            var inlineClear = new UIButton
            {
                Class = InlineClearClass,
                Disabled = Disabled,
                AriaLabel = ClearLabel,
                TabIndex = -1,
                Children = new NodeList { SelectParts.Glyph(LucideIcons.X, "date-picker-clear-icon", "size-3.5") },
                OnPointerDown = e => { e.PreventDefault(); e.StopPropagation(); },
                OnClick = e =>
                {
                    if (e.DefaultPrevented || Disabled) return;
                    e.PreventDefault();
                    e.StopPropagation();
                    ClearSelection();
                },
            };
            inlineClear.Attributes["type"] = "button";
            inlineClear.Attributes["data-slot"] = "date-picker-trigger-clear";
            var wrapper = new Div { Class = "relative w-full", Children = new NodeList { triggerNode, inlineClear } };
            wrapper.Attributes["data-slot"] = "date-picker-trigger-wrapper";
            triggerNode = wrapper;
        }

        return new Popover
        {
            Open = open,
            OnOpenChange = SetOpen,
            Children = new NodeList
            {
                triggerNode,
                content,
            },
        };
    }

    static IReadOnlyList<DateTime>? NormalizeDates(IReadOnlyList<DateTime>? dates)
    {
        if (dates is null) return null;
        return dates.Select(static d => d.Date).Distinct().OrderBy(static d => d).ToList();
    }

    CalendarRange? ControlledRange()
    {
        if (RangeStart is { } start) return new CalendarRange(start.Date, RangeEnd?.Date);
        if (RangeEnd is { } end) return new CalendarRange(end.Date, end.Date);
        return null;
    }

    CalendarRange? DefaultRange()
    {
        if (DefaultRangeStart is { } start) return new CalendarRange(start.Date, DefaultRangeEnd?.Date);
        if (DefaultRangeEnd is { } end) return new CalendarRange(end.Date, end.Date);
        return null;
    }

    string Label(DateTime? selected, CalendarRange? range, IReadOnlyList<DateTime>? multiple, CultureInfo culture)
    {
        if (Mode == CalendarSelectionMode.Range)
        {
            if (range is not { } value) return RangePlaceholder ?? Placeholder ?? "";
            var format = string.IsNullOrEmpty(RangeFormat) ? (string.IsNullOrEmpty(Format) ? "d" : Format) : RangeFormat;
            var start = value.Start.ToString(format, culture);
            if (value.End is not { } end) return start;
            return start + RangeSeparator + end.ToString(format, culture);
        }

        if (Mode == CalendarSelectionMode.Multiple)
        {
            if (multiple is null || multiple.Count == 0) return Placeholder ?? "";
            var multiFormat = string.IsNullOrEmpty(Format) ? "d" : Format;
            if (multiple.Count == 1) return multiple[0].ToString(multiFormat, culture);
            if (multiple.Count <= 3)
                return string.Join(", ", multiple.Select(d => d.ToString(multiFormat, culture)));
            return string.Format(culture, "{0} dates selected", multiple.Count);
        }

        if (selected is not { } date) return Placeholder ?? "";
        var singleFormat = string.IsNullOrEmpty(Format) ? "d" : Format;
        return date.ToString(singleFormat, culture);
    }

    UIButton BuildClearButton()
    {
        var button = TabsParts.Style(new UIButton { Disabled = Disabled }, "date-picker-clear", ClearClass, null, null);
        button.Attributes["type"] = "button";
        button.Attributes["data-disabled"] = Disabled ? "" : null;
        button.Attributes["aria-disabled"] = TabsParts.Bool(Disabled);
        button.Children.Add(new UIText(ClearLabel));
        button.OnClick = EventComposition.Compose(button.OnClick, e =>
        {
            if (e.DefaultPrevented || Disabled) return;
            ClearSelection();
        });
        return button;
    }

    void ClearSelection()
    {
        _selected.Set(null);
        _range.Set(null);
        _multiple.Set(Array.Empty<DateTime>());
        _open.Set(false);
    }

    void ApplyPreset(DatePickerPreset preset)
    {
        if (Mode == CalendarSelectionMode.Range && preset.Range is { } range)
        {
            var ordered = range.Order();
            OnCalendarRange(ordered.Start, ordered.End);
            return;
        }
        if (preset.Date is { } date)
        {
            if (Mode == CalendarSelectionMode.Multiple)
            {
                OnCalendarMultiple(new[] { date.Date });
                if (CloseOnSelect) _open.Set(false);
            }
            else if (Mode == CalendarSelectionMode.Range)
            {
                OnCalendarRange(date.Date, date.Date);
            }
            else
            {
                OnDateSelected(date.Date);
            }
        }
    }

    void OnDateSelected(DateTime? value)
    {
        _selected.Set(value?.Date);
        if (value is not null && CloseOnSelect) _open.Set(false);
    }

    void OnCalendarRange(DateTime? start, DateTime? end)
    {
        CalendarRange? range = start is null ? null : new CalendarRange(start.Value.Date, end?.Date);
        _range.Set(range);
        if (range is { IsComplete: true } && CloseOnSelect) _open.Set(false);
    }

    void OnCalendarMultiple(IReadOnlyList<DateTime> dates)
    {
        _multiple.Set(NormalizeDates(dates) ?? Array.Empty<DateTime>());
    }

    void SetOpen(bool open)
    {
        if (open && Disabled) return;
        _open.Set(open);
    }
}
