using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

/// <summary>在组件值列表上前进的游标，自动跳过空白（只在需要感知空白处使用 <see cref="PeekRaw"/>）。</summary>
internal struct ValueReader
{
    readonly IReadOnlyList<CssComponentValue>? _list;
    readonly CssComponentValue? _single;
    readonly int _count;
    int _i;

    public ValueReader(IReadOnlyList<CssComponentValue> list)
    {
        _list = list;
        _single = null;
        _count = list.Count;
        _i = 0;
    }

    public ValueReader(CssComponentValue single)
    {
        _list = null;
        _single = single;
        _count = 1;
        _i = 0;
    }

    readonly CssComponentValue At(int index) => _list is not null ? _list[index] : _single!;

    /// <summary>当前位置，可保存后赋回以回溯。</summary>
    public int Position
    {
        readonly get => _i;
        set => _i = value;
    }

    // 函数和块各自是单个组件，只有顶层逗号分隔列表。简写各列共用一次计数。
    public readonly int CommaListLength()
    {
        int length = 1;
        for (int i = _i; i < _count; i++)
            if (At(i) is CssToken { Type: CssTokenType.Comma }) length++;
        return length;
    }

    public void SkipWhitespace()
    {
        while (_i < _count && At(_i) is CssToken { Type: CssTokenType.Whitespace }) _i++;
    }

    /// <summary>跳过空白后是否已到末尾。</summary>
    public bool AtEnd
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        get
        {
            SkipWhitespace();
            return _i >= _count;
        }
    }

    // 将可复用的扫描留在解析器之外；找到组件时直接返回，不再读第二次 IReadOnlyList。
    /// <summary>跳过空白后查看下一个组件值。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public CssComponentValue? Peek()
    {
        while (_i < _count)
        {
            var value = At(_i);
            if (value is not CssToken { Type: CssTokenType.Whitespace }) return value;
            _i++;
        }
        return null;
    }

    /// <summary>不跳过空白，查看当前位置的组件值。</summary>
    public readonly CssComponentValue? PeekRaw() => _i < _count ? At(_i) : null;

    /// <summary>跳过空白后取下一个组件值。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public CssComponentValue? Next()
    {
        while (_i < _count)
        {
            var value = At(_i++);
            if (value is not CssToken { Type: CssTokenType.Whitespace }) return value;
        }
        return null;
    }

    /// <summary>按绝对下标取组件值（不移动位置）。</summary>
    public readonly CssComponentValue? PeekAt(int index) => index < _count ? At(index) : null;

    /// <summary>不跳过空白，前进一个组件值。</summary>
    public void Advance() => _i++;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool TryComma()
    {
        if (Peek() is CssToken { Type: CssTokenType.Comma })
        {
            _i++;
            return true;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool TryDelim(char c)
    {
        if (Peek() is CssToken t && t.IsDelim(c))
        {
            _i++;
            return true;
        }
        return false;
    }

    /// <summary>下一个值是否为与 <paramref name="lower"/> 匹配（ASCII 大小写不敏感）的 ident，是则消费。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool TryIdent(string lower)
    {
        if (Peek() is CssToken t && t.IsIdent(lower))
        {
            _i++;
            return true;
        }
        return false;
    }

    /// <summary>下一个值若为 ident，返回其 ASCII 小写形式（不消费）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public string? PeekIdentLower()
        => Peek() is CssToken { Type: CssTokenType.Ident } t ? CssSerializer.ToAsciiLower(t.Value) : null;
}
