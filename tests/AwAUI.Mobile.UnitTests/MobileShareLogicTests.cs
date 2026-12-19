using AwAUI.Mobile;

namespace AwAUI.Mobile.UnitTests;

/// <summary>Android 分享（ACTION_SEND / ACTION_SEND_MULTIPLE）与 AwAUIFileProvider 共用的纯逻辑。</summary>
public class MobileShareLogicTests
{
    const string App = "/data/user/0/com.example.app";

    static readonly KeyValuePair<string, string>[] Roots =
    {
        new("cache", App + "/cache"),
        new("files", App + "/files"),
        new("external-cache", "/storage/emulated/0/Android/data/com.example.app/cache"),
        new("external-files", "/storage/emulated/0/Android/data/com.example.app/files"),
    };

    static readonly string[] RootNames = Roots.Select(r => r.Key).ToArray();

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(5, true)]
    public void Multiple_files_use_send_multiple(int count, bool expected) =>
        Assert.Equal(expected, MobileShareLogic.UseSendMultiple(count));

    [Theory]
    [InlineData("report.pdf", "application/pdf")]
    [InlineData("Photo.JPG", "image/jpeg")]
    [InlineData("notes.txt", "text/plain")]
    [InlineData("archive.unknownext", "*/*")]
    [InlineData("README", "*/*")]
    [InlineData("txt", "*/*")]
    [InlineData("", "*/*")]
    [InlineData(null, "*/*")]
    public void File_mime_type_comes_from_the_extension_with_wildcard_fallback(string? name, string expected) =>
        Assert.Equal(expected, MobileShareLogic.MimeTypeForFile(name));

    [Fact]
    public void Intent_mime_type_merges_file_types()
    {
        Assert.Equal("image/png", MobileShareLogic.ResolveIntentMimeType(new[] { "image/png" }));
        Assert.Equal("image/png", MobileShareLogic.ResolveIntentMimeType(new[] { "image/png", "IMAGE/PNG" }));
        Assert.Equal("image/*", MobileShareLogic.ResolveIntentMimeType(new[] { "image/png", "image/jpeg" }));
        Assert.Equal("*/*", MobileShareLogic.ResolveIntentMimeType(new[] { "text/plain", "image/png" }));
        Assert.Equal("*/*", MobileShareLogic.ResolveIntentMimeType(new[] { "image/png", "*/*" }));
        Assert.Equal("*/*", MobileShareLogic.ResolveIntentMimeType(new[] { "image/png", null }));
        Assert.Equal("*/*", MobileShareLogic.ResolveIntentMimeType(new[] { "bogus" }));
        Assert.Equal("*/*", MobileShareLogic.ResolveIntentMimeType(Array.Empty<string?>()));
    }

    [Fact]
    public void Paths_are_classified_as_content_local_or_unresolved()
    {
        Assert.Equal(MobileSharePathKind.ContentUri, MobileShareLogic.ClassifyPath("content://media/external/images/1", out var none));
        Assert.Null(none);

        Assert.Equal(MobileSharePathKind.LocalFile, MobileShareLogic.ClassifyPath(App + "/cache/a.txt", out var local));
        Assert.Equal(App + "/cache/a.txt", local);

        Assert.Equal(MobileSharePathKind.LocalFile, MobileShareLogic.ClassifyPath("file://" + App + "/files/My%20Doc.pdf", out var fromUri));
        Assert.Equal(App + "/files/My Doc.pdf", fromUri);

        // 词法规范化：.. 与多余的 / 在映射前就消掉
        Assert.Equal(MobileSharePathKind.LocalFile, MobileShareLogic.ClassifyPath(App + "/cache//sub/../b.txt", out var normalized));
        Assert.Equal(App + "/cache/b.txt", normalized);

        Assert.Equal(MobileSharePathKind.Unresolved, MobileShareLogic.ClassifyPath("relative/a.txt", out _));
        Assert.Equal(MobileSharePathKind.Unresolved, MobileShareLogic.ClassifyPath("", out _));
        Assert.Equal(MobileSharePathKind.Unresolved, MobileShareLogic.ClassifyPath(null, out _));
        Assert.Equal(MobileSharePathKind.Unresolved, MobileShareLogic.ClassifyPath("file://server/share/a.txt", out _));
        Assert.Equal(MobileSharePathKind.Unresolved, MobileShareLogic.ClassifyPath("https://example.com/a.txt", out _));
    }

    [Fact]
    public void Paths_under_provider_roots_map_to_root_and_relative_path()
    {
        Assert.True(MobileShareLogic.TryMapToRoot(App + "/cache/a.txt", Roots, out var root, out var rel));
        Assert.Equal(("cache", "a.txt"), (root, rel));

        Assert.True(MobileShareLogic.TryMapToRoot(App + "/files/docs/2026/report.pdf", Roots, out root, out rel));
        Assert.Equal(("files", "docs/2026/report.pdf"), (root, rel));

        Assert.True(MobileShareLogic.TryMapToRoot("/storage/emulated/0/Android/data/com.example.app/cache/x.png", Roots, out root, out rel));
        Assert.Equal(("external-cache", "x.png"), (root, rel));
    }

    [Theory]
    [InlineData(App + "/cache")]                 // 根目录本身
    [InlineData(App + "/cache/")]
    [InlineData(App + "/cachefoo/a.txt")]        // 只是前缀相同
    [InlineData(App + "/databases/app.db")]      // 未开放的私有目录
    [InlineData(App + "/cache/../databases/app.db")]
    [InlineData("/sdcard/Download/a.txt")]
    [InlineData("/system/etc/hosts")]
    [InlineData("relative.txt")]
    public void Paths_outside_provider_roots_are_not_mapped(string path) =>
        Assert.False(MobileShareLogic.TryMapToRoot(path, Roots, out _, out _));

    [Fact]
    public void Longest_root_wins_for_nested_roots()
    {
        var nested = new[] { new KeyValuePair<string, string>("files", App + "/files"), new KeyValuePair<string, string>("inner", App + "/files/inner") };
        Assert.True(MobileShareLogic.TryMapToRoot(App + "/files/inner/a.txt", nested, out var root, out var rel));
        Assert.Equal(("inner", "a.txt"), (root, rel));
    }

    [Fact]
    public void Provider_paths_round_trip_and_reject_traversal()
    {
        Assert.True(MobileShareLogic.TryParseProviderPath(new[] { "files", "docs", "My Doc.pdf" }, RootNames, out var root, out var rel));
        Assert.Equal(("files", "docs/My Doc.pdf"), (root, rel));

        Assert.False(MobileShareLogic.TryParseProviderPath(new[] { "cache" }, RootNames, out _, out _));
        Assert.False(MobileShareLogic.TryParseProviderPath(new[] { "databases", "app.db" }, RootNames, out _, out _));
        Assert.False(MobileShareLogic.TryParseProviderPath(new[] { "cache", "..", "databases", "app.db" }, RootNames, out _, out _));
        Assert.False(MobileShareLogic.TryParseProviderPath(new[] { "cache", "." , "a.txt" }, RootNames, out _, out _));
        Assert.False(MobileShareLogic.TryParseProviderPath(new[] { "cache", "" }, RootNames, out _, out _));
        // 已解码的段里出现 /（URI 里写成 %2F）也拒绝
        Assert.False(MobileShareLogic.TryParseProviderPath(new[] { "cache", "../../databases/app.db" }, RootNames, out _, out _));
        Assert.False(MobileShareLogic.TryParseProviderPath(new[] { "cache", "a\0.txt" }, RootNames, out _, out _));
        Assert.False(MobileShareLogic.TryParseProviderPath(null, RootNames, out _, out _));
    }

    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("/etc/hosts", "hosts")]
    [InlineData("dir\\sub\\a.txt", "a.txt")]
    [InlineData("a:b?.txt", "a_b_.txt")]
    [InlineData("..", "shared")]
    [InlineData(".hidden", "hidden")]
    [InlineData("", "shared")]
    [InlineData(null, "shared")]
    public void Staging_file_names_are_safe(string? name, string expected) =>
        Assert.Equal(expected, MobileShareLogic.SafeFileName(name));
}
