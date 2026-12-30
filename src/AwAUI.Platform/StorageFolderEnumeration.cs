using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Platform;

/// <summary>
/// 系统拖放本地路径的轻量分类辅助：只检查顶层路径是否为已存在的目录，不做递归枚举或文件内容读取。
/// 不存在的路径（含单元测试的虚拟 <see cref="StorageFile.Path"/>）保持归入普通文件。
/// </summary>
public static class StorageTransferPaths
{
    static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>判断路径是否指向一个已存在的本地目录；无效或无权限路径安全返回 false。</summary>
    public static bool IsExistingDirectory(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>去除目录路径末尾多余的分隔符，同时保留 POSIX 根目录 <c>/</c>、Windows 盘符根 <c>C:\</c> 与 UNC 前缀。</summary>
    public static string TrimTrailingDirectorySeparators(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= 1) return path;
        int end = path.Length;
        while (end > 1 && (path[end - 1] == '/' || path[end - 1] == '\\'))
        {
            if (end == 3 && path[1] == ':') break;
            if (end == 2 && path[0] == '\\' && path[1] == '\\') break;
            end--;
        }
        return end == path.Length ? path : path.Substring(0, end);
    }

    /// <summary>
    /// 将本地路径按顺序分离为普通文件与目录并去重。目录仅进入 <paramref name="folders"/>，不作为普通文件进入 <paramref name="files"/>。
    /// </summary>
    public static void ClassifyLocalPaths(
        IEnumerable<string> paths,
        Func<string, StorageFile> fileFactory,
        Func<string, StorageFolder> folderFactory,
        out IReadOnlyList<StorageFile> files,
        out IReadOnlyList<StorageFolder> folders,
        Func<string, bool>? isDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(fileFactory);
        ArgumentNullException.ThrowIfNull(folderFactory);

        var checkDirectory = isDirectory ?? IsExistingDirectory;
        List<StorageFile>? fileList = null;
        List<StorageFolder>? folderList = null;
        HashSet<string>? seenFiles = null;
        HashSet<string>? seenFolders = null;

        foreach (string rawPath in paths)
        {
            if (string.IsNullOrEmpty(rawPath)) continue;

            bool isDir;
            try
            {
                isDir = checkDirectory(rawPath);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                isDir = false;
            }

            if (isDir)
            {
                string folderPath = TrimTrailingDirectorySeparators(rawPath);
                seenFolders ??= new HashSet<string>(PathComparer);
                if (!seenFolders.Add(folderPath)) continue;
                folderList ??= new List<StorageFolder>();
                folderList.Add(folderFactory(folderPath));
            }
            else
            {
                seenFiles ??= new HashSet<string>(PathComparer);
                if (!seenFiles.Add(rawPath)) continue;
                fileList ??= new List<StorageFile>();
                fileList.Add(fileFactory(rawPath));
            }
        }

        files = fileList is { Count: > 0 } ? fileList : Array.Empty<StorageFile>();
        folders = folderList is { Count: > 0 } ? folderList : Array.Empty<StorageFolder>();
    }
}

/// <summary>递归枚举 <see cref="StorageFolder"/> 时的边界与安全选项。</summary>
public sealed class FolderEnumerationOptions
{
    public const int DefaultMaxFiles = 10_000;
    public const int DefaultMaxDepth = 32;
    public const int DefaultMaxFolders = 4_096;

    /// <summary>默认安全配置（最多 10000 文件、最大深度 32、最多 4096 目录、跳过符号链接）。</summary>
    public static FolderEnumerationOptions Default { get; } = new();

    /// <summary>最多收集的文件数（0 表示不收集任何文件）。</summary>
    public int MaxFiles { get; init; } = DefaultMaxFiles;

    /// <summary>最大递归深度：0 表示仅枚举根目录的直接子文件，不进入子目录。</summary>
    public int MaxDepth { get; init; } = DefaultMaxDepth;

    /// <summary>最多访问的目录数（含根目录），防止海量空目录消耗资源。</summary>
    public int MaxFolders { get; init; } = DefaultMaxFolders;

    /// <summary>
    /// 是否跟随符号链接（默认 false：跳过符号链接目录与符号链接文件）。
    /// 即使为 true，仍会检测并跳过目录循环。
    /// </summary>
    public bool FollowSymlinks { get; init; }

    internal void Validate()
    {
        if (MaxFiles < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxFiles), MaxFiles, "MaxFiles cannot be negative.");
        if (MaxDepth < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxDepth), MaxDepth, "MaxDepth cannot be negative.");
        if (MaxFolders < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxFolders), MaxFolders, "MaxFolders cannot be negative.");
    }
}

/// <summary>递归枚举得到的一个文件及其 POSIX 风格相对路径与深度。</summary>
public sealed class EnumeratedStorageFile
{
    public EnumeratedStorageFile(StorageFile file, string relativePath, int depth)
    {
        File = file ?? throw new ArgumentNullException(nameof(file));
        RelativePath = relativePath ?? throw new ArgumentNullException(nameof(relativePath));
        Depth = depth;
    }

    public StorageFile File { get; }
    public string RelativePath { get; }
    public int Depth { get; }
}

/// <summary>递归枚举目录的结果：包含收集到的文件、截断原因与跳过计数。</summary>
public sealed class FolderEnumerationResult
{
    public static FolderEnumerationResult Empty { get; } = new(
        Array.Empty<StorageFile>(),
        Array.Empty<EnumeratedStorageFile>(),
        visitedFolders: 0,
        skippedSymlinks: 0,
        skippedCycles: 0,
        fileLimitReached: false,
        depthLimitReached: false,
        folderLimitReached: false);

    public FolderEnumerationResult(
        IReadOnlyList<StorageFile> files,
        IReadOnlyList<EnumeratedStorageFile> entries,
        int visitedFolders,
        int skippedSymlinks,
        int skippedCycles,
        bool fileLimitReached,
        bool depthLimitReached,
        bool folderLimitReached)
    {
        Files = files ?? throw new ArgumentNullException(nameof(files));
        Entries = entries ?? throw new ArgumentNullException(nameof(entries));
        VisitedFolders = visitedFolders;
        SkippedSymlinks = skippedSymlinks;
        SkippedCycles = skippedCycles;
        FileLimitReached = fileLimitReached;
        DepthLimitReached = depthLimitReached;
        FolderLimitReached = folderLimitReached;
    }

    /// <summary>收集到的全部文件。</summary>
    public IReadOnlyList<StorageFile> Files { get; }

    /// <summary>带相对路径与深度信息的条目列表，与 <see cref="Files"/> 一一对应。</summary>
    public IReadOnlyList<EnumeratedStorageFile> Entries { get; }

    /// <summary>实际进入并枚举的目录数量。</summary>
    public int VisitedFolders { get; }

    /// <summary>被跳过的符号链接数量（含符号链接目录与符号链接文件）。</summary>
    public int SkippedSymlinks { get; }

    /// <summary>因目录循环或重复目录而被跳过的数量。</summary>
    public int SkippedCycles { get; }

    /// <summary>是否因触及 <see cref="FolderEnumerationOptions.MaxFiles"/> 而停止收集。</summary>
    public bool FileLimitReached { get; }

    /// <summary>是否因触及 <see cref="FolderEnumerationOptions.MaxDepth"/> 而跳过更深子目录。</summary>
    public bool DepthLimitReached { get; }

    /// <summary>是否因触及 <see cref="FolderEnumerationOptions.MaxFolders"/> 而停止访问更多目录。</summary>
    public bool FolderLimitReached { get; }

    /// <summary>是否因任一上限导致未能完整枚举全部内容。</summary>
    public bool IsTruncated => FileLimitReached || DepthLimitReached || FolderLimitReached;
}

/// <summary>
/// <see cref="StorageFolder"/> 与 <see cref="DataTransfer"/> 的有界递归枚举扩展：
/// 支持文件数/深度/目录数上限、取消令牌、符号链接过滤以及基于规范路径与对象引用的循环检测。
/// </summary>
public static class StorageFolderEnumeration
{
    const int MaxSymlinkHops = 40;

    static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>递归枚举单个目录下的文件；相对路径以该目录为根（不含根目录自身名称）。</summary>
    public static Task<FolderEnumerationResult> EnumerateFilesRecursiveAsync(
        this StorageFolder folder,
        FolderEnumerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return EnumerateCoreAsync(
            directFiles: null,
            rootFolders: new[] { folder },
            includeRootFolderName: false,
            options ?? FolderEnumerationOptions.Default,
            cancellationToken);
    }

    /// <summary>递归枚举多个目录下的文件；每个文件的相对路径以各自根目录名称作为前缀以避免重名冲突。</summary>
    public static Task<FolderEnumerationResult> EnumerateFilesRecursiveAsync(
        this IEnumerable<StorageFolder> folders,
        FolderEnumerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return EnumerateCoreAsync(
            directFiles: null,
            rootFolders: folders,
            includeRootFolderName: true,
            options ?? FolderEnumerationOptions.Default,
            cancellationToken);
    }

    /// <summary>
    /// 将 <see cref="DataTransfer.Files"/> 与 <see cref="DataTransfer.Folders"/> 统一展开为去重后的文件列表。
    /// 直接拖入的文件排在前面，随后递归展开所有目录；共享同一份上限与取消令牌。
    /// </summary>
    public static Task<FolderEnumerationResult> EnumerateAllFilesAsync(
        this DataTransfer data,
        FolderEnumerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        return EnumerateCoreAsync(
            directFiles: data.Files,
            rootFolders: data.Folders,
            includeRootFolderName: true,
            options ?? FolderEnumerationOptions.Default,
            cancellationToken);
    }

    static async Task<FolderEnumerationResult> EnumerateCoreAsync(
        IReadOnlyList<StorageFile>? directFiles,
        IEnumerable<StorageFolder>? rootFolders,
        bool includeRootFolderName,
        FolderEnumerationOptions options,
        CancellationToken cancellationToken)
    {
        options.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        var files = new List<StorageFile>();
        var entries = new List<EnumeratedStorageFile>();
        var seenFileRefs = new HashSet<StorageFile>(ReferenceEqualityComparer.Instance);
        var seenFilePaths = new HashSet<string>(PathComparer);
        var visitedFolderRefs = new HashSet<StorageFolder>(ReferenceEqualityComparer.Instance);
        var visitedFolderPaths = new HashSet<string>(PathComparer);
        var canonicalCache = new Dictionary<string, string>(PathComparer);
        var queue = new Queue<(StorageFolder Folder, string Prefix, int Depth)>();

        int visitedFolders = 0;
        int skippedSymlinks = 0;
        int skippedCycles = 0;
        bool fileLimitReached = false;
        bool depthLimitReached = false;
        bool folderLimitReached = false;

        if (directFiles is { Count: > 0 })
        {
            for (int i = 0; i < directFiles.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                StorageFile? file = directFiles[i];
                if (file is null) continue;

                string path = file.Path;
                if (StorageTransferPaths.IsExistingDirectory(path)) continue;

                if (!options.FollowSymlinks && IsSymbolicLink(path, isDirectory: false))
                {
                    skippedSymlinks++;
                    continue;
                }

                if (!TryMarkFileSeen(file, path, seenFileRefs, seenFilePaths, canonicalCache))
                    continue;

                if (files.Count >= options.MaxFiles)
                {
                    fileLimitReached = true;
                    break;
                }

                files.Add(file);
                entries.Add(new EnumeratedStorageFile(file, ResolveSegmentName(file.Name, path), depth: 0));
            }
        }

        if (!fileLimitReached && rootFolders is not null)
        {
            foreach (StorageFolder? root in rootFolders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (root is null) continue;

                if (!TryPrepareFolder(root, options.FollowSymlinks, visitedFolderRefs, visitedFolderPaths, canonicalCache,
                        ref skippedSymlinks, ref skippedCycles))
                {
                    continue;
                }

                string prefix = includeRootFolderName ? ResolveSegmentName(root.Name, root.Path) : string.Empty;
                queue.Enqueue((root, prefix, 0));
            }
        }

        while (!fileLimitReached && queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (visitedFolders >= options.MaxFolders)
            {
                folderLimitReached = true;
                break;
            }

            var (current, prefix, depth) = queue.Dequeue();
            visitedFolders++;

            IReadOnlyList<StorageFile> childFiles = await SafeGetFilesAsync(current, cancellationToken).ConfigureAwait(false);
            for (int i = 0; i < childFiles.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                StorageFile? file = childFiles[i];
                if (file is null) continue;

                string path = file.Path;
                if (StorageTransferPaths.IsExistingDirectory(path)) continue;

                if (!options.FollowSymlinks && IsSymbolicLink(path, isDirectory: false))
                {
                    skippedSymlinks++;
                    continue;
                }

                if (!TryMarkFileSeen(file, path, seenFileRefs, seenFilePaths, canonicalCache))
                    continue;

                if (files.Count >= options.MaxFiles)
                {
                    fileLimitReached = true;
                    break;
                }

                string relativePath = CombineRelativePath(prefix, ResolveSegmentName(file.Name, path));
                files.Add(file);
                entries.Add(new EnumeratedStorageFile(file, relativePath, depth));
            }

            if (fileLimitReached) break;

            IReadOnlyList<StorageFolder> childFolders = await SafeGetFoldersAsync(current, cancellationToken).ConfigureAwait(false);
            if (childFolders.Count == 0) continue;

            if (depth >= options.MaxDepth)
            {
                for (int i = 0; i < childFolders.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    StorageFolder? child = childFolders[i];
                    if (child is null) continue;
                    if (!options.FollowSymlinks && IsSymbolicLink(child.Path, isDirectory: true))
                    {
                        skippedSymlinks++;
                        continue;
                    }
                    depthLimitReached = true;
                    break;
                }
                continue;
            }

            for (int i = 0; i < childFolders.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                StorageFolder? child = childFolders[i];
                if (child is null) continue;

                if (!TryPrepareFolder(child, options.FollowSymlinks, visitedFolderRefs, visitedFolderPaths, canonicalCache,
                        ref skippedSymlinks, ref skippedCycles))
                {
                    continue;
                }

                string childPrefix = CombineRelativePath(prefix, ResolveSegmentName(child.Name, child.Path));
                queue.Enqueue((child, childPrefix, depth + 1));
            }
        }

        if (files.Count == 0
            && visitedFolders == 0
            && skippedSymlinks == 0
            && skippedCycles == 0
            && !fileLimitReached
            && !depthLimitReached
            && !folderLimitReached)
        {
            return FolderEnumerationResult.Empty;
        }

        return new FolderEnumerationResult(
            files.Count == 0 ? Array.Empty<StorageFile>() : files,
            entries.Count == 0 ? Array.Empty<EnumeratedStorageFile>() : entries,
            visitedFolders,
            skippedSymlinks,
            skippedCycles,
            fileLimitReached,
            depthLimitReached,
            folderLimitReached);
    }

    static bool TryPrepareFolder(
        StorageFolder folder,
        bool followSymlinks,
        HashSet<StorageFolder> visitedRefs,
        HashSet<string> visitedPaths,
        Dictionary<string, string> canonicalCache,
        ref int skippedSymlinks,
        ref int skippedCycles)
    {
        string path = folder.Path;
        if (!followSymlinks && IsSymbolicLink(path, isDirectory: true))
        {
            skippedSymlinks++;
            return false;
        }

        if (!visitedRefs.Add(folder))
        {
            skippedCycles++;
            return false;
        }

        if (!string.IsNullOrEmpty(path))
        {
            string key = ResolveCanonicalPath(path, canonicalCache, isDirectory: true);
            if (!visitedPaths.Add(key))
            {
                skippedCycles++;
                return false;
            }
        }

        return true;
    }

    static bool TryMarkFileSeen(
        StorageFile file,
        string path,
        HashSet<StorageFile> seenRefs,
        HashSet<string> seenPaths,
        Dictionary<string, string> canonicalCache)
    {
        if (!seenRefs.Add(file))
            return false;

        if (!string.IsNullOrEmpty(path))
        {
            string key = ResolveCanonicalPath(path, canonicalCache, isDirectory: false);
            if (!seenPaths.Add(key))
                return false;
        }

        return true;
    }

    static async Task<IReadOnlyList<StorageFile>> SafeGetFilesAsync(StorageFolder folder, CancellationToken cancellationToken)
    {
        try
        {
            var result = await AwaitWithCancellationAsync(folder.GetFilesAsync(), cancellationToken).ConfigureAwait(false);
            return result ?? Array.Empty<StorageFile>();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Array.Empty<StorageFile>();
        }
    }

    static async Task<IReadOnlyList<StorageFolder>> SafeGetFoldersAsync(StorageFolder folder, CancellationToken cancellationToken)
    {
        try
        {
            var result = await AwaitWithCancellationAsync(folder.GetFoldersAsync(), cancellationToken).ConfigureAwait(false);
            return result ?? Array.Empty<StorageFolder>();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Array.Empty<StorageFolder>();
        }
    }

    static async Task<T> AwaitWithCancellationAsync<T>(Task<T> task, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!cancellationToken.CanBeCanceled || task.IsCompleted)
            return await task.ConfigureAwait(false);

        try
        {
            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = task.ContinueWith(
                static t => { _ = t.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    internal static bool IsSymbolicLink(string? path, bool isDirectory)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            string trimmed = StorageTransferPaths.TrimTrailingDirectorySeparators(path!);
            FileSystemInfo info = isDirectory ? new DirectoryInfo(trimmed) : new FileInfo(trimmed);
            if (info.LinkTarget is not null) return true;
            return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0 && TryHasLinkTarget(trimmed, isDirectory);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    static bool TryHasLinkTarget(string path, bool isDirectory)
    {
        try
        {
            FileSystemInfo? target = isDirectory
                ? Directory.ResolveLinkTarget(path, returnFinalTarget: false)
                : File.ResolveLinkTarget(path, returnFinalTarget: false);
            return target is not null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    static string ResolveCanonicalPath(string path, Dictionary<string, string> cache, bool isDirectory)
    {
        string trimmed = StorageTransferPaths.TrimTrailingDirectorySeparators(path);
        if (cache.TryGetValue(trimmed, out string? cached))
            return cached;

        string normalized = trimmed;
        try
        {
            normalized = StorageTransferPaths.TrimTrailingDirectorySeparators(Path.GetFullPath(trimmed));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            cache[trimmed] = trimmed;
            return trimmed;
        }

        if (cache.TryGetValue(normalized, out cached))
        {
            cache[trimmed] = cached;
            return cached;
        }

        bool exists = false;
        try
        {
            exists = isDirectory ? Directory.Exists(normalized) : File.Exists(normalized);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            exists = false;
        }

        string resolved = exists
            ? ResolveExistingPath(normalized, cache, isDirectory, MaxSymlinkHops)
            : normalized;

        cache[normalized] = resolved;
        cache[trimmed] = resolved;
        return resolved;
    }

    static string ResolveExistingPath(string fullPath, Dictionary<string, string> cache, bool isDirectory, int remainingHops)
    {
        if (cache.TryGetValue(fullPath, out string? cached))
            return cached;
        if (remainingHops <= 0)
            return fullPath;

        string? parent;
        try
        {
            parent = Path.GetDirectoryName(fullPath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return fullPath;
        }

        string candidate = fullPath;
        if (!string.IsNullOrEmpty(parent))
        {
            string trimmedParent = StorageTransferPaths.TrimTrailingDirectorySeparators(parent!);
            if (!PathComparer.Equals(trimmedParent, fullPath))
            {
                string resolvedParent = ResolveExistingPath(trimmedParent, cache, isDirectory: true, remainingHops);
                string leaf = Path.GetFileName(fullPath);
                if (!string.IsNullOrEmpty(leaf))
                    candidate = StorageTransferPaths.TrimTrailingDirectorySeparators(Path.Combine(resolvedParent, leaf));
            }
        }

        try
        {
            FileSystemInfo? target = isDirectory
                ? Directory.ResolveLinkTarget(candidate, returnFinalTarget: true)
                : File.ResolveLinkTarget(candidate, returnFinalTarget: true);
            if (target is not null && !string.IsNullOrEmpty(target.FullName))
            {
                string targetPath = StorageTransferPaths.TrimTrailingDirectorySeparators(target.FullName);
                if (!PathComparer.Equals(targetPath, candidate))
                {
                    candidate = ResolveExistingPath(targetPath, cache, isDirectory, remainingHops - 1);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Keep best-effort candidate when link resolution fails (e.g. loop or permissions).
        }

        cache[fullPath] = candidate;
        return candidate;
    }

    static string ResolveSegmentName(string? name, string? path)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            string trimmed = name!.Trim('/', '\\');
            if (trimmed.Length > 0) return trimmed;
        }
        if (!string.IsNullOrEmpty(path))
        {
            string trimmedPath = StorageTransferPaths.TrimTrailingDirectorySeparators(path!);
            try
            {
                string leaf = Path.GetFileName(trimmedPath);
                if (!string.IsNullOrEmpty(leaf)) return leaf;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
            }
            return trimmedPath;
        }
        return string.Empty;
    }

    static string CombineRelativePath(string prefix, string segment)
    {
        if (prefix.Length == 0) return segment;
        if (segment.Length == 0) return prefix;
        return prefix + "/" + segment;
    }
}
