namespace LinkedAppHost.Screens;

internal sealed partial class LinkedBooksScreen : AwAUI.UI.Component
{
    public LinkedAppHost.ScreenModels.BookEntry Book { get; set; } = new("Psalms");
}
