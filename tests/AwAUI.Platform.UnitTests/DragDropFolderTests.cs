using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

public class DragDropFolderTests
{
    [Fact]
    public void DataTransfer_Folders_defaults_empty_and_participates_in_IsEmpty()
    {
        var empty = new DataTransfer();
        Assert.Empty(empty.Folders);
        Assert.True(empty.IsEmpty);

        var folderOnly = new DataTransfer
        {
            Folders = new StorageFolder[] { new MemoryFolder("docs", "/tmp/docs") },
        };
        Assert.False(folderOnly.IsEmpty);
        Assert.Empty(folderOnly.Files);
        Assert.Single(folderOnly.Folders);
    }

    [Theory]
    [InlineData("/", "/")]
    [InlineData("/tmp/dir/", "/tmp/dir")]
    [InlineData("/tmp/dir///", "/tmp/dir")]
    [InlineData("C:\\", "C:\\")]
    [InlineData("C:\\dir\\", "C:\\dir")]
    [InlineData("\\\\", "\\\\")]
    [InlineData("\\\\server\\share\\", "\\\\server\\share")]
    public void TrimTrailingDirectorySeparators_preserves_roots_and_strips_extras(string input, string expected)
    {
        Assert.Equal(expected, StorageTransferPaths.TrimTrailingDirectorySeparators(input));
    }

    [Fact]
    public void ClassifyLocalPaths_separates_files_and_folders_deduplicates_and_keeps_synthetic_file_paths()
    {
        using var temp = new TempDirectory();
        string fileA = temp.WriteFile("a.txt", "hello");
        string dir1 = temp.CreateDir("folder1");
        string dir1WithSlash = dir1 + Path.DirectorySeparatorChar;
        string syntheticFile = Path.Combine(temp.Root, "does-not-exist.txt");

        var input = new[]
        {
            fileA,
            dir1,
            dir1WithSlash, // duplicate folder with trailing slash
            fileA,         // duplicate file
            syntheticFile, // non-existent path kept in Files for compatibility
            "",
        };

        StorageTransferPaths.ClassifyLocalPaths(
            input,
            static p => new DiskStorageFile(p),
            static p => new DiskStorageFolder(p),
            out var files,
            out var folders);

        Assert.Equal(new[] { fileA, syntheticFile }, files.Select(f => f.Path).ToArray());
        Assert.Equal(new[] { dir1 }, folders.Select(f => f.Path).ToArray());
        Assert.Equal("folder1", folders[0].Name);
    }

    [Fact]
    public void ClassifyLocalPaths_places_directory_symlink_in_Folders_and_file_symlink_in_Files()
    {
        using var temp = new TempDirectory();
        string realDir = temp.CreateDir("real-dir");
        string realFile = temp.WriteFile("real.txt", "data");
        string dirLink = Path.Combine(temp.Root, "dir-link");
        string fileLink = Path.Combine(temp.Root, "file-link");

        if (!TryCreateDirSymlink(dirLink, realDir) || !TryCreateFileSymlink(fileLink, realFile))
            return;

        StorageTransferPaths.ClassifyLocalPaths(
            new[] { dirLink, fileLink },
            static p => new DiskStorageFile(p),
            static p => new DiskStorageFolder(p),
            out var files,
            out var folders);

        Assert.Equal(new[] { fileLink }, files.Select(f => f.Path).ToArray());
        Assert.Equal(new[] { dirLink }, folders.Select(f => f.Path).ToArray());
    }

    [Fact]
    public void ClassifyLocalPaths_tolerates_throwing_predicate()
    {
        StorageTransferPaths.ClassifyLocalPaths(
            new[] { "/a.txt", "/dir" },
            static p => new DiskStorageFile(p),
            static p => new DiskStorageFolder(p),
            out var files,
            out var folders,
            isDirectory: p => p == "/dir" ? true : throw new IOException("simulated"));

        Assert.Single(files);
        Assert.Equal("/a.txt", files[0].Path);
        Assert.Single(folders);
        Assert.Equal("/dir", folders[0].Path);
    }

    [Fact]
    public async Task EnumerateFilesRecursiveAsync_traverses_nested_directories_with_relative_paths()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("root.txt", "0");
        temp.WriteFile(Path.Combine("sub", "child.txt"), "1");
        temp.WriteFile(Path.Combine("sub", "deep", "leaf.txt"), "2");

        var root = new DiskStorageFolder(temp.Root);
        var result = await root.EnumerateFilesRecursiveAsync();

        Assert.False(result.IsTruncated);
        Assert.Equal(3, result.VisitedFolders);
        Assert.Equal(0, result.SkippedSymlinks);
        Assert.Equal(0, result.SkippedCycles);
        Assert.Equal(3, result.Files.Count);

        var byRelPath = result.Entries.ToDictionary(e => e.RelativePath, e => e.Depth);
        Assert.Equal(0, byRelPath["root.txt"]);
        Assert.Equal(1, byRelPath["sub/child.txt"]);
        Assert.Equal(2, byRelPath["sub/deep/leaf.txt"]);
    }

    [Fact]
    public async Task EnumerateAllFilesAsync_handles_mixed_files_virtual_files_and_folders_without_duplicates()
    {
        using var temp = new TempDirectory();
        string loose = temp.WriteFile("loose.txt", "loose");
        string folderAPath = temp.CreateDir("folderA");
        string sharedInA = temp.WriteFile(Path.Combine("folderA", "index.txt"), "a");
        temp.WriteFile(Path.Combine("folderA", "nested", "extra.txt"), "nested");
        string folderBPath = temp.CreateDir("folderB");
        temp.WriteFile(Path.Combine("folderB", "index.txt"), "b");

        var virtualFile = new VirtualStorageFile("clipboard.png", () => Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2 })), size: 2);

        var data = new DataTransfer
        {
            Text = "mixed drop",
            Uris = new[] { new Uri("https://example.com/ref") },
            Files = new StorageFile[]
            {
                new DiskStorageFile(loose),
                virtualFile,
                new DiskStorageFile(sharedInA), // also inside folderA: should be deduplicated
                new DiskStorageFile(folderBPath), // directory mistakenly placed in Files: must be ignored as regular file
            },
            Folders = new StorageFolder[]
            {
                new DiskStorageFolder(folderAPath),
                new DiskStorageFolder(folderBPath),
            },
        };

        var result = await data.EnumerateAllFilesAsync();

        Assert.False(result.IsTruncated);
        Assert.Equal(5, result.Files.Count);
        var relPaths = result.Entries.Select(e => e.RelativePath).ToArray();
        Assert.Contains("loose.txt", relPaths);
        Assert.Contains("clipboard.png", relPaths);
        Assert.Contains("index.txt", relPaths); // direct file kept once
        Assert.Contains("folderA/nested/extra.txt", relPaths);
        Assert.Contains("folderB/index.txt", relPaths);
        Assert.DoesNotContain("folderA/index.txt", relPaths); // deduplicated against direct file
    }

    [Fact]
    public async Task EnumerateFilesRecursiveAsync_enforces_MaxFiles_exact_and_truncated_boundaries()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("a.txt", "1");
        temp.WriteFile("b.txt", "2");
        temp.WriteFile(Path.Combine("sub", "c.txt"), "3");

        var root = new DiskStorageFolder(temp.Root);

        // Exact limit: not truncated
        var exact = await root.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxFiles = 3 });
        Assert.Equal(3, exact.Files.Count);
        Assert.False(exact.FileLimitReached);
        Assert.False(exact.IsTruncated);

        // Strict limit: truncated at 2
        var capped = await root.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxFiles = 2 });
        Assert.Equal(2, capped.Files.Count);
        Assert.True(capped.FileLimitReached);
        Assert.True(capped.IsTruncated);

        // Zero limit on non-empty folder
        var zero = await root.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxFiles = 0 });
        Assert.Empty(zero.Files);
        Assert.True(zero.FileLimitReached);
        Assert.True(zero.IsTruncated);
    }

    [Fact]
    public async Task EnumerateFilesRecursiveAsync_enforces_MaxDepth_boundaries()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("d0.txt", "0");
        temp.WriteFile(Path.Combine("l1", "d1.txt"), "1");
        temp.WriteFile(Path.Combine("l1", "l2", "d2.txt"), "2");

        var root = new DiskStorageFolder(temp.Root);

        // MaxDepth = 0: only direct children
        var depth0 = await root.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxDepth = 0 });
        Assert.Equal(new[] { "d0.txt" }, depth0.Entries.Select(e => e.RelativePath).ToArray());
        Assert.Equal(1, depth0.VisitedFolders);
        Assert.True(depth0.DepthLimitReached);
        Assert.True(depth0.IsTruncated);

        // MaxDepth = 1: depth 0 and 1
        var depth1 = await root.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxDepth = 1 });
        Assert.Equal(new[] { "d0.txt", "l1/d1.txt" }, depth1.Entries.Select(e => e.RelativePath).OrderBy(x => x).ToArray());
        Assert.Equal(2, depth1.VisitedFolders);
        Assert.True(depth1.DepthLimitReached);

        // MaxDepth = 2: full tree, not truncated
        var depth2 = await root.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxDepth = 2 });
        Assert.Equal(3, depth2.Files.Count);
        Assert.False(depth2.DepthLimitReached);
        Assert.False(depth2.IsTruncated);

        // Flat folder with MaxDepth = 0: no subdirectories -> not truncated
        using var flat = new TempDirectory();
        flat.WriteFile("only.txt", "x");
        var flatRes = await new DiskStorageFolder(flat.Root).EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxDepth = 0 });
        Assert.Single(flatRes.Files);
        Assert.False(flatRes.DepthLimitReached);
        Assert.False(flatRes.IsTruncated);
    }

    [Fact]
    public async Task EnumerateFilesRecursiveAsync_enforces_MaxFolders_boundaries()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("r.txt", "0");
        temp.WriteFile(Path.Combine("s1", "a.txt"), "1");
        temp.WriteFile(Path.Combine("s2", "b.txt"), "2");
        temp.WriteFile(Path.Combine("s3", "c.txt"), "3");

        var root = new DiskStorageFolder(temp.Root);

        var capped = await root.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxFolders = 2 });
        Assert.Equal(2, capped.VisitedFolders);
        Assert.True(capped.FolderLimitReached);
        Assert.True(capped.IsTruncated);
        Assert.Equal(2, capped.Files.Count);

        var zero = await root.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxFolders = 0 });
        Assert.Equal(0, zero.VisitedFolders);
        Assert.Empty(zero.Files);
        Assert.True(zero.FolderLimitReached);

        var exact = await root.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxFolders = 4 });
        Assert.Equal(4, exact.VisitedFolders);
        Assert.False(exact.FolderLimitReached);
        Assert.False(exact.IsTruncated);
    }

    [Fact]
    public async Task EnumerateFilesRecursiveAsync_rejects_negative_limits()
    {
        var folder = new MemoryFolder("root");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            folder.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxFiles = -1 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            folder.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxDepth = -1 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            folder.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { MaxFolders = -1 }));
    }

    [Fact]
    public async Task EnumerateFilesRecursiveAsync_honors_pre_cancelled_and_in_flight_cancellation()
    {
        using var preCts = new CancellationTokenSource();
        preCts.Cancel();

        int calls = 0;
        var countingFolder = new AsyncHookFolder("root", () =>
        {
            calls++;
            return Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            countingFolder.EnumerateFilesRecursiveAsync(cancellationToken: preCts.Token));
        Assert.Equal(0, calls);

        // In-flight cancellation while GetFilesAsync is pending
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var neverCompletes = new TaskCompletionSource<IReadOnlyList<StorageFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowFolder = new AsyncHookFolder("slow", () =>
        {
            started.TrySetResult(true);
            return neverCompletes.Task;
        });

        using var cts = new CancellationTokenSource();
        var enumTask = slowFolder.EnumerateFilesRecursiveAsync(cancellationToken: cts.Token);
        await started.Task;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => enumTask);
    }

    [Fact]
    public async Task EnumerateFilesRecursiveAsync_skips_symlinks_by_default_and_prevents_cycles_when_following()
    {
        using var outer = new TempDirectory();
        string outsideFile = outer.WriteFile("outside-secret.txt", "secret");
        string outsideDir = outer.CreateDir("outside-dir");
        outer.WriteFile(Path.Combine("outside-dir", "external.txt"), "ext");

        using var drop = new TempDirectory();
        drop.WriteFile("root.txt", "ok");
        string subDir = drop.CreateDir("sub");
        drop.WriteFile(Path.Combine("sub", "inside.txt"), "ok2");

        string fileLink = Path.Combine(drop.Root, "link-file.txt");
        string dirLink = Path.Combine(drop.Root, "link-dir");
        string cycleLink = Path.Combine(subDir, "loop-to-root");

        if (!TryCreateFileSymlink(fileLink, outsideFile)
            || !TryCreateDirSymlink(dirLink, outsideDir)
            || !TryCreateDirSymlink(cycleLink, drop.Root))
        {
            return;
        }

        var root = new DiskStorageFolder(drop.Root);

        // Default: FollowSymlinks = false -> skips file symlink, dir symlink, and cyclic dir symlink
        var safe = await root.EnumerateFilesRecursiveAsync();
        Assert.Equal(new[] { "root.txt", "sub/inside.txt" }, safe.Entries.Select(e => e.RelativePath).OrderBy(x => x).ToArray());
        Assert.Equal(3, safe.SkippedSymlinks);
        Assert.Equal(0, safe.SkippedCycles);
        Assert.False(safe.IsTruncated);

        // FollowSymlinks = true -> follows outside symlinks, but detects loop-to-root cycle and terminates!
        var followed = await root.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { FollowSymlinks = true });
        var followedRelPaths = followed.Entries.Select(e => e.RelativePath).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "link-dir/external.txt", "link-file.txt", "root.txt", "sub/inside.txt" }, followedRelPaths);
        Assert.Equal(0, followed.SkippedSymlinks);
        Assert.Equal(1, followed.SkippedCycles);
        Assert.False(followed.IsTruncated);

        // Symlinked root folder itself
        string symlinkRootPath = Path.Combine(outer.Root, "symlink-root");
        if (TryCreateDirSymlink(symlinkRootPath, drop.Root))
        {
            var symlinkRoot = new DiskStorageFolder(symlinkRootPath);

            var skippedRoot = await symlinkRoot.EnumerateFilesRecursiveAsync();
            Assert.Empty(skippedRoot.Files);
            Assert.Equal(0, skippedRoot.VisitedFolders);
            Assert.Equal(1, skippedRoot.SkippedSymlinks);

            var followedRoot = await symlinkRoot.EnumerateFilesRecursiveAsync(new FolderEnumerationOptions { FollowSymlinks = true });
            Assert.Equal(4, followedRoot.Files.Count);
            Assert.Equal(1, followedRoot.SkippedCycles);
        }
    }

    [Fact]
    public async Task EnumerateFilesRecursiveAsync_breaks_virtual_reference_and_path_cycles()
    {
        // Reference cycle with empty paths (no filesystem)
        var a = new MemoryFolder("a");
        var b = new MemoryFolder("b");
        a.Files.Add(new VirtualStorageFile("a.txt", () => Task.FromResult<Stream>(Stream.Null)));
        b.Files.Add(new VirtualStorageFile("b.txt", () => Task.FromResult<Stream>(Stream.Null)));
        a.Subfolders.Add(b);
        b.Subfolders.Add(a);

        var refResult = await a.EnumerateFilesRecursiveAsync();
        Assert.Equal(new[] { "a.txt", "b/b.txt" }, refResult.Entries.Select(e => e.RelativePath).ToArray());
        Assert.Equal(2, refResult.VisitedFolders);
        Assert.Equal(1, refResult.SkippedCycles);

        // Distinct instances pointing to the same virtual path
        var p1 = new MemoryFolder("p1", "/virtual/p1");
        var p2 = new MemoryFolder("p2", "/virtual/p2");
        var p1Clone = new MemoryFolder("p1", "/virtual/p1/");
        p1.Files.Add(new DiskStorageFile("/virtual/p1/one.txt"));
        p2.Files.Add(new DiskStorageFile("/virtual/p2/two.txt"));
        p1.Subfolders.Add(p2);
        p2.Subfolders.Add(p1Clone);

        var pathResult = await p1.EnumerateFilesRecursiveAsync();
        Assert.Equal(new[] { "one.txt", "p2/two.txt" }, pathResult.Entries.Select(e => e.RelativePath).ToArray());
        Assert.Equal(2, pathResult.VisitedFolders);
        Assert.Equal(1, pathResult.SkippedCycles);
    }

    [Fact]
    public async Task EnumerateFilesRecursiveAsync_skips_unreadable_subfolders_without_aborting()
    {
        var root = new MemoryFolder("root");
        var bad = new AsyncHookFolder("denied", () => Task.FromException<IReadOnlyList<StorageFile>>(new UnauthorizedAccessException("denied")));
        var good = new MemoryFolder("ok");
        good.Files.Add(new VirtualStorageFile("good.txt", () => Task.FromResult<Stream>(Stream.Null)));
        root.Subfolders.Add(bad);
        root.Subfolders.Add(good);

        var result = await root.EnumerateFilesRecursiveAsync();
        Assert.Equal(new[] { "ok/good.txt" }, result.Entries.Select(e => e.RelativePath).ToArray());
        Assert.Equal(3, result.VisitedFolders);
        Assert.False(result.IsTruncated);
    }

    static bool TryCreateDirSymlink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    static bool TryCreateFileSymlink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Root = Path.Combine(Path.GetTempPath(), "awaui-dnd-folder-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string CreateDir(string relative)
        {
            string full = Path.Combine(Root, relative);
            Directory.CreateDirectory(full);
            return full;
        }

        public string WriteFile(string relative, string content)
        {
            string full = Path.Combine(Root, relative);
            string? dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir!);
            File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch
            {
            }
        }
    }

    sealed class DiskStorageFile : StorageFile
    {
        public DiskStorageFile(string path) => Path = path;
        public override string Name => System.IO.Path.GetFileName(Path);
        public override string Path { get; }
        public override Task<Stream> OpenReadAsync() => Task.FromResult<Stream>(File.OpenRead(Path));
        public override Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
    }

    sealed class DiskStorageFolder : StorageFolder
    {
        public DiskStorageFolder(string path)
        {
            Path = path;
            string trimmed = StorageTransferPaths.TrimTrailingDirectorySeparators(path);
            Name = System.IO.Path.GetFileName(trimmed);
            if (Name.Length == 0) Name = path;
        }

        public override string Name { get; }
        public override string Path { get; }

        public override Task<IReadOnlyList<StorageFile>> GetFilesAsync()
        {
            var list = new List<StorageFile>();
            foreach (string file in Directory.EnumerateFiles(Path))
                list.Add(new DiskStorageFile(file));
            return Task.FromResult<IReadOnlyList<StorageFile>>(list);
        }

        public override Task<IReadOnlyList<StorageFolder>> GetFoldersAsync()
        {
            var list = new List<StorageFolder>();
            foreach (string dir in Directory.EnumerateDirectories(Path))
                list.Add(new DiskStorageFolder(dir));
            return Task.FromResult<IReadOnlyList<StorageFolder>>(list);
        }
    }

    sealed class MemoryFolder : StorageFolder
    {
        public MemoryFolder(string name, string path = "")
        {
            Name = name;
            Path = path;
        }

        public override string Name { get; }
        public override string Path { get; }
        public List<StorageFile> Files { get; } = new();
        public List<StorageFolder> Subfolders { get; } = new();

        public override Task<IReadOnlyList<StorageFile>> GetFilesAsync() => Task.FromResult<IReadOnlyList<StorageFile>>(Files);
        public override Task<IReadOnlyList<StorageFolder>> GetFoldersAsync() => Task.FromResult<IReadOnlyList<StorageFolder>>(Subfolders);
    }

    sealed class AsyncHookFolder : StorageFolder
    {
        readonly Func<Task<IReadOnlyList<StorageFile>>> _getFiles;

        public AsyncHookFolder(string name, Func<Task<IReadOnlyList<StorageFile>>> getFiles)
        {
            Name = name;
            _getFiles = getFiles;
        }

        public override string Name { get; }
        public override string Path => string.Empty;
        public override Task<IReadOnlyList<StorageFile>> GetFilesAsync() => _getFiles();
    }
}
