using System;
using System.Collections.Generic;
using AwAUI.UI;

namespace AwAUI.Router;

/// <summary>
/// 路由树编译后的扁平匹配项：保存完整绝对模板、从根到叶子的祖先链（含 Shell / StatefulShellBranch 信息）以及合并后的元数据和守卫。
/// </summary>
internal sealed class CompiledRoute
{
    public CompiledRoute(
        RoutePattern pattern,
        RouteNode leaf,
        IReadOnlyList<RouteNode> chain,
        IReadOnlyList<ShellBranchBinding> branchBindings,
        RouteMeta mergedMeta,
        IReadOnlyList<RouteGuardHandler> chainGuards,
        Func<RouteContext, Component>? loadingBuilder,
        RouteErrorComponentFactory? errorBuilder,
        int declarationOrder,
        bool isFallback = false)
    {
        Pattern = pattern;
        Leaf = leaf;
        Chain = chain;
        BranchBindings = branchBindings;
        MergedMeta = mergedMeta;
        ChainGuards = chainGuards;
        LoadingBuilder = loadingBuilder;
        ErrorBuilder = errorBuilder;
        DeclarationOrder = declarationOrder;
        IsFallback = isFallback;
    }

    public RoutePattern Pattern { get; }

    public RouteNode Leaf { get; }

    /// <summary>从外层布局到目标叶子的完整节点链。</summary>
    public IReadOnlyList<RouteNode> Chain { get; }

    /// <summary>匹配链经过的所有 <see cref="StatefulShellRoute"/> 与分支索引映射。</summary>
    public IReadOnlyList<ShellBranchBinding> BranchBindings { get; }

    public RouteMeta MergedMeta { get; }

    public IReadOnlyList<RouteGuardHandler> ChainGuards { get; }

    public Func<RouteContext, Component>? LoadingBuilder { get; }

    public RouteErrorComponentFactory? ErrorBuilder { get; }

    public int DeclarationOrder { get; }

    public bool IsFallback { get; }
}

internal readonly struct ShellBranchBinding
{
    public ShellBranchBinding(StatefulShellRoute shell, int branchIndex)
    {
        Shell = shell;
        BranchIndex = branchIndex;
    }

    public StatefulShellRoute Shell { get; }

    public int BranchIndex { get; }
}

/// <summary>
/// 基于 Segment Trie 的路由匹配器：按 <c>Static &gt; ConstrainedParam &gt; Param &gt; CatchAll</c> 优先级确定性匹配，
/// 并提供命名路由 O(1) 反向查找与作用域 404 兜底匹配。
/// </summary>
internal sealed class RouteMatcher
{
    sealed class TrieNode
    {
        public Dictionary<string, TrieNode>? Statics;
        public List<(RouteSegment Segment, TrieNode Child)>? ConstrainedParams;
        public List<(RouteSegment Segment, TrieNode Child)>? Params;
        public List<(RouteSegment Segment, CompiledRoute Route)>? CatchAlls;
        public CompiledRoute? Terminal;
    }

    readonly TrieNode _root = new();
    readonly Dictionary<string, CompiledRoute> _namedRoutes = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(string Prefix, CompiledRoute Fallback)> _fallbacks = new();
    readonly List<CompiledRoute> _allRoutes = new();

    public IReadOnlyList<CompiledRoute> AllRoutes => _allRoutes;

    public static RouteMatcher Compile(IReadOnlyList<RouteNode> roots, bool caseSensitive)
    {
        var matcher = new RouteMatcher(caseSensitive);
        int order = 0;
        matcher.WalkNodes(
            roots,
            prefix: "/",
            ancestors: new List<RouteNode>(),
            branches: new List<ShellBranchBinding>(),
            ref order);

        // 作用域兜底按前缀长度降序，优先命中最近的嵌套布局壳内的 404
        matcher._fallbacks.Sort((a, b) =>
        {
            int cmp = b.Prefix.Length.CompareTo(a.Prefix.Length);
            return cmp != 0 ? cmp : a.Fallback.DeclarationOrder.CompareTo(b.Fallback.DeclarationOrder);
        });
        return matcher;
    }

    readonly StringComparer _segmentComparer;

    RouteMatcher(bool caseSensitive)
    {
        _segmentComparer = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    }

    void WalkNodes(
        IReadOnlyList<RouteNode> nodes,
        string prefix,
        List<RouteNode> ancestors,
        List<ShellBranchBinding> branches,
        ref int order)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            switch (node)
            {
                case PageRoute page:
                {
                    string fullTemplate = page.Path.StartsWith("/", StringComparison.Ordinal)
                        ? RouteLocation.NormalizePath(page.Path)
                        : RouteLocation.CombinePaths(prefix, page.Path);

                    ancestors.Add(page);
                    if (page.SyncFactory is not null || page.AsyncFactory is not null || page.Redirect is not null)
                    {
                        var compiled = CreateCompiled(RoutePattern.Parse(fullTemplate), page, ancestors, branches, order++);
                        Register(compiled);
                    }
                    if (page.Children.Count > 0)
                        WalkNodes(page.Children, fullTemplate, ancestors, branches, ref order);
                    ancestors.RemoveAt(ancestors.Count - 1);
                    break;
                }
                case ShellRoute shell:
                {
                    string shellPrefix = string.IsNullOrWhiteSpace(shell.PathPrefix)
                        ? prefix
                        : (shell.PathPrefix!.StartsWith("/", StringComparison.Ordinal)
                            ? RouteLocation.NormalizePath(shell.PathPrefix)
                            : RouteLocation.CombinePaths(prefix, shell.PathPrefix));

                    ancestors.Add(shell);
                    WalkNodes(shell.Children, shellPrefix, ancestors, branches, ref order);
                    ancestors.RemoveAt(ancestors.Count - 1);
                    break;
                }
                case StatefulShellRoute statefulShell:
                {
                    string shellPrefix = string.IsNullOrWhiteSpace(statefulShell.PathPrefix)
                        ? prefix
                        : (statefulShell.PathPrefix!.StartsWith("/", StringComparison.Ordinal)
                            ? RouteLocation.NormalizePath(statefulShell.PathPrefix)
                            : RouteLocation.CombinePaths(prefix, statefulShell.PathPrefix));

                    ancestors.Add(statefulShell);
                    for (int b = 0; b < statefulShell.Branches.Count; b++)
                    {
                        branches.Add(new ShellBranchBinding(statefulShell, b));
                        WalkNodes(statefulShell.Branches[b].Routes, shellPrefix, ancestors, branches, ref order);
                        branches.RemoveAt(branches.Count - 1);
                    }
                    ancestors.RemoveAt(ancestors.Count - 1);
                    break;
                }
                case RedirectRoute redirect:
                {
                    string fullTemplate = redirect.FromPath.StartsWith("/", StringComparison.Ordinal)
                        ? RouteLocation.NormalizePath(redirect.FromPath)
                        : RouteLocation.CombinePaths(prefix, redirect.FromPath);
                    ancestors.Add(redirect);
                    var compiled = CreateCompiled(RoutePattern.Parse(fullTemplate), redirect, ancestors, branches, order++);
                    Register(compiled);
                    ancestors.RemoveAt(ancestors.Count - 1);
                    break;
                }
                case FallbackRoute fallback:
                {
                    ancestors.Add(fallback);
                    string fallbackTemplate = prefix == "/" ? "/*notFound" : RouteLocation.CombinePaths(prefix, "*notFound");
                    var compiled = CreateCompiled(RoutePattern.Parse(fallbackTemplate), fallback, ancestors, branches, order++, isFallback: true);
                    _fallbacks.Add((prefix, compiled));
                    ancestors.RemoveAt(ancestors.Count - 1);
                    break;
                }
            }
        }
    }

    static CompiledRoute CreateCompiled(
        RoutePattern pattern,
        RouteNode leaf,
        List<RouteNode> ancestors,
        List<ShellBranchBinding> branches,
        int order,
        bool isFallback = false)
    {
        var chain = ancestors.ToArray();
        var branchBindings = branches.Count == 0 ? Array.Empty<ShellBranchBinding>() : branches.ToArray();

        var metas = new RouteMeta?[chain.Length];
        var guards = new List<RouteGuardHandler>();
        Func<RouteContext, Component>? loadingBuilder = null;
        RouteErrorComponentFactory? errorBuilder = null;

        for (int i = 0; i < chain.Length; i++)
        {
            var n = chain[i];
            metas[i] = n.Meta;
            for (int g = 0; g < n.Guards.Count; g++)
                guards.Add(n.Guards[g]);
            if (n.LoadingBuilder is not null) loadingBuilder = n.LoadingBuilder;
            if (n.ErrorBuilder is not null) errorBuilder = n.ErrorBuilder;
        }

        return new CompiledRoute(
            pattern,
            leaf,
            chain,
            branchBindings,
            RouteMeta.Merge(metas),
            guards.Count == 0 ? Array.Empty<RouteGuardHandler>() : guards.ToArray(),
            loadingBuilder,
            errorBuilder,
            order,
            isFallback);
    }

    void Register(CompiledRoute compiled)
    {
        _allRoutes.Add(compiled);

        if (!string.IsNullOrEmpty(compiled.Leaf.Name))
        {
            if (_namedRoutes.ContainsKey(compiled.Leaf.Name!))
                throw new InvalidOperationException($"Duplicate route name '{compiled.Leaf.Name}'.");
            _namedRoutes.Add(compiled.Leaf.Name!, compiled);
        }

        var current = _root;
        var segs = compiled.Pattern.Segments;
        for (int i = 0; i < segs.Length; i++)
        {
            var seg = segs[i];
            switch (seg.Kind)
            {
                case RouteSegmentKind.Static:
                {
                    current.Statics ??= new Dictionary<string, TrieNode>(_segmentComparer);
                    if (!current.Statics.TryGetValue(seg.Text, out var next))
                    {
                        next = new TrieNode();
                        current.Statics.Add(seg.Text, next);
                    }
                    current = next;
                    break;
                }
                case RouteSegmentKind.ConstrainedParam:
                {
                    current.ConstrainedParams ??= new List<(RouteSegment, TrieNode)>();
                    TrieNode? next = null;
                    for (int k = 0; k < current.ConstrainedParams.Count; k++)
                    {
                        var existing = current.ConstrainedParams[k].Segment;
                        if (existing.Constraint == seg.Constraint && string.Equals(existing.Text, seg.Text, StringComparison.OrdinalIgnoreCase))
                        {
                            next = current.ConstrainedParams[k].Child;
                            break;
                        }
                    }
                    if (next is null)
                    {
                        next = new TrieNode();
                        current.ConstrainedParams.Add((seg, next));
                    }
                    current = next;
                    break;
                }
                case RouteSegmentKind.Param:
                {
                    current.Params ??= new List<(RouteSegment, TrieNode)>();
                    TrieNode? next = null;
                    for (int k = 0; k < current.Params.Count; k++)
                    {
                        if (string.Equals(current.Params[k].Segment.Text, seg.Text, StringComparison.OrdinalIgnoreCase))
                        {
                            next = current.Params[k].Child;
                            break;
                        }
                    }
                    if (next is null)
                    {
                        next = new TrieNode();
                        current.Params.Add((seg, next));
                    }
                    current = next;
                    break;
                }
                case RouteSegmentKind.CatchAll:
                {
                    current.CatchAlls ??= new List<(RouteSegment, CompiledRoute)>();
                    current.CatchAlls.Add((seg, compiled));
                    return;
                }
            }
        }

        current.Terminal ??= compiled;
    }

    public bool TryGetNamed(string name, out CompiledRoute route) =>
        _namedRoutes.TryGetValue(name, out route!);

    public bool TryMatch(RouteLocation location, out CompiledRoute? route, out RouteParams parameters)
    {
        string path = location.Path;
        string[] rawSegments = path == "/" ? Array.Empty<string>() : path.Substring(1).Split('/');
        var decoded = new string[rawSegments.Length];
        for (int i = 0; i < rawSegments.Length; i++)
            decoded[i] = Uri.UnescapeDataString(rawSegments[i]);

        var paramBag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (MatchRecursive(_root, decoded, 0, paramBag, out var matched))
        {
            route = matched;
            parameters = paramBag.Count == 0 ? RouteParams.Empty : new RouteParams(paramBag);
            return true;
        }

        // 查找作用域匹配的 404 兜底路由
        for (int i = 0; i < _fallbacks.Count; i++)
        {
            var (prefix, fallback) = _fallbacks[i];
            if (IsPathUnderPrefix(path, prefix))
            {
                string rest = prefix == "/"
                    ? path.TrimStart('/')
                    : (path.Length > prefix.Length ? path.Substring(prefix.Length).TrimStart('/') : "");
                route = fallback;
                parameters = new RouteParams(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["notFound"] = Uri.UnescapeDataString(rest),
                });
                return true;
            }
        }

        route = null;
        parameters = RouteParams.Empty;
        return false;
    }

    bool IsPathUnderPrefix(string path, string prefix)
    {
        if (prefix == "/") return true;
        if (_segmentComparer.Equals(path, prefix)) return true;
        if (path.Length > prefix.Length && path[prefix.Length] == '/')
            return _segmentComparer.Equals(path.Substring(0, prefix.Length), prefix);
        return false;
    }

    static bool MatchRecursive(
        TrieNode node,
        string[] segments,
        int index,
        Dictionary<string, string> captured,
        out CompiledRoute? matched)
    {
        if (index == segments.Length)
        {
            if (node.Terminal is not null)
            {
                matched = node.Terminal;
                return true;
            }
            if (node.CatchAlls is { Count: > 0 })
            {
                var (seg, route) = node.CatchAlls[0];
                captured[seg.Text] = "";
                matched = route;
                return true;
            }
            matched = null;
            return false;
        }

        string currentSeg = segments[index];

        // 1. 静态段最高优先级
        if (node.Statics is not null && node.Statics.TryGetValue(currentSeg, out var staticChild))
        {
            if (MatchRecursive(staticChild, segments, index + 1, captured, out matched))
                return true;
        }

        // 2. 带约束动态段
        if (node.ConstrainedParams is not null)
        {
            for (int i = 0; i < node.ConstrainedParams.Count; i++)
            {
                var (seg, child) = node.ConstrainedParams[i];
                if (!seg.MatchesConstraint(currentSeg.AsSpan())) continue;
                bool had = captured.TryGetValue(seg.Text, out var prev);
                captured[seg.Text] = currentSeg;
                if (MatchRecursive(child, segments, index + 1, captured, out matched))
                    return true;
                if (had) captured[seg.Text] = prev!;
                else captured.Remove(seg.Text);
            }
        }

        // 3. 普通动态段
        if (node.Params is not null)
        {
            for (int i = 0; i < node.Params.Count; i++)
            {
                var (seg, child) = node.Params[i];
                bool had = captured.TryGetValue(seg.Text, out var prev);
                captured[seg.Text] = currentSeg;
                if (MatchRecursive(child, segments, index + 1, captured, out matched))
                    return true;
                if (had) captured[seg.Text] = prev!;
                else captured.Remove(seg.Text);
            }
        }

        // 4. 通配捕获（最低优先级）
        if (node.CatchAlls is { Count: > 0 })
        {
            var (seg, route) = node.CatchAlls[0];
            captured[seg.Text] = string.Join("/", segments, index, segments.Length - index);
            matched = route;
            return true;
        }

        matched = null;
        return false;
    }
}
