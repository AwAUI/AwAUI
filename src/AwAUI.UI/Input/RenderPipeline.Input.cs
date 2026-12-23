using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Text;

namespace AwAUI.UI;

// 输入框的段落与绘制：预编辑文本带下划线、选区高亮、插入点、内容超宽时的水平滚动。
public sealed partial class RenderPipeline
{
    /// <summary>选区高亮色（与默认样式表的焦点环同一色系，半透明叠在文字下面）。</summary>
    static readonly Color SelectionColor = new(0.31f, 0.55f, 0.97f, 0.32f);

    readonly List<Rect> _inputRects = new();

    /// <summary>插入点闪烁周期（可见与不可见各占一半）。单个输入框可以用 <see cref="InputElement.CaretBlinkInterval"/> 覆盖。</summary>
    public static TimeSpan CaretBlinkInterval { get; set; } = TimeSpan.FromMilliseconds(530);

    InputElement? _caretBlinkInput;
    IDisposable? _caretBlinkTimer;
    long _caretBlinkVersion;
    TimeSpan? _caretBlinkInterval;

    /// <summary>输入框的段落内容：显示文本（值 + 预编辑文本，密码框为圆点）、占位文本，或撑起一行高度的零宽空格。</summary>
    void AddInputText(InputElement input, ComputedStyle style, TextStyle ts, ParagraphBuilder builder)
    {
        string doc = input.DisplayText;
        if (doc.Length > 0)
        {
            if (input.IsPassword)
            {
                builder.AddText(TextEditing.Mask(doc));
                return;
            }
            if (!input.IsComposing)
            {
                builder.AddText(doc);
                return;
            }
            int cs = input.CompositionStart, ce = cs + input.CompositionText.Length;
            if (cs > 0) builder.AddText(doc.AsSpan(0, cs));
            builder.PushStyle(Underlined(ts));
            builder.AddText(input.CompositionText);
            builder.Pop();
            if (ce < doc.Length) builder.AddText(doc.AsSpan(ce));
        }
        else if (!string.IsNullOrEmpty(input.Placeholder))
        {
            builder.PushStyle(PlaceholderTextStyle(input, style)); // ::placeholder（没有规则时半透明）
            builder.AddText(input.Placeholder!);
            builder.Pop();
        }
        else
        {
            // 空输入框仍有一行高度（光标停靠）
            builder.AddText("​");
        }
    }

    /// <summary>预编辑文本的样式：在原样式上加实线下划线（输入法组合的通行显示方式）。</summary>
    static TextStyle Underlined(TextStyle s) => new()
    {
        FontFamilies = s.FontFamilies,
        FontSize = s.FontSize,
        FontWeight = s.FontWeight,
        FontStyle = s.FontStyle,
        FontStretch = s.FontStretch,
        Color = s.Color,
        Foreground = s.Foreground,
        Decoration = s.Decoration | TextDecorationLine.Underline,
        DecorationColor = s.DecorationColor,
        DecorationStyle = TextDecorationStyle.Solid,
        DecorationThickness = s.DecorationThickness,
        LetterSpacing = s.LetterSpacing,
        WordSpacing = s.WordSpacing,
        LineHeight = s.LineHeight,
        TextTransform = s.TextTransform,
        Locale = s.Locale,
        Features = s.Features,
        Variation = s.Variation,
    };

    /// <summary>
    /// 绘制输入框的段落：文本在内容盒内垂直居中；获得焦点时画选区高亮与插入点（选区非空时不画插入点）；
    /// 输入法选中的文节加粗下划线。文本比内容盒宽时水平滚动使插入点可见，并裁剪到内边距盒。
    /// 记录段落原点与插入点（相对边框盒），供命中测试与候选窗定位。
    /// </summary>
    void PaintInput(RenderBox b, ComputedStyle style, TextParagraph para, InputElement input) =>
        PaintInputCore(_dc!, b, style, para, input, shiftX: 0, shiftY: 0);

    /// <summary>
    /// <see cref="PaintInput"/> 的实现：<paramref name="shiftX"/>/<paramref name="shiftY"/> 是录制坐标相对滚动后绝对坐标的祖先滚动平移
    /// （层树内联录制用；整帧路径为 0）。记录的段落原点与插入点始终相对边框盒（<see cref="RenderBox.Border"/>），与平移无关。
    /// </summary>
    void PaintInputCore(DrawingContext dc, RenderBox b, ComputedStyle style, TextParagraph para, InputElement input,
        float shiftX, float shiftY)
    {
        var tl = para.Layout;
        tl.Layout(b.ContentWidth + TextParagraph.WidthSlack);
        string doc = input.DisplayText;
        bool pw = input.IsPassword;
        bool hasText = doc.Length > 0;
        bool focused = input.IsFocused;

        // 插入点与选区（显示文本下标）
        int caretDoc, selStartDoc, selEndDoc;
        if (input.IsComposing)
        {
            caretDoc = input.CompositionStart + input.CompositionSelectionEnd;
            selStartDoc = selEndDoc = caretDoc;
        }
        else
        {
            caretDoc = input.SelectionFocus;
            selStartDoc = input.SelectionStart;
            selEndDoc = input.SelectionEnd;
        }
        int caret = hasText ? TextEditing.ToDisplay(doc, caretDoc, pw) : 0;
        var caretRect = tl.GetCaretRect(new TextPosition(caret, input.IsComposing ? TextAffinity.Upstream : input.FocusAffinity));

        // 水平滚动：只在文本超出内容盒时出现，使插入点保持在可见范围内（滚动量只在需要时变化，重复计算结果不变）
        float contentW = b.ContentWidth;
        float textW = hasText ? tl.Width : 0;
        float scroll = input.ScrollX;
        if (textW <= contentW) scroll = 0;
        else
        {
            float maxScroll = textW - contentW + 1;
            if (caretRect.X - scroll > contentW - 1) scroll = caretRect.X - contentW + 1;
            if (caretRect.X - scroll < 0) scroll = caretRect.X;
            scroll = Math.Max(0, Math.Min(scroll, maxScroll));
        }
        input.ScrollX = scroll;

        // 单行输入框：文本在内容盒内垂直居中
        // 水平滚动量单独对齐；段落原点相对边框盒原点、只由 PaintGeometry 与段落自身得到（与盒的位置无关），
        // 元素整体移动后缓存平移复用时像素不变
        var g = b.Geometry;
        float localY;
        bool clipsHeight = false;
        if (input.IsMultiline)
        {
            float scrollY = input.ScrollY;
            float fullHeight = Math.Max(tl.Height, caretRect.Bottom);
            if (focused)
            {
                if (caretRect.Top < scrollY) scrollY = caretRect.Top;
                if (caretRect.Bottom > scrollY + b.ContentHeight) scrollY = caretRect.Bottom - b.ContentHeight;
            }
            input.ScrollY = Math.Max(0, Math.Min(scrollY, fullHeight - b.ContentHeight));
            localY = g.ContentY - Snap(input.ScrollY);
            clipsHeight = fullHeight > b.ContentHeight + 0.5f;
        }
        // 垂直居中按未对齐的内容盒上沿（Fraction：相对未对齐边框盒的内缩）计算后再对齐
        else localY = Snap(g.Fraction + Math.Max(0, (b.ContentHeight - tl.Height) / 2));
        var local = new Point(g.ContentX - Snap(scroll), localY);
        bool clip = clipsHeight || scroll > 0 || textW > contentW + 0.5f;
        if (clip)
        {
            dc.Save();
            var bw = BoxPainter.GetBorderWidths(style, _scale);
            dc.ClipRect(Rect.FromLTRB(b.Border.Left + bw.Left + shiftX, b.Border.Top + bw.Top + shiftY,
                b.Border.Right - bw.Right + shiftX, b.Border.Bottom - bw.Bottom + shiftY));
        }

        // 选区、文字、输入法下划线与插入点都在段落局部坐标中录制（与 TextLayout.Paint 相同）：小数坐标不随输入框的绝对位置舍入
        dc.Save();
        dc.Translate(b.Border.X + local.X + shiftX, b.Border.Y + local.Y + shiftY);
        var spans = input.HighlightSpans;
        if (!pw && hasText && spans is { Count: > 0 })
        {
            int docLen = doc.Length;
            for (int si = 0; si < spans.Count; si++)
            {
                var span = spans[si];
                if (span.Background is not { IsTransparent: false } bg) continue;
                int hs = Math.Clamp(span.Start, 0, docLen);
                int he = Math.Clamp(span.End, hs, docLen);
                if (hs == he) continue;
                _inputRects.Clear();
                tl.GetSelectionRects(new TextRange(hs, he), _inputRects);
                foreach (var r in _inputRects) dc.FillRect(r, bg);
            }
        }
        if (focused && hasText && selStartDoc != selEndDoc)
        {
            int ds = TextEditing.ToDisplay(doc, selStartDoc, pw), de = TextEditing.ToDisplay(doc, selEndDoc, pw);
            _inputRects.Clear();
            tl.GetSelectionRects(new TextRange(ds, de), _inputRects);
            var highlight = SelectionHighlight(input) ?? SelectionColor; // ::selection 的背景色
            foreach (var r in _inputRects) dc.FillRect(r, highlight);
        }
        if (!para.IsEmpty) tl.Paint(dc, default);
        if (!pw && hasText && spans is { Count: > 0 })
        {
            int docLen = doc.Length;
            for (int si = 0; si < spans.Count; si++)
            {
                var span = spans[si];
                if (span.Foreground is not { IsTransparent: false } fg) continue;
                int hs = Math.Clamp(span.Start, 0, docLen);
                int he = Math.Clamp(span.End, hs, docLen);
                if (hs == he) continue;
                _inputRects.Clear();
                tl.GetSelectionRects(new TextRange(hs, he), _inputRects);
                if (_inputRects.Count == 0) continue;
                var spanPaint = new Paint(fg);
                foreach (var r in _inputRects)
                {
                    dc.Save();
                    dc.ClipRect(r);
                    tl.Paint(dc, default, spanPaint);
                    dc.Restore();
                }
            }
        }
        // ::selection 的文字色（selection:text-*）：只在选区矩形内用该颜色重绘字形。
        var elementColor = style.ResolveColor(style.Color);
        if (focused && hasText && selStartDoc != selEndDoc && SelectionTextColor(input) is { } selColor && selColor != elementColor)
        {
            var paint = new Paint(selColor);
            foreach (var r in _inputRects)
            {
                dc.Save();
                dc.ClipRect(r);
                tl.Paint(dc, default, paint);
                dc.Restore();
            }
        }

        float line = 1f / _scale * Math.Max(1, (float)Math.Round(_scale));
        bool caretActive = focused && !input.ReadOnly && selStartDoc == selEndDoc;
        // 输入法组合期间插入点保持可见（组合自身的下划线与文节表明位置）；其余时间按周期闪烁
        UpdateCaretBlink(input, caretActive && !input.IsComposing);
        if (input.IsComposing && !pw && input.CompositionSelectionStart != input.CompositionSelectionEnd)
        {
            // 输入法正在转换的文节：在普通下划线之上加粗
            int ds = input.CompositionStart + input.CompositionSelectionStart, de = input.CompositionStart + input.CompositionSelectionEnd;
            _inputRects.Clear();
            tl.GetSelectionRects(new TextRange(ds, de), _inputRects);
            foreach (var r in _inputRects) dc.FillRect(new Rect(r.X, r.Bottom - 2 * line, r.Width, 2 * line), elementColor);
        }
        // 段落原点已对齐设备像素：插入点在局部坐标中对齐即对齐到设备像素；caret-color: auto 沿用元素文字色
        float caretX = Snap(caretRect.X);
        var caretColor = style.CaretColor.IsAuto ? elementColor : style.ResolveColor(style.CaretColor.Color);
        if (caretActive && input.CaretVisible && !caretColor.IsTransparent)
            dc.FillRect(new Rect(caretX, caretRect.Y, line, caretRect.Height), caretColor);
        dc.Restore();
        if (clip) dc.Restore();

        // 记录几何始终相对边框盒，与平移无关（层树重录不会污染整帧路径写入的值）
        input.TextOriginLocal = local;
        input.CaretLocal = new Rect(local.X + caretX, local.Y + caretRect.Y, line, caretRect.Height);
        input.PaintedText = hasText ? tl.Text : "";
        input.HasPaintedGeometry = true;
    }

    /// <summary>
    /// 维护获得焦点的输入框的插入点闪烁：每次绘制时按光标版本重新开始可见阶段，之后由时钟定时器切换可见状态并请求重绘。
    /// 没有时钟（无窗口渲染）时不闪烁，插入点保持可见；输入框可以把 <see cref="InputElement.CaretBlinkInterval"/> 设为
    /// <see cref="TimeSpan.Zero"/> 或负值让插入点常亮。
    /// </summary>
    void UpdateCaretBlink(InputElement input, bool active)
    {
        if (!active || _root?.Clock is not { } clock)
        {
            CancelCaretBlink();
            input.CaretVisible = true;
            return;
        }
        var interval = input.CaretBlinkInterval ?? CaretBlinkInterval;
        if (interval <= TimeSpan.Zero)
        {
            CancelCaretBlinkTimer();
            _caretBlinkInput = input;
            _caretBlinkVersion = input.CaretBlinkVersion;
            _caretBlinkInterval = interval;
            input.CaretVisible = true;
            return;
        }
        bool reset = !ReferenceEquals(_caretBlinkInput, input) || _caretBlinkVersion != input.CaretBlinkVersion
            || _caretBlinkInterval != interval;
        _caretBlinkInput = input;
        _caretBlinkVersion = input.CaretBlinkVersion;
        _caretBlinkInterval = interval;
        if (reset)
        {
            input.CaretVisible = true;
            CancelCaretBlinkTimer();
        }
        _caretBlinkTimer ??= clock.Schedule(interval, OnCaretBlink);
    }

    void OnCaretBlink()
    {
        _caretBlinkTimer = null;
        if (_caretBlinkInput is not { } input || !input.IsAttached || !ReferenceEquals(input.Root, _root)) return;
        input.CaretVisible = !input.CaretVisible;
        input.MarkDirty(ElementDirtyFlags.Overlay);
        _root?.OnElementDirty();
    }

    void CancelCaretBlink()
    {
        CancelCaretBlinkTimer();
        _caretBlinkInput = null;
        _caretBlinkInterval = null;
    }

    void CancelCaretBlinkTimer()
    {
        _caretBlinkTimer?.Dispose();
        _caretBlinkTimer = null;
    }
}
