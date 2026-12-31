using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using AwAUI.Css.Values;

namespace AwAUI.Css.Animation;

/// <summary>
/// 动画与过渡管线的零装箱计算值联合体（C# 15 自定义 <see cref="UnionAttribute"/> + <see cref="IUnion"/>）：
/// 采用 4 字段顺序布局（<c>object?</c> + <see cref="Vector4"/> + <c>int</c> + <c>uint</c> = 32 B，无 <c>LayoutKind.Explicit</c>），
/// 满足 RyuJIT 4 字段寄存器提升（struct promotion / enregistration）上限，消除每帧采样与插值的堆装箱与栈帧零初始化开销。
/// </summary>
[Union]
internal readonly struct AnimatedValue : IUnion, IEquatable<AnimatedValue>
{
    const byte TagEmpty = 0;
    const byte TagFloat = 1;
    const byte TagInt = 2;
    const byte TagEnum = 3;
    const byte TagColor = 4;
    const byte TagSize = 5;
    const byte TagLengthPercentage = 6;
    const byte TagLineHeight = 7;
    const byte TagIntegerOrAuto = 8;
    const byte TagAspectRatio = 9;
    const byte TagCornerRadius = 10;
    const byte TagPosition = 11;
    const byte TagTranslate = 12;
    const byte TagRotate = 13;
    const byte TagScale = 14;
    const byte TagTransformOrigin = 15;
    const byte TagVerticalAlign = 16;
    const byte TagTextIndent = 17;
    const byte TagTabSize = 18;
    const byte TagDecorationThickness = 19;
    const byte TagBorderSpacing = 20;
    const byte TagAutoColor = 21;
    const byte TagObject = 22;
    const byte TagGridLine = 23;
    const byte TagSvgPaint = 24;
    const byte TagScrollSnapType = 25;
    const byte TagScrollSnapAlign = 26;
    const byte TagBorderImageRepeat = 27;
    const byte TagBorderImageSlice = 28;
    const byte TagListStyleType = 29;
    const byte TagScrollbarAuto = 30;

    static class EnumBoxer<TEnum> where TEnum : struct, Enum
    {
        public static readonly Func<int, object> Box = static v => IntToEnum<TEnum>(v);
    }

    readonly object? _obj;
    readonly Vector4 _v;
    readonly int _i0;
    readonly uint _meta;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint Meta(byte tag, byte b0 = 0, byte b1 = 0, byte b2 = 0) =>
        tag | ((uint)b0 << 8) | ((uint)b1 << 16) | ((uint)b2 << 24);

    byte Tag
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (byte)_meta;
    }

    byte B0
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (byte)(_meta >> 8);
    }

    byte B1
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (byte)(_meta >> 16);
    }

    byte B2
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (byte)(_meta >> 24);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    AnimatedValue(object? obj, Vector4 v, int i0, uint meta)
    {
        _obj = obj;
        _v = v;
        _i0 = i0;
        _meta = meta;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(float value)
    {
        _obj = null;
        _v = new Vector4(value, 0, 0, 0);
        _i0 = 0;
        _meta = TagFloat;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(int value)
    {
        _obj = null;
        _v = default;
        _i0 = value;
        _meta = TagInt;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(in CssColor value)
    {
        _obj = value.DeferredExpr;
        _v = CssColor.Channels(value.Value);
        _i0 = 0;
        _meta = TagColor;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(in SizeValue value)
    {
        _obj = value._obj;
        _v = new Vector4(value._val, 0, 0, 0);
        _i0 = 0;
        _meta = Meta(TagSize, (byte)value._kind, value._lpTag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(LengthPercentage value)
    {
        _obj = value._obj;
        _v = new Vector4(value._val, 0, 0, 0);
        _i0 = 0;
        _meta = Meta(TagLengthPercentage, value._tag);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(LineHeight value)
    {
        _obj = null;
        _v = new Vector4(value.Value, 0, 0, 0);
        _i0 = 0;
        _meta = Meta(TagLineHeight, (byte)value.Kind);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(IntegerOrAuto value)
    {
        _obj = null;
        _v = default;
        _i0 = value.Value;
        _meta = Meta(TagIntegerOrAuto, value.IsAuto ? (byte)1 : (byte)0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(AspectRatioValue value)
    {
        _obj = null;
        _v = new Vector4(value.Width, value.Height, 0, 0);
        _i0 = 0;
        _meta = Meta(TagAspectRatio, (byte)((value.HasRatio ? 1 : 0) | (value.IsAuto ? 2 : 0)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(CornerRadius value)
    {
        var h = value.Horizontal;
        var v = value.Vertical;
        if (h._obj is null && v._obj is null)
        {
            _obj = null;
            _v = new Vector4(h._val, v._val, 0, 0);
            _i0 = 0;
            _meta = Meta(TagCornerRadius, h._tag, v._tag);
        }
        else
        {
            _obj = value;
            _v = default;
            _i0 = 0;
            _meta = TagObject;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(PositionValue value)
    {
        var x = value.X;
        var y = value.Y;
        if (x._obj is null && y._obj is null)
        {
            _obj = null;
            _v = new Vector4(x._val, y._val, 0, 0);
            _i0 = 0;
            _meta = Meta(TagPosition, x._tag, y._tag);
        }
        else
        {
            _obj = value;
            _v = default;
            _i0 = 0;
            _meta = TagObject;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(CssTranslate value)
    {
        var x = value.X;
        var y = value.Y;
        if (x._obj is null && y._obj is null)
        {
            _obj = null;
            _v = new Vector4(x._val, y._val, value.Z, 0);
            _i0 = 0;
            _meta = Meta(TagTranslate, x._tag, y._tag, value.IsNone ? (byte)0 : (byte)1);
        }
        else
        {
            _obj = value;
            _v = default;
            _i0 = 0;
            _meta = TagObject;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(CssRotate value)
    {
        _obj = null;
        _v = new Vector4(value.AxisX, value.AxisY, value.AxisZ, value.Angle);
        _i0 = 0;
        _meta = Meta(TagRotate, value.IsNone ? (byte)0 : (byte)1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(CssScale value)
    {
        _obj = null;
        _v = new Vector4(value.X, value.Y, value.Z, 0);
        _i0 = 0;
        _meta = Meta(TagScale, value.IsNone ? (byte)0 : (byte)1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(CssTransformOrigin value)
    {
        var x = value.X;
        var y = value.Y;
        if (x._obj is null && y._obj is null)
        {
            _obj = null;
            _v = new Vector4(x._val, y._val, value.Z, 0);
            _i0 = 0;
            _meta = Meta(TagTransformOrigin, x._tag, y._tag);
        }
        else
        {
            _obj = value;
            _v = default;
            _i0 = 0;
            _meta = TagObject;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(CssVerticalAlign value)
    {
        var l = value.Length;
        _obj = l._obj;
        _v = new Vector4(l._val, 0, 0, 0);
        _i0 = 0;
        _meta = Meta(TagVerticalAlign, l._tag, (byte)value.Kind);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(CssTextIndent value)
    {
        var l = value.Length;
        _obj = l._obj;
        _v = new Vector4(l._val, 0, 0, 0);
        _i0 = 0;
        _meta = Meta(TagTextIndent, l._tag, (byte)((value.Hanging ? 1 : 0) | (value.EachLine ? 2 : 0)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(CssTabSize value)
    {
        _obj = null;
        _v = new Vector4(value.Value, 0, 0, 0);
        _i0 = 0;
        _meta = Meta(TagTabSize, value.IsLength ? (byte)1 : (byte)0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(CssDecorationThickness value)
    {
        var l = value.Length;
        _obj = l._obj;
        _v = new Vector4(l._val, 0, 0, 0);
        _i0 = 0;
        _meta = Meta(TagDecorationThickness, l._tag, (byte)value.Kind);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(CssBorderSpacing value)
    {
        _obj = null;
        _v = new Vector4(value.Horizontal, value.Vertical, 0, 0);
        _i0 = 0;
        _meta = TagBorderSpacing;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AnimatedValue(CssAutoColor value)
    {
        _obj = value.Color.DeferredExpr;
        _v = CssColor.Channels(value.Color.Value);
        _i0 = 0;
        _meta = Meta(TagAutoColor, value.IsAuto ? (byte)0 : (byte)1);
    }

    public AnimatedValue(CssScrollSnapType value)
        : this(null, default, 0, Meta(TagScrollSnapType, (byte)value.Axis, value.Mandatory ? (byte)1 : (byte)0)) { }

    public AnimatedValue(CssScrollSnapAlign value)
        : this(null, default, 0, Meta(TagScrollSnapAlign, (byte)value.Block, (byte)value.Inline)) { }

    public AnimatedValue(CssBorderImageRepeat value)
        : this(null, default, 0, Meta(TagBorderImageRepeat, (byte)value.Horizontal, (byte)value.Vertical)) { }

    public AnimatedValue(in CssBorderImageSlice slice)
        : this(null, new Vector4(slice.Top, slice.Right, slice.Bottom, slice.Left), 0,
            Meta(TagBorderImageSlice, slice.PercentMask, slice.Fill ? (byte)1 : (byte)0)) { }

    public AnimatedValue(CssListStyleType marker)
    {
        // 合法的 CSS 标记在计数器名和字面文本之间二选一；保留调用方同时给出两者的值。
        this = marker.Text is not null && marker.CounterStyle is not null
            ? FromStructFallback(marker)
            : new AnimatedValue(marker.Text ?? marker.CounterStyle, default, 0,
                Meta(TagListStyleType, marker.Text is null ? (byte)0 : (byte)1));
    }

    public AnimatedValue(in CssScrollbarColor colors)
    {
        this = colors.IsAuto ? new AnimatedValue(null, default, 0, TagScrollbarAuto) : FromStructFallback(colors);
    }

    public AnimatedValue(CssGridLine line)
        : this(line.Name, default, line.Integer, Meta(TagGridLine, (byte)line.Kind)) { }

    public AnimatedValue(in CssSvgPaint paint)
    {
        // URL 和延迟颜色需要两个引用；仅在二者同时出现时退回装箱。
        var color = paint.Color;
        if (paint.Url is not null && color.DeferredExpr is not null)
        {
            this = FromStructFallback(paint);
            return;
        }
        _obj = (object?)paint.Url ?? color.DeferredExpr;
        _v = CssColor.Channels(color.Value);
        _i0 = 0;
        _meta = Meta(TagSvgPaint, (byte)paint.Kind);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AnimatedValue FromEnum<TEnum>(TEnum value) where TEnum : struct, Enum =>
        new(EnumBoxer<TEnum>.Box, default, EnumToInt(value), TagEnum);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AnimatedValue FromClass<T>(T value) where T : class =>
        new(value, default, 0, TagObject);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AnimatedValue FromStructFallback<T>(in T value) where T : struct =>
        new(value, default, 0, TagObject);

    public static AnimatedValue FromObject(object value) => value switch
    {
        float f => new(f),
        int i => new(i),
        CssColor c => new(c),
        SizeValue s => new(s),
        LengthPercentage lp => new(lp),
        LineHeight lh => new(lh),
        IntegerOrAuto ia => new(ia),
        AspectRatioValue ar => new(ar),
        CornerRadius cr => new(cr),
        PositionValue pv => new(pv),
        CssTranslate tr => new(tr),
        CssRotate rot => new(rot),
        CssScale sc => new(sc),
        CssTransformOrigin to => new(to),
        CssVerticalAlign va => new(va),
        CssTextIndent ti => new(ti),
        CssTabSize ts => new(ts),
        CssDecorationThickness dt => new(dt),
        CssBorderSpacing bs => new(bs),
        CssAutoColor ac => new(ac),
        CssScrollSnapType v => new(v),
        CssScrollSnapAlign v => new(v),
        CssBorderImageRepeat v => new(v),
        CssBorderImageSlice slice => new(slice),
        CssListStyleType marker => new(marker),
        CssScrollbarColor colors => new(colors),
        CssGridLine line => new(line),
        CssSvgPaint paint => new(paint),
        CssDisplay d => FromEnum(d),
        CssVisibility v => FromEnum(v),
        _ => new AnimatedValue(value, default, 0, TagObject),
    };

    public bool HasValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _meta != TagEmpty;
    }

    public object? Value => Tag switch
    {
        TagEmpty => null,
        TagFloat => _v.X,
        TagInt => _i0,
        TagEnum => ((Func<int, object>)_obj!)(_i0),
        TagColor => AsColor(),
        TagSize => AsSize(),
        TagLengthPercentage => AsLengthPercentage(),
        TagLineHeight => AsLineHeight(),
        TagIntegerOrAuto => AsIntegerOrAuto(),
        TagAspectRatio => AsAspectRatio(),
        TagCornerRadius => AsCornerRadius(),
        TagPosition => AsPosition(),
        TagTranslate => AsTranslate(),
        TagRotate => AsRotate(),
        TagScale => AsScale(),
        TagTransformOrigin => AsTransformOrigin(),
        TagVerticalAlign => AsVerticalAlign(),
        TagTextIndent => AsTextIndent(),
        TagTabSize => AsTabSize(),
        TagDecorationThickness => AsDecorationThickness(),
        TagBorderSpacing => AsBorderSpacing(),
        TagAutoColor => AsAutoColor(),
        TagScrollSnapType => AsScrollSnapType(),
        TagScrollSnapAlign => AsScrollSnapAlign(),
        TagBorderImageRepeat => AsBorderImageRepeat(),
        TagBorderImageSlice => AsBorderImageSlice(),
        TagListStyleType => AsListStyleType(),
        TagScrollbarAuto => CssScrollbarColor.Auto,
        TagGridLine => AsGridLine(),
        TagSvgPaint => AsSvgPaint(),
        _ => _obj,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float AsFloat() => _v.X;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int AsInt() => _i0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TEnum AsEnum<TEnum>() where TEnum : struct, Enum =>
        Tag == TagEnum ? IntToEnum<TEnum>(_i0) : (TEnum)_obj!;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssColor AsColor() => _obj is null
        ? new CssColor(Unsafe.BitCast<Vector4, Color>(_v))
        : CssColor.FromRaw((CssDeferredColor)_obj, default);

    // 仅用于已确认无延迟表达式的颜色轨道。
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool MatchesSrgb(Color color) => _v == CssColor.Channels(color);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SizeValue AsSize() => new(_obj, _v.X, (SizeKind)B0, B1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public LengthPercentage AsLengthPercentage() => new(_obj, _v.X, B0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public LineHeight AsLineHeight() => new((LineHeightKind)B0, _v.X);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public IntegerOrAuto AsIntegerOrAuto() => B0 != 0 ? IntegerOrAuto.Auto : new IntegerOrAuto(_i0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AspectRatioValue AsAspectRatio() => (B0 & 1) == 0 ? AspectRatioValue.Auto : new AspectRatioValue((B0 & 2) != 0, _v.X, _v.Y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CornerRadius AsCornerRadius() =>
        Tag == TagCornerRadius
            ? new CornerRadius(new LengthPercentage(null, _v.X, B0), new LengthPercentage(null, _v.Y, B1))
            : (CornerRadius)_obj!;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PositionValue AsPosition() =>
        Tag == TagPosition
            ? new PositionValue(new LengthPercentage(null, _v.X, B0), new LengthPercentage(null, _v.Y, B1))
            : (PositionValue)_obj!;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssTranslate AsTranslate() =>
        Tag == TagTranslate
            ? (B2 == 0 ? CssTranslate.None : new CssTranslate(new LengthPercentage(null, _v.X, B0), new LengthPercentage(null, _v.Y, B1), _v.Z))
            : (CssTranslate)_obj!;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssRotate AsRotate() => B0 == 0 ? CssRotate.None : new CssRotate(_v.X, _v.Y, _v.Z, _v.W);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssScale AsScale() => B0 == 0 ? CssScale.None : new CssScale(_v.X, _v.Y, _v.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssTransformOrigin AsTransformOrigin() =>
        Tag == TagTransformOrigin
            ? new CssTransformOrigin(new LengthPercentage(null, _v.X, B0), new LengthPercentage(null, _v.Y, B1), _v.Z)
            : (CssTransformOrigin)_obj!;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssVerticalAlign AsVerticalAlign() => new((CssVerticalAlignKind)B1, new LengthPercentage(_obj, _v.X, B0));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssTextIndent AsTextIndent() => new(new LengthPercentage(_obj, _v.X, B0), (B1 & 1) != 0, (B1 & 2) != 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssTabSize AsTabSize() => new(_v.X, B0 != 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssDecorationThickness AsDecorationThickness() => new((CssDecorationThicknessKind)B1, new LengthPercentage(_obj, _v.X, B0));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssBorderSpacing AsBorderSpacing() => new(_v.X, _v.Y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssAutoColor AsAutoColor() => B0 == 0 ? CssAutoColor.Auto : new CssAutoColor(CssColor.FromRaw((CssDeferredColor?)_obj, new Color(_v.X, _v.Y, _v.Z, _v.W)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T AsClass<T>() where T : class => (T)_obj!;

    public CssScrollSnapType AsScrollSnapType() => Tag == TagScrollSnapType
        ? new((CssScrollSnapAxis)B0, B1 != 0) : (CssScrollSnapType)_obj!;

    public CssScrollSnapAlign AsScrollSnapAlign() => Tag == TagScrollSnapAlign
        ? new((CssScrollSnapAlignment)B0, (CssScrollSnapAlignment)B1) : (CssScrollSnapAlign)_obj!;

    public CssBorderImageRepeat AsBorderImageRepeat() => Tag == TagBorderImageRepeat
        ? new((CssBorderImageRepeatStyle)B0, (CssBorderImageRepeatStyle)B1) : (CssBorderImageRepeat)_obj!;

    public CssBorderImageSlice AsBorderImageSlice() => Tag == TagBorderImageSlice
        ? new(_v.X, _v.Y, _v.Z, _v.W, B0, B1 != 0) : (CssBorderImageSlice)_obj!;

    public CssListStyleType AsListStyleType() => Tag != TagListStyleType ? (CssListStyleType)_obj!
        : B0 == 0 ? new((string?)_obj, null) : new(null, (string?)_obj);

    public CssScrollbarColor AsScrollbarColor() => Tag == TagScrollbarAuto ? CssScrollbarColor.Auto : (CssScrollbarColor)_obj!;

    public CssGridLine AsGridLine() => Tag == TagGridLine
        ? new((CssGridLineKind)B0, _i0, (string?)_obj) : (CssGridLine)_obj!;

    public CssSvgPaint AsSvgPaint() => Tag == TagSvgPaint
        ? new((CssSvgPaintKind)B0, CssColor.FromRaw(_obj as CssDeferredColor, new Color(_v.X, _v.Y, _v.Z, _v.W)), _obj as string)
        : (CssSvgPaint)_obj!;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T AsStructFallback<T>() where T : struct => (T)_obj!;

    public bool TryGetValue(out float value) { if (Tag == TagFloat) { value = _v.X; return true; } value = 0; return false; }
    public bool TryGetValue(out int value) { if (Tag == TagInt) { value = _i0; return true; } value = 0; return false; }
    public bool TryGetValue(out CssColor value) { if (Tag == TagColor) { value = AsColor(); return true; } value = default; return false; }
    public bool TryGetValue(out SizeValue value) { if (Tag == TagSize) { value = AsSize(); return true; } value = default; return false; }
    public bool TryGetValue(out LengthPercentage value) { if (Tag == TagLengthPercentage) { value = AsLengthPercentage(); return true; } value = default; return false; }
    public bool TryGetValue(out LineHeight value) { if (Tag == TagLineHeight) { value = AsLineHeight(); return true; } value = default; return false; }
    public bool TryGetValue(out IntegerOrAuto value) { if (Tag == TagIntegerOrAuto) { value = AsIntegerOrAuto(); return true; } value = default; return false; }
    public bool TryGetValue(out AspectRatioValue value) { if (Tag == TagAspectRatio) { value = AsAspectRatio(); return true; } value = default; return false; }
    public bool TryGetValue(out CornerRadius value)
    {
        if (Tag == TagCornerRadius) { value = AsCornerRadius(); return true; }
        if (Tag == TagObject && _obj is CornerRadius cr) { value = cr; return true; }
        value = default;
        return false;
    }
    public bool TryGetValue(out PositionValue value)
    {
        if (Tag == TagPosition) { value = AsPosition(); return true; }
        if (Tag == TagObject && _obj is PositionValue pv) { value = pv; return true; }
        value = default;
        return false;
    }
    public bool TryGetValue(out CssTranslate value)
    {
        if (Tag == TagTranslate) { value = AsTranslate(); return true; }
        if (Tag == TagObject && _obj is CssTranslate tr) { value = tr; return true; }
        value = default;
        return false;
    }
    public bool TryGetValue(out CssRotate value) { if (Tag == TagRotate) { value = AsRotate(); return true; } value = default; return false; }
    public bool TryGetValue(out CssScale value) { if (Tag == TagScale) { value = AsScale(); return true; } value = default; return false; }
    public bool TryGetValue(out CssTransformOrigin value)
    {
        if (Tag == TagTransformOrigin) { value = AsTransformOrigin(); return true; }
        if (Tag == TagObject && _obj is CssTransformOrigin to) { value = to; return true; }
        value = default;
        return false;
    }
    public bool TryGetValue(out CssVerticalAlign value) { if (Tag == TagVerticalAlign) { value = AsVerticalAlign(); return true; } value = default; return false; }
    public bool TryGetValue(out CssTextIndent value) { if (Tag == TagTextIndent) { value = AsTextIndent(); return true; } value = default; return false; }
    public bool TryGetValue(out CssTabSize value) { if (Tag == TagTabSize) { value = AsTabSize(); return true; } value = default; return false; }
    public bool TryGetValue(out CssDecorationThickness value) { if (Tag == TagDecorationThickness) { value = AsDecorationThickness(); return true; } value = default; return false; }
    public bool TryGetValue(out CssBorderSpacing value) { if (Tag == TagBorderSpacing) { value = AsBorderSpacing(); return true; } value = default; return false; }
    public bool TryGetValue(out CssAutoColor value) { if (Tag == TagAutoColor) { value = AsAutoColor(); return true; } value = default; return false; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetEnum<TEnum>(out TEnum value) where TEnum : struct, Enum
    {
        if (Tag == TagEnum && ReferenceEquals(_obj, EnumBoxer<TEnum>.Box))
        {
            value = IntToEnum<TEnum>(_i0);
            return true;
        }
        if (Tag == TagObject && _obj is TEnum e)
        {
            value = e;
            return true;
        }
        value = default;
        return false;
    }

    public bool Equals(AnimatedValue other)
    {
        byte tag = Tag;
        if (tag != other.Tag) return false;
        return tag switch
        {
            TagEmpty => true,
            TagFloat => _v.X.Equals(other._v.X),
            TagInt => _i0 == other._i0,
            TagEnum => _i0 == other._i0 && ReferenceEquals(_obj, other._obj),
            TagColor => AsColor().Equals(other.AsColor()),
            TagSize => AsSize().Equals(other.AsSize()),
            TagLengthPercentage => AsLengthPercentage().Equals(other.AsLengthPercentage()),
            TagLineHeight => B0 == other.B0 && _v.X.Equals(other._v.X),
            TagIntegerOrAuto => B0 == other.B0 && _i0 == other._i0,
            TagAspectRatio => AsAspectRatio().Equals(other.AsAspectRatio()),
            TagCornerRadius => AsCornerRadius().Equals(other.AsCornerRadius()),
            TagPosition => AsPosition().Equals(other.AsPosition()),
            TagTranslate => AsTranslate().Equals(other.AsTranslate()),
            TagRotate => AsRotate().Equals(other.AsRotate()),
            TagScale => AsScale().Equals(other.AsScale()),
            TagTransformOrigin => AsTransformOrigin().Equals(other.AsTransformOrigin()),
            TagVerticalAlign => AsVerticalAlign().Equals(other.AsVerticalAlign()),
            TagTextIndent => AsTextIndent().Equals(other.AsTextIndent()),
            TagTabSize => AsTabSize().Equals(other.AsTabSize()),
            TagDecorationThickness => AsDecorationThickness().Equals(other.AsDecorationThickness()),
            TagBorderSpacing => AsBorderSpacing().Equals(other.AsBorderSpacing()),
            TagAutoColor => AsAutoColor().Equals(other.AsAutoColor()),
            TagScrollSnapType or TagScrollSnapAlign or TagBorderImageRepeat => _meta == other._meta,
            TagBorderImageSlice => AsBorderImageSlice().Equals(other.AsBorderImageSlice()),
            TagListStyleType => AsListStyleType().Equals(other.AsListStyleType()),
            TagScrollbarAuto => true,
            TagGridLine => AsGridLine().Equals(other.AsGridLine()),
            TagSvgPaint => AsSvgPaint().Equals(other.AsSvgPaint()),
            _ => Equals(_obj, other._obj),
        };
    }

    public override bool Equals(object? obj) => obj is AnimatedValue v && Equals(v);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int EnumToInt<TEnum>(TEnum value) where TEnum : struct, Enum
    {
        if (Unsafe.SizeOf<TEnum>() == 1) return Unsafe.As<TEnum, byte>(ref value);
        if (Unsafe.SizeOf<TEnum>() == 2) return Unsafe.As<TEnum, short>(ref value);
        return Unsafe.As<TEnum, int>(ref value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static TEnum IntToEnum<TEnum>(int value) where TEnum : struct, Enum
    {
        if (Unsafe.SizeOf<TEnum>() == 1)
        {
            byte b = (byte)value;
            return Unsafe.As<byte, TEnum>(ref b);
        }
        if (Unsafe.SizeOf<TEnum>() == 2)
        {
            short s = (short)value;
            return Unsafe.As<short, TEnum>(ref s);
        }
        return Unsafe.As<int, TEnum>(ref value);
    }
}
