using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

public sealed class MobilePreferencesTests : IDisposable
{
    readonly string _directory = Directory.CreateTempSubdirectory("awaui-mobile-prefs-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    PreferencesStore OpenStore() => Assert.IsType<JsonFilePreferencesStore>(
        new MobilePreferences(() => _directory).GetStore());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative/path")]
    public void Unavailable_directory_does_not_create_a_store_and_can_be_retried(string? directory)
    {
        var preferences = new MobilePreferences(() => directory);
        Assert.Null(preferences.GetStore());

        directory = _directory;
        var store = Assert.IsType<JsonFilePreferencesStore>(preferences.GetStore());
        Assert.Equal(Path.Combine(_directory, "AwAUI", "preferences.json"), store.FilePath);
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void Concurrent_hosts_share_one_store_and_resolve_the_directory_only_once()
    {
        int calls = 0;
        var preferences = new MobilePreferences(() =>
        {
            Interlocked.Increment(ref calls);
            return _directory;
        });
        var stores = new PreferencesStore?[16];
        Parallel.For(0, stores.Length, i => stores[i] = preferences.GetStore());

        Assert.Equal(1, calls);
        Assert.NotNull(stores[0]);
        Assert.All(stores, store => Assert.Same(stores[0], store));
    }

    [Fact]
    public void Preferences_survive_reopening_without_an_exit_callback()
    {
        var store = OpenStore();
        Assert.True(store.IsSupported);
        store.SetInt("size", 18);
        store.SetBool("serif", true);
        store.SetString("font", "宋体");
        store.SetString("empty", "");

        var reopened = OpenStore();
        Assert.Equal(18, reopened.GetInt("size"));
        Assert.True(reopened.GetBool("serif"));
        Assert.Equal("宋体", reopened.GetString("font"));
        Assert.Equal("", reopened.GetString("empty", "fallback"));
        Assert.True(reopened.Remove("size"));
        Assert.False(OpenStore().ContainsKey("size"));
    }

    [Fact]
    public void Clear_only_affects_the_framework_preferences_file()
    {
        string hostFile = Path.Combine(_directory, "preferences.json");
        File.WriteAllText(hostFile, "host data");
        OpenStore().SetString("theme", "dark");
        OpenStore().Clear();

        Assert.Equal("system", OpenStore().GetString("theme", "system"));
        Assert.Equal("host data", File.ReadAllText(hostFile));
    }
}
