using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Controls;

/// <summary>
/// A drag-and-drop file target that hosts arbitrary child content and validates dropped files
/// using <see cref="FileSelectionRules"/>.
/// </summary>
public sealed partial class DropZone : FileDropControlBase
{
    /// <summary>Child content rendered inside the drop zone.</summary>
    public NodeList? Children { get; set; }

    /// <summary>Invoked on the UI thread with the accepted files when files are dropped.</summary>
    public Action<IReadOnlyList<StorageFile>>? OnFilesDropped { get; set; }

    protected override void OnFilesAccepted(IReadOnlyList<StorageFile> files) =>
        OnFilesDropped?.Invoke(files);

    protected override Node Build() => BuildRoot(
        baseClass: "aw-drop-zone",
        defaultRole: Role.Region,
        defaultAriaLabel: AllowFolders ? "Drop files or folders here"
            : Multiple ? "Drop files here" : "Drop file here",
        children: Children ?? []);
}
