using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.Controls;

/// <summary>Reason why a <see cref="StorageFile"/> was rejected by <see cref="FileSelectionRules"/>.</summary>
public enum FileRejectionReason
{
    /// <summary>The file name or inferred MIME type did not match <see cref="FileSelectionRules.Accept"/>.</summary>
    InvalidType,

    /// <summary>The file size exceeded <see cref="FileSelectionRules.MaxFileSize"/>.</summary>
    TooLarge,

    /// <summary>The effective file count limit (<see cref="FileSelectionRules.Multiple"/> / <see cref="FileSelectionRules.MaxFiles"/>) was already reached.</summary>
    TooManyFiles,

    /// <summary>The file could not be read to determine its size.</summary>
    Unreadable,
}

/// <summary>A single file rejected during validation together with its rejection reason.</summary>
public sealed record FileRejection
{
    public FileRejection(StorageFile file, FileRejectionReason reason)
    {
        File = file ?? throw new ArgumentNullException(nameof(file));
        Reason = reason;
    }

    /// <summary>The rejected file.</summary>
    public StorageFile File { get; }

    /// <summary>Why the file was rejected.</summary>
    public FileRejectionReason Reason { get; }
}

/// <summary>Result of validating a batch of candidate files against <see cref="FileSelectionRules"/>.</summary>
public sealed class FileSelectionResult
{
    /// <summary>Shared empty result instance.</summary>
    public static FileSelectionResult Empty { get; } = new(Array.Empty<StorageFile>(), Array.Empty<FileRejection>());

    public FileSelectionResult(IReadOnlyList<StorageFile> accepted, IReadOnlyList<FileRejection> rejected)
    {
        Accepted = accepted ?? throw new ArgumentNullException(nameof(accepted));
        Rejected = rejected ?? throw new ArgumentNullException(nameof(rejected));
    }

    /// <summary>Files that passed validation, in input order.</summary>
    public IReadOnlyList<StorageFile> Accepted { get; }

    /// <summary>Files that failed validation, in input order.</summary>
    public IReadOnlyList<FileRejection> Rejected { get; }
}

/// <summary>
/// Declarative file-selection rules shared by file pickers and drop zones: builds consistent
/// <see cref="FilePickerOptions"/> and validates candidate <see cref="StorageFile"/> batches in order.
/// </summary>
public sealed class FileSelectionRules
{
    const int MaxReadChunkSize = 8192;

    readonly string? _accept;
    readonly ParsedAccept _parsedAccept = ParsedAccept.Unrestricted;

    /// <summary>
    /// Comma-separated list of accepted extensions (e.g. <c>.png</c>, <c>*.jpg</c>),
    /// MIME types (e.g. <c>application/pdf</c>), or MIME wildcards (e.g. <c>image/*</c>, <c>*/*</c>).
    /// <c>null</c> or whitespace accepts all file types.
    /// </summary>
    public string? Accept
    {
        get => _accept;
        init
        {
            _accept = value;
            _parsedAccept = ParseAccept(value);
        }
    }

    /// <summary>
    /// Whether multiple files may be accepted. When <c>false</c>, at most one file is accepted regardless of <see cref="MaxFiles"/>.
    /// </summary>
    public bool Multiple { get; init; }

    /// <summary>
    /// Maximum number of accepted files when <see cref="Multiple"/> is <c>true</c>. Zero (or negative) means unlimited.
    /// </summary>
    public int MaxFiles { get; init; }

    /// <summary>
    /// Maximum allowed file size in bytes. Zero (or negative) means unlimited.
    /// </summary>
    public long MaxFileSize { get; init; }

    int EffectiveMaxFiles => !Multiple ? 1 : (MaxFiles > 0 ? MaxFiles : 0);

    /// <summary>
    /// Creates <see cref="FilePickerOptions"/> whose multiplicity and type filters match this rule set.
    /// </summary>
    public FilePickerOptions CreatePickerOptions()
    {
        int effectiveMax = EffectiveMaxFiles;
        var options = new FilePickerOptions
        {
            AllowMultiple = Multiple && effectiveMax != 1,
        };

        if (_parsedAccept.IsUnrestricted || _parsedAccept.MatchesNothing)
            return options;

        var filter = new FilePickerFileType(_parsedAccept.FilterName);
        foreach (string pattern in _parsedAccept.PickerPatterns)
            filter.Patterns.Add(pattern);
        foreach (string mime in _parsedAccept.PickerMimeTypes)
            filter.MimeTypes.Add(mime);
        foreach (string uti in _parsedAccept.PickerAppleUtis)
            filter.AppleUniformTypeIdentifiers.Add(uti);

        if (filter.Patterns.Count > 0 || filter.MimeTypes.Count > 0 || filter.AppleUniformTypeIdentifiers.Count > 0)
            options.FileTypes.Add(filter);

        return options;
    }

    /// <summary>
    /// Validates <paramref name="files"/> in input order, partially accepting valid files until the count limit is reached.
    /// </summary>
    public async Task<FileSelectionResult> ValidateAsync(IReadOnlyList<StorageFile> files, CancellationToken cancellationToken = default)
    {
        if (files is null) throw new ArgumentNullException(nameof(files));
        cancellationToken.ThrowIfCancellationRequested();

        if (files.Count == 0)
            return FileSelectionResult.Empty;

        int effectiveMax = EffectiveMaxFiles;
        long maxFileSize = MaxFileSize > 0 ? MaxFileSize : 0;

        var accepted = new List<StorageFile>();
        var rejected = new List<FileRejection>();

        for (int i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            StorageFile file = files[i] ?? throw new ArgumentException("Files collection cannot contain null elements.", nameof(files));

            if (effectiveMax > 0 && accepted.Count >= effectiveMax)
            {
                rejected.Add(new FileRejection(file, FileRejectionReason.TooManyFiles));
                continue;
            }

            if (!_parsedAccept.Matches(file))
            {
                rejected.Add(new FileRejection(file, FileRejectionReason.InvalidType));
                continue;
            }

            if (maxFileSize > 0)
            {
                SizeCheckOutcome outcome = await CheckSizeAsync(file, maxFileSize, cancellationToken).ConfigureAwait(false);
                if (outcome == SizeCheckOutcome.TooLarge)
                {
                    rejected.Add(new FileRejection(file, FileRejectionReason.TooLarge));
                    continue;
                }
                if (outcome == SizeCheckOutcome.Unreadable)
                {
                    rejected.Add(new FileRejection(file, FileRejectionReason.Unreadable));
                    continue;
                }
            }

            accepted.Add(file);
        }

        IReadOnlyList<StorageFile> acceptedList = accepted.Count == 0
            ? Array.Empty<StorageFile>()
            : Array.AsReadOnly(accepted.ToArray());
        IReadOnlyList<FileRejection> rejectedList = rejected.Count == 0
            ? Array.Empty<FileRejection>()
            : Array.AsReadOnly(rejected.ToArray());

        return new FileSelectionResult(acceptedList, rejectedList);
    }

    enum SizeCheckOutcome
    {
        Valid,
        TooLarge,
        Unreadable,
    }

    static async Task<SizeCheckOutcome> CheckSizeAsync(StorageFile file, long maxFileSize, CancellationToken cancellationToken)
    {
        long reportedSize;
        try
        {
            reportedSize = await GetSizeWithCancellationAsync(file, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (NotSupportedException)
        {
            reportedSize = -1;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return SizeCheckOutcome.Unreadable;
        }

        if (reportedSize >= 0)
            return reportedSize <= maxFileSize ? SizeCheckOutcome.Valid : SizeCheckOutcome.TooLarge;

        return await CheckSizeByBoundedReadAsync(file, maxFileSize, cancellationToken).ConfigureAwait(false);
    }

    static async Task<SizeCheckOutcome> CheckSizeByBoundedReadAsync(StorageFile file, long maxFileSize, CancellationToken cancellationToken)
    {
        try
        {
            await using Stream? stream = await OpenReadWithCancellationAsync(file, cancellationToken).ConfigureAwait(false);
            if (stream is null || !stream.CanRead)
                return SizeCheckOutcome.Unreadable;

            if (stream.CanSeek)
            {
                try
                {
                    long length = stream.Length;
                    long position = stream.Position;
                    if (length >= 0 && position >= 0 && position <= length)
                    {
                        long remaining = length - position;
                        return remaining <= maxFileSize ? SizeCheckOutcome.Valid : SizeCheckOutcome.TooLarge;
                    }
                }
                catch (NotSupportedException)
                {
                    // Fall through to safe bounded reading if Length/Position is unsupported despite CanSeek.
                }
            }

            int rentSize = (int)Math.Min(MaxReadChunkSize, maxFileSize == long.MaxValue ? MaxReadChunkSize : maxFileSize + 1L);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(rentSize);
            try
            {
                long totalRead = 0;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    long remainingToLimit = maxFileSize - totalRead;
                    int toRead = remainingToLimit >= MaxReadChunkSize
                        ? MaxReadChunkSize
                        : (int)Math.Min(MaxReadChunkSize, remainingToLimit + 1L);
                    if (toRead > buffer.Length)
                        toRead = buffer.Length;

                    int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                    if (read < 0)
                        return SizeCheckOutcome.Unreadable;
                    if (read == 0)
                        return SizeCheckOutcome.Valid;
                    if (read > remainingToLimit)
                        return SizeCheckOutcome.TooLarge;

                    totalRead += read;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return SizeCheckOutcome.Unreadable;
        }
    }

    static async Task<long> GetSizeWithCancellationAsync(StorageFile file, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<long> sizeTask = file.GetSizeAsync();
        if (!cancellationToken.CanBeCanceled || sizeTask.IsCompleted)
            return await sizeTask.ConfigureAwait(false);

        try
        {
            return await sizeTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = sizeTask.ContinueWith(
                static t => { _ = t.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    static async Task<Stream?> OpenReadWithCancellationAsync(StorageFile file, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<Stream> openTask = file.OpenReadAsync();
        if (!cancellationToken.CanBeCanceled || openTask.IsCompleted)
            return await openTask.ConfigureAwait(false);

        try
        {
            return await openTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = openTask.ContinueWith(
                static t =>
                {
                    if (t.Status == TaskStatus.RanToCompletion)
                        t.Result?.Dispose();
                    else
                        _ = t.Exception;
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    static string ExtractFileName(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        int sep = value!.LastIndexOfAny(s_pathSeparators);
        return sep >= 0 ? value.Substring(sep + 1) : value;
    }

    static string ResolveFileName(StorageFile file)
    {
        string name = ExtractFileName(file.Name);
        if (name.Length > 0) return name;
        return ExtractFileName(file.Path);
    }

    static readonly char[] s_pathSeparators = { '/', '\\' };

    sealed class ParsedAccept
    {
        public static readonly ParsedAccept Unrestricted = new(
            isUnrestricted: true,
            matchesNothing: false,
            filterName: "Allowed files",
            exactExtensions: Array.Empty<string>(),
            exactMimes: null,
            mimeWildcardPrefixes: Array.Empty<string>(),
            pickerPatterns: Array.Empty<string>(),
            pickerMimeTypes: Array.Empty<string>(),
            pickerAppleUtis: Array.Empty<string>());

        public static readonly ParsedAccept None = new(
            isUnrestricted: false,
            matchesNothing: true,
            filterName: "Allowed files",
            exactExtensions: Array.Empty<string>(),
            exactMimes: null,
            mimeWildcardPrefixes: Array.Empty<string>(),
            pickerPatterns: Array.Empty<string>(),
            pickerMimeTypes: Array.Empty<string>(),
            pickerAppleUtis: Array.Empty<string>());

        readonly string[] _exactExtensions;
        readonly HashSet<string>? _exactMimes;
        readonly string[] _mimeWildcardPrefixes;

        public ParsedAccept(
            bool isUnrestricted,
            bool matchesNothing,
            string filterName,
            string[] exactExtensions,
            HashSet<string>? exactMimes,
            string[] mimeWildcardPrefixes,
            string[] pickerPatterns,
            string[] pickerMimeTypes,
            string[] pickerAppleUtis)
        {
            IsUnrestricted = isUnrestricted;
            MatchesNothing = matchesNothing;
            FilterName = filterName;
            _exactExtensions = exactExtensions;
            _exactMimes = exactMimes;
            _mimeWildcardPrefixes = mimeWildcardPrefixes;
            PickerPatterns = pickerPatterns;
            PickerMimeTypes = pickerMimeTypes;
            PickerAppleUtis = pickerAppleUtis;
        }

        public bool IsUnrestricted { get; }
        public bool MatchesNothing { get; }
        public string FilterName { get; }
        public string[] PickerPatterns { get; }
        public string[] PickerMimeTypes { get; }
        public string[] PickerAppleUtis { get; }

        public bool Matches(StorageFile file)
        {
            if (IsUnrestricted) return true;
            if (MatchesNothing) return false;

            string fileName = ResolveFileName(file);
            string? simpleExt = fileName.Length > 0 ? ExtractSimpleExtension(fileName) : null;
            string? contentType = NormalizeContentType(file.ContentType);

            if (fileName.Length > 0)
            {
                for (int i = 0; i < _exactExtensions.Length; i++)
                {
                    if (fileName.EndsWith(_exactExtensions[i], StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            if (contentType is not null)
            {
                if (MatchesMimeRules(contentType))
                    return true;

                // For extensionless files (e.g. clipboard or content-URI blobs), fall back to
                // extensions associated with the platform-reported ContentType.
                if (simpleExt is null && _exactExtensions.Length > 0)
                {
                    IReadOnlyList<string> contentTypeExts = MimeRegistry.GetExtensionsForMime(contentType);
                    for (int e = 0; e < contentTypeExts.Count; e++)
                    {
                        for (int i = 0; i < _exactExtensions.Length; i++)
                        {
                            if (string.Equals(contentTypeExts[e], _exactExtensions[i], StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                }
            }

            if (simpleExt is not null && ((_exactMimes is not null && _exactMimes.Count > 0) || _mimeWildcardPrefixes.Length > 0))
            {
                if (MimeRegistry.TryGetMimes(simpleExt, out string[]? mimes))
                {
                    for (int i = 0; i < mimes.Length; i++)
                    {
                        if (MatchesMimeRules(mimes[i]))
                            return true;
                    }
                }
            }

            return false;
        }

        bool MatchesMimeRules(string mime)
        {
            if (_exactMimes is not null && _exactMimes.Contains(mime))
                return true;

            for (int p = 0; p < _mimeWildcardPrefixes.Length; p++)
            {
                if (mime.StartsWith(_mimeWildcardPrefixes[p], StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        static string? NormalizeContentType(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string token = raw!.Trim();
            int semi = token.IndexOf(';');
            if (semi >= 0) token = token.Substring(0, semi).Trim();
            if (!TryNormalizeMime(token, out string typePart, out string subtypePart) || subtypePart == "*")
                return null;
            return typePart + "/" + subtypePart;
        }

        static string? ExtractSimpleExtension(string fileName)
        {
            int dot = fileName.LastIndexOf('.');
            if (dot < 0 || dot == fileName.Length - 1) return null;
            return fileName.Substring(dot);
        }
    }

    static ParsedAccept ParseAccept(string? accept)
    {
        if (string.IsNullOrWhiteSpace(accept))
            return ParsedAccept.Unrestricted;

        string[] rawTokens = accept!.Split(',');

        var exactExtSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exactExtensions = new List<string>();
        var exactMimes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wildcardPrefixSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wildcardPrefixes = new List<string>();

        var patternSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pickerPatterns = new List<string>();
        var mimeSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pickerMimes = new List<string>();
        var utiSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pickerUtis = new List<string>();

        bool sawAnyNonEmptyToken = false;
        bool allTokensHaveExactUti = true;
        int validTokenCount = 0;

        for (int i = 0; i < rawTokens.Length; i++)
        {
            string token = rawTokens[i].Trim();
            if (token.Length == 0) continue;
            sawAnyNonEmptyToken = true;

            if (token == "*" || token == "*.*")
                return ParsedAccept.Unrestricted;

            // Strip optional MIME parameters (e.g. "text/plain; charset=utf-8").
            int semi = token.IndexOf(';');
            if (semi >= 0)
            {
                token = token.Substring(0, semi).Trim();
                if (token.Length == 0) continue;
            }

            if (token == "*/*")
                return ParsedAccept.Unrestricted;

            // Normalize desktop glob "*.ext" to ".ext".
            if (token.StartsWith("*.", StringComparison.Ordinal))
                token = token.Substring(1);

            if (token[0] == '.')
            {
                if (!TryNormalizeExtension(token, out string normalizedExt))
                    continue;

                validTokenCount++;
                allTokensHaveExactUti = false;
                if (exactExtSeen.Add(normalizedExt))
                    exactExtensions.Add(normalizedExt);

                string pattern = "*" + normalizedExt;
                if (patternSeen.Add(pattern))
                    pickerPatterns.Add(pattern);

                continue;
            }

            if (TryNormalizeMime(token, out string typePart, out string subtypePart))
            {
                validTokenCount++;
                string normalizedMime = typePart + "/" + subtypePart;

                if (subtypePart == "*")
                {
                    string prefix = typePart + "/";
                    if (wildcardPrefixSeen.Add(prefix))
                        wildcardPrefixes.Add(prefix);

                    if (mimeSeen.Add(normalizedMime))
                        pickerMimes.Add(normalizedMime);

                    IReadOnlyList<string> exts = MimeRegistry.GetExtensionsForCategory(prefix);
                    for (int e = 0; e < exts.Count; e++)
                    {
                        string pattern = "*" + exts[e];
                        if (patternSeen.Add(pattern))
                            pickerPatterns.Add(pattern);
                    }

                    if (MimeRegistry.TryGetUti(normalizedMime, out string? wildcardUti))
                    {
                        if (utiSeen.Add(wildcardUti!))
                            pickerUtis.Add(wildcardUti!);
                    }
                    else
                    {
                        allTokensHaveExactUti = false;
                    }
                }
                else
                {
                    exactMimes.Add(normalizedMime);

                    if (mimeSeen.Add(normalizedMime))
                        pickerMimes.Add(normalizedMime);

                    IReadOnlyList<string> exts = MimeRegistry.GetExtensionsForMime(normalizedMime);
                    for (int e = 0; e < exts.Count; e++)
                    {
                        string pattern = "*" + exts[e];
                        if (patternSeen.Add(pattern))
                            pickerPatterns.Add(pattern);
                    }

                    if (MimeRegistry.TryGetUti(normalizedMime, out string? mimeUti))
                    {
                        if (utiSeen.Add(mimeUti!))
                            pickerUtis.Add(mimeUti!);
                    }
                    else
                    {
                        allTokensHaveExactUti = false;
                    }
                }
            }
        }

        if (!sawAnyNonEmptyToken)
            return ParsedAccept.Unrestricted;

        if (validTokenCount == 0)
            return ParsedAccept.None;

        string filterName = ResolveFilterName(exactExtensions.Count, exactMimes.Count, wildcardPrefixes);

        return new ParsedAccept(
            isUnrestricted: false,
            matchesNothing: false,
            filterName: filterName,
            exactExtensions: exactExtensions.ToArray(),
            exactMimes: exactMimes.Count > 0 ? exactMimes : null,
            mimeWildcardPrefixes: wildcardPrefixes.ToArray(),
            pickerPatterns: pickerPatterns.ToArray(),
            pickerMimeTypes: pickerMimes.ToArray(),
            pickerAppleUtis: allTokensHaveExactUti ? pickerUtis.ToArray() : Array.Empty<string>());
    }

    static string ResolveFilterName(int exactExtensionCount, int exactMimeCount, List<string> wildcardPrefixes)
    {
        if (exactExtensionCount == 0 && exactMimeCount == 0 && wildcardPrefixes.Count == 1)
        {
            return wildcardPrefixes[0] switch
            {
                "image/" => "Images",
                "audio/" => "Audio",
                "video/" => "Video",
                "text/" => "Text",
                _ => "Allowed files",
            };
        }

        return "Allowed files";
    }

    static bool TryNormalizeExtension(string raw, out string normalized)
    {
        normalized = string.Empty;
        if (raw.Length < 2 || raw[0] != '.' || raw[raw.Length - 1] == '.')
            return false;

        bool prevDot = false;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '.')
            {
                if (prevDot) return false;
                prevDot = true;
                continue;
            }
            prevDot = false;

            if (!(char.IsLetterOrDigit(c) || c == '+' || c == '-' || c == '_'))
                return false;
        }

        normalized = raw.ToLowerInvariant();
        return true;
    }

    static bool TryNormalizeMime(string raw, out string typePart, out string subtypePart)
    {
        typePart = string.Empty;
        subtypePart = string.Empty;

        int slash = raw.IndexOf('/');
        if (slash <= 0 || slash == raw.Length - 1 || raw.IndexOf('/', slash + 1) >= 0)
            return false;

        string type = raw.Substring(0, slash);
        string subtype = raw.Substring(slash + 1);

        if (!IsValidMimeToken(type))
            return false;

        if (subtype != "*" && !IsValidMimeToken(subtype))
            return false;

        typePart = type.ToLowerInvariant();
        subtypePart = subtype.ToLowerInvariant();
        return true;
    }

    static bool IsValidMimeToken(string token)
    {
        if (token.Length == 0) return false;
        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            bool ok = (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c is '!' or '#' or '$' or '&' or '-' or '^' or '_' or '.' or '+';
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>
    /// Built-in bidirectional mapping between common file extensions, MIME types (including common aliases),
    /// and Apple Uniform Type Identifiers so validation and picker filters remain consistent with zero external dependencies.
    /// </summary>
    static class MimeRegistry
    {
        static readonly Dictionary<string, string[]> s_extToMimes = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, List<string>> s_mimeToExts = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, List<string>> s_categoryToExts = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string> s_mimeToUti = new(StringComparer.OrdinalIgnoreCase)
        {
            ["image/*"] = "public.image",
            ["image/png"] = "public.png",
            ["image/jpeg"] = "public.jpeg",
            ["image/pjpeg"] = "public.jpeg",
            ["image/gif"] = "com.compuserve.gif",
            ["image/webp"] = "org.webmproject.webp",
            ["image/bmp"] = "com.microsoft.bmp",
            ["image/svg+xml"] = "public.svg-image",
            ["image/tiff"] = "public.tiff",
            ["image/heic"] = "public.heic",
            ["image/heif"] = "public.heif",
            ["image/x-icon"] = "com.microsoft.ico",
            ["image/vnd.microsoft.icon"] = "com.microsoft.ico",
            ["text/*"] = "public.text",
            ["text/plain"] = "public.plain-text",
            ["text/html"] = "public.html",
            ["text/csv"] = "public.comma-separated-values-text",
            ["text/markdown"] = "net.daringfireball.markdown",
            ["application/json"] = "public.json",
            ["application/xml"] = "public.xml",
            ["text/xml"] = "public.xml",
            ["application/pdf"] = "com.adobe.pdf",
            ["application/zip"] = "public.zip-archive",
            ["application/x-zip-compressed"] = "public.zip-archive",
            ["application/gzip"] = "org.gnu.gnu-zip-archive",
            ["application/x-gzip"] = "org.gnu.gnu-zip-archive",
            ["audio/*"] = "public.audio",
            ["audio/mpeg"] = "public.mp3",
            ["audio/wav"] = "com.microsoft.waveform-audio",
            ["audio/x-wav"] = "com.microsoft.waveform-audio",
            ["audio/wave"] = "com.microsoft.waveform-audio",
            ["video/*"] = "public.movie",
            ["video/mp4"] = "public.mpeg-4",
            ["video/quicktime"] = "com.apple.quicktime-movie",
        };

        static MimeRegistry()
        {
            // Images
            Register(".png", "image/png");
            Register(".apng", "image/apng");
            Register(".jpg", "image/jpeg", "image/pjpeg");
            Register(".jpeg", "image/jpeg", "image/pjpeg");
            Register(".jpe", "image/jpeg", "image/pjpeg");
            Register(".jfif", "image/jpeg", "image/pjpeg");
            Register(".gif", "image/gif");
            Register(".webp", "image/webp");
            Register(".bmp", "image/bmp");
            Register(".dib", "image/bmp");
            Register(".svg", "image/svg+xml");
            Register(".svgz", "image/svg+xml");
            Register(".ico", "image/x-icon", "image/vnd.microsoft.icon");
            Register(".cur", "image/x-icon");
            Register(".tif", "image/tiff");
            Register(".tiff", "image/tiff");
            Register(".avif", "image/avif");
            Register(".heic", "image/heic");
            Register(".heif", "image/heif");
            Register(".jxl", "image/jxl");
            Register(".jp2", "image/jp2");
            Register(".icns", "image/icns");
            Register(".psd", "image/vnd.adobe.photoshop");

            // Text & Web
            Register(".txt", "text/plain");
            Register(".text", "text/plain");
            Register(".log", "text/plain");
            Register(".ini", "text/plain");
            Register(".cfg", "text/plain");
            Register(".conf", "text/plain");
            Register(".md", "text/markdown");
            Register(".markdown", "text/markdown");
            Register(".csv", "text/csv");
            Register(".tsv", "text/tab-separated-values");
            Register(".htm", "text/html");
            Register(".html", "text/html");
            Register(".css", "text/css");
            Register(".js", "text/javascript", "application/javascript", "application/x-javascript");
            Register(".mjs", "text/javascript", "application/javascript");
            Register(".cjs", "text/javascript", "application/javascript");
            Register(".ts", "text/typescript", "application/typescript");
            Register(".mts", "text/typescript", "application/typescript");
            Register(".cts", "text/typescript", "application/typescript");
            Register(".xml", "application/xml", "text/xml");
            Register(".yaml", "application/yaml", "text/yaml", "text/x-yaml", "application/x-yaml");
            Register(".yml", "application/yaml", "text/yaml", "text/x-yaml", "application/x-yaml");
            Register(".rtf", "application/rtf", "text/rtf");
            Register(".ics", "text/calendar");
            Register(".vcf", "text/vcard");
            Register(".vtt", "text/vtt");

            // Documents & Data
            Register(".pdf", "application/pdf");
            Register(".json", "application/json", "text/json");
            Register(".wasm", "application/wasm");
            Register(".doc", "application/msword");
            Register(".docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
            Register(".xls", "application/vnd.ms-excel");
            Register(".xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            Register(".ppt", "application/vnd.ms-powerpoint");
            Register(".pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation");
            Register(".odt", "application/vnd.oasis.opendocument.text");
            Register(".ods", "application/vnd.oasis.opendocument.spreadsheet");
            Register(".odp", "application/vnd.oasis.opendocument.presentation");
            Register(".epub", "application/epub+zip");

            // Archives
            Register(".zip", "application/zip", "application/x-zip-compressed");
            Register(".gz", "application/gzip", "application/x-gzip");
            Register(".gzip", "application/gzip", "application/x-gzip");
            Register(".tar", "application/x-tar");
            Register(".7z", "application/x-7z-compressed");
            Register(".rar", "application/vnd.rar", "application/x-rar-compressed");
            Register(".bz2", "application/x-bzip2");
            Register(".xz", "application/x-xz");
            Register(".zst", "application/zstd");

            // Audio
            Register(".mp3", "audio/mpeg");
            Register(".wav", "audio/wav", "audio/x-wav", "audio/wave");
            Register(".ogg", "audio/ogg");
            Register(".oga", "audio/ogg");
            Register(".opus", "audio/opus");
            Register(".m4a", "audio/mp4", "audio/x-m4a");
            Register(".aac", "audio/aac");
            Register(".flac", "audio/flac");
            Register(".weba", "audio/webm");
            Register(".mid", "audio/midi", "audio/x-midi");
            Register(".midi", "audio/midi", "audio/x-midi");
            Register(".aif", "audio/aiff", "audio/x-aiff");
            Register(".aiff", "audio/aiff", "audio/x-aiff");

            // Video
            Register(".mp4", "video/mp4");
            Register(".m4v", "video/mp4");
            Register(".mov", "video/quicktime");
            Register(".qt", "video/quicktime");
            Register(".webm", "video/webm");
            Register(".mkv", "video/x-matroska");
            Register(".avi", "video/x-msvideo", "video/avi");
            Register(".wmv", "video/x-ms-wmv");
            Register(".flv", "video/x-flv");
            Register(".ogv", "video/ogg");
            Register(".mpeg", "video/mpeg");
            Register(".mpg", "video/mpeg");
            Register(".3gp", "video/3gpp");

            // Fonts
            Register(".ttf", "font/ttf", "application/x-font-ttf");
            Register(".otf", "font/otf", "application/x-font-otf");
            Register(".woff", "font/woff", "application/font-woff");
            Register(".woff2", "font/woff2");
        }

        static void Register(string ext, params string[] mimes)
        {
            s_extToMimes[ext] = mimes;
            for (int i = 0; i < mimes.Length; i++)
            {
                string mime = mimes[i];
                if (!s_mimeToExts.TryGetValue(mime, out List<string>? list))
                {
                    list = new List<string>();
                    s_mimeToExts[mime] = list;
                }
                if (!list.Contains(ext))
                    list.Add(ext);

                int slash = mime.IndexOf('/');
                if (slash > 0)
                {
                    string prefix = mime.Substring(0, slash + 1);
                    if (!s_categoryToExts.TryGetValue(prefix, out List<string>? catList))
                    {
                        catList = new List<string>();
                        s_categoryToExts[prefix] = catList;
                    }
                    if (!catList.Contains(ext))
                        catList.Add(ext);
                }
            }
        }

        public static bool TryGetMimes(string ext, [NotNullWhen(true)] out string[]? mimes) =>
            s_extToMimes.TryGetValue(ext, out mimes);

        public static IReadOnlyList<string> GetExtensionsForMime(string mime) =>
            s_mimeToExts.TryGetValue(mime, out List<string>? list) ? list : Array.Empty<string>();

        public static IReadOnlyList<string> GetExtensionsForCategory(string prefix) =>
            s_categoryToExts.TryGetValue(prefix, out List<string>? list) ? list : Array.Empty<string>();

        public static bool TryGetUti(string mime, [NotNullWhen(true)] out string? uti) =>
            s_mimeToUti.TryGetValue(mime, out uti);
    }
}
