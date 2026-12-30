using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Controls;
using AwAUI.Platform;

namespace AwAUI.Controls.UnitTests;

public class FileSelectionRulesTests
{
    [Fact]
    public async Task Defaults_allow_any_type_single_file_and_unlimited_size()
    {
        var rules = new FileSelectionRules();

        FilePickerOptions options = rules.CreatePickerOptions();
        Assert.False(options.AllowMultiple);
        Assert.Empty(options.FileTypes);

        var first = new FakeStorageFile("report.pdf", size: 10_000_000);
        var second = new FakeStorageFile("photo.png", size: 100);
        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[] { first, second });

        Assert.Equal(new StorageFile[] { first }, result.Accepted);
        Assert.Single(result.Rejected);
        Assert.Same(second, result.Rejected[0].File);
        Assert.Equal(FileRejectionReason.TooManyFiles, result.Rejected[0].Reason);
        Assert.Equal(0, first.GetSizeCalls);
        Assert.Equal(0, first.OpenReadCalls);
        Assert.Equal(0, second.GetSizeCalls);
    }

    [Fact]
    public async Task Empty_and_null_argument_handling()
    {
        var rules = new FileSelectionRules { Multiple = true };

        await Assert.ThrowsAsync<ArgumentNullException>(() => rules.ValidateAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => rules.ValidateAsync(new StorageFile[] { null! }));

        FileSelectionResult empty = await rules.ValidateAsync(Array.Empty<StorageFile>());
        Assert.Empty(empty.Accepted);
        Assert.Empty(empty.Rejected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(", , ")]
    [InlineData("*")]
    [InlineData("*.*")]
    [InlineData("*/*")]
    [InlineData(".png, */*")]
    public async Task Unrestricted_accept_allows_all_files_and_leaves_picker_unfiltered(string? accept)
    {
        var rules = new FileSelectionRules { Accept = accept, Multiple = true };

        FilePickerOptions options = rules.CreatePickerOptions();
        Assert.True(options.AllowMultiple);
        Assert.Empty(options.FileTypes);

        var files = new StorageFile[]
        {
            new FakeStorageFile("photo.png"),
            new FakeStorageFile("noextension"),
            new FakeStorageFile("archive.customxyz"),
        };

        FileSelectionResult result = await rules.ValidateAsync(files);
        Assert.Equal(files, result.Accepted);
        Assert.Empty(result.Rejected);
    }

    [Fact]
    public async Task Multiple_false_caps_accepted_count_at_one_even_when_MaxFiles_is_larger()
    {
        var rules = new FileSelectionRules { Multiple = false, MaxFiles = 5 };

        Assert.False(rules.CreatePickerOptions().AllowMultiple);

        var f1 = new FakeStorageFile("a.txt");
        var f2 = new FakeStorageFile("b.txt");
        var f3 = new FakeStorageFile("c.txt");

        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[] { f1, f2, f3 });
        Assert.Equal(new StorageFile[] { f1 }, result.Accepted);
        Assert.Equal(2, result.Rejected.Count);
        Assert.All(result.Rejected, r => Assert.Equal(FileRejectionReason.TooManyFiles, r.Reason));
    }

    [Fact]
    public async Task Multiple_true_respects_MaxFiles_and_zero_means_unlimited()
    {
        var unlimited = new FileSelectionRules { Multiple = true, MaxFiles = 0 };
        Assert.True(unlimited.CreatePickerOptions().AllowMultiple);
        var batch = Enumerable.Range(0, 5).Select(i => (StorageFile)new FakeStorageFile($"f{i}.txt")).ToArray();
        FileSelectionResult all = await unlimited.ValidateAsync(batch);
        Assert.Equal(5, all.Accepted.Count);
        Assert.Empty(all.Rejected);

        var singleCap = new FileSelectionRules { Multiple = true, MaxFiles = 1 };
        Assert.False(singleCap.CreatePickerOptions().AllowMultiple);
        FileSelectionResult onlyOne = await singleCap.ValidateAsync(batch);
        Assert.Equal(new[] { batch[0] }, onlyOne.Accepted);
        Assert.Equal(4, onlyOne.Rejected.Count);
        Assert.All(onlyOne.Rejected, r => Assert.Equal(FileRejectionReason.TooManyFiles, r.Reason));

        var threeCap = new FileSelectionRules { Multiple = true, MaxFiles = 3 };
        Assert.True(threeCap.CreatePickerOptions().AllowMultiple);
        FileSelectionResult three = await threeCap.ValidateAsync(batch);
        Assert.Equal(batch.Take(3).ToArray(), three.Accepted);
        Assert.Equal(2, three.Rejected.Count);
        Assert.All(three.Rejected, r => Assert.Equal(FileRejectionReason.TooManyFiles, r.Reason));

        var negative = new FileSelectionRules { Multiple = true, MaxFiles = -2, MaxFileSize = -10 };
        Assert.True(negative.CreatePickerOptions().AllowMultiple);
        FileSelectionResult negResult = await negative.ValidateAsync(batch);
        Assert.Equal(5, negResult.Accepted.Count);
        Assert.Empty(negResult.Rejected);
    }

    [Fact]
    public async Task Extension_matching_is_case_insensitive_and_supports_globs_and_compound_extensions()
    {
        var rules = new FileSelectionRules
        {
            Accept = ".png, *.TAR.GZ, .awaui",
            Multiple = true,
        };

        var ok1 = new FakeStorageFile("PHOTO.PNG");
        var ok2 = new FakeStorageFile("backup.tar.gz");
        var ok3 = new FakeStorageFile("screen.awaui");
        var bad1 = new FakeStorageFile("backup.gz");
        var bad2 = new FakeStorageFile("notpng");
        var bad3 = new FakeStorageFile("", path: "/dir.png/readme.txt");
        var okFromPath = new FakeStorageFile("", path: @"C:\assets\icon.png");

        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[]
        {
            ok1, ok2, ok3, bad1, bad2, bad3, okFromPath,
        });

        Assert.Equal(new StorageFile[] { ok1, ok2, ok3, okFromPath }, result.Accepted);
        Assert.Equal(new[]
        {
            new FileRejection(bad1, FileRejectionReason.InvalidType),
            new FileRejection(bad2, FileRejectionReason.InvalidType),
            new FileRejection(bad3, FileRejectionReason.InvalidType),
        }, result.Rejected);

        FilePickerOptions picker = rules.CreatePickerOptions();
        Assert.Single(picker.FileTypes);
        Assert.Equal(new[] { "*.png", "*.tar.gz", "*.awaui" }, picker.FileTypes[0].Patterns);
        Assert.Empty(picker.FileTypes[0].MimeTypes);
        Assert.Empty(picker.FileTypes[0].AppleUniformTypeIdentifiers);
    }

    [Fact]
    public async Task Explicit_jpg_extension_does_not_widen_to_jpeg_in_validation_or_picker()
    {
        var rules = new FileSelectionRules { Accept = ".jpg", Multiple = true };

        var jpg = new FakeStorageFile("a.jpg");
        var jpeg = new FakeStorageFile("b.jpeg");

        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[] { jpg, jpeg });
        Assert.Equal(new StorageFile[] { jpg }, result.Accepted);
        Assert.Equal(new[] { new FileRejection(jpeg, FileRejectionReason.InvalidType) }, result.Rejected);

        FilePickerOptions picker = rules.CreatePickerOptions();
        Assert.Single(picker.FileTypes);
        Assert.Equal(new[] { "*.jpg" }, picker.FileTypes[0].Patterns);
        Assert.Empty(picker.FileTypes[0].MimeTypes);
        Assert.Empty(picker.FileTypes[0].AppleUniformTypeIdentifiers);
    }

    [Fact]
    public async Task Common_mime_types_and_aliases_match_validation_and_picker_consistently()
    {
        var rules = new FileSelectionRules
        {
            Accept = "image/jpeg, application/pdf, text/plain; charset=utf-8, application/javascript, text/xml",
            Multiple = true,
        };

        var files = new StorageFile[]
        {
            new FakeStorageFile("a.jpg"),
            new FakeStorageFile("b.JPEG"),
            new FakeStorageFile("c.pdf"),
            new FakeStorageFile("d.txt"),
            new FakeStorageFile("e.log"),
            new FakeStorageFile("f.js"),
            new FakeStorageFile("g.xml"),
            new FakeStorageFile("h.png"),
            new FakeStorageFile("i.zip"),
        };

        FileSelectionResult result = await rules.ValidateAsync(files);
        Assert.Equal(files.Take(7).ToArray(), result.Accepted);
        Assert.Equal(2, result.Rejected.Count);
        Assert.All(result.Rejected, r => Assert.Equal(FileRejectionReason.InvalidType, r.Reason));

        FilePickerOptions picker = rules.CreatePickerOptions();
        Assert.Single(picker.FileTypes);
        FilePickerFileType ft = picker.FileTypes[0];
        Assert.Contains("image/jpeg", ft.MimeTypes);
        Assert.Contains("application/pdf", ft.MimeTypes);
        Assert.Contains("text/plain", ft.MimeTypes);
        Assert.Contains("application/javascript", ft.MimeTypes);
        Assert.Contains("text/xml", ft.MimeTypes);
        Assert.Contains("*.jpg", ft.Patterns);
        Assert.Contains("*.jpeg", ft.Patterns);
        Assert.Contains("*.pdf", ft.Patterns);
        Assert.Contains("*.txt", ft.Patterns);
        Assert.Contains("*.js", ft.Patterns);
        Assert.Contains("*.xml", ft.Patterns);
    }

    [Fact]
    public async Task Mime_wildcards_such_as_image_star_work_and_keep_picker_consistent()
    {
        var imageRules = new FileSelectionRules { Accept = "image/*", Multiple = true };
        FilePickerOptions picker = imageRules.CreatePickerOptions();

        Assert.Single(picker.FileTypes);
        FilePickerFileType filter = picker.FileTypes[0];
        Assert.Equal("Images", filter.Name);
        Assert.Equal(new[] { "image/*" }, filter.MimeTypes);
        Assert.Equal(new[] { "public.image" }, filter.AppleUniformTypeIdentifiers);
        Assert.Contains("*.png", filter.Patterns);
        Assert.Contains("*.jpg", filter.Patterns);
        Assert.Contains("*.webp", filter.Patterns);
        Assert.Contains("*.svg", filter.Patterns);
        Assert.Contains("*.avif", filter.Patterns);
        Assert.Contains("*.heic", filter.Patterns);

        // Every pattern advertised in CreatePickerOptions() must pass ValidateAsync.
        var fromPatterns = filter.Patterns
            .Select(p => (StorageFile)new FakeStorageFile("sample" + p.Substring(1)))
            .ToArray();
        FileSelectionResult patternCheck = await imageRules.ValidateAsync(fromPatterns);
        Assert.Equal(fromPatterns.Length, patternCheck.Accepted.Count);
        Assert.Empty(patternCheck.Rejected);

        var nonImage = new FakeStorageFile("doc.pdf");
        var audio = new FakeStorageFile("song.mp3");
        FileSelectionResult rejected = await imageRules.ValidateAsync(new StorageFile[] { nonImage, audio });
        Assert.Empty(rejected.Accepted);
        Assert.Equal(2, rejected.Rejected.Count);
        Assert.All(rejected.Rejected, r => Assert.Equal(FileRejectionReason.InvalidType, r.Reason));
    }

    [Fact]
    public async Task Mixed_mime_and_custom_extension_omits_partial_apple_utis_so_macos_does_not_drop_custom_ext()
    {
        var rules = new FileSelectionRules { Accept = "image/*, .mycustom", Multiple = true };
        FilePickerOptions picker = rules.CreatePickerOptions();

        Assert.Single(picker.FileTypes);
        Assert.Contains("image/*", picker.FileTypes[0].MimeTypes);
        Assert.Contains("*.png", picker.FileTypes[0].Patterns);
        Assert.Contains("*.mycustom", picker.FileTypes[0].Patterns);
        Assert.Empty(picker.FileTypes[0].AppleUniformTypeIdentifiers);

        var png = new FakeStorageFile("a.png");
        var custom = new FakeStorageFile("b.mycustom");
        var pdf = new FakeStorageFile("c.pdf");
        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[] { png, custom, pdf });
        Assert.Equal(new StorageFile[] { png, custom }, result.Accepted);
        Assert.Equal(new[] { new FileRejection(pdf, FileRejectionReason.InvalidType) }, result.Rejected);
    }

    [Fact]
    public async Task All_uti_mapped_mimes_emit_apple_utis_without_duplicates()
    {
        var rules = new FileSelectionRules { Accept = "image/*, application/pdf, IMAGE/*", Multiple = true };
        FilePickerOptions picker = rules.CreatePickerOptions();

        Assert.Single(picker.FileTypes);
        Assert.Equal(new[] { "image/*", "application/pdf" }, picker.FileTypes[0].MimeTypes);
        Assert.Equal(new[] { "public.image", "com.adobe.pdf" }, picker.FileTypes[0].AppleUniformTypeIdentifiers);

        // CreatePickerOptions returns a fresh instance each time.
        picker.Title = "Mutated";
        picker.FileTypes.Clear();
        FilePickerOptions fresh = rules.CreatePickerOptions();
        Assert.Null(fresh.Title);
        Assert.Single(fresh.FileTypes);
    }

    [Fact]
    public async Task Malformed_or_unknown_accept_fails_closed()
    {
        var malformed = new FileSelectionRules { Accept = "not-a-valid-spec, ., a/b/c", Multiple = true };
        FileSelectionResult malformedResult = await malformed.ValidateAsync(new StorageFile[]
        {
            new FakeStorageFile("a.png"),
            new FakeStorageFile("b.txt"),
        });
        Assert.Empty(malformedResult.Accepted);
        Assert.Equal(2, malformedResult.Rejected.Count);
        Assert.All(malformedResult.Rejected, r => Assert.Equal(FileRejectionReason.InvalidType, r.Reason));

        var unknownMime = new FileSelectionRules { Accept = "application/x-awaui-custom", Multiple = true };
        FilePickerOptions picker = unknownMime.CreatePickerOptions();
        Assert.Single(picker.FileTypes);
        Assert.Equal(new[] { "application/x-awaui-custom" }, picker.FileTypes[0].MimeTypes);

        FileSelectionResult unknownResult = await unknownMime.ValidateAsync(new StorageFile[] { new FakeStorageFile("a.txt") });
        Assert.Empty(unknownResult.Accepted);
        Assert.Single(unknownResult.Rejected);
        Assert.Equal(FileRejectionReason.InvalidType, unknownResult.Rejected[0].Reason);
    }

    [Fact]
    public async Task ContentType_supports_extensionless_and_custom_mime_files_without_widening_explicit_extensions()
    {
        var imageWildcard = new FileSelectionRules { Accept = "image/*", Multiple = true };
        var pastedImage = new VirtualStorageFile("clipboard-image", () => Task.FromResult<Stream>(Stream.Null), size: 128, contentType: "image/png; charset=binary");
        var genericFallback = new VirtualStorageFile("photo.png", () => Task.FromResult<Stream>(Stream.Null), size: 128, contentType: "application/octet-stream");
        var wrongMime = new VirtualStorageFile("clipboard-text", () => Task.FromResult<Stream>(Stream.Null), size: 128, contentType: "text/plain");

        FileSelectionResult wildResult = await imageWildcard.ValidateAsync(new StorageFile[] { pastedImage, genericFallback, wrongMime });
        Assert.Equal(new StorageFile[] { pastedImage, genericFallback }, wildResult.Accepted);
        Assert.Equal(new[] { new FileRejection(wrongMime, FileRejectionReason.InvalidType) }, wildResult.Rejected);

        // Extensionless file with ContentType matches matching extension rule,
        // while a file with explicit ".jpeg" extension does not widen to ".jpg".
        var jpgOnly = new FileSelectionRules { Accept = ".jpg", Multiple = true };
        var extensionlessJpeg = new VirtualStorageFile("pasted-photo", () => Task.FromResult<Stream>(Stream.Null), size: 64, contentType: "image/jpeg");
        var namedJpeg = new VirtualStorageFile("photo.jpeg", () => Task.FromResult<Stream>(Stream.Null), size: 64, contentType: "image/jpeg");
        FileSelectionResult jpgResult = await jpgOnly.ValidateAsync(new StorageFile[] { extensionlessJpeg, namedJpeg });
        Assert.Equal(new StorageFile[] { extensionlessJpeg }, jpgResult.Accepted);
        Assert.Equal(new[] { new FileRejection(namedJpeg, FileRejectionReason.InvalidType) }, jpgResult.Rejected);

        // Custom MIME type matches via ContentType even when not in built-in table.
        var customMime = new FileSelectionRules { Accept = "application/x-awaui-custom", Multiple = true };
        var customFile = new VirtualStorageFile("blob", () => Task.FromResult<Stream>(Stream.Null), size: 32, contentType: "application/x-awaui-custom");
        FileSelectionResult customResult = await customMime.ValidateAsync(new StorageFile[] { customFile });
        Assert.Equal(new StorageFile[] { customFile }, customResult.Accepted);
        Assert.Empty(customResult.Rejected);
    }

    [Fact]
    public async Task Known_file_size_validates_exact_boundary_without_opening_stream()
    {
        var rules = new FileSelectionRules { Multiple = true, MaxFileSize = 1024 };

        var zero = new FakeStorageFile("empty.bin", size: 0);
        var exact = new FakeStorageFile("exact.bin", size: 1024);
        var over = new FakeStorageFile("over.bin", size: 1025);

        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[] { zero, exact, over });

        Assert.Equal(new StorageFile[] { zero, exact }, result.Accepted);
        Assert.Equal(new[] { new FileRejection(over, FileRejectionReason.TooLarge) }, result.Rejected);
        Assert.Equal(0, zero.OpenReadCalls);
        Assert.Equal(0, exact.OpenReadCalls);
        Assert.Equal(0, over.OpenReadCalls);
    }

    [Fact]
    public async Task Unknown_size_uses_seekable_stream_length_and_disposes_stream()
    {
        var rules = new FileSelectionRules { Multiple = true, MaxFileSize = 100 };

        var okStream = new TrackingSeekableStream(100);
        var bigStream = new TrackingSeekableStream(101);
        var okFile = new FakeStorageFile("ok.bin", size: -1, openRead: () => Task.FromResult<Stream>(okStream));
        var bigFile = new FakeStorageFile("big.bin", size: -1, openRead: () => Task.FromResult<Stream>(bigStream));

        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[] { okFile, bigFile });

        Assert.Equal(new StorageFile[] { okFile }, result.Accepted);
        Assert.Equal(new[] { new FileRejection(bigFile, FileRejectionReason.TooLarge) }, result.Rejected);
        Assert.Equal(0, okStream.TotalBytesRead);
        Assert.Equal(0, bigStream.TotalBytesRead);
        Assert.True(okStream.Disposed);
        Assert.True(bigStream.Disposed);
    }

    [Fact]
    public async Task Unknown_size_non_seekable_stream_performs_safe_bounded_read()
    {
        const long limit = 20_000; // Spans multiple 8 KiB chunks.
        var rules = new FileSelectionRules { Multiple = true, MaxFileSize = limit };

        var emptyStream = new NonSeekableStream(totalBytes: 0, maxChunk: 1024);
        var exactStream = new NonSeekableStream(totalBytes: limit, maxChunk: 1500);
        var oneOverStream = new NonSeekableStream(totalBytes: limit + 1, maxChunk: 1500);
        var infiniteStream = new NonSeekableStream(totalBytes: long.MaxValue, maxChunk: 4096);

        var fEmpty = new FakeStorageFile("empty.dat", size: -1, openRead: () => Task.FromResult<Stream>(emptyStream));
        var fExact = new FakeStorageFile("exact.dat", size: -1, openRead: () => Task.FromResult<Stream>(exactStream));
        var fOver = new FakeStorageFile("over.dat", size: -1, openRead: () => Task.FromResult<Stream>(oneOverStream));
        var fInfinite = new FakeStorageFile("infinite.dat", size: -1, openRead: () => Task.FromResult<Stream>(infiniteStream));

        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[] { fEmpty, fExact, fOver, fInfinite });

        Assert.Equal(new StorageFile[] { fEmpty, fExact }, result.Accepted);
        Assert.Equal(new[]
        {
            new FileRejection(fOver, FileRejectionReason.TooLarge),
            new FileRejection(fInfinite, FileRejectionReason.TooLarge),
        }, result.Rejected);

        Assert.Equal(limit, exactStream.TotalBytesRead);
        Assert.Equal(limit + 1, oneOverStream.TotalBytesRead);
        Assert.True(infiniteStream.TotalBytesRead <= limit + 1,
            $"Bounded read must read at most MaxFileSize + 1 bytes, read {infiniteStream.TotalBytesRead}.");
        Assert.True(emptyStream.Disposed);
        Assert.True(exactStream.Disposed);
        Assert.True(oneOverStream.Disposed);
        Assert.True(infiniteStream.Disposed);
    }

    [Fact]
    public async Task MaxFileSize_long_max_value_does_not_overflow_during_bounded_read()
    {
        var rules = new FileSelectionRules { Multiple = true, MaxFileSize = long.MaxValue };
        var stream = new NonSeekableStream(totalBytes: 256, maxChunk: 64);
        var file = new FakeStorageFile("a.bin", size: -1, openRead: () => Task.FromResult<Stream>(stream));

        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[] { file });
        Assert.Equal(new StorageFile[] { file }, result.Accepted);
        Assert.Empty(result.Rejected);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task GetSize_NotSupportedException_falls_back_to_stream_read()
    {
        var rules = new FileSelectionRules { Multiple = true, MaxFileSize = 64 };
        var stream = new NonSeekableStream(totalBytes: 32, maxChunk: 16);
        var file = new FakeStorageFile(
            "fallback.bin",
            getSize: () => Task.FromException<long>(new NotSupportedException()),
            openRead: () => Task.FromResult<Stream>(stream));

        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[] { file });
        Assert.Equal(new StorageFile[] { file }, result.Accepted);
        Assert.Empty(result.Rejected);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task Unreadable_errors_map_to_Unreadable_and_continue_validating_remaining_files()
    {
        var rules = new FileSelectionRules { Multiple = true, MaxFileSize = 100 };

        var sizeIoError = new FakeStorageFile(
            "size-io.bin",
            getSize: () => Task.FromException<long>(new IOException("disk error")));
        var openAuthError = new FakeStorageFile(
            "open-denied.bin",
            size: -1,
            openRead: () => Task.FromException<Stream>(new UnauthorizedAccessException("denied")));
        var nullStream = new FakeStorageFile(
            "null-stream.bin",
            size: -1,
            openRead: () => Task.FromResult<Stream>(null!));
        var nonReadableStream = new FakeStorageFile(
            "write-only.bin",
            size: -1,
            openRead: () => Task.FromResult<Stream>(new UnreadableStream()));
        var midReadErrorStream = new FailingReadStream(failAfterBytes: 10, new IOException("broken pipe"));
        var midReadError = new FakeStorageFile(
            "mid-read.bin",
            size: -1,
            openRead: () => Task.FromResult<Stream>(midReadErrorStream));
        var internalCancelStream = new FailingReadStream(failAfterBytes: 5, new OperationCanceledException("stream timeout"));
        var internalCancel = new FakeStorageFile(
            "internal-timeout.bin",
            size: -1,
            openRead: () => Task.FromResult<Stream>(internalCancelStream));
        var valid = new FakeStorageFile("ok.bin", size: 50);

        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[]
        {
            sizeIoError, openAuthError, nullStream, nonReadableStream, midReadError, internalCancel, valid,
        });

        Assert.Equal(new StorageFile[] { valid }, result.Accepted);
        Assert.Equal(new[]
        {
            new FileRejection(sizeIoError, FileRejectionReason.Unreadable),
            new FileRejection(openAuthError, FileRejectionReason.Unreadable),
            new FileRejection(nullStream, FileRejectionReason.Unreadable),
            new FileRejection(nonReadableStream, FileRejectionReason.Unreadable),
            new FileRejection(midReadError, FileRejectionReason.Unreadable),
            new FileRejection(internalCancel, FileRejectionReason.Unreadable),
        }, result.Rejected);
        Assert.True(midReadErrorStream.Disposed);
        Assert.True(internalCancelStream.Disposed);
    }

    [Fact]
    public async Task Partial_acceptance_preserves_order_and_skips_io_for_invalid_or_excess_files()
    {
        var rules = new FileSelectionRules
        {
            Accept = ".png",
            Multiple = true,
            MaxFiles = 2,
            MaxFileSize = 100,
        };

        var badType = new FakeStorageFile("doc.txt", size: 10);
        var ok1 = new FakeStorageFile("first.png", size: 50);
        var tooLarge = new FakeStorageFile("huge.png", size: 500);
        var unreadable = new FakeStorageFile("broken.png", getSize: () => Task.FromException<long>(new IOException()));
        var ok2 = new FakeStorageFile("second.png", size: 100);
        var extraValid = new FakeStorageFile("third.png", size: 10);
        var extraInvalid = new FakeStorageFile("fourth.txt", size: 10);

        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[]
        {
            badType, ok1, tooLarge, unreadable, ok2, extraValid, extraInvalid,
        });

        Assert.Equal(new StorageFile[] { ok1, ok2 }, result.Accepted);
        Assert.Equal(new[]
        {
            new FileRejection(badType, FileRejectionReason.InvalidType),
            new FileRejection(tooLarge, FileRejectionReason.TooLarge),
            new FileRejection(unreadable, FileRejectionReason.Unreadable),
            new FileRejection(extraValid, FileRejectionReason.TooManyFiles),
            new FileRejection(extraInvalid, FileRejectionReason.TooManyFiles),
        }, result.Rejected);

        // No I/O for type-rejected or quota-exceeded files.
        Assert.Equal(0, badType.GetSizeCalls);
        Assert.Equal(0, extraValid.GetSizeCalls);
        Assert.Equal(0, extraInvalid.GetSizeCalls);
    }

    [Fact]
    public async Task Single_file_mode_accepts_first_valid_file_after_rejected_candidates()
    {
        var rules = new FileSelectionRules
        {
            Accept = "image/png",
            Multiple = false,
            MaxFileSize = 100,
        };

        var wrongType = new FakeStorageFile("note.txt", size: 10);
        var tooBig = new FakeStorageFile("big.png", size: 200);
        var ok1 = new FakeStorageFile("good1.png", size: 80);
        var ok2 = new FakeStorageFile("good2.png", size: 20);

        FileSelectionResult result = await rules.ValidateAsync(new StorageFile[] { wrongType, tooBig, ok1, ok2 });

        Assert.Equal(new StorageFile[] { ok1 }, result.Accepted);
        Assert.Equal(new[]
        {
            new FileRejection(wrongType, FileRejectionReason.InvalidType),
            new FileRejection(tooBig, FileRejectionReason.TooLarge),
            new FileRejection(ok2, FileRejectionReason.TooManyFiles),
        }, result.Rejected);
        Assert.Equal(0, ok2.GetSizeCalls);
    }

    [Fact]
    public async Task Cancellation_pre_canceled_and_mid_validation_throws_OperationCanceledException()
    {
        var rules = new FileSelectionRules { Multiple = true, MaxFileSize = 100 };

        using var preCanceled = new CancellationTokenSource();
        preCanceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            rules.ValidateAsync(Array.Empty<StorageFile>(), preCanceled.Token));

        // Cancel while GetSizeAsync is pending.
        using var ctsSize = new CancellationTokenSource();
        var pendingSizeTcs = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingSizeFile = new FakeStorageFile("slow-size.bin", getSize: () => pendingSizeTcs.Task);
        Task<FileSelectionResult> sizeTask = rules.ValidateAsync(new StorageFile[] { pendingSizeFile }, ctsSize.Token);
        ctsSize.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sizeTask);

        // Cancel while OpenReadAsync is pending; late stream must still be disposed.
        using var ctsOpen = new CancellationTokenSource();
        var pendingOpenTcs = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateStream = new TrackingSeekableStream(10);
        var pendingOpenFile = new FakeStorageFile("slow-open.bin", size: -1, openRead: () => pendingOpenTcs.Task);
        Task<FileSelectionResult> openTask = rules.ValidateAsync(new StorageFile[] { pendingOpenFile }, ctsOpen.Token);
        ctsOpen.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => openTask);
        pendingOpenTcs.SetResult(lateStream);
        await lateStream.DisposedTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(lateStream.Disposed);

        // Cancel during bounded stream ReadAsync.
        using var ctsRead = new CancellationTokenSource();
        var cancelableStream = new CancelableBlockingStream();
        var readingFile = new FakeStorageFile("slow-read.bin", size: -1, openRead: () => Task.FromResult<Stream>(cancelableStream));
        Task<FileSelectionResult> readTask = rules.ValidateAsync(new StorageFile[] { readingFile }, ctsRead.Token);
        await cancelableStream.ReadStarted.Task;
        ctsRead.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readTask);
        Assert.True(cancelableStream.Disposed);
    }

    sealed class FakeStorageFile : StorageFile
    {
        readonly Func<Task<long>> _getSize;
        readonly Func<Task<Stream>> _openRead;

        public FakeStorageFile(
            string name,
            long size = -1,
            string? path = null,
            Func<Task<long>>? getSize = null,
            Func<Task<Stream>>? openRead = null)
        {
            Name = name;
            Path = path ?? name;
            _getSize = getSize ?? (() => Task.FromResult(size));
            _openRead = openRead ?? (() => Task.FromResult<Stream>(Stream.Null));
        }

        public int GetSizeCalls { get; private set; }
        public int OpenReadCalls { get; private set; }

        public override string Name { get; }
        public override string Path { get; }

        public override Task<long> GetSizeAsync()
        {
            GetSizeCalls++;
            return _getSize();
        }

        public override Task<Stream> OpenReadAsync()
        {
            OpenReadCalls++;
            return _openRead();
        }

        public override Task<Stream> OpenWriteAsync() => Task.FromResult<Stream>(Stream.Null);
    }

    sealed class TrackingSeekableStream : Stream
    {
        readonly TaskCompletionSource _disposedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly long _length;
        long _position;

        public TrackingSeekableStream(long length) => _length = length;

        public long TotalBytesRead { get; private set; }
        public bool Disposed { get; private set; }
        public Task DisposedTask => _disposedTcs.Task;

        public override bool CanRead => !Disposed;
        public override bool CanSeek => !Disposed;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = (int)Math.Min(count, Math.Max(0, _length - _position));
            _position += n;
            TotalBytesRead += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            _disposedTcs.TrySetResult();
            base.Dispose(disposing);
        }
    }

    sealed class NonSeekableStream : Stream
    {
        readonly long _totalBytes;
        readonly int _maxChunk;
        long _emitted;

        public NonSeekableStream(long totalBytes, int maxChunk)
        {
            _totalBytes = totalBytes;
            _maxChunk = maxChunk;
        }

        public long TotalBytesRead => _emitted;
        public bool Disposed { get; private set; }

        public override bool CanRead => !Disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = _totalBytes - _emitted;
            if (remaining <= 0) return 0;
            int n = (int)Math.Min(Math.Min(count, _maxChunk), remaining);
            _emitted += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long remaining = _totalBytes - _emitted;
            if (remaining <= 0) return ValueTask.FromResult(0);
            int n = (int)Math.Min(Math.Min(buffer.Length, _maxChunk), remaining);
            _emitted += n;
            return ValueTask.FromResult(n);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    sealed class UnreadableStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }

    sealed class FailingReadStream : Stream
    {
        readonly int _failAfterBytes;
        readonly Exception _exception;
        int _readSoFar;

        public FailingReadStream(int failAfterBytes, Exception exception)
        {
            _failAfterBytes = failAfterBytes;
            _exception = exception;
        }

        public bool Disposed { get; private set; }
        public override bool CanRead => !Disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_readSoFar >= _failAfterBytes)
                return ValueTask.FromException<int>(_exception);

            int n = Math.Min(buffer.Length, _failAfterBytes - _readSoFar);
            _readSoFar += n;
            return ValueTask.FromResult(n);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw _exception;
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    sealed class CancelableBlockingStream : Stream
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }

        public override bool CanRead => !Disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
