using AwAUI.Platform;
using AwAUI.Wayland;

namespace AwAUI.Wayland.UnitTests;

public class WaylandCursorShapeTests
{
    [Theory]
    [InlineData(CursorShape.Arrow, 1u)]
    [InlineData(CursorShape.IBeam, 9u)]
    [InlineData(CursorShape.Hand, 4u)]
    [InlineData(CursorShape.Crosshair, 8u)]
    [InlineData(CursorShape.ResizeHorizontal, 26u)]
    [InlineData(CursorShape.ResizeVertical, 27u)]
    [InlineData(CursorShape.Wait, 6u)]
    [InlineData(CursorShape.NotAllowed, 15u)]
    [InlineData(CursorShape.ResizeNwse, 29u)]
    [InlineData(CursorShape.ResizeNesw, 28u)]
    [InlineData(CursorShape.Move, 13u)]
    public void Cursor_shapes_map_to_wp_cursor_shape_v1(CursorShape shape, uint expected) =>
        Assert.Equal(expected, WaylandCursorShapes.ToProtocol(shape));
}

public class LinuxDialogArgumentsTests
{
    [Fact]
    public void Zenity_question_passes_labels_and_disables_markup()
    {
        var args = AwAUI.Linux.Shared.LinuxDialogArguments.Build("zenity", new MessageBoxOptions
        {
            Title = "Delete?", Message = "<b>3</b> files\nwill go", Buttons = MessageBoxButtons.OkCancel,
            ConfirmText = "Delete", IsDestructive = true,
        });
        Assert.Equal(new[] { "--question", "--ok-label", "Delete", "--cancel-label", "Cancel", "--default-cancel",
            "--title", "Delete?", "--text", "<b>3</b> files\nwill go", "--no-markup", "--modal" }, args);
    }

    [Fact]
    public void Kdialog_uses_warning_variants_for_destructive_prompts()
    {
        var args = AwAUI.Linux.Shared.LinuxDialogArguments.Build("kdialog", new MessageBoxOptions
        {
            Title = "T\u0001", Message = "M", Buttons = MessageBoxButtons.YesNoCancel, IsDestructive = true,
        });
        Assert.Equal(new[] { "--warningyesnocancel", "M", "--title", "T", "--yes-label", "Yes", "--no-label", "No" }, args);
        Assert.Equal("--error", AwAUI.Linux.Shared.LinuxDialogArguments.Build("kdialog", new MessageBoxOptions { Kind = MessageBoxKind.Error })[0]);
    }

    [Theory]
    [InlineData("zenity", MessageBoxButtons.OkCancel, 0, "", MessageBoxResult.Ok)]
    [InlineData("zenity", MessageBoxButtons.OkCancel, 1, "", MessageBoxResult.Cancel)]
    [InlineData("zenity", MessageBoxButtons.YesNoCancel, 1, "Cancel\n", MessageBoxResult.Cancel)]
    [InlineData("zenity", MessageBoxButtons.YesNoCancel, 1, "", MessageBoxResult.No)]
    [InlineData("zenity", MessageBoxButtons.Ok, 5, "", MessageBoxResult.None)]
    [InlineData("kdialog", MessageBoxButtons.YesNo, 0, "", MessageBoxResult.Yes)]
    [InlineData("kdialog", MessageBoxButtons.YesNo, 1, "", MessageBoxResult.No)]
    [InlineData("kdialog", MessageBoxButtons.YesNoCancel, 2, "", MessageBoxResult.Cancel)]
    [InlineData("kdialog", MessageBoxButtons.OkCancel, 1, "", MessageBoxResult.Cancel)]
    public void Exit_codes_map_to_results(string tool, MessageBoxButtons buttons, int exit, string stdout, MessageBoxResult expected) =>
        Assert.Equal(expected, AwAUI.Linux.Shared.LinuxDialogArguments.ParseResult(tool, buttons, exit, stdout));
}
