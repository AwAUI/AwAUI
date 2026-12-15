using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Localization;

/// <summary>
/// 翻译文件内容的提供者（抽象基类）：只负责「按文化打开字节流」，与文件格式无关。
/// 与 <see cref="StreamLocalizationSource"/>（只负责解析）组合，任意格式 × 任意存放位置：
/// 目录（<see cref="FromDirectory"/>）、嵌入资源（<see cref="FromEmbeddedResources"/>）、内存字符串（<see cref="FromStrings"/>）、
/// 自定义委托（<see cref="FromDelegate"/>）；也可派生本类实现 HTTP、数据库、压缩包等来源。
/// </summary>
public abstract class LocalizationContentProvider : IDisposable
{
    /// <summary>内容变化时触发（例如监视的文件被修改）；可能在任意线程触发。</summary>
    public event Action? Changed;

    /// <summary>可提供的文化名称列表。</summary>
    public abstract IReadOnlyList<string> GetAvailableCultures();

    /// <summary>打开恰好 <paramref name="culture"/> 的内容；不存在时返回 null。调用方负责释放返回的流。</summary>
    public abstract Stream? Open(CultureInfo culture);

    /// <summary>异步打开（默认转发 <see cref="Open"/>）。</summary>
    public virtual ValueTask<Stream?> OpenAsync(CultureInfo culture, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return ValueTask.FromCanceled<Stream?>(cancellationToken);
        return new ValueTask<Stream?>(Open(culture));
    }

    /// <summary>触发 <see cref="Changed"/>。</summary>
    protected void RaiseChanged() => Changed?.Invoke();

    /// <summary>释放资源。</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>派生类释放资源。</summary>
    protected virtual void Dispose(bool disposing) { }

    /// <summary>
    /// 从目录加载：<paramref name="fileNamePattern"/> 中的 <c>{culture}</c> 替换为文化名称，可以包含子目录（如 <c>"{culture}/strings.xml"</c>）。
    /// 文件名中的文化可以写成 <c>zh-CN</c> 或 <c>zh_CN</c>，大小写不敏感。<paramref name="watch"/> 为 true 时监视文件变化并触发热重载
    /// （浏览器等不支持文件监视的平台上静默忽略）。
    /// </summary>
    public static LocalizationContentProvider FromDirectory(string directory, string fileNamePattern, bool watch = false) =>
        new FileSystemContentProvider(directory, fileNamePattern, watch);

    /// <summary>
    /// 从程序集嵌入资源加载：<paramref name="resourceNamePattern"/> 为清单资源名模式（如 <c>"MyApp.Locales.{culture}.json"</c>）。
    /// <para>
    /// 注意：MSBuild 会把文件名中带文化后缀的 EmbeddedResource（如 <c>strings.zh-CN.json</c>）当作附属程序集资源，
    /// 请给这些项加上 <c>WithCulture="false"</c> 元数据，或把文化放在目录名中并用 <c>LogicalName</c> 指定资源名。
    /// </para>
    /// </summary>
    public static LocalizationContentProvider FromEmbeddedResources(Assembly assembly, string resourceNamePattern) =>
        new EmbeddedResourceContentProvider(assembly, resourceNamePattern);

    /// <summary>从内存字符串加载（文化名称 → 文件内容）。</summary>
    public static LocalizationContentProvider FromStrings(IEnumerable<KeyValuePair<string, string>> contentByCulture) =>
        new StringContentProvider(contentByCulture);

    /// <summary>由委托打开流（<paramref name="availableCultures"/> 为 null 时不可枚举）。</summary>
    public static LocalizationContentProvider FromDelegate(Func<CultureInfo, Stream?> open, IReadOnlyList<string>? availableCultures = null) =>
        new DelegateContentProvider(open, availableCultures);
}

/// <summary>
/// 含 <c>{culture}</c> 占位符的名称模式（文件路径或资源名），负责双向匹配：文化 → 名称、名称 → 文化。
/// </summary>
public sealed class CultureNamePattern
{
    /// <summary>占位符。</summary>
    public const string Placeholder = "{culture}";

    readonly string _prefix;
    readonly string _suffix;

    /// <summary>创建模式；<paramref name="pattern"/> 必须恰好包含一个 <c>{culture}</c>。</summary>
    public CultureNamePattern(string pattern)
    {
        if (pattern is null) throw new ArgumentNullException(nameof(pattern));
        int idx = pattern.IndexOf(Placeholder, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) throw new ArgumentException("名称模式必须包含 {culture} 占位符。", nameof(pattern));
        Pattern = pattern;
        _prefix = pattern.Substring(0, idx);
        _suffix = pattern.Substring(idx + Placeholder.Length);
        if (_suffix.IndexOf(Placeholder, StringComparison.OrdinalIgnoreCase) >= 0)
            throw new ArgumentException("名称模式只能包含一个 {culture} 占位符。", nameof(pattern));
    }

    /// <summary>原始模式。</summary>
    public string Pattern { get; }

    /// <summary>用文化名称替换占位符。</summary>
    public string Format(string cultureName) => _prefix + cultureName + _suffix;

    /// <summary>
    /// 若 <paramref name="name"/> 匹配模式（大小写不敏感），取出其中的文化名称（已规范化为连字符形式）。
    /// 文化段不能为空，也不能包含 <c>/</c>、<c>\</c>。
    /// </summary>
    public bool TryMatch(string name, out string cultureName)
    {
        cultureName = string.Empty;
        if (name is null || name.Length < _prefix.Length + _suffix.Length + 1) return false;
        if (!name.StartsWith(_prefix, StringComparison.OrdinalIgnoreCase) || !name.EndsWith(_suffix, StringComparison.OrdinalIgnoreCase))
            return false;
        var mid = name.Substring(_prefix.Length, name.Length - _prefix.Length - _suffix.Length);
        if (mid.Length == 0 || mid.IndexOf('/') >= 0 || mid.IndexOf('\\') >= 0) return false;
        cultureName = LocalizationSource.NormalizeCultureName(mid);
        return true;
    }
}

/// <summary>目录中的翻译文件（见 <see cref="LocalizationContentProvider.FromDirectory"/>）。</summary>
public sealed class FileSystemContentProvider : LocalizationContentProvider
{
    readonly CultureNamePattern _pattern;
    readonly object _gate = new();
    FileSystemWatcher? _watcher;
    Timer? _debounce;

    /// <summary>创建目录内容提供者。</summary>
    public FileSystemContentProvider(string directory, string fileNamePattern, bool watch = false)
    {
        if (directory is null) throw new ArgumentNullException(nameof(directory));
        Directory = Path.GetFullPath(directory);
        _pattern = new CultureNamePattern((fileNamePattern ?? throw new ArgumentNullException(nameof(fileNamePattern))).Replace('\\', '/'));
        if (watch) StartWatching();
    }

    /// <summary>根目录（绝对路径）。</summary>
    public string Directory { get; }

    /// <summary>文件名模式。</summary>
    public string FileNamePattern => _pattern.Pattern;

    /// <summary>文件变化后触发 <see cref="LocalizationContentProvider.Changed"/> 前的防抖间隔（默认 150ms，避免编辑器分多次写入时反复重载）。</summary>
    public TimeSpan DebounceInterval { get; set; } = TimeSpan.FromMilliseconds(150);

    /// <inheritdoc />
    public override IReadOnlyList<string> GetAvailableCultures()
    {
        var result = new List<string>();
        foreach (var (culture, _) in Enumerate())
            if (!result.Contains(culture)) result.Add(culture);
        return result;
    }

    /// <inheritdoc />
    public override Stream? Open(CultureInfo culture)
    {
        if (culture is null) throw new ArgumentNullException(nameof(culture));
        string name = culture.Name;
        if (name.Length == 0) return null;
        string? path = null;
        foreach (var candidate in new[] { name, name.Replace('-', '_') })
        {
            var p = Path.Combine(Directory, _pattern.Format(candidate));
            if (File.Exists(p))
            {
                path = p;
                break;
            }
        }
        if (path is null)
        {
            // 大小写敏感文件系统上的 zh-cn.json 等：按枚举结果匹配
            foreach (var (c, file) in Enumerate())
            {
                if (string.Equals(c, name, StringComparison.OrdinalIgnoreCase))
                {
                    path = file;
                    break;
                }
            }
        }
        if (path is null) return null;
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    IEnumerable<(string Culture, string Path)> Enumerate()
    {
        if (!System.IO.Directory.Exists(Directory)) yield break;
        bool nested = _pattern.Pattern.IndexOf('/') >= 0;
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*", nested ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
        {
            var rel = Path.GetRelativePath(Directory, file).Replace('\\', '/');
            if (_pattern.TryMatch(rel, out var culture)) yield return (culture, file);
        }
    }

    void StartWatching()
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi()) return;
        if (!System.IO.Directory.Exists(Directory)) return;
        try
        {
            var w = new FileSystemWatcher(Directory)
            {
                IncludeSubdirectories = _pattern.Pattern.IndexOf('/') >= 0,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            };
            w.Changed += OnFileEvent;
            w.Created += OnFileEvent;
            w.Deleted += OnFileEvent;
            w.Renamed += OnFileEvent;
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch (Exception e) when (e is PlatformNotSupportedException or IOException or ArgumentException)
        {
            // 平台不支持文件监视：退化为不热重载
            _watcher = null;
        }
    }

    void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        var rel = Path.GetRelativePath(Directory, e.FullPath).Replace('\\', '/');
        bool relevant = _pattern.TryMatch(rel, out _);
        if (!relevant && e is RenamedEventArgs r)
            relevant = _pattern.TryMatch(Path.GetRelativePath(Directory, r.OldFullPath).Replace('\\', '/'), out _);
        if (!relevant) return;
        lock (_gate)
        {
            _debounce ??= new Timer(static s => ((FileSystemContentProvider)s!).RaiseChanged(), this, Timeout.Infinite, Timeout.Infinite);
            _debounce.Change(DebounceInterval, Timeout.InfiniteTimeSpan);
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _watcher?.Dispose();
            _watcher = null;
            lock (_gate)
            {
                _debounce?.Dispose();
                _debounce = null;
            }
        }
        base.Dispose(disposing);
    }
}

/// <summary>程序集嵌入资源中的翻译文件（见 <see cref="LocalizationContentProvider.FromEmbeddedResources"/>）。</summary>
public sealed class EmbeddedResourceContentProvider : LocalizationContentProvider
{
    readonly Assembly _assembly;
    readonly Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>创建嵌入资源内容提供者。</summary>
    public EmbeddedResourceContentProvider(Assembly assembly, string resourceNamePattern)
    {
        _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
        var pattern = new CultureNamePattern(resourceNamePattern);
        foreach (var name in assembly.GetManifestResourceNames())
            if (pattern.TryMatch(name, out var culture) && !_map.ContainsKey(culture)) _map[culture] = name;
    }

    /// <inheritdoc />
    public override IReadOnlyList<string> GetAvailableCultures() => new List<string>(_map.Keys);

    /// <inheritdoc />
    public override Stream? Open(CultureInfo culture)
    {
        if (culture is null) throw new ArgumentNullException(nameof(culture));
        return culture.Name.Length > 0 && _map.TryGetValue(culture.Name, out var res) ? _assembly.GetManifestResourceStream(res) : null;
    }
}

/// <summary>内存字符串内容（见 <see cref="LocalizationContentProvider.FromStrings"/>）。</summary>
public sealed class StringContentProvider : LocalizationContentProvider
{
    readonly object _gate = new();
    readonly Dictionary<string, string> _content = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>创建字符串内容提供者。</summary>
    public StringContentProvider(IEnumerable<KeyValuePair<string, string>>? contentByCulture = null)
    {
        if (contentByCulture is null) return;
        foreach (var kv in contentByCulture) _content[LocalizationSource.NormalizeCultureName(kv.Key)] = kv.Value;
    }

    /// <summary>设置（替换）某文化的内容并触发变化通知。</summary>
    public void Set(string culture, string content)
    {
        lock (_gate) _content[LocalizationSource.NormalizeCultureName(culture)] = content ?? throw new ArgumentNullException(nameof(content));
        RaiseChanged();
    }

    /// <inheritdoc />
    public override IReadOnlyList<string> GetAvailableCultures()
    {
        lock (_gate) return new List<string>(_content.Keys);
    }

    /// <inheritdoc />
    public override Stream? Open(CultureInfo culture)
    {
        if (culture is null) throw new ArgumentNullException(nameof(culture));
        string? text;
        lock (_gate)
        {
            if (!_content.TryGetValue(culture.Name, out text)) return null;
        }
        return new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text), writable: false);
    }
}

/// <summary>由委托打开流的内容提供者（见 <see cref="LocalizationContentProvider.FromDelegate"/>）。</summary>
public sealed class DelegateContentProvider : LocalizationContentProvider
{
    readonly Func<CultureInfo, Stream?> _open;
    readonly IReadOnlyList<string> _cultures;

    /// <summary>创建委托内容提供者。</summary>
    public DelegateContentProvider(Func<CultureInfo, Stream?> open, IReadOnlyList<string>? availableCultures = null)
    {
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _cultures = availableCultures ?? Array.Empty<string>();
    }

    /// <inheritdoc />
    public override IReadOnlyList<string> GetAvailableCultures() => _cultures;

    /// <inheritdoc />
    public override Stream? Open(CultureInfo culture) => _open(culture ?? throw new ArgumentNullException(nameof(culture)));

    /// <summary>通知内容已变化（例如委托背后的数据被替换）。</summary>
    public void NotifyChanged() => RaiseChanged();
}
