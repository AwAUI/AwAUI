using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.MacOS;
using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

public class MacVirtualFilePromiseTests
{
    [Fact]
    public void CombineDraggedTypes_appends_unique_promise_types_and_preserves_existing_types()
    {
        var combined = MacDragLogic.CombineDraggedTypes(new[]
        {
            "public.file-url",
            "com.apple.pasteboard.promised-file-content-type",
            "com.apple.NSFilePromiseItemMetaData",
            "com.apple.pasteboard.promised-file-content-type",
            "",
        });

        Assert.Contains("public.utf8-plain-text", combined);
        Assert.Contains("public.html", combined);
        Assert.Contains("public.file-url", combined);
        Assert.Contains("public.url", combined);
        Assert.Contains("NSFilenamesPboardType", combined);
        Assert.Contains("com.apple.pasteboard.promised-file-content-type", combined);
        Assert.Contains("com.apple.NSFilePromiseItemMetaData", combined);
        Assert.Equal(combined.Length, new HashSet<string>(combined, StringComparer.Ordinal).Count);

        Assert.True(MacDragLogic.IsPromiseType("com.apple.pasteboard.promised-file-content-type"));
        Assert.True(MacDragLogic.IsStandardType("com.apple.pasteboard.promised-file-content-type"));
        Assert.True(MacDragLogic.IsStandardType("NSFilesPromisePboardType"));
        Assert.False(MacDragLogic.IsPromiseType("public.file-url"));
        Assert.False(MacDragLogic.IsStandardType("com.example.custom-blob"));
    }

    [Theory]
    [InlineData("photo.png", null, 0, "photo.png")]
    [InlineData("../../etc/passwd", null, 0, "passwd")]
    [InlineData(@"C:\dir\sub\report.pdf", null, 0, "report.pdf")]
    [InlineData("invoice", "pdf", 0, "invoice.pdf")]
    [InlineData("image\0name\r\n.png", null, 0, "imagename.png")]
    [InlineData(".", "png", 0, "promised-file.png")]
    [InlineData("..", "jpg", 1, "promised-file-2.jpg")]
    [InlineData("   ", null, 0, "promised-file")]
    [InlineData(null, "heic", 2, "promised-file-3.heic")]
    public void SanitizeFileName_produces_safe_VirtualStorageFile_names(
        string? rawName, string? fallbackExt, int index, string expected)
    {
        string sanitized = MacFilePromiseMetadata.SanitizeFileName(rawName, fallbackExt, index);
        Assert.Equal(expected, sanitized);

        var file = new VirtualStorageFile(sanitized, static () => Task.FromResult<Stream>(Stream.Null));
        Assert.Equal(expected, file.Name);
        Assert.Equal(string.Empty, file.Path);
    }

    [Fact]
    public void BuildDescriptors_resolves_uti_mime_and_extension_with_optional_native_resolver()
    {
        var descriptors = MacFilePromiseMetadata.BuildDescriptors(
            fileNames: new[] { "clip", "raw-item" },
            fileTypes: new[] { "public.png", "com.custom.widget" },
            utiResolver: static uti => uti == "com.custom.widget" ? ("application/x-widget", "wdg") : default);

        Assert.Equal(2, descriptors.Count);
        Assert.Equal("clip.png", descriptors[0].Name);
        Assert.Equal("image/png", descriptors[0].ContentType);

        Assert.Equal("raw-item.wdg", descriptors[1].Name);
        Assert.Equal("application/x-widget", descriptors[1].ContentType);
    }

    [Fact]
    public void BuildDescriptors_handles_empty_names_and_legacy_bare_extensions()
    {
        var descriptors = MacFilePromiseMetadata.BuildDescriptors(
            fileNames: Array.Empty<string>(),
            fileTypes: new[] { "pdf", "public.jpeg" });

        Assert.Equal(2, descriptors.Count);
        Assert.Equal("promised-file.pdf", descriptors[0].Name);
        Assert.Equal("application/pdf", descriptors[0].ContentType);
        Assert.Equal("promised-file-2.jpg", descriptors[1].Name);
        Assert.Equal("image/jpeg", descriptors[1].ContentType);
    }

    [Theory]
    [InlineData(0, 1, 0, true)]  // pure virtual promise
    [InlineData(2, 2, 2, false)] // all pasteboard items already have local file URLs
    [InlineData(1, 2, 1, true)]  // mixed: 1 local file + 1 virtual promise
    [InlineData(1, 0, 0, true)]  // unknown pasteboard items count -> allow check
    public void ShouldReadPromises_avoids_duplicating_local_file_urls_while_preserving_mixed_drops(
        int localPaths, int totalItems, int fileUrlItems, bool expected)
    {
        Assert.Equal(expected, MacFilePromiseMetadata.ShouldReadPromises(localPaths, totalItems, fileUrlItems));
    }

    [Fact]
    public async Task Preview_virtual_file_exposes_metadata_without_reading_or_materializing_content()
    {
        var descriptor = new MacPromisedFileDescriptor("preview.png", "image/png", "public.png");
        var preview = MacFilePromiseBatch.CreatePreviewFile(descriptor);

        Assert.Equal("preview.png", preview.Name);
        Assert.Equal(string.Empty, preview.Path);
        Assert.Equal("image/png", preview.ContentType);
        Assert.Equal(-1L, await preview.GetSizeAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => preview.OpenReadAsync());
        await Assert.ThrowsAsync<NotSupportedException>(() => preview.OpenWriteAsync());
    }

    [Fact]
    public async Task Rejected_drop_aborts_batch_without_creating_staging_directory_or_invoking_receiver()
    {
        using var root = new TempRoot();
        var batch = new MacFilePromiseBatch();
        int released = 0;
        batch.AddReceiver(
            new[] { new MacPromisedFileDescriptor("attachment.txt", "text/plain", "public.plain-text") },
            nativeReceiver: (IntPtr)1234);

        var openTask = batch.VirtualFiles[0].OpenReadAsync();
        Assert.False(openTask.IsCompleted);

        batch.Abort(ptr =>
        {
            Assert.Equal((IntPtr)1234, ptr);
            released++;
        });

        Assert.Equal(1, released);
        Assert.Null(batch.StagingDirectory);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openTask);
    }

    [Fact]
    public async Task Accepted_drop_delivers_asynchronously_supports_concurrent_independent_reads_and_cleans_up_staging()
    {
        using var root = new TempRoot();
        var batch = new MacFilePromiseBatch();
        var entry = batch.AddReceiver(new[]
        {
            new MacPromisedFileDescriptor("photo.txt", "text/plain", "public.plain-text"),
        });

        // Caller begins awaiting OpenReadAsync before the background NSOperationQueue finishes delivery.
        var pendingOpen1 = batch.VirtualFiles[0].OpenReadAsync();
        Assert.False(pendingOpen1.IsCompleted);

        string? capturedStagingDir = null;
        string? deliveredFilePath = null;
        Task? delivery = null;

        batch.Start(
            (receiver, stagingDir) =>
            {
                capturedStagingDir = stagingDir;
                delivery = Task.Run(async () =>
                {
                    deliveredFilePath = Path.Combine(stagingDir, "photo.txt");
                    await File.WriteAllTextAsync(deliveredFilePath, "hello promised macOS world!");
                    receiver.OnFileDelivered(deliveredFilePath, errorMessage: null);
                });
            },
            stagingBaseRoot: root.Path,
            timeout: TimeSpan.FromSeconds(10));

        // The read is published before OnFileDelivered finishes cleaning up the batch.
        Assert.NotNull(delivery);
        await delivery;
        await using var stream1 = await pendingOpen1;
        await using var stream2 = await batch.VirtualFiles[0].OpenReadAsync();

        Assert.NotNull(capturedStagingDir);
        Assert.NotNull(deliveredFilePath);
        if (!OperatingSystem.IsWindows())
        {
            Assert.False(File.Exists(deliveredFilePath!));
            Assert.False(Directory.Exists(capturedStagingDir!));
        }

        // Independent seek & concurrent read positions on the same VirtualStorageFile.
        stream1.Seek(6, SeekOrigin.Begin);
        var buf1 = new byte[8];
        int n1 = await stream1.ReadAsync(buf1);
        Assert.Equal("promised", Encoding.UTF8.GetString(buf1, 0, n1));

        using var reader2 = new StreamReader(stream2, Encoding.UTF8, leaveOpen: true);
        Assert.Equal("hello promised macOS world!", await reader2.ReadToEndAsync());
    }

    [Fact]
    public async Task CaptureDeliveredFile_does_not_delete_files_outside_staging_directory()
    {
        using var root = new TempRoot();
        using var external = new TempRoot();
        string externalFile = Path.Combine(external.Path, "keep-me.txt");
        File.WriteAllText(externalFile, "user owned file");

        Assert.False(MacPromiseStagingDirectory.IsPathInsideStagingDirectory(root.Path, externalFile));
        Assert.False(MacPromiseStagingDirectory.IsPathInsideStagingDirectory(root.Path, root.Path));
        Assert.False(MacPromiseStagingDirectory.IsPathInsideStagingDirectory(root.Path, root.Path + "-sibling/a.txt"));

        var batch = new MacFilePromiseBatch();
        batch.AddReceiver(new[] { new MacPromisedFileDescriptor("keep-me.txt", "text/plain", "public.plain-text") });

        batch.Start(
            (receiver, _) => receiver.OnFileDelivered(externalFile, null),
            stagingBaseRoot: root.Path);

        await using var stream = await batch.VirtualFiles[0].OpenReadAsync();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        Assert.Equal("user owned file", await reader.ReadToEndAsync());

        // External file must remain intact on disk.
        Assert.True(File.Exists(externalFile));
    }

    [Fact]
    public async Task Multi_file_receiver_matches_by_name_and_deletes_staging_only_after_all_files_arrive()
    {
        using var root = new TempRoot();
        var batch = new MacFilePromiseBatch();
        batch.AddReceiver(new[]
        {
            new MacPromisedFileDescriptor("first.txt", "text/plain", "public.plain-text"),
            new MacPromisedFileDescriptor("second.txt", "text/plain", "public.plain-text"),
        });

        string? stagingDir = null;
        MacFilePromiseReceiverEntry? activeReceiver = null;
        batch.Start(
            (receiver, dir) =>
            {
                stagingDir = dir;
                activeReceiver = receiver;
            },
            stagingBaseRoot: root.Path);

        Assert.NotNull(stagingDir);
        Assert.NotNull(activeReceiver);

        // Deliver second file first to verify name matching and that staging dir stays alive for first file.
        string path2 = Path.Combine(stagingDir!, "second.txt");
        File.WriteAllText(path2, "content-2");
        activeReceiver!.OnFileDelivered(path2, null);
        Assert.True(Directory.Exists(stagingDir!));

        string path1 = Path.Combine(stagingDir!, "first.txt");
        File.WriteAllText(path1, "content-1");
        activeReceiver.OnFileDelivered(path1, null);

        if (!OperatingSystem.IsWindows())
            Assert.False(Directory.Exists(stagingDir!));

        using var r1 = new StreamReader(await batch.VirtualFiles[0].OpenReadAsync(), Encoding.UTF8);
        using var r2 = new StreamReader(await batch.VirtualFiles[1].OpenReadAsync(), Encoding.UTF8);
        Assert.Equal("content-1", await r1.ReadToEndAsync());
        Assert.Equal("content-2", await r2.ReadToEndAsync());
    }

    [Fact]
    public async Task Provider_error_directory_delivery_incomplete_dispose_and_timeout_fail_cleanly_and_cleanup()
    {
        using var root = new TempRoot();

        // 1. Provider error
        var errorBatch = new MacFilePromiseBatch();
        errorBatch.AddReceiver(new[] { new MacPromisedFileDescriptor("bad.bin", "application/octet-stream", "public.data") });
        string? errDir = null;
        errorBatch.Start((r, dir) => { errDir = dir; r.OnFileDelivered(null, "source cancelled"); }, stagingBaseRoot: root.Path);
        await Assert.ThrowsAsync<IOException>(() => errorBatch.VirtualFiles[0].OpenReadAsync());
        Assert.False(Directory.Exists(errDir!));

        // 2. Directory delivered instead of file
        var dirBatch = new MacFilePromiseBatch();
        dirBatch.AddReceiver(new[] { new MacPromisedFileDescriptor("folder", null, null) });
        string? dirStaging = null;
        dirBatch.Start((r, dir) =>
        {
            dirStaging = dir;
            string nested = Path.Combine(dir, "folder");
            Directory.CreateDirectory(nested);
            r.OnFileDelivered(nested, null);
        }, stagingBaseRoot: root.Path);
        await Assert.ThrowsAsync<IOException>(() => dirBatch.VirtualFiles[0].OpenReadAsync());
        Assert.False(Directory.Exists(dirStaging!));

        // 3. Block disposed without delivering remaining files
        var incompleteBatch = new MacFilePromiseBatch();
        incompleteBatch.AddReceiver(new[] { new MacPromisedFileDescriptor("missing.txt", "text/plain", "public.plain-text") });
        string? incDir = null;
        incompleteBatch.Start((r, dir) => { incDir = dir; r.Complete(); }, stagingBaseRoot: root.Path);
        await Assert.ThrowsAsync<IOException>(() => incompleteBatch.VirtualFiles[0].OpenReadAsync());
        Assert.False(Directory.Exists(incDir!));

        // 4. Timeout cleans up staging dir and faults pending slot
        var timeoutBatch = new MacFilePromiseBatch();
        timeoutBatch.AddReceiver(new[] { new MacPromisedFileDescriptor("stuck.txt", "text/plain", "public.plain-text") });
        string? timeoutDir = null;
        timeoutBatch.Start((_, dir) => timeoutDir = dir, stagingBaseRoot: root.Path, timeout: TimeSpan.FromMilliseconds(40));
        await Assert.ThrowsAsync<TimeoutException>(() => timeoutBatch.VirtualFiles[0].OpenReadAsync());
        // The timer faults pending reads before deleting the staging directory.
        Assert.NotNull(timeoutDir);
        Assert.True(SpinWait.SpinUntil(() => !Directory.Exists(timeoutDir), TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void SweepStaleDirectories_removes_only_expired_staging_batches()
    {
        using var root = new TempRoot();
        string oldDir = Path.Combine(root.Path, $"100-{Guid.NewGuid():N}");
        string freshDir = Path.Combine(root.Path, $"200-{Guid.NewGuid():N}");
        string unrelated = Directory.CreateDirectory(Path.Combine(root.Path, "100-old")).FullName;
        Directory.CreateDirectory(oldDir);
        Directory.CreateDirectory(freshDir);
        File.WriteAllText(Path.Combine(oldDir, "stale.tmp"), "old");

        var now = DateTimeOffset.UtcNow;
        Directory.SetLastWriteTimeUtc(oldDir, (now - TimeSpan.FromHours(5)).UtcDateTime);
        Directory.SetLastWriteTimeUtc(unrelated, (now - TimeSpan.FromHours(5)).UtcDateTime);
        Directory.SetLastWriteTimeUtc(freshDir, (now - TimeSpan.FromMinutes(5)).UtcDateTime);

        int removed = MacPromiseStagingDirectory.SweepStaleDirectories(root.Path, TimeSpan.FromHours(2), now);

        Assert.Equal(1, removed);
        Assert.False(Directory.Exists(oldDir));
        Assert.True(Directory.Exists(freshDir));
        Assert.True(Directory.Exists(unrelated));
    }

    [Fact]
    public void Capturing_through_a_nested_directory_link_leaves_the_original_intact()
    {
        if (OperatingSystem.IsWindows()) return;
        using var root = new TempRoot();
        using var other = new TempRoot();
        var original = Path.Combine(other.Path, "original");
        File.WriteAllText(original, "keep");
        using (var staging = MacPromiseStagingDirectory.Create(root.Path))
        {
            var link = Path.Combine(staging.DirectoryPath, "nested");
            Directory.CreateSymbolicLink(link, other.Path);
            staging.CaptureDeliveredFile(Path.Combine(link, "original"));
            Assert.True(File.Exists(original));
        }
        Assert.Equal("keep", File.ReadAllText(original));
    }

    [Fact]
    public unsafe void MacOS_stack_block_copy_invoke_and_dispose_abi_works_with_libSystem()
    {
        if (!OperatingSystem.IsMacOS()) return;

        Assert.True(NativeLibrary.TryLoad("/usr/lib/libSystem.B.dylib", out var lib));
        Assert.True(NativeLibrary.TryGetExport(lib, "_NSConcreteStackBlock", out var stackIsa));
        Assert.True(NativeLibrary.TryGetExport(lib, "_Block_copy", out var blockCopyPtr));
        Assert.True(NativeLibrary.TryGetExport(lib, "_Block_release", out var blockReleasePtr));

        var blockCopy = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)blockCopyPtr;
        var blockRelease = (delegate* unmanaged[Cdecl]<IntPtr, void>)blockReleasePtr;

        var descriptor = new TestBlockDescriptor
        {
            Reserved = UIntPtr.Zero,
            Size = (UIntPtr)sizeof(TestBlockLiteral),
            Copy = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&TestBlockCopy,
            Dispose = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&TestBlockDispose,
        };

        var state = new TestBlockState();
        var stackHandle = GCHandle.Alloc(state);
        IntPtr heapBlock = IntPtr.Zero;
        try
        {
            var stackBlock = new TestBlockLiteral
            {
                Isa = stackIsa,
                Flags = 1 << 25, // BLOCK_HAS_COPY_DISPOSE
                Reserved = 0,
                Invoke = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&TestBlockInvoke,
                Descriptor = (IntPtr)(&descriptor),
                Context = GCHandle.ToIntPtr(stackHandle),
            };

            heapBlock = blockCopy((IntPtr)(&stackBlock));
            Assert.NotEqual(IntPtr.Zero, heapBlock);
            Assert.NotEqual((IntPtr)(&stackBlock), heapBlock);
            Assert.Equal(1, state.Copied);
            Assert.Equal(0, state.Disposed);
        }
        finally
        {
            stackHandle.Free();
        }

        // Invoke the copied heap block after stackHandle is freed, proving heap copy owns its own handle.
        var heap = (TestBlockLiteral*)heapBlock;
        var invoke = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)heap->Invoke;
        invoke(heapBlock, (IntPtr)0x1111, (IntPtr)0x2222);
        Assert.Equal(1, state.Invoked);
        Assert.Equal((IntPtr)0x1111, state.Arg1);
        Assert.Equal((IntPtr)0x2222, state.Arg2);

        blockRelease(heapBlock);
        Assert.Equal(1, state.Disposed);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TestBlockDescriptor
    {
        public UIntPtr Reserved;
        public UIntPtr Size;
        public IntPtr Copy;
        public IntPtr Dispose;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TestBlockLiteral
    {
        public IntPtr Isa;
        public int Flags;
        public int Reserved;
        public IntPtr Invoke;
        public IntPtr Descriptor;
        public IntPtr Context;
    }

    sealed class TestBlockState
    {
        public int Copied;
        public int Invoked;
        public int Disposed;
        public IntPtr Arg1;
        public IntPtr Arg2;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static unsafe void TestBlockCopy(IntPtr dstPtr, IntPtr srcPtr)
    {
        var dst = (TestBlockLiteral*)dstPtr;
        var src = (TestBlockLiteral*)srcPtr;
        var state = (TestBlockState)GCHandle.FromIntPtr(src->Context).Target!;
        state.Copied++;
        dst->Context = GCHandle.ToIntPtr(GCHandle.Alloc(state));
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static unsafe void TestBlockDispose(IntPtr blockPtr)
    {
        var block = (TestBlockLiteral*)blockPtr;
        var handle = GCHandle.FromIntPtr(Interlocked.Exchange(ref block->Context, IntPtr.Zero));
        var state = (TestBlockState)handle.Target!;
        handle.Free();
        state.Disposed++;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static unsafe void TestBlockInvoke(IntPtr blockPtr, IntPtr a, IntPtr b)
    {
        var block = (TestBlockLiteral*)blockPtr;
        var state = (TestBlockState)GCHandle.FromIntPtr(block->Context).Target!;
        state.Invoked++;
        state.Arg1 = a;
        state.Arg2 = b;
    }

    sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "awaui-mac-vfile-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch
            {
            }
        }
    }
}
