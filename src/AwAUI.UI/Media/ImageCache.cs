using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Svg;

namespace AwAUI.UI;

/// <summary>
/// 一个 <see cref="UIRoot"/> 的图片缓存（<see cref="UIRoot.Images"/>）：按 <see cref="ImageSource"/> 的键共享解码结果，引用计数，
/// 最后一个使用者卸载后释放（位图在下一次绘制之后才释放，保证仍在光栅化的帧不会引用已释放的像素）。
/// <list type="bullet">
/// <item><b>异步解码</b>：宿主有调度器（<see cref="UIRoot"/> 构造时给定）且来源 <see cref="ImageSource.PreferAsync"/> 时在线程池上加载与解码，
/// 完成后经调度器回到 UI 线程，使用它的元素重新布局与绘制；加载期间元素没有固有尺寸、什么也不画（占位）。
/// 没有调度器（测试、单线程无窗口渲染）时同步解码。</item>
/// <item><b>动画</b>（GIF / WebP）：整个缓存项共享一条时间线（与浏览器对同一图片的处理一致）。只在最近一次绘制中可见时推进：
/// 绘制时按当前帧剩余时长在 <see cref="UIRoot.Clock"/> 上安排一次定时器，到期推进到应显示的帧并让使用者重绘，不做忙轮询；
/// 不可见（被剔除、display:none、visibility:hidden）时不再安排，回到可见时从当前帧继续。帧时长 ≤ 10 ms 按 100 ms 播放（浏览器惯例），
/// 遵守循环次数（播完停在最后一帧）。</item>
/// </list>
/// 只能在 UI 线程上使用。
/// </summary>
public sealed class ImageCache
{
    /// <summary>浏览器把不超过这个时长的帧延迟按 <see cref="ClampedFrameDuration"/> 播放（防止 0 延迟的 GIF 占满 CPU）。</summary>
    public static readonly TimeSpan MinFrameDuration = TimeSpan.FromMilliseconds(10);

    /// <summary>过短帧延迟的替代时长。</summary>
    public static readonly TimeSpan ClampedFrameDuration = TimeSpan.FromMilliseconds(100);

    readonly UIRoot _root;
    readonly Dictionary<CacheKey, ImageEntry> _entries = new();
    readonly Dictionary<CacheKey, LinkedListNode<RetainedEntry>> _retained = new();
    readonly LinkedList<RetainedEntry> _retainedLru = new();
    long _retainedBytes;
    long _maxRetainedDecodedBytes;
    readonly List<ImageContent> _releaseAfterPaint = new();
    readonly List<ImageContent> _releaseNow = new();
    List<(ImageSource Source, Exception? Error, UIDiagnostic? Diagnostic)> _notifications = new();
    List<(ImageSource Source, Exception? Error, UIDiagnostic? Diagnostic)> _notificationsSpare = new();
    bool _flushPosted;
    long _paintSerial = 1;

    internal ImageCache(UIRoot root) => _root = root;

    /// <summary>应用资源解析器：资源名 → 流（不认识时返回 null）。<see cref="ImageSource.FromResource"/> 与字符串来源使用它。可能在线程池上调用。</summary>
    public Func<string, Stream?>? ResourceResolver { get; set; }

    /// <summary>相对文件路径的基准目录；null 时为 <see cref="AppContext.BaseDirectory"/>。</summary>
    public string? BaseDirectory { get; set; }

    /// <summary>编码数据的大小上限（字节，默认 64 MB）；超出时加载失败。解码后的像素另受 <c>AwAUI.Imaging</c> 的限制。</summary>
    public long MaxEncodedBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>
    /// 解析作为图片的 SVG 时的选项；null 为 <see cref="ImagingSvgImageResolver.DefaultOptions"/>（默认上限，<c>&lt;image&gt;</c> 的
    /// <c>data:</c> URI 用 AwAUI.Imaging 解码）。给定的选项原样使用：要显示嵌入的位图，请同时设置 <see cref="SvgParseOptions.ImageResolver"/>。
    /// </summary>
    public SvgParseOptions? SvgOptions { get; set; }

    /// <summary>是否允许在线程池上解码（需要调度器）。为 false 时总是同步解码。</summary>
    public bool AsyncDecoding { get; set; } = true;

    /// <summary>
    /// 空闲图片（最后一个使用者卸载后）按解码体积保留的 LRU 上限（字节）。
    /// 默认 0（保持离线/无头场景确定性立即释放）；<see cref="UIHost"/> 窗口宿主默认设为 32 MiB，
    /// 避免虚拟列表滚动和 Tab 切换时反复读盘与重新解码静态图片。
    /// </summary>
    public long MaxRetainedDecodedBytes
    {
        get => _maxRetainedDecodedBytes;
        set
        {
            long next = value < 0 ? 0 : value;
            if (_maxRetainedDecodedBytes == next) return;
            _maxRetainedDecodedBytes = next;
            TrimRetained();
        }
    }

    /// <summary>当前缓存（被至少一个元素使用）的图片数。</summary>
    public int Count => _entries.Count;

    /// <summary>当前在空闲 LRU 池中保留的已解码图片数。</summary>
    public int RetainedCount => _retained.Count;

    /// <summary>当前空闲 LRU 池占用的估算解码字节数。</summary>
    public long RetainedDecodedBytes => _retainedBytes;

    /// <summary>清空空闲 LRU 池中保留的图片（待本轮绘制结束后释放位图）。</summary>
    public void ClearRetained()
    {
        if (_retainedLru.Count == 0) return;
        for (var node = _retainedLru.First; node is not null; node = node.Next)
            _releaseAfterPaint.Add(node.Value.Content);
        _retained.Clear();
        _retainedLru.Clear();
        _retainedBytes = 0;
    }

    /// <summary>宿主销毁时立即释放所有空闲保留池与待释放队列中的位图。</summary>
    internal void DisposeRetainedImmediate()
    {
        for (var node = _retainedLru.First; node is not null; node = node.Next)
            node.Value.Content.Release();
        _retained.Clear();
        _retainedLru.Clear();
        _retainedBytes = 0;
        foreach (var c in _releaseAfterPaint) c.Release();
        _releaseAfterPaint.Clear();
        foreach (var c in _releaseNow) c.Release();
        _releaseNow.Clear();
    }

    /// <summary>正在加载的图片数。</summary>
    public int PendingLoads { get; private set; }

    /// <summary>
    /// 某个图片加载完成（成功或失败）。在 UI 线程上触发，且从不在布局或绘制过程中触发：异步解码的完成经调度器回到 UI 线程后触发；
    /// 同步解码（发生在帧的布局阶段）的完成推迟到本帧绘制结束之后（有调度器时也会投递一次，二者以先到者为准，每次加载只触发一次）。
    /// 处理器可以修改状态或元素树，改动在下一帧生效；推迟触发时处理器的异常按事件处理器的异常处理（错误边界 / <see cref="UIRoot.UnhandledError"/>）。
    /// 加载失败的 AW1010 诊断同样推迟。
    /// </summary>
    public event Action<ImageSource, Exception?>? Loaded;

    ImageLoadContext CreateContext() => new(ResourceResolver, BaseDirectory, MaxEncodedBytes, SvgOptions ?? ImagingSvgImageResolver.DefaultOptions);

    // ------------------------------------------------------------ 使用者

    internal ImageEntry Acquire(ImageSource source, IImageUser user)
    {
        var key = new CacheKey(source);
        if (!_entries.TryGetValue(key, out var entry))
        {
            if (_retained.Remove(key, out var retainedNode))
            {
                _retainedLru.Remove(retainedNode);
                _retainedBytes -= retainedNode.Value.Bytes;
                entry = new ImageEntry(this, source) { Result = retainedNode.Value.Content };
                _entries.Add(key, entry);
                entry.Users.Add(user);
                return entry;
            }
            entry = new ImageEntry(this, source);
            _entries.Add(key, entry);
            entry.Users.Add(user);
            StartLoad(entry);
            return entry;
        }
        entry.Users.Add(user);
        return entry;
    }

    static readonly Exception s_unknownLoadError = new InvalidOperationException("图片加载失败。");

    internal void Release(ImageEntry entry, IImageUser user)
    {
        if (!entry.Users.Remove(user) || entry.Users.Count > 0) return;
        var key = new CacheKey(entry.Source);
        _entries.Remove(key);
        entry.Released = true;
        entry.ResetPlayback();
        if (entry.Content is { } c)
        {
            entry.Result = default;
            if (TryRetain(key, c)) return;
            _releaseAfterPaint.Add(c);
        }
    }

    bool TryRetain(CacheKey key, ImageContent content)
    {
        if (_maxRetainedDecodedBytes <= 0) return false;
        if (content.Animation is not null) return false;
        if (!content.OwnsBitmap && content.Vector is null) return false;
        long bytes = EstimateDecodedBytes(content);
        if (bytes > _maxRetainedDecodedBytes) return false;
        if (_retained.Remove(key, out var existing))
        {
            _retainedLru.Remove(existing);
            _retainedBytes -= existing.Value.Bytes;
            if (!ReferenceEquals(existing.Value.Content, content))
                _releaseAfterPaint.Add(existing.Value.Content);
        }
        var node = _retainedLru.AddFirst(new RetainedEntry(key, content, bytes));
        _retained.Add(key, node);
        _retainedBytes += bytes;
        TrimRetained();
        return true;
    }

    void TrimRetained()
    {
        while (_retainedBytes > _maxRetainedDecodedBytes && _retainedLru.Last is { } oldest)
        {
            _retainedLru.RemoveLast();
            _retained.Remove(oldest.Value.Key);
            _retainedBytes -= oldest.Value.Bytes;
            _releaseAfterPaint.Add(oldest.Value.Content);
        }
    }

    static long EstimateDecodedBytes(ImageContent content)
    {
        if (content.Bitmap is { } bmp)
            return Math.Max(4096L, (long)bmp.Width * bmp.Height * 4L);
        return 4096L;
    }

    readonly struct RetainedEntry
    {
        public RetainedEntry(CacheKey key, ImageContent content, long bytes)
        {
            Key = key;
            Content = content;
            Bytes = bytes;
        }

        public readonly CacheKey Key;
        public readonly ImageContent Content;
        public readonly long Bytes;
    }

    /// <summary>
    /// 通知图片来源的数据已改变，使用它的元素随之更新。返回该来源当前是否在缓存中（没有元素使用它时什么也不做，下次使用时自然读到新数据）。
    /// <list type="bullet">
    /// <item>调用方持有的位图（<see cref="ImageSource.FromBitmap"/>，或自定义来源以 <c>takeOwnership: false</c> 返回的位图）在原处被改写：
    /// 调用 <see cref="Bitmap.Invalidate"/>（内容版本加一，渲染器按版本缓存的 GPU 纹理与 mip 随之失效），使用者重绘。
    /// 改写像素与本调用都必须在 UI 线程上、两帧之间进行（仍在光栅化的帧会读到改写中的像素）。</item>
    /// <item>其他来源（文件、资源、字节、自定义来源）：重新加载与解码。新内容就绪之前继续显示旧内容；加载失败时显示失败占位并报告 AW1010。
    /// 动画从第一帧重新播放。</item>
    /// </list>
    /// 只能在 UI 线程上调用。
    /// </summary>
    public bool NotifyChanged(ImageSource source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var key = new CacheKey(source);
        if (!_entries.TryGetValue(key, out var entry))
        {
            if (_retained.Remove(key, out var retainedNode))
            {
                _retainedLru.Remove(retainedNode);
                _retainedBytes -= retainedNode.Value.Bytes;
                _releaseAfterPaint.Add(retainedNode.Value.Content);
            }
            return false;
        }
        if (entry.Content is { OwnsBitmap: false, Bitmap: { } bitmap, Animation: null, Vector: null })
        {
            bitmap.Invalidate();
            foreach (var u in entry.Users) u.OnContentChanged(layout: false);
            return true;
        }
        if (entry.Content?.Vector is not null && entry.Source.IsDocumentSource) return true; // 已解析的文档不可变，没有可重新加载的数据
        entry.Generation++;
        entry.ResetPlayback();
        StartLoad(entry);
        // 同步加载在这里已经完成；异步加载完成时再次通知使用者
        foreach (var u in entry.Users) u.OnContentChanged(layout: true);
        return true;
    }

    void StartLoad(ImageEntry entry)
    {
        var context = CreateContext();
        var dispatcher = _root.Dispatcher;
        int generation = entry.Generation;
        if (AsyncDecoding && dispatcher is not null && entry.Source.PreferAsync)
        {
            // 重新加载时旧内容在新内容就绪之前继续显示
            if (entry.Content is null) entry.Result = default;
            PendingLoads++;
            var source = entry.Source;
            Task.Run(() => source.Load(context)).ContinueWith(t =>
            {
                ImageContent? content = t.Status == TaskStatus.RanToCompletion ? t.Result : null;
                Exception? error = t.Exception?.InnerException ?? (Exception?)t.Exception;
                if (content is null && error is null) error = new InvalidOperationException("图片加载被取消。");
                dispatcher.Post(() => Complete(entry, content, error, generation: generation));
            }, TaskScheduler.Default);
            return;
        }
        ImageContent? result = null;
        Exception? err = null;
        try
        {
            result = entry.Source.Load(context);
        }
        catch (Exception ex) when (IsLoadFailure(ex))
        {
            err = ex;
        }
        Complete(entry, result, err, synchronous: true, generation: generation);
    }

    /// <summary>解码失败的异常（坏数据、不支持的格式、I/O、超限）；其他异常（程序错误）照常抛出。</summary>
    static bool IsLoadFailure(Exception ex) =>
        ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException or FormatException
            or SvgParseException or ArgumentException or OutOfMemoryException or InvalidOperationException;

    void Complete(ImageEntry entry, ImageContent? content, Exception? error, bool synchronous = false, int generation = 0)
    {
        if (!synchronous) PendingLoads--;
        if (entry.Released || generation != entry.Generation)
        {
            // 加载期间最后一个使用者已卸载，或之后又开始了一次重新加载（这次的结果已过时）
            content?.Release();
            return;
        }
        // 重新加载：旧内容可能仍被已录制的帧引用，绘制之后再释放
        if (entry.Content is { } old && !ReferenceEquals(old, content)) _releaseAfterPaint.Add(old);
        entry.ResetPlayback();
        entry.Result = content is not null
            ? (ImageLoadResult)content
            : (error ?? s_unknownLoadError);
        var diagnostic = error is null ? null : new UIDiagnostic("AW1010", DiagnosticSeverity.Warning,
            "图片加载失败（" + entry.Source + "）：" + error.Message, null);
        if (!synchronous)
        {
            foreach (var u in entry.Users) u.OnContentChanged(layout: true);
            if (diagnostic is not null) _root.ReportDiagnostic(diagnostic);
            Loaded?.Invoke(entry.Source, error);
            return;
        }
        // 同步解码发生在布局阶段：用户处理器（Loaded、Diagnostic）推迟到绘制结束之后，不在布局中途运行
        if (diagnostic is null && Loaded is null) return;
        _notifications.Add((entry.Source, error, diagnostic));
        if (!_flushPosted && _root.Dispatcher is { } dispatcher)
        {
            _flushPosted = true;
            dispatcher.Post(FlushNotifications);
        }
    }

    /// <summary>触发推迟的加载通知（绘制结束后，或调度器回调时）。处理器中新产生的通知留到下一次。</summary>
    void FlushNotifications()
    {
        _flushPosted = false;
        if (_notifications.Count == 0) return;
        var list = _notifications;
        _notifications = _notificationsSpare;
        _notificationsSpare = list;
        try
        {
            foreach (var (source, error, diagnostic) in list)
            {
                // 处理器的异常与事件处理器一样交给错误边界 / UnhandledError（没有订阅者时在帧末尾重新抛出），其余通知照常触发
                try
                {
                    if (diagnostic is not null) _root.ReportDiagnostic(diagnostic);
                    Loaded?.Invoke(source, error);
                }
                catch (Exception ex)
                {
                    _root.ReportError(ex, null, ErrorPhase.EventHandler);
                }
            }
        }
        finally
        {
            list.Clear();
        }
    }

    // ------------------------------------------------------------ 绘制

    /// <summary>一次绘制结束（<see cref="RenderPipeline"/> 调用）：释放上一轮之前卸载的图片，绘制轮次加一。</summary>
    internal void AfterPaint()
    {
        // 上一轮卸载的内容此时已不被任何帧引用（本轮的帧已重录，不含它们）
        foreach (var c in _releaseNow) c.Release();
        _releaseNow.Clear();
        _releaseNow.AddRange(_releaseAfterPaint);
        _releaseAfterPaint.Clear();
        _paintSerial++;
        FlushNotifications();
    }

    /// <summary>缓存项在本轮绘制中可见：动画据此安排下一帧的定时器。</summary>
    internal void NotePainted(ImageEntry entry)
    {
        if (entry.Content?.Animation is not { } anim || entry.Released) return;
        var playback = entry.Playback ??= new ImagePlayback();
        playback.PaintedSerial = _paintSerial;
        if (playback.Finished || playback.Timer is not null) return;
        var clock = _root.Clock;
        if (clock is null) return;
        var now = clock.Now;
        if (playback.FrameStart is not { } start || now - start > FrameDuration(anim, playback.FrameIndex))
        {
            // 第一次显示，或暂停（不可见）之后恢复：当前帧从现在起完整显示一个时长
            playback.FrameStart = start = now;
        }
        var remaining = FrameDuration(anim, playback.FrameIndex) - (now - start);
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        playback.Timer = ScheduleFrameTimer(clock, remaining, entry);
    }

    // 单独创建闭包，避免静态图片每次绘制经过 NotePainted 时也分配捕获对象
    IDisposable ScheduleFrameTimer(UIClock clock, TimeSpan delay, ImageEntry entry) => clock.Schedule(delay, () => OnFrameTimer(entry));

    /// <summary>帧时长（≤ 10 ms 按 100 ms）。</summary>
    public static TimeSpan FrameDuration(AnimatedImage animation, int index)
    {
        if (animation is null) throw new ArgumentNullException(nameof(animation));
        var d = animation.Frames[index].Duration;
        return d <= MinFrameDuration ? ClampedFrameDuration : d;
    }

    void OnFrameTimer(ImageEntry entry)
    {
        if (entry.Playback is not { } playback) return;
        playback.Timer = null;
        if (entry.Released || entry.Content is not { Animation: { } anim, Bitmap: { } frame }) return;
        // 最近一轮绘制中不可见：暂停，回到可见时由 NotePainted 恢复
        if (playback.PaintedSerial < _paintSerial - 1) return;
        var clock = _root.Clock!;
        var now = clock.Now;
        var start = playback.FrameStart ?? now;
        int index = playback.FrameIndex;
        int count = anim.FrameCount;
        // 推进到现在应显示的帧（定时器可能晚到）；最多走一轮，过期太久时从当前帧重新计时
        for (int steps = 0; steps < count; steps++)
        {
            var d = FrameDuration(anim, index);
            if (now - start < d) break;
            start += d;
            if (index + 1 < count)
            {
                index++;
                continue;
            }
            playback.LoopsDone++;
            if (anim.LoopCount != 0 && playback.LoopsDone >= anim.LoopCount)
            {
                playback.Finished = true;
                break;
            }
            index = 0;
        }
        if (now - start >= FrameDuration(anim, index)) start = now;
        playback.FrameStart = start;
        if (index == playback.FrameIndex)
        {
            // 定时器比帧时长早到（系统定时器与单调时钟的粒度不同）：没有换帧也就没有重绘与 NotePainted，必须自己续上，否则动画就此停住
            if (!playback.Finished)
            {
                var remaining = FrameDuration(anim, index) - (now - start);
                if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
                playback.Timer = ScheduleFrameTimer(clock, remaining, entry);
            }
            return;
        }
        playback.FrameIndex = index;
        try
        {
            anim.RenderFrame(index, frame);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            playback.Finished = true;
            _root.ReportDiagnostic(new UIDiagnostic("AW1010", DiagnosticSeverity.Warning,
                "动画图片的第 " + index + " 帧解码失败（" + entry.Source + "）：" + ex.Message, null));
            // 不返回：像素可能已部分改写，照常让使用者重绘，软件（局部光栅）与 GPU 后端显示一致
        }
        finally
        {
            // 帧在同一张位图上改写：内容版本加一，渲染器按 (位图, 版本) 缓存的 GPU 纹理与 mip 随之失效（中途失败时像素也可能已改动）
            frame.Invalidate();
        }
        foreach (var u in entry.Users) u.OnContentChanged(layout: false);
    }

    readonly struct CacheKey : IEquatable<CacheKey>
    {
        public CacheKey(ImageSource source) => Source = source;

        public readonly ImageSource Source;

        public bool Equals(CacheKey other) => Source.Equals(other.Source);

        public override bool Equals(object? obj) => obj is CacheKey k && Equals(k);

        public override int GetHashCode() => HashCodeCompat.Combine(Source.GetType().GetHashCode(), Source.Key.GetHashCode());
    }
}

/// <summary>图片的加载状态。</summary>
public enum ImageLoadState : byte
{
    /// <summary>正在加载（异步解码中）。</summary>
    Loading,

    /// <summary>已解码。</summary>
    Ready,

    /// <summary>加载或解码失败。</summary>
    Failed,
}

/// <summary>缓存项的加载结果：<c>default</c> 表示加载中，<see cref="ImageContent"/> 表示已就绪，<see cref="Exception"/> 表示失败。</summary>
internal union ImageLoadResult(ImageContent, Exception);

/// <summary>动画图片的播放时间线（静态图片不分配）。</summary>
internal sealed class ImagePlayback
{
    public int FrameIndex;
    public int LoopsDone;
    public bool Finished;
    public TimeSpan? FrameStart;
    public IDisposable? Timer;
    public long PaintedSerial;

    public void Stop()
    {
        Timer?.Dispose();
        Timer = null;
    }
}

/// <summary>缓存中的一张图片：解码结果、使用者与按需分配的动画播放状态。</summary>
internal sealed class ImageEntry
{
    public ImageEntry(ImageCache cache, ImageSource source)
    {
        Cache = cache;
        Source = source;
    }

    public readonly ImageCache Cache;
    public readonly ImageSource Source;
    public readonly HashSet<IImageUser> Users = new(ImageUserReferenceComparer.Instance);
    public ImageLoadResult Result;
    public bool Released;

    /// <summary>加载的代数（<see cref="ImageCache.NotifyChanged"/> 加一）：过时的异步结果被丢弃。</summary>
    public int Generation;

    /// <summary>仅动画图片按需分配的播放状态。</summary>
    public ImagePlayback? Playback;

    public ImageLoadState State => Result switch
    {
        ImageContent => ImageLoadState.Ready,
        Exception => ImageLoadState.Failed,
        _ => ImageLoadState.Loading,
    };

    public ImageContent? Content => Result is ImageContent content ? content : null;

    public int FrameIndex => Playback?.FrameIndex ?? 0;

    public void ResetPlayback()
    {
        Playback?.Stop();
        Playback = null;
    }
}

/// <summary>
/// 缓存项的使用者：替换元素（<c>img</c>）与元素的背景图层（<see cref="BackgroundImageSet"/>）。
/// 内容变化（异步解码完成、动画换帧、重新加载）时缓存在 UI 线程上回调它。
/// </summary>
internal interface IImageUser
{
    /// <summary>内容变化：<paramref name="layout"/> 为 true 时固有尺寸可能变化。</summary>
    void OnContentChanged(bool layout);
}

internal sealed class ImageUserReferenceComparer : IEqualityComparer<IImageUser>
{
    public static readonly ImageUserReferenceComparer Instance = new();

    public bool Equals(IImageUser? x, IImageUser? y) => ReferenceEquals(x, y);

    public int GetHashCode(IImageUser obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
}
