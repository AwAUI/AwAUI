using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using AwAUI.Platform;

namespace AwAUI.Mobile;

/// <summary>
/// 在进入平台消息队列前合并请求。帧开始即消费，帧内产生的请求属于下一帧；
/// 后台或无表面时取消挂起请求，恢复后由窗口显式请求首帧。
/// </summary>
internal sealed class MobileFrameDemand
{
    const int Idle = 0, Pending = 1, Suspended = 2;
    int _state;

    public bool Requested => Volatile.Read(ref _state) == Pending;
    public bool TryRequest() => Volatile.Read(ref _state) == Idle
        && Interlocked.CompareExchange(ref _state, Pending, Idle) == Idle;
    public bool TryConsume() => Interlocked.CompareExchange(ref _state, Idle, Pending) == Pending;

    // Android 以 100ns 为单位向窗口派发。重复或倒退的回调不能吃掉尚未满足的新请求。
    public bool TryConsumeFrame(long frameTimeNanos, long? previousNanos) =>
        (!previousNanos.HasValue || frameTimeNanos / 100 > previousNanos.Value / 100) && TryConsume();

    public void Pause() => Interlocked.Exchange(ref _state, Suspended);
    public void Resume() => Interlocked.CompareExchange(ref _state, Idle, Suspended);
}

/// <summary>
/// 主线程消息按 FIFO 分批执行。高频生产者（包括回调内再次 Post）不能一直占住同一次
/// Handler 派发，让已就绪的输入、VSync 与缓冲释放消息有机会在下一批之前运行。
/// </summary>
internal sealed class MobileDispatchQueue(Func<bool> postDrain, Func<long>? timestamp = null)
{
    internal const int MaxBatch = 64;
    internal static readonly long SliceTicks = Math.Max(1, Stopwatch.Frequency / 1000);
    readonly Func<long> _now = timestamp ?? Stopwatch.GetTimestamp;
    readonly ConcurrentQueue<Action> _actions = new();
    int _scheduled;

    public void Post(Action action)
    {
        if (action is null) throw new ArgumentNullException(nameof(action));
        _actions.Enqueue(action);
        Schedule();
    }

    void Schedule()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) != 0) return;
        bool posted = false;
        try { posted = postDrain(); }
        finally { if (!posted) Interlocked.Exchange(ref _scheduled, 0); }
    }

    public void Drain()
    {
        // 已投递和正在执行共用同一标志，重入 Post 不产生空的 Runnable。
        try
        {
            long start = _now();
            for (int i = 0; i < MaxBatch && _actions.TryDequeue(out var action); i++)
            {
                action();
                if (_now() - start >= SliceTicks) break;
            }
        }
        finally
        {
            // 先交还唤醒权再复查队列，避免恰好在最后一次 TryDequeue 后入队的工作丢失。
            Interlocked.Exchange(ref _scheduled, 0);
            if (!_actions.IsEmpty) Schedule();
        }
    }
}

/// <summary>
/// 移动端 Launcher 的 URI 安全校验（Android / iOS 共用，纯逻辑、可直接在 net10.0 单元测试）。
/// 仅允许明确的绝对 URI 白名单方案，拒绝危险或未知协议。
/// </summary>
public static class MobileLauncherValidation
{
    public static bool CanLaunchUri(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true }) return false;
        string raw = uri.OriginalString;
        for (int i = 0; i < raw.Length; i++)
        {
            if (char.IsControl(raw[i])) return false;
        }
        return uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals("tel", StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals("sms", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 移动端文件类型与 MIME / UTType 映射（Android SAF 与 iOS UIDocumentPicker 共用，纯逻辑）。
/// </summary>
public static class MobileFileTypeMapping
{
    static readonly Dictionary<string, string> s_extToMime = new(StringComparer.OrdinalIgnoreCase)
    {
        ["txt"] = "text/plain",
        ["log"] = "text/plain",
        ["md"] = "text/markdown",
        ["csv"] = "text/csv",
        ["htm"] = "text/html",
        ["html"] = "text/html",
        ["css"] = "text/css",
        ["js"] = "application/javascript",
        ["json"] = "application/json",
        ["xml"] = "application/xml",
        ["pdf"] = "application/pdf",
        ["zip"] = "application/zip",
        ["gz"] = "application/gzip",
        ["tar"] = "application/x-tar",
        ["png"] = "image/png",
        ["jpg"] = "image/jpeg",
        ["jpeg"] = "image/jpeg",
        ["gif"] = "image/gif",
        ["webp"] = "image/webp",
        ["bmp"] = "image/bmp",
        ["svg"] = "image/svg+xml",
        ["ico"] = "image/x-icon",
        ["heic"] = "image/heic",
        ["heif"] = "image/heif",
        ["mp3"] = "audio/mpeg",
        ["wav"] = "audio/wav",
        ["ogg"] = "audio/ogg",
        ["m4a"] = "audio/mp4",
        ["flac"] = "audio/flac",
        ["mp4"] = "video/mp4",
        ["mov"] = "video/quicktime",
        ["webm"] = "video/webm",
        ["mkv"] = "video/x-matroska",
        ["doc"] = "application/msword",
        ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ["xls"] = "application/vnd.ms-excel",
        ["xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ["ppt"] = "application/vnd.ms-powerpoint",
        ["pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ["ttf"] = "font/ttf",
        ["otf"] = "font/otf",
        ["woff"] = "font/woff",
        ["woff2"] = "font/woff2",
    };

    static readonly Dictionary<string, string> s_extToUti = new(StringComparer.OrdinalIgnoreCase)
    {
        ["txt"] = "public.plain-text",
        ["log"] = "public.plain-text",
        ["md"] = "net.daringfireball.markdown",
        ["csv"] = "public.comma-separated-values-text",
        ["htm"] = "public.html",
        ["html"] = "public.html",
        ["css"] = "public.css",
        ["js"] = "com.netscape.javascript-source",
        ["json"] = "public.json",
        ["xml"] = "public.xml",
        ["pdf"] = "com.adobe.pdf",
        ["zip"] = "public.zip-archive",
        ["gz"] = "org.gnu.gnu-zip-archive",
        ["png"] = "public.png",
        ["jpg"] = "public.jpeg",
        ["jpeg"] = "public.jpeg",
        ["gif"] = "com.compuserve.gif",
        ["webp"] = "org.webmproject.webp",
        ["bmp"] = "com.microsoft.bmp",
        ["svg"] = "public.svg-image",
        ["heic"] = "public.heic",
        ["mp3"] = "public.mp3",
        ["wav"] = "com.microsoft.waveform-audio",
        ["mp4"] = "public.mpeg-4",
        ["mov"] = "com.apple.quicktime-movie",
    };

    static readonly Dictionary<string, string> s_mimeToUti = new(StringComparer.OrdinalIgnoreCase)
    {
        ["*/*"] = "public.item",
        ["text/*"] = "public.text",
        ["text/plain"] = "public.plain-text",
        ["text/html"] = "public.html",
        ["text/csv"] = "public.comma-separated-values-text",
        ["application/json"] = "public.json",
        ["application/xml"] = "public.xml",
        ["application/pdf"] = "com.adobe.pdf",
        ["application/zip"] = "public.zip-archive",
        ["image/*"] = "public.image",
        ["image/png"] = "public.png",
        ["image/jpeg"] = "public.jpeg",
        ["image/gif"] = "com.compuserve.gif",
        ["image/svg+xml"] = "public.svg-image",
        ["audio/*"] = "public.audio",
        ["audio/mpeg"] = "public.mp3",
        ["video/*"] = "public.movie",
        ["video/mp4"] = "public.mpeg-4",
    };

    /// <summary>从文件名或通配符模式（如 <c>*.png</c>、<c>.png</c>、<c>png</c>）提取小写扩展名；无效或通配符 <c>*</c> 返回 null。</summary>
    public static string? NormalizeExtension(string? patternOrExtension)
    {
        if (string.IsNullOrWhiteSpace(patternOrExtension)) return null;
        string s = patternOrExtension!.Trim();
        if (s == "*" || s == "*.*" || s == ".") return null;
        int dot = s.LastIndexOf('.');
        if (dot >= 0) s = s.Substring(dot + 1);
        s = s.Trim();
        if (s.Length == 0 || s == "*") return null;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!(char.IsLetterOrDigit(c) || c == '+' || c == '-' || c == '_'))
                return null;
        }
        return s.ToLowerInvariant();
    }

    /// <summary>根据扩展名或文件名猜测 MIME 类型；未知时返回 <c>application/octet-stream</c>。</summary>
    public static string GuessMimeType(string? extensionOrName, string fallback = "application/octet-stream")
    {
        string? ext = NormalizeExtension(extensionOrName);
        if (ext is not null && s_extToMime.TryGetValue(ext, out string? mime))
            return mime;
        return fallback;
    }

    /// <summary>解析 Android SAF 所需的 MIME 类型数组；无有效限制时返回 <c>["*/*"]</c>。</summary>
    public static string[] ResolveMimeTypes(IList<FilePickerFileType>? fileTypes, string? defaultExtension = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        if (fileTypes is not null)
        {
            for (int i = 0; i < fileTypes.Count; i++)
            {
                var ft = fileTypes[i];
                if (ft is null) continue;
                for (int m = 0; m < ft.MimeTypes.Count; m++)
                {
                    string? mime = ft.MimeTypes[m]?.Trim();
                    if (string.IsNullOrEmpty(mime)) continue;
                    if (mime == "*/*") return new[] { "*/*" };
                    if (seen.Add(mime!)) result.Add(mime!);
                }
                for (int p = 0; p < ft.Patterns.Count; p++)
                {
                    string? pat = ft.Patterns[p]?.Trim();
                    if (pat == "*" || pat == "*.*") return new[] { "*/*" };
                    string? ext = NormalizeExtension(pat);
                    if (ext is not null && s_extToMime.TryGetValue(ext, out string? mapped) && seen.Add(mapped))
                        result.Add(mapped);
                }
            }
        }

        if (result.Count == 0 && !string.IsNullOrWhiteSpace(defaultExtension))
        {
            string? ext = NormalizeExtension(defaultExtension);
            if (ext is not null && s_extToMime.TryGetValue(ext, out string? mapped) && seen.Add(mapped))
                result.Add(mapped);
        }

        return result.Count > 0 ? result.ToArray() : new[] { "*/*" };
    }

    /// <summary>解析保存对话框建议文件名（自动补全 <paramref name="defaultExtension"/>）。</summary>
    public static string ResolveSuggestedFileName(string? suggestedFileName, string? defaultExtension, string fallback = "untitled")
    {
        string name = string.IsNullOrWhiteSpace(suggestedFileName) ? fallback : suggestedFileName!.Trim();
        string? ext = NormalizeExtension(defaultExtension);
        if (ext is not null && !name.EndsWith("." + ext, StringComparison.OrdinalIgnoreCase) && name.IndexOf('.') < 0)
            name = name + "." + ext;
        return name;
    }

    /// <summary>解析 iOS <c>UIDocumentPickerViewController</c> 所需的 Uniform Type Identifier 列表。</summary>
    public static string[] ResolveUniformTypeIdentifiers(IList<FilePickerFileType>? fileTypes, string? defaultExtension = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        if (fileTypes is not null)
        {
            for (int i = 0; i < fileTypes.Count; i++)
            {
                var ft = fileTypes[i];
                if (ft is null) continue;
                for (int u = 0; u < ft.AppleUniformTypeIdentifiers.Count; u++)
                {
                    string? uti = ft.AppleUniformTypeIdentifiers[u]?.Trim();
                    if (!string.IsNullOrEmpty(uti) && seen.Add(uti!))
                        result.Add(uti!);
                }
                for (int m = 0; m < ft.MimeTypes.Count; m++)
                {
                    string? mime = ft.MimeTypes[m]?.Trim();
                    if (string.IsNullOrEmpty(mime)) continue;
                    if (s_mimeToUti.TryGetValue(mime!, out string? mapped) && seen.Add(mapped))
                        result.Add(mapped);
                }
                for (int p = 0; p < ft.Patterns.Count; p++)
                {
                    string? pat = ft.Patterns[p]?.Trim();
                    if (pat == "*" || pat == "*.*")
                    {
                        if (seen.Add("public.item")) result.Add("public.item");
                        continue;
                    }
                    string? ext = NormalizeExtension(pat);
                    if (ext is not null && s_extToUti.TryGetValue(ext, out string? mapped) && seen.Add(mapped))
                        result.Add(mapped);
                }
            }
        }

        if (result.Count == 0 && !string.IsNullOrWhiteSpace(defaultExtension))
        {
            string? ext = NormalizeExtension(defaultExtension);
            if (ext is not null && s_extToUti.TryGetValue(ext, out string? mapped) && seen.Add(mapped))
                result.Add(mapped);
        }

        return result.Count > 0 ? result.ToArray() : new[] { "public.item" };
    }
}

/// <summary>移动端屏幕几何与字体缩放换算辅助（纯逻辑）。</summary>
public static class MobileScreenGeometry
{
    /// <summary>从屏幕完整逻辑边界中扣除系统栏 / 刘海安全区边距，得到有效工作区。</summary>
    public static Rect ComputeWorkingArea(Rect bounds, Thickness safeAreaInsets)
    {
        double left = Math.Max(0, Sanitize(safeAreaInsets.Left));
        double top = Math.Max(0, Sanitize(safeAreaInsets.Top));
        double right = Math.Max(0, Sanitize(safeAreaInsets.Right));
        double bottom = Math.Max(0, Sanitize(safeAreaInsets.Bottom));

        double x = bounds.X + left;
        double y = bounds.Y + top;
        double width = Math.Max(0, bounds.Width - left - right);
        double height = Math.Max(0, bounds.Height - top - bottom);
        return new Rect((float)x, (float)y, (float)width, (float)height);
    }

    /// <summary>规范化系统文本缩放倍数（Android <c>fontScale</c> / iOS Dynamic Type）。</summary>
    public static double NormalizeFontScale(double rawScale)
    {
        if (double.IsNaN(rawScale) || double.IsInfinity(rawScale) || rawScale <= 0)
            return 1.0;
        if (rawScale < 0.25) return 0.25;
        if (rawScale > 8.0) return 8.0;
        return rawScale;
    }

    static double Sanitize(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : v;
}

/// <summary>移动端无障碍角色、状态与动作的纯逻辑映射（Android TalkBack / iOS VoiceOver 共用）。</summary>
public static class MobileAccessibilityMapping
{
    public static bool HasState(AccessibilityNodeSnapshot node, string state)
    {
        if (node is null) return false;
        var states = node.States;
        for (int i = 0; i < states.Count; i++)
        {
            if (string.Equals(states[i], state, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool HasAction(AccessibilityNodeSnapshot node, AccessibilityActionKind action)
    {
        if (node is null) return false;
        var actions = node.Actions;
        for (int i = 0; i < actions.Count; i++)
        {
            if (actions[i] == action) return true;
        }
        return false;
    }

    /// <summary>把 ARIA 角色映射为 Android <c>AccessibilityNodeInfo.ClassName</c>。</summary>
    public static string MapAndroidClassName(string? role) => (role ?? string.Empty).ToLowerInvariant() switch
    {
        "button" or "menuitem" => "android.widget.Button",
        "checkbox" or "menuitemcheckbox" => "android.widget.CheckBox",
        "radio" or "menuitemradio" => "android.widget.RadioButton",
        "switch" => "android.widget.Switch",
        "textbox" or "searchbox" or "combobox" or "spinbutton" => "android.widget.EditText",
        "slider" => "android.widget.SeekBar",
        "progressbar" => "android.widget.ProgressBar",
        "img" or "image" => "android.widget.ImageView",
        "list" or "listbox" or "menu" => "android.widget.ListView",
        "grid" or "table" => "android.widget.GridView",
        "tablist" => "android.widget.TabWidget",
        "tab" => "android.app.ActionBar$Tab",
        "link" or "heading" or "text" or "statictext" or "paragraph" or "status" or "alert" => "android.widget.TextView",
        _ => "android.view.View",
    };

    /// <summary>
    /// 节点自身是否应作为 Android 无障碍焦点与触摸浏览目标（<c>ImportantForAccessibility</c>）。
    /// 虚拟根节点（<c>role="root"</c>）及既无文本/描述也不可交互的纯结构容器返回 false，
    /// 避免 TalkBack 落到无名全屏容器或空包装节点上（#293、#292）。
    /// </summary>
    public static bool IsImportantForAndroidAccessibility(AccessibilityNodeSnapshot node, bool selfVisible)
    {
        if (node is null || !selfVisible) return false;
        string role = (node.Role ?? string.Empty).ToLowerInvariant();
        if (role == "root") return false;
        if (IsClickable(node) || IsFocusable(node) || IsEditable(node) || IsCheckable(node) || IsScrollable(node))
            return true;
        if (IsHeading(node) || node.LiveRegion != AccessibilityPoliteness.Off)
            return true;
        return !string.IsNullOrWhiteSpace(node.Name)
            || !string.IsNullOrWhiteSpace(node.Description)
            || !string.IsNullOrWhiteSpace(node.Value)
            || !string.IsNullOrWhiteSpace(node.Text?.Value);
    }

    public static IEnumerable<string> FindAndroidNodesByText(
        IReadOnlyDictionary<string, AccessibilityNodeSnapshot> nodes, string? root, string? query)
    {
        if (root is null || string.IsNullOrEmpty(query)) yield break;
        var pending = new Stack<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        pending.Push(root);
        while (pending.Count > 0)
        {
            string id = pending.Pop();
            if (!visited.Add(id) || !nodes.TryGetValue(id, out var node)) continue;
            ResolveAndroidTextAndDescription(node, IsEditable(node), out var text, out var description);
            if (text?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                description?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                yield return id;
            for (int i = node.ChildIds.Count - 1; i >= 0; i--) pending.Push(node.ChildIds[i]);
        }
    }

    /// <summary>
    /// 解析 Android 节点的 <c>Text</c> 与 <c>ContentDescription</c>：
    /// 文本与带标签的控件优先填充 <c>Text</c>（避免与 <c>ContentDescription</c> 混用或重复），
    /// 图片/滑块/进度条及可编辑框则将名称放入 <c>ContentDescription</c>。
    /// </summary>
    public static void ResolveAndroidTextAndDescription(
        AccessibilityNodeSnapshot node,
        bool editable,
        out string? text,
        out string? contentDescription)
    {
        if (node is null)
        {
            text = null;
            contentDescription = null;
            return;
        }
        if (editable)
        {
            text = node.Text?.Value ?? node.Value;
            contentDescription = node.Name;
            return;
        }
        string role = (node.Role ?? string.Empty).ToLowerInvariant();
        bool prefersText = role is "button" or "menuitem" or "checkbox" or "menuitemcheckbox"
            or "radio" or "menuitemradio" or "switch" or "tab" or "link" or "heading"
            or "text" or "statictext" or "paragraph" or "status" or "alert"
            or "listitem" or "option" or "treeitem" or "cell" or "columnheader" or "rowheader";
        if (prefersText && !string.IsNullOrEmpty(node.Name) && string.IsNullOrEmpty(node.Value))
        {
            text = node.Name;
            contentDescription = !string.IsNullOrEmpty(node.Description)
                && !string.Equals(node.Description, node.Name, StringComparison.Ordinal)
                ? node.Description
                : null;
            return;
        }
        contentDescription = node.Name ?? node.Description;
        text = node.Value;
    }

    /// <summary>
    /// 节点当前是否对移动端用户可见：非不可达离屏、非隐藏，且在已提供可见裁剪边界时具有非空面积。
    /// 滚动容器内视口下方（below-the-fold）的节点虽然 <see cref="AccessibilityNodeSnapshot.IsOffscreen"/> 为 false，
    /// 但其 <see cref="AccessibilityNodeSnapshot.VisibleBounds"/> 为空，因此返回 false。
    /// </summary>
    public static bool IsVisibleToUser(AccessibilityNodeSnapshot node)
    {
        if (node is null || node.IsOffscreen || HasState(node, "hidden")) return false;
        if (node.VisibleBounds is { } visible)
            return visible.IsFinite && visible.Width > 0 && visible.Height > 0;
        return true;
    }

    /// <summary>
    /// 结合宿主视口（窗口客户区逻辑坐标）判断节点当前是否对用户可见：
    /// 除了 <see cref="IsVisibleToUser(AccessibilityNodeSnapshot)"/> 外，还要求有效边界非空且与宿主视口相交，
    /// 避免视口外节点被 Android 裁成 <c>[0,0][0,0]</c> 却仍以 <c>visible-to-user=true</c> 暴露。
    /// </summary>
    public static bool IsVisibleToUser(AccessibilityNodeSnapshot node, Rect hostClientBounds)
    {
        if (!IsVisibleToUser(node)) return false;
        var effective = node.VisibleBounds ?? node.Bounds;
        if (!effective.IsFinite || effective.Width <= 0 || effective.Height <= 0) return false;
        if (hostClientBounds.IsFinite && hostClientBounds.Width > 0 && hostClientBounds.Height > 0)
            return effective.Intersects(hostClientBounds);
        return true;
    }

    /// <summary>节点是否支持滚动到可见（未处于不可达离屏或隐藏状态且包含 <see cref="AccessibilityActionKind.ScrollIntoView"/>）。</summary>
    public static bool CanShowOnScreen(AccessibilityNodeSnapshot node) =>
        node is not null
        && !node.IsOffscreen
        && !HasState(node, "hidden")
        && HasAction(node, AccessibilityActionKind.ScrollIntoView);

    /// <summary>
    /// 解析节点提供给移动端无障碍树的可见性与有效边界（窗口客户区逻辑坐标）：
    /// <list type="bullet">
    /// <item>节点自身在视口内可见时，返回裁剪到宿主视口的有效边界，<paramref name="selfVisible"/> 为 true。</item>
    /// <item>根节点或仅起分组作用的零尺寸容器（如 <c>display: contents</c>）若自身不可见但存在可见后代，
    /// 则返回可见后代的并集以保持树连通，同时 <paramref name="selfVisible"/> 为 false（容器自身不暴露为可点击/可聚焦）。</item>
    /// <item>不可达离屏、隐藏、折叠或整棵子树都在视口外的节点返回 false，且 <paramref name="selfVisible"/> 为 false。</item>
    /// </list>
    /// </summary>
    public static bool TryResolveVisibleBounds(
        AccessibilitySnapshot snapshot,
        AccessibilityNodeSnapshot node,
        Rect hostClientBounds,
        out Rect resolvedBounds,
        out bool selfVisible)
    {
        Dictionary<string, AccessibilityNodeSnapshot>? index = null;
        if (snapshot is not null && node is not null && node.ChildIds.Count > 0)
        {
            index = new Dictionary<string, AccessibilityNodeSnapshot>(snapshot.Nodes.Count, StringComparer.Ordinal);
            for (int i = 0; i < snapshot.Nodes.Count; i++)
            {
                var item = snapshot.Nodes[i];
                if (!index.ContainsKey(item.Id)) index.Add(item.Id, item);
            }
        }
        return TryResolveVisibleBounds(index, node, hostClientBounds, out resolvedBounds, out selfVisible);
    }

    /// <summary>使用预先索引的节点表执行 <see cref="TryResolveVisibleBounds(AccessibilitySnapshot, AccessibilityNodeSnapshot, Rect, out Rect, out bool)"/>（O(1) 查找）。</summary>
    public static bool TryResolveVisibleBounds(
        IReadOnlyDictionary<string, AccessibilityNodeSnapshot>? nodesById,
        AccessibilityNodeSnapshot? node,
        Rect hostClientBounds,
        out Rect resolvedBounds,
        out bool selfVisible)
    {
        if (node is null)
        {
            selfVisible = false;
            resolvedBounds = Rect.Empty;
            return false;
        }

        selfVisible = IsVisibleToUser(node, hostClientBounds);
        if (selfVisible)
        {
            var bounds = node.VisibleBounds ?? node.Bounds;
            if (hostClientBounds.IsFinite && hostClientBounds.Width > 0 && hostClientBounds.Height > 0)
                bounds = IntersectRect(bounds, hostClientBounds);
            if (bounds.IsFinite && bounds.Width > 0 && bounds.Height > 0)
            {
                resolvedBounds = bounds;
                return true;
            }
            selfVisible = false;
        }

        // 根节点保持可见以维持无障碍树连通（即使根自身内容高为 0）。
        if (node.ParentId is null && !HasState(node, "hidden"))
        {
            if (hostClientBounds.IsFinite && hostClientBounds.Width > 0 && hostClientBounds.Height > 0)
            {
                resolvedBounds = hostClientBounds;
                return true;
            }
            if (node.Bounds.IsFinite && node.Bounds.Width > 0 && node.Bounds.Height > 0)
            {
                resolvedBounds = node.Bounds;
                return true;
            }
        }

        // 非隐藏容器自身无有效面积（例如 display: contents 或 overflow: visible 包装盒）但包含可见后代时，
        // 保持树路径可达并取可见后代并集作为容器边界；selfVisible 仍为 false，容器自身不会成为可点击/可聚焦节点。
        if (!HasState(node, "hidden") && node.ChildIds.Count > 0 && nodesById is not null
            && TryComputeVisibleDescendantsBounds(nodesById, node, hostClientBounds, out var union))
        {
            resolvedBounds = union;
            return true;
        }

        resolvedBounds = Rect.Empty;
        return false;
    }

    static bool TryComputeVisibleDescendantsBounds(
        IReadOnlyDictionary<string, AccessibilityNodeSnapshot> nodesById,
        AccessibilityNodeSnapshot root,
        Rect hostClientBounds,
        out Rect union)
    {
        bool any = false;
        float minL = 0, minT = 0, maxR = 0, maxB = 0;
        var visited = new HashSet<string>(StringComparer.Ordinal) { root.Id };
        var stack = new Stack<AccessibilityNodeSnapshot>();
        for (int i = root.ChildIds.Count - 1; i >= 0; i--)
            if (nodesById.TryGetValue(root.ChildIds[i], out var child)) stack.Push(child);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!visited.Add(current.Id) || HasState(current, "hidden")) continue;

            if (IsVisibleToUser(current, hostClientBounds))
            {
                var bounds = current.VisibleBounds ?? current.Bounds;
                if (hostClientBounds.IsFinite && hostClientBounds.Width > 0 && hostClientBounds.Height > 0)
                    bounds = IntersectRect(bounds, hostClientBounds);
                if (bounds.IsFinite && bounds.Width > 0 && bounds.Height > 0)
                {
                    if (!any)
                    {
                        minL = bounds.Left; minT = bounds.Top; maxR = bounds.Right; maxB = bounds.Bottom;
                        any = true;
                    }
                    else
                    {
                        if (bounds.Left < minL) minL = bounds.Left;
                        if (bounds.Top < minT) minT = bounds.Top;
                        if (bounds.Right > maxR) maxR = bounds.Right;
                        if (bounds.Bottom > maxB) maxB = bounds.Bottom;
                    }
                    continue;
                }
            }

            for (int i = current.ChildIds.Count - 1; i >= 0; i--)
                if (nodesById.TryGetValue(current.ChildIds[i], out var child)) stack.Push(child);
        }

        union = any ? Rect.FromLTRB(minL, minT, maxR, maxB) : Rect.Empty;
        return any;
    }

    static Rect IntersectRect(in Rect a, in Rect b)
    {
        float l = Math.Max(a.Left, b.Left), t = Math.Max(a.Top, b.Top);
        float r = Math.Min(a.Right, b.Right), btm = Math.Min(a.Bottom, b.Bottom);
        return r > l && btm > t ? Rect.FromLTRB(l, t, r, btm) : Rect.Empty;
    }

    public static bool IsCheckable(AccessibilityNodeSnapshot node)
    {
        if (node is null) return false;
        if (HasState(node, "checked") || HasState(node, "mixed") || HasAction(node, AccessibilityActionKind.Toggle))
            return true;
        return (node.Role ?? string.Empty).ToLowerInvariant() is
            "checkbox" or "switch" or "radio" or "menuitemcheckbox" or "menuitemradio";
    }

    public static bool IsClickable(AccessibilityNodeSnapshot node)
    {
        if (node is null || !IsVisibleToUser(node) || HasState(node, "disabled")) return false;
        if (HasAction(node, AccessibilityActionKind.Invoke) || HasAction(node, AccessibilityActionKind.Toggle))
            return true;
        return (node.Role ?? string.Empty).ToLowerInvariant() is
            "button" or "link" or "checkbox" or "switch" or "radio" or "tab" or "menuitem" or "menuitemcheckbox" or "menuitemradio" or "option";
    }

    public static bool IsEditable(AccessibilityNodeSnapshot node)
    {
        if (node is null) return false;
        if (node.Text is not null || HasAction(node, AccessibilityActionKind.SetValue)) return true;
        return (node.Role ?? string.Empty).ToLowerInvariant() is "textbox" or "searchbox" or "combobox" or "spinbutton";
    }

    public static bool IsScrollable(AccessibilityNodeSnapshot node)
    {
        if (node is null || !IsVisibleToUser(node)) return false;
        if (HasAction(node, AccessibilityActionKind.ScrollForward)
            || HasAction(node, AccessibilityActionKind.ScrollBackward)
            || HasAction(node, AccessibilityActionKind.Increment)
            || HasAction(node, AccessibilityActionKind.Decrement))
            return true;
        return (node.Role ?? string.Empty).ToLowerInvariant() is "list" or "listbox" or "grid" or "table" or "tree" or "scrollbar";
    }

    public static bool IsHeading(AccessibilityNodeSnapshot node) =>
        node is not null && (string.Equals(node.Role, "heading", StringComparison.OrdinalIgnoreCase) || node.HeadingLevel is > 0);

    public static bool IsFocusable(AccessibilityNodeSnapshot node)
    {
        if (node is null || !IsVisibleToUser(node) || HasState(node, "disabled")) return false;
        return HasState(node, "focused")
            || HasAction(node, AccessibilityActionKind.Focus)
            || IsClickable(node)
            || IsEditable(node);
    }

    /// <summary>生成实时区域播报文本；无有效文本时返回 null。</summary>
    public static string? BuildLiveRegionAnnouncement(AccessibilityNodeSnapshot node)
    {
        if (node is null || node.LiveRegion == AccessibilityPoliteness.Off) return null;
        if (!string.IsNullOrWhiteSpace(node.Name)) return node.Name;
        if (!string.IsNullOrWhiteSpace(node.Value)) return node.Value;
        if (!string.IsNullOrWhiteSpace(node.Description)) return node.Description;
        return null;
    }

    /// <summary>判断文本指定位置附近是否属于从右到左（RTL）书写方向（希伯来语、阿拉伯语、叙利亚语等）。</summary>
    public static bool IsRightToLeftAt(string? text, int index)
    {
        if (string.IsNullOrEmpty(text)) return false;
        int len = text!.Length;
        int start = Math.Max(0, Math.Min(index, len - 1));
        for (int i = start; i < len; i++)
        {
            int dir = ClassifyDirection(text[i]);
            if (dir != 0) return dir < 0;
        }
        for (int i = start - 1; i >= 0; i--)
        {
            int dir = ClassifyDirection(text[i]);
            if (dir != 0) return dir < 0;
        }
        return false;
    }

    static int ClassifyDirection(char c)
    {
        // Strong RTL blocks: Hebrew (0590-05FF), Arabic (0600-06FF), Syriac/Thaana/NKo (0700-08FF),
        // Hebrew/Arabic Presentation Forms (FB1D-FDFF, FE70-FEFF)
        if ((c >= 0x0590 && c <= 0x08FF)
            || (c >= 0xFB1D && c <= 0xFDFF)
            || (c >= 0xFE70 && c <= 0xFEFF))
            return -1;
        if (char.IsLetter(c))
            return 1;
        return 0;
    }
}

/// <summary>
/// 移动端原生消息框的按钮布局（iOS UIAlertController、Android AlertDialog 与 HarmonyOS showDialog 共用，纯逻辑）。
/// 确认按钮在前；自定义文字优先，否则用传入的系统默认文字；YesNoCancel 的第三个按钮固定为取消。
/// HarmonyOS 的确认按钮在最右，用 <see cref="ButtonsConfirmLast"/>。
/// </summary>
public static class MobileDialogLayout
{
    /// <summary>按钮文字、对应结果，以及取消按钮的下标（没有取消按钮时为 -1）。</summary>
    public static (string[] Labels, MessageBoxResult[] Results, int CancelIndex) Buttons(
        MessageBoxOptions options,
        string ok = "OK", string cancel = "Cancel", string yes = "Yes", string no = "No")
    {
        ArgumentNullException.ThrowIfNull(options);
        string? confirmText = string.IsNullOrEmpty(options.ConfirmText) ? null : options.ConfirmText;
        string? cancelText = string.IsNullOrEmpty(options.CancelText) ? null : options.CancelText;
        return options.Buttons switch
        {
            MessageBoxButtons.OkCancel => (new[] { confirmText ?? ok, cancelText ?? cancel },
                new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, 1),
            MessageBoxButtons.YesNo => (new[] { confirmText ?? yes, cancelText ?? no },
                new[] { MessageBoxResult.Yes, MessageBoxResult.No }, 1),
            MessageBoxButtons.YesNoCancel => (new[] { confirmText ?? yes, cancelText ?? no, cancel },
                new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel }, 2),
            _ => (new[] { confirmText ?? ok }, new[] { MessageBoxResult.Ok }, -1),
        };
    }

    /// <summary>
    /// 确认按钮放在最后的布局（HarmonyOS 弹窗习惯：取消 / 否在左，确认在右）：<see cref="Buttons"/> 的逆序，取消下标随之调整。
    /// </summary>
    public static (string[] Labels, MessageBoxResult[] Results, int CancelIndex) ButtonsConfirmLast(
        MessageBoxOptions options,
        string ok = "OK", string cancel = "Cancel", string yes = "Yes", string no = "No")
    {
        var (labels, results, cancelIndex) = Buttons(options, ok, cancel, yes, no);
        Array.Reverse(labels);
        Array.Reverse(results);
        return (labels, results, cancelIndex < 0 ? -1 : labels.Length - 1 - cancelIndex);
    }

    /// <summary>用户用返回键 / 点外部关闭对话框时的结果：有取消按钮时视为取消，否则为 <see cref="MessageBoxResult.None"/>。</summary>
    public static MessageBoxResult DismissResult(MessageBoxOptions options) =>
        options.Buttons == MessageBoxButtons.Ok ? MessageBoxResult.None : MessageBoxResult.Cancel;

    /// <summary>
    /// 「是 / 否」按钮的默认文字。系统没有可用的本地化版本：Android 的 <c>android.R.string.yes / no</c> 在 AOSP 中就是
    /// 「OK / Cancel」的别名（YesNoCancel 会显示成「确定 / 取消 / 取消」），UIKit 的字符串表也只有 No 没有 Yes。
    /// 文字表与 macOS 共用（<c>src/Shared/Platform/MessageBoxButtonLabels.cs</c>），这里只做转发。
    /// </summary>
    public static (string Yes, string No) YesNoLabels(string? language) => MessageBoxButtonLabels.YesNo(language);
}

/// <summary>移动端分享文件时对 <see cref="StorageFile.Path"/> 的分类。</summary>
public enum MobileSharePathKind
{
    /// <summary>空、相对路径或无法识别的定位串：只能经 <see cref="StorageFile.OpenReadAsync"/> 读取内容。</summary>
    Unresolved,

    /// <summary>已经是 <c>content://</c> URI（SAF 选择结果、其他应用的 ContentProvider）。</summary>
    ContentUri,

    /// <summary>本机绝对路径（含 <c>file://</c> URI 转换后的路径）。</summary>
    LocalFile,
}

/// <summary>
/// 系统分享的纯逻辑（Android <c>ACTION_SEND</c> / <c>ACTION_SEND_MULTIPLE</c> 与 <c>AwAUIFileProvider</c> 共用）：
/// 路径分类、文件提供器根目录映射、URI 路径段校验与分享 MIME 类型。
/// </summary>
public static class MobileShareLogic
{
    /// <summary>不在文件提供器根目录下的文件先复制到缓存目录下的这个子目录再分享。</summary>
    public const string StagingDirectoryName = "awaui-share";

    /// <summary>多于一个文件时用 <c>ACTION_SEND_MULTIPLE</c>。</summary>
    public static bool UseSendMultiple(int fileCount) => fileCount > 1;

    /// <summary>按扩展名取单个文件的 MIME 类型；未知扩展名用 <c>*/*</c>（分享目标据此筛选，不能谎报具体类型）。</summary>
    public static string MimeTypeForFile(string? fileName) =>
        MobileFileTypeMapping.GuessMimeType(fileName is null ? null : System.IO.Path.GetExtension(fileName), "*/*");

    /// <summary>
    /// 合并多个文件的 MIME 类型作为 Intent 类型：全部相同取该类型，主类型相同取 <c>主类型/*</c>（如 <c>image/*</c>），否则 <c>*/*</c>。
    /// </summary>
    public static string ResolveIntentMimeType(IReadOnlyList<string?> mimeTypes)
    {
        if (mimeTypes is null) throw new ArgumentNullException(nameof(mimeTypes));
        string? common = null;
        string? commonTop = null;
        bool sameExact = true, sameTop = true;
        for (int i = 0; i < mimeTypes.Count; i++)
        {
            string mime = string.IsNullOrWhiteSpace(mimeTypes[i]) ? "*/*" : mimeTypes[i]!.Trim().ToLowerInvariant();
            int slash = mime.IndexOf('/');
            if (slash <= 0 || slash == mime.Length - 1) mime = "*/*";
            string top = mime.Substring(0, mime.IndexOf('/'));
            if (common is null)
            {
                common = mime;
                commonTop = top;
                continue;
            }
            if (!string.Equals(mime, common, StringComparison.Ordinal)) sameExact = false;
            if (!string.Equals(top, commonTop, StringComparison.Ordinal)) sameTop = false;
        }
        if (common is null) return "*/*";
        if (sameExact) return common;
        if (sameTop && commonTop != "*") return commonTop + "/*";
        return "*/*";
    }

    /// <summary>分类 <see cref="StorageFile.Path"/>；<paramref name="localPath"/> 只在 <see cref="MobileSharePathKind.LocalFile"/> 时给出（已做词法规范化）。</summary>
    public static MobileSharePathKind ClassifyPath(string? path, out string? localPath)
    {
        localPath = null;
        if (string.IsNullOrWhiteSpace(path)) return MobileSharePathKind.Unresolved;
        string p = path!.Trim();
        if (p.StartsWith("content://", StringComparison.OrdinalIgnoreCase)) return MobileSharePathKind.ContentUri;
        if (p.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(p, UriKind.Absolute, out var uri) || !uri.IsFile || !string.IsNullOrEmpty(uri.Host))
                return MobileSharePathKind.Unresolved;
            p = uri.LocalPath;
        }
        if (p.Length == 0 || p[0] != '/' || p.IndexOf('\0') >= 0) return MobileSharePathKind.Unresolved;
        localPath = NormalizeAbsolutePath(p);
        return localPath is null ? MobileSharePathKind.Unresolved : MobileSharePathKind.LocalFile;
    }

    /// <summary>
    /// 把规范路径映射到文件提供器的根目录（名称 → 规范绝对路径），选最长匹配；根目录本身或不在任何根下时返回 false。
    /// 调用方先解析符号链接（Java <c>File.getCanonicalPath</c>），这里只做按段的前缀比较。
    /// </summary>
    public static bool TryMapToRoot(string canonicalPath, IReadOnlyList<KeyValuePair<string, string>> roots, out string rootName, out string relativePath)
    {
        rootName = "";
        relativePath = "";
        string? path = NormalizeAbsolutePath(canonicalPath);
        if (path is null || roots is null) return false;
        int best = -1;
        for (int i = 0; i < roots.Count; i++)
        {
            string? root = NormalizeAbsolutePath(roots[i].Value);
            if (root is null || string.IsNullOrEmpty(roots[i].Key)) continue;
            string prefix = root == "/" ? "/" : root + "/";
            if (!path.StartsWith(prefix, StringComparison.Ordinal) || path.Length == prefix.Length) continue;
            if (best >= 0 && root.Length <= best) continue;
            best = root.Length;
            rootName = roots[i].Key;
            relativePath = path.Substring(prefix.Length);
        }
        return best >= 0;
    }

    /// <summary>
    /// 校验 <c>content://</c> URI 的已解码路径段：第一段是根目录名，其余是相对路径；
    /// 空段、<c>.</c>、<c>..</c>、含 <c>/</c> 或 NUL 的段一律拒绝（防止越出根目录）。
    /// </summary>
    public static bool TryParseProviderPath(IReadOnlyList<string>? segments, IReadOnlyCollection<string> rootNames, out string rootName, out string relativePath)
    {
        rootName = "";
        relativePath = "";
        if (segments is null || segments.Count < 2 || rootNames is null) return false;
        bool knownRoot = false;
        foreach (string name in rootNames)
        {
            if (string.Equals(name, segments[0], StringComparison.Ordinal)) { knownRoot = true; break; }
        }
        if (!knownRoot) return false;
        var parts = new string[segments.Count - 1];
        for (int i = 1; i < segments.Count; i++)
        {
            string s = segments[i];
            if (string.IsNullOrEmpty(s) || s == "." || s == ".." || s.IndexOf('/') >= 0 || s.IndexOf('\0') >= 0) return false;
            parts[i - 1] = s;
        }
        rootName = segments[0];
        relativePath = string.Join("/", parts);
        return true;
    }

    /// <summary>暂存副本的文件名：去掉目录部分与不安全字符，保留扩展名；没有可用名称时用 <c>shared</c>。</summary>
    public static string SafeFileName(string? name)
    {
        string n = (name ?? "").Replace('\\', '/');
        int slash = n.LastIndexOf('/');
        if (slash >= 0) n = n.Substring(slash + 1);
        var sb = new System.Text.StringBuilder(n.Length);
        foreach (char c in n)
            sb.Append(char.IsControl(c) || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|' ? '_' : c);
        n = sb.ToString().Trim().TrimStart('.');
        return n.Length == 0 ? "shared" : n;
    }

    /// <summary>词法规范化绝对路径（合并多余的 <c>/</c>、处理 <c>.</c> 与 <c>..</c>，去掉末尾 <c>/</c>）；不是绝对路径返回 null。</summary>
    static string? NormalizeAbsolutePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path![0] != '/') return null;
        var stack = new List<string>();
        foreach (string part in path.Split('/'))
        {
            if (part.Length == 0 || part == ".") continue;
            if (part == "..")
            {
                if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                continue;
            }
            stack.Add(part);
        }
        return "/" + string.Join("/", stack);
    }
}

/// <summary>
/// 刷新率投票的判定（纯逻辑）：连续出帧（动画、滚动、手势）时请求屏幕的最高刷新率，停止出帧一段时间后撤销，
/// 让可变刷新率屏幕在静止时降频省电。时间为单调时钟的纳秒数。
/// </summary>
public sealed class FrameRateVote
{
    /// <summary>两帧间隔不超过此值视为连续出帧。</summary>
    public const long ContinuousGapNanos = 100_000_000;

    /// <summary>停止出帧超过此值后撤销投票。</summary>
    public const long IdleNanos = 1_000_000_000;

    long _lastFrame = long.MinValue / 2;

    /// <summary>当前是否请求最高刷新率。</summary>
    public bool Raised { get; private set; }

    /// <summary>执行了一帧。返回 true 表示从此刻起应请求最高刷新率。</summary>
    public bool OnFrame(long frameTimeNanos)
    {
        bool continuous = frameTimeNanos - _lastFrame <= ContinuousGapNanos;
        _lastFrame = frameTimeNanos;
        if (Raised || !continuous) return false;
        Raised = true;
        return true;
    }

    /// <summary>定期检查。返回 true 表示已静止，应撤销请求。</summary>
    public bool OnIdleCheck(long nowNanos)
    {
        if (!Raised || nowNanos - _lastFrame < IdleNanos) return false;
        Raised = false;
        return true;
    }

    /// <summary>表面重建：系统端的投票已随旧表面消失。</summary>
    public void Reset() => Raised = false;
}

/// <summary>
/// 决定画面静止时是否主动回收垃圾。启动与首次打开页面会留下大量存活对象，它们第一次被回收时要整批晋升，主线程停顿十几毫秒；
/// 不处理的话，这次停顿总是发生在分配正多的时候，也就是动画中间。静止时做掉，用户看不见。
/// </summary>
public sealed class IdleCollection
{
    /// <summary>上次回收之后新分配不足这么多时不值得回收（静止页面偶尔走一帧不会反复触发）。</summary>
    public const long MinAllocatedBytes = 1L << 20;

    /// <summary>新分配超过这么多（启动、首次打开页面）时存活对象也多，需要回收两遍。</summary>
    public const long LargeAllocatedBytes = 8L << 20;

    long _allocatedAtLastCollection;

    /// <summary>
    /// 画面已静止；返回应立即执行几遍第 1 代回收（0 表示不必），调用方必须照做。一遍只把存活对象推进一代：
    /// 大批对象只推到第 1 代的话，下一次切换页面又会触发回收，把它们再搬一次。
    /// </summary>
    public int OnIdle(long totalAllocatedBytes)
    {
        long allocated = totalAllocatedBytes - _allocatedAtLastCollection;
        if (allocated < MinAllocatedBytes) return 0;
        _allocatedAtLastCollection = totalAllocatedBytes;
        return allocated < LargeAllocatedBytes ? 1 : 2;
    }
}
