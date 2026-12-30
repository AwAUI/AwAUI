using System;
using System.Collections.Generic;

namespace AwAUI.LanguageServer;

public readonly record struct LspPosition(int Line, int Character);

public readonly record struct LspRange(LspPosition Start, LspPosition End);

public readonly record struct LspLocation(string Uri, LspRange Range);

public readonly record struct LspTextEdit(LspRange Range, string NewText);

public sealed record LspWorkspaceEdit(IReadOnlyDictionary<string, IReadOnlyList<LspTextEdit>> Changes);

public sealed record LspDiagnostic(LspRange Range, int Severity, string Code, string Source, string Message);

public sealed record LspCompletionItem(
    string Label,
    int Kind,
    string Detail,
    string InsertText,
    int InsertTextFormat,
    string? Documentation = null,
    string? SortText = null,
    string? FilterText = null,
    LspTextEdit? TextEdit = null,
    IReadOnlyList<LspTextEdit>? AdditionalTextEdits = null);

public sealed record LspHover(string Contents, LspRange? Range = null);

public readonly record struct LspColor(double Red, double Green, double Blue, double Alpha);

public sealed record LspColorInformation(LspRange Range, LspColor Color);

public sealed record LspColorPresentation(string Label, LspTextEdit? TextEdit = null);

public sealed record LspCodeAction(
    string Title,
    string Kind,
    LspWorkspaceEdit? Edit = null,
    bool IsPreferred = false);

public sealed record LspDocumentSymbol(
    string Name,
    string Detail,
    int Kind,
    LspRange Range,
    LspRange SelectionRange,
    IReadOnlyList<LspDocumentSymbol>? Children = null);

public readonly record struct LspFoldingRange(int StartLine, int EndLine, string? Kind = null);

public sealed record LspLinkedEditingRanges(IReadOnlyList<LspRange> Ranges, string? WordPattern = null);

public sealed record LspPrepareRenameResult(LspRange Range, string Placeholder);

public readonly record struct LspTextChange(LspRange? Range, string Text);

public sealed record AwAuiFormatTextResult(bool Ok, bool Changed, string Formatted, string? Error = null);

public sealed record AwAuiNavigationResult(
    bool Found,
    string? Uri = null,
    LspRange? Range = null,
    string? Kind = null,
    bool IsGenerated = false,
    string? SourceUri = null,
    string? Label = null,
    string? Reason = null);

internal static class LspSymbolKind
{
    public const int File = 1;
    public const int Module = 2;
    public const int Namespace = 3;
    public const int Class = 5;
    public const int Method = 6;
    public const int Property = 7;
    public const int Field = 8;
    public const int Constructor = 9;
    public const int Enum = 10;
    public const int Interface = 11;
    public const int Function = 12;
    public const int Variable = 13;
    public const int Constant = 14;
    public const int String = 15;
    public const int Struct = 23;
    public const int Event = 24;
}

internal static class LspCompletionKind
{
    public const int Text = 1;
    public const int Method = 2;
    public const int Function = 3;
    public const int Constructor = 4;
    public const int Field = 5;
    public const int Variable = 6;
    public const int Class = 7;
    public const int Interface = 8;
    public const int Module = 9;
    public const int Property = 10;
    public const int Unit = 11;
    public const int Value = 12;
    public const int Enum = 13;
    public const int Keyword = 14;
    public const int Snippet = 15;
    public const int Color = 16;
    public const int File = 17;
    public const int Reference = 18;
    public const int EnumMember = 20;
    public const int Constant = 21;
    public const int Struct = 22;
    public const int Event = 23;
    public const int TypeParameter = 25;
}
