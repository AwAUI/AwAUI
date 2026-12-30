using System;
using System.Collections.Generic;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.CodeGen;

namespace AwAUI.LanguageServer.Workspace;

/// <summary>
/// Bidirectional offset/span mapper between a <c>.awaui</c> source buffer and its
/// generated C# projection document, backed by <see cref="MarkupCompilation.SourceMappings"/>.
/// </summary>
public sealed class SourceMapper
{
    readonly SourceText _awauiSource;
    readonly SourceText _generatedSource;
    readonly IReadOnlyList<SourceMapping> _mappings;

    public SourceMapper(SourceText awauiSource, string generatedCode, IReadOnlyList<SourceMapping> mappings)
    {
        _awauiSource = awauiSource;
        _generatedSource = new SourceText(generatedCode ?? string.Empty);
        _mappings = mappings ?? Array.Empty<SourceMapping>();
    }

    public SourceText AwauiSource => _awauiSource;
    public SourceText GeneratedSource => _generatedSource;
    public IReadOnlyList<SourceMapping> Mappings => _mappings;

    /// <summary>
    /// Maps a UTF-16 offset in <c>.awaui</c> to the corresponding offset in generated C#.
    /// Chooses the narrowest enclosing mapping first (including end-exclusive boundary for mid-typing).
    /// </summary>
    public bool TryAwauiToGenerated(int awauiOffset, out int generatedOffset, out SourceMapping mapping)
    {
        int bestIndex = -1;
        int bestLength = int.MaxValue;

        for (int i = 0; i < _mappings.Count; i++)
        {
            SourceMapping m = _mappings[i];
            if (awauiOffset >= m.AwauiSpan.Start && awauiOffset <= m.AwauiSpan.End)
            {
                int len = m.AwauiSpan.Length;
                if (len < bestLength || (len == bestLength && IsPreferred(m.Kind, _mappings[bestIndex].Kind)))
                {
                    bestIndex = i;
                    bestLength = len;
                }
            }
        }

        if (bestIndex < 0)
        {
            generatedOffset = -1;
            mapping = default;
            return false;
        }

        mapping = _mappings[bestIndex];
        int delta = awauiOffset - mapping.AwauiSpan.Start;
        int genPos = mapping.GeneratedSpan.Start + Math.Min(delta, mapping.GeneratedSpan.Length);
        generatedOffset = Math.Clamp(genPos, 0, _generatedSource.Length);
        return true;
    }

    /// <summary>
    /// Maps a UTF-16 span in generated C# back to the corresponding span in <c>.awaui</c>.
    /// </summary>
    public bool TryGeneratedToAwaui(TextSpan generatedSpan, out TextSpan awauiSpan, out SourceMapping mapping)
    {
        int bestIndex = -1;
        int bestLength = int.MaxValue;

        for (int i = 0; i < _mappings.Count; i++)
        {
            SourceMapping m = _mappings[i];
            bool startsInside = generatedSpan.Length == 0
                ? (generatedSpan.Start >= m.GeneratedSpan.Start && generatedSpan.Start <= m.GeneratedSpan.End)
                : (generatedSpan.Start >= m.GeneratedSpan.Start && generatedSpan.Start < m.GeneratedSpan.End);
            if (startsInside)
            {
                // Prefer mappings that cover the whole span, then smallest length.
                bool coversEnd = generatedSpan.End <= m.GeneratedSpan.End;
                int len = m.GeneratedSpan.Length + (coversEnd ? 0 : 1_000_000);
                if (len < bestLength)
                {
                    bestIndex = i;
                    bestLength = len;
                }
            }
        }

        if (bestIndex < 0)
        {
            awauiSpan = default;
            mapping = default;
            return false;
        }

        mapping = _mappings[bestIndex];
        if (mapping.AwauiSpan.Length == mapping.GeneratedSpan.Length)
        {
            int relStart = Math.Clamp(generatedSpan.Start - mapping.GeneratedSpan.Start, 0, mapping.AwauiSpan.Length);
            int relEnd = Math.Clamp(generatedSpan.End - mapping.GeneratedSpan.Start, relStart, mapping.AwauiSpan.Length);
            awauiSpan = TextSpan.FromBounds(mapping.AwauiSpan.Start + relStart, mapping.AwauiSpan.Start + relEnd);
        }
        else
        {
            awauiSpan = mapping.AwauiSpan;
        }
        return true;
    }

    /// <summary>
    /// Context-preserving forward mapping for view-toggle navigation (<c>.awaui</c> -&gt; generated C#).
    /// Tries exact containment first, then the nearest mapping on the same source line, then the
    /// closest mapping in the document.
    /// </summary>
    public bool TryMapAwauiToGeneratedNearest(int awauiOffset, out int generatedOffset, out SourceMapping mapping)
    {
        if (TryAwauiToGenerated(awauiOffset, out generatedOffset, out mapping))
            return true;

        if (_mappings.Count == 0)
        {
            generatedOffset = 0;
            mapping = default;
            return false;
        }

        int clamped = Math.Clamp(awauiOffset, 0, _awauiSource.Length);
        int targetLine = _awauiSource.GetLinePosition(clamped).Line;

        int bestSameLine = -1;
        int bestSameLineDist = int.MaxValue;
        int bestAny = -1;
        long bestAnyScore = long.MaxValue;

        for (int i = 0; i < _mappings.Count; i++)
        {
            SourceMapping m = _mappings[i];
            int dist = DistanceToSpan(clamped, m.AwauiSpan);
            int startLine = _awauiSource.GetLinePosition(Math.Clamp(m.AwauiSpan.Start, 0, _awauiSource.Length)).Line;
            int endLine = _awauiSource.GetLinePosition(Math.Clamp(m.AwauiSpan.End, 0, _awauiSource.Length)).Line;

            if (targetLine >= startLine && targetLine <= endLine)
            {
                if (dist < bestSameLineDist
                    || (dist == bestSameLineDist && bestSameLine >= 0 && IsPreferred(m.Kind, _mappings[bestSameLine].Kind)))
                {
                    bestSameLine = i;
                    bestSameLineDist = dist;
                }
            }

            int lineDist = targetLine < startLine
                ? startLine - targetLine
                : targetLine > endLine ? targetLine - endLine : 0;
            // Slightly prefer preceding mappings at equal line distance (caret inside an element/block body)
            long score = (long)lineDist * 1_000_000L + dist * 2L + (m.AwauiSpan.Start > clamped ? 1L : 0L);
            if (score < bestAnyScore)
            {
                bestAnyScore = score;
                bestAny = i;
            }
        }

        int chosen = bestSameLine >= 0 ? bestSameLine : bestAny;
        if (chosen < 0)
        {
            generatedOffset = 0;
            mapping = default;
            return false;
        }

        mapping = _mappings[chosen];
        generatedOffset = Math.Clamp(mapping.GeneratedSpan.Start, 0, _generatedSource.Length);
        return true;
    }

    /// <summary>
    /// Context-preserving reverse mapping for view-toggle navigation (generated C# -&gt; <c>.awaui</c>).
    /// Tries exact containment first, then the nearest mapping on the same generated line, then the
    /// closest mapping in the generated file.
    /// </summary>
    public bool TryMapGeneratedToAwauiNearest(int generatedOffset, out TextSpan awauiSpan, out SourceMapping mapping)
    {
        int clamped = Math.Clamp(generatedOffset, 0, _generatedSource.Length);
        if (TryGeneratedToAwaui(new TextSpan(clamped, 0), out awauiSpan, out mapping))
            return true;

        if (_mappings.Count == 0)
        {
            awauiSpan = default;
            mapping = default;
            return false;
        }

        int targetLine = _generatedSource.GetLinePosition(clamped).Line;

        int bestSameLine = -1;
        int bestSameLineDist = int.MaxValue;
        int bestAny = -1;
        long bestAnyScore = long.MaxValue;

        for (int i = 0; i < _mappings.Count; i++)
        {
            SourceMapping m = _mappings[i];
            int dist = DistanceToSpan(clamped, m.GeneratedSpan);
            int startLine = _generatedSource.GetLinePosition(Math.Clamp(m.GeneratedSpan.Start, 0, _generatedSource.Length)).Line;
            int endLine = _generatedSource.GetLinePosition(Math.Clamp(m.GeneratedSpan.End, 0, _generatedSource.Length)).Line;

            if (targetLine >= startLine && targetLine <= endLine)
            {
                if (dist < bestSameLineDist
                    || (dist == bestSameLineDist && bestSameLine >= 0 && IsPreferred(m.Kind, _mappings[bestSameLine].Kind)))
                {
                    bestSameLine = i;
                    bestSameLineDist = dist;
                }
            }

            int lineDist = targetLine < startLine
                ? startLine - targetLine
                : targetLine > endLine ? targetLine - endLine : 0;
            long score = (long)lineDist * 1_000_000L + dist * 2L + (m.GeneratedSpan.Start > clamped ? 1L : 0L);
            if (score < bestAnyScore)
            {
                bestAnyScore = score;
                bestAny = i;
            }
        }

        int chosen = bestSameLine >= 0 ? bestSameLine : bestAny;
        if (chosen < 0)
        {
            awauiSpan = default;
            mapping = default;
            return false;
        }

        mapping = _mappings[chosen];
        awauiSpan = mapping.AwauiSpan;
        return true;
    }

    static int DistanceToSpan(int offset, TextSpan span)
    {
        if (offset < span.Start) return span.Start - offset;
        if (offset > span.End) return offset - span.End;
        return 0;
    }

    /// <summary>
    /// Applies a sequence of LSP incremental or full text changes to an existing document string.
    /// </summary>
    public static string ApplyChanges(string text, IReadOnlyList<LspTextChange> changes)
    {
        string current = text;
        foreach (LspTextChange change in changes)
        {
            if (change.Range is null)
            {
                current = change.Text;
                continue;
            }

            var src = new SourceText(current);
            int start = PositionToOffset(src, change.Range.Value.Start);
            int end = PositionToOffset(src, change.Range.Value.End);
            if (end < start) end = start;
            current = string.Concat(current.AsSpan(0, start), change.Text, current.AsSpan(end));
        }
        return current;
    }

    public static int PositionToOffset(SourceText source, LspPosition position)
    {
        if (source.Length == 0 || position.Line < 0)
            return 0;
        if (position.Line >= source.LineCount)
            return source.Length;

        int line = position.Line + 1;
        int lineStart = source.GetLineStart(line);
        int lineEnd = line < source.LineCount ? source.GetLineStart(line + 1) : source.Length;
        while (lineEnd > lineStart && (source[lineEnd - 1] == '\n' || source[lineEnd - 1] == '\r'))
            lineEnd--;
        int target = lineStart + Math.Max(0, position.Character);
        return Math.Clamp(target, lineStart, lineEnd);
    }

    public static LspPosition OffsetToPosition(SourceText source, int offset)
    {
        int clamped = Math.Clamp(offset, 0, source.Length);
        LinePosition pos = source.GetLinePosition(clamped);
        return new LspPosition(Math.Max(0, pos.Line - 1), Math.Max(0, pos.Column - 1));
    }

    public static LspRange SpanToRange(SourceText source, TextSpan span)
    {
        return new LspRange(OffsetToPosition(source, span.Start), OffsetToPosition(source, span.End));
    }

    static bool IsPreferred(SourceMappingKind candidate, SourceMappingKind current)
    {
        return Rank(candidate) > Rank(current);
    }

    static int Rank(SourceMappingKind kind) => kind switch
    {
        SourceMappingKind.Expression => 10,
        SourceMappingKind.AttributeValueExpression => 9,
        SourceMappingKind.CodeBlock => 8,
        SourceMappingKind.TypeArgument => 7,
        SourceMappingKind.AttributeName => 6,
        SourceMappingKind.AttributeParameter => 5,
        SourceMappingKind.ElementName => 4,
        SourceMappingKind.EndElementName => 3,
        SourceMappingKind.ControlFlowKeyword => 2,
        _ => 1,
    };
}
