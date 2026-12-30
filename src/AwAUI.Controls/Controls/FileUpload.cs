using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Controls;

/// <summary>
/// A file selection control that opens the platform file picker on click, Enter, or Space,
/// and shares validation with optional drag-and-drop and clipboard paste inputs.
/// </summary>
public sealed partial class FileUpload : FileDropControlBase
{
    IReadOnlyList<StorageFile> _selectedFiles = Array.Empty<StorageFile>();

    /// <summary>Whether dragging files onto this control is accepted. Defaults to <c>true</c>.</summary>
    public bool AllowDrop { get; set; } = true;

    /// <summary>Whether pasting files while this control is focused is accepted. Defaults to <c>true</c>.</summary>
    public bool AllowPaste { get; set; } = true;

    /// <summary>Optional controlled file list to display. When <c>null</c>, the last accepted files are displayed.</summary>
    public IReadOnlyList<StorageFile>? Files { get; set; }

    /// <summary>Custom prompt text shown when <see cref="Children"/> is empty.</summary>
    public string? Placeholder { get; set; }

    /// <summary>Optional custom trigger content rendered inside the control.</summary>
    public NodeList? Children { get; set; }

    /// <summary>Invoked on the UI thread with the accepted files after picking, dropping, or pasting.</summary>
    public Action<IReadOnlyList<StorageFile>>? OnFilesChanged { get; set; }

    /// <summary>The currently displayed files (controlled <see cref="Files"/> or internal selection).</summary>
    public IReadOnlyList<StorageFile> SelectedFiles => Files ?? _selectedFiles;

    protected override bool AllowFileDrop => AllowDrop;

    protected override void OnFilesAccepted(IReadOnlyList<StorageFile> files)
    {
        _selectedFiles = files;
        Invalidate();
        OnFilesChanged?.Invoke(files);
    }

    protected override Node Build()
    {
        var selected = SelectedFiles;
        bool hasFiles = selected.Count > 0;

        var content = new Div
        {
            Class = "aw-file-upload-content",
            Children = Children is { Count: > 0 } ? Children : [BuildDefaultPrompt()],
        };
        content.Attributes["part"] = "content";

        var rootChildren = new NodeList { content };
        if (hasFiles) rootChildren.Add(BuildFileList(selected));

        var root = BuildRoot(
            baseClass: "aw-file-upload",
            defaultRole: Role.Button,
            defaultAriaLabel: Multiple ? "Upload files" : "Upload file",
            children: rootChildren,
            hasFiles: hasFiles);

        root.TabIndex = IsDisabled ? null : root.TabIndex ?? 0;
        root.Attributes["data-has-files"] = hasFiles ? "true" : null;

        root.OnClick = Chain(root.OnClick, HandleClick);
        root.OnKeyDown = Chain(root.OnKeyDown, HandleKeyDown);
        if (AllowPaste && !IsDisabled)
            root.OnPaste = Chain(root.OnPaste, HandlePaste);

        return root;
    }

    Div BuildDefaultPrompt()
    {
        var prompt = new Div
        {
            Class = "aw-file-upload-prompt",
            Children = [new UIText(Placeholder ?? DefaultPromptText())],
        };
        prompt.Attributes["part"] = "prompt";
        return prompt;
    }

    string DefaultPromptText() => (AllowDrop, AllowPaste, Multiple) switch
    {
        (true, true, true) => "Choose files, drop, or paste",
        (true, true, false) => "Choose a file, drop, or paste",
        (true, false, true) => "Choose or drop files",
        (true, false, false) => "Choose or drop a file",
        (false, true, true) => "Choose or paste files",
        (false, true, false) => "Choose or paste a file",
        (false, false, true) => "Choose files",
        (false, false, false) => "Choose a file",
    };

    static Div BuildFileList(IReadOnlyList<StorageFile> files)
    {
        var list = new Div { Class = "aw-file-upload-files" };
        list.Attributes["part"] = "files";
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            string displayName = !string.IsNullOrEmpty(file.Name) ? file.Name : file.Path;
            var item = new Div
            {
                Class = "aw-file-upload-file",
                Children = [new UIText(displayName)],
            };
            item.Attributes["part"] = "file";
            list.Children.Add(item);
        }
        return list;
    }

    void HandleClick(PointerEvent e)
    {
        if (e.DefaultPrevented || IsDisabled) return;
        if (!e.IsSynthetic && e.Button != PointerButtons.Left) return;
        OpenPicker();
    }

    void HandleKeyDown(KeyEvent e)
    {
        if (e.DefaultPrevented || IsDisabled || e.IsRepeat) return;
        if ((e.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return;

        bool isActivateKey = e.PhysicalKey is PhysicalKey.Enter or PhysicalKey.NumpadEnter or PhysicalKey.Space
            || e.Key is "Enter" or " ";
        if (!isActivateKey) return;

        e.PreventDefault();
        OpenPicker();
    }

    void HandlePaste(ClipboardEvent e)
    {
        if (e.DefaultPrevented || IsDisabled || !AllowPaste || e.Target is InputElement) return;
        e.PreventDefault();
        BeginAcquireFiles(_ => e.GetFilesAsync(), static files => files, isPicker: false);
    }

    void OpenPicker()
    {
        if (IsDisabled || !IsMounted || IsPickerOpen) return;
        var options = CreateRules().CreatePickerOptions();
        var storage = Platform.Files;
        BeginAcquireFiles(
            token => storage.PickFilesAsync(options, token),
            static result => result.Status switch
            {
                PickerStatus.Ok => result.Value,
                PickerStatus.Failed => throw (result.Error ?? new InvalidOperationException("File picker failed.")),
                _ => null,
            },
            isPicker: true);
    }
}
