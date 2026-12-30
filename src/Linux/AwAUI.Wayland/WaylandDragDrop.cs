using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland;

/// <summary>Parsed <c>text/uri-list</c> payload separating validated local file paths from remote/web URIs.</summary>
internal sealed class WaylandUriList
{
    public static readonly WaylandUriList Empty = new(Array.Empty<string>(), Array.Empty<Uri>());

    public WaylandUriList(IReadOnlyList<string> files, IReadOnlyList<Uri> uris)
    {
        Files = files;
        Uris = uris;
    }

    public IReadOnlyList<string> Files { get; }
    public IReadOnlyList<Uri> Uris { get; }
    public bool IsEmpty => Files.Count == 0 && Uris.Count == 0;
}

/// <summary>Result of negotiating MIME type and DnD actions for a Wayland <c>wl_data_offer</c>.</summary>
internal readonly struct WaylandDragOfferDecision : IEquatable<WaylandDragOfferDecision>
{
    public WaylandDragOfferDecision(bool accepted, string? acceptMime, uint dndActions, uint preferredAction, DragDropEffects chosenEffect)
    {
        Accepted = accepted;
        AcceptMime = acceptMime;
        DndActions = dndActions;
        PreferredAction = preferredAction;
        ChosenEffect = chosenEffect;
    }

    public bool Accepted { get; }
    public string? AcceptMime { get; }
    public uint DndActions { get; }
    public uint PreferredAction { get; }
    public DragDropEffects ChosenEffect { get; }

    public static WaylandDragOfferDecision Rejected => new(false, null, WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE, WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE, DragDropEffects.None);

    public bool Equals(WaylandDragOfferDecision other) =>
        Accepted == other.Accepted
        && string.Equals(AcceptMime, other.AcceptMime, StringComparison.Ordinal)
        && DndActions == other.DndActions
        && PreferredAction == other.PreferredAction
        && ChosenEffect == other.ChosenEffect;

    public override bool Equals(object? obj) => obj is WaylandDragOfferDecision other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int h = Accepted ? 1 : 0;
            h = (h * 397) ^ (AcceptMime is null ? 0 : StringComparer.Ordinal.GetHashCode(AcceptMime));
            h = (h * 397) ^ (int)DndActions;
            h = (h * 397) ^ (int)PreferredAction;
            h = (h * 397) ^ (int)ChosenEffect;
            return h;
        }
    }
}

/// <summary>
/// Pure cross-platform logic for Wayland Drag &amp; Drop: MIME negotiation, <c>wl_data_device_manager</c> action
/// bitmasks, surface-local coordinate conversion, and <c>text/uri-list</c> encoding/decoding.
/// </summary>
internal static class WaylandDragDropLogic
{
    public const int MaxPayloadBytes = 8 * 1024 * 1024;
    public const int MaxUriItems = 4096;
    public const int MaxItemLength = 4096;

    public const string MimeUriList = "text/uri-list";
    public const string MimeHtml = "text/html";
    public const string MimeTextUtf8 = "text/plain;charset=utf-8";
    public const string MimeUtf8String = "UTF8_STRING";
    public const string MimeTextPlain = "text/plain";
    public const string MimeString = "STRING";
    public const string MimeText = "TEXT";

    static readonly string[] PreferredMimeOrder =
    {
        MimeUriList,
        MimeHtml,
        MimeTextUtf8,
        MimeUtf8String,
        MimeTextPlain,
        MimeString,
        MimeText,
    };

    /// <summary>Converts Wayland surface-local 24.8 fixed-point coordinates to a logical <see cref="Point"/>.</summary>
    public static Point SurfaceFixedToLogicalPoint(int fixedX, int fixedY) =>
        new((float)WlFixedToDouble(fixedX), (float)WlFixedToDouble(fixedY));

    /// <summary>Maps Wayland <c>wl_data_offer.source_actions</c> bitmask to <see cref="DragDropEffects"/>.</summary>
    public static DragDropEffects SourceActionsToAllowedEffects(uint sourceActions, bool hasSourceActions)
    {
        if (!hasSourceActions)
            return DragDropEffects.Copy | DragDropEffects.Move;

        var effects = DragDropEffects.None;
        if ((sourceActions & WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY) != 0) effects |= DragDropEffects.Copy;
        if ((sourceActions & WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE) != 0) effects |= DragDropEffects.Move;
        if ((sourceActions & WL_DATA_DEVICE_MANAGER_DND_ACTION_ASK) != 0)
            effects |= DragDropEffects.Copy | DragDropEffects.Move;
        return effects;
    }

    /// <summary>Maps a single Wayland DnD action value to <see cref="DragDropEffects"/>.</summary>
    public static DragDropEffects DndActionToEffect(uint dndAction)
    {
        if ((dndAction & WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE) != 0) return DragDropEffects.Move;
        if ((dndAction & WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY) != 0) return DragDropEffects.Copy;
        if ((dndAction & WL_DATA_DEVICE_MANAGER_DND_ACTION_ASK) != 0) return DragDropEffects.Copy;
        return DragDropEffects.None;
    }

    /// <summary>Maps <see cref="DragDropEffects"/> to a Wayland <c>wl_data_device_manager.dnd_action</c> bitmask.</summary>
    public static uint EffectsToDndActions(DragDropEffects effects)
    {
        uint mask = WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE;
        if ((effects & DragDropEffects.Copy) != 0) mask |= WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY;
        if ((effects & DragDropEffects.Move) != 0) mask |= WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE;
        // Core Wayland DnD v3 has copy/move/ask (no separate link bit); advertise copy when only Link is requested.
        if ((effects & DragDropEffects.Link) != 0 && mask == WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE)
            mask |= WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY;
        return mask;
    }

    /// <summary>Selects the single preferred Wayland DnD action for a target's chosen effect.</summary>
    public static uint PreferredDndAction(DragDropEffects chosen)
    {
        if ((chosen & DragDropEffects.Move) != 0) return WL_DATA_DEVICE_MANAGER_DND_ACTION_MOVE;
        if ((chosen & DragDropEffects.Copy) != 0) return WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY;
        if ((chosen & DragDropEffects.Link) != 0) return WL_DATA_DEVICE_MANAGER_DND_ACTION_COPY;
        return WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE;
    }

    /// <summary>Selects the best MIME type from the source's offered list.</summary>
    public static string? ChoosePreferredMime(IReadOnlyList<string>? offeredMimes)
    {
        if (offeredMimes is null || offeredMimes.Count == 0) return null;
        for (int p = 0; p < PreferredMimeOrder.Length; p++)
        {
            string candidate = PreferredMimeOrder[p];
            for (int i = 0; i < offeredMimes.Count; i++)
            {
                if (string.Equals(offeredMimes[i], candidate, StringComparison.OrdinalIgnoreCase))
                    return offeredMimes[i];
            }
        }
        for (int i = 0; i < offeredMimes.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(offeredMimes[i]))
                return offeredMimes[i];
        }
        return null;
    }

    /// <summary>
    /// Creates a format-only <see cref="DataTransfer"/> for enter/motion hover callbacks before pipe transfer on drop.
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
                if (data.Uris.Count == 0)
                    data.Uris = new[] { new Uri("file:///") };
            }
            else if (string.Equals(mime, MimeHtml, StringComparison.OrdinalIgnoreCase))
            {
                data.Html ??= string.Empty;
            }
            else if (IsTextMime(mime))
            {
                data.Text ??= string.Empty;
            }
            else if (!data.Custom.ContainsKey(mime))
            {
                data.Custom[mime] = Array.Empty<byte>();
            }
        }
        return data;
    }

    /// <summary>Returns the ordered list of MIME types to advertise on <c>wl_data_source.offer</c>.</summary>
    public static IReadOnlyList<string> GetOfferedMimes(DataTransfer? data)
    {
        if (data is null || data.IsEmpty) return Array.Empty<string>();
        var list = new List<string>(8);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string mime)
        {
            if (!string.IsNullOrWhiteSpace(mime) && seen.Add(mime)) list.Add(mime);
        }

        if (BuildUriList(data) is not null)
            Add(MimeUriList);
        if (data.Html is not null)
            Add(MimeHtml);
        if (data.Text is not null)
        {
            Add(MimeTextUtf8);
            Add(MimeTextPlain);
            Add(MimeUtf8String);
        }
        foreach (var pair in data.Custom)
            Add(pair.Key);

        return list;
    }

    /// <summary>Encodes <see cref="DataTransfer"/> content for a requested MIME type on <c>wl_data_source.send</c>.</summary>
    public static byte[]? EncodePayloadForMime(DataTransfer? data, string? mime)
    {
        if (data is null || string.IsNullOrEmpty(mime)) return null;
        string requested = mime!;

        if (data.Custom.TryGetValue(requested, out var customBytes))
            return customBytes;

        if (string.Equals(requested, MimeUriList, StringComparison.OrdinalIgnoreCase))
        {
            string? uriList = BuildUriList(data);
            return uriList is null ? null : Encoding.UTF8.GetBytes(uriList);
        }

        if (string.Equals(requested, MimeHtml, StringComparison.OrdinalIgnoreCase))
        {
            return data.Html is null ? null : Encoding.UTF8.GetBytes(data.Html);
        }

        if (IsTextMime(requested))
        {
            if (data.Text is null) return null;
            if (string.Equals(requested, MimeString, StringComparison.OrdinalIgnoreCase))
            {
                var latin1 = new byte[data.Text.Length];
                for (int i = 0; i < data.Text.Length; i++)
                    latin1[i] = data.Text[i] <= 0xFF ? (byte)data.Text[i] : (byte)'?';
                return latin1;
            }
            return Encoding.UTF8.GetBytes(data.Text);
        }

        return null;
    }

    /// <summary>Decodes received bytes for a negotiated MIME type into a <see cref="DataTransfer"/>.</summary>
    public static DataTransfer? DecodePayloadForMime(
        string? mime,
        byte[]? bytes,
        Func<string, StorageFile>? fileFactory = null,
        Func<string, StorageFolder>? folderFactory = null,
        Func<string, bool>? isDirectory = null)
    {
        if (string.IsNullOrEmpty(mime) || bytes is null) return null;
        string actualMime = mime!;

        if (string.Equals(actualMime, MimeUriList, StringComparison.OrdinalIgnoreCase))
        {
            var parsed = ParseUriList(DecodeUtf8Text(bytes));
            if (parsed.IsEmpty) return null;
            var makeFile = fileFactory ?? (static p => new WaylandStorageFile(p));
            var makeFolder = folderFactory ?? (static p => new LinuxStorageFolder(p));
            StorageTransferPaths.ClassifyLocalPaths(
                parsed.Files,
                makeFile,
                makeFolder,
                out var files,
                out var folders,
                isDirectory);
            return new DataTransfer { Files = files, Folders = folders, Uris = parsed.Uris };
        }

        if (string.Equals(actualMime, MimeHtml, StringComparison.OrdinalIgnoreCase))
        {
            string? html = DecodeUtf8Text(bytes);
            return html is null ? null : new DataTransfer { Html = html };
        }

        if (IsTextMime(actualMime))
        {
            string? text = string.Equals(actualMime, MimeString, StringComparison.OrdinalIgnoreCase)
                || string.Equals(actualMime, MimeText, StringComparison.OrdinalIgnoreCase)
                ? DecodeLatin1Text(bytes)
                : DecodeUtf8Text(bytes);
            return text is null ? null : new DataTransfer { Text = text };
        }

        var custom = new DataTransfer();
        custom.Custom[actualMime] = bytes;
        return custom;
    }

    /// <summary>Parses a <c>text/uri-list</c> string with path traversal &amp; scheme safety filtering.</summary>
    public static WaylandUriList ParseUriList(string? text)
    {
        if (string.IsNullOrEmpty(text)) return WaylandUriList.Empty;
        string source = text!;
        if (source.Length > MaxPayloadBytes) source = source.Substring(0, MaxPayloadBytes);

        var files = new List<string>();
        var uris = new List<Uri>();
        var seenFiles = new HashSet<string>(StringComparer.Ordinal);
        var seenUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;

        foreach (string raw in source.Split('\n'))
        {
            if (count >= MaxUriItems) break;
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line.Length > MaxItemLength) continue;
            if (HasParentSegment(line)) continue;
            if (!Uri.TryCreate(line, UriKind.Absolute, out var uri)) continue;

            if (uri.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase))
            {
                if (!uri.IsFile) continue;
                if (!string.IsNullOrEmpty(uri.Host) && !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
                {
                    if (seenUris.Add(uri.AbsoluteUri)) { uris.Add(uri); count++; }
                    continue;
                }
                // POSIX 路径按原文解码；不用 Uri.LocalPath（随宿主系统而变，Windows 上会把 localhost 映射成 UNC）
                string? localPath = LinuxStoragePath.FromFileUri(line);
                if (localPath is null || !IsSafeLocalPath(localPath)) continue;
                if (seenFiles.Add(localPath)) { files.Add(localPath); count++; }
                continue;
            }

            if (!IsSupportedUriScheme(uri.Scheme)) continue;
            if (seenUris.Add(uri.AbsoluteUri)) { uris.Add(uri); count++; }
        }

        return files.Count == 0 && uris.Count == 0
            ? WaylandUriList.Empty
            : new WaylandUriList(files, uris);
    }

    /// <summary>Serializes <see cref="DataTransfer.Files"/> and <see cref="DataTransfer.Uris"/> to <c>text/uri-list</c>.</summary>
    public static string? BuildUriList(DataTransfer? data)
    {
        if (data is null) return null;
        var sb = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;

        if (data.Files is { } files)
        {
            for (int i = 0; i < files.Count; i++)
            {
                if (count >= MaxUriItems || sb.Length >= MaxPayloadBytes) break;
                string? path = files[i]?.Path;
                if (!IsSafeLocalPath(path)) continue;
                // 与宿主系统无关的 POSIX 编码（new Uri(path) 在 Windows 上不接受 "/tmp/x"）
                if (LinuxStoragePath.ToFileUri(path) is not { } line) continue;
                if (line.Length > MaxItemLength + 16 || !seen.Add(line)) continue;
                if (sb.Length + line.Length + 2 > MaxPayloadBytes) break;
                sb.Append(line).Append("\r\n");
                count++;
            }
        }

        if (data.Folders is { } folders)
        {
            for (int i = 0; i < folders.Count; i++)
            {
                if (count >= MaxUriItems || sb.Length >= MaxPayloadBytes) break;
                string? path = folders[i]?.Path;
                if (!IsSafeLocalPath(path)) continue;
                // 与宿主系统无关的 POSIX 编码（new Uri(path) 在 Windows 上不接受 "/tmp/x"）
                if (LinuxStoragePath.ToFileUri(path) is not { } line) continue;
                if (line.Length > MaxItemLength + 16 || !seen.Add(line)) continue;
                if (sb.Length + line.Length + 2 > MaxPayloadBytes) break;
                sb.Append(line).Append("\r\n");
                count++;
            }
        }

        if (data.Uris is { } uris)
        {
            for (int i = 0; i < uris.Count; i++)
            {
                if (count >= MaxUriItems || sb.Length >= MaxPayloadBytes) break;
                var uri = uris[i];
                if (uri is null || !uri.IsAbsoluteUri) continue;
                if (uri.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase)) continue;
                if (!IsSupportedUriScheme(uri.Scheme)) continue;
                string line = uri.AbsoluteUri;
                if (line.Length > MaxItemLength + 16 || !seen.Add(line)) continue;
                if (sb.Length + line.Length + 2 > MaxPayloadBytes) break;
                sb.Append(line).Append("\r\n");
                count++;
            }
        }

        return sb.Length == 0 ? null : sb.ToString();
    }

    public static bool IsSafeLocalPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string value = path!;
        if (value.Length > MaxItemLength) return false;
        for (int i = 0; i < value.Length; i++)
            if (value[i] < 0x20 || value[i] == 0x7F) return false;
        if (value[0] != '/') return false; // POSIX 绝对路径（Path.IsPathRooted 随宿主系统而变）
        string[] segments = value.Split('/');
        for (int i = 0; i < segments.Length; i++)
            if (segments[i] == "..") return false;
        return true;
    }

    public static string? DecodeUtf8Text(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        return NormalizeText(Encoding.UTF8.GetString(bytes));
    }

    public static string? DecodeLatin1Text(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        int len = Math.Min(bytes.Length, Clipboard.MaxTextLength);
        var chars = new char[len];
        for (int i = 0; i < len; i++) chars[i] = (char)bytes[i];
        return NormalizeText(new string(chars));
    }

    static string? NormalizeText(string text)
    {
        text = Clipboard.NormalizeNewlines(text);
        text = Clipboard.LimitLength(text);
        return text.Length == 0 ? null : text;
    }

    static bool IsTextMime(string mime) =>
        string.Equals(mime, MimeTextUtf8, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mime, MimeUtf8String, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mime, MimeTextPlain, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mime, MimeString, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mime, MimeText, StringComparison.OrdinalIgnoreCase)
        || mime.StartsWith("text/plain;", StringComparison.OrdinalIgnoreCase);

    static bool IsSupportedUriScheme(string scheme)
    {
        switch (scheme.ToLowerInvariant())
        {
            case "http":
            case "https":
            case "ftp":
            case "ftps":
            case "sftp":
            case "ssh":
            case "mailto":
            case "tel":
            case "magnet":
            case "smb":
                return true;
            default:
                return false;
        }
    }

    static bool HasParentSegment(string line) =>
        line.IndexOf("/../", StringComparison.Ordinal) >= 0
        || line.EndsWith("/..", StringComparison.Ordinal)
        || line.IndexOf("/..?", StringComparison.Ordinal) >= 0
        || line.IndexOf("/..#", StringComparison.Ordinal) >= 0;
}

/// <summary>Local file handle created for dropped <c>file://</c> URIs on Wayland.</summary>
internal sealed class WaylandStorageFile : StorageFile
{
    readonly string _path;

    public WaylandStorageFile(string path)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
    }

    public override string Name => System.IO.Path.GetFileName(_path);
    public override string Path => _path;

    public override Task<Stream> OpenReadAsync() =>
        Task.FromResult<Stream>(new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read));

    public override Task<Stream> OpenWriteAsync() =>
        Task.FromResult<Stream>(new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.None));

    public override Task<long> GetSizeAsync()
    {
        try
        {
            var info = new FileInfo(_path);
            return Task.FromResult(info.Exists ? info.Length : -1L);
        }
        catch
        {
            return Task.FromResult(-1L);
        }
    }
}

/// <summary>Tracked metadata for a Wayland <c>wl_data_offer</c> (offered MIME types and v3 DnD actions).</summary>
internal sealed class WaylandDragOfferMetadata
{
    readonly List<string> _mimes = new();

    public IReadOnlyList<string> Mimes => _mimes;
    public uint SourceActions { get; private set; }
    public bool HasSourceActions { get; private set; }
    public uint SelectedAction { get; private set; }

    public void AddMime(string? mime)
    {
        if (string.IsNullOrWhiteSpace(mime)) return;
        for (int i = 0; i < _mimes.Count; i++)
            if (string.Equals(_mimes[i], mime, StringComparison.OrdinalIgnoreCase)) return;
        _mimes.Add(mime!);
    }

    public void SetSourceActions(uint actions)
    {
        SourceActions = actions;
        HasSourceActions = true;
    }

    public void SetSelectedAction(uint action) => SelectedAction = action;
}

/// <summary>
/// Pure testable state machine for incoming Wayland drag-and-drop (<c>wl_data_device</c> target side).
/// </summary>
internal sealed class WaylandDragTargetState
{
    WaylandDragOfferMetadata? _offer;
    DataTransfer _formatData = new();
    DataTransfer? _localData;
    uint _enterSerial;
    Point _lastPosition;
    KeyModifiers _lastModifiers;
    DragDropEffects _allowedEffects;
    DragDropEffects _lastChosen;
    string? _preferredMime;
    bool _entered;

    public bool IsActive => _offer is not null;
    public uint EnterSerial => _enterSerial;
    public Point LastPosition => _lastPosition;
    public DragDropEffects AllowedEffects => _allowedEffects;
    public DragDropEffects LastChosenEffect => _lastChosen;
    public string? PreferredMime => _preferredMime;

    public WaylandDragOfferDecision HandleEnter(
        uint serial,
        IWindowDragDropEvents? target,
        WaylandDragOfferMetadata offer,
        Point position,
        KeyModifiers modifiers,
        DataTransfer? localData = null)
    {
        if (offer is null) throw new ArgumentNullException(nameof(offer));

        _offer = offer;
        _enterSerial = serial;
        _lastPosition = position;
        _lastModifiers = modifiers;
        _localData = localData;
        _preferredMime = WaylandDragDropLogic.ChoosePreferredMime(offer.Mimes);
        _formatData = localData ?? WaylandDragDropLogic.CreateFormatOnlyTransfer(offer.Mimes);
        _allowedEffects = WaylandDragDropLogic.SourceActionsToAllowedEffects(offer.SourceActions, offer.HasSourceActions);
        _entered = false;
        _lastChosen = DragDropEffects.None;

        if (target is null)
            return WaylandDragOfferDecision.Rejected;

        var ev = new RawDragEvent(_formatData, position, _allowedEffects, modifiers);
        DragDropEffects chosen = target.OnDragEnter(ev) & _allowedEffects;
        _entered = true;
        _lastChosen = chosen;
        return BuildDecision(chosen);
    }

    public WaylandDragOfferDecision HandleMotion(
        IWindowDragDropEvents? target,
        Point position,
        KeyModifiers modifiers)
    {
        if (_offer is null) return WaylandDragOfferDecision.Rejected;

        _lastPosition = position;
        _lastModifiers = modifiers;
        _allowedEffects = WaylandDragDropLogic.SourceActionsToAllowedEffects(_offer.SourceActions, _offer.HasSourceActions);
        _preferredMime ??= WaylandDragDropLogic.ChoosePreferredMime(_offer.Mimes);

        if (target is null)
        {
            _lastChosen = DragDropEffects.None;
            return WaylandDragOfferDecision.Rejected;
        }

        var ev = new RawDragEvent(_formatData, position, _allowedEffects, modifiers);
        DragDropEffects chosen = (_entered ? target.OnDragOver(ev) : target.OnDragEnter(ev)) & _allowedEffects;
        _entered = true;
        _lastChosen = chosen;
        return BuildDecision(chosen);
    }

    public void HandleLeave(IWindowDragDropEvents? target)
    {
        bool wasEntered = _entered;
        Reset();
        if (wasEntered) target?.OnDragLeave();
    }

    public (bool CanDrop, DataTransfer? LocalData, string? ReceiveMime) BeginDrop()
    {
        if (_offer is null || !_entered || _lastChosen == DragDropEffects.None)
            return (false, null, null);
        if (_localData is not null)
            return (true, _localData, null);
        string? mime = _preferredMime ?? WaylandDragDropLogic.ChoosePreferredMime(_offer.Mimes);
        return string.IsNullOrEmpty(mime) ? (false, null, null) : (true, null, mime);
    }

    public (DragDropEffects Effect, bool ShouldFinish) CompleteDrop(IWindowDragDropEvents? target, DataTransfer? payload)
    {
        bool wasEntered = _entered;
        Point pos = _lastPosition;
        KeyModifiers mods = _lastModifiers;
        DragDropEffects allowed = _allowedEffects;
        Reset();

        if (target is null || payload is null)
        {
            if (wasEntered) target?.OnDragLeave();
            return (DragDropEffects.None, false);
        }

        DragDropEffects result = target.OnDrop(new RawDragEvent(payload, pos, allowed, mods)) & allowed;
        return (result, result != DragDropEffects.None);
    }

    WaylandDragOfferDecision BuildDecision(DragDropEffects chosen)
    {
        bool accepted = chosen != DragDropEffects.None && (_preferredMime is not null || _localData is not null);
        if (!accepted)
            return WaylandDragOfferDecision.Rejected;

        uint actions = WaylandDragDropLogic.EffectsToDndActions(_allowedEffects);
        uint preferred = WaylandDragDropLogic.PreferredDndAction(chosen);
        if (actions == WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE) actions = preferred;
        return new WaylandDragOfferDecision(true, _preferredMime, actions, preferred, chosen);
    }

    void Reset()
    {
        _offer = null;
        _formatData = new DataTransfer();
        _localData = null;
        _enterSerial = 0;
        _allowedEffects = DragDropEffects.None;
        _lastChosen = DragDropEffects.None;
        _preferredMime = null;
        _entered = false;
    }
}

/// <summary>
/// Pure testable state machine for outgoing Wayland drags (<c>wl_data_source</c> + <c>wl_data_device.start_drag</c>).
/// </summary>
internal sealed class WaylandDragSourceState
{
    TaskCompletionSource<DragDropEffects>? _completion;
    DataTransfer? _data;
    DragDropEffects _allowedEffects;
    uint _negotiatedAction;
    string? _acceptedMime;
    bool _dropPerformed;

    public bool IsActive => _completion is not null;
    public DataTransfer? ActiveData => _data;
    public DragDropEffects AllowedEffects => _allowedEffects;
    public string? AcceptedMime => _acceptedMime;
    public uint NegotiatedAction => _negotiatedAction;
    public bool DropPerformed => _dropPerformed;

    public (Task<DragDropEffects> Task, IReadOnlyList<string> Mimes, uint DndActions, bool Started) TryStart(
        DataTransfer data,
        DragDropEffects allowedEffects)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (_completion is not null || allowedEffects == DragDropEffects.None || data.IsEmpty)
            return (Task.FromResult(DragDropEffects.None), Array.Empty<string>(), WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE, false);

        var mimes = WaylandDragDropLogic.GetOfferedMimes(data);
        if (mimes.Count == 0)
            return (Task.FromResult(DragDropEffects.None), Array.Empty<string>(), WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE, false);

        uint dndActions = WaylandDragDropLogic.EffectsToDndActions(allowedEffects);
        if (dndActions == WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE)
            return (Task.FromResult(DragDropEffects.None), Array.Empty<string>(), WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE, false);

        _completion = new TaskCompletionSource<DragDropEffects>(TaskCreationOptions.RunContinuationsAsynchronously);
        _data = data;
        _allowedEffects = allowedEffects;
        _negotiatedAction = WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE;
        _acceptedMime = null;
        _dropPerformed = false;

        return (_completion.Task, mimes, dndActions, true);
    }

    public void OnTarget(string? mime) => _acceptedMime = mime;

    public void OnAction(uint dndAction) => _negotiatedAction = dndAction;

    public byte[]? OnSend(string? mime) => WaylandDragDropLogic.EncodePayloadForMime(_data, mime);

    public void OnDropPerformed() => _dropPerformed = true;

    public DragDropEffects OnFinished()
    {
        DragDropEffects effect = WaylandDragDropLogic.DndActionToEffect(_negotiatedAction) & _allowedEffects;
        if (effect == DragDropEffects.None && _dropPerformed)
        {
            // v1/v2 compositors may not send wl_data_source.action; fall back to first allowed effect.
            if ((_allowedEffects & DragDropEffects.Copy) != 0) effect = DragDropEffects.Copy;
            else if ((_allowedEffects & DragDropEffects.Move) != 0) effect = DragDropEffects.Move;
            else if ((_allowedEffects & DragDropEffects.Link) != 0) effect = DragDropEffects.Link;
        }
        Complete(effect);
        return effect;
    }

    public void OnCancelled() => Complete(DragDropEffects.None);

    public void Cancel() => Complete(DragDropEffects.None);

    void Complete(DragDropEffects effect)
    {
        var tcs = _completion;
        _completion = null;
        _data = null;
        _allowedEffects = DragDropEffects.None;
        _negotiatedAction = WL_DATA_DEVICE_MANAGER_DND_ACTION_NONE;
        _acceptedMime = null;
        _dropPerformed = false;
        tcs?.TrySetResult(effect);
    }
}

/// <summary>
/// Manages incoming <c>wl_data_offer</c> proxies and <c>wl_data_device</c> drag-and-drop events on a
/// <see cref="WaylandPlatform"/>, routing clipboard selections to <see cref="WaylandClipboard"/>.
/// </summary>
internal sealed unsafe class WaylandDragDropManager : IDisposable
{
    const int ReceiveTimeoutMs = 2000;

    readonly WaylandPlatform _platform;
    readonly Dictionary<IntPtr, TrackedOffer> _offers = new();
    readonly WaylandDragTargetState _targetState = new();

    TrackedOffer? _activeDndOffer;
    WaylandWindow? _activeWindow;
    bool _disposed;

    public WaylandDragDropManager(WaylandPlatform platform)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
    }

    public void OnDataOffer(IntPtr offerProxy)
    {
        if (_disposed || offerProxy == IntPtr.Zero) return;
        if (_offers.ContainsKey(offerProxy)) return;
        var tracked = new TrackedOffer(offerProxy);
        _offers[offerProxy] = tracked;
    }

    /// <summary>Transfers an offer to clipboard ownership when <c>wl_data_device.selection</c> fires.</summary>
    public TrackedOffer? TakeSelection(IntPtr offerProxy) =>
        _offers.Remove(offerProxy, out var tracked) ? tracked : null;

    public void OnEnter(uint serial, IntPtr surface, int fixedX, int fixedY, IntPtr offerProxy)
    {
        if (_disposed) return;

        // Clean up any previous active DnD offer if compositor replaced it without leave.
        if (_activeDndOffer is not null && _activeDndOffer.Proxy != offerProxy)
            CleanupActiveDnd(notifyLeave: true);

        if (offerProxy == IntPtr.Zero)
        {
            CleanupActiveDnd(notifyLeave: true);
            return;
        }

        if (!_offers.TryGetValue(offerProxy, out var tracked))
        {
            tracked = new TrackedOffer(offerProxy);
            _offers[offerProxy] = tracked;
        }

        _activeDndOffer = tracked;
        _activeWindow = _platform.FindWindowBySurface(surface);
        Point pos = WaylandDragDropLogic.SurfaceFixedToLogicalPoint(fixedX, fixedY);
        var listener = _activeWindow?.Events as IWindowDragDropEvents;
        var decision = _targetState.HandleEnter(serial, listener, tracked.Metadata, pos, _platform.CurrentModifiers, _platform.ActiveDragData);
        ApplyOfferDecision(tracked.Proxy, serial, decision);
    }

    public void OnMotion(uint time, int fixedX, int fixedY)
    {
        if (_disposed || _activeDndOffer is null) return;
        Point pos = WaylandDragDropLogic.SurfaceFixedToLogicalPoint(fixedX, fixedY);
        var listener = _activeWindow?.Events as IWindowDragDropEvents;
        var decision = _targetState.HandleMotion(listener, pos, _platform.CurrentModifiers);
        ApplyOfferDecision(_activeDndOffer.Proxy, _targetState.EnterSerial, decision);
    }

    public void OnLeave()
    {
        if (_disposed) return;
        CleanupActiveDnd(notifyLeave: true);
    }

    public void OnDrop()
    {
        if (_disposed || _activeDndOffer is null) return;
        var tracked = _activeDndOffer;
        var window = _activeWindow;
        var listener = window?.Events as IWindowDragDropEvents;

        var (canDrop, localData, receiveMime) = _targetState.BeginDrop();
        DataTransfer? payload = null;
        if (canDrop)
        {
            if (localData is not null)
            {
                payload = localData;
            }
            else if (receiveMime is not null)
            {
                byte[]? bytes = ReceiveOfferBytes(tracked.Proxy, receiveMime);
                if (bytes is not null)
                    payload = WaylandDragDropLogic.DecodePayloadForMime(receiveMime, bytes);
            }
        }

        var (_, shouldFinish) = _targetState.CompleteDrop(listener, payload);
        if (shouldFinish && wl_proxy_get_version(tracked.Proxy) >= 3)
        {
            MarshalVoid(tracked.Proxy, WL_DATA_OFFER_FINISH);
            wl_display_flush(_platform.Display);
        }

        _offers.Remove(tracked.Proxy);
        tracked.Dispose();
        _activeDndOffer = null;
        _activeWindow = null;
    }

    public void OnWindowClosed(WaylandWindow window)
    {
        if (ReferenceEquals(_activeWindow, window))
            CleanupActiveDnd(notifyLeave: false);
    }

    void ApplyOfferDecision(IntPtr offerProxy, uint serial, WaylandDragOfferDecision decision)
    {
        if (offerProxy == IntPtr.Zero) return;

        if (decision.Accepted && !string.IsNullOrEmpty(decision.AcceptMime))
        {
            byte[] mimeBytes = Encoding.UTF8.GetBytes(decision.AcceptMime + "\0");
            fixed (byte* p = mimeBytes)
            {
                MarshalVoid(offerProxy, WL_DATA_OFFER_ACCEPT,
                    WlArgument.FromUint(serial), WlArgument.FromPointer((IntPtr)p));
            }
        }
        else
        {
            MarshalVoid(offerProxy, WL_DATA_OFFER_ACCEPT,
                WlArgument.FromUint(serial), WlArgument.FromPointer(IntPtr.Zero));
        }

        if (wl_proxy_get_version(offerProxy) >= 3)
        {
            MarshalVoid(offerProxy, WL_DATA_OFFER_SET_ACTIONS,
                WlArgument.FromUint(decision.DndActions),
                WlArgument.FromUint(decision.PreferredAction));
        }

        wl_display_flush(_platform.Display);
    }

    byte[]? ReceiveOfferBytes(IntPtr offerProxy, string mime)
    {
        int* fds = stackalloc int[2];
        if (pipe2(fds, O_CLOEXEC) != 0) return null;

        try
        {
            byte[] mimeBytes = Encoding.UTF8.GetBytes(mime + "\0");
            fixed (byte* p = mimeBytes)
            {
                MarshalVoid(offerProxy, WL_DATA_OFFER_RECEIVE,
                    WlArgument.FromPointer((IntPtr)p), WlArgument.FromFd(fds[1]));
            }
            wl_display_flush(_platform.Display);
            close(fds[1]);
            fds[1] = -1;

            var result = new List<byte>();
            byte* buf = stackalloc byte[4096];
            var pfd = new PollFd { fd = fds[0], events = POLLIN, revents = 0 };

            while (result.Count < WaylandDragDropLogic.MaxPayloadBytes)
            {
                pfd.revents = 0;
                int ready = poll(&pfd, 1, ReceiveTimeoutMs);
                if (ready <= 0) break;
                if ((pfd.revents & POLLIN) == 0) break;

                long n = (long)read(fds[0], buf, (UIntPtr)4096u);
                if (n <= 0) break;
                int toCopy = (int)Math.Min(n, WaylandDragDropLogic.MaxPayloadBytes - result.Count);
                for (int i = 0; i < toCopy; i++) result.Add(buf[i]);
            }

            return result.Count > 0 ? result.ToArray() : null;
        }
        finally
        {
            if (fds[1] >= 0) close(fds[1]);
            if (fds[0] >= 0) close(fds[0]);
        }
    }

    void CleanupActiveDnd(bool notifyLeave)
    {
        var listener = notifyLeave ? _activeWindow?.Events as IWindowDragDropEvents : null;
        _targetState.HandleLeave(listener);
        if (_activeDndOffer is not null)
        {
            _offers.Remove(_activeDndOffer.Proxy);
            _activeDndOffer.Dispose();
            _activeDndOffer = null;
        }
        _activeWindow = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CleanupActiveDnd(notifyLeave: false);
        foreach (var offer in _offers.Values) offer.Dispose();
        _offers.Clear();
    }

    internal sealed class TrackedOffer : IDisposable
    {
        readonly GCHandle _selfHandle;
        IntPtr _proxy;
        IntPtr* _listener;
        bool _disposed;

        public TrackedOffer(IntPtr proxy)
        {
            _proxy = proxy;
            Metadata = new WaylandDragOfferMetadata();
            _selfHandle = GCHandle.Alloc(this);
            _listener = (IntPtr*)Marshal.AllocHGlobal(sizeof(IntPtr) * 3);
            _listener[0] = OfferEntry;
            _listener[1] = SourceActionsEntry;
            _listener[2] = ActionEntry;
            wl_proxy_add_listener(proxy, _listener, GCHandle.ToIntPtr(_selfHandle));
        }

        public IntPtr Proxy => _proxy;
        public WaylandDragOfferMetadata Metadata { get; }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_proxy != IntPtr.Zero)
            {
                MarshalDestroy(_proxy, WL_DATA_OFFER_DESTROY);
                _proxy = IntPtr.Zero;
            }
            if (_listener != null)
            {
                Marshal.FreeHGlobal((IntPtr)_listener);
                _listener = null;
            }
            if (_selfHandle.IsAllocated) _selfHandle.Free();
        }

        static TrackedOffer? FromData(IntPtr d) =>
            d != IntPtr.Zero && GCHandle.FromIntPtr(d).Target is TrackedOffer o && !o._disposed ? o : null;

        static void OfferImpl(IntPtr d, IntPtr o, byte* mime) => FromData(d)?.Metadata.AddMime(PtrToStringUtf8(mime));
        static void SourceActionsImpl(IntPtr d, IntPtr o, uint actions) => FromData(d)?.Metadata.SetSourceActions(actions);
        static void ActionImpl(IntPtr d, IntPtr o, uint action) => FromData(d)?.Metadata.SetSelectedAction(action);

#if NET8_0_OR_GREATER
        [UnmanagedCallersOnly] static void OfferCb(IntPtr d, IntPtr o, byte* m) => OfferImpl(d, o, m);
        [UnmanagedCallersOnly] static void SourceActionsCb(IntPtr d, IntPtr o, uint a) => SourceActionsImpl(d, o, a);
        [UnmanagedCallersOnly] static void ActionCb(IntPtr d, IntPtr o, uint a) => ActionImpl(d, o, a);

        static IntPtr OfferEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, byte*, void>)&OfferCb;
        static IntPtr SourceActionsEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&SourceActionsCb;
        static IntPtr ActionEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&ActionCb;
#else
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void OfferFn(IntPtr d, IntPtr o, byte* m);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void UintFn(IntPtr d, IntPtr o, uint a);
        static readonly OfferFn s_offer = OfferImpl;
        static readonly UintFn s_srcAct = SourceActionsImpl, s_act = ActionImpl;
        static IntPtr OfferEntry => Marshal.GetFunctionPointerForDelegate(s_offer);
        static IntPtr SourceActionsEntry => Marshal.GetFunctionPointerForDelegate(s_srcAct);
        static IntPtr ActionEntry => Marshal.GetFunctionPointerForDelegate(s_act);
#endif
    }
}

/// <summary>
/// Outgoing Wayland drag source (<c>wl_data_source</c> + <c>wl_data_device.start_drag</c>), exposed via
/// <c>WaylandWindow.GetFeature&lt;DragSource&gt;()</c>.
/// </summary>
internal sealed unsafe class WaylandDragSource : DragSource, IDisposable
{
    readonly WaylandWindow _window;
    readonly WaylandPlatform _platform;
    readonly WaylandDragSourceState _state = new();
    readonly GCHandle _selfHandle;
    IntPtr _dataSource;
    IntPtr* _sourceListener;
    bool _disposed;

    public WaylandDragSource(WaylandWindow window, WaylandPlatform platform)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _selfHandle = GCHandle.Alloc(this);
    }

    internal DataTransfer? ActiveDragData => _state.ActiveData;

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        var tcs = new TaskCompletionSource<DragDropEffects>(TaskCreationOptions.RunContinuationsAsynchronously);

        void StartOnUi()
        {
            try
            {
                var task = StartCore(data, allowedEffects);
                task.ContinueWith(t => tcs.TrySetResult(t.IsCompleted && !t.IsFaulted && !t.IsCanceled ? t.Result : DragDropEffects.None),
                    TaskScheduler.Default);
            }
            catch
            {
                CleanupSource();
                tcs.TrySetResult(DragDropEffects.None);
            }
        }

        if (_platform.Dispatcher.CheckAccess()) StartOnUi();
        else _platform.Dispatcher.Post(StartOnUi);
        return tcs.Task;
    }

    Task<DragDropEffects> StartCore(DataTransfer data, DragDropEffects allowedEffects)
    {
        if (_disposed || _window.IsClosed
            || _platform.DataDeviceManager == IntPtr.Zero
            || _platform.DataDevice == IntPtr.Zero
            || _window.WlSurface == IntPtr.Zero)
        {
            return Task.FromResult(DragDropEffects.None);
        }

        uint serial = _platform.LastPointerPressSerial != 0
            ? _platform.LastPointerPressSerial
            : _platform.LastInputSerial;
        if (serial == 0)
            return Task.FromResult(DragDropEffects.None);

        var (task, mimes, dndActions, started) = _state.TryStart(data, allowedEffects);
        if (!started)
            return task;

        CleanupNativeProxy();

        _dataSource = MarshalConstructor(_platform.DataDeviceManager, WL_DATA_DEVICE_MANAGER_CREATE_DATA_SOURCE,
            WlProtocols.WlDataSource, wl_proxy_get_version(_platform.DataDeviceManager));
        if (_dataSource == IntPtr.Zero)
        {
            _state.Cancel();
            return Task.FromResult(DragDropEffects.None);
        }

        if (_sourceListener == null) _sourceListener = AllocSourceTable();
        wl_proxy_add_listener(_dataSource, _sourceListener, GCHandle.ToIntPtr(_selfHandle));

        for (int i = 0; i < mimes.Count; i++)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(mimes[i] + "\0");
            fixed (byte* p = utf8)
                MarshalVoid(_dataSource, WL_DATA_SOURCE_OFFER, WlArgument.FromPointer((IntPtr)p));
        }

        if (wl_proxy_get_version(_dataSource) >= 3)
            MarshalVoid(_dataSource, WL_DATA_SOURCE_SET_ACTIONS, WlArgument.FromUint(dndActions));

        _platform.SetActiveDragSource(this);

        MarshalVoid(_platform.DataDevice, WL_DATA_DEVICE_START_DRAG,
            WlArgument.FromPointer(_dataSource),
            WlArgument.FromPointer(_window.WlSurface),
            WlArgument.FromPointer(IntPtr.Zero),
            WlArgument.FromUint(serial));
        wl_display_flush(_platform.Display);

        return task;
    }

    void OnTarget(string? mime) => _state.OnTarget(mime);

    void OnSend(string? mime, int fd)
    {
        try
        {
            byte[]? payload = _state.OnSend(mime);
            if (payload is { Length: > 0 })
            {
                fixed (byte* p = payload)
                {
                    int offset = 0;
                    while (offset < payload.Length)
                    {
                        long written = (long)write(fd, p + offset, (UIntPtr)(uint)(payload.Length - offset));
                        if (written <= 0) break;
                        offset += (int)written;
                    }
                }
            }
        }
        finally
        {
            if (fd >= 0) close(fd);
        }
    }

    void OnCancelled()
    {
        _state.OnCancelled();
        CleanupSource();
    }

    void OnDropPerformed() => _state.OnDropPerformed();

    void OnDndFinished()
    {
        _state.OnFinished();
        CleanupSource();
    }

    void OnAction(uint dndAction) => _state.OnAction(dndAction);

    void CleanupSource()
    {
        _platform.ClearActiveDragSource(this);
        CleanupNativeProxy();
    }

    void CleanupNativeProxy()
    {
        if (_dataSource != IntPtr.Zero)
        {
            MarshalDestroy(_dataSource, WL_DATA_SOURCE_DESTROY);
            _dataSource = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _state.Cancel();
        CleanupSource();
        if (_sourceListener != null)
        {
            Marshal.FreeHGlobal((IntPtr)_sourceListener);
            _sourceListener = null;
        }
        if (_selfHandle.IsAllocated) _selfHandle.Free();
    }

    static IntPtr* AllocSourceTable()
    {
        var t = (IntPtr*)Marshal.AllocHGlobal(sizeof(IntPtr) * 6);
        t[0] = TargetEntry;
        t[1] = SendEntry;
        t[2] = CancelledEntry;
        t[3] = DropPerformedEntry;
        t[4] = DndFinishedEntry;
        t[5] = ActionEntry;
        return t;
    }

    static WaylandDragSource? FromData(IntPtr d) =>
        d != IntPtr.Zero && GCHandle.FromIntPtr(d).Target is WaylandDragSource s && !s._disposed ? s : null;

    static void TargetImpl(IntPtr d, IntPtr s, byte* mime) => FromData(d)?.OnTarget(PtrToStringUtf8(mime));
    static void SendImpl(IntPtr d, IntPtr s, byte* mime, int fd) => FromData(d)?.OnSend(PtrToStringUtf8(mime), fd);
    static void CancelledImpl(IntPtr d, IntPtr s) => FromData(d)?.OnCancelled();
    static void DropPerformedImpl(IntPtr d, IntPtr s) => FromData(d)?.OnDropPerformed();
    static void DndFinishedImpl(IntPtr d, IntPtr s) => FromData(d)?.OnDndFinished();
    static void ActionImpl(IntPtr d, IntPtr s, uint act) => FromData(d)?.OnAction(act);

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly] static void TargetCb(IntPtr d, IntPtr s, byte* m) => TargetImpl(d, s, m);
    [UnmanagedCallersOnly] static void SendCb(IntPtr d, IntPtr s, byte* m, int fd) => SendImpl(d, s, m, fd);
    [UnmanagedCallersOnly] static void CancelledCb(IntPtr d, IntPtr s) => CancelledImpl(d, s);
    [UnmanagedCallersOnly] static void DropPerformedCb(IntPtr d, IntPtr s) => DropPerformedImpl(d, s);
    [UnmanagedCallersOnly] static void DndFinishedCb(IntPtr d, IntPtr s) => DndFinishedImpl(d, s);
    [UnmanagedCallersOnly] static void ActionCb(IntPtr d, IntPtr s, uint a) => ActionImpl(d, s, a);

    static IntPtr TargetEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, byte*, void>)&TargetCb;
    static IntPtr SendEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, byte*, int, void>)&SendCb;
    static IntPtr CancelledEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&CancelledCb;
    static IntPtr DropPerformedEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&DropPerformedCb;
    static IntPtr DndFinishedEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&DndFinishedCb;
    static IntPtr ActionEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&ActionCb;
#else
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void TargetFn(IntPtr d, IntPtr s, byte* m);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void SendFn(IntPtr d, IntPtr s, byte* m, int fd);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void VoidFn(IntPtr d, IntPtr s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void UintFn(IntPtr d, IntPtr s, uint a);
    static readonly TargetFn s_target = TargetImpl;
    static readonly SendFn s_send = SendImpl;
    static readonly VoidFn s_cancel = CancelledImpl, s_drop = DropPerformedImpl, s_fin = DndFinishedImpl;
    static readonly UintFn s_act = ActionImpl;
    static IntPtr TargetEntry => Marshal.GetFunctionPointerForDelegate(s_target);
    static IntPtr SendEntry => Marshal.GetFunctionPointerForDelegate(s_send);
    static IntPtr CancelledEntry => Marshal.GetFunctionPointerForDelegate(s_cancel);
    static IntPtr DropPerformedEntry => Marshal.GetFunctionPointerForDelegate(s_drop);
    static IntPtr DndFinishedEntry => Marshal.GetFunctionPointerForDelegate(s_fin);
    static IntPtr ActionEntry => Marshal.GetFunctionPointerForDelegate(s_act);
#endif
}
