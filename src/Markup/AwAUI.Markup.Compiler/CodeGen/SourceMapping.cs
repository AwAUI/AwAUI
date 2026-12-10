namespace AwAUI.Markup.Compiler.CodeGen;

/// <summary>生成代码中一段区间对应的源构造种类。</summary>
public enum SourceMappingKind
{
    /// <summary>开始标签的元素 / 组件名。</summary>
    ElementName,

    /// <summary>结束标签的元素 / 组件名。</summary>
    EndElementName,

    /// <summary>属性名（含指令属性的 <c>@</c>）。</summary>
    AttributeName,

    /// <summary>指令属性冒号后的参数，如 <c>@bind:event</c> 中的 <c>event</c>。</summary>
    AttributeParameter,

    /// <summary>属性值中的表达式片段。</summary>
    AttributeValueExpression,

    /// <summary>标记中的文本。</summary>
    Text,

    /// <summary>标记中的表达式（含控制流条件、循环头、switch 标签）。</summary>
    Expression,

    /// <summary>控制流关键字：<c>@if</c> / <c>else</c> / <c>@foreach</c> / <c>@switch</c> 等。</summary>
    ControlFlowKeyword,

    /// <summary><c>@code</c> 与代码体中的原始 C#。</summary>
    CodeBlock,

    /// <summary>泛型组件标签的类型实参。</summary>
    TypeArgument,
}

/// <summary>
/// 双向源码映射的一段：<c>.awaui</c> 源文本中的区间 ↔ 生成 C# 中的区间。
/// <para>
/// 生成区间可以原样从 <see cref="MarkupCompilation.GeneratedCode"/> 取出文本；源区间从
/// <see cref="MarkupCompilation.Analysis"/> 的语法树源文本取出。内建元素名与 HTML 属性名会被翻译成运行时类型 / 成员名
/// （<c>div</c> → <c>Div</c>、<c>tabindex</c> → <c>TabIndex</c>），此时 <see cref="SourceName"/> 记录源中的原始名字。
/// </para>
/// </summary>
public readonly struct SourceMapping
{
    public SourceMapping(TextSpan awauiSpan, TextSpan generatedSpan, SourceMappingKind kind, string? sourceName,
        int generatedLine, int generatedColumn)
    {
        AwauiSpan = awauiSpan;
        GeneratedSpan = generatedSpan;
        Kind = kind;
        SourceName = sourceName;
        GeneratedLine = generatedLine;
        GeneratedColumn = generatedColumn;
    }

    /// <summary>源文本中的区间。</summary>
    public TextSpan AwauiSpan { get; }

    /// <summary>生成 C# 中的区间。</summary>
    public TextSpan GeneratedSpan { get; }

    public SourceMappingKind Kind { get; }

    /// <summary>源中的原始名字（属性名、泛型实参等）；不适用时为 null。名称被翻译时用它还原源写法。</summary>
    public string? SourceName { get; }

    /// <summary><see cref="GeneratedSpan"/> 起点在生成文件中的行号（从 1 开始）。</summary>
    public int GeneratedLine { get; }

    /// <summary><see cref="GeneratedSpan"/> 起点在生成文件中的列号（从 1 开始）。</summary>
    public int GeneratedColumn { get; }

    public override string ToString() =>
        $"{Kind} {AwauiSpan} -> {GeneratedSpan} @({GeneratedLine},{GeneratedColumn})"
        + (SourceName != null ? " name=" + SourceName : "");
}
