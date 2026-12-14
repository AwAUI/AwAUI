using AwAUI.UI;

namespace RouterDemo;

public static class DemoSession
{
    public static State<bool> IsSignedIn { get; } = new(false);

    public static State<string> LastPickedValue { get; } = new("(none)");
}
