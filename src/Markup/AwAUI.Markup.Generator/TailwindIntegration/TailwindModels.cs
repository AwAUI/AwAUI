using System;
using System.Collections.Generic;

namespace AwAUI.Markup.Generator.TailwindIntegration;

/// <summary>Tailwind 接入的项目级设置（MSBuild 属性，见 buildTransitive/AwAUI.Markup.props）。</summary>
/// <param name="AssemblyName">程序集名（写进来源名，区分不同程序集中同名的入口样式表）。</param>
/// <param name="ProjectDir">项目目录（规范化，不以 <c>/</c> 结尾）；未知时为 null。</param>
/// <param name="Runtime"><c>AwAUITailwindRuntime</c>：额外生成运行时补全所需的入口 CSS 与 <c>CreateRuntime()</c>。默认 false。</param>
internal sealed record TailwindSettings(
    string AssemblyName,
    string RootNamespace,
    string? ProjectDir,
    string ThemeRoot,
    bool Register,
    bool AutoSource,
    bool Minify,
    bool OriginalPreflight,
    bool Runtime);

/// <summary>带 Tailwind 角色的附加文件（入口样式表、被导入的样式表、额外扫描源；其他 <c>.css</c> 附加文件的角色为空串）。</summary>
/// <param name="ClassName">入口样式表的 <c>ClassName</c> 元数据。</param>
internal sealed record TailwindFile(string Path, string Role, string? ClassName, string Text)
{
    public const string Stylesheet = "Stylesheet";
    public const string Import = "Import";
    public const string Source = "Source";

    public string NormalizedPath { get; } = SourcePaths.Normalize(Path);
}

/// <summary>生成阶段需要的编译信息（由 Roslyn 编译推出，按值缓存）。</summary>
/// <param name="HasAppStyleSheets">编译引用了 AwAUI.UI（有 <c>AwAUI.UI.AppStyleSheets</c>）。</param>
/// <param name="ModuleInitializerAvailable"><c>System.Runtime.CompilerServices.ModuleInitializerAttribute</c> 可用（否则需要生成内部的同名特性）。</param>
/// <param name="LanguageSupportsModuleInitializer">C# 9 及以上。</param>
internal sealed record TailwindCompilationInfo(
    bool HasAppStyleSheets,
    bool SupportsGeneratedStyleUpdates,
    bool ModuleInitializerAvailable,
    bool LanguageSupportsModuleInitializer,
    bool CompressGeneratedCss = false);

/// <summary>一个入口样式表及其编译所需的全部输入（导入池、设置、生成的类名）。</summary>
/// <param name="Pool">可被 <c>@import</c> 的样式表（全部入口、导入项与 <c>.css</c> 附加文件）。</param>
/// <param name="RelativePath">相对项目目录的路径（<c>/</c> 分隔），用于来源名与提示名。</param>
internal sealed record TailwindEntry(
    TailwindFile File,
    EquatableArray<TailwindFile> Pool,
    TailwindSettings Settings,
    string ClassName,
    string RelativePath)
{
    public string Directory => SourcePaths.DirectoryOf(File.Path);
}

/// <summary><c>@source</c> 声明（模式已接到所在样式表的目录上并规范化）。</summary>
internal sealed record SourcePattern(string Pattern, bool Negated);

/// <summary>解析过的入口：扫描范围（<c>@source</c>、自动检测的根）或入口本身的错误。</summary>
/// <param name="AutoRoot">自动检测的根目录（规范化）：<c>*.awaui</c> 与 C# 文件在其下时扫描；空串表示不限目录；null 表示关闭自动检测（<c>source(none)</c> 或 AwAUITailwindAutoSource=false）。</param>
/// <param name="Error">入口样式表的错误（AW5001）；没有时为 null。</param>
/// <param name="Validator">用于验证候选和生成独立快照的编译器（不累积候选；解析缓存按入口复用）。不参与相等比较：它由 <see cref="Entry"/> 决定。</param>
internal sealed record ParsedEntry(
    TailwindEntry Entry,
    EquatableArray<SourcePattern> Sources,
    string? AutoRoot,
    string? Error,
    AwAUI.Tailwind.TailwindCompiler? Validator)
{
    public bool Equals(ParsedEntry? other) =>
        other is not null && Entry.Equals(other.Entry) && Sources.Equals(other.Sources) && AutoRoot == other.AutoRoot && Error == other.Error;

    public override int GetHashCode() => Entry.GetHashCode();
}

/// <summary>扫描到的文件种类。</summary>
internal enum ScanKind
{
    Markup,
    CSharp,
    Explicit,
}

/// <summary><c>class="..."</c> 属性中的一个字面量类名及其位置（AW5002 用；行列从 0 开始）。</summary>
internal readonly record struct ClassToken(
    string Value,
    int Start,
    int Length,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn);

/// <summary>一个文件的扫描结果：候选类名（排序、去重）与（仅 <c>.awaui</c>）class 属性中的字面量类名。</summary>
/// <param name="GlobalClasses">（仅 <c>.awaui</c>）<c>&lt;style global&gt;</c> 中以类选择器出现的名字（排序、去重）：它们在所有组件中生效，AW5002 不报告。</param>
internal sealed record FileScan(
    string Path,
    ScanKind Kind,
    EquatableArray<string> Candidates,
    EquatableArray<ClassToken> ClassTokens,
    EquatableArray<string> GlobalClasses)
{
    public string NormalizedPath { get; } = SourcePaths.Normalize(Path);
}

/// <summary>
/// 一个入口在扫描范围内的有效候选（排序、去重）与无法生成样式的 class 字面量。只含字符串：改动文本、位置或加入无效的词都不会让
/// <see cref="Candidates"/> 变化，编译步骤因此命中缓存。
/// </summary>
/// <param name="InvalidClassTokens">像工具类、但无法生成样式的 class 字面量（AW5002）。</param>
/// <param name="ScopedMarkupPaths">在本入口扫描范围内、有 class 字面量的 <c>.awaui</c> 文件路径（按序数排序）：AW5002 只报告在范围内的文件。</param>
internal sealed record EntryCandidates(
    ParsedEntry Parsed,
    EquatableArray<string> Candidates,
    EquatableArray<string> InvalidClassTokens,
    EquatableArray<string> ScopedMarkupPaths);

/// <summary>编译步骤的输入：入口与有效候选（不含诊断用的数据）。</summary>
internal sealed record EntryBuildInput(ParsedEntry Parsed, EquatableArray<string> Candidates);

/// <summary>一个入口的编译结果：CSS 与生成样式的候选，或错误。</summary>
/// <param name="Css">生成的样式表；入口有错误时为 null。</param>
internal sealed record EntryResult(TailwindEntry Entry, string? Css, EquatableArray<string> Candidates, string? Error);

/// <summary>一条 AW5002 诊断。</summary>
/// <param name="Stylesheets">入口样式表的相对路径（逗号分隔，写进消息）。</param>
internal sealed record ClassDiagnostic(string Path, ClassToken Token, string Stylesheets);

/// <summary>按序数排序并去重。</summary>
internal static class SortedStrings
{
    public static EquatableArray<string> Of(IEnumerable<string> items)
    {
        var set = items as HashSet<string>;
        if (set == null || !Equals(set.Comparer, StringComparer.Ordinal))
            set = new HashSet<string>(items, StringComparer.Ordinal);
        if (set.Count == 0) return EquatableArray<string>.Empty;
        var arr = new string[set.Count];
        set.CopyTo(arr);
        Array.Sort(arr, StringComparer.Ordinal);
        return new EquatableArray<string>(arr);
    }
}
