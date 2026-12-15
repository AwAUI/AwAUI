using System.Globalization;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Platform;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn.Integration.S2;

/// <summary>
/// 表单 / 输入 / 选择 / 日期模块对照上游 shadcn/ui + Radix 的审计回归：InputGroup 控件继承 Input 基础样式与属性、
/// Calendar / DatePicker / Combobox 的受控清空、多月日历导航、Slider 的翻页键与提交值、InputOTP 粘贴、
/// Label / FormLabel 与 Checkbox / RadioGroup / Select 的关联、Form 的失焦校验与异步提交、Combobox 多选与 Button 加载态。
/// </summary>
public class FormAuditTests
{
    static readonly CultureInfo EnUs = new("en-US");
    static readonly DateTime January2026 = new(2026, 1, 1);

    static FormAuditTests() => ShadcnTheme.Register();

    static UIHarness Harness(Func<Node> render) =>
        new(render, appStyleSheets: true, width: 800, height: 600);

    static string? A(Element e, string name) => e.GetAttribute(name);

    static string Classes(Element e) => e.GetAttribute("class") ?? "";

    static List<Element> Slots(UIHarness h, string slot) => h.FindAll(e => A(e, "data-slot") == slot);

    static Element Slot(UIHarness h, string slot) => Slots(h, slot).Single();

    static Element Day(UIHarness h, string day) =>
        h.FindAll(e => A(e, "data-slot") == "calendar-day" && A(e, "data-day") == day && A(e, "data-outside") is null).Single();

    // ------------------------------------------------------------ input group

    [Fact]
    public void InputGroupInput_keeps_the_input_base_styling_and_forwards_input_props()
    {
        string? reported = null;
        var h = Harness(() => new InputGroup
        {
            Children =
            [
                new InputGroupAddon { Children = [new InputGroupText { Children = [new UIText("@")] }] },
                new InputGroupInput
                {
                    Id = "handle", Name = "handle", Invalid = true, Required = true, MaxLength = 3,
                    DefaultValue = "a", ValueChanged = v => reported = v,
                },
            ],
        });

        var input = h.ById("handle");
        Assert.Equal("input-group-control", A(input, "data-slot"));
        string classes = Classes(input);
        foreach (var expected in new[] { "h-9", "w-full", "min-w-0", "px-3", "py-1", "text-base", "md:text-sm",
                     "placeholder:text-muted-foreground", "selection:bg-primary", "disabled:opacity-50",
                     "flex-1", "rounded-none", "border-0", "bg-transparent", "shadow-none", "focus-visible:ring-0" })
            Assert.Contains(expected, classes.Split(' '));
        Assert.DoesNotContain("rounded-md", classes.Split(' '));
        Assert.DoesNotContain("shadow-xs", classes.Split(' '));

        Assert.Equal("handle", A(input, "name"));
        Assert.Equal("true", A(input, "aria-invalid"));
        Assert.Equal("true", A(input, "aria-required"));
        Assert.Equal("a", ((InputElement)input).Value);

        h.Click(input);
        h.TypeText("bcd");
        Assert.Equal("abc", reported);
        Assert.Equal("abc", ((InputElement)input).Value);
    }

    [Fact]
    public void InputGroupTextarea_keeps_the_textarea_base_styling()
    {
        var h = Harness(() => new InputGroup
        {
            Children = [new InputGroupTextarea { Id = "bio", Name = "bio", Invalid = true, Rows = 4 }],
        });

        var textarea = h.ById("bio");
        Assert.Equal("input-group-control", A(textarea, "data-slot"));
        string classes = Classes(textarea);
        foreach (var expected in new[] { "field-sizing-content", "min-h-16", "w-full", "px-3", "py-3", "text-base",
                     "placeholder:text-muted-foreground", "resize-none", "border-0", "bg-transparent", "shadow-none" })
            Assert.Contains(expected, classes.Split(' '));
        Assert.DoesNotContain("py-2", classes.Split(' '));
        Assert.Equal("true", A(textarea, "aria-invalid"));
        Assert.Equal("bio", A(textarea, "name"));
        Assert.Equal("4", A(textarea, "rows"));
    }

    // ------------------------------------------------------------ controlled clear

    [Fact]
    public void Calendar_controlled_selection_can_be_cleared_by_the_parent()
    {
        var selected = new State<DateTime?>(new DateTime(2026, 1, 10));
        var h = Harness(() => new Calendar
        {
            DefaultDisplayDate = January2026,
            Culture = EnUs,
            SelectedDate = selected.Value,
            SelectedDateChanged = v => selected.Value = v,
        });

        Assert.Equal("true", A(Day(h, "1/10/2026"), "aria-selected"));

        h.Click(Day(h, "1/12/2026"));
        Assert.Equal(new DateTime(2026, 1, 12), selected.Value);
        Assert.Equal("true", A(Day(h, "1/12/2026"), "aria-selected"));

        selected.Value = null;
        h.Frame();
        Assert.Empty(h.FindAll(e => A(e, "data-slot") == "calendar-day" && A(e, "aria-selected") == "true"));

        // Still controlled: the next click is reported and shown.
        h.Click(Day(h, "1/20/2026"));
        Assert.Equal(new DateTime(2026, 1, 20), selected.Value);
        Assert.Equal("true", A(Day(h, "1/20/2026"), "aria-selected"));
    }

    [Fact]
    public void DatePicker_controlled_selection_can_be_cleared_by_the_parent()
    {
        var selected = new State<DateTime?>(new DateTime(2026, 1, 15));
        var h = Harness(() => new DatePicker
        {
            DefaultDisplayDate = January2026,
            Culture = EnUs,
            SelectedDate = selected.Value,
            SelectedDateChanged = v => selected.Value = v,
        });

        var trigger = Slot(h, "date-picker-trigger");
        Assert.Equal("1/15/2026", trigger.TextContent);

        selected.Value = null;
        h.Frame();
        trigger = Slot(h, "date-picker-trigger");
        Assert.Equal("Pick a date", trigger.TextContent);
        Assert.Equal("true", A(trigger, "data-empty"));
    }

    [Fact]
    public void Combobox_controlled_value_can_be_cleared_by_the_parent()
    {
        var value = new State<string?>("banana");
        var h = Harness(() => new Combobox
        {
            Value = value.Value,
            ValueChanged = v => value.Value = v,
            Children =
            [
                new ComboboxItem { Value = "apple", Children = [new UIText("Apple")] },
                new ComboboxItem { Value = "banana", Children = [new UIText("Banana")] },
            ],
        });

        var input = (InputElement)Slot(h, "combobox-input");
        Assert.Equal("Banana", input.Value);

        value.Value = null;
        h.Frame();
        Assert.Equal("", ((InputElement)Slot(h, "combobox-input")).Value);
    }

    // ------------------------------------------------------------ multi-month calendar

    [Fact]
    public void Calendar_two_months_navigate_one_month_at_a_time_and_keep_keyboard_focus_aligned()
    {
        var h = Harness(() => new Calendar
        {
            DefaultDisplayDate = January2026,
            DefaultSelectedDate = new DateTime(2026, 1, 31),
            Culture = EnUs,
            NumberOfMonths = 2,
        });

        string[] Captions() => Slots(h, "calendar-caption").Select(c => c.TextContent).ToArray();
        Assert.Equal(new[] { "January 2026", "February 2026" }, Captions());

        // Crossing into the second visible month does not scroll the months.
        Day(h, "1/31/2026").Focus();
        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        Assert.Equal(new[] { "January 2026", "February 2026" }, Captions());
        Assert.Equal("2/1/2026", A(h.Focused!, "data-day"));
        Assert.Null(A(h.Focused!, "data-outside"));

        // Leaving the last visible month shifts by one month and focuses the in-month day, not an outside duplicate.
        Day(h, "2/28/2026").Focus();
        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        Assert.Equal(new[] { "February 2026", "March 2026" }, Captions());
        Assert.Equal("3/1/2026", A(h.Focused!, "data-day"));
        Assert.Null(A(h.Focused!, "data-outside"));

        h.Click(Slot(h, "calendar-next-month"));
        Assert.Equal(new[] { "March 2026", "April 2026" }, Captions());
        h.Click(Slot(h, "calendar-previous-month"));
        h.Click(Slot(h, "calendar-previous-month"));
        Assert.Equal(new[] { "January 2026", "February 2026" }, Captions());
    }

    // ------------------------------------------------------------ slider

    [Fact]
    public void Slider_page_keys_move_ten_steps_and_commit_the_new_value_when_controlled()
    {
        var commits = new List<double>();
        var changes = new List<double>();
        var h = Harness(() => new Slider
        {
            Id = "s", Min = 0, Max = 100, Step = 5,
            Value = 50, // Controlled and never updated: the commit must still carry the requested value.
            ValueChanged = changes.Add,
            OnValueCommit = commits.Add,
        });

        h.ById("s").Focus();
        h.Key(PhysicalKey.PageUp, "PageUp");
        Assert.Equal(100, changes[^1]);
        Assert.Equal(100, commits[^1]);

        h.Key(PhysicalKey.PageDown, "PageDown");
        Assert.Equal(0, changes[^1]);
        Assert.Equal(0, commits[^1]);

        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        Assert.Equal(55, commits[^1]);
        Assert.Equal("50", A(h.ById("s"), "aria-valuenow"));
    }

    [Fact]
    public void Slider_pointer_commit_reports_the_dragged_value()
    {
        var value = new State<double>(0);
        double? committed = null;
        var h = Harness(() => new Slider
        {
            Id = "s", Min = 0, Max = 100, Step = 1,
            Value = value.Value,
            ValueChanged = v => value.Value = v,
            OnValueCommit = v => committed = v,
        });

        var track = Slot(h, "slider-track").GetBoundingClientRect();
        var at = new Point(track.Left + track.Width * 0.5f, track.Center.Y);
        h.PointerDown(at);
        h.PointerMove(new Point(track.Left + track.Width * 0.75f, track.Center.Y));
        h.PointerUp(new Point(track.Left + track.Width * 0.75f, track.Center.Y));
        Assert.Equal(75, value.Value);
        Assert.Equal(75, committed);
    }

    [Fact]
    public void Slider_read_only_ignores_keyboard_and_exposes_aria_readonly()
    {
        double? changed = null;
        var h = Harness(() => new Slider { Id = "s", DefaultValue = 40, Max = 100, ReadOnly = true, ValueChanged = v => changed = v });

        var slider = h.ById("s");
        Assert.Equal("true", A(slider, "aria-readonly"));
        slider.Focus();
        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        h.Key(PhysicalKey.PageUp, "PageUp");
        Assert.Null(changed);
        Assert.Equal("40", A(h.ById("s"), "aria-valuenow"));
    }

    // ------------------------------------------------------------ input otp

    static List<Element> OtpSlots(UIHarness h) =>
        Slots(h, "input-otp-slot").OrderBy(e => int.Parse(A(e, "data-index")!, CultureInfo.InvariantCulture)).ToList();

    static Node Otp(Action<string> changed, string? defaultValue = null) => new InputOTP
    {
        MaxLength = 6,
        DefaultValue = defaultValue,
        ValueChanged = changed,
        Children =
        [
            new InputOTPGroup { Children = [new InputOTPSlot { Index = 0 }, new InputOTPSlot { Index = 1 }, new InputOTPSlot { Index = 2 }] },
            new InputOTPSeparator(),
            new InputOTPGroup { Children = [new InputOTPSlot { Index = 3 }, new InputOTPSlot { Index = 4 }, new InputOTPSlot { Index = 5 }] },
        ],
    };

    [Fact]
    public void InputOTP_paste_after_a_filled_slot_replaces_from_that_slot()
    {
        string? value = null;
        var h = Harness(() => Otp(v => value = v, "111111"));

        var slots = OtpSlots(h);
        h.Click(slots[1]);
        ((InputElement)slots[1]).SetSelectionRange(1, 1); // caret after the existing character
        h.TypeText("23");
        Assert.Equal("123111", value);
        Assert.True(OtpSlots(h)[3].IsFocused);
    }

    [Fact]
    public void InputOTP_paste_before_a_filled_slot_replaces_from_that_slot()
    {
        string? value = null;
        var h = Harness(() => Otp(v => value = v, "111111"));

        var slots = OtpSlots(h);
        h.Click(slots[0]);
        ((InputElement)slots[0]).SetSelectionRange(0, 0); // caret before the existing character
        h.TypeText("987654");
        Assert.Equal("987654", value);
        Assert.True(OtpSlots(h)[5].IsFocused);
    }

    [Fact]
    public void InputOTP_paste_into_an_empty_later_slot_fills_from_the_first_empty_slot()
    {
        string? value = null;
        var h = Harness(() => Otp(v => value = v));

        var slots = OtpSlots(h);
        h.Click(slots[4]);
        h.TypeText("123456");
        Assert.Equal("123456", value);
        var after = OtpSlots(h);
        for (int i = 0; i < 6; i++)
            Assert.Equal(((char)('1' + i)).ToString(), ((InputElement)after[i]).Value);
    }

    // ------------------------------------------------------------ label linkage

    [Fact]
    public void Label_for_a_checkbox_and_a_switch_toggles_them()
    {
        bool? isChecked = null, isOn = null;
        var h = Harness(() => new Div
        {
            Children =
            [
                new Label { For = "terms", Children = [new UIText("Accept terms")] },
                new Checkbox { Id = "terms", CheckedChanged = v => isChecked = v },
                new Label { For = "airplane", Children = [new UIText("Airplane mode")] },
                new Switch { Id = "airplane", CheckedChanged = v => isOn = v },
            ],
        });

        var labels = Slots(h, "label");
        h.Click(labels[0]);
        Assert.True(isChecked);
        Assert.True(h.ById("terms").IsFocused);
        h.Click(labels[1]);
        Assert.True(isOn);
    }

    [Fact]
    public void Label_for_a_radio_group_focuses_the_checked_item_without_changing_it()
    {
        string? changed = null;
        var h = Harness(() => new Div
        {
            Children =
            [
                new Label { For = "plan", Children = [new UIText("Plan")] },
                new RadioGroup
                {
                    Id = "plan",
                    DefaultValue = "pro",
                    ValueChanged = v => changed = v,
                    Children =
                    [
                        new RadioGroupItem { Id = "free", Value = "free" },
                        new RadioGroupItem { Id = "pro", Value = "pro" },
                    ],
                },
            ],
        });

        h.Click(Slot(h, "label"));
        Assert.True(h.ById("pro").IsFocused);
        Assert.Null(changed);
    }

    [Fact]
    public void FormLabel_for_a_radio_group_focuses_the_checked_item_and_checkbox_toggles()
    {
        var controller = new FormController();
        var h = Harness(() => new Form
        {
            Controller = controller,
            Children =
            [
                new FormField
                {
                    Name = "plan",
                    DefaultValue = "pro",
                    Children =
                    [
                        new FormItem
                        {
                            Children =
                            [
                                new FormLabel { Children = [new UIText("Plan")] },
                                new FormControl
                                {
                                    Children =
                                    [
                                        new RadioGroup
                                        {
                                            Children =
                                            [
                                                new RadioGroupItem { Id = "free", Value = "free" },
                                                new RadioGroupItem { Id = "pro", Value = "pro" },
                                            ],
                                        },
                                    ],
                                },
                            ],
                        },
                    ],
                },
                new FormField
                {
                    Name = "terms",
                    Children =
                    [
                        new FormItem
                        {
                            Children =
                            [
                                new FormLabel { Children = [new UIText("Terms")] },
                                new FormControl { Children = [new Checkbox()] },
                            ],
                        },
                    ],
                },
            ],
        });

        var labels = Slots(h, "label");
        h.Click(labels[0]);
        Assert.True(h.ById("pro").IsFocused);
        Assert.Equal("pro", controller.GetValue("plan"));

        h.Click(labels[1]);
        Assert.Equal("true", controller.GetValue("terms"));
    }

    [Fact]
    public void FormControl_wires_select_trigger_id_aria_and_label_after_a_failed_submit()
    {
        var controller = new FormController();
        var h = Harness(() => new Form
        {
            Controller = controller,
            Children =
            [
                new FormField
                {
                    Name = "fruit",
                    Validators = [FormValidators.Required("Pick a fruit.")],
                    Children =
                    [
                        new FormItem
                        {
                            Children =
                            [
                                new FormLabel { Children = [new UIText("Fruit")] },
                                new FormControl
                                {
                                    Children =
                                    [
                                        new Select
                                        {
                                            Children =
                                            [
                                                new SelectTrigger { Children = [new SelectValue { Placeholder = "Select" }] },
                                                new SelectContent
                                                {
                                                    Children = [new SelectItem { Value = "apple", Children = [new UIText("Apple")] }],
                                                },
                                            ],
                                        },
                                    ],
                                },
                                new FormDescription { Children = [new UIText("Your favourite.")] },
                                new FormMessage(),
                            ],
                        },
                    ],
                },
            ],
        });

        var trigger = Slot(h, "select-trigger");
        var label = Slot(h, "label");
        Assert.Equal(A(label, "for"), trigger.Id);

        Assert.False(controller.Submit());
        h.Frame();
        trigger = Slot(h, "select-trigger");
        Assert.Equal("true", A(trigger, "aria-invalid"));
        var message = Slot(h, "form-message");
        Assert.Contains(message.Id!, A(trigger, "aria-describedby")!.Split(' '));
        Assert.Contains(Slot(h, "form-description").Id!, A(trigger, "aria-describedby")!.Split(' '));
    }

    // ------------------------------------------------------------ form behaviour

    [Fact]
    public void Form_on_blur_mode_validates_when_the_control_loses_focus()
    {
        var controller = new FormController();
        var h = Harness(() => new Form
        {
            Controller = controller,
            ValidationMode = FormValidationMode.OnBlur,
            Children =
            [
                new FormField
                {
                    Name = "email",
                    Validators = [FormValidators.Required("Email is required.")],
                    Children =
                    [
                        new FormItem
                        {
                            Children =
                            [
                                new FormLabel { Children = [new UIText("Email")] },
                                new FormControl { Children = [new Input()] },
                                new FormMessage(),
                            ],
                        },
                    ],
                },
                new Button { Id = "next", Children = [new UIText("Next")] },
            ],
        });

        var input = h.FindAll(e => A(e, "data-form-control") == "true").Single();
        h.Click(input);
        Assert.Null(controller.GetError("email"));
        h.Click(h.ById("next"));
        Assert.Equal("Email is required.", controller.GetError("email"));
        Assert.Equal("Email is required.", Slot(h, "form-message").TextContent);
        Assert.Equal("true", A(h.FindAll(e => A(e, "data-form-control") == "true").Single(), "aria-invalid"));
    }

    [Fact]
    public async Task Form_async_submit_reports_submitting_until_the_handler_completes()
    {
        var controller = new FormController();
        var pending = new TaskCompletionSource();
        var h = Harness(() => new Form
        {
            Controller = controller,
            OnSubmitAsync = _ => pending.Task,
            Children = [new FormField { Name = "name", DefaultValue = "Ada", Children = [new FormItem()] }],
        });

        var submit = controller.SubmitAsync();
        Assert.True(controller.IsSubmitting);
        Assert.False(await controller.SubmitAsync()); // a second submit while one is in flight is ignored
        pending.SetResult();
        Assert.True(await submit);
        Assert.False(controller.IsSubmitting);
        Assert.Equal(1, controller.SubmitCount);
        h.Frame();
    }

    // ------------------------------------------------------------ combobox multiple

    [Fact]
    public void Combobox_multiple_shows_chips_removes_them_and_clears_all()
    {
        IReadOnlyList<string> values = Array.Empty<string>();
        var h = Harness(() => new Combobox
        {
            Multiple = true,
            Clearable = true,
            ValuesChanged = v => values = v,
            Children =
            [
                new ComboboxItem { Value = "apple", Children = [new UIText("Apple")] },
                new ComboboxItem { Value = "banana", Children = [new UIText("Banana")] },
                new ComboboxItem { Value = "cherry", Children = [new UIText("Cherry")] },
            ],
        });

        h.Click(Slot(h, "combobox-input"));
        var options = h.FindAll(e => e.Role == Role.Option && e.IsVisible);
        h.Click(options[0]);
        h.Click(h.FindAll(e => e.Role == Role.Option && e.IsVisible)[2]);
        Assert.Equal(new[] { "apple", "cherry" }, values);
        Assert.Equal(new[] { "Apple", "Cherry" }, Slots(h, "combobox-chip").Select(c => c.TextContent).ToArray());
        Assert.Equal("true", A(h.FindAll(e => e.Role == Role.Option && e.IsVisible)[0], "aria-selected"));

        h.Click(Slots(h, "combobox-chip-remove")[0]);
        Assert.Equal(new[] { "cherry" }, values);

        h.Click(Slot(h, "combobox-clear"));
        Assert.Empty(values);
        Assert.Empty(Slots(h, "combobox-chip"));
    }

    // ------------------------------------------------------------ button

    [Fact]
    public void Button_loading_is_disabled_busy_and_shows_a_spinner()
    {
        int clicks = 0;
        var h = Harness(() => new Button { Id = "save", Loading = true, OnClick = _ => clicks++, Children = [new UIText("Save")] });

        var button = h.ById("save");
        Assert.True(button.IsDisabled);
        Assert.Equal("true", A(button, "aria-busy"));
        Assert.NotNull(A(button, "data-loading"));
        Assert.NotEmpty(h.FindAll(e => A(e, "data-slot") == "spinner" && button.IsInclusiveAncestorOf(e)));
        h.Click(button);
        Assert.Equal(0, clicks);
    }
}
