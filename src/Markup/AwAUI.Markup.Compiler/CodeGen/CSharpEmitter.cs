using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.CodeGen;
using AwAUI.Markup.Compiler.Analysis;
using AwAUI.Markup.Compiler.Styles;
using AwAUI.Markup.Compiler.Syntax;

namespace AwAUI.Markup.Compiler.CodeGen;

/// <summary><c>#line</c> 指令的写法。</summary>
public enum LineDirectiveMode
{
    /// <summary>不输出任何 <c>#line</c>（诊断与断点落在生成的文件上）。</summary>
    None,

    /// <summary>行级 <c>#line N "file"</c>（既有行为，生成代码只用 C# 7.3 语法）。</summary>
    Classic,

    /// <summary>
    /// C# 10 的增强型 <c>#line (l1,c1)-(l2,c2) offset "file"</c>：同时给出起始列与区间长度，
    /// 因此不需要依赖补空格来对齐。生成代码需要 C# 10 或更高版本。
    /// </summary>
    Enhanced,
}

/// <summary>C# 生成的选项。</summary>
public sealed class CSharpEmitOptions
{
    /// <summary>没有 @namespace 时使用的命名空间（源生成器传入「项目根命名空间 + 目录」）。</summary>
    public string Namespace { get; set; } = "AwAUI.Generated";

    /// <summary>类名；为 null 时取自文件名。</summary>
    public string? ClassName { get; set; }

    LineDirectiveMode _lineDirectiveMode = LineDirectiveMode.Classic;

    /// <summary>
    /// 输出哪种 <c>#line</c> 映射。默认 <see cref="LineDirectiveMode.Classic"/>，与既有快照逐字节一致；
    /// <see cref="CSharpEmitOptions.EmitLineDirectives"/> 是它的兼容别名。
    /// </summary>
    public LineDirectiveMode LineDirectiveMode
    {
        get => _lineDirectiveMode;
        set => _lineDirectiveMode = value;
    }

    /// <summary>
    /// 是否输出 <c>#line</c> 映射。兼容别名：读取时等价于 <see cref="LineDirectiveMode"/> 不为 <see cref="LineDirectiveMode.None"/>；
    /// 写入 true 等价于 <see cref="LineDirectiveMode.Classic"/>（不会切换到 Enhanced），写入 false 等价于 <see cref="LineDirectiveMode.None"/>。
    /// 需要增强型指令时请直接设置 <see cref="LineDirectiveMode"/>。
    /// </summary>
    public bool EmitLineDirectives
    {
        get => _lineDirectiveMode != LineDirectiveMode.None;
        set => _lineDirectiveMode = value ? LineDirectiveMode.Classic : LineDirectiveMode.None;
    }

    /// <summary>
    /// 是否记录双向 <see cref="SourceMapping"/>（默认 true）。发布构建可以关闭它以跳过记录开销；
    /// 关闭时 <see cref="MarkupCompilation.SourceMappings"/> 为空。
    /// </summary>
    public bool EmitSourceMappings { get; set; } = true;

    /// <summary><c>#line</c> 中写入的文件路径（源生成器传入 <c>.awaui</c> 的完整路径）；为 null 时取源文本的路径。</summary>
    public string? LineDirectivePath { get; set; }

    /// <summary><c>[ComponentSource]</c> 中记录的路径（建议相对项目目录，统一用 <c>/</c>）；为 null 时取源文本的路径。</summary>
    public string? ComponentSourcePath { get; set; }

    /// <summary>组件目录：用于区分字符串属性 / 表达式属性 / 插槽；为 null 时按命名约定推断。</summary>
    public ComponentCatalog? Catalog { get; set; }

    /// <summary>语义层面的组件类信息（Props、手写的胶水、State 绑定目标）；为 null 时对 <c>@code</c> 做语法扫描。</summary>
    public ComponentClassInfo? ClassInfo { get; set; }

    /// <summary>
    /// 目录级 <c>_Imports.awaui</c> 提供的 <c>@using</c>（相当于 Blazor 的 <c>_Imports.razor</c>）：参与标签解析，
    /// 并以 <c>using</c> 写进生成的 C#（排在文件自身的 <c>@using</c> 之后），使 <c>@code</c> 也能直接使用这些命名空间。
    /// </summary>
    public IReadOnlyList<string>? Imports { get; set; }

    /// <summary>
    /// 外部作用域样式表（<c>X.awaui.css</c> 的内容，源生成器读取后传入）：与 <c>&lt;style&gt;</c> 的内容一起改写选择器，
    /// 追加在内联作用域样式之后。非空时即使文件里没有 <c>&lt;style&gt;</c>，本组件的元素也会带上作用域标记。
    /// </summary>
    public string? ScopedStyleSheet { get; set; }

    /// <summary>
    /// 外部全局样式表（组件旁的 <c>X.awaui.global.css</c>）：不限定作用域，追加在内联 <c>&lt;style global&gt;</c> 之后。
    /// 项目级共享样式用 <c>&lt;AwAUIGlobalStylesheet&gt;</c>（生成 <c>AwAUI.Generated.GlobalStyles</c>），不要写在这里。
    /// </summary>
    public string? GlobalStyleSheet { get; set; }

    /// <summary>
    /// 是否对生成的组件样式（<c>&lt;style&gt;</c>、<c>&lt;style global&gt;</c>、<c>X.awaui.css</c>、<c>X.awaui.global.css</c>
    /// 以及内联 <c>&lt;svg&gt;&lt;style&gt;</c>）执行安全压缩。直接调用编译器时默认 false；源生成器经 MSBuild 属性
    /// <c>AwAUICssMinify</c> 控制并默认开启。
    /// </summary>
    public bool MinifyCss { get; set; }

    /// <summary>是否在类中生成 Props 胶水（<c>PropsEqual</c> / <c>AdoptProps</c> / <c>CanAdoptProps</c>）。</summary>
    public bool EmitPropsGlue { get; set; } = true;

    /// <summary>
    /// 是否输出 <c>#nullable restore</c>（让 <c>@code</c> 沿用项目的可空设置；生成的文件默认处于可空禁用的上下文）。
    /// 该指令需要 C# 8，源生成器在项目语言版本低于 8 时关闭它，以保持生成代码在 C# 7.3 下可编译。
    /// </summary>
    public bool EmitNullableRestore { get; set; } = true;

    /// <summary>
    /// 是否把只通过 <c>成员.Value</c> 读取 <c>State&lt;T&gt;</c> / <c>Computed&lt;T&gt;</c> 成员的 <c>class</c>、<c>style</c> 与 <c>&lt;text&gt;@expr&lt;/text&gt;</c>
    /// 生成为细粒度直绑（<c>BindClass</c> / <c>BindStyle</c> / <c>DirectBinding.Text</c>）：状态变化时只改写对应元素，组件不重建。
    /// 为了保证捕获语义正确，<c>@for</c> / <c>@while</c> 循环体内与带 <c>@attributes</c> 展开的元素不生成直绑。
    /// <para>
    /// 语义变化：只在直绑位置读取的状态变化时组件不再重建，因此「修改普通字段 + 递增某个状态来强制重渲染」的写法
    /// 不再生效（普通字段请改为 State）。所以默认关闭；源生成器经 MSBuild 属性 <c>AwAUIDirectBindings</c>（设为 true）开启。
    /// </para>
    /// </summary>
    public bool DirectBindings { get; set; }

    /// <summary>
    /// 是否在 <c>Build()</c> 入口生成调试期热替换钩子（<c>HotReloadRegistry.TryGetBuildOverride</c>），
    /// 并把内联 <c>&lt;svg&gt;</c> 改为使用 <c>SvgDocumentCache.GetOrParse</c>（消除静态字段 Rude Edit）。
    /// 受 <c>HotReloadFeature.IsEnabled</c> 门控，默认 false（保持 Release/快照输出逐字节不变）。
    /// </summary>
    public bool EmitHotReloadHooks { get; set; }

    /// <summary>
    /// 是否把不含任何动态表达式、指令与事件处理器的纯静态内建子树提升为 <c>static readonly</c> 节点
    /// （直接命中 <c>Reconciler</c> 的 <c>ReferenceEquals</c> O(1) 整子树短路，design/39 P0 / D87）。
    /// 当 <see cref="EmitHotReloadHooks"/> 为 true 时自动跳过以避免静态字段热重载限制。
    /// 直接调用编译器时默认 false；源生成器经 MSBuild 属性 <c>AwAUIHoistStaticSubtrees</c>（默认 true）开启。
    /// </summary>
    public bool HoistStaticSubtrees { get; set; }
}

/// <summary>
/// 把规范化后的语法树生成 design/17「代码生成」所示形状的 C#：<c>partial class X : global::AwAUI.UI.Component</c> 与命令式的 <c>Build()</c>，
/// 框架类型全部 <c>global::</c> 限定，局部变量 <c>__</c> 前缀，只用 C# 7.3 语法。
/// <list type="bullet">
/// <item>来自源文件的片段前有 <c>#line</c>，并用前导空格对齐到源中的列，C# 的编译错误与断点落在 <c>.awaui</c> 的行列上；生成的其余代码处于 <c>#line hidden</c>。</item>
/// <item>内建元素按 <see cref="RuntimeElements"/> 映射到运行时实际存在的类型与成员；运行时尚未实现的元素、事件报 AW4012 错误且不生成代码，
/// 行为尚未实现的属性透传为自定义属性并报 AW4012 警告。</item>
/// <item>Props 胶水由共享的 <c>ComponentGlueEmitter</c> 产出（与 C# 源生成器同一份逻辑）。</item>
/// <item><c>&lt;style&gt;</c> 的选择器由 <see cref="ScopedCss"/> 改写后以静态属性 <c>StyleSheetSource</c> 输出，本组件产出的元素带作用域标记。</item>
/// </list>
/// </summary>
public static class CSharpEmitter
{
    /// <summary>生成 C# 源码（诊断与样式见 <see cref="MarkupCompiler.Compile(MarkupAnalysis, CSharpEmitOptions?)"/>）。</summary>
    public static string Emit(MarkupAnalysis analysis, CSharpEmitOptions? options = null) =>
        new Emitter(analysis, options ?? new CSharpEmitOptions()).Run().Code;

    internal static EmitResult EmitFull(MarkupAnalysis analysis, CSharpEmitOptions? options) =>
        new Emitter(analysis, options ?? new CSharpEmitOptions()).Run();

    internal const string DefaultBase = "global::AwAUI.UI.Component";
    const string UI = RuntimeElements.UI;

    /// <summary>生成文件中默认导入的命名空间（与 Razor 的默认导入相当），使 <c>@code</c> 可以直接写 <c>State&lt;T&gt;</c>、<c>List&lt;T&gt;</c>。</summary>
    internal static readonly string[] DefaultUsings = { "System", "System.Collections.Generic", "System.Linq", "AwAUI.UI" };

    internal static string StripGlobalPrefix(string usingDirective) =>
        usingDirective.StartsWith("global::", StringComparison.Ordinal)
            ? usingDirective.Substring("global::".Length)
            : usingDirective;

    /// <summary>
    /// 框架内置组件的命名空间：不带点的标签先按这些命名空间解析（在文件的 <c>@using</c> 与 <c>_Imports.awaui</c> 之后、默认导入之前），
    /// 因此 <c>&lt;Button&gt;</c>、<c>&lt;NumericUpDown&gt;</c> 这样只写类名即可使用 <c>AwAUI.Controls</c> 中的控件，
    /// 而显式 <c>@using</c> 与带点的全名仍然优先。编译中没有引用这些程序集时会被跳过。
    /// </summary>
    internal static readonly string[] SystemNamespaces = { "AwAUI.Controls", "AwAUI.Controls.Primitives" };

    /// <summary>HTML 拼写的属性名 → 组件/元素描述类型上的 C# 属性名（不在表中的按连字符分段转 PascalCase）。</summary>
    static readonly Dictionary<string, string> PropertyNames = new(StringComparer.Ordinal)
    {
        ["tabindex"] = "TabIndex", ["readonly"] = "ReadOnly", ["maxlength"] = "MaxLength", ["minlength"] = "MinLength",
        ["autofocus"] = "AutoFocus", ["autocomplete"] = "AutoComplete", ["inputmode"] = "InputMode",
        ["spellcheck"] = "SpellCheck", ["src"] = "Source", ["type"] = "InputType", ["aria-label"] = "AriaLabel",
    };

    internal sealed class EmitResult
    {
        public EmitResult(string code, IReadOnlyList<MarkupDiagnostic> diagnostics, string className, string ns,
            string? styleScope, string? scopedCss, string? globalCss, IReadOnlyList<SourceMapping> sourceMappings)
        {
            Code = code;
            Diagnostics = diagnostics;
            ClassName = className;
            Namespace = ns;
            StyleScope = styleScope;
            ScopedCss = scopedCss;
            GlobalCss = globalCss;
            SourceMappings = sourceMappings;
        }

        public string Code { get; }
        public IReadOnlyList<MarkupDiagnostic> Diagnostics { get; }
        public string ClassName { get; }
        public string Namespace { get; }
        public string? StyleScope { get; }
        public string? ScopedCss { get; }
        public string? GlobalCss { get; }
        public IReadOnlyList<SourceMapping> SourceMappings { get; }
    }

    /// <summary>尚未换算行号的映射（生成偏移在 <see cref="Run"/> 结束时统一换算）。</summary>
    readonly struct PendingMapping
    {
        public PendingMapping(TextSpan awauiSpan, int generatedStart, int generatedLength, SourceMappingKind kind, string? sourceName)
        {
            AwauiSpan = awauiSpan;
            GeneratedStart = generatedStart;
            GeneratedLength = generatedLength;
            Kind = kind;
            SourceName = sourceName;
        }

        public TextSpan AwauiSpan { get; }
        public int GeneratedStart { get; }
        public int GeneratedLength { get; }
        public SourceMappingKind Kind { get; }
        public string? SourceName { get; }
    }

    /// <summary>值的 C# 文本，以及（可精确映射时）它在源中的偏移。</summary>
    readonly struct ValueCode
    {
        public ValueCode(string text, int offset)
        {
            Text = text;
            Offset = offset;
        }

        public string Text { get; }

        /// <summary>源中的偏移；值由多段拼成、无法逐列对齐时为 -1。</summary>
        public int Offset { get; }
    }

    sealed class Emitter
    {
        const int MaxPadding = 240;

        readonly MarkupAnalysis _analysis;
        readonly CSharpEmitOptions _options;
        readonly SourceText _source;
        readonly StringBuilder _sb = new();
        readonly DiagnosticBag _diagnostics;
        readonly string _linePath;
        readonly LineDirectiveMode _lineMode;
        readonly bool _lines;
        readonly bool _enhanced;
        readonly List<PendingMapping>? _sourceMappings;
        readonly string _file;
        /// <summary>当前正在生成属性的值：表达式记录为 <see cref="SourceMappingKind.AttributeValueExpression"/>。</summary>
        int _attributeDepth;
        readonly ImportScope _scope;
        HashSet<string> _stateTargets = new(StringComparer.Ordinal);
        readonly HashSet<string> _componentRefTargets = new(StringComparer.Ordinal);
        readonly HashSet<string> _reactiveMembers = new(StringComparer.Ordinal);
        readonly HashSet<string> _reactivePropertyMembers = new(StringComparer.Ordinal);
        /// <summary>当前位于不能安全捕获局部变量的循环体内（<c>@for</c> / <c>@while</c> / ref 迭代变量）的层数。</summary>
        int _noBindDepth;
        /// <summary>正在生成属性的元素是否带 <c>@attributes</c> 展开（展开会合并 class / style，不能与直绑并存）。</summary>
        bool _currentHasSplat;
        readonly List<string> _svgFields = new();
        readonly List<(string Field, string Method, string Type, ElementSyntax Element)> _staticHoists = new();
        bool _hoistingStatic;
        readonly List<(string Source, string Result, string ArgsType)> _handlerFields = new();
        int _indent;
        int _counter;
        bool _scoped;

        public Emitter(MarkupAnalysis analysis, CSharpEmitOptions options)
        {
            _analysis = analysis;
            _options = options;
            _source = analysis.Tree.Source;
            _diagnostics = new DiagnosticBag(_source);
            _file = _source.FilePath ?? ((options.ClassName ?? "Component") + ".awaui");
            _linePath = options.LineDirectivePath ?? _file;
            _lineMode = options.LineDirectiveMode;
            _lines = _lineMode != LineDirectiveMode.None && CanWriteLinePath(_linePath);
            _enhanced = _lines && _lineMode == LineDirectiveMode.Enhanced;
            _sourceMappings = options.EmitSourceMappings ? new List<PendingMapping>() : null;
            var usings = new List<string>();
            string? ns = null;
            foreach (var item in analysis.NormalizedRoot.Items)
            {
                if (item is DirectiveSyntax d && d.DirectiveKind == DirectiveKind.Using && d.Value.IndexOf('=') < 0 && !d.Value.StartsWith("static ", StringComparison.Ordinal))
                    usings.Add(d.Value);
                if (item is DirectiveSyntax n && n.DirectiveKind == DirectiveKind.Namespace) ns = n.Value;
            }
            if (options.Imports != null)
            {
                foreach (var imp in options.Imports)
                    if (imp.IndexOf('=') < 0 && !imp.StartsWith("static ", StringComparison.Ordinal))
                        usings.Add(imp);
            }
            usings.AddRange(DefaultUsings);
            _scope = new ImportScope(ns ?? options.Namespace, usings);
        }

        public EmitResult Run()
        {
            var root = _analysis.NormalizedRoot;
            var directives = new List<DirectiveSyntax>();
            var codeBlocks = new List<CodeBlockSyntax>();
            var markup = new List<SyntaxNode>();
            var scopedStyles = new List<StyleBlockSyntax>();
            var globalStyles = new List<StyleBlockSyntax>();
            foreach (var item in root.Items)
            {
                switch (item)
                {
                    case DirectiveSyntax d: directives.Add(d); break;
                    case CodeBlockSyntax c: codeBlocks.Add(c); break;
                    case StyleBlockSyntax s:
                        (s.IsGlobal ? globalStyles : scopedStyles).Add(s);
                        break;
                    case CommentSyntax: break;
                    default: markup.Add(item); break;
                }
            }

            string className = _options.ClassName ?? MarkupValidator.ClassNameFromPath(_file);
            string ns = _scope.CurrentNamespace ?? _options.Namespace;
            string baseType = DefaultBase;
            var interfaces = new List<string>();
            var typeParams = new List<string>();
            var constraints = new List<string>();
            var attributes = new List<DirectiveSyntax>();
            var injects = new List<(DirectiveSyntax Directive, string CoreType, bool IsOptional)>();
            var seenInjectNames = new HashSet<string>(StringComparer.Ordinal);
            bool hasInherits = false;
            foreach (var d in directives)
            {
                switch (d.DirectiveKind)
                {
                    case DirectiveKind.Inherits:
                        baseType = d.Value;
                        hasInherits = true;
                        break;
                    case DirectiveKind.Implements: interfaces.Add(d.Value); break;
                    case DirectiveKind.Attribute: attributes.Add(d); break;
                    case DirectiveKind.Inject:
                    {
                        if (MarkupValidator.TryParseInjectDirective(d.Value, out _, out string coreType, out string propName, out bool isOptional, out _, out _))
                        {
                            string norm = propName[0] == '@' ? propName.Substring(1) : propName;
                            if (seenInjectNames.Add(norm))
                                injects.Add((d, coreType, isOptional));
                        }
                        break;
                    }
                    case DirectiveKind.TypeParam:
                    {
                        int i = 0;
                        while (i < d.Value.Length && Parsing.MarkupParser.IsIdentPart(d.Value[i])) i++;
                        typeParams.Add(d.Value.Substring(0, i));
                        string rest = d.Value.Substring(i).Trim();
                        if (rest.Length > 0) constraints.Add(rest);
                        break;
                    }
                }
            }

            // 样式：内联 <style> 在前，外部 X.awaui.css / X.awaui.global.css 在后（后者可以覆盖前者）
            string? styleScope = null, scopedCss = null, globalCss = null;
            string? externalScoped = _options.ScopedStyleSheet;
            string? externalGlobal = _options.GlobalStyleSheet;
            if (scopedStyles.Count > 0 || !string.IsNullOrWhiteSpace(externalScoped))
            {
                _scoped = true;
                styleScope = ScopedCss.ScopeAttributeFor(ns + "." + className);
                var css = new StringBuilder();
                foreach (var s in scopedStyles)
                {
                    if (css.Length > 0) css.Append('\n');
                    css.Append(ScopedCss.Rewrite(s.Content, styleScope));
                }
                if (!string.IsNullOrWhiteSpace(externalScoped))
                {
                    if (css.Length > 0) css.Append('\n');
                    css.Append(ScopedCss.Rewrite(externalScoped!, styleScope));
                }
                scopedCss = _options.MinifyCss ? CssMinifier.Minify(css.ToString()) : css.ToString();
            }
            if (globalStyles.Count > 0 || !string.IsNullOrWhiteSpace(externalGlobal))
            {
                var css = new StringBuilder();
                foreach (var s in globalStyles)
                {
                    if (css.Length > 0) css.Append('\n');
                    css.Append(s.Content);
                }
                if (!string.IsNullOrWhiteSpace(externalGlobal))
                {
                    if (css.Length > 0) css.Append('\n');
                    css.Append(externalGlobal);
                }
                globalCss = _options.MinifyCss ? CssMinifier.Minify(css.ToString()) : css.ToString();
            }

            // Props 胶水与 @bind 目标（同时扫描 @code 中的 [State]/[Motion]/[Computed] 特性成员）
            var codeTexts = new List<string>();
            foreach (var c in codeBlocks) codeTexts.Add(c.Code);
            var scannedCodeMembers = codeTexts.Count > 0 ? CodeMembers.Scan(codeTexts) : null;
            var classInfo = _options.ClassInfo ?? SyntacticClassInfo(codeTexts, hasInherits && !IsComponentBase(baseType));
            foreach (var t in classInfo.StateBindTargets) _stateTargets.Add(t);
            foreach (var t in classInfo.ComponentRefTargets) _componentRefTargets.Add(t);
            foreach (var m in classInfo.ReactiveMembers) _reactiveMembers.Add(m);
            if (scannedCodeMembers != null)
                foreach (var pm in scannedCodeMembers.ReactivePropertyMembers) _reactivePropertyMembers.Add(pm);

            Line("// <auto-generated/>");
            Line("#pragma warning disable 1591");
            if (_options.EmitNullableRestore) Line("#nullable restore");
            Line("namespace " + ns);
            Line("{");
            _indent++;
            var emittedUsings = new HashSet<string>(StringComparer.Ordinal);
            foreach (var u in DefaultUsings)
            {
                emittedUsings.Add(u);
                Line("using global::" + u + ";");
            }
            foreach (var d in directives)
            {
                if (d.DirectiveKind != DirectiveKind.Using) continue;
                string normalized = StripGlobalPrefix(d.Value.Trim());
                if (!emittedUsings.Add(normalized)) continue;
                Mapped("using", d.Value, d.ValueSpan.Start, ";", record: false);
            }
            // _Imports.awaui：来自其他文件，没有可以映射的源位置
            if (_options.Imports != null)
                foreach (var import in _options.Imports)
                    if (emittedUsings.Add(StripGlobalPrefix(import.Trim()))) Line("using " + import + ";");
            string sourcePath = (_options.ComponentSourcePath ?? _file).Replace('\\', '/');
            Line($"[{UI}ComponentSource({Literal(sourcePath)})]");
            foreach (var a in attributes) Mapped("", a.Value, a.ValueSpan.Start, "", record: false);
            var header = new StringBuilder(classInfo.OmitAccessibility ? "partial class " : "public partial class ").Append(className);
            string typeParamList = typeParams.Count > 0 ? "<" + string.Join(", ", typeParams) + ">" : "";
            header.Append(typeParamList);
            bool emitBase = hasInherits || !classInfo.OmitBaseType;
            if (emitBase || interfaces.Count > 0)
            {
                header.Append(" : ");
                bool needComma = false;
                if (emitBase)
                {
                    header.Append(baseType);
                    needComma = true;
                }
                foreach (var i in interfaces)
                {
                    if (needComma) header.Append(", ");
                    header.Append(i);
                    needComma = true;
                }
            }
            Line(header.ToString());
            foreach (var c in constraints) Line("    " + c);
            Line("{");
            _indent++;
            Hidden();
            Line("protected override " + UI + "Node Build()");
            Line("{");
            _indent++;
            if (_options.EmitHotReloadHooks)
            {
                Line($"if ({UI}HotReload.HotReloadFeature.IsEnabled && {UI}HotReload.HotReloadRegistry.TryGetBuildOverride(this, out var __awHrBuild)) return __awHrBuild!(this);");
            }
            if (markup.Count == 1 && markup[0] is ElementSyntax single)
            {
                string? v = EmitElement(single, null);
                Line(v != null ? $"return {v};" : $"return new {UI}Fragment();");
            }
            else
            {
                string list = Next("__r");
                int rootCap = StaticChildCapacity(markup);
                Line(rootCap > 0 ? $"var {list} = new {UI}NodeList({rootCap});" : $"var {list} = new {UI}NodeList();");
                EmitNodes(markup, list);
                Line($"return new {UI}Fragment({list});");
            }
            _indent--;
            Line("}");
            if (injects.Count > 0)
            {
                int injectCount = injects.Count;
                string injectAccess = classInfo.IsSealed ? "private" : "protected";
                for (int idx = 0; idx < injectCount; idx++)
                {
                    var (d, coreType, isOptional) = injects[idx];
                    Line("");
                    if (isOptional && _options.EmitNullableRestore) Raw("#nullable enable");
                    Mapped(injectAccess, d.Value, d.ValueSpan.Start, "", kind: SourceMappingKind.CodeBlock);
                    Hidden();
                    Line("{");
                    _indent++;
                    Line("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
                    string call = injectCount == 1
                        ? (isOptional ? $"this.__GetInjectedSingleOptional<{coreType}>()" : $"this.__GetInjectedSingleRequired<{coreType}>()")
                        : (isOptional ? $"this.__GetInjectedOptional<{coreType}>({idx}, {injectCount})" : $"this.__GetInjectedRequired<{coreType}>({idx}, {injectCount})");
                    Line($"get {{ return {call}; }}");
                    _indent--;
                    Line("}");
                    if (isOptional && _options.EmitNullableRestore) Raw("#nullable restore");
                }
            }
            foreach (var c in codeBlocks)
            {
                Line("");
                MappedRaw(c.Code.TrimEnd(), c.CodeSpan.Start);
            }

            if (scannedCodeMembers != null
                && (scannedCodeMembers.ReactiveStates.Count > 0 || scannedCodeMembers.ReactiveMotions.Count > 0 || scannedCodeMembers.ReactiveComputeds.Count > 0))
            {
                Line("");
                if (_options.EmitNullableRestore) Raw("#nullable disable");
                var reactiveModel = new ReactiveMembersModel(
                    ns,
                    Array.Empty<GlueContainingType>(),
                    className,
                    typeParamList,
                    isComponent: true,
                    scannedCodeMembers.ReactiveStates,
                    scannedCodeMembers.ReactiveMotions,
                    scannedCodeMembers.ReactiveComputeds);
                ReactiveMemberEmitter.EmitMembers(reactiveModel, _sb, new string(' ', _indent * 4));
                if (_options.EmitNullableRestore) Raw("#nullable restore");
            }

            if (_options.EmitPropsGlue)
            {
                var glue = GlueModel(className, typeParamList, classInfo);
                if (glue != null)
                {
                    Line("");
                    // 共享的胶水代码按 C# 7.3 书写（如 (object)__o == null），不参与可空分析，以免在可空项目中产生警告
                    if (_options.EmitNullableRestore) Raw("#nullable disable");
                    ComponentGlueEmitter.EmitMembers(glue, _sb, new string(' ', _indent * 4));
                    if (_options.EmitNullableRestore) Raw("#nullable restore");
                }
            }

            if (styleScope != null || globalCss != null)
            {
                // 派生自另一个带样式的组件（@inherits）时，这些静态成员有意隐藏基类的同名成员：不报 CS0108
                Line("");
                Raw("#pragma warning disable 0108");
            }
            if (styleScope != null)
            {
                Line("/// <summary>作用域样式标记：本组件 <c>Build()</c> 产出的元素带有这个空值属性，<see cref=\"StyleSheetSource\"/> 的选择器以它限定。</summary>");
                Line("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
                Line($"public const string __StyleScope = {Literal(styleScope)};");
                Line("");
                Line("/// <summary>本组件 <c>&lt;style&gt;</c> 的样式表文本（选择器已附加作用域属性选择器），由运行时注册。</summary>");
                Line("/// <remarks>保持为属性而不是常量：CSS 文本变化才能作为方法体更新通过 .NET Hot Reload 应用。</remarks>");
                Line("public static string StyleSheetSource");
                Line("{");
                Line("    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
                Line($"    get => {Literal(scopedCss!)};");
                Line("}");
            }
            if (globalCss != null)
            {
                if (styleScope != null) Line("");
                Line("/// <summary>本组件 <c>&lt;style global&gt;</c> 的样式表文本（不限定作用域），由运行时注册。</summary>");
                Line("/// <remarks>保持为属性而不是常量：CSS 文本变化才能作为方法体更新通过 .NET Hot Reload 应用。</remarks>");
                Line("public static string GlobalStyleSheetSource");
                Line("{");
                Line("    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
                Line($"    get => {Literal(globalCss)};");
                Line("}");
            }
            if (styleScope != null || globalCss != null)
            {
                // 运行时在该组件类型首次挂载时读取这两个钩子并注册样式表（Component.ScopedStyleSheet / GlobalStyleSheet）。
                // 返回类型写成 string（基类为 string?）：C# 7.3 与未启用可空的项目也能编译，可空项目中协变的返回可空性不报警告
                Line("");
                if (styleScope != null) Line("protected override string ScopedStyleSheet => StyleSheetSource;");
                if (globalCss != null) Line("protected override string GlobalStyleSheet => GlobalStyleSheetSource;");
                Raw("#pragma warning restore 0108");
            }
            if (_handlerFields.Count > 0)
            {
                // 事件处理器缓存（每个 @onxxx 发射点一对）：不参与可空分析，也不出现在 IntelliSense 中
                Line("");
                if (_options.EmitNullableRestore) Raw("#nullable disable");
                foreach (var (source, result, argsType) in _handlerFields)
                {
                    Line($"[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)] private global::System.Delegate {source};");
                    Line($"[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)] private global::System.Action<{UI}{argsType}> {result};");
                }
                if (_options.EmitNullableRestore) Raw("#nullable restore");
            }
            if (_svgFields.Count > 0)
            {
                // 内联 svg 的文档：首次构建时解析，之后共享（文档不可变）。字段在设置前为 null，不参与可空分析
                Line("");
                if (_options.EmitNullableRestore) Raw("#nullable disable");
                foreach (var f in _svgFields) Line($"private static global::AwAUI.Svg.SvgDocument {f};");
                if (_options.EmitNullableRestore) Raw("#nullable restore");
            }
            if (_staticHoists.Count > 0)
            {
                // 纯静态内建子树提升（design/39 D87）：首次构建后复用同一只读描述对象，Reconciler 按 ReferenceEquals O(1) 整子树跳过
                Line("");
                if (_options.EmitNullableRestore) Raw("#nullable disable");
                _hoistingStatic = true;
                try
                {
                    foreach (var (field, method, type, element) in _staticHoists)
                    {
                        Line($"[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)] private static readonly {type} {field} = {method}();");
                        Line($"private static {type} {method}()");
                        Line("{");
                        _indent++;
                        string built = EmitIntrinsic(element)!;
                        Line($"return {built};");
                        _indent--;
                        Line("}");
                    }
                }
                finally
                {
                    _hoistingStatic = false;
                }
                if (_options.EmitNullableRestore) Raw("#nullable restore");
            }
            _indent--;
            Line("}");
            _indent--;
            Line("}");
            if (_lines) Raw("#line default");
            string generated = _sb.ToString();
            return new EmitResult(generated, _diagnostics.Items, className, ns, styleScope, scopedCss, globalCss,
                FinalizeMappings(generated));
        }

        /// <summary>把记录的生成偏移换算成带行号的 <see cref="SourceMapping"/>（生成代码只扫描一次）。</summary>
        IReadOnlyList<SourceMapping> FinalizeMappings(string generated)
        {
            if (_sourceMappings == null || _sourceMappings.Count == 0) return Array.Empty<SourceMapping>();
            var lineStarts = ComputeLineStarts(generated);
            var result = new List<SourceMapping>(_sourceMappings.Count);
            foreach (var p in _sourceMappings)
            {
                int line = LineOf(lineStarts, p.GeneratedStart);
                int column = p.GeneratedStart - lineStarts[line - 1] + 1;
                result.Add(new SourceMapping(p.AwauiSpan, new TextSpan(p.GeneratedStart, p.GeneratedLength), p.Kind,
                    p.SourceName, line, column));
            }
            return result;
        }

        static int[] ComputeLineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n') starts.Add(i + 1);
            return starts.ToArray();
        }

        /// <summary>二分查找偏移所在的行（从 1 开始）。</summary>
        static int LineOf(int[] lineStarts, int offset)
        {
            int lo = 0, hi = lineStarts.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                if (lineStarts[mid] <= offset) lo = mid; else hi = mid - 1;
            }
            return lo + 1;
        }

        /// <summary>
        /// 路径能否写进 <c>#line</c>：其文件名部分不支持转义，遇到 <c>"</c> 或换行类字符即结束，
        /// 含这些字符的路径（只可能出现在类 Unix 系统上）无法表示，此时不输出 <c>#line</c>（诊断落在生成的文件上，而不是一个不存在的路径）。
        /// </summary>
        internal static bool CanWriteLinePath(string path)
        {
            foreach (char c in path)
                if (c == '"' || c == '\n' || c == '\r' || c == '\u0085' || c == '\u2028' || c == '\u2029') return false;
            return true;
        }

        static bool IsComponentBase(string type)
        {
            string t = type.Trim();
            return t == DefaultBase || t == "AwAUI.UI.Component" || t == "Component";
        }

        ComponentClassInfo SyntacticClassInfo(List<string> codeTexts, bool assumeBaseGlue)
        {
            var members = CodeMembers.Scan(codeTexts);
            var targets = new List<string>();
            foreach (var b in CollectBindTargets(_analysis.NormalizedRoot))
            {
                string name = b;
                if (name.StartsWith("this.", StringComparison.Ordinal)) name = name.Substring(5).Trim();
                if (members.StateMembers.Contains(name)) targets.Add(b);
            }
            return new ComponentClassInfo(members.Props, assumeBaseGlue, members.DeclaresPropsEqual, members.DeclaresAdoptProps,
                members.DeclaresCanAdoptProps, targets, new List<string>(members.ReactiveMembers));
        }

        static ComponentGlueModel? GlueModel(string className, string typeParams, ComponentClassInfo info)
        {
            var needed = GlueMembers.PropsEqual | GlueMembers.AdoptProps;
            var props = new List<GlueProp>(info.Props.Count);
            foreach (var p in info.Props)
            {
                props.Add(new GlueProp(p.Name, p.TypeName, p.IsInitOnly, p.IgnoreInEquals));
                if (p.IsInitOnly) needed |= GlueMembers.CanAdoptProps;
            }
            var declared = GlueMembers.None;
            if (info.DeclaresPropsEqual) declared |= GlueMembers.PropsEqual;
            if (info.DeclaresAdoptProps) declared |= GlueMembers.AdoptProps;
            if (info.DeclaresCanAdoptProps) declared |= GlueMembers.CanAdoptProps;
            var members = needed & ~declared;
            if (members == GlueMembers.None) return null;
            return new ComponentGlueModel(null, Array.Empty<GlueContainingType>(), className, typeParams, props, info.BaseHasGlue, members, info.AlwaysRebuild);
        }

        // ------------------------------------------------------------ 节点

        void EmitNodes(IReadOnlyList<SyntaxNode> nodes, string target)
        {
            foreach (var n in nodes) EmitNode(n, target);
        }

        void EmitNode(SyntaxNode n, string target)
        {
            switch (n)
            {
                case TextSyntax t:
                {
                    string literal = Literal(t.Value);
                    string text = $"{target}.Add({literal});";
                    int lineStart = _sb.Length;
                    Line(text);
                    if (_sourceMappings != null && literal.Length > 2)
                    {
                        int quote = text.IndexOf('"');
                        // 空白规范化后的值通常仍是源中的连续片段：尽量映射到它真正出现的位置
                        int valueStart = _source.Text.IndexOf(t.Value, t.Span.Start, t.Span.Length, StringComparison.Ordinal);
                        var awauiSpan = valueStart >= 0 ? new TextSpan(valueStart, t.Value.Length) : t.Span;
                        Record(awauiSpan, lineStart + _indent * 4 + quote + 1, literal.Length - 2, SourceMappingKind.Text);
                    }
                    break;
                }
                case ExpressionSyntax e:
                {
                    var (code, offset) = ExpressionToken(e);
                    Mapped($"{target}.Add({UI}Node.From(", code, offset, "));");
                    break;
                }
                case ElementSyntax el:
                    EmitElement(el, target);
                    break;
                case FragmentSyntax f:
                {
                    string list = Next("__f");
                    int cap = StaticChildCapacity(f.Children);
                    Line(cap > 0 ? $"var {list} = new {UI}NodeList({cap});" : $"var {list} = new {UI}NodeList();");
                    EmitNodes(f.Children, list);
                    Line($"{target}.Add(new {UI}Fragment({list}));");
                    break;
                }
                case IfSyntax i:
                    foreach (var b in i.Branches)
                    {
                        int branchStart = _sb.Length;
                        if (b.BranchKind == IfBranchKind.Else)
                            Line("else");
                        else
                            Mapped(b.BranchKind == IfBranchKind.If ? "if (" : "else if (", b.Condition ?? "", b.ConditionSpan.Start, ")");
                        string keyword = b.BranchKind switch
                        {
                            IfBranchKind.If => "if",
                            IfBranchKind.ElseIf => "else if",
                            _ => "else",
                        };
                        RecordToken(branchStart, keyword, IfKeywordSpan(b), SourceMappingKind.ControlFlowKeyword, keyword);
                        EmitBlock(b.Body.Nodes, target);
                    }
                    break;
                case LoopSyntax l:
                {
                    int loopStart = _sb.Length;
                    Mapped(l.Keyword + " (", l.Header, l.HeaderSpan.Start, ")");
                    RecordToken(loopStart, l.Keyword, l.KeywordSpan ?? new TextSpan(l.Span.Start, 1 + l.Keyword.Length),
                        SourceMappingKind.ControlFlowKeyword, l.Keyword);
                    // for / while 的循环变量在各次迭代之间共享（闭包读到的是最终值），ref 迭代变量不能被捕获：循环体内不生成直绑
                    bool unsafeCapture = l.LoopKind != LoopKind.Foreach || l.Header.IndexOf("ref ", StringComparison.Ordinal) >= 0;
                    if (unsafeCapture) _noBindDepth++;
                    EmitBlock(l.Body.Nodes, target);
                    if (unsafeCapture) _noBindDepth--;
                    break;
                }
                case SwitchSyntax s:
                {
                    int switchStart = _sb.Length;
                    Mapped("switch (", s.Expression, s.ExpressionSpan.Start, ")");
                    RecordToken(switchStart, "switch", s.KeywordSpan ?? new TextSpan(s.Span.Start, 7),
                        SourceMappingKind.ControlFlowKeyword, "switch");
                    Line("{");
                    _indent++;
                    foreach (var sec in s.Sections)
                    {
                        foreach (var label in sec.Labels)
                        {
                            string text = label.Text;
                            int lead = 0;
                            while (lead < text.Length && char.IsWhiteSpace(text[lead])) lead++;
                            Mapped("", text.Trim(), label.Span.Start + lead, "");
                        }
                        _indent++;
                        EmitNodes(sec.Nodes, target);
                        _indent--;
                    }
                    _indent--;
                    Line("}");
                    break;
                }
                case StatementBlockSyntax sb:
                    // 与 Razor 一致：@{ } 中声明的局部变量在其后的标记中可见，因此不包额外的花括号
                    EmitNodes(sb.Body.Nodes, target);
                    break;
                case LineTextSyntax lt:
                    EmitNodes(lt.Children, target);
                    break;
                case CSharpCodeSyntax cs:
                    // 原样输出（含开头的换行），使 #line 的行号与源对齐
                    MappedRaw(cs.Code.EndsWith("\n", StringComparison.Ordinal) ? cs.Code.Substring(0, cs.Code.Length - 1) : cs.Code, cs.Span.Start);
                    break;
                case CommentSyntax:
                case DirectiveSyntax:
                case CodeBlockSyntax:
                case StyleBlockSyntax:
                    break;
            }
        }

        void EmitBlock(IReadOnlyList<SyntaxNode> nodes, string target)
        {
            Line("{");
            _indent++;
            EmitNodes(nodes, target);
            _indent--;
            Line("}");
        }

        /// <summary>
        /// 生成一个元素或组件的构建代码；<paramref name="target"/> 为 null 时不加入父列表（根元素）。
        /// 返回变量名；元素不受支持而被跳过时返回 null。
        /// </summary>
        string? EmitElement(ElementSyntax e, string? target)
        {
            string? v = e.ElementKind == ElementKind.Intrinsic ? EmitIntrinsic(e) : EmitComponent(e, isRoot: target == null);
            if (v != null && target != null) Line($"{target}.Add({v});");
            return v;
        }

        // ------------------------------------------------------------ 内建元素

        string? EmitIntrinsic(ElementSyntax e)
        {
            string? type = RuntimeElements.TypeOf(e.Name);
            if (type == null)
            {
                if (IntrinsicElements.IsIntrinsic(e.Name))
                    _diagnostics.Error(DiagnosticCodes.NotSupportedByRuntime, e.NameSpan,
                        $"内建元素 <{e.Name}> 尚未被运行时（AwAUI.UI）实现，该元素及其内容不会生成");
                // 未知的内建元素已由 AW4002 报告：跳过整个子树，避免生成无法编译的 C#
                Line($"// <{e.Name}>：不受支持，已跳过");
                return null;
            }
            if (_options.HoistStaticSubtrees && TryHoistStatic(e, type) is { } hoistedField)
                return hoistedField;
            string v = Next("__n");
            int creationStart = _sb.Length;
            Line($"var {v} = new {type}();");
            RecordElementName(creationStart, e, type);
            if (e.Name == "svg") return EmitInlineSvg(e, v);

            AttributeSyntax? bindEvent = e.FindAttribute("@bind:event");
            bool savedSplat = _currentHasSplat;
            _currentHasSplat = HasSplat(e);
            foreach (var a in e.Attributes)
            {
                if (IsSplat(a)) continue;
                if (a.IsDirective) EmitDirectiveAttribute(a, v, e.Name, null, null, bindEvent);
                else EmitIntrinsicAttribute(e.Name, a, v);
            }
            _currentHasSplat = savedSplat;
            EmitElementSplats(e, v);
            if (_scoped) Line($"{v}.__Scope = __StyleScope;");
            if (e.Name == "text" && TryEmitTextBinding(e, v)) return v;
            EmitChildren(e, v, e.Children);
            return v;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        string? TryHoistStatic(ElementSyntax e, string type)
        {
            if (_options.EmitHotReloadHooks || _hoistingStatic || !IsHoistableStaticElement(e))
                return null;
            int idx = _staticHoists.Count;
            string field = "__aw_s" + idx.ToString(CultureInfo.InvariantCulture);
            string method = "__AwBuildStatic" + idx.ToString(CultureInfo.InvariantCulture);
            _staticHoists.Add((field, method, type, e));
            return field;
        }

        static bool IsHoistableStaticElement(ElementSyntax root)
        {
            var stack = new Stack<SyntaxNode>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                switch (node)
                {
                    case CommentSyntax:
                    case TextSyntax:
                        break;
                    case LineTextSyntax lt:
                        for (int i = lt.Children.Count - 1; i >= 0; i--) stack.Push(lt.Children[i]);
                        break;
                    case ElementSyntax e:
                        if (e.ElementKind != ElementKind.Intrinsic || e.Name == "svg" || RuntimeElements.TypeOf(e.Name) == null)
                            return false;
                        foreach (var a in e.Attributes)
                        {
                            if (a.IsDirective || IsSplat(a)) return false;
                            var attr = RuntimeElements.Attribute(e.Name, a.Name);
                            if (attr == null) return false;
                            if (string.Equals(a.Name, "scrollcontroller", StringComparison.OrdinalIgnoreCase)) return false;
                            if (a.Value != null && a.Value.LiteralValue == null) return false;
                        }
                        for (int i = e.Children.Count - 1; i >= 0; i--) stack.Push(e.Children[i]);
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }

        static bool HasSplat(ElementSyntax e)
        {
            foreach (var a in e.Attributes)
                if (IsSplat(a)) return true;
            return false;
        }

        // ------------------------------------------------------------ 细粒度直绑

        /// <summary>表达式能否生成为直绑：开关开启、不在不安全的循环体内，且直接读取了本组件的 State / Computed 成员。</summary>
        bool CanDirectBind(string code) =>
            _options.DirectBindings && _noBindDepth == 0 && (_reactiveMembers.Count > 0 || _reactivePropertyMembers.Count > 0)
            && code.IndexOf("await", StringComparison.Ordinal) < 0 && code.IndexOf("stackalloc", StringComparison.Ordinal) < 0
            && ReadsReactiveMember(code);

        bool CanDirectBind(AttributeValueSyntax value)
        {
            if (value.LiteralValue != null || !_options.DirectBindings || _noBindDepth != 0 || _currentHasSplat || (_reactiveMembers.Count == 0 && _reactivePropertyMembers.Count == 0)) return false;
            bool reads = false;
            foreach (var p in value.Parts)
            {
                if (p is not ExpressionSyntax x) continue;
                if (x.Code.IndexOf("await", StringComparison.Ordinal) >= 0 || x.Code.IndexOf("stackalloc", StringComparison.Ordinal) >= 0) return false;
                reads |= ReadsReactiveMember(x.Code);
            }
            return reads;
        }

        /// <summary>代码中是否有 <c>M.Value</c> / <c>this.M.Value</c>（<c>State&lt;T&gt;</c>/<c>Computed&lt;T&gt;</c>）或直接读取 <c>[State]</c>/<c>[Motion]</c>/<c>[Computed]</c> 属性。</summary>
        bool ReadsReactiveMember(string code)
        {
            int i = 0;
            while (i < code.Length)
            {
                char c = code[i];
                if (!(char.IsLetter(c) || c == '_' || c == '@'))
                {
                    i++;
                    continue;
                }
                int start = i;
                if (c == '@') i++;
                int nameStart = i;
                while (i < code.Length && (char.IsLetterOrDigit(code[i]) || code[i] == '_')) i++;
                string name = code.Substring(nameStart, i - nameStart);
                bool isCell = name.Length > 0 && _reactiveMembers.Contains(name);
                bool isProp = !isCell && name.Length > 0 && _reactivePropertyMembers.Contains(name);
                if (!isCell && !isProp) continue;
                // 前一个非空白字符是 '.' 时只接受 this.M（其他对象上的同名成员不是本组件的状态）
                int b = start - 1;
                while (b >= 0 && char.IsWhiteSpace(code[b])) b--;
                if (b >= 0 && code[b] == '.')
                {
                    int q = b - 1;
                    while (q >= 0 && char.IsWhiteSpace(code[q])) q--;
                    bool isThis = q >= 3 && string.CompareOrdinal(code, q - 3, "this", 0, 4) == 0
                        && (q < 4 || !(char.IsLetterOrDigit(code[q - 4]) || code[q - 4] == '_' || code[q - 4] == '.' || code[q - 4] == '@'));
                    if (!isThis) continue;
                }
                if (isProp) return true;
                int k = i;
                while (k < code.Length && char.IsWhiteSpace(code[k])) k++;
                if (k >= code.Length || code[k] != '.') continue;
                k++;
                while (k < code.Length && char.IsWhiteSpace(code[k])) k++;
                if (k + 5 <= code.Length && string.CompareOrdinal(code, k, "Value", 0, 5) == 0
                    && (k + 5 == code.Length || !(char.IsLetterOrDigit(code[k + 5]) || code[k + 5] == '_')))
                    return true;
            }
            return false;
        }

        /// <summary><c>&lt;text&gt;@expr&lt;/text&gt;</c>（唯一的子节点是一个读取状态的表达式）生成为文本直绑。</summary>
        bool TryEmitTextBinding(ElementSyntax e, string v)
        {
            ExpressionSyntax? only = null;
            if (!SingleExpressionChild(e.Children, ref only) || only == null || !CanDirectBind(only.Code)) return false;
            var (code, offset) = ExpressionToken(only);
            Mapped($"{UI}DirectBinding.Text({v}, () => (", code, offset, "));");
            return true;
        }

        static bool SingleExpressionChild(IReadOnlyList<SyntaxNode> children, ref ExpressionSyntax? only)
        {
            foreach (var c in children)
            {
                switch (c)
                {
                    case CommentSyntax:
                        break;
                    case TextSyntax t when t.Value.Trim().Length == 0:
                        break;
                    case ExpressionSyntax x:
                        if (only != null) return false;
                        only = x;
                        break;
                    case LineTextSyntax lt:
                        if (!SingleExpressionChild(lt.Children, ref only)) return false;
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }

        // ------------------------------------------------------------ 内联 svg

        /// <summary>
        /// 内联 <c>&lt;svg&gt;…&lt;/svg&gt;</c> → <c>AwAUI.UI.Svg</c>：宿主属性（<see cref="RuntimeElements.IsSvgHostAttribute"/>）与指令属性
        /// 照常落在节点上；其余根属性与整个子树在编译期序列化为 SVG 文本，每个内联 svg 生成一个静态字段，第一次构建时
        /// <c>SvgDocument.Parse</c> 一次，之后各实例共享同一个不可变文档。
        /// 运行时没有动态 SVG：子树中的表达式、控制流、组件、指令属性与含表达式的属性值报 AW4012 错误，此时不设置文档。
        /// 子树中的 <c>&lt;style&gt;</c> 属于文档（由 AwAUI.Svg 应用于文档内部的元素），注释不输出。元素名与属性名按 HTML 解析器对 SVG
        /// 外来内容的规则修正大小写（<c>viewbox</c> → <c>viewBox</c>、<c>lineargradient</c> → <c>linearGradient</c>，见 <see cref="SvgNames"/>）。
        /// 文档用 <c>ImagingSvgImageResolver.DefaultOptions</c> 解析（<c>&lt;image&gt;</c> 的 data: 位图可以显示）。
        /// 需要动态文档时用 <c>&lt;Svg Document="@doc" /&gt;</c>。
        /// </summary>
        string EmitInlineSvg(ElementSyntax e, string v)
        {
            AttributeSyntax? bindEvent = e.FindAttribute("@bind:event");
            var xml = new StringBuilder("<svg");
            bool ok = true;
            foreach (var a in e.Attributes)
            {
                if (IsSplat(a)) continue;
                if (a.IsDirective) EmitDirectiveAttribute(a, v, e.Name, null, null, bindEvent);
                else if (RuntimeElements.IsSvgHostAttribute(a.Name)) EmitIntrinsicAttribute(e.Name, a, v);
                else ok &= AppendSvgAttribute(xml, a);
            }
            EmitElementSplats(e, v);
            if (_scoped) Line($"{v}.__Scope = __StyleScope;");
            ok &= AppendSvgContent(xml, "svg", e.Children);
            if (!ok) return v;
            if (_options.EmitHotReloadHooks)
            {
                Map(e.NameSpan.Start);
                Line($"{v}.Document = {UI}HotReload.SvgDocumentCache.GetOrParse({Literal(xml.ToString())});");
                Hidden();
                return v;
            }
            string field = "__svg" + _svgFields.Count.ToString(CultureInfo.InvariantCulture);
            _svgFields.Add(field);
            Map(e.NameSpan.Start);
            // 与 <img src=svg> 相同的解析选项：<image> 的 data: 位图经 AwAUI.Imaging 解码（UI 引用 Imaging，生成的代码只经由 UI 访问它）
            Line($"{v}.Document = {field} ?? ({field} = global::AwAUI.Svg.SvgDocument.Parse({Literal(xml.ToString())}, global::AwAUI.UI.ImagingSvgImageResolver.DefaultOptions));");
            Hidden();
            return v;
        }

        /// <summary>追加 <c> name="value"</c>（值按 XML 转义）；值含表达式时报 AW4012 并返回 false。</summary>
        bool AppendSvgAttribute(StringBuilder xml, AttributeSyntax a)
        {
            string? value = a.Value == null ? "" : a.Value.LiteralValue;
            if (value == null)
            {
                _diagnostics.Error(DiagnosticCodes.NotSupportedByRuntime, a.Value!.Span,
                    $"内联 <svg> 中的属性 {a.Name} 含表达式：SVG 在编译期序列化为静态文档，运行时不支持动态 SVG（动态内容请改用 <Svg Document=\"@doc\" />）");
                return false;
            }
            xml.Append(' ').Append(SvgNames.Attribute(a.Name)).Append("=\"");
            AppendXmlEscaped(xml, value, attribute: true);
            xml.Append('"');
            return true;
        }

        /// <summary>序列化子节点并闭合 <paramref name="name"/>；遇到动态内容报 AW4012 并返回 false（继续检查以报告全部问题）。</summary>
        bool AppendSvgContent(StringBuilder xml, string name, IReadOnlyList<SyntaxNode> children)
        {
            bool ok = true;
            bool any = false;
            foreach (var c in children)
            {
                switch (c)
                {
                    case CommentSyntax:
                        break;
                    case TextSyntax t:
                        if (t.Value.Length == 0) break;
                        if (!any) xml.Append('>');
                        any = true;
                        AppendXmlEscaped(xml, t.Value, attribute: false);
                        break;
                    case ElementSyntax el when el.ElementKind == ElementKind.Intrinsic:
                    {
                        if (!any) xml.Append('>');
                        any = true;
                        string svgName = SvgNames.Element(el.Name);
                        xml.Append('<').Append(svgName);
                        foreach (var a in el.Attributes)
                        {
                            if (a.IsDirective)
                            {
                                _diagnostics.Error(DiagnosticCodes.NotSupportedByRuntime, a.NameSpan,
                                    $"内联 <svg> 的子元素 <{el.Name}> 上不支持指令属性 {a.FullName}：SVG 内部元素不是运行时元素，没有事件、@key 或 @ref");
                                ok = false;
                                continue;
                            }
                            ok &= AppendSvgAttribute(xml, a);
                        }
                        ok &= AppendSvgContent(xml, svgName, el.Children);
                        break;
                    }
                    case StyleBlockSyntax st when st.IsSvg:
                    {
                        // 文档内部的 <style>（AwAUI.Svg 应用于文档中的元素）；内容按 XML 文本转义
                        if (!any) xml.Append('>');
                        any = true;
                        xml.Append("<style");
                        foreach (var a in st.Attributes)
                            if (!a.IsDirective && a.Name != "global") ok &= AppendSvgAttribute(xml, a);
                        xml.Append('>');
                        AppendXmlEscaped(xml, _options.MinifyCss ? CssMinifier.Minify(st.Content) : st.Content, attribute: false);
                        xml.Append("</style>");
                        break;
                    }
                    default:
                    {
                        string what = c is ElementSyntax comp ? $"组件 <{comp.Name}>" : c is ExpressionSyntax ? "表达式" : "控制流或代码块";
                        _diagnostics.Error(DiagnosticCodes.NotSupportedByRuntime, c is ElementSyntax ce ? ce.NameSpan : c.Span,
                            $"内联 <svg> 中不能使用{what}：SVG 在编译期序列化为静态文档（动态内容请改用 <Svg Document=\"@doc\" />）");
                        ok = false;
                        break;
                    }
                }
            }
            if (any) xml.Append("</").Append(name).Append('>');
            else xml.Append("/>");
            return ok;
        }

        static void AppendXmlEscaped(StringBuilder xml, string text, bool attribute)
        {
            foreach (char ch in text)
            {
                switch (ch)
                {
                    case '&': xml.Append("&amp;"); break;
                    case '<': xml.Append("&lt;"); break;
                    case '>': xml.Append("&gt;"); break;
                    case '"' when attribute: xml.Append("&quot;"); break;
                    case '\n' when attribute: xml.Append("&#10;"); break;
                    case '\r' when attribute: xml.Append("&#13;"); break;
                    case '\t' when attribute: xml.Append("&#9;"); break;
                    default: xml.Append(ch); break;
                }
            }
        }

        void EmitIntrinsicAttribute(string element, AttributeSyntax a, string v)
        {
            var attr = RuntimeElements.Attribute(element, a.Name);
            if (attr == null) return; // 未知属性：AW4003 已报告
            EmitRuntimeAttribute(element, a, attr, v);
        }

        void EmitRuntimeAttribute(string element, AttributeSyntax a, RuntimeAttr attr, string v)
        {
            var value = a.Value;
            int mapStart = _sb.Length;
            _attributeDepth++;
            try
            {
            switch (attr.Kind)
            {
                case RuntimeAttrKind.PassThrough:
                {
                    if (attr.Unsupported)
                        _diagnostics.Warning(DiagnosticCodes.NotSupportedByRuntime, a.NameSpan,
                            $"属性 {a.Name} 的行为尚未被运行时（AwAUI.UI）实现，只作为自定义属性写入（CSS 属性选择器可见）");
                    IntrinsicElements.TryGetAttribute(element, a.Name, out var grammar);
                    string key = $"{v}.Attributes[{Literal(a.Name)}] = ";
                    if (grammar?.Type == AttributeValueType.Boolean)
                    {
                        // HTML 式布尔属性：存在即为真（空串），false 时不写
                        string? literal = value?.LiteralValue?.Trim();
                        if (value == null || literal == "true" || literal == "" || literal == a.Name)
                            AttrLine(a, key + "\"\";");
                        else if (literal == "false")
                            break;
                        else
                        {
                            var code = CodeValue(value);
                            Mapped(key + "(", code.Text, code.Offset, ") ? \"\" : null;", a.Span.Start);
                        }
                    }
                    else if (value == null)
                        AttrLine(a, key + "\"\";");
                    else if (value.LiteralValue is { } lit)
                        AttrLine(a, key + Literal(lit) + ";");
                    else if (grammar is { Type: AttributeValueType.Enum } && IsTrueFalseEnum(grammar) && SingleExpression(value) is { } boolish)
                    {
                        // 取值为 true / false 的枚举属性（draggable）：表达式可以是 bool，按 HTML 关键字写成小写的 "true" / "false"
                        Mapped(key + "global::System.Convert.ToString((object)(", boolish.Code, boolish.CodeSpan.Start,
                            "), global::System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();", a.Span.Start);
                    }
                    else
                        EmitStringConcat(a, key, value, ";");
                    break;
                }
                case RuntimeAttrKind.String:
                case RuntimeAttrKind.Class:
                    if (value == null) AttrLine(a, $"{v}.{attr.Member} = \"\";");
                    else if ((attr.Member == "Class" || attr.Member == "Style") && CanDirectBind(value))
                        EmitBoundStyleProp(a, value, v, attr.Member);
                    else EmitStringProp(a, value, v + "." + attr.Member);
                    break;
                case RuntimeAttrKind.Int:
                {
                    if (value?.LiteralValue is { } lit)
                    {
                        AttrLine(a, int.TryParse(lit.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n)
                            ? $"{v}.{attr.Member} = {n.ToString(CultureInfo.InvariantCulture)};"
                            : $"{v}.{attr.Member} = 0;"); // AW4004 已报告
                    }
                    else if (value != null)
                    {
                        var code = CodeValue(value);
                        Mapped($"{v}.{attr.Member} = ", code.Text, code.Offset, ";", a.Span.Start);
                    }
                    break;
                }
                case RuntimeAttrKind.Number:
                {
                    if (value?.LiteralValue is { } lit)
                    {
                        // 无法转换的字面量已由 AW4004 报告
                        if (double.TryParse(lit.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && !double.IsNaN(d) && !double.IsInfinity(d))
                            AttrLine(a, $"{v}.{attr.Member} = {FloatLiteral(d)};");
                    }
                    else if (value != null)
                    {
                        var code = CodeValue(value);
                        Mapped($"{v}.{attr.Member} = ", code.Text, code.Offset, ";", a.Span.Start);
                    }
                    break;
                }
                case RuntimeAttrKind.Bool:
                {
                    string? lit = value?.LiteralValue?.Trim();
                    if (value == null || lit == "" || lit == "true" || lit == a.Name)
                        AttrLine(a, $"{v}.{attr.Member} = true;");
                    else if (lit == "false")
                        AttrLine(a, $"{v}.{attr.Member} = false;");
                    else if (lit == null)
                    {
                        var code = CodeValue(value!);
                        Mapped($"{v}.{attr.Member} = ", code.Text, code.Offset, ";", a.Span.Start);
                    }
                    break; // 其他字面量：AW4004 已报告
                }
                case RuntimeAttrKind.Role:
                {
                    if (value?.LiteralValue is { } lit)
                    {
                        string? member = RuntimeElements.RoleMember(lit);
                        if (member == null)
                        {
                            string? near = MarkupValidator.Nearest(lit.Trim(), RuntimeElements.RoleNames);
                            _diagnostics.Error(DiagnosticCodes.InvalidAttributeValue, value.Span,
                                $"未知的无障碍角色 \"{lit}\"" + (near != null ? $"，是否是 \"{near}\"？" : ""));
                            break;
                        }
                        AttrLine(a, $"{v}.Role = {UI}Role.{member};");
                    }
                    else if (value != null)
                    {
                        var code = CodeValue(value);
                        Mapped($"{v}.Role = ", code.Text, code.Offset, ";", a.Span.Start);
                    }
                    break;
                }
            }
            }
            finally
            {
                _attributeDepth--;
                // 名称映射：透传属性写到 Attributes["name"]，其余写到运行时成员
                string token = attr.Kind == RuntimeAttrKind.PassThrough ? a.Name : attr.Member;
                RecordToken(mapStart, token, a.NameSpan, SourceMappingKind.AttributeName, a.Name);
            }
        }

        /// <summary><c>float</c> 常量的 C# 写法；超出 <c>float</c> 范围时钳制到最大有限值（字面量本身会是编译错误）。</summary>
        static string FloatLiteral(double d)
        {
            float f = (float)Math.Max(-float.MaxValue, Math.Min(float.MaxValue, d));
            return f.ToString("R", CultureInfo.InvariantCulture) + "f";
        }

        /// <summary>字符串类属性：单一表达式直接赋值（类型交给 C# 检查），字面量为字符串字面量，混合时拼接。</summary>
        void EmitStringProp(AttributeSyntax a, AttributeValueSyntax value, string target)
        {
            if (value.LiteralValue is { } lit)
            {
                AttrLine(a, $"{target} = {Literal(lit)};");
            }
            else if (SingleExpression(value) is { } e)
            {
                var (code, offset) = ExpressionToken(e);
                Mapped(target + " = ", code, offset, ";");
            }
            else
            {
                EmitStringConcat(a, target + " = ", value, ";");
            }
        }

        /// <summary>
        /// <c>class</c> / <c>style</c> 的细粒度直绑：表达式在绑定自己的追踪帧中求值，依赖的状态变化时只改写该元素。
        /// 经 <c>ClassValue</c> / <c>StyleValue</c> 转换，接受的表达式类型与普通赋值完全相同。
        /// </summary>
        void EmitBoundStyleProp(AttributeSyntax a, AttributeValueSyntax value, string v, string member)
        {
            string valueType = member == "Class" ? "ClassValue" : "StyleValue";
            string prefix = $"{v}.Bind{member} = () => (({UI}{valueType})(";
            if (SingleExpression(value) is { } e)
            {
                var (code, offset) = ExpressionToken(e);
                Mapped(prefix, code, offset, ")).Text;");
            }
            else
                EmitStringConcat(a, prefix, value, ")).Text;");
        }

        void EmitStringConcat(AttributeSyntax a, string prefix, AttributeValueSyntax value, string suffix)
        {
            if (_sourceMappings == null || value.Parts.Count == 0)
            {
                AttrLine(a, prefix + StringValue(value) + suffix);
                return;
            }

            var sb = new StringBuilder();
            var exprMaps = new List<(TextSpan AwauiSpan, int RelStart, int Length)>();
            sb.Append(prefix);
            int partIndex = 0;
            if (value.Parts[0] is ExpressionSyntax)
            {
                sb.Append("\"\"");
                partIndex++;
            }
            foreach (var p in value.Parts)
            {
                if (partIndex > 0) sb.Append(" + ");
                if (p is AttributeLiteralSyntax l)
                {
                    sb.Append(Literal(l.Value));
                }
                else if (p is ExpressionSyntax e)
                {
                    var (code, offset) = ExpressionToken(e);
                    sb.Append('(');
                    int relStart = sb.Length;
                    sb.Append(code);
                    if (offset >= 0 && code.Length > 0)
                        exprMaps.Add((new TextSpan(offset, code.Length), relStart, code.Length));
                    sb.Append(')');
                }
                partIndex++;
            }
            sb.Append(suffix);

            Map(a.Span.Start);
            int lineStart = _sb.Length;
            Line(sb.ToString());
            int contentStart = lineStart + _indent * 4;
            for (int i = 0; i < exprMaps.Count; i++)
            {
                var m = exprMaps[i];
                Record(m.AwauiSpan, contentStart + m.RelStart, m.Length, SourceMappingKind.AttributeValueExpression);
            }
            Hidden();
        }

        // ------------------------------------------------------------ 组件

        string? EmitComponent(ElementSyntax e, bool isRoot = false)
        {
            ComponentInfo? info = _options.Catalog?.Resolve(CatalogKey(e), _scope);
            if (info?.HelperMethod is { } helper)
                return EmitHelperCall(e, info, helper, isRoot);
            string typeName = info != null ? "global::" + info.FullName : e.Name;
            string type = typeName + (e.TypeArguments != null ? "<" + e.TypeArguments + ">" : "");
            string v = Next("__n");
            int creationStart = _sb.Length;
            Mapped($"var {v} = new", " " + type + "()", e.NameSpan.Start - 1, ";", record: false);
            RecordElementName(creationStart, e, typeName);

            AttributeSyntax? bindEvent = e.FindAttribute("@bind:event");
            bool element = info != null && info.IsElement;
            bool savedSplat = _currentHasSplat;
            _currentHasSplat = HasSplat(e);
            string? capture = info?.CaptureUnmatchedProp;
            string? captured = null; // 收集未匹配属性的 AttributeDictionary 变量
            if (capture != null)
            {
                // 先写入全部展开值，再写显式属性：与元素上的展开相同，显式属性优先（与位置无关），class / style 拼接
                foreach (var a in e.Attributes)
                {
                    if (IsSplat(a)) TryCapture(a, v, info!, ref captured);
                    else if (IsCaptureProp(a, capture) && a.Value != null && a.Value.Parts.Count > 0)
                    {
                        // 显式传入捕获 Prop 本身（包装组件转发 Rest="@Rest"）：与展开值相同，先写入，否则最后整体赋值时会被覆盖
                        var forwarded = CodeValue(a.Value);
                        EnsureCaptured(v, ref captured);
                        Mapped($"{captured}.AddRange(((", forwarded.Text, forwarded.Offset, "))" + SplatSuppression + ");", a.Span.Start,
                            kind: SourceMappingKind.AttributeValueExpression);
                    }
                }
            }
            string tagKey = CatalogKey(e);
            foreach (var a in e.Attributes)
            {
                if (element && IsSplat(a)) continue; // 元素描述类型：写完显式属性之后再展开
                if (capture != null && (IsSplat(a) || (IsCaptureProp(a, capture) && a.Value != null && a.Value.Parts.Count > 0))) continue; // 已在上面写入
                if (capture != null && TryCapture(a, v, info!, ref captured)) continue;
                if (a.IsDirective)
                {
                    EmitDirectiveAttribute(a, v, null, tagKey, info, bindEvent);
                    continue;
                }
                EmitComponentAttribute(a, v, info);
            }
            if (captured != null) Line($"{v}.{capture} = {captured};");
            _currentHasSplat = savedSplat;
            if (element) EmitElementSplats(e, v);
            if (_scoped && element) Line($"{v}.__Scope = __StyleScope;");

            // 具名插槽：子标签名与组件的 Slot / Template 属性同名
            var rest = new List<SyntaxNode>();
            foreach (var c in e.Children)
            {
                PropInfo? slot = info != null && c is ElementSyntax ce && ce.ElementKind == ElementKind.Component ? info.FindProp(ce.Name) : null;
                if (slot != null && (slot.Kind == PropKind.Slot || slot.Kind == PropKind.Template))
                    EmitSlot((ElementSyntax)c, slot, v);
                else
                    rest.Add(c);
            }
            EmitChildren(e, v, rest);
            return v;
        }

        // ------------------------------------------------------------ Node 辅助方法容器标签（Issue #309）

        string? EmitHelperCall(ElementSyntax e, ComponentInfo info, HelperMethodInfo helper, bool isRoot)
        {
            var overload = SelectHelperOverload(e, helper.Overloads);
            var attrBindings = new List<(AttributeSyntax Attr, HelperParamInfo? Param)>();
            var boundParams = new HashSet<string>(StringComparer.Ordinal);
            AttributeSyntax? keyAttr = null;
            AttributeSyntax? refAttr = null;

            foreach (var a in e.Attributes)
            {
                if (a.IsDirective)
                {
                    if (a.Name == "key" && a.Parameter == null)
                    {
                        keyAttr = a;
                        continue;
                    }
                    if (a.Name == "ref" && a.Parameter == null)
                    {
                        var refParam = MatchHelperParam(overload, "ref", boundParams);
                        if (refParam != null)
                        {
                            boundParams.Add(refParam.Name);
                            attrBindings.Add((a, refParam));
                        }
                        else
                        {
                            refAttr = a;
                        }
                        continue;
                    }
                    if (a.Parameter == null && a.Name.StartsWith("on", StringComparison.Ordinal) && a.Name.Length > 2)
                    {
                        string evt = a.Name.Substring(2);
                        var known = RuntimeElements.AnyEvent(evt);
                        var evtParam = MatchHelperParam(overload, known?.Member ?? ("On" + Pascal(evt)), boundParams)
                            ?? MatchHelperParam(overload, a.Name, boundParams);
                        if (evtParam != null)
                        {
                            boundParams.Add(evtParam.Name);
                            attrBindings.Add((a, evtParam));
                            continue;
                        }
                    }
                    // 其他指令属性若未匹配参数则忽略/交给后续诊断
                    continue;
                }

                var matched = MatchHelperParam(overload, a.Name, boundParams);
                if (matched != null) boundParams.Add(matched.Name);
                attrBindings.Add((a, matched));
            }

            // 具名插槽与模板参数（子标签名匹配 Slot / Template 参数）
            var slotArgs = new List<(HelperParamInfo Param, string Expr)>();
            var rest = new List<SyntaxNode>();
            foreach (var c in e.Children)
            {
                HelperParamInfo? slotParam = c is ElementSyntax ce && ce.ElementKind == ElementKind.Component
                    ? MatchHelperSlotParam(overload, ce.Name, boundParams)
                    : null;
                if (slotParam != null)
                {
                    boundParams.Add(slotParam.Name);
                    slotArgs.Add((slotParam, EmitHelperSlotValue((ElementSyntax)c, slotParam)));
                }
                else
                {
                    rest.Add(c);
                }
            }

            // 默认子节点容器参数
            HelperParamInfo? childrenParam = FindHelperChildrenParam(overload, boundParams);
            string? childrenArgExpr = null;
            if (rest.Count > 0)
            {
                string list = Next("__c");
                int cap = StaticChildCapacity(rest);
                Line(cap > 0 ? $"var {list} = new {UI}NodeList({cap});" : $"var {list} = new {UI}NodeList();");
                EmitNodes(rest, list);
                if (childrenParam != null)
                {
                    boundParams.Add(childrenParam.Name);
                    childrenArgExpr = FormatHelperChildrenExpr(list, childrenParam.ChildrenKind);
                }
            }
            else if (childrenParam != null && !childrenParam.HasDefaultValue && !childrenParam.IsParams)
            {
                boundParams.Add(childrenParam.Name);
                childrenArgExpr = FormatEmptyHelperChildrenExpr(childrenParam.ChildrenKind);
            }

            // 为每个实参准备（参数名、表达式、映射位置）
            var args = new List<(string? ParamName, string Expr, int Offset, int FallbackOffset, AttributeSyntax? Attr, string? AttrMember)>();
            foreach (var (a, param) in attrBindings)
            {
                string? paramName = param != null ? ComponentGlueEmitter.Escape(param.Name) : (a.IsDirective ? null : ComponentGlueEmitter.Escape(a.Name));
                var (expr, offset) = BuildHelperAttrArg(a, param);
                args.Add((paramName, expr, offset, a.Span.Start, a, param?.Name ?? a.Name));
            }
            foreach (var (param, expr) in slotArgs)
                args.Add((ComponentGlueEmitter.Escape(param.Name), expr, -1, -1, null, null));
            if (childrenParam != null && childrenArgExpr != null)
                args.Add((ComponentGlueEmitter.Escape(childrenParam.Name), childrenArgExpr, -1, -1, null, null));

            string v = Next("__n");
            string callName = helper.CallExpression + (e.TypeArguments != null ? "<" + e.TypeArguments + ">" : "");
            int creationStart = _sb.Length;
            if (args.Count == 0)
            {
                Mapped($"var {v} = ", callName + "()", e.NameSpan.Start, ";", record: false);
            }
            else if (!_lines)
            {
                var callSb = new StringBuilder($"var {v} = {callName}(");
                for (int i = 0; i < args.Count; i++)
                {
                    if (i > 0) callSb.Append(", ");
                    var arg = args[i];
                    if (arg.ParamName != null) callSb.Append(arg.ParamName).Append(": ");
                    callSb.Append(arg.Expr);
                }
                callSb.Append(");");
                Line(callSb.ToString());
            }
            else
            {
                Mapped($"var {v} = ", callName + "(", e.NameSpan.Start, "", record: false);
                _indent++;
                for (int i = 0; i < args.Count; i++)
                {
                    var arg = args[i];
                    string sep = i + 1 < args.Count ? "," : ");";
                    string prefix = arg.ParamName != null ? arg.ParamName + ": " : "";
                    int argStart = _sb.Length;
                    _attributeDepth++;
                    try
                    {
                        if (arg.Offset >= 0)
                            Mapped(prefix, arg.Expr, arg.Offset, sep, arg.FallbackOffset);
                        else if (arg.FallbackOffset >= 0)
                        {
                            Map(arg.FallbackOffset);
                            Line(prefix + arg.Expr + sep);
                            Hidden();
                        }
                        else
                        {
                            Line(prefix + arg.Expr + sep);
                        }
                    }
                    finally
                    {
                        _attributeDepth--;
                        if (arg.Attr != null && arg.AttrMember != null)
                            RecordToken(argStart, arg.AttrMember, arg.Attr.NameSpan, SourceMappingKind.AttributeName, arg.Attr.FullName);
                    }
                }
                _indent--;
            }
            RecordElementName(creationStart, e, helper.CallExpression);

            if (keyAttr != null && keyAttr.Value != null && keyAttr.Value.Parts.Count > 0)
            {
                var code = CodeValue(keyAttr.Value);
                string trimmed = code.Text.Trim();
                if (trimmed == "null" || trimmed == "default")
                    Mapped($"if ({v} != null) {v}.Key = ", code.Text, code.Offset, ";", keyAttr.Span.Start);
                else
                    Mapped($"if ({v} != null) {v}.Key = {UI}Node.KeyOf(", code.Text, code.Offset, ");", keyAttr.Span.Start);
            }
            if (refAttr != null && refAttr.Value != null && refAttr.Value.Parts.Count > 0)
            {
                var code = CodeValue(refAttr.Value);
                if (overload.ReturnsElement)
                {
                    Mapped($"if ({v} != null) {v}.Ref = ", code.Text, code.Offset, ";", refAttr.Span.Start);
                }
                else
                {
                    _diagnostics.Error(DiagnosticCodes.NotSupportedByRuntime, refAttr.NameSpan,
                        $"@ref：辅助方法 {helper.CallExpression} 返回非元素节点，且没有名为 ref 的参数");
                }
            }
            if (_scoped && overload.ReturnsElement) Line($"if ({v} != null) {v}.__Scope = __StyleScope;");
            return isRoot && overload.ReturnsNullable ? $"{v} ?? new {UI}Fragment()" : v;
        }

        HelperOverloadInfo SelectHelperOverload(ElementSyntax e, IReadOnlyList<HelperOverloadInfo> overloads)
        {
            if (overloads.Count == 1) return overloads[0];
            HelperOverloadInfo best = overloads[0];
            int bestScore = int.MaxValue;
            foreach (var ov in overloads)
            {
                int score = ScoreHelperOverload(e, ov);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = ov;
                }
            }
            return best;
        }

        static int ScoreHelperOverload(ElementSyntax e, HelperOverloadInfo ov)
        {
            var bound = new HashSet<string>(StringComparer.Ordinal);
            int unmatchedAttrs = 0;
            foreach (var a in e.Attributes)
            {
                if (a.IsDirective)
                {
                    if ((a.Name == "key" || a.Name == "ref") && a.Parameter == null)
                    {
                        if (a.Name == "ref" && MatchHelperParam(ov, "ref", bound) is { } rp) bound.Add(rp.Name);
                        continue;
                    }
                    if (a.Parameter == null && a.Name.StartsWith("on", StringComparison.Ordinal) && a.Name.Length > 2)
                    {
                        string evt = a.Name.Substring(2);
                        var known = RuntimeElements.AnyEvent(evt);
                        var ep = MatchHelperParam(ov, known?.Member ?? ("On" + Pascal(evt)), bound)
                            ?? MatchHelperParam(ov, a.Name, bound);
                        if (ep != null) bound.Add(ep.Name);
                        else unmatchedAttrs++;
                    }
                    continue;
                }
                var mp = MatchHelperParam(ov, a.Name, bound);
                if (mp != null) bound.Add(mp.Name);
                else unmatchedAttrs++;
            }

            int restChildren = 0;
            foreach (var c in e.Children)
            {
                if (c is ElementSyntax ce && ce.ElementKind == ElementKind.Component
                    && MatchHelperSlotParam(ov, ce.Name, bound) is { } sp)
                {
                    bound.Add(sp.Name);
                }
                else
                {
                    restChildren++;
                }
            }

            int childrenPenalty = 0;
            var childrenParam = FindHelperChildrenParam(ov, bound);
            if (restChildren > 0)
            {
                if (childrenParam != null) bound.Add(childrenParam.Name);
                else childrenPenalty = 1000;
            }
            else if (childrenParam != null && !childrenParam.HasDefaultValue && !childrenParam.IsParams)
            {
                // 空子节点仍可传入空列表，但优先选择不需要该参数的重载
                bound.Add(childrenParam.Name);
                childrenPenalty = 5;
            }

            int missingRequired = 0;
            int omittedOptional = 0;
            foreach (var p in ov.Parameters)
            {
                if (bound.Contains(p.Name)) continue;
                if (p.HasDefaultValue || p.IsParams) omittedOptional++;
                else missingRequired++;
            }

            int kindTie = childrenParam?.ChildrenKind switch
            {
                HelperChildrenKind.NodeList => 0,
                HelperChildrenKind.NodeEnumerable => 1,
                HelperChildrenKind.NodeArray => 2,
                HelperChildrenKind.Node => 3,
                HelperChildrenKind.Fragment => 4,
                _ => 0,
            };
            return unmatchedAttrs * 10000 + missingRequired * 1000 + childrenPenalty + omittedOptional * 10 + kindTie;
        }

        static HelperParamInfo? MatchHelperParam(HelperOverloadInfo ov, string attrName, HashSet<string> bound)
        {
            // 先精确大小写匹配，再不区分大小写，再按 PascalCase（处理 kebab-case 如 aria-label → ariaLabel / AriaLabel）
            foreach (var p in ov.Parameters)
                if (!bound.Contains(p.Name) && string.Equals(p.Name, attrName, StringComparison.Ordinal)) return p;
            foreach (var p in ov.Parameters)
                if (!bound.Contains(p.Name) && string.Equals(p.Name, attrName, StringComparison.OrdinalIgnoreCase)) return p;
            string pascal = PropertyName(attrName);
            foreach (var p in ov.Parameters)
                if (!bound.Contains(p.Name) && string.Equals(p.Name, pascal, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        static HelperParamInfo? MatchHelperSlotParam(HelperOverloadInfo ov, string tagName, HashSet<string> bound)
        {
            foreach (var p in ov.Parameters)
            {
                if (bound.Contains(p.Name)) continue;
                if (p.ChildrenKind == HelperChildrenKind.None && p.Kind != PropKind.Template) continue;
                if (string.Equals(p.Name, tagName, StringComparison.OrdinalIgnoreCase)) return p;
            }
            return null;
        }

        static HelperParamInfo? FindHelperChildrenParam(HelperOverloadInfo ov, HashSet<string> bound)
        {
            foreach (var p in ov.Parameters)
                if (!bound.Contains(p.Name) && p.IsParams && p.ChildrenKind != HelperChildrenKind.None) return p;
            foreach (var p in ov.Parameters)
            {
                if (bound.Contains(p.Name) || p.ChildrenKind == HelperChildrenKind.None) continue;
                if (string.Equals(p.Name, "children", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(p.Name, "childContent", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(p.Name, "content", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(p.Name, "child", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(p.Name, "body", StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            for (int i = ov.Parameters.Count - 1; i >= 0; i--)
            {
                var p = ov.Parameters[i];
                if (!bound.Contains(p.Name) && p.ChildrenKind != HelperChildrenKind.None) return p;
            }
            return null;
        }

        string EmitHelperSlotValue(ElementSyntax slotElement, HelperParamInfo param)
        {
            if (param.Kind == PropKind.Template)
            {
                string context = "context";
                if (slotElement.FindAttribute("Context") is { } ctx)
                {
                    string? name = ctx.Value?.LiteralText?.Trim();
                    if (name != null && MarkupValidator.IsValidClassName(name))
                        context = name;
                    else
                        _diagnostics.Error(DiagnosticCodes.InvalidAttributeValue, ctx.Value?.Span ?? ctx.NameSpan,
                            "模板的 Context 必须是一个 C# 标识符（lambda 参数名），如 Context=\"item\"");
                }
                string fn = Next("__fn");
                string frag = Next("__t");
                int fragCap = StaticChildCapacity(slotElement.Children);
                string delegateType = param.TypeName ?? $"global::System.Func<object, {UI}Node>";
                Line($"{delegateType} {fn} = {context} =>");
                Line("{");
                _indent++;
                Line(fragCap > 0 ? $"var {frag} = new {UI}NodeList({fragCap});" : $"var {frag} = new {UI}NodeList();");
                EmitNodes(slotElement.Children, frag);
                Line($"return new {UI}Fragment({frag});");
                _indent--;
                Line("};");
                return fn;
            }

            string list = Next("__s");
            int cap = StaticChildCapacity(slotElement.Children);
            Line(cap > 0 ? $"var {list} = new {UI}NodeList({cap});" : $"var {list} = new {UI}NodeList();");
            EmitNodes(slotElement.Children, list);
            return FormatHelperChildrenExpr(list, param.ChildrenKind);
        }

        static string FormatHelperChildrenExpr(string listVar, HelperChildrenKind kind) => kind switch
        {
            HelperChildrenKind.NodeArray => $"{listVar}.ToArray()",
            HelperChildrenKind.Node => $"{listVar}.Count == 1 ? {listVar}[0] : new {UI}Fragment({listVar})",
            HelperChildrenKind.Fragment => $"new {UI}Fragment({listVar})",
            _ => listVar,
        };

        static string FormatEmptyHelperChildrenExpr(HelperChildrenKind kind) => kind switch
        {
            HelperChildrenKind.NodeArray => $"global::System.Array.Empty<{UI}Node>()",
            HelperChildrenKind.Node or HelperChildrenKind.Fragment => $"new {UI}Fragment()",
            _ => $"new {UI}NodeList()",
        };

        (string Expr, int Offset) BuildHelperAttrArg(AttributeSyntax a, HelperParamInfo? param)
        {
            if (a.IsDirective && a.Name.StartsWith("on", StringComparison.Ordinal) && a.Name.Length > 2)
            {
                if (a.Value == null || a.Value.Parts.Count == 0) return ("default", -1);
                var code = CodeValue(a.Value);
                string evt = a.Name.Substring(2);
                var known = RuntimeElements.AnyEvent(evt);
                string? args = param != null ? RuntimeElements.EventArgsOfHandlerType(param.TypeName) : known?.ArgsType;
                if (args != null)
                    return ($"{UI}EventHandlers.Wrap<{UI}{args}>({HandlerCacheArgs(args)}{code.Text})", -1);
                return (code.Text, code.Offset);
            }
            if (a.Value == null) return ("true", -1);
            bool isString = param != null ? param.Kind == PropKind.String : IsMixedText(a.Value);
            if (isString)
            {
                if (a.Value.LiteralValue is { } lit) return (Literal(lit), -1);
                if (SingleExpression(a.Value) is { } expr)
                {
                    var (c, off) = ExpressionToken(expr);
                    return (c, off);
                }
                return (StringValue(a.Value), -1);
            }
            var val = CodeValue(a.Value);
            return (val.Text, val.Offset);
        }

        static bool IsSplat(AttributeSyntax a) => a.IsDirective && a.Name == "attributes" && a.Parameter == null;

        /// <summary>
        /// 展开值的实参后缀：<c>Dictionary&lt;string, object&gt;</c> 与参数类型 <c>IEnumerable&lt;KeyValuePair&lt;string, object?&gt;&gt;</c> 只差嵌套的可空注解，
        /// 开启可空时会报 CS8620；用 <c>!</c> 抑制（C# 8 以下没有该运算符，也没有这条警告）。表达式包两层括号：<c>(x)!</c> 会被解析为把 <c>!...</c> 转换为类型 <c>x</c>。
        /// </summary>
        string SplatSuppression => _options.EmitNullableRestore ? "!" : "";

        /// <summary>标签上按名字写出的捕获 Prop 本身（如 <c>Rest="@Rest"</c>）。</summary>
        static bool IsCaptureProp(AttributeSyntax a, string capture) =>
            !a.IsDirective && a.Name.Length > 0 && (char.IsLower(a.Name[0]) ? PropertyName(a.Name) : a.Name) == capture;

        /// <summary>
        /// 元素（内建元素与解析为元素描述类型的大写标签）上的 <c>@attributes="..."</c>：在全部显式属性写完之后调用
        /// <c>ElementNode.MergeAttributes</c>，因此显式属性优先、<c>class</c> / <c>style</c> 拼接（规则见运行时的文档）。
        /// </summary>
        void EmitElementSplats(ElementSyntax e, string v)
        {
            foreach (var a in e.Attributes)
            {
                if (!IsSplat(a) || a.Value == null || a.Value.Parts.Count == 0) continue; // 缺值：AW4004 已报告
                var code = CodeValue(a.Value);
                Mapped($"{v}.MergeAttributes(((", code.Text, code.Offset, "))" + SplatSuppression + ");", a.Span.Start,
                    kind: SourceMappingKind.AttributeValueExpression);
            }
        }

        /// <summary>
        /// 组件有捕获未匹配属性的 Prop（<c>[CaptureUnmatchedAttributes]</c>）时：<c>@attributes</c> 的展开值先按源中的顺序写入一个 <c>AttributeDictionary</c>
        /// （<c>AddRange</c>，同名后写覆盖），再写入小写开头且没有对应 Prop 的普通属性与没有对应 Prop 的 <c>@onxxx</c>（<c>Merge</c>：覆盖展开值，
        /// <c>class</c> / <c>style</c> 接在展开值之后），最后整体赋给该 Prop。返回 true 表示已处理。
        /// </summary>
        bool TryCapture(AttributeSyntax a, string v, ComponentInfo info, ref string? captured)
        {
            string key;
            if (a.IsDirective)
            {
                if (IsSplat(a))
                {
                    if (a.Value == null || a.Value.Parts.Count == 0) return true; // AW4004 已报告
                    var splat = CodeValue(a.Value);
                    EnsureCaptured(v, ref captured);
                    Mapped($"{captured}.AddRange(((", splat.Text, splat.Offset, "))" + SplatSuppression + ");", a.Span.Start,
                        kind: SourceMappingKind.AttributeValueExpression);
                    return true;
                }
                if (a.Parameter != null || !a.Name.StartsWith("on", StringComparison.Ordinal) || a.Name.Length <= 2) return false;
                string evt = a.Name.Substring(2);
                var known = RuntimeElements.AnyEvent(evt);
                if (info.FindProp(known?.Member ?? "On" + Pascal(evt)) != null) return false;
                if (a.Value == null || a.Value.Parts.Count == 0) return true; // AW4004 已报告
                var handler = CodeValue(a.Value);
                EnsureCaptured(v, ref captured);
                key = Literal(a.Name);
                if (known != null)
                    Mapped($"{captured}.Merge({key}, {UI}EventHandlers.Wrap<{UI}{known.ArgsType}>({HandlerCacheArgs(known.ArgsType)}", handler.Text, handler.Offset, "));", a.Span.Start,
                        kind: SourceMappingKind.AttributeValueExpression);
                else
                    Mapped($"{captured}.Merge({key}, ", handler.Text, handler.Offset, ");", a.Span.Start,
                        kind: SourceMappingKind.AttributeValueExpression);
                return true;
            }
            // 大写开头的属性名按 Prop 处理：拼错的 Prop 名由 C# 编译报告，而不是被悄悄收集
            if (a.Name.Length == 0 || !char.IsLower(a.Name[0])) return false;
            if (info.FindProp(PropertyName(a.Name)) != null) return false;
            EnsureCaptured(v, ref captured);
            key = Literal(a.Name);
            var value = a.Value;
            if (value == null)
                AttrLine(a, $"{captured}.Merge({key}, true);"); // HTML 布尔写法
            else if (value.LiteralValue is { } lit)
                AttrLine(a, $"{captured}.Merge({key}, {Literal(lit)});");
            else if (SingleExpression(value) is { } x)
            {
                var (xCode, xOffset) = ExpressionToken(x);
                Mapped($"{captured}.Merge({key}, (", xCode, xOffset, "));", kind: SourceMappingKind.AttributeValueExpression);
            }
            else
                AttrLine(a, $"{captured}.Merge({key}, {StringValue(value)});");
            return true;
        }

        void EnsureCaptured(string v, ref string? captured)
        {
            if (captured != null) return;
            captured = v + "_attrs";
            Line($"var {captured} = new {UI}AttributeDictionary();");
        }

        void EmitComponentAttribute(AttributeSyntax a, string v, ComponentInfo? info)
        {
            bool lower = a.Name.Length > 0 && char.IsLower(a.Name[0]);
            if (info != null && info.IsElement && lower && RuntimeElements.Attribute("", a.Name) is { } runtime)
            {
                // 大写标签解析到的元素描述类型（<Button> → AwAUI.UI.Button）：HTML 式的通用属性按内建元素处理
                EmitRuntimeAttribute("div", a, runtime, v);
                return;
            }
            string member = lower ? PropertyName(a.Name) : a.Name;
            var prop = info?.FindProp(member);
            string target = v + "." + member;
            int mapStart = _sb.Length;
            _attributeDepth++;
            try
            {
                if (a.Value == null)
                {
                    AttrLine(a, $"{target} = true;");
                }
                // 没有目录信息时按命名猜测：小写名称、或字面量与表达式混合的值（"Hi @name"）按字符串
                else if (prop != null ? prop.Kind == PropKind.String : lower || IsMixedText(a.Value))
                {
                    EmitStringProp(a, a.Value, target);
                }
                else
                {
                    var code = CodeValue(a.Value);
                    Mapped(target + " = ", code.Text, code.Offset, ";", a.Span.Start);
                }
            }
            finally
            {
                _attributeDepth--;
                RecordToken(mapStart, member, a.NameSpan, SourceMappingKind.AttributeName, a.Name);
            }
        }

        void EmitSlot(ElementSyntax slotElement, PropInfo slot, string owner)
        {
            if (slot.Kind == PropKind.Slot)
            {
                string list = Next("__s");
                int slotCap = StaticChildCapacity(slotElement.Children);
                Line(slotCap > 0 ? $"var {list} = new {UI}NodeList({slotCap});" : $"var {list} = new {UI}NodeList();");
                EmitNodes(slotElement.Children, list);
                Line($"{owner}.{slot.Name} = {list};");
                return;
            }
            string context = "context";
            if (slotElement.FindAttribute("Context") is { } ctx)
            {
                // 参数名原样写进 lambda：必须是合法的 C# 标识符，否则生成的代码无法解析
                string? name = ctx.Value?.LiteralText?.Trim();
                if (name != null && MarkupValidator.IsValidClassName(name))
                    context = name;
                else
                    _diagnostics.Error(DiagnosticCodes.InvalidAttributeValue, ctx.Value?.Span ?? ctx.NameSpan,
                        "模板的 Context 必须是一个 C# 标识符（lambda 参数名），如 Context=\"item\"");
            }
            string frag = Next("__t");
            int fragCap = StaticChildCapacity(slotElement.Children);
            Line($"{owner}.{slot.Name} = {context} =>");
            Line("{");
            _indent++;
            Line(fragCap > 0 ? $"var {frag} = new {UI}NodeList({fragCap});" : $"var {frag} = new {UI}NodeList();");
            EmitNodes(slotElement.Children, frag);
            Line($"return new {UI}Fragment({frag});");
            _indent--;
            Line("};");
        }

        /// <summary>子节点：先构建到新的 NodeList，再整体赋给 <c>Children</c>（组件的 <c>Children</c> 可能为 null）。</summary>
        void EmitChildren(ElementSyntax e, string v, IReadOnlyList<SyntaxNode> children)
        {
            if (children.Count == 0) return;
            string list = Next("__c");
            int cap = StaticChildCapacity(children);
            Line(cap > 0 ? $"var {list} = new {UI}NodeList({cap});" : $"var {list} = new {UI}NodeList();");
            EmitNodes(children, list);
            Map(e.NameSpan.Start);
            Line($"{v}.Children = {list};");
            Hidden();
        }

        static int StaticChildCapacity(IReadOnlyList<SyntaxNode> nodes)
        {
            int n = 0;
            for (int i = 0; i < nodes.Count; i++)
            {
                switch (nodes[i])
                {
                    case TextSyntax or ExpressionSyntax or ElementSyntax or FragmentSyntax or IfSyntax:
                        n++;
                        break;
                    case LineTextSyntax lt:
                        n += StaticChildCapacity(lt.Children);
                        break;
                    case LoopSyntax:
                        n += 4;
                        break;
                }
            }
            return n;
        }

        // ------------------------------------------------------------ 指令属性

        void EmitDirectiveAttribute(AttributeSyntax a, string v, string? intrinsic, string? componentTagKey, ComponentInfo? info, AttributeSyntax? bindEvent)
        {
            ValueCode? precomputedCode = a.Value != null && a.Value.Parts.Count > 0 ? CodeValue(a.Value) : null;
            bool useComponentSetRef = a.Name == "ref" && intrinsic == null && info != null && !info.IsElement
                && (info.FindProp("Ref") == null
                    || (precomputedCode is { } rc && componentTagKey != null && _componentRefTargets.Contains(ComponentRefSiteKey(componentTagKey, rc.Text.Trim()))));
            string? token = DirectiveToken(a, intrinsic, info, useComponentSetRef);
            int mapStart = _sb.Length;
            _attributeDepth++;
            try
            {
            if (precomputedCode is not { } code) return; // AW4004 已报告
            switch (a.Name)
            {
                case "key":
                {
                    // 整数 Key 走运行时的装箱缓存（Node.KeyOf）；null / default 无法推断类型参数，原样赋值
                    string trimmed = code.Text.Trim();
                    if (trimmed == "null" || trimmed == "default")
                        Mapped($"{v}.Key = ", code.Text, code.Offset, ";", a.Span.Start);
                    else
                        Mapped($"{v}.Key = {UI}Node.KeyOf(", code.Text, code.Offset, ");", a.Span.Start);
                    return;
                }
                case "ref":
                    if (useComponentSetRef)
                    {
                        // 泛型约束失败（CS0311）落在 SetRef 调用名上：先映射属性行，使类型不匹配诊断也精确落回 .awaui
                        Map(a.NameSpan.Start);
                        Mapped($"{UI}Component.SetRef({v}, ", code.Text, code.Offset, ");", a.Span.Start);
                        return;
                    }
                    Mapped($"{v}.Ref = ", code.Text, code.Offset, ";", a.Span.Start);
                    return;
                case "attributes":
                    // 元素上的展开由 EmitElementSplats 在显式属性之后输出；这里只剩没有捕获 Prop 的组件：写入它自己的 Attributes 成员
                    if (ComponentLacks(a, info, "Attributes", "组件的属性透传（组件可以声明 [CaptureUnmatchedAttributes] AttributeDictionary 类型的 Prop）")) return;
                    Mapped($"{v}.Attributes.AddRange(", code.Text, code.Offset, ");", a.Span.Start);
                    return;
                case "bind" when a.Parameter == null:
                {
                    if (intrinsic is not ("input" or "textarea")) return; // AW4009 已报告
                    string evt = bindEvent?.Value?.LiteralValue?.Trim() == "change" ? "OnChange" : "OnInput";
                    EmitBind(a, v, "Value", evt, "__e", "__e.Value", code);
                    return;
                }
                case "bind":
                    return; // @bind:event 已在 @bind 中处理
            }
            if (a.Name.StartsWith("bind-", StringComparison.Ordinal))
            {
                if (a.Parameter != null) return;
                string bound = a.Name.Substring(5);
                if (bound.Length == 0 || intrinsic != null) return; // AW4009 已报告
                EmitBind(a, v, bound, bound + "Changed", "__v", "__v", code);
                return;
            }
            if (!a.Name.StartsWith("on", StringComparison.Ordinal) || a.Name.Length <= 2) return;
            string name = a.Name.Substring(2);
            if (intrinsic != null)
            {
                var evt = RuntimeElements.Event(intrinsic, name);
                if (evt == null)
                {
                    if (IntrinsicElements.IsKnownEvent(name))
                        _diagnostics.Error(DiagnosticCodes.NotSupportedByRuntime, a.NameSpan,
                            $"事件 @{a.Name} 尚未被运行时（AwAUI.UI）实现：<{intrinsic}> 上没有对应的处理器属性");
                    return; // 未知事件：AW4003 已报告
                }
                Mapped($"{v}.{evt.Member} = {UI}EventHandlers.Wrap<{UI}{evt.ArgsType}>({HandlerCacheArgs(evt.ArgsType)}", code.Text, code.Offset, ");", a.Span.Start);
                return;
            }

            // 组件或大写的元素描述类型
            var known = RuntimeElements.AnyEvent(name);
            string member = known?.Member ?? "On" + Pascal(name);
            var prop = info?.FindProp(member);
            string? args = prop != null ? RuntimeElements.EventArgsOfHandlerType(prop.TypeName) : known?.ArgsType;
            if (prop != null && prop.TypeName == null) args = known?.ArgsType;
            if (args != null)
                Mapped($"{v}.{member} = {UI}EventHandlers.Wrap<{UI}{args}>({HandlerCacheArgs(args)}", code.Text, code.Offset, ");", a.Span.Start);
            else
                Mapped($"{v}.{member} = ", code.Text, code.Offset, ";", a.Span.Start);
            }
            finally
            {
                _attributeDepth--;
                if (token != null) RecordToken(mapStart, token, a.NameSpan, SourceMappingKind.AttributeName, a.FullName);
                // 参数本身没有独立的生成记号（如 @bind:event 的 event 只影响选择的事件成员），记录一个零长区间供 IDE 定位
                if (a.ParameterSpan is { } parameterSpan)
                    Record(parameterSpan, _sb.Length, 0, SourceMappingKind.AttributeParameter, a.Parameter);
            }
        }

        /// <summary>指令属性在生成代码中出现的成员名（无独立记号时为 null）。</summary>
        static string? DirectiveToken(AttributeSyntax a, string? intrinsic, ComponentInfo? info, bool useComponentSetRef = false)
        {
            switch (a.Name)
            {
                case "key": return "Key";
                case "ref": return useComponentSetRef ? "SetRef" : "Ref";
                case "attributes": return "Attributes";
                case "bind": return a.Parameter == null ? "Value" : null;
            }
            if (a.Name.StartsWith("bind-", StringComparison.Ordinal) && a.Parameter == null) return a.Name.Substring(5);
            if (!a.Name.StartsWith("on", StringComparison.Ordinal) || a.Name.Length <= 2) return null;
            string name = a.Name.Substring(2);
            if (intrinsic != null) return RuntimeElements.Event(intrinsic, name)?.Member;
            var known = RuntimeElements.AnyEvent(name);
            return known?.Member ?? "On" + Pascal(name);
        }

        /// <summary>
        /// <c>@attributes</c> 用在已解析的组件（不是元素描述类型）上、而组件没有捕获 Prop 或同名成员时：
        /// 报 AW4012 并跳过，而不是生成一句无法编译的赋值。
        /// </summary>
        bool ComponentLacks(AttributeSyntax a, ComponentInfo? info, string member, string feature)
        {
            if (info == null || info.IsElement || info.FindProp(member) != null) return false;
            _diagnostics.Error(DiagnosticCodes.NotSupportedByRuntime, a.NameSpan,
                $"@{a.Name}：{feature}尚未被运行时（AwAUI.UI）实现，组件 {info.FullName} 也没有可写的 {member} 属性");
            return true;
        }

        /// <summary>
        /// <c>@bind</c> 展开：<c>State&lt;T&gt;</c> 目标用 <c>Binding.Get / Binding.Set</c>，其余按可赋值表达式（<c>x = value</c>）。
        /// </summary>
        void EmitBind(AttributeSyntax a, string v, string valueMember, string eventMember, string param, string newValue, ValueCode code)
        {
            string target = code.Text.Trim();
            if (_stateTargets.Contains(target))
            {
                Mapped($"{v}.{valueMember} = {UI}Binding.Get(", code.Text, code.Offset, ");", a.Span.Start);
                Map(a.Span.Start);
                Line($"{v}.{eventMember} = {param} => {UI}Binding.Set({target}, {newValue});");
            }
            else
            {
                Mapped($"{v}.{valueMember} = ", code.Text, code.Offset, ";", a.Span.Start);
                Map(a.Span.Start);
                Line($"{v}.{eventMember} = {param} => {target} = {newValue};");
            }
            Hidden();
        }

        // ------------------------------------------------------------ 值

        /// <summary>
        /// 值同时含有表达式与带文字的字面量（如 <c>"Hi @name"</c>）：只能理解为字符串插值。
        /// 字面量只含运算符、数字与空白时（<c>"@a + 1"</c>）仍按 C# 表达式处理。
        /// </summary>
        static bool IsMixedText(AttributeValueSyntax value)
        {
            bool words = false, expression = false;
            foreach (var p in value.Parts)
            {
                if (p is ExpressionSyntax) expression = true;
                else if (p is AttributeLiteralSyntax l)
                {
                    foreach (char c in l.Value)
                    {
                        if (char.IsLetter(c) || c == '_' || c > 0x7F)
                        {
                            words = true;
                            break;
                        }
                    }
                }
            }
            return words && expression;
        }

        /// <summary>值是两侧只有空白的单一表达式时返回它。</summary>
        static bool IsTrueFalseEnum(IntrinsicAttributeInfo info)
        {
            foreach (var v in info.EnumValues)
                if (v == "true") return true;
            return false;
        }

        static ExpressionSyntax? SingleExpression(AttributeValueSyntax value)
        {
            ExpressionSyntax? found = null;
            foreach (var p in value.Parts)
            {
                if (p is ExpressionSyntax e)
                {
                    if (found != null) return null;
                    found = e;
                }
                else if (p is AttributeLiteralSyntax l && l.Value.Trim().Length > 0) return null;
            }
            return found;
        }

        /// <summary>字符串类别：字面量与表达式拼接。</summary>
        static string StringValue(AttributeValueSyntax value)
        {
            if (value.Parts.Count == 0) return "\"\"";
            var parts = new List<string>();
            if (value.Parts[0] is ExpressionSyntax) parts.Add("\"\""); // 保证按字符串拼接
            foreach (var p in value.Parts)
            {
                if (p is AttributeLiteralSyntax l) parts.Add(Literal(l.Value));
                else if (p is ExpressionSyntax e) parts.Add("(" + ExpressionToken(e).Code + ")");
            }
            return string.Join(" + ", parts);
        }

        /// <summary>表达式类别：单一表达式，或引号内的原文整体作为 C# 表达式（字面量不解码实体）。</summary>
        static ValueCode CodeValue(AttributeValueSyntax value)
        {
            if (SingleExpression(value) is { } e)
            {
                var (expressionCode, offset) = ExpressionToken(e);
                return new ValueCode(expressionCode, offset);
            }
            if (value.Parts.Count == 1 && value.Parts[0] is AttributeLiteralSyntax only)
            {
                string text = only.Text;
                int lead = 0;
                while (lead < text.Length && char.IsWhiteSpace(text[lead])) lead++;
                string trimmed = text.Trim();
                return trimmed.Length == 0 ? new ValueCode("default", -1) : new ValueCode(trimmed, only.Span.Start + lead);
            }
            var sb = new StringBuilder();
            foreach (var p in value.Parts)
            {
                if (p is AttributeLiteralSyntax l) sb.Append(l.Text);
                else if (p is ExpressionSyntax x) sb.Append('(').Append(ExpressionToken(x).Code).Append(')');
            }
            string code = sb.ToString().Trim();
            return new ValueCode(code.Length == 0 ? "default" : code, -1);
        }

        // ------------------------------------------------------------ 输出工具

        string Next(string prefix) => prefix + (_counter++).ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// 事件处理器的缓存字段（见 <c>EventHandlers.Wrap(handler, ref lastSource, ref lastResult)</c>）：每个发射点一对实例字段，
        /// 源处理器与上次相等时复用上次的包装，避免每次 Build 都分配包装闭包。返回调用开头的两个 ref 参数。
        /// </summary>
        string HandlerCacheArgs(string argsType)
        {
            string id = _handlerFields.Count.ToString(CultureInfo.InvariantCulture);
            string source = "__hs" + id, result = "__hr" + id;
            _handlerFields.Add((source, result, argsType));
            return $"ref {source}, ref {result}, ";
        }

        void Line(string text)
        {
            if (text.Length > 0)
                for (int i = 0; i < _indent; i++) _sb.Append("    ");
            _sb.Append(text).Append('\n');
        }

        void Raw(string text) => _sb.Append(text).Append('\n');

        void Map(int offset)
        {
            if (!_lines) return;
            int line = _source.GetLinePosition(offset).Line;
            // #line 的文件名不是普通字符串字面量：C# 不处理其中的转义（\ 原样保留），所以按原文写入
            Raw($"#line {line.ToString(CultureInfo.InvariantCulture)} \"{_linePath}\"");
        }

        void Hidden()
        {
            if (_lines) Raw("#line hidden");
        }

        /// <summary>
        /// C# 10 增强型 <c>#line (l1,c1)-(l2,c2) offset "file"</c>。offset 为映射区在生成行中的 1-based 起始列，
        /// 即补齐空格数 + 1；Roslyn 把生成列 offset 起的内容依次映射到源区间，因此起始列与区间长度都精确。
        /// </summary>
        void EnhancedMap(TextSpan sourceSpan, int padding)
        {
            var start = _source.GetLinePosition(sourceSpan.Start);
            // Roslyn 的结束列为映射区间最后一个字符所在列（闭区间右端），而非 span.End 的列；
            // span.End 是排他的，落在最后一个字符之后，直接使用会多出一列。
            int endOffset = sourceSpan.End > sourceSpan.Start ? sourceSpan.End - 1 : sourceSpan.Start;
            var end = _source.GetLinePosition(endOffset);
            Raw($"#line ({start.Line.ToString(CultureInfo.InvariantCulture)},{start.Column.ToString(CultureInfo.InvariantCulture)})"
                + $"-({end.Line.ToString(CultureInfo.InvariantCulture)},{Math.Max(1, end.Column).ToString(CultureInfo.InvariantCulture)})"
                + $" {(padding + 1).ToString(CultureInfo.InvariantCulture)} \"{_linePath}\"");
        }

        /// <summary>整行映射到属性所在的行（值由多段拼成、无法逐列对齐时）。</summary>
        void AttrLine(AttributeSyntax a, string text)
        {
            int start = _sb.Length;
            Map(a.Span.Start);
            Line(text);
            Hidden();
            if (a.Value != null) RecordValueExpressions(start, a.Value);
        }

        /// <summary>
        /// 输出 <c>prefix code suffix</c>，并把 <paramref name="code"/> 映射到源中的 <paramref name="codeOffset"/>：
        /// 有 <c>#line</c> 时前缀单独成行（处于 hidden 区），代码另起一行并用空格补齐到源中的列，
        /// 因此 C# 的诊断与断点精确落在 <c>.awaui</c> 的行列上。<paramref name="codeOffset"/> 为 -1 时整行映射到 <paramref name="fallbackOffset"/>。
        /// <paramref name="record"/> 为 false 时只输出不记录映射（如组件的类型名，另行按元素名记录）。
        /// </summary>
        void Mapped(string prefix, string code, int codeOffset, string suffix, int fallbackOffset = -1,
            SourceMappingKind? kind = null, bool record = true)
        {
            var mapKind = kind ?? (_attributeDepth > 0 ? SourceMappingKind.AttributeValueExpression : SourceMappingKind.Expression);
            if (!_lines)
            {
                bool space = prefix.Length > 0 && !prefix.EndsWith("(", StringComparison.Ordinal) && !prefix.EndsWith(" ", StringComparison.Ordinal)
                    && code.Length > 0 && !code.StartsWith(" ", StringComparison.Ordinal);
                string text = space ? prefix + " " + code + suffix : prefix + code + suffix;
                int lineStart = _sb.Length;
                Line(text);
                if (record && codeOffset >= 0 && code.Length > 0)
                    Record(new TextSpan(codeOffset, code.Length), lineStart + _indent * 4 + prefix.Length + (space ? 1 : 0),
                        code.Length, mapKind);
                return;
            }
            if (codeOffset < 0)
            {
                Map(fallbackOffset < 0 ? 0 : fallbackOffset);
                Line(prefix + code + suffix);
                Hidden();
                return;
            }
            if (prefix.Length > 0) Line(prefix);
            if (_enhanced && code.Length > 0)
            {
                // 先写指令，再补齐空格：offset 描述的是下一行（代码行）中映射区的 1-based 起始列
                int enhancedPadding = PaddingFor(codeOffset, code);
                EnhancedMap(new TextSpan(codeOffset, code.Length), enhancedPadding);
                if (enhancedPadding > 0) _sb.Append(' ', enhancedPadding);
                int enhancedStart = _sb.Length;
                _sb.Append(code).Append(suffix).Append('\n');
                if (record) Record(new TextSpan(codeOffset, code.Length), enhancedStart, code.Length, mapKind);
                Hidden();
                return;
            }
            Map(codeOffset);
            Pad(codeOffset, code);
            int generatedStart = _sb.Length;
            _sb.Append(code).Append(suffix).Append('\n');
            if (record && code.Length > 0) Record(new TextSpan(codeOffset, code.Length), generatedStart, code.Length, mapKind);
            Hidden();
        }

        /// <summary>
        /// 用空格补齐到源中的列，返回补齐的空格数。超长的行不补齐（只保证行号正确）：否则整个文件写在一行时，
        /// 每个片段都要补齐到 O(n) 列，输出变成二次方。
        /// </summary>
        int Pad(int offset, string code)
        {
            int count = PaddingFor(offset, code);
            _sb.Append(' ', count);
            return count;
        }

        /// <summary>补齐空格数；不实际写入（增强型 <c>#line</c> 需要先知道 offset 再写代码行）。</summary>
        int PaddingFor(int offset, string code)
        {
            if (code.Length > 0 && (code[0] == '\n' || code[0] == '\r')) return 0; // 首行为空，无需对齐
            int column = _source.GetLinePosition(offset).Column;
            return column - 1 <= MaxPadding ? column - 1 : 0;
        }

        /// <summary>原样输出一段源代码（<c>@code</c>、代码体中的语句），首行补齐到源中的列。</summary>
        void MappedRaw(string code, int offset)
        {
            int start;
            if (!_lines)
            {
                start = _sb.Length;
                _sb.Append(code).Append('\n');
            }
            else
            {
                Map(offset);
                Pad(offset, code);
                start = _sb.Length;
                _sb.Append(code).Append('\n');
                Hidden();
            }
            if (code.Length > 0) Record(new TextSpan(offset, code.Length), start, code.Length, SourceMappingKind.CodeBlock);
        }

        // ------------------------------------------------------------ 源码映射

        /// <summary>记录一段映射；生成区间必须已经写出。</summary>
        void Record(TextSpan awauiSpan, int generatedStart, int generatedLength, SourceMappingKind kind, string? sourceName = null)
        {
            if (_sourceMappings == null || generatedLength < 0 || awauiSpan.Length <= 0) return;
            if (awauiSpan.Start < 0 || awauiSpan.End > _source.Length) return;
            if (generatedStart < 0 || generatedStart + generatedLength > _sb.Length) return;
            _sourceMappings.Add(new PendingMapping(awauiSpan, generatedStart, generatedLength, kind, sourceName));
        }

        /// <summary>在已经写出的生成代码中查找 <paramref name="token"/> 并记录映射（找不到时跳过）。</summary>
        void RecordToken(int from, string token, TextSpan awauiSpan, SourceMappingKind kind, string? sourceName = null)
        {
            if (_sourceMappings == null || token.Length == 0) return;
            int index = IndexOfGenerated(from, token);
            if (index >= 0) Record(awauiSpan, index, token.Length, kind, sourceName);
        }

        int IndexOfGenerated(int from, string value)
        {
            if (value.Length == 0) return -1;
            int start = Math.Max(0, from);
            int scanLength = Math.Max(4096, value.Length + 512);
            int last = Math.Min(_sb.Length - value.Length, start + scanLength);
            for (int i = start; i <= last; i++)
            {
                int j = 0;
                while (j < value.Length && _sb[i + j] == value[j]) j++;
                if (j == value.Length) return i;
            }
            return -1;
        }

        /// <summary>记录属性值中每个表达式的生成位置（字面量与表达式拼接时由 <see cref="AttrLine"/> 调用）。</summary>
        void RecordValueExpressions(int from, AttributeValueSyntax value)
        {
            if (_sourceMappings == null) return;
            foreach (var p in value.Parts)
            {
                if (p is not ExpressionSyntax e) continue;
                var (code, offset) = ExpressionToken(e);
                if (offset < 0 || code.Length == 0) continue;
                string token = "(" + code + ")";
                int index = IndexOfGenerated(from, token);
                int length = code.Length;
                if (index < 0)
                {
                    index = IndexOfGenerated(from, code);
                    token = code;
                }
                if (index >= 0) Record(new TextSpan(offset, length), index, token.Length, SourceMappingKind.AttributeValueExpression);
            }
        }

        /// <summary>表达式在生成代码中的写法与源偏移；不完整的成员访问按可编译的前缀输出（或 <c>default</c>）。</summary>
        static (string Code, int Offset) ExpressionToken(ExpressionSyntax e)
        {
            if (!e.IsIncompleteMemberAccess) return (e.Code, e.CodeSpan.Start);
            string code = e.Code;
            int end = code.Length;
            if (end > 0 && code[end - 1] == '.')
            {
                end--;
                if (end > 0 && (code[end - 1] == '?' || code[end - 1] == '!')) end--;
            }
            if (end == 0) return ("default", -1);
            char last = code[end - 1];
            bool usable = char.IsLetterOrDigit(last) || last == '_' || last == ')' || last == ']';
            if (!usable) return ("default", -1);
            // 中间含有 `..` / `?..` / `!..` 时前缀仍不合法（如 @user..Name）。
            string prefix = code.Substring(0, end);
            if (prefix.IndexOf("..", StringComparison.Ordinal) >= 0) return ("default", -1);
            return (prefix, e.CodeSpan.Start);
        }

        /// <summary>
        /// 记录元素 / 组件名（及结束标签名、泛型实参）的映射。生成代码里元素只出现一次（类型名），
        /// 结束标签名没有独立的生成记号，因此也指向同一个类型名区间。
        /// </summary>
        void RecordElementName(int from, ElementSyntax e, string typeName)
        {
            if (_sourceMappings == null || e.Name.Length == 0) return;
            int index = IndexOfGenerated(from, typeName);
            if (index < 0) return;
            int nameStart, nameLength;
            if (typeName.EndsWith(e.Name, StringComparison.Ordinal))
            {
                nameStart = index + typeName.Length - e.Name.Length;
                nameLength = e.Name.Length;
            }
            else
            {
                // 目录解析出的全名与源写法不同：映射到简单名
                int dot = typeName.LastIndexOf('.');
                nameStart = index + dot + 1;
                nameLength = typeName.Length - dot - 1;
            }
            Record(e.NameSpan, nameStart, nameLength, SourceMappingKind.ElementName, e.Name);
            if (e.EndTagSpan is { } endTag)
            {
                int endNameStart = endTag.Start + 2;
                if (endNameStart + e.Name.Length <= _source.Length)
                    Record(new TextSpan(endNameStart, e.Name.Length), nameStart, nameLength, SourceMappingKind.EndElementName, e.Name);
            }
            if (e.TypeArguments is { Length: > 0 } typeArgs && e.NameSpan.End < _source.Length && _source[e.NameSpan.End] == '<')
            {
                // 空白规范化后的节点不再带 TypeArgumentsSpan，这里从源文本重新计算（去掉 < 之后的前导空白）
                int sourceStart = e.NameSpan.End + 1;
                while (sourceStart < _source.Length && char.IsWhiteSpace(_source[sourceStart])) sourceStart++;
                if (sourceStart + typeArgs.Length <= _source.Length)
                {
                    int generated = IndexOfGenerated(from, "<" + typeArgs + ">");
                    if (generated >= 0)
                        Record(new TextSpan(sourceStart, typeArgs.Length), generated + 1, typeArgs.Length,
                            SourceMappingKind.TypeArgument, typeArgs);
                }
            }
        }

        /// <summary>分支关键字区间；节点来自空白规范化时从源文本重新计算。</summary>
        TextSpan IfKeywordSpan(IfBranchSyntax b)
        {
            if (b.KeywordSpan is { } keyword) return keyword;
            int start = b.Span.Start;
            switch (b.BranchKind)
            {
                case IfBranchKind.If: return new TextSpan(start, 3);
                case IfBranchKind.Else: return new TextSpan(start, 4);
                default:
                {
                    int i = start + 4;
                    while (i + 1 < _source.Length)
                    {
                        if (_source[i] == 'i' && _source[i + 1] == 'f') return TextSpan.FromBounds(start, i + 2);
                        i++;
                    }
                    return new TextSpan(start, 4);
                }
            }
        }

        static string PropertyName(string attr)
        {
            if (PropertyNames.TryGetValue(attr, out var name)) return name;
            return Pascal(attr);
        }
    }

    /// <summary>收集 <c>@bind</c> / <c>@bind-X</c> 的目标表达式（去掉首尾空白的原文），供源生成器判断哪些是 <c>State&lt;T&gt;</c>。</summary>
    public static IReadOnlyList<string> CollectBindTargets(SyntaxNode root)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<SyntaxNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n is ElementSyntax e)
            {
                foreach (var a in e.Attributes)
                {
                    if (!a.IsDirective || a.Parameter != null || a.Value == null) continue;
                    if (a.Name != "bind" && !a.Name.StartsWith("bind-", StringComparison.Ordinal)) continue;
                    var e1 = a.Value.SingleExpression;
                    string? code = e1?.Code ?? a.Value.LiteralText;
                    if (code == null) continue;
                    code = code.Trim();
                    if (code.Length > 0 && seen.Add(code)) result.Add(code);
                }
            }
            foreach (var c in n.ChildNodes()) stack.Push(c);
        }
        return result;
    }

    /// <summary>编码组件上的 <c>@ref</c> 站点键：<c>CatalogKey + "\0" + 表达式</c>。</summary>
    internal static string ComponentRefSiteKey(string tagKey, string expression) => tagKey + "\0" + expression;

    /// <summary>收集组件标签上全部 <c>@ref</c> 的站点（<see cref="ComponentRefSiteKey"/>），供源生成器在组件自带 <c>Ref</c> 属性时区分元素引用与组件实例引用。</summary>
    public static IReadOnlyList<string> CollectComponentRefTargets(SyntaxNode root)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<SyntaxNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n is ElementSyntax e && e.ElementKind == ElementKind.Component)
            {
                string tagKey = CatalogKey(e);
                foreach (var a in e.Attributes)
                {
                    if (!a.IsDirective || a.Name != "ref" || a.Parameter != null || a.Value == null) continue;
                    var e1 = a.Value.SingleExpression;
                    string? code = e1?.Code ?? a.Value.LiteralText;
                    if (code == null) continue;
                    code = code.Trim();
                    if (code.Length > 0)
                    {
                        string key = ComponentRefSiteKey(tagKey, code);
                        if (seen.Add(key)) result.Add(key);
                    }
                }
            }
            foreach (var c in n.ChildNodes()) stack.Push(c);
        }
        return result;
    }

    /// <summary>
    /// 组件目录的查询键：标签名；泛型标签（<c>&lt;Grid&lt;int&gt;&gt;</c>）附加元数据式的元数 <c>`1</c>。
    /// </summary>
    public static string CatalogKey(ElementSyntax e) =>
        e.TypeArguments != null ? e.Name + "`" + GenericArity(e.TypeArguments).ToString(CultureInfo.InvariantCulture) : e.Name;

    /// <summary>收集文件中全部组件标签的目录查询键（<see cref="CatalogKey"/>），供源生成器预先解析组件目录。</summary>
    public static IReadOnlyList<string> CollectComponentTags(SyntaxNode root)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<SyntaxNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n is ElementSyntax e && e.ElementKind == ElementKind.Component && seen.Add(CatalogKey(e)))
                result.Add(CatalogKey(e));
            foreach (var c in n.ChildNodes()) stack.Push(c);
        }
        return result;
    }

    /// <summary>类型实参文本中顶层逗号数 + 1。</summary>
    internal static int GenericArity(string typeArguments)
    {
        int depth = 0, arity = 1;
        foreach (char c in typeArguments)
        {
            if (c == '<' || c == '(' || c == '[') depth++;
            else if ((c == '>' || c == ')' || c == ']') && depth > 0) depth--;
            else if (c == ',' && depth == 0) arity++;
        }
        return arity;
    }

    static string Pascal(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool upper = true;
        foreach (char c in s)
        {
            if (c == '-' || c == ':' || c == '.' || c == '_') { upper = true; continue; }
            sb.Append(upper ? char.ToUpperInvariant(c) : c);
            upper = false;
        }
        return sb.ToString();
    }

    /// <summary>C# 普通字符串字面量（C# 7.3 可用）。代理项一律转义，孤立的代理项因此也能写进 UTF-8 的生成文件。</summary>
    internal static string Literal(string s)
    {
        var sb = new StringBuilder(s.Length + 2);
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                default:
                    if (char.IsControl(c) || c == '\u2028' || c == '\u2029' || c == '\u0085' || char.IsSurrogate(c))
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}
