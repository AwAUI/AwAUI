namespace AwAUI.UI.UnitTests;

public class DeferredAppSheetTests
{
    const string Prefix = "@layer base{.a{color:red}}";
    const string First = Prefix + "@layer utilities{.x{width:3px}}";
    const string Latest = Prefix + "@layer utilities{.x{width:5px}}";

    [Fact]
    public void Deferred_sheet_coalesces_unread_snapshots_and_obeys_incremental_boundaries()
    {
        var sheet = new AppStyleSheet(First, "tailwind:app");
        var first = sheet.StyleSheet;
        var abandoned = new Lazy<string>(() => throw new InvalidOperationException());
        var latest = new Lazy<string>(() => Latest);
        sheet.UpdateDeferred(abandoned, Prefix.Length);
        sheet.UpdateDeferred(latest, Latest.Length);
        Assert.Equal(2, sheet.Version);
        Assert.False(abandoned.IsValueCreated);
        Assert.False(latest.IsValueCreated);
        Assert.Same(first.Rules[0], sheet.StyleSheet.Rules[0]);
        Assert.True(latest.IsValueCreated);
        Assert.Equal(Latest, sheet.Text);
        Assert.Equal(Latest, sheet.StyleSheet.Text);
        Assert.Equal(First, first.Text);
        sheet.UpdateDeferred(abandoned, 0);
        sheet.Update(First);
        Assert.Equal(First, sheet.StyleSheet.Text);
        sheet.UpdateDeferred(new Lazy<string>(() => ".y{display:flex}"), First.Length);
        Assert.Equal(".y{display:flex}", sheet.StyleSheet.Text);
        Assert.Throws<ArgumentOutOfRangeException>(() => sheet.UpdateDeferred(latest, -1));
        Assert.Throws<ArgumentNullException>(() => sheet.UpdateDeferred(null!, 0));
    }

    [Fact]
    public async Task Superseded_factory_does_not_block_updates_or_publish_stale_parse_results()
    {
        var sheet = new AppStyleSheet(First, "tailwind:race");
        using var started = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        sheet.UpdateDeferred(new Lazy<string>(() =>
        {
            started.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return First;
        }), 0);
        var pending = Task.Run(() => sheet.StyleSheet);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        sheet.Update(Latest);
        resume.Set();
        Assert.Equal(Latest, (await pending).Text);
    }
}
