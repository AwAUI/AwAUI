using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.X11;

namespace AwAUI.Linux.Gtk;

/// <summary>
/// GTK3 / GTK4 拖放目标的纯逻辑（不依赖 GTK 原生库，跨平台可测）：
/// GDK 动作位掩码换算、MIME 优先级与格式预览构建、以及复用 <see cref="XdndData"/> 与
/// <see cref="StorageTransferPaths"/> 的负载解码与本地文件/目录分类。
/// </summary>
internal static class GtkDragDropLogic
{
    public const string MimeUriList = "text/uri-list";
    public const string MimeHtml = "text/html";
    public const string MimeTextUtf8 = "text/plain;charset=utf-8";
    public const string MimeUtf8String = "UTF8_STRING";
    public const string MimeTextPlain = "text/plain";
    public const string MimeText = "TEXT";
    public const string MimeString = "STRING";

    // GdkDragAction 位定义在 GTK3 与 GTK4 中不同：GTK3 保留了 DEFAULT (1<<0) 与 PRIVATE (1<<4)。
    public const uint Gtk4ActionNone = 0;
    public const uint Gtk4ActionCopy = 1u << 0;
    public const uint Gtk4ActionMove = 1u << 1;
    public const uint Gtk4ActionLink = 1u << 2;
    public const uint Gtk4ActionAsk = 1u << 3;
    public const uint Gtk4SupportedActions = Gtk4ActionCopy | Gtk4ActionMove | Gtk4ActionLink;

    public const uint Gtk3ActionNone = 0;
    public const uint Gtk3ActionDefault = 1u << 0;
    public const uint Gtk3ActionCopy = 1u << 1;
    public const uint Gtk3ActionMove = 1u << 2;
    public const uint Gtk3ActionLink = 1u << 3;
    public const uint Gtk3ActionPrivate = 1u << 4;
    public const uint Gtk3ActionAsk = 1u << 5;
    public const uint Gtk3SupportedActions = Gtk3ActionCopy | Gtk3ActionMove | Gtk3ActionLink;

    public const DragDropEffects AskEffects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;

    public static readonly IReadOnlyList<string> PreferredMimeTypes = new[]
    {
        MimeUriList,
        MimeHtml,
        MimeTextUtf8,
        MimeUtf8String,
        MimeTextPlain,
        MimeText,
        MimeString,
    };

    /// <summary>将 GTK3 或 GTK4 的 <c>GdkDragAction</c> 位掩码映射为 <see cref="DragDropEffects"/>。</summary>
    public static DragDropEffects FromGdkActions(bool gtk4, uint gdkActions)
    {
        if (gdkActions == 0) return DragDropEffects.None;

        var effects = DragDropEffects.None;
        if (gtk4)
        {
            if ((gdkActions & Gtk4ActionCopy) != 0) effects |= DragDropEffects.Copy;
            if ((gdkActions & Gtk4ActionMove) != 0) effects |= DragDropEffects.Move;
            if ((gdkActions & Gtk4ActionLink) != 0) effects |= DragDropEffects.Link;
            if ((gdkActions & Gtk4ActionAsk) != 0) effects |= AskEffects;
            return effects;
        }

        if ((gdkActions & Gtk3ActionCopy) != 0) effects |= DragDropEffects.Copy;
        if ((gdkActions & Gtk3ActionMove) != 0) effects |= DragDropEffects.Move;
        if ((gdkActions & Gtk3ActionLink) != 0) effects |= DragDropEffects.Link;
        if ((gdkActions & Gtk3ActionAsk) != 0) effects |= AskEffects;
        if (effects == DragDropEffects.None && (gdkActions & Gtk3ActionDefault) != 0)
            effects = DragDropEffects.Copy;
        return effects;
    }

    /// <summary>
    /// 解析源允许的效果；GTK3 某些源在 <c>actions</c> 为空时仅提供 <c>suggestedAction</c>，此时按其回退。
    /// </summary>
    public static DragDropEffects ResolveAllowedEffects(bool gtk4, uint gdkActions, uint suggestedAction = 0)
    {
        var effects = FromGdkActions(gtk4, gdkActions);
        if (effects == DragDropEffects.None && suggestedAction != 0)
            effects = FromGdkActions(gtk4, suggestedAction);
        return effects;
    }

    /// <summary>按源允许集合筛选目标选择的 <see cref="DragDropEffects"/>。</summary>
    public static DragDropEffects FilterEffect(DragDropEffects chosen, DragDropEffects allowed) =>
        chosen & allowed;

    /// <summary>
    /// 将目标选择的效果经 <paramref name="allowed"/> 筛选后收敛为单个 <c>GdkDragAction</c> 位（或 0）。
    /// GTK4 <c>gdk_drop_finish</c> 与信号返回值要求至多包含一个动作位。
    /// </summary>
    public static uint ToSingleGdkAction(bool gtk4, DragDropEffects chosen, DragDropEffects allowed)
    {
        var effective = FilterEffect(chosen, allowed);
        if ((effective & DragDropEffects.Copy) != 0) return gtk4 ? Gtk4ActionCopy : Gtk3ActionCopy;
        if ((effective & DragDropEffects.Move) != 0) return gtk4 ? Gtk4ActionMove : Gtk3ActionMove;
        if ((effective & DragDropEffects.Link) != 0) return gtk4 ? Gtk4ActionLink : Gtk3ActionLink;
        return 0;
    }

    /// <summary>判断最终提交的单一动作是否为 Move（用于 GTK3 <c>gtk_drag_finish</c> 的 <c>del</c> 参数）。</summary>
    public static bool IsMoveDeleteAction(bool gtk4, DragDropEffects chosen, DragDropEffects allowed) =>
        ToSingleGdkAction(gtk4, chosen, allowed) == (gtk4 ? Gtk4ActionMove : Gtk3ActionMove);

    /// <summary>按优先级从源声明的 MIME 列表中选出首个受支持的目标格式。</summary>
    public static string? ChoosePreferredMime(IReadOnlyList<string>? offeredMimes)
    {
        if (offeredMimes is null || offeredMimes.Count == 0) return null;

        for (int p = 0; p < PreferredMimeTypes.Count; p++)
        {
            string candidate = PreferredMimeTypes[p];
            for (int i = 0; i < offeredMimes.Count; i++)
            {
                if (string.Equals(offeredMimes[i], candidate, StringComparison.OrdinalIgnoreCase))
                    return offeredMimes[i];
            }
        }

        for (int i = 0; i < offeredMimes.Count; i++)
        {
            string mime = offeredMimes[i];
            if (!string.IsNullOrWhiteSpace(mime) && IsTextMime(mime))
                return mime;
        }

        return null;
    }

    /// <summary>返回按优先级排序且源实际提供的受支持 MIME 列表（用于 GTK4 <c>gdk_drop_read_async</c>）。</summary>
    public static IReadOnlyList<string> GetPreferredReadMimes(IReadOnlyList<string>? offeredMimes)
    {
        if (offeredMimes is null || offeredMimes.Count == 0) return Array.Empty<string>();

        var result = new List<string>(PreferredMimeTypes.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int p = 0; p < PreferredMimeTypes.Count; p++)
        {
            string candidate = PreferredMimeTypes[p];
            for (int i = 0; i < offeredMimes.Count; i++)
            {
                string mime = offeredMimes[i];
                if (string.Equals(mime, candidate, StringComparison.OrdinalIgnoreCase) && seen.Add(mime))
                {
                    result.Add(mime);
                    break;
                }
            }
        }

        for (int i = 0; i < offeredMimes.Count; i++)
        {
            string mime = offeredMimes[i];
            if (!string.IsNullOrWhiteSpace(mime) && IsTextMime(mime) && seen.Add(mime))
                result.Add(mime);
        }

        return result.Count == 0 ? Array.Empty<string>() : result;
    }

    /// <summary>
    /// 进入 / 悬停阶段的格式预览数据：按 MIME 登记到 <see cref="DataTransfer.Custom"/>（值为空字节数组），
    /// 与 X11 <see cref="XdndProtocol.CreateFormatOnlyTransfer"/> 和 <c>FileDropControlBase</c> 约定一致。
    /// </summary>
    public static DataTransfer CreateFormatOnlyTransfer(IReadOnlyList<string>? offeredMimes)
    {
        var data = new DataTransfer();
        if (offeredMimes is null || offeredMimes.Count == 0) return data;

        for (int i = 0; i < offeredMimes.Count; i++)
        {
            string mime = offeredMimes[i];
            if (string.IsNullOrWhiteSpace(mime)) continue;

            if (string.Equals(mime, MimeUriList, StringComparison.OrdinalIgnoreCase))
            {
                data.Custom[MimeUriList] = Array.Empty<byte>();
            }
            else if (string.Equals(mime, MimeHtml, StringComparison.OrdinalIgnoreCase))
            {
                data.Custom[MimeHtml] = Array.Empty<byte>();
            }
            else if (string.Equals(mime, MimeTextUtf8, StringComparison.OrdinalIgnoreCase)
                || string.Equals(mime, MimeUtf8String, StringComparison.OrdinalIgnoreCase))
            {
                data.Custom[MimeTextUtf8] = Array.Empty<byte>();
            }
            else if (IsTextMime(mime))
            {
                data.Custom[MimeTextPlain] = Array.Empty<byte>();
            }
            else if (!data.Custom.ContainsKey(mime))
            {
                data.Custom[mime] = Array.Empty<byte>();
            }
        }

        return data;
    }

    /// <summary>
    /// 解码放下阶段收到的原始字节为 <see cref="DataTransfer"/>；<c>text/uri-list</c> 经
    /// <see cref="XdndData.ParseUriList"/> 与 <see cref="StorageTransferPaths.ClassifyLocalPaths"/>
    /// 分离本地文件、本地目录与非本地 URI。
    /// </summary>
    public static DataTransfer? DecodePayload(
        string? mimeType,
        byte[]? bytes,
        Func<string, StorageFile> fileFactory,
        Func<string, StorageFolder> folderFactory,
        Func<string, bool>? isDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(fileFactory);
        ArgumentNullException.ThrowIfNull(folderFactory);

        if (string.IsNullOrWhiteSpace(mimeType) || bytes is null || bytes.Length == 0 || bytes.Length > XdndData.MaxBytes)
            return null;

        string actualMime = mimeType!.Trim();
        if (string.Equals(actualMime, MimeUriList, StringComparison.OrdinalIgnoreCase))
        {
            var parsed = XdndData.ParseUriList(XdndData.DecodeUtf8Text(bytes));
            if (parsed.IsEmpty) return null;

            StorageTransferPaths.ClassifyLocalPaths(
                parsed.Files,
                fileFactory,
                folderFactory,
                out var files,
                out var folders,
                isDirectory);

            return new DataTransfer
            {
                Files = files,
                Folders = folders,
                Uris = parsed.Uris,
            };
        }

        if (string.Equals(actualMime, MimeHtml, StringComparison.OrdinalIgnoreCase))
        {
            string? html = XdndData.DecodeUtf8Text(bytes);
            return html is null ? null : new DataTransfer { Html = html };
        }

        if (IsTextMime(actualMime))
        {
            string? text = string.Equals(actualMime, MimeString, StringComparison.OrdinalIgnoreCase)
                || string.Equals(actualMime, MimeText, StringComparison.OrdinalIgnoreCase)
                ? XdndData.DecodeLatin1Text(bytes)
                : XdndData.DecodeUtf8Text(bytes);
            return text is null ? null : new DataTransfer { Text = text };
        }

        var custom = new DataTransfer();
        custom.Custom[actualMime] = bytes;
        return custom;
    }

    public static bool IsTextMime(string mime) =>
        string.Equals(mime, MimeTextUtf8, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mime, MimeUtf8String, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mime, MimeTextPlain, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mime, MimeText, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mime, MimeString, StringComparison.OrdinalIgnoreCase)
        || mime.StartsWith("text/plain;", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// GTK3 / GTK4 共享的窗口拖放目标状态机：维护格式预览、允许效果筛选、GTK3 延迟离开（规避
/// <c>drag-leave</c> 先于 <c>drag-drop</c> 触发）与异步放下收尾。
/// </summary>
internal sealed class GtkDragTargetSession
{
    DataTransfer _formatData = new();
    IReadOnlyList<string> _offeredMimes = Array.Empty<string>();
    string? _preferredMime;
    Point _lastPosition;
    DragDropEffects _allowedEffects;
    DragDropEffects _lastChosen;
    KeyModifiers _lastModifiers;
    bool _isEntered;
    bool _dropPending;
    bool _leavePending;
    int _leaveGeneration;

    public bool IsEntered => _isEntered;
    public bool IsDropPending => _dropPending;
    public bool IsLeavePending => _leavePending;
    public IReadOnlyList<string> OfferedMimes => _offeredMimes;
    public string? PreferredMime => _preferredMime;
    public Point LastPosition => _lastPosition;
    public DragDropEffects AllowedEffects => _allowedEffects;
    public DragDropEffects LastChosenEffect => _lastChosen;
    public KeyModifiers LastModifiers => _lastModifiers;

    public DragDropEffects HandleEnter(
        IWindowDragDropEvents? target,
        IReadOnlyList<string>? offeredMimes,
        Point position,
        DragDropEffects allowedEffects,
        KeyModifiers modifiers)
    {
        // 若上一次拖动未正常离开，先补发配对的 OnDragLeave 再开始新会话。
        if (_isEntered && !_dropPending)
            target?.OnDragLeave();

        _leavePending = false;
        _leaveGeneration++;
        _dropPending = false;
        _offeredMimes = offeredMimes ?? Array.Empty<string>();
        _preferredMime = GtkDragDropLogic.ChoosePreferredMime(_offeredMimes);
        _formatData = GtkDragDropLogic.CreateFormatOnlyTransfer(_offeredMimes);
        _lastPosition = position;
        _allowedEffects = allowedEffects;
        _lastModifiers = modifiers;
        _isEntered = false;
        _lastChosen = DragDropEffects.None;

        if (target is null || _preferredMime is null || allowedEffects == DragDropEffects.None)
            return DragDropEffects.None;

        var ev = new RawDragEvent(_formatData, position, allowedEffects, modifiers);
        DragDropEffects chosen = GtkDragDropLogic.FilterEffect(target.OnDragEnter(ev), allowedEffects);
        _isEntered = true;
        _lastChosen = chosen;
        return chosen;
    }

    public DragDropEffects HandleMotion(
        IWindowDragDropEvents? target,
        IReadOnlyList<string>? offeredMimes,
        Point position,
        DragDropEffects allowedEffects,
        KeyModifiers modifiers)
    {
        _leavePending = false;
        _leaveGeneration++;

        if (!_isEntered)
            return HandleEnter(target, offeredMimes, position, allowedEffects, modifiers);

        _lastPosition = position;
        _allowedEffects = allowedEffects;
        _lastModifiers = modifiers;

        if (offeredMimes is { Count: > 0 } && _offeredMimes.Count == 0)
        {
            _offeredMimes = offeredMimes;
            _preferredMime = GtkDragDropLogic.ChoosePreferredMime(_offeredMimes);
            _formatData = GtkDragDropLogic.CreateFormatOnlyTransfer(_offeredMimes);
        }

        if (target is null || _preferredMime is null || allowedEffects == DragDropEffects.None)
        {
            _lastChosen = DragDropEffects.None;
            return DragDropEffects.None;
        }

        var ev = new RawDragEvent(_formatData, position, allowedEffects, modifiers);
        DragDropEffects chosen = GtkDragDropLogic.FilterEffect(target.OnDragOver(ev), allowedEffects);
        _lastChosen = chosen;
        return chosen;
    }

    /// <summary>立即处理离开（GTK4 <c>drag-leave</c>）。异步读取进行中时忽略，由收尾阶段处理。</summary>
    public void HandleLeave(IWindowDragDropEvents? target)
    {
        if (_dropPending) return;
        bool wasEntered = _isEntered;
        ResetCore();
        if (wasEntered) target?.OnDragLeave();
    }

    /// <summary>
    /// 登记延迟离开（GTK3 在 <c>drag-drop</c> 前总会先发 <c>drag-leave</c>）。
    /// 返回非零令牌供主循环下一次迭代调用 <see cref="FlushDeferredLeave"/>；返回 0 表示无需调度。
    /// </summary>
    public int ScheduleDeferredLeave()
    {
        if (!_isEntered || _dropPending) return 0;
        _leavePending = true;
        return ++_leaveGeneration;
    }

    /// <summary>执行尚未被 <c>drag-drop</c> 或 <c>drag-motion</c> 取消的延迟离开。</summary>
    public void FlushDeferredLeave(int generation, IWindowDragDropEvents? target)
    {
        if (generation == 0 || !_leavePending || _leaveGeneration != generation || _dropPending) return;
        bool wasEntered = _isEntered;
        ResetCore();
        if (wasEntered) target?.OnDragLeave();
    }

    /// <summary>
    /// 准备开始放下读取：校验是否已进入且上次悬停被接受。拒绝时若已进入则立即补发 <c>OnDragLeave</c>。
    /// </summary>
    public bool TryBeginDrop(
        IWindowDragDropEvents? target,
        Point position,
        DragDropEffects allowedEffects,
        KeyModifiers modifiers,
        out string? preferredMime)
    {
        _leavePending = false;
        _leaveGeneration++;

        _lastPosition = position;
        _lastModifiers = modifiers;
        if (allowedEffects != DragDropEffects.None)
            _allowedEffects = allowedEffects;

        if (target is null || !_isEntered || _lastChosen == DragDropEffects.None
            || _allowedEffects == DragDropEffects.None || string.IsNullOrEmpty(_preferredMime))
        {
            bool wasEntered = _isEntered;
            ResetCore();
            if (wasEntered) target?.OnDragLeave();
            preferredMime = null;
            return false;
        }

        _dropPending = true;
        preferredMime = _preferredMime;
        return true;
    }

    /// <summary>
    /// 完成放下读取并向监听者派发 <c>OnDrop</c>；若数据为空或解码失败则补发 <c>OnDragLeave</c>。
    /// </summary>
    public DragDropEffects CompleteDrop(
        IWindowDragDropEvents? target,
        DataTransfer? payload,
        out DragDropEffects allowedUsed)
    {
        bool wasEntered = _isEntered;
        Point pos = _lastPosition;
        DragDropEffects allowed = _allowedEffects;
        KeyModifiers mods = _lastModifiers;
        allowedUsed = allowed;
        ResetCore();

        if (target is null || payload is null || payload.IsEmpty || allowed == DragDropEffects.None)
        {
            if (wasEntered) target?.OnDragLeave();
            return DragDropEffects.None;
        }

        var ev = new RawDragEvent(payload, pos, allowed, mods);
        return GtkDragDropLogic.FilterEffect(target.OnDrop(ev), allowed);
    }

    /// <summary>读取失败或超时时终止挂起放下，并补发配对的 <c>OnDragLeave</c>。</summary>
    public void FailDrop(IWindowDragDropEvents? target)
    {
        bool wasEntered = _isEntered;
        ResetCore();
        if (wasEntered) target?.OnDragLeave();
    }

    /// <summary>窗口销毁时静默清空状态并使所有延迟令牌失效，不再向已关闭窗口派发事件。</summary>
    public void ResetSilent() => ResetCore();

    void ResetCore()
    {
        _formatData = new DataTransfer();
        _offeredMimes = Array.Empty<string>();
        _preferredMime = null;
        _allowedEffects = DragDropEffects.None;
        _lastChosen = DragDropEffects.None;
        _isEntered = false;
        _dropPending = false;
        _leavePending = false;
        _leaveGeneration++;
    }
}
