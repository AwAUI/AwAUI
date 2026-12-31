using AwAUI.Controls.Primitives;
using AwAUI.UI;
using Xunit;

namespace AwAUI.Controls.UnitTests.Integration;

/// <summary>Controls 层统一表单契约：注册、同步/异步校验、提交、错误汇总、首个错误聚焦与嵌套边界。</summary>
public class FormContextTests
{
    static InputElement Input(UIHarness h, string id) => Assert.IsType<InputElement>(h.ById(id));

    [Fact]
    public void Model_registration_validation_submit_summary_and_reset_work()
    {
        var form = new FormContext();
        bool submitted = false;
        bool failed = false;
        form.Submitted = _ => submitted = true;
        form.SubmitFailed = _ => failed = true;
        form.Register(new FormFieldRegistration
        {
            Name = "name",
            InitialValue = "",
            Required = true,
            RequiredMessage = "Name is required.",
        });
        form.Register(new FormFieldRegistration
        {
            Name = "code",
            InitialValue = "x",
            Validators = [FormValidators.MinLength(2, "Code is too short.")],
        });

        Assert.False(form.Submit());
        Assert.True(submitted);
        Assert.True(failed);
        Assert.True(form.IsSubmitted);
        Assert.Equal(2, form.ErrorCount);
        Assert.Equal(["name", "code"], form.GetErrors().Select(e => e.Name).ToArray());
        Assert.Equal("Name is required.", form.GetError("name"));
        Assert.Equal("Code is too short.", form.GetError("code"));

        form.SetValue("name", "Ada");
        form.SetValue("code", "xy");
        Assert.False(form.HasErrors);
        Assert.True(form.Fields["name"].IsDirty);

        form.Reset();
        Assert.False(form.IsSubmitted);
        Assert.False(form.Fields["name"].IsDirty);
        Assert.Equal("", form.GetValue("name"));
    }

    [Fact]
    public async Task Async_validation_participates_in_submission()
    {
        var form = new FormContext();
        var gate = new TaskCompletionSource<string?>();
        form.Register(new FormFieldRegistration
        {
            Name = "user",
            InitialValue = "taken",
            AsyncValidators = [(_, _) => gate.Task],
        });

        var submit = form.SubmitAsync();
        Assert.True(form.IsValidating);
        gate.SetResult("The name is taken.");
        Assert.False(await submit);
        Assert.Equal("The name is taken.", form.GetError("user"));
        Assert.False(form.IsValidating);
    }

    [Fact]
    public void Synchronous_submit_rejects_async_validators()
    {
        var form = new FormContext();
        form.Register(new FormFieldRegistration
        {
            Name = "user",
            AsyncValidators = [(_, _) => Task.FromResult<string?>(null)],
        });
        Assert.Throws<InvalidOperationException>(() => form.Submit());
        Assert.Throws<InvalidOperationException>(() => form.Validate());
    }

    [Fact]
    public async Task TextBox_registers_applies_contract_and_revalidates_after_submit()
    {
        var form = new FormContext();
        var h = new UIHarness(() => new Form
        {
            Context = form,
            Children =
            [
                new TextBox
                {
                    Id = "email",
                    Name = "email",
                    Required = true,
                    RequiredMessage = "Email is required.",
                    Validators = [FormValidators.Email()],
                },
            ],
        });

        var input = Input(h, "email");
        Assert.Equal("email", input.GetAttribute("name"));
        Assert.Equal("", input.GetAttribute("required"));
        Assert.Equal("true", input.GetAttribute("aria-required"));
        Assert.Null(input.GetAttribute("aria-invalid"));
        Assert.Equal("", form.GetValue("email"));

        Assert.False(await form.SubmitAsync());
        h.Frame();
        input = Input(h, "email");
        Assert.Equal("Email is required.", form.GetError("email"));
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        Assert.Equal(input.GetAttribute("aria-errormessage"), input.GetAttribute("aria-describedby"));
        var message = h.ById(input.GetAttribute("aria-errormessage")!);
        Assert.Equal("Email is required.", message.TextContent);
        Assert.Equal("error", message.GetAttribute("part"));
        Assert.Same(input, h.Focused);

        h.TypeText("a@b.com");
        Assert.Equal("a@b.com", form.GetValue("email"));
        Assert.Null(form.GetError("email"));
        Assert.Null(input.GetAttribute("aria-invalid"));
        Assert.Empty(h.FindAll(e => e.GetAttribute("part") == "error"));
    }

    [Fact]
    public void Invalid_control_without_a_form_renders_a_linked_validation_message()
    {
        var h = new UIHarness(() => new TextBox
        {
            Id = "field",
            Invalid = true,
            ValidationMessage = "Bad value.",
        });
        var input = Input(h, "field");
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        Assert.Equal(input.GetAttribute("aria-errormessage"), input.GetAttribute("aria-describedby"));
        Assert.Equal("Bad value.", h.ById(input.GetAttribute("aria-errormessage")!).TextContent);
    }

    [Fact]
    public void Submission_focuses_the_first_invalid_field_in_registration_order()
    {
        var form = new FormContext();
        var h = new UIHarness(() => new Form
        {
            Context = form,
            Children =
            [
                new TextBox { Id = "first", Name = "first", Required = true },
                new TextBox { Id = "second", Name = "second", Required = true },
            ],
        });

        Assert.False(form.Submit());
        h.Frame();
        Assert.Same(Input(h, "first"), h.Focused);
    }

    [Fact]
    public void Nested_forms_register_identical_names_independently()
    {
        var outer = new FormContext();
        var inner = new FormContext();
        var h = new UIHarness(() => new Form
        {
            Context = outer,
            Children =
            [
                new TextBox { Id = "outer", Name = "shared", Required = true, RequiredMessage = "Outer required." },
                new Form
                {
                    Context = inner,
                    Children = [new TextBox { Id = "inner", Name = "shared", Required = true, RequiredMessage = "Inner required." }],
                },
            ],
        });

        Assert.Single(outer.Fields);
        Assert.Single(inner.Fields);
        Assert.False(outer.Submit());
        h.Frame();
        Assert.Equal("Outer required.", outer.GetError("shared"));
        Assert.Null(inner.GetError("shared"));
        Assert.Same(Input(h, "outer"), h.Focused);

        Assert.False(inner.Submit());
        h.Frame();
        Assert.Equal("Inner required.", inner.GetError("shared"));
        Assert.Same(Input(h, "inner"), h.Focused);
    }


    [Fact]
    public void Radio_buttons_with_the_same_form_name_submit_the_selected_value()
    {
        var form = new FormContext();
        var h = new UIHarness(() => new Form
        {
            Context = form,
            Children =
            [
                new RadioButton { Id = "a", Name = "choice", Value = "a", Required = true, Children = ["A"] },
                new RadioButton { Id = "b", Name = "choice", Value = "b", Required = true, Children = ["B"] },
            ],
        }, ".aw-radio-button{display:block;width:120px;height:24px}");

        Assert.Single(form.Fields);
        Assert.Null(form.GetValue("choice"));
        Assert.False(form.Submit());
        h.Frame();
        Assert.Equal("This field is required.", form.GetError("choice"));

        h.Click("b");
        Assert.Equal("b", form.GetValue("choice"));
        Assert.Null(form.GetError("choice"));
    }

    [Fact]
    public void Unmounted_inputs_unregister_from_their_form()
    {
        var form = new FormContext();
        var show = new State<bool>(true);
        var h = new UIHarness(() => new Form
        {
            Context = form,
            Children = [show.Value ? new TextBox { Name = "transient" } : null],
        });
        Assert.True(form.Fields.ContainsKey("transient"));

        show.Value = false;
        h.Frame();
        Assert.Empty(form.Fields);
    }

    [Fact]
    public void Non_text_inputs_register_their_values_and_validation_state()
    {
        var form = new FormContext();
        var h = new UIHarness(() => new Form
        {
            Context = form,
            Children =
            [
                new CheckBox
                {
                    Id = "consent",
                    Name = "consent",
                    Validators = [FormValidators.Custom(v => v is bool b && b, "Consent is required.")],
                    Children = ["Consent"],
                },
                new Slider
                {
                    Id = "volume",
                    Name = "volume",
                    DefaultValue = 5,
                    Validators = [FormValidators.Custom(v => v is double d && d >= 10, "Volume is too low.")],
                },
                new ComboBox
                {
                    Id = "choice",
                    Name = "choice",
                    Required = true,
                    ItemsSource = new object[] { "one", "two" },
                },
            ],
        });

        Assert.False(form.Submit());
        h.Frame();
        Assert.Equal("Consent is required.", form.GetError("consent"));
        Assert.Equal("Volume is too low.", form.GetError("volume"));
        Assert.Equal("This field is required.", form.GetError("choice"));
        Assert.Equal(false, form.GetValue("consent"));
        Assert.Equal(5d, form.GetValue("volume"));
        Assert.Null(form.GetValue("choice"));
        Assert.Equal("true", h.ById("consent").GetAttribute("aria-invalid"));
        Assert.Equal("true", h.ById("volume").GetAttribute("aria-invalid"));
        Assert.Equal("true", h.ById("choice").GetAttribute("aria-invalid"));
    }

    [Fact]
    public async Task Reset_invalidates_inflight_async_validation_that_ignores_cancellation_and_prevents_focus_steal()
    {
        var form = new FormContext();
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool cancellationObserved = false;
        bool secondFieldValidated = false;
        bool submittedCalled = false;
        bool failedCalled = false;
        form.Submitted = _ => submittedCalled = true;
        form.SubmitFailed = _ => failedCalled = true;

        var h = new UIHarness(() => new Form
        {
            Context = form,
            Children =
            [
                new TextBox
                {
                    Id = "amount",
                    Name = "amount",
                    AsyncValidators =
                    [
                        (_, ct) =>
                        {
                            ct.Register(() => cancellationObserved = true);
                            // 故意忽略取消信号，模拟外部异步任务稍后返回旧错误（#344）
                            return gate.Task;
                        }
                    ],
                },
                new TextBox
                {
                    Id = "note",
                    Name = "note",
                    Validators =
                    [
                        _ =>
                        {
                            secondFieldValidated = true;
                            return "Should not run after reset.";
                        }
                    ],
                },
                new Button { Id = "other", Children = ["Other"] },
            ],
        });

        var amountInput = Input(h, "amount");
        var otherButton = h.ById("other");
        otherButton.Focus();
        h.Frame();
        Assert.Same(otherButton, h.Focused);

        form.SetValue("amount", "10");
        var pending = form.SubmitAsync();
        Assert.True(form.IsValidating);

        form.Reset();
        h.Frame();
        Assert.True(cancellationObserved);
        Assert.False(form.IsSubmitted);
        Assert.False(form.IsValidating);
        Assert.Null(form.GetError("amount"));
        Assert.Null(form.GetError("note"));
        Assert.Equal("", form.GetValue("amount"));

        gate.SetResult("迟到错误");
        bool accepted = await pending;
        h.Frame();

        Assert.False(accepted);
        Assert.False(form.IsSubmitted);
        Assert.False(form.IsValidating);
        Assert.False(secondFieldValidated);
        Assert.False(submittedCalled);
        Assert.False(failedCalled);
        Assert.Null(form.GetError("amount"));
        Assert.Null(form.GetError("note"));
        Assert.Null(Input(h, "amount").GetAttribute("aria-invalid"));
        Assert.Same(otherButton, h.Focused);
        Assert.NotSame(amountInput, h.Focused);
    }

    [Fact]
    public async Task Reset_cancels_cooperative_async_validator_cleanly_without_faulting_submit()
    {
        var form = new FormContext();
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        form.Register(new FormFieldRegistration
        {
            Name = "amount",
            InitialValue = 5,
            AsyncValidators =
            [
                async (_, ct) =>
                {
                    using var reg = ct.Register(() => gate.TrySetCanceled(ct));
                    return await gate.Task.ConfigureAwait(false);
                }
            ],
        });

        form.SetValue("amount", 10);
        var pending = form.SubmitAsync();
        form.Reset();

        Assert.False(await pending);
        Assert.Null(form.GetError("amount"));
        Assert.False(form.IsValidating);
        Assert.False(form.IsSubmitted);
    }

    [Fact]
    public async Task Reset_detaches_change_validation_without_swallowing_caller_cancellation()
    {
        var form = new FormContext();
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        form.Register(new FormFieldRegistration
        {
            Name = "name",
            InitialValue = "initial",
            AsyncValidators = [(value, _) => Equals(value, "initial") ? Task.FromResult<string?>(null) : gate.Task],
        });
        Assert.True(await form.SubmitAsync());
        form.SetValue("name", "changed");
        var old = form.WhenValidating();
        Assert.False(old.IsCompleted);
        form.Reset();
        Assert.True(form.WhenValidating().IsCompletedSuccessfully);
        gate.SetResult("stale");
        await old;
        Assert.Null(form.GetError("name"));
        using var caller = new CancellationTokenSource();
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => form.SubmitAsync(caller.Token));
    }

    [Fact]
    public async Task Late_validation_from_before_reset_does_not_corrupt_subsequent_submission()
    {
        var form = new FormContext();
        var firstGate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int call = 0;

        form.Register(new FormFieldRegistration
        {
            Name = "amount",
            InitialValue = 5,
            AsyncValidators = [(_, _) => Interlocked.Increment(ref call) == 1 ? firstGate.Task : secondGate.Task],
        });

        var firstSubmit = form.SubmitAsync();
        form.Reset();
        var secondSubmit = form.SubmitAsync();
        Assert.True(form.IsValidating);

        // 重置前的旧校验迟到返回错误，不应覆盖新一轮提交的校验状态或结果
        firstGate.SetResult("旧错误");
        Assert.False(await firstSubmit);
        Assert.True(form.IsValidating);
        Assert.Null(form.GetError("amount"));

        secondGate.SetResult(null);
        Assert.True(await secondSubmit);
        Assert.False(form.IsValidating);
        Assert.Null(form.GetError("amount"));
    }
}
