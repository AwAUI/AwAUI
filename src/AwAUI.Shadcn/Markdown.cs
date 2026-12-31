using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Tailwind;
using AwAUI.UI;
using StreamMark.AwAUI;
using StreamMark.AwAUI.Extensions;
using StreamMark.AwAUI.Plugins;
using StreamMark.AwAUI.Rendering;
using StreamMark.AwAUI.Selection;
using StreamMark.AwAUI.Themes;
using StreamMark.Core.Pacing;
using StreamMark.Core.Parsing;
using StreamMark.Core.Streaming;

namespace AwAUI.Shadcn;

/// <summary>
/// Official shadcn/ui-themed Markdown and streaming Markdown component backed by <c>AwAUI.Markdown</c> (<see cref="MarkdownView"/>).
/// Supports static <see cref="Text"/> / <see cref="Content"/>, declarative <see cref="IsStreaming"/> append-only updates,
/// imperative <see cref="MarkdownStream"/> streaming (<see cref="Append"/> / <see cref="Complete"/>), reactive
/// <see cref="ShadcnTheme"/> palette/dark/accent/radius synchronization, built-in syntax highlighting, cross-block
/// selection &amp; copy, search, outline &amp; anchor navigation, task toggles, and plugins (e.g. Mermaid).
/// </summary>
public sealed class Markdown : Component
{
    static readonly TimeSpan s_standardFade = TimeSpan.FromMilliseconds(220);
    static readonly ConditionalWeakTable<MarkdownServices, MarkdownServices> s_highlightedServices = new();
    static readonly ShadcnMarkdownHighlightPlugin s_highlightPlugin = new();

    readonly State<int> _stateVersion = new(0);
    MarkdownView? _view;
    MarkdownStream? _ownStream;
    MarkdownStream? _subscribedStream;
    StreamingDocument? _ownDocument;
    StreamingDocument? _watchedDocument;
    MarkdownProfile? _documentProfile;
    DocumentSnapshot? _readySnapshot;
    string _query = string.Empty;
    bool _matchCase;
    bool _attached;
    int _applyPending;
    Action? _applyLatestAction;

    string? _lastText;
    bool _lastIsStreaming;
    MarkdownStream? _lastStream;
    MarkdownServices? _lastServices;

    /// <summary>Default services for <see cref="Markdown"/>: built-in shadcn syntax highlighting.</summary>
    public static MarkdownServices DefaultServices { get; } = new()
    {
        Plugins = [s_highlightPlugin],
    };

    /// <summary>Markdown source text (alias for <see cref="Content"/>).</summary>
    public string? Text { get; set; }

    /// <summary>Markdown source text (alias for <see cref="Text"/>).</summary>
    public string? Content { get; set; }

    /// <summary>
    /// Declarative streaming hint when binding incremental text via <see cref="Text"/> or <see cref="Content"/>
    /// without managing an explicit <see cref="MarkdownStream"/>. While <c>true</c>, append-only prefix extensions are
    /// fed incrementally into an internal <see cref="StreamingDocument"/> with Remend repair and an active caret;
    /// flipping to <c>false</c> finalizes the document cleanly.
    /// </summary>
    public bool IsStreaming { get; set; }

    /// <summary>Optional external paced <see cref="MarkdownStream"/> for token-by-token streaming.</summary>
    public MarkdownStream? Stream { get; set; }

    /// <summary>Optional StreamMark services (plugins such as Mermaid, custom link/image policies, highlighters).</summary>
    public MarkdownServices? Services { get; set; }

    /// <summary>Optional explicit <see cref="StreamMarkTheme"/> overriding <see cref="ShadcnTheme"/> synchronization.</summary>
    public StreamMarkTheme? Theme { get; set; }

    /// <summary>Optional explicit <see cref="MarkdownStyle"/> overriding both <see cref="Theme"/> and <see cref="ShadcnTheme"/>.</summary>
    public MarkdownStyle? StyleOverride { get; set; }

    public string? ImageBaseUri { get; set; }
    public Size? ImageMaxSize { get; set; }

    public double FontSize { get; set; } = 14;
    public IReadOnlyList<string>? FontFamily { get; set; }
    public IReadOnlyList<string>? MonospaceFontFamily { get; set; }
    public double LineHeight { get; set; } = double.NaN;
    public double Leading { get; set; } = 1.6;
    public double BlockSpacing { get; set; } = 12;

    public bool OpensLinks { get; set; } = true;
    public bool SyntaxHighlight { get; set; } = true;
    public bool IsTaskInteractionEnabled { get; set; }
    public StreamRevealOptions? StreamReveal { get; set; }
    public bool ShowStreamCaret { get; set; } = true;
    public TimeSpan? RevealFadeDuration { get; set; }
    public bool IsPaced { get; set; } = true;

    public string? Class { get; set; }
    public string? InlineStyle { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    public Action<Markdown>? OnReady { get; set; }
    public Action<LinkClickedEventArgs>? OnLinkClicked { get; set; }
    public Action<TaskToggleRequestedEventArgs>? OnTaskToggleRequested { get; set; }
    public Action? OnDocumentReady { get; set; }
    public Action? OnSearchChanged { get; set; }
    public Action? OnSelectionChanged { get; set; }

    public event EventHandler<LinkClickedEventArgs>? LinkClicked;
    public event EventHandler<TaskToggleRequestedEventArgs>? TaskToggleRequested;
    public event EventHandler? DocumentReady;
    public event EventHandler? SearchChanged;
    public event EventHandler? SelectionChanged;

    public MarkdownView? View => _view;
    public bool IsActiveStreaming { get; private set; }
    public bool IsDocumentReady { get; private set; }
    public int MatchCount { get; private set; }
    public int CurrentMatchIndex { get; private set; } = -1;
    public bool HasSelection { get; private set; }

    string? EffectiveText => Text ?? Content;

    /// <summary>Appends a streamed Markdown chunk, automatically creating and binding an internal <see cref="MarkdownStream"/>.</summary>
    public void Append(string? chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return;
        if (_ownStream is null || !ReferenceEquals(Stream, _ownStream) || _ownStream.Document.IsComplete)
        {
            var services = EffectiveServices();
            _ownStream?.Dispose();
            _ownStream = new MarkdownStream(
                pacing: null,
                smooth: IsPaced,
                fadeDuration: ResolveFadeDuration(),
                profile: services.Profile,
                reveal: ResolveRevealOptions())
            {
                ShowCaret = ShowStreamCaret,
            };
            Stream = _ownStream;
            SubscribeStream(_ownStream);
            UpdateSource();
            BumpState();
        }
        _ownStream.Push(chunk);
    }

    /// <summary>Awaits completion of any in-flight background parse for the active document.</summary>
    public Task WhenIdleAsync() => _watchedDocument?.WhenIdle() ?? Task.CompletedTask;

    /// <summary>Signals the end of an active stream started via <see cref="Append"/> or bound via <see cref="Stream"/>.</summary>
    public void Complete() => (Stream ?? _ownStream)?.Complete();

    public void RefreshMarkdown(string? markdown)
    {
        if (Stream is not null)
            throw new InvalidOperationException("RefreshMarkdown only applies to static Text/Content, not Stream.");
        Text = markdown;
        Content = null;
        _lastText = markdown;
        if (_view is not null)
        {
            _view.RefreshMarkdown(markdown);
            UpdateReady();
        }
        else
        {
            UpdateSource();
        }
    }

    public IReadOnlyList<OutlineItem> GetOutline()
    {
        if (_view is null || _watchedDocument?.Latest is not { } snapshot)
            return Array.Empty<OutlineItem>();
        return DocumentNavigation.Outline(snapshot, 0, EffectiveServices().Registry);
    }

    public bool ScrollToPoint(TextPoint point)
    {
        if (_view is null) return false;
        ApplyLatest();
        return _view.ScrollToPoint(point);
    }

    public bool ScrollToBlock(int blockKey) => ScrollToPoint(new TextPoint(0, blockKey, 0, 0));

    public bool ScrollToAnchor(string? anchor)
    {
        if (string.IsNullOrWhiteSpace(anchor) || _watchedDocument?.Latest is not { } snapshot)
            return false;
        var url = anchor[0] == '#' ? anchor : "#" + anchor;
        return DocumentNavigation.ResolveAnchor(snapshot, 0, url, EffectiveServices().Registry) is { } target
            && ScrollToPoint(target);
    }

    public ReadingAnchor? CaptureAnchor() => _view?.CaptureAnchor();

    public AnchorRestoreStatus RestoreAnchor(ReadingAnchor anchor) =>
        _view?.RestoreAnchor(anchor) ?? AnchorRestoreStatus.NoDocument;

    public int Find(string? query, bool matchCase = false)
    {
        _query = query ?? string.Empty;
        _matchCase = matchCase;
        return RunSearch();
    }

    public void FindNext() => _view?.Search.Next();
    public void FindPrevious() => _view?.Search.Previous();
    public void FindAt(int index) => _view?.Search.MoveTo(index);
    public void ClearSearch() => Find(null);

    public string GetSelectedText() => _view?.SelectionController.GetSelectedText() ?? string.Empty;
    public string GetSelectedMarkdown() => _view?.SelectionController.GetSelectedMarkdown() ?? string.Empty;
    public void SelectAll() => _view?.SelectionController.SelectAll();

    public Task CopySelectionAsync(bool asMarkdown = false) =>
        _view is { } view ? view.SelectionController.CopyAsync(asMarkdown) : Task.CompletedTask;

    protected override bool PropsEqual(Component other) =>
        other is Markdown o
        && string.Equals(Text, o.Text, StringComparison.Ordinal)
        && string.Equals(Content, o.Content, StringComparison.Ordinal)
        && IsStreaming == o.IsStreaming
        && ReferenceEquals(Stream, o.Stream)
        && ReferenceEquals(Services, o.Services)
        && ReferenceEquals(Theme, o.Theme)
        && ReferenceEquals(StyleOverride, o.StyleOverride)
        && string.Equals(ImageBaseUri, o.ImageBaseUri, StringComparison.Ordinal)
        && ImageMaxSize == o.ImageMaxSize
        && FontSize.Equals(o.FontSize)
        && ShadcnMarkdownTheme.FontListKey.SequenceEquals(FontFamily, o.FontFamily)
        && ShadcnMarkdownTheme.FontListKey.SequenceEquals(MonospaceFontFamily, o.MonospaceFontFamily)
        && LineHeight.Equals(o.LineHeight)
        && Leading.Equals(o.Leading)
        && BlockSpacing.Equals(o.BlockSpacing)
        && OpensLinks == o.OpensLinks
        && SyntaxHighlight == o.SyntaxHighlight
        && IsTaskInteractionEnabled == o.IsTaskInteractionEnabled
        && Equals(StreamReveal, o.StreamReveal)
        && ShowStreamCaret == o.ShowStreamCaret
        && RevealFadeDuration == o.RevealFadeDuration
        && IsPaced == o.IsPaced
        && string.Equals(Class, o.Class, StringComparison.Ordinal)
        && string.Equals(InlineStyle, o.InlineStyle, StringComparison.Ordinal)
        && RestEqual(Rest, o.Rest);

    protected override void AdoptProps(Component other)
    {
        var o = (Markdown)other;
        Text = o.Text;
        Content = o.Content;
        IsStreaming = o.IsStreaming;
        Stream = o.Stream;
        Services = o.Services;
        Theme = o.Theme;
        StyleOverride = o.StyleOverride;
        ImageBaseUri = o.ImageBaseUri;
        ImageMaxSize = o.ImageMaxSize;
        FontSize = o.FontSize;
        FontFamily = o.FontFamily;
        MonospaceFontFamily = o.MonospaceFontFamily;
        LineHeight = o.LineHeight;
        Leading = o.Leading;
        BlockSpacing = o.BlockSpacing;
        OpensLinks = o.OpensLinks;
        SyntaxHighlight = o.SyntaxHighlight;
        IsTaskInteractionEnabled = o.IsTaskInteractionEnabled;
        StreamReveal = o.StreamReveal;
        ShowStreamCaret = o.ShowStreamCaret;
        RevealFadeDuration = o.RevealFadeDuration;
        IsPaced = o.IsPaced;
        Class = o.Class;
        InlineStyle = o.InlineStyle;
        Rest = o.Rest;
        OnReady = o.OnReady;
        OnLinkClicked = o.OnLinkClicked;
        OnTaskToggleRequested = o.OnTaskToggleRequested;
        OnDocumentReady = o.OnDocumentReady;
        OnSearchChanged = o.OnSearchChanged;
        OnSelectionChanged = o.OnSelectionChanged;
    }

    protected override void OnMount()
    {
        _attached = true;
        if (_watchedDocument is not null)
        {
            _watchedDocument.SnapshotReady -= OnSnapshotReady;
            _watchedDocument.SnapshotReady += OnSnapshotReady;
        }
        if (_watchedDocument is null)
            UpdateSource();
        else
            ApplyLatest();
        OnReady?.Invoke(this);
    }

    protected override void OnUnmount()
    {
        _attached = false;
        DetachView();
        UnsubscribeStream();
        WatchDocument(null);
        _ownStream?.Dispose();
        _ownStream = null;
        _ownDocument = null;
    }

    protected override Node Build()
    {
        _ = _stateVersion.Value;
        var services = EffectiveServices();
        var style = ResolveStyle();

        var effectiveText = EffectiveText;
        if (!ReferenceEquals(Stream, _lastStream)
            || !string.Equals(effectiveText, _lastText, StringComparison.Ordinal)
            || IsStreaming != _lastIsStreaming
            || !ReferenceEquals(services, _lastServices))
        {
            using (BlockView.SuppressStateWrites())
            {
                UpdateSource();
            }
        }

        if (_ownStream is not null && ReferenceEquals(Stream, _ownStream))
        {
            _ownStream.RevealOptions = ResolveRevealOptions();
            _ownStream.ShowCaret = ShowStreamCaret;
        }

        var view = new MarkdownView
        {
            Document = Stream is null ? _ownDocument : null,
            Stream = Stream,
            Services = services,
            Style = style,
            ImageBaseUri = ImageBaseUri,
            ImageMaxSize = ImageMaxSize,
            IsTaskInteractionEnabled = IsTaskInteractionEnabled,
            Class = "min-w-0 w-full",
            InlineStyle = InlineStyle,
            OnReady = AttachView,
            OnLinkClicked = HandleLinkClicked,
            OnTaskToggleRequested = HandleTaskToggleRequested,
        };

        var root = StaticParts.Style(new Div { Children = [view] }, "markdown", "min-w-0 w-full text-foreground", Class, Rest);
        if (IsActiveStreaming)
            root.Attributes["data-streaming"] = "true";
        return root;
    }

    MarkdownServices EffectiveServices()
    {
        if (Services is null)
            return SyntaxHighlight ? DefaultServices : MarkdownServices.Default;
        if (!SyntaxHighlight || Services.Registry.Highlighter is not null)
            return Services;
        return s_highlightedServices.GetValue(Services, static s => new MarkdownServices
        {
            Plugins = [.. s.Plugins, s_highlightPlugin],
            Math = s.Math,
            Highlighter = s.Highlighter,
            Diagrams = s.Diagrams,
            HtmlColors = s.HtmlColors,
            Links = s.Links,
            Sources = s.Sources,
            ContextMenu = s.ContextMenu,
            MenuText = s.MenuText,
            CodeBlocks = s.CodeBlocks,
            Images = s.Images,
        });
    }

    MarkdownStyle ResolveStyle()
    {
        if (StyleOverride is not null)
            return StyleOverride;
        if (Theme is not null)
        {
            var themed = double.IsNaN(LineHeight)
                ? Theme with { FontSize = FontSize, Leading = Leading, BlockSpacing = BlockSpacing }
                : Theme with { FontSize = FontSize, LineHeight = LineHeight, Leading = Leading, BlockSpacing = BlockSpacing };
            return themed.ToMarkdownStyle();
        }
        var state = ShadcnTheme.GetState(Root);
        return ShadcnMarkdownTheme.ToMarkdownStyle(state, FontSize, LineHeight, Leading, BlockSpacing, FontFamily, MonospaceFontFamily);
    }

    TimeSpan ResolveFadeDuration()
    {
        var state = ShadcnTheme.PeekState(Root);
        if (state.ReducedMotion)
            return TimeSpan.Zero;
        return RevealFadeDuration ?? s_standardFade;
    }

    StreamRevealOptions ResolveRevealOptions()
    {
        var state = ShadcnTheme.PeekState(Root);
        if (state.ReducedMotion)
            return StreamRevealOptions.None;
        if (StreamReveal is { } explicitReveal)
            return explicitReveal;
        var fade = ResolveFadeDuration();
        return fade > TimeSpan.Zero
            ? StreamRevealOptions.DefaultFade with { Duration = fade }
            : StreamRevealOptions.None;
    }

    void UpdateSource()
    {
        var services = EffectiveServices();
        var effectiveText = EffectiveText;
        var prevText = _lastText;
        var prevStreaming = _lastIsStreaming;

        _lastServices = services;
        _lastStream = Stream;
        _lastText = effectiveText;
        _lastIsStreaming = IsStreaming;

        if (Stream is { } activeStream)
        {
            SubscribeStream(activeStream);
            WatchDocument(activeStream.Document);
            IsActiveStreaming = !activeStream.Document.IsComplete;
            UpdateReady();
            return;
        }

        UnsubscribeStream();
        if (_ownDocument is null || !ReferenceEquals(_documentProfile, services.Profile))
        {
            _ownDocument = new StreamingDocument(services.Profile);
            _documentProfile = services.Profile;
            prevText = null;
            prevStreaming = false;
        }

        var nextText = effectiveText ?? string.Empty;
        if (IsStreaming)
        {
            if (prevStreaming && prevText is not null && !_ownDocument.IsComplete
                && nextText.Length >= prevText.Length
                && nextText.StartsWith(prevText, StringComparison.Ordinal))
            {
                if (nextText.Length > prevText.Length)
                    _ownDocument.Append(nextText.Substring(prevText.Length));
            }
            else
            {
                _ownDocument.Reset();
                if (nextText.Length > 0) _ownDocument.Append(nextText);
            }
            IsActiveStreaming = true;
        }
        else
        {
            if (prevStreaming && prevText is not null && !_ownDocument.IsComplete
                && nextText.Length >= prevText.Length
                && nextText.StartsWith(prevText, StringComparison.Ordinal))
            {
                if (nextText.Length > prevText.Length)
                    _ownDocument.Append(nextText.Substring(prevText.Length));
                _ownDocument.Complete();
            }
            else
            {
                _ownDocument.LoadNow(nextText);
            }
            IsActiveStreaming = false;
        }

        WatchDocument(_ownDocument);
        ApplyLatest();
    }

    void SubscribeStream(MarkdownStream stream)
    {
        if (ReferenceEquals(_subscribedStream, stream)) return;
        UnsubscribeStream();
        _subscribedStream = stream;
        stream.Completed += OnStreamCompleted;
    }

    void UnsubscribeStream()
    {
        if (_subscribedStream is not null)
        {
            _subscribedStream.Completed -= OnStreamCompleted;
            _subscribedStream = null;
        }
    }

    void OnStreamCompleted() => StreamUiDispatch.Post(Root, () =>
    {
        IsActiveStreaming = false;
        ApplyLatest();
        BumpState();
    });

    void WatchDocument(StreamingDocument? document)
    {
        if (ReferenceEquals(_watchedDocument, document)) return;
        if (_watchedDocument is not null) _watchedDocument.SnapshotReady -= OnSnapshotReady;
        _watchedDocument = document;
        _readySnapshot = null;
        IsDocumentReady = false;
        if (document is not null) document.SnapshotReady += OnSnapshotReady;
    }

    void OnSnapshotReady(DocumentSnapshot snapshot)
    {
        if (!_attached) return;
        if (_view is not null && !snapshot.IsComplete) return;
        if (Interlocked.Exchange(ref _applyPending, 1) == 0)
        {
            _applyLatestAction ??= ApplyLatest;
            StreamUiDispatch.Post(Root, _applyLatestAction);
        }
    }

    void ApplyLatest()
    {
        Volatile.Write(ref _applyPending, 0);
        if (_view is { } view && _watchedDocument is { } document && !ReferenceEquals(view.Snapshot, document.Latest))
            view.ApplyLatest();
        var streaming = Stream is { } s ? !s.Document.IsComplete : IsStreaming;
        if (streaming != IsActiveStreaming)
        {
            IsActiveStreaming = streaming;
            BumpState();
        }
        UpdateReady();
    }

    void UpdateReady()
    {
        var snapshot = _watchedDocument?.Latest;
        var ready = snapshot is { IsComplete: true } && (_view is null || ReferenceEquals(_view.Snapshot, snapshot));
        if (!ready)
        {
            _readySnapshot = null;
            IsDocumentReady = false;
            return;
        }
        IsDocumentReady = true;
        if (ReferenceEquals(snapshot, _readySnapshot)) return;
        _readySnapshot = snapshot;
        if (!string.IsNullOrEmpty(_query)) RunSearch();
        OnDocumentReady?.Invoke();
        DocumentReady?.Invoke(this, EventArgs.Empty);
    }

    void AttachView(MarkdownView view)
    {
        if (ReferenceEquals(_view, view)) return;
        DetachView();
        _view = view;
        view.Selection.Changed += OnViewSelectionChanged;
        view.Search.Changed += OnViewSearchChanged;
        ApplyLatest();
        if (!string.IsNullOrEmpty(_query)) RunSearch();
        UpdateSelectionState();
    }

    void DetachView()
    {
        if (_view is null) return;
        _view.Selection.Changed -= OnViewSelectionChanged;
        _view.Search.Changed -= OnViewSearchChanged;
        _view = null;
    }

    void OnViewSelectionChanged()
    {
        UpdateSelectionState();
        OnSelectionChanged?.Invoke();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    void UpdateSelectionState() => HasSelection = _view is { } v && !v.Selection.IsEmpty;

    void OnViewSearchChanged()
    {
        if (_view is not { } view) return;
        MatchCount = view.Search.Count;
        CurrentMatchIndex = view.Search.CurrentIndex;
        OnSearchChanged?.Invoke();
        SearchChanged?.Invoke(this, EventArgs.Empty);
    }

    int RunSearch()
    {
        if (_view is not { } view)
        {
            MatchCount = 0;
            CurrentMatchIndex = -1;
            return 0;
        }
        ApplyLatest();
        var count = view.Search.Find(_query, _matchCase);
        OnViewSearchChanged();
        return count;
    }

    void HandleLinkClicked(LinkClickedEventArgs args)
    {
        OnLinkClicked?.Invoke(args);
        LinkClicked?.Invoke(this, args);
        if (args.Handled || !OpensLinks || args.RequiresConfirmation) return;

        if (Uri.TryCreate(args.Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
        {
            if (Platform.Launcher is { IsSupported: true } launcher)
            {
                _ = launcher.LaunchUriAsync(uri);
                args.Handled = true;
            }
        }
    }

    void HandleTaskToggleRequested(TaskToggleRequestedEventArgs args)
    {
        OnTaskToggleRequested?.Invoke(args);
        TaskToggleRequested?.Invoke(this, args);
    }

    void BumpState()
    {
        if (_attached) _stateVersion.Value = _stateVersion.Peek() + 1;
    }

    static bool RestEqual(AttributeDictionary? a, AttributeDictionary? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        foreach (var kv in a)
        {
            if (!b.TryGetValue(kv.Key, out var other) || !Equals(kv.Value, other))
                return false;
        }
        return true;
    }
}

/// <summary>
/// AI Elements streaming Markdown response container designed for <see cref="Chat"/> / <see cref="Bubble"/> /
/// <see cref="Artifact"/>. Delegates rendering and streaming to <see cref="Markdown"/>.
/// </summary>
public sealed partial class MessageResponse : Component
{
    public string? Text { get; set; }
    public string? Content { get; set; }
    public bool IsStreaming { get; set; }
    public MarkdownStream? Stream { get; set; }
    public MarkdownServices? Services { get; set; }
    public StreamMarkTheme? Theme { get; set; }
    public MarkdownStyle? StyleOverride { get; set; }
    public bool SyntaxHighlight { get; set; } = true;
    public bool OpensLinks { get; set; } = true;
    public bool IsTaskInteractionEnabled { get; set; }
    public bool ShowStreamCaret { get; set; } = true;
    public Action<Markdown>? OnReady { get; set; }
    public Action<LinkClickedEventArgs>? OnLinkClicked { get; set; }
    public Action<TaskToggleRequestedEventArgs>? OnTaskToggleRequested { get; set; }
    public string? Class { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var md = new Markdown
        {
            Text = Text,
            Content = Content,
            IsStreaming = IsStreaming,
            Stream = Stream,
            Services = Services,
            Theme = Theme,
            StyleOverride = StyleOverride,
            SyntaxHighlight = SyntaxHighlight,
            OpensLinks = OpensLinks,
            IsTaskInteractionEnabled = IsTaskInteractionEnabled,
            ShowStreamCaret = ShowStreamCaret,
            OnReady = OnReady,
            OnLinkClicked = OnLinkClicked,
            OnTaskToggleRequested = OnTaskToggleRequested,
        };
        return StaticParts.Style(new Div { Children = [md] }, "message-response", "min-w-0 w-full text-sm", Class, Rest);
    }
}
