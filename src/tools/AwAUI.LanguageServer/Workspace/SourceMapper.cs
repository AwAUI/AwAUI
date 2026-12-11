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
