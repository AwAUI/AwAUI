using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;

namespace AwAUI.Controls;

/// <summary>
/// Shared base for file-receiving controls (<see cref="DropZone"/> and <see cref="FileUpload"/>):
/// manages cross-platform drag-and-drop preview detection, Copy-only drop acceptance,
/// rule-based async validation via <see cref="FileSelectionRules"/>, cancellation on disable/unmount,
/// UI-thread marshaling, and async error reporting.
/// </summary>
public abstract partial class FileDropControlBase : Control
{
    IDispatcher? _dispatcher;
    CancellationTokenSource? _operationCts;
    int _operationGeneration;
    int _dragDepth;
    bool _pickerOpen;

    /// <summary>
    /// Comma-separated list of accepted file extensions (e.g. <c>.png,.jpg</c>) or MIME types
    /// (e.g. <c>image/*,application/pdf</c>). <c>null</c> or whitespace accepts all file types.
    /// </summary>
    public string? Accept { get; set; }

    /// <summary>Whether multiple files may be accepted. Defaults to <c>false</c>.</summary>
    public bool Multiple { get; set; }

    /// <summary>Expand dropped folders recursively before validation. Off by default.</summary>
    public bool AllowFolders { get; set; }

    /// <summary>Maximum number of accepted files when <see cref="Multiple"/> is <c>true</c>. Zero means unlimited.</summary>
    public int MaxFiles { get; set; }

    /// <summary>Maximum allowed file size in bytes. Zero means unlimited.</summary>
    public long MaxFileSize { get; set; }

    /// <summary>Disables all file interactions (drop, picker activation, and paste).</summary>
    public bool IsDisabled { get; set; }

    /// <summary>Invoked on the UI thread when one or more candidate files fail validation.</summary>
    public Action<IReadOnlyList<FileRejection>>? OnFilesRejected { get; set; }

    /// <summary>Invoked on the UI thread when an asynchronous picker, paste, or validation operation fails.</summary>
    public Action<Exception>? OnError { get; set; }

    /// <summary>True while an acceptable file drag is hovering over this control.</summary>
    public bool IsDragOver { get; private set; }

    /// <summary>True while an asynchronous file picker, paste read, or validation operation is in flight.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>The most recent asynchronous operation error, or <c>null</c>. Cleared when the next operation starts.</summary>
    public Exception? Error { get; private set; }

    /// <summary>Whether drag-and-drop is enabled on this control.</summary>
    protected virtual bool AllowFileDrop => true;

    /// <summary>Whether a native file picker session is currently open.</summary>
    protected bool IsPickerOpen => _pickerOpen;

    /// <summary>Called on the UI thread when validation produces one or more accepted files.</summary>
    protected abstract void OnFilesAccepted(IReadOnlyList<StorageFile> files);

    protected override void OnMount()
    {
        base.OnMount();
        _dispatcher = Root?.Host?.Dispatcher ?? Reactive.CurrentThreadDispatcher;
    }

    protected override void OnUnmount()
    {
        CancelPendingOperations(invalidate: false);
        _dragDepth = 0;
        IsDragOver = false;
        base.OnUnmount();
    }

    /// <summary>Builds the declarative <see cref="FileSelectionRules"/> from the current props.</summary>
    protected FileSelectionRules CreateRules() => new()
    {
        Accept = Accept,
        Multiple = Multiple,
        MaxFiles = MaxFiles,
        MaxFileSize = MaxFileSize,
    };

    /// <summary>
    /// Builds the control's root element with synchronized state classes, ARIA/data attributes,
    /// default accessible name, and drag-and-drop handlers.
    /// </summary>
    protected Div BuildRoot(
        string baseClass,
        Role defaultRole,
        string defaultAriaLabel,
        NodeList children,
        bool hasFiles = false)
    {
        if (IsDisabled || !AllowFileDrop)
        {
            _dragDepth = 0;
            IsDragOver = false;
        }

        UseEffect(() =>
        {
            if (IsDisabled) CancelPendingOperations(invalidate: true);
            return null;
        }, IsDisabled);

        bool dragOver = IsDragOver && !IsDisabled && AllowFileDrop;
        string state = IsDisabled
            ? "disabled"
            : dragOver
                ? "drag-over"
                : IsBusy
                    ? "busy"
                    : hasFiles
                        ? "has-files"
                        : "idle";

        var classes = Cx(
            baseClass,
            (baseClass + "-over", dragOver),
            (baseClass + "-disabled", IsDisabled),
            (baseClass + "-busy", IsBusy),
            (baseClass + "-has-files", hasFiles),
            (baseClass + "-error", Error is not null));

        var root = new Div { Children = children };
        Apply(root, classes.Text ?? baseClass);
        if (root.Role == Role.None) root.Role = defaultRole;
        if (!HasExplicitAccessibleName(root)) root.AriaLabel = defaultAriaLabel;

        root.AriaDisabled = IsDisabled ? true : null;
        root.Attributes["aria-busy"] = IsBusy ? "true" : null;
        root.Attributes["aria-dropeffect"] = (!IsDisabled && AllowFileDrop) ? "copy" : "none";
        root.Attributes["data-state"] = state;
        root.Attributes["data-drag-over"] = dragOver ? "true" : null;
        root.Attributes["data-disabled"] = IsDisabled ? "true" : null;
        root.Attributes["data-busy"] = IsBusy ? "true" : null;
        root.Attributes["data-error"] = Error is not null ? "true" : null;

        root.OnDragEnter = Chain(root.OnDragEnter, HandleDragEnter);
        root.OnDragOver = Chain(root.OnDragOver, HandleDragOver);
        root.OnDragLeave = Chain(root.OnDragLeave, HandleDragLeave);
        root.OnDrop = Chain(root.OnDrop, HandleDrop);
        return root;
    }

    protected static Action<T> Chain<T>(Action<T>? existing, Action<T> next) where T : Event =>
        existing is null ? next : e => { existing(e); next(e); };

    void HandleDragEnter(DragEvent e) => HandleDragPreview(e, isEnter: true);

    void HandleDragOver(DragEvent e) => HandleDragPreview(e, isEnter: false);

    void HandleDragPreview(DragEvent e, bool isEnter)
    {
        if (e.DefaultPrevented || IsDisabled || !AllowFileDrop)
        {
            if (!isEnter) ClearDragOver();
            return;
        }

        var effect = ResolveDropEffect(e.AllowedEffects);
        if (effect == DragDropEffects.None || !CanAcceptDragPreview(e.Data, AllowFolders))
        {
            if (!isEnter) ClearDragOver();
            return;
        }

        e.Effect = effect;
        e.StopPropagation();
        _dragDepth = isEnter ? Math.Max(0, _dragDepth) + 1 : Math.Max(1, _dragDepth);
        SetDragOver(true);
    }

    void HandleDragLeave(DragEvent e)
    {
        if (e.DefaultPrevented) return;
        if (_dragDepth > 0)
        {
            _dragDepth--;
            if (_dragDepth == 0) SetDragOver(false);
        }
        else if (IsDragOver)
        {
            SetDragOver(false);
        }
    }

    void HandleDrop(DragEvent e)
    {
        ClearDragOver();
        if (e.DefaultPrevented || IsDisabled || !AllowFileDrop) return;

        var data = e.Data;
        bool expandFolders = AllowFolders && data.Folders.Count > 0;
        if (!expandFolders && data.Files.Count == 0) return;

        var effect = ResolveDropEffect(e.AllowedEffects);
        if (effect == DragDropEffects.None) return;

        e.Effect = effect;
        e.StopPropagation();
        if (expandFolders)
        {
            BeginAcquireFiles(
                token => data.EnumerateAllFilesAsync(cancellationToken: token),
                static result => result.IsTruncated
                    ? throw new InvalidOperationException("Dropped folders exceed the file count, folder count or depth limit.")
                    : result.Files,
                isPicker: false);
        }
        else
        {
            BeginReceiveFiles(data.Files);
        }
    }

    void ClearDragOver()
    {
        _dragDepth = 0;
        SetDragOver(false);
    }

    void SetDragOver(bool value)
    {
        if (IsDragOver == value) return;
        IsDragOver = value;
        Invalidate();
    }

    /// <summary>
    /// Determines whether drag-enter / drag-over preview payload may contain files.
    /// Supports concrete files (macOS/Win32/HarmonyOS), format-only previews (Browser/X11/Wayland),
    /// and empty-data previews (Android/iOS), while rejecting plain text, HTML, and non-file URIs.
    /// </summary>
    internal static bool CanAcceptDragPreview(DataTransfer? data, bool allowFolders = false)
    {
        if (data is null) return false;

        // Concrete files/folders already present on enter/over (Win32, macOS, HarmonyOS, in-process drag).
        if (data.Files.Count > 0) return true;
        if (data.Folders.Count > 0) return allowFolders;

        // Empty payload preview (Android ACTION_DRAG_ENTERED/LOCATION, iOS sessionDidEnter/Update):
        // platform does not expose ClipData/items until drop.
        if (data.IsEmpty) return true;

        // Format-only previews (Browser Custom["Files"], X11 Custom["text/uri-list"]).
        // Checked before rejecting text because file managers often also offer text/plain.
        if (HasFormatKey(data.Custom, "Files") || HasFormatKey(data.Custom, "text/uri-list"))
            return true;

        // Wayland format-only preview encodes text/uri-list as a placeholder file:/// URI in data.Uris.
        for (int i = 0; i < data.Uris.Count; i++)
        {
            if (data.Uris[i].IsFile) return true;
        }

        // Plain text, HTML, web URLs, and other non-file formats are rejected.
        return false;
    }

    static bool HasFormatKey(IDictionary<string, byte[]> custom, string format)
    {
        if (custom.Count == 0) return false;
        if (custom.ContainsKey(format)) return true;
        foreach (var key in custom.Keys)
        {
            if (string.Equals(key, format, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // This control reads files. Returning Move could ask the source application to delete them.
    internal static DragDropEffects ResolveDropEffect(DragDropEffects allowed) =>
        (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;

    /// <summary>Starts asynchronous validation and delivery of candidate files.</summary>
    protected void BeginReceiveFiles(IReadOnlyList<StorageFile> files)
    {
        if (IsDisabled || !IsMounted || files is null || files.Count == 0) return;
        var (generation, token) = StartOperation(isPicker: false);
        ValidateFiles(generation, files, token);
    }

    /// <summary>Starts an asynchronous acquisition step (picker, paste, or folder expansion) followed by shared validation.</summary>
    protected void BeginAcquireFiles<T>(
        Func<CancellationToken, Task<T>> acquire,
        Func<T, IReadOnlyList<StorageFile>?> extract,
        bool isPicker)
    {
        if (IsDisabled || !IsMounted) return;
        if (isPicker && _pickerOpen) return;

        var (generation, token) = StartOperation(isPicker);
        RunStep(generation, token,
            () => acquire(token),
            raw =>
            {
                if (!IsOperationActive(generation, token))
                {
                    FinishOperation(generation);
                    return;
                }

                IReadOnlyList<StorageFile>? files;
                try
                {
                    files = extract(raw);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    CompleteWithError(generation, ex);
                    return;
                }

                if (files is null || files.Count == 0)
                {
                    FinishOperation(generation);
                    return;
                }
                ValidateFiles(generation, files, token);
            });
    }

    void ValidateFiles(int generation, IReadOnlyList<StorageFile> files, CancellationToken token)
    {
        if (!IsOperationActive(generation, token))
        {
            FinishOperation(generation);
            return;
        }

        RunStep(generation, token,
            () => CreateRules().ValidateAsync(files, token),
            result => CompleteValidation(generation, result));
    }

    bool IsOperationActive(int generation, CancellationToken token) =>
        IsMounted && generation == _operationGeneration && !IsDisabled && !token.IsCancellationRequested;

    void RunStep<T>(int generation, CancellationToken token, Func<Task<T>> start, Action<T> onSuccess)
    {
        Task<T> task;
        try
        {
            task = start();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            FinishOperation(generation);
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CompleteWithError(generation, ex);
            return;
        }

        if (task.IsCompleted)
        {
            HandleCompletedTask(generation, token, task, onSuccess);
            return;
        }

        _ = task.ContinueWith(
            t =>
            {
                // Observe any exception immediately so unmounted/superseded tasks never raise UnobservedTaskException.
                if (t.IsFaulted) _ = t.Exception;
                Dispatch(() => HandleCompletedTask(generation, token, t, onSuccess));
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    void HandleCompletedTask<T>(int generation, CancellationToken token, Task<T> task, Action<T> onSuccess)
    {
        if (task.Status == TaskStatus.RanToCompletion)
        {
            onSuccess(task.Result);
            return;
        }

        if (task.IsCanceled)
        {
            FinishOperation(generation);
            return;
        }

        var error = UnwrapException(task.Exception);
        if (error is OperationCanceledException && token.IsCancellationRequested)
        {
            FinishOperation(generation);
            return;
        }

        CompleteWithError(generation, error);
    }

    static Exception UnwrapException(AggregateException? aggregate)
    {
        if (aggregate is null) return new InvalidOperationException("Asynchronous file operation failed.");
        var flattened = aggregate.Flatten();
        return flattened.InnerExceptions.Count == 1 ? flattened.InnerExceptions[0] : flattened;
    }

    (int Generation, CancellationToken Token) StartOperation(bool isPicker)
    {
        CancelCurrentCts();
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        int generation = ++_operationGeneration;
        _pickerOpen = isPicker;
        bool changed = !IsBusy || Error is not null;
        IsBusy = true;
        Error = null;
        if (changed) Invalidate();
        return (generation, cts.Token);
    }

    void CompleteValidation(int generation, FileSelectionResult result)
    {
        if (generation != _operationGeneration) return;
        ClearOperationState();
        if (!IsMounted || IsDisabled) return;

        Invalidate();
        if (result.Accepted.Count > 0) OnFilesAccepted(result.Accepted);
        if (result.Rejected.Count > 0) OnFilesRejected?.Invoke(result.Rejected);
    }

    void FinishOperation(int generation)
    {
        if (generation != _operationGeneration) return;
        ClearOperationState();
        if (IsMounted) Invalidate();
    }

    void CompleteWithError(int generation, Exception error)
    {
        if (generation != _operationGeneration) return;
        ClearOperationState();
        if (!IsMounted) return;

        Error = error;
        Invalidate();

        if (OnError is { } handler)
        {
            handler(error);
        }
        else
        {
            Root?.ReportDiagnostic(new UIDiagnostic(
                "AW2010",
                DiagnosticSeverity.Error,
                GetType().Name + " async file operation failed: " + error.GetType().Name + ": " + error.Message,
                this));
        }
    }

    void ClearOperationState()
    {
        _operationCts?.Dispose();
        _operationCts = null;
        _pickerOpen = false;
        IsBusy = false;
    }

    void CancelPendingOperations(bool invalidate)
    {
        bool hadPending = _operationCts is not null || IsBusy || _pickerOpen;
        CancelCurrentCts();
        _operationGeneration++;
        _pickerOpen = false;
        IsBusy = false;
        if (invalidate && hadPending && IsMounted) Invalidate();
    }

    void CancelCurrentCts()
    {
        var cts = _operationCts;
        _operationCts = null;
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        cts.Dispose();
    }

    void Dispatch(Action action)
    {
        if (_dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Post(action);
            return;
        }
        action();
    }

    static bool HasExplicitAccessibleName(ElementNode element) =>
        !string.IsNullOrWhiteSpace(element.AriaLabel)
        || !string.IsNullOrWhiteSpace(element.Attributes["aria-labelledby"])
        || !string.IsNullOrWhiteSpace(element.Attributes["aria-label"]);
}
