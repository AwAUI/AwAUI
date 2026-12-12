using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using AwAUI.Graphics;

namespace AwAUI.UI;

/// <summary>
/// 强类型合成层视觉覆写参数（design/39 D84）：以独立后置合成层语义叠加于 CSS 计算样式之外，
/// 写入时走 <see cref="VisualSlotTable"/> 零字符串、零 CSS 级联、零布局、零 DisplayList 重录快路径。
/// </summary>
public struct VisualProps : IEquatable<VisualProps>
{
    public float TranslateX;
    public float TranslateY;
    public float ScaleX = 1f;
    public float ScaleY = 1f;
    public float RotationRad;
    public float Opacity = 1f;
    /// <summary>缩放与旋转的相对原点 X（相对边框盒宽度，默认 0.5）。</summary>
    public float OriginX = 0.5f;
    /// <summary>缩放与旋转的相对原点 Y（相对边框盒高度，默认 0.5）。</summary>
    public float OriginY = 0.5f;
    /// <summary>可选的局部坐标轴对齐裁剪矩形（相对边框盒原点）。</summary>
    public Rect? ClipRect;

    public VisualProps() { }

    public static VisualProps Identity => new();

    public readonly bool IsIdentity =>
        TranslateX == 0f && TranslateY == 0f && ScaleX == 1f && ScaleY == 1f
        && RotationRad == 0f && Opacity >= 1f && ClipRect is null;

    public readonly bool HasTransform =>
        TranslateX != 0f || TranslateY != 0f || ScaleX != 1f || ScaleY != 1f || RotationRad != 0f;

    /// <summary>将当前视觉参数按元素边框盒 <paramref name="border"/> 换算为 2D 仿射变换矩阵（与 CSS 坐标空间一致）。</summary>
    public readonly Matrix3x2 ComputeMatrix(Rect border)
    {
        if (!HasTransform) return Matrix3x2.Identity;
        if (ScaleX == 1f && ScaleY == 1f && RotationRad == 0f)
            return Matrix3x2.CreateTranslation(TranslateX, TranslateY);

        float ox = border.X + border.Width * OriginX;
        float oy = border.Y + border.Height * OriginY;
        var m = Matrix3x2.CreateTranslation(-ox, -oy);
        if (ScaleX != 1f || ScaleY != 1f)
            m *= Matrix3x2.CreateScale(ScaleX, ScaleY);
        if (RotationRad != 0f)
            m *= Matrix3x2.CreateRotation(RotationRad);
        m *= Matrix3x2.CreateTranslation(ox + TranslateX, oy + TranslateY);
        return m;
    }

    /// <summary>将本参数直接编码进 <see cref="VisualSlotData"/>（保留槽位既有 Generation）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void WriteToSlot(ref VisualSlotData slot, Rect border)
    {
        uint gen = slot.Generation;
        float opacity = float.IsNaN(Opacity) ? 1f : Math.Clamp(Opacity, 0f, 1f);
        var flags = VisualSlotFlags.None;
        Matrix3x2 mat = Matrix3x2.Identity;

        if (opacity <= 0f)
        {
            flags |= VisualSlotFlags.Invisible;
        }
        else
        {
            if (opacity < 1f) flags |= VisualSlotFlags.HasOpacity;
            if (HasTransform)
            {
                mat = ComputeMatrix(border);
                flags |= VisualSlotFlags.HasTransform;
                if (RotationRad == 0f && ScaleX > 0f && ScaleY > 0f)
                    flags |= VisualSlotFlags.AffineOnly;
            }
            else
            {
                flags |= VisualSlotFlags.AffineOnly;
            }
            if (ClipRect is { } clip)
            {
                flags |= VisualSlotFlags.HasClipRect;
                slot.ClipRect = clip.Offset(border.X, border.Y);
            }
            else
            {
                slot.ClipRect = default;
            }
        }

        slot.Transform = mat;
        slot.Opacity = opacity;
        slot.Generation = gen;
        slot.Flags = flags;
    }

    public readonly bool Equals(VisualProps other) =>
        TranslateX.Equals(other.TranslateX)
        && TranslateY.Equals(other.TranslateY)
        && ScaleX.Equals(other.ScaleX)
        && ScaleY.Equals(other.ScaleY)
        && RotationRad.Equals(other.RotationRad)
        && Opacity.Equals(other.Opacity)
        && OriginX.Equals(other.OriginX)
        && OriginY.Equals(other.OriginY)
        && Nullable.Equals(ClipRect, other.ClipRect);

    public override readonly bool Equals(object? obj) => obj is VisualProps p && Equals(p);

    public override readonly int GetHashCode() =>
        HashCodeCompat.Combine(TranslateX.GetHashCode(), TranslateY.GetHashCode(), ScaleX.GetHashCode(), Opacity.GetHashCode());

    public static bool operator ==(in VisualProps a, in VisualProps b) => a.Equals(b);
    public static bool operator !=(in VisualProps a, in VisualProps b) => !a.Equals(b);
}

/// <summary>元素强类型视觉直绑回调（design/39 D84/D86）：在视觉合成阶段求值，不触发组件 Build()、CSS 级联与布局。</summary>
public delegate void VisualBindCallback(ref VisualProps props);

/// <summary>
/// 元素的强类型合成视觉观察者（design/39 D83/D84）：订阅在 <see cref="VisualBindCallback"/> 中读取的
/// <see cref="State{T}"/> / <see cref="Computed{T}"/> / <c>[State]</c> / <c>[Motion]</c>，
/// 变化时仅写入存活元素的 <see cref="VisualProps"/> 并排入 <see cref="UIRoot"/> 的合成脏队列。
/// </summary>
internal sealed class VisualBindingObserver : ReactiveCell
{
    readonly Element _element;
    VisualBindCallback _callback;
    internal bool _queued;

    public VisualBindingObserver(Element element, VisualBindCallback callback)
    {
        _element = element;
        _callback = callback;
    }

    public Element Element => _element;
    public VisualBindCallback Callback => _callback;

    internal override bool IsLinked => _element.IsAttached;

    internal override void Schedule()
    {
        if (_element.Root is { } root)
            root.ScheduleVisualBinding(this);
    }

    public void UpdateCallback(VisualBindCallback callback)
    {
        if (Equals(_callback, callback))
        {
            if (_status != CellStatus.Clean && ReactiveRuntime.ShouldRun(this))
                EvaluateAndApply();
            return;
        }
        _callback = callback;
        EvaluateAndApply();
    }

    public void EvaluateAndApply()
    {
        _status = CellStatus.Clean;
        var rt = ReactiveRuntime.Current;
        var frame = rt.PushFrame(this);
        var props = VisualProps.Identity;
        Exception? error = null;
        bool stale;
        try
        {
            try
            {
                _callback(ref props);
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }
        finally
        {
            stale = rt.FinishTracking(this, frame);
            rt.PopFrame();
        }

        if (error is not null)
        {
            if (_element.Root is { } root)
                root.ReportError(error, _element.Owner, ErrorPhase.Build);
            else
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            return;
        }

        _element.SetVisualOverride(in props);

        if (stale && _element.Root is { } activeRoot)
        {
            _status = CellStatus.Dirty;
            activeRoot.ScheduleVisualBinding(this);
        }
    }

    public void OnAttached(UIRoot root)
    {
        var deps = _deps;
        if (deps is null)
        {
            EvaluateAndApply();
            return;
        }
        bool stale = _status != CellStatus.Clean;
        for (int i = 0; i < deps.Count; i++)
        {
            var e = deps[i];
            ReactiveRuntime.Link(e);
            if (e.Source._version != e.Version) stale = true;
        }
        if (stale)
        {
            _status = CellStatus.Dirty;
            root.ScheduleVisualBinding(this);
        }
    }

    public void OnDetached()
    {
        _queued = false;
        var deps = _deps;
        if (deps is null) return;
        for (int i = 0; i < deps.Count; i++)
        {
            var e = deps[i];
            if (e.Linked) ReactiveRuntime.Unlink(e);
        }
    }

    public void Dispose()
    {
        _queued = false;
        ReactiveRuntime.UnlinkAll(this);
    }
}
