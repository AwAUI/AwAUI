using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace AwAUI.Tailwind.Internal;

internal readonly struct WalkContinue;
internal readonly struct WalkSkip;
internal readonly struct WalkStop;
internal readonly record struct WalkReplace<T>(List<T> Nodes);
internal readonly record struct WalkReplaceSkip<T>(List<T> Nodes);
internal readonly record struct WalkReplaceStop<T>(List<T> Nodes);

/// <summary>遍历回调的返回值（零装箱自定义 C# 15 Union，彻底替代旧 <c>WalkKind</c> 枚举）。</summary>
[Union]
internal readonly struct WalkAction<T>
{
    const byte TagContinue = 0;
    const byte TagSkip = 1;
    const byte TagStop = 2;
    const byte TagReplace = 3;
    const byte TagReplaceSkip = 4;
    const byte TagReplaceStop = 5;

    readonly byte _tag;
    readonly List<T>? _nodes;

    public WalkAction(WalkContinue _) { _tag = TagContinue; _nodes = null; }
    public WalkAction(WalkSkip _) { _tag = TagSkip; _nodes = null; }
    public WalkAction(WalkStop _) { _tag = TagStop; _nodes = null; }
    public WalkAction(WalkReplace<T> r) { _tag = TagReplace; _nodes = r.Nodes; }
    public WalkAction(WalkReplaceSkip<T> r) { _tag = TagReplaceSkip; _nodes = r.Nodes; }
    public WalkAction(WalkReplaceStop<T> r) { _tag = TagReplaceStop; _nodes = r.Nodes; }

    public bool HasValue => true;

    public object? Value => _tag switch
    {
        TagContinue => default(WalkContinue),
        TagSkip => default(WalkSkip),
        TagStop => default(WalkStop),
        TagReplace => new WalkReplace<T>(_nodes!),
        TagReplaceSkip => new WalkReplaceSkip<T>(_nodes!),
        TagReplaceStop => new WalkReplaceStop<T>(_nodes!),
        _ => null,
    };

    public bool TryGetValue(out WalkContinue value) { value = default; return _tag == TagContinue; }
    public bool TryGetValue(out WalkSkip value) { value = default; return _tag == TagSkip; }
    public bool TryGetValue(out WalkStop value) { value = default; return _tag == TagStop; }

    public bool TryGetValue(out WalkReplace<T> value)
    {
        if (_tag == TagReplace) { value = new WalkReplace<T>(_nodes!); return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out WalkReplaceSkip<T> value)
    {
        if (_tag == TagReplaceSkip) { value = new WalkReplaceSkip<T>(_nodes!); return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out WalkReplaceStop<T> value)
    {
        if (_tag == TagReplaceStop) { value = new WalkReplaceStop<T>(_nodes!); return true; }
        value = default;
        return false;
    }

    public static WalkAction<T> Continue => default;
    public static WalkAction<T> Skip => new(default(WalkSkip));
    public static WalkAction<T> Stop => new(default(WalkStop));
    public static WalkAction<T> Replace(List<T> nodes) => new(new WalkReplace<T>(nodes));
    public static WalkAction<T> Replace(T node) => new(new WalkReplace<T>([node]));
    public static WalkAction<T> ReplaceSkip(List<T> nodes) => new(new WalkReplaceSkip<T>(nodes));
    public static WalkAction<T> ReplaceSkip(T node) => new(new WalkReplaceSkip<T>([node]));
    public static WalkAction<T> ReplaceStop(List<T> nodes) => new(new WalkReplaceStop<T>(nodes));
    public static WalkAction<T> ReplaceStop(T node) => new(new WalkReplaceStop<T>([node]));
}

/// <summary>遍历上下文：父节点、兄弟列表、下标、深度与路径。</summary>
internal sealed class WalkContext<T> where T : class
{
    internal Frame? Top;

    public T? Parent { get; internal set; }
    public List<T> Siblings { get; internal set; } = null!;
    public int Index { get; internal set; }
    public int Depth { get; internal set; }

    /// <summary>从根到父节点的路径（不含当前节点）。</summary>
    public List<T> Path()
    {
        var list = new List<T>();
        for (Frame? f = Top; f != null; f = f.Prev)
        {
            if (f.Parent != null) list.Add(f.Parent);
        }
        list.Reverse();
        return list;
    }

    internal sealed class Frame
    {
        public List<T> List = null!;
        public int Index;
        public T? Parent;
        public Frame? Prev;
    }
}

/// <summary>
/// 非递归的树遍历（移植自 Tailwind 的 <c>walk</c>）。显式栈避免深树导致的栈溢出；
/// 回调可返回替换 / 跳过 / 停止。
/// </summary>
internal static class Walker
{
    public static void Walk<T>(List<T> root, Func<T, List<T>?> children, Func<T, WalkContext<T>, WalkAction<T>> enter, Func<T, WalkContext<T>, WalkAction<T>>? exit = null)
        where T : class
    {
        var ctx = new WalkContext<T>();
        var top = new WalkContext<T>.Frame { List = root, Index = 0, Parent = null, Prev = null };
        ctx.Top = top;
        while (top != null)
        {
            ctx.Top = top;
            var list = top.List;
            int p = top.Index;
            if (p >= list.Count)
            {
                top = top.Prev;
                ctx.Depth -= 1;
                continue;
            }
            ctx.Parent = top.Parent;
            ctx.Siblings = list;
            if (p >= 0)
            {
                ctx.Index = p;
                T node = list[p];
                switch (enter(node, ctx))
                {
                    case WalkContinue:
                    {
                        var kids = children(node);
                        top.Index = ~p;
                        if (kids != null && kids.Count > 0)
                        {
                            ctx.Depth += 1;
                            top = new WalkContext<T>.Frame { List = kids, Index = 0, Parent = node, Prev = top };
                        }
                        continue;
                    }
                    case WalkStop:
                        return;
                    case WalkSkip:
                        top.Index = ~p;
                        continue;
                    case WalkReplace<T> r:
                        list.RemoveAt(p);
                        list.InsertRange(p, r.Nodes);
                        continue;
                    case WalkReplaceStop<T> rs:
                        list.RemoveAt(p);
                        list.InsertRange(p, rs.Nodes);
                        return;
                    case WalkReplaceSkip<T> rk:
                        list.RemoveAt(p);
                        list.InsertRange(p, rk.Nodes);
                        top.Index += rk.Nodes.Count;
                        continue;
                }
            }
            int c = ~p;
            ctx.Index = c;
            if (exit == null)
            {
                top.Index = c + 1;
                continue;
            }
            T exiting = list[c];
            switch (exit(exiting, ctx))
            {
                case WalkContinue or WalkSkip:
                    top.Index = c + 1;
                    continue;
                case WalkStop:
                    return;
                case WalkReplace<T> r:
                    list.RemoveAt(c);
                    list.InsertRange(c, r.Nodes);
                    top.Index = c + r.Nodes.Count;
                    continue;
                case WalkReplaceSkip<T> rk:
                    list.RemoveAt(c);
                    list.InsertRange(c, rk.Nodes);
                    top.Index = c + rk.Nodes.Count;
                    continue;
                case WalkReplaceStop<T> rs:
                    list.RemoveAt(c);
                    list.InsertRange(c, rs.Nodes);
                    return;
            }
        }
    }
}
