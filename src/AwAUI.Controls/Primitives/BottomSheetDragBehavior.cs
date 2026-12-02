using System;
using System.Globalization;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Controls.Primitives;

/// <summary>
/// Shared pointer-drag behavior for bottom sheets. The handle keeps pointer capture while the sheet element receives
/// a temporary transform; releasing past a quarter of the sheet (or faster than 0.5 px/ms) requests dismissal,
/// otherwise the transform is cleared so the sheet can snap back with CSS.
/// </summary>
public sealed class BottomSheetDragBehavior
{
    PointerDragSession<TimeSpan> _drag;
    Element? _sheet;
    float _offset;

    /// <summary>Current downward offset while dragging.</summary>
    public float Offset => _offset;

    /// <summary>Whether a drag is active.</summary>
    public bool IsDragging => _drag.IsActive;

    /// <summary>Starts a drag from a sheet handle. <paramref name="sheet"/> is the element translated by the drag.</summary>
    public bool Begin(Element sheet, PointerEvent e)
    {
        if (sheet is null) throw new ArgumentNullException(nameof(sheet));
        if (e.DefaultPrevented || e.Button != PointerButtons.Left || e.CurrentTarget is not Element capture) return false;
        EndVisualState();
        _drag.Begin(capture, e, e.Timestamp);
        _sheet = sheet;
        _offset = 0;
        sheet.SetAttributeOverride("data-dragging", "true");
        sheet.SetStyleOverride("transition", "none");
        sheet.SetStyleOverride("transform", "translate3d(0px, 0px, 0px)");
        e.PreventDefault();
        return true;
    }

    /// <summary>Moves the sheet with the captured pointer.</summary>
    public void Move(PointerEvent e)
    {
        if (!_drag.IsActiveFor(e) || _sheet is not { } sheet) return;
        _offset = Math.Max(0f, (float)(e.Position.Y - _drag.StartPosition.Y));
        sheet.SetStyleOverride("transform", "translate3d(0px, " + Format(_offset) + "px, 0px)");
        e.PreventDefault();
    }

    /// <summary>Ends a drag. Returns false when the event does not belong to the active drag.</summary>
    public bool End(PointerEvent e, out bool dismiss)
    {
        dismiss = false;
        if (!_drag.EndIfMatches(e, out var startTime)) return false;
        float offset = _offset;
        float height = _sheet?.GetBoundingClientRect().Height ?? 0f;
        double elapsedMs = Math.Max(1d, (e.Timestamp - startTime).TotalMilliseconds);
        EndVisualState();
        if (offset > 0f)
        {
            float threshold = Math.Max(64f, height * 0.25f);
            dismiss = offset > threshold || offset / elapsedMs > 0.5f;
        }
        e.PreventDefault();
        return true;
    }

    /// <summary>Cancels the drag without dismissing.</summary>
    public bool Cancel(PointerEvent e)
    {
        if (!_drag.EndIfMatches(e)) return false;
        EndVisualState();
        return true;
    }

    /// <summary>Releases any active capture and clears the temporary visual state.</summary>
    public void Reset()
    {
        _drag.End();
        EndVisualState();
    }

    void EndVisualState()
    {
        if (_sheet is not { } sheet) return;
        sheet.SetAttributeOverride("data-dragging", null);
        sheet.SetStyleOverride("transition", null);
        sheet.SetStyleOverride("transform", null);
        _sheet = null;
        _offset = 0;
    }

    static string Format(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
