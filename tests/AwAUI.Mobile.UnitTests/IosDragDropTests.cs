using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using AwAUI.iOS;
using AwAUI.Platform;
using Xunit;

namespace AwAUI.Mobile.UnitTests;

public sealed class IosDragDropTests
{
    [Fact]
    public void Classify_PlainTextHtmlAndWebUrl_PreservesNonFileBehavior()
    {
        var plainText = IosDropItemClassifier.Classify(
            ["public.utf8-plain-text"],
            suggestedName: null,
            conformsToFileUrl: false,
            conformsToFolder: false,
            conformsToUrl: false,
            conformsToHtml: false,
            conformsToPlainText: true);

        Assert.Equal(IosDropItemKind.NonFile, plainText.Kind);
        Assert.True(plainText.LoadText);
        Assert.False(plainText.LoadHtml);
        Assert.False(plainText.LoadUrl);

        var htmlAndText = IosDropItemClassifier.Classify(
            ["public.html", "public.utf8-plain-text"],
            suggestedName: null,
            conformsToFileUrl: false,
            conformsToFolder: false,
            conformsToUrl: false,
            conformsToHtml: true,
            conformsToPlainText: true);

        Assert.Equal(IosDropItemKind.NonFile, htmlAndText.Kind);
        Assert.True(htmlAndText.LoadHtml);
        Assert.True(htmlAndText.LoadText);
        Assert.False(htmlAndText.LoadUrl);

        // Safari link drag carries page title as SuggestedName alongside public.url
        var safariLink = IosDropItemClassifier.Classify(
            ["public.url", "public.utf8-plain-text"],
            suggestedName: "Example Domain",
            conformsToFileUrl: false,
            conformsToFolder: false,
            conformsToUrl: true,
            conformsToHtml: false,
            conformsToPlainText: true);

        Assert.Equal(IosDropItemKind.NonFile, safariLink.Kind);
        Assert.True(safariLink.LoadUrl);
        Assert.True(safariLink.LoadText);
    }

    [Fact]
    public void Classify_FilesAndFolders_SelectsConcreteTypeAndFallbacks()
    {
        // Local PDF from Files.app
        var localPdf = IosDropItemClassifier.Classify(
            ["public.file-url", "com.adobe.pdf"],
            suggestedName: "report",
            conformsToFileUrl: true,
            conformsToFolder: false,
            conformsToUrl: true,
            conformsToHtml: false,
            conformsToPlainText: false);

        Assert.Equal(IosDropItemKind.File, localPdf.Kind);
        Assert.Equal("com.adobe.pdf", localPdf.PreferredFileTypeIdentifier);
        Assert.True(localPdf.UseFileUrlDataFallback);
        Assert.False(localPdf.LoadUrl);

        // Pathless photo from Photos.app
        var photo = IosDropItemClassifier.Classify(
            ["public.heic", "public.jpeg"],
            suggestedName: "IMG_0042",
            conformsToFileUrl: false,
            conformsToFolder: false,
            conformsToUrl: false,
            conformsToHtml: false,
            conformsToPlainText: false);

        Assert.Equal(IosDropItemKind.File, photo.Kind);
        Assert.Equal("public.heic", photo.PreferredFileTypeIdentifier);
        Assert.False(photo.UseFileUrlDataFallback);

        // File-URL-only provider
        var fileUrlOnly = IosDropItemClassifier.Classify(
            ["public.file-url"],
            suggestedName: null,
            conformsToFileUrl: true,
            conformsToFolder: false,
            conformsToUrl: true,
            conformsToHtml: false,
            conformsToPlainText: false);

        Assert.Equal(IosDropItemKind.File, fileUrlOnly.Kind);
        Assert.Null(fileUrlOnly.PreferredFileTypeIdentifier);
        Assert.True(fileUrlOnly.UseFileUrlDataFallback);
        Assert.False(fileUrlOnly.LoadUrl);

        // Plain-text file from Files/document provider with SuggestedName and no web URL
        var textFile = IosDropItemClassifier.Classify(
            ["public.plain-text"],
            suggestedName: "notes.txt",
            conformsToFileUrl: false,
            conformsToFolder: false,
            conformsToUrl: false,
            conformsToHtml: false,
            conformsToPlainText: true);

        Assert.Equal(IosDropItemKind.File, textFile.Kind);
        Assert.Equal("public.plain-text", textFile.PreferredFileTypeIdentifier);

        // Folder
        var folder = IosDropItemClassifier.Classify(
            ["public.folder", "public.file-url"],
            suggestedName: "Invoices",
            conformsToFileUrl: true,
            conformsToFolder: true,
            conformsToUrl: true,
            conformsToHtml: false,
            conformsToPlainText: false);

        Assert.Equal(IosDropItemKind.Folder, folder.Kind);
        Assert.Equal("public.folder", folder.PreferredFileTypeIdentifier);

        // Image wrapped in link from Safari preserves both file and web URL
        var linkedImage = IosDropItemClassifier.Classify(
            ["public.png", "public.url"],
            suggestedName: "hero",
            conformsToFileUrl: false,
            conformsToFolder: false,
            conformsToUrl: true,
            conformsToHtml: false,
            conformsToPlainText: false);

        Assert.Equal(IosDropItemKind.File, linkedImage.Kind);
        Assert.Equal("public.png", linkedImage.PreferredFileTypeIdentifier);
        Assert.True(linkedImage.LoadUrl);
    }

    [Fact]
    public void MapDropOperation_HandlesCombinedEffectFlags()
    {
        Assert.Equal(IosDropItemClassifier.DropOperationCancel, IosDropItemClassifier.MapDropOperation(DragDropEffects.None));
        Assert.Equal(IosDropItemClassifier.DropOperationCopy, IosDropItemClassifier.MapDropOperation(DragDropEffects.Copy));
        Assert.Equal(IosDropItemClassifier.DropOperationMove, IosDropItemClassifier.MapDropOperation(DragDropEffects.Move));
        Assert.Equal(IosDropItemClassifier.DropOperationCopy, IosDropItemClassifier.MapDropOperation(DragDropEffects.Copy | DragDropEffects.Move));
        Assert.Equal(IosDropItemClassifier.DropOperationCopy, IosDropItemClassifier.MapDropOperation(DragDropEffects.Link));
    }

    [Fact]
    public void ResolveFileNameAndContentType_SanitizesAndAppendsExtensions()
    {
        Assert.Equal(
            "IMG_0042.heic",
            IosDropItemClassifier.ResolveFileName("IMG_0042", null, "heic", "public.heic"));
        Assert.Equal(
            "report.pdf",
            IosDropItemClassifier.ResolveFileName("report", "temp-copy.pdf", null, "com.adobe.pdf"));
        Assert.Equal(
            "passwd.txt",
            IosDropItemClassifier.ResolveFileName("../../../etc/passwd", null, null, "public.plain-text"));
        Assert.Equal(
            "dropped-file.png",
            IosDropItemClassifier.ResolveFileName("...", null, null, "public.png"));

        // Sanitized output must always satisfy VirtualStorageFile invariants
        var trickyName = IosDropItemClassifier.ResolveFileName("a/b\\c\0:bad?.json", null, null, "public.json");
        var vfile = new VirtualStorageFile(trickyName, () => Task.FromResult<Stream>(new MemoryStream()));
        Assert.Equal(trickyName, vfile.Name);

        Assert.Equal("image/heic", IosDropItemClassifier.ResolveContentType("image/heic", "IMG_0042.heic", "public.heic"));
        Assert.Equal("application/pdf", IosDropItemClassifier.ResolveContentType(null, "report.pdf", null));
        Assert.Equal("image/png", IosDropItemClassifier.ResolveContentType(null, "untitled", "public.png"));
        Assert.Null(IosDropItemClassifier.ResolveContentType(null, "untitled", "com.example.unknown"));
    }

    [Fact]
    public void TryParseLocalFileUri_ValidatesSchemeHostAndTraversal()
    {
        Assert.True(IosDropItemClassifier.TryParseLocalFileUri("file:///var/mobile/Documents/my%20file.pdf", out string path1));
        Assert.Equal("/var/mobile/Documents/my file.pdf", path1);

        Assert.True(IosDropItemClassifier.TryParseLocalFileUri("file://localhost/tmp/test.txt", out string path2));
        Assert.Equal("/tmp/test.txt", path2);

        Assert.False(IosDropItemClassifier.TryParseLocalFileUri("https://example.com/file.pdf", out _));
        Assert.False(IosDropItemClassifier.TryParseLocalFileUri("file://remote-host/share/file.pdf", out _));
        Assert.False(IosDropItemClassifier.TryParseLocalFileUri("file:///var/mobile/../etc/passwd", out _));
        Assert.False(IosDropItemClassifier.TryParseLocalFileUri("file:///var/mobile/%2e%2e/etc/passwd", out _));
        Assert.False(IosDropItemClassifier.TryParseLocalFileUri("file:///var/mobile/bad\0name", out _));
    }

    [Fact]
    public async Task BuildPreviewTransfer_ExposesMetadataAndRejectsPrematureRead()
    {
        var pdfPlan = IosDropItemClassifier.Classify(["com.adobe.pdf"], "spec", false, false, false, false, false);
        var folderPlan = IosDropItemClassifier.Classify(["public.folder"], "Assets", true, true, true, false, false);
        var textPlan = IosDropItemClassifier.Classify(["public.utf8-plain-text"], null, false, false, false, false, true);

        var preview = IosDropItemClassifier.BuildPreviewTransfer(
        [
            new IosDropItemPreview(pdfPlan, "spec", "pdf", "application/pdf"),
            new IosDropItemPreview(folderPlan, "Assets"),
            new IosDropItemPreview(textPlan, null),
        ]);

        Assert.False(preview.IsEmpty);
        Assert.Single(preview.Files);
        Assert.Equal("spec.pdf", preview.Files[0].Name);
        Assert.Equal(string.Empty, preview.Files[0].Path);
        Assert.Equal("application/pdf", preview.Files[0].ContentType);
        Assert.Equal(-1L, await preview.Files[0].GetSizeAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => preview.Files[0].OpenReadAsync());

        Assert.Single(preview.Folders);
        Assert.Equal("Assets", preview.Folders[0].Name);
        Assert.Equal(string.Empty, preview.Text);
    }

    [Fact]
    public async Task TempStore_StageFile_SupportsDeferredRepeatedReadsAndCollisionIsolation()
    {
        string root = CreateTempRoot();
        try
        {
            using var store = new IosDropTempStore(root);
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var file1 = store.StageFile(
                "photo.png",
                dest => File.WriteAllText(dest, "first-image-bytes", utf8NoBom),
                contentType: "image/png");
            var file2 = store.StageFile(
                "photo.png",
                dest => File.WriteAllText(dest, "second-image-bytes-longer", utf8NoBom),
                contentType: "image/png");

            Assert.Equal("photo.png", file1.Name);
            Assert.Equal("photo.png", file2.Name);
            Assert.Equal(string.Empty, file1.Path);
            Assert.Equal("image/png", file1.ContentType);
            Assert.Equal(utf8NoBom.GetByteCount("first-image-bytes"), await file1.GetSizeAsync());
            Assert.Equal(utf8NoBom.GetByteCount("second-image-bytes-longer"), await file2.GetSizeAsync());

            // Read file1 twice independently (e.g. validation + upload)
            Assert.Equal("first-image-bytes", await ReadAllTextAsync(file1));
            Assert.Equal("first-image-bytes", await ReadAllTextAsync(file1));
            Assert.Equal("second-image-bytes-longer", await ReadAllTextAsync(file2));

            await Assert.ThrowsAsync<NotSupportedException>(() => file1.OpenWriteAsync());
        }
        finally
        {
            DeleteDirectoryIfExists(root);
        }
    }

    [Fact]
    public async Task TempStore_Dispose_DefersDeletionUntilOpenStreamsClose()
    {
        string root = CreateTempRoot();
        try
        {
            var store = new IosDropTempStore(root);
            string? stagedPath = null;
            var file = store.StageFile(
                "video.mp4",
                dest =>
                {
                    stagedPath = dest;
                    File.WriteAllText(dest, "streamed-video-payload", Encoding.UTF8);
                },
                contentType: "video/mp4");

            Assert.NotNull(stagedPath);
            Assert.True(File.Exists(stagedPath));

            // Keep a stream open across store disposal
            var stream = await file.OpenReadAsync();
            store.Dispose();

            // Must stay alive while the stream is still open
            Assert.True(File.Exists(stagedPath));
            using (var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: false))
            {
                Assert.Equal("streamed-video-payload", await reader.ReadToEndAsync());
            }

            // Deleted immediately once the last open stream is disposed
            Assert.False(File.Exists(stagedPath));
            Assert.False(Directory.Exists(store.SessionDirectory));

            // Subsequent reads fail cleanly
            await Assert.ThrowsAsync<IOException>(() => file.OpenReadAsync());
        }
        finally
        {
            DeleteDirectoryIfExists(root);
        }
    }

    [Fact]
    public async Task TempStore_StageBytes_UsesInlineMemoryForSmallAndDiskSpillForLarge()
    {
        string root = CreateTempRoot();
        try
        {
            using var store = new IosDropTempStore(root);
            byte[] smallBytes = Encoding.UTF8.GetBytes("hello virtual");
            var smallFile = store.StageBytes("note.txt", smallBytes, "text/plain", inlineMemoryThresholdBytes: 64);

            // Small payload stays in memory without creating a staging session directory
            Assert.False(Directory.Exists(store.SessionDirectory));
            Assert.Equal(string.Empty, smallFile.Path);
            Assert.Equal(smallBytes.Length, await smallFile.GetSizeAsync());
            Assert.Equal("hello virtual", await ReadAllTextAsync(smallFile));
            Assert.Equal("hello virtual", await ReadAllTextAsync(smallFile));

            byte[] largeBytes = new byte[128];
            for (int i = 0; i < largeBytes.Length; i++) largeBytes[i] = (byte)(i & 0xFF);
            var largeFile = store.StageBytes("blob.bin", largeBytes, "application/octet-stream", inlineMemoryThresholdBytes: 64);

            Assert.True(Directory.Exists(store.SessionDirectory));
            Assert.Equal(largeBytes.Length, await largeFile.GetSizeAsync());
            using (var stream = await largeFile.OpenReadAsync())
            using (var ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms);
                Assert.Equal(largeBytes, ms.ToArray());
            }

            store.Dispose();
            Assert.False(Directory.Exists(store.SessionDirectory));
        }
        finally
        {
            DeleteDirectoryIfExists(root);
        }
    }

    [Fact]
    public async Task TempStore_StageFolder_EnumeratesChildrenWithSharedLeaseAndCleansUp()
    {
        string root = CreateTempRoot();
        try
        {
            var store = new IosDropTempStore(root);
            var folder = store.StageFolder("DropBundle", dest =>
            {
                Directory.CreateDirectory(dest);
                File.WriteAllText(Path.Combine(dest, "readme.txt"), "root-file", Encoding.UTF8);
                string nested = Path.Combine(dest, "sub");
                Directory.CreateDirectory(nested);
                File.WriteAllText(Path.Combine(nested, "data.json"), "{\"ok\":true}", Encoding.UTF8);
            });

            Assert.Equal("DropBundle", folder.Name);
            Assert.Equal(string.Empty, folder.Path);

            var rootFiles = await folder.GetFilesAsync();
            Assert.Single(rootFiles);
            Assert.Equal("readme.txt", rootFiles[0].Name);
            Assert.Equal("text/plain", rootFiles[0].ContentType);
            Assert.Equal("root-file", await ReadAllTextAsync(rootFiles[0]));

            var subFolders = await folder.GetFoldersAsync();
            Assert.Single(subFolders);
            Assert.Equal("sub", subFolders[0].Name);

            var nestedFiles = await subFolders[0].GetFilesAsync();
            Assert.Single(nestedFiles);
            Assert.Equal("data.json", nestedFiles[0].Name);
            Assert.Equal("application/json", nestedFiles[0].ContentType);
            Assert.Equal("{\"ok\":true}", await ReadAllTextAsync(nestedFiles[0]));

            store.Dispose();
            Assert.False(Directory.Exists(store.SessionDirectory));
        }
        finally
        {
            DeleteDirectoryIfExists(root);
        }
    }

    [Fact]
    public void TempStore_MaterializeFailure_CleansUpEntryDirectory()
    {
        string root = CreateTempRoot();
        try
        {
            using var store = new IosDropTempStore(root);
            string? createdDest = null;

            Assert.Throws<IOException>(() => store.StageFile("broken.bin", dest =>
            {
                createdDest = dest;
                File.WriteAllText(dest, "partial");
                throw new IOException("simulated copy error");
            }));

            Assert.NotNull(createdDest);
            Assert.False(File.Exists(createdDest));
            Assert.False(Directory.Exists(Path.GetDirectoryName(createdDest!)));
        }
        finally
        {
            DeleteDirectoryIfExists(root);
        }
    }

    [Fact]
    public async Task Staged_folder_and_copy_fallback_skip_links_and_directory_cycles()
    {
        if (OperatingSystem.IsWindows()) return;
        string root = CreateTempRoot();
        try
        {
            using var store = new IosDropTempStore(root);
            string external = Path.Combine(root, "outside.txt");
            File.WriteAllText(external, "outside");
            string source = "";
            var folder = store.StageFolder("bundle", path =>
            {
                source = Directory.CreateDirectory(path).FullName;
                File.WriteAllText(Path.Combine(path, "keep.txt"), "inside");
                File.CreateSymbolicLink(Path.Combine(path, "linked.txt"), external);
                Directory.CreateSymbolicLink(Path.Combine(path, "cycle"), path);
            });
            Assert.Equal("keep.txt", Assert.Single(await folder.GetFilesAsync()).Name);
            Assert.Empty(await folder.GetFoldersAsync());
            string destination = Path.Combine(root, "copy");
            IosDropTempStore.CopyDirectoryRecursive(source, destination);
            Assert.Equal("keep.txt", Path.GetFileName(Assert.Single(Directory.EnumerateFileSystemEntries(destination))));
        }
        finally
        {
            DeleteDirectoryIfExists(root);
        }
    }

    [Fact]
    public void TempStore_CleanupStaleSessions_RemovesOnlyExpiredForeignSessions()
    {
        string root = CreateTempRoot();
        try
        {
            string staleDir = Path.Combine(root, Guid.NewGuid().ToString("N"));
            string recentDir = Path.Combine(root, Guid.NewGuid().ToString("N"));
            string unrelated = Directory.CreateDirectory(Path.Combine(root, "unrelated")).FullName;
            Directory.CreateDirectory(staleDir);
            Directory.CreateDirectory(recentDir);
            File.WriteAllText(Path.Combine(staleDir, "old.bin"), "old");
            File.WriteAllText(Path.Combine(recentDir, "new.bin"), "new");

            var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
            Directory.SetLastWriteTimeUtc(staleDir, now.AddHours(-10).UtcDateTime);
            Directory.SetLastWriteTimeUtc(unrelated, now.AddHours(-10).UtcDateTime);
            Directory.SetLastWriteTimeUtc(recentDir, now.AddMinutes(-10).UtcDateTime);

            using var store = new IosDropTempStore(root, staleSessionAge: TimeSpan.FromHours(6));
            Directory.CreateDirectory(store.SessionDirectory);
            Directory.SetLastWriteTimeUtc(store.SessionDirectory, now.AddHours(-10).UtcDateTime);

            int removed = store.CleanupStaleSessions(now);

            Assert.Equal(1, removed);
            Assert.False(Directory.Exists(staleDir));
            Assert.True(Directory.Exists(unrelated));
            Assert.True(Directory.Exists(recentDir));
            Assert.True(Directory.Exists(store.SessionDirectory));
        }
        finally
        {
            DeleteDirectoryIfExists(root);
        }
    }

    static async Task<string> ReadAllTextAsync(StorageFile file)
    {
        using var stream = await file.OpenReadAsync();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    static string CreateTempRoot()
    {
        string dir = Path.Combine(Path.GetTempPath(), "awaui-ios-drop-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void DeleteDirectoryIfExists(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }
}
