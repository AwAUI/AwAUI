using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Controls.Primitives;

/// <summary>Insertion point relative to the target item. Inside is used by hierarchical controls.</summary>
public enum DropPosition { Before, After, Inside }

/// <summary>A proposed edit to the application's collection. Both keys refer to the order before the edit.</summary>
public readonly record struct ReorderRequest<T>(T Source, T Target, DropPosition Position);

/// <summary>One local drag scope per collection. Pass its handlers to each enabled item.</summary>
public sealed class ReorderBehavior<T> where T : notnull
{
    Point _down;
    long? _pointer;
    T _source = default!;
    DataTransfer? _active;
    Element? _marker;
    string? _oldShadow;
    string? _edge;

    /// <summary>Attach via ElementNode.MergeAttributes or the component's forwarded attributes.</summary>
    public AttributeDictionary Handlers(T key, Action<ReorderRequest<T>> onReorder, bool horizontal = false,
        bool allowInside = false, Func<T, T, bool>? canDrop = null, Action<T, Point>? onOutside = null,
        bool allowFromButton = false)
    {
        void Start(PointerEvent e)
        {
            if (e.DefaultPrevented || e.Button != PointerButtons.Left || e.CurrentTarget is not { } item
                || e.Target is not { } target || _active is not null) return;
            for (var node = target; node is not null && node != item; node = node.Parent)
                if (node is InputElement || node.Role == Role.Link ||
                    (!allowFromButton && (node.IsFocusable || node.CanBeDisabled))) return;
            _pointer = e.PointerId;
            _down = e.Position;
            _source = key;
            // Capture the original descendant so an ordinary click still reaches it.
            target.SetPointerCapture(e.PointerId);
        }

        void Move(PointerEvent e)
        {
            if (e.PointerId != _pointer || e.CurrentTarget is not { } item || (e.Buttons & PointerButtons.Left) == 0) return;
            if (Math.Abs(e.Position.X - _down.X) < 5 && Math.Abs(e.Position.Y - _down.Y) < 5) return;
            _pointer = null;
            if (!EqualityComparer<T>.Default.Equals(_source, key)) return;
            e.PreventDefault();
            var transfer = new DataTransfer();
            transfer.Custom["application/x-awaui-reorder"] = Array.Empty<byte>();
            _active = transfer;
            _ = RunDrag(item, transfer, onOutside);
        }

        void End(PointerEvent e)
        {
            if (_pointer == e.PointerId) _pointer = null;
        }

        void Preview(DragEvent e)
        {
            if (!ReferenceEquals(e.Data, _active) || e.CurrentTarget is not { } target) return;
            e.StopPropagation();
            if (EqualityComparer<T>.Default.Equals(_source, key) || canDrop?.Invoke(_source, key) == false)
            {
                ClearMarker();
                return;
            }
            var box = target.GetBoundingClientRect();
            float fraction = horizontal
                ? (e.Position.X - box.X) / Math.Max(box.Width, 1)
                : (e.Position.Y - box.Y) / Math.Max(box.Height, 1);
            bool rtl = horizontal && target.ComputedStyle?.Direction == AwAUI.Css.Values.CssDirection.Rtl;
            if (rtl) fraction = 1 - fraction;
            var position = allowInside && fraction is >= 0.25f and <= 0.75f ? DropPosition.Inside
                : fraction < 0.5f ? DropPosition.Before : DropPosition.After;
            e.Effect = DragDropEffects.Move;
            if (e.Type == "drop")
            {
                ClearMarker();
                onReorder(new(_source, key, position));
                return;
            }
            string edge = position == DropPosition.Inside ? "inside" : horizontal
                ? ((position == DropPosition.Before) ^ rtl ? "left" : "right")
                : position == DropPosition.Before ? "top" : "bottom";
            ShowMarker(target, edge);
        }

        return new AttributeDictionary
        {
            ["onpointerdown"] = (Action<PointerEvent>)Start,
            ["onpointermove"] = (Action<PointerEvent>)Move,
            ["onpointerup"] = (Action<PointerEvent>)End,
            ["onpointercancel"] = (Action<PointerEvent>)End,
            ["ondragenter"] = (Action<DragEvent>)Preview,
            ["ondragover"] = (Action<DragEvent>)Preview,
            ["ondragleave"] = (Action<DragEvent>)(e => { if (e.CurrentTarget == _marker) ClearMarker(); }),
            ["ondrop"] = (Action<DragEvent>)Preview,
        };
    }

    async Task RunDrag(Element item, DataTransfer transfer, Action<T, Point>? outside)
    {
        var parent = item.Parent;
        try
        {
            // A virtualized list can recycle the source row during edge scrolling.
            await (parent ?? item).StartLocalDragAsync(transfer, onUnhandledDrop: outside is null ? null : p =>
            {
                if (parent is { IsAttached: true } && !parent.GetBoundingClientRect().Contains(p))
                    outside(_source, p);
            });
        }
        finally
        {
            _active = null;
            ClearMarker();
        }
    }

    void ShowMarker(Element target, string edge)
    {
        if (target == _marker && _edge == edge) return;
        ClearMarker();
        _marker = target;
        _edge = edge;
        _oldShadow = target.GetStyleOverride("box-shadow");
        target.SetAttributeOverride("data-drop-position", edge);
        var inset = edge switch
        {
            "left" => "2px 0", "right" => "-2px 0", "top" => "0 2px", "bottom" => "0 -2px",
            _ => "0 0 0 2px",
        };
        target.SetStyleOverride("box-shadow", $"inset {inset} var(--aw-accent, currentColor)");
    }

    void ClearMarker()
    {
        if (_marker is not { } marker) return;
        _marker = null;
        marker.SetAttributeOverride("data-drop-position", null);
        marker.SetStyleOverride("box-shadow", _oldShadow);
    }
}
