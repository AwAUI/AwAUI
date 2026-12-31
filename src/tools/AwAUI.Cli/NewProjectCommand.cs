using System;
using System.Collections.Generic;
using System.IO;
using AwAUI.Markup.Compiler.Analysis;

namespace AwAUI.Cli;

/// <summary><c>new</c> 的选项。</summary>
public sealed class NewProjectOptions
{
    public NewProjectOptions(
        string name,
        string outputDirectory,
        string template,
        string? templateRoot,
        bool force,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        OutputDirectory = outputDirectory ?? throw new ArgumentNullException(nameof(outputDirectory));
        Template = template ?? throw new ArgumentNullException(nameof(template));
        TemplateRoot = templateRoot;
        Force = force;
        Parameters = parameters;
    }

    /// <summary>项目名，同时替换模板中的 <c>sourceName</c> 令牌。</summary>
    public string Name { get; }

    /// <summary>输出根目录；项目建在 <c>OutputDirectory/Name</c>。</summary>
    public string OutputDirectory { get; }

    /// <summary>模板的 shortName。</summary>
    public string Template { get; }

    /// <summary>模板根目录；null 表示按仓库结构自动查找。</summary>
    public string? TemplateRoot { get; }

    /// <summary>目标目录非空时覆盖同名文件。</summary>
    public bool Force { get; }

    /// <summary>可选的模板参数覆盖（与 <c>template.json</c> 的 <c>symbols</c> 对齐）。</summary>
    public IReadOnlyDictionary<string, string>? Parameters { get; }
}

/// <summary>
/// <c>awaui new</c>：读取模板目录、把 <c>sourceName</c> 令牌替换为新项目名后复制到目标目录。
/// 只负责文件操作，不执行 <c>dotnet restore</c>。
/// </summary>
public sealed class NewProjectCommand
{
    static readonly HashSet<string> s_textExtensions =
    [
        with(StringComparer.OrdinalIgnoreCase),
        ".cs", ".csproj", ".slnx", ".sln", ".awaui", ".css", ".html", ".js", ".mjs", ".json", ".md",
        ".props", ".targets", ".txt", ".xml", ".plist", ".razor", ".editorconfig",
        ".ets", ".ts", ".json5", ".cpp", ".c", ".h", ".hpp", ".sh", ".cmake", ".gitignore",
    ];

    public int Execute(NewProjectOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        if (!IsValidProjectName(options.Name))
        {
            error.WriteLine("awaui: 项目名 '" + options.Name +
                "' 不是合法的 C# 标识符（字母或下划线开头，之后只能是字母、数字、下划线，且不能是 C# 关键字）。");
            return CliApplication.ExitFailure;
        }

        string? root = options.TemplateRoot;
        if (root is null)
        {
            root = TemplateCatalog.FindDefaultRoot(AppContext.BaseDirectory, Environment.CurrentDirectory);
            if (root is null)
            {
                error.WriteLine("awaui: 找不到模板目录；请用 --templates 指定。");
                return CliApplication.ExitFailure;
            }
        }

        IReadOnlyList<ProjectTemplate> templates;
        try
        {
            templates = TemplateCatalog.Load(root);
        }
        catch (Exception ex) when (ex is TemplateException || ex is IOException || ex is UnauthorizedAccessException)
        {
            error.WriteLine("awaui: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        ProjectTemplate? template = TemplateCatalog.Find(templates, options.Template);
        if (template is null)
        {
            error.WriteLine("awaui: 未知模板 '" + options.Template + "'。可用模板: " + Describe(templates));
            return CliApplication.ExitFailure;
        }

        string destination = template.IsItemTemplate
            ? Path.GetFullPath(options.OutputDirectory)
            : Path.GetFullPath(Path.Combine(options.OutputDirectory, options.Name));
        if (!template.IsItemTemplate && Directory.Exists(destination) && HasEntries(destination) && !options.Force)
        {
            error.WriteLine("awaui: 目标目录非空 '" + destination + "'；使用 --force 覆盖同名文件。");
            return CliApplication.ExitFailure;
        }

        try
        {
            CopyTemplate(template, options.Name, destination, options.Parameters);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
        {
            error.WriteLine("awaui: 生成项目失败: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        output.WriteLine((template.IsItemTemplate ? "已创建项: " : "已创建项目: ") + destination);
        return CliApplication.ExitSuccess;
    }

    /// <summary>列出所有可用模板。</summary>
    public int ListTemplates(string? templateRoot, TextWriter output, TextWriter error)
    {
        string? root = templateRoot ?? TemplateCatalog.FindDefaultRoot(AppContext.BaseDirectory, Environment.CurrentDirectory);
        if (root is null)
        {
            error.WriteLine("awaui: 找不到模板目录；请用 --templates 指定。");
            return CliApplication.ExitFailure;
        }
        IReadOnlyList<ProjectTemplate> templates;
        try
        {
            templates = TemplateCatalog.Load(root);
        }
        catch (Exception ex) when (ex is TemplateException || ex is IOException || ex is UnauthorizedAccessException)
        {
            error.WriteLine("awaui: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        output.WriteLine("可用 AwAUI 模板:");
        foreach (ProjectTemplate t in templates)
        {
            if (t.IsItemTemplate) continue;
            string aliases = string.Join(", ", t.ShortNames);
            output.WriteLine($"  {aliases,-26} {t.Name}" + (string.IsNullOrWhiteSpace(t.Description) ? "" : " — " + t.Description));
        }

        bool hasItemTemplates = false;
        foreach (ProjectTemplate t in templates)
        {
            if (!t.IsItemTemplate) continue;
            if (!hasItemTemplates)
            {
                output.WriteLine();
                output.WriteLine("可用 AwAUI 项模板（添加新项）:");
                hasItemTemplates = true;
            }
            string aliases = string.Join(", ", t.ShortNames);
            output.WriteLine($"  {aliases,-26} {t.Name}" + (string.IsNullOrWhiteSpace(t.Description) ? "" : " — " + t.Description));
        }
        return CliApplication.ExitSuccess;
    }

    static string Describe(IReadOnlyList<ProjectTemplate> templates)
    {
        var names = new List<string>();
        foreach (ProjectTemplate template in templates)
            names.AddRange(template.ShortNames);
        return names.Count == 0 ? "(无)" : string.Join(", ", names);
    }

    internal static bool HasEntries(string directory)
    {
        using IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
        return entries.MoveNext();
    }

    internal static void CopyTemplate(
        ProjectTemplate template,
        string projectName,
        string destination,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        string sourceRoot = Path.GetFullPath(template.DirectoryPath);
        string destinationRoot = Path.GetFullPath(destination);
        Directory.CreateDirectory(destinationRoot);

        Dictionary<string, string> symbols = TemplateProcessor.ResolveSymbols(template, projectName, parameters);
        List<(string Token, string Replacement)> replacements = TemplateProcessor.BuildReplacements(template, projectName, symbols);

        foreach (string source in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(sourceRoot, source);
            if (IsExcluded(relative)) continue;
            if (TemplateProcessor.ShouldExclude(template, relative, symbols)) continue;

            string targetRelative = relative.Replace(template.SourceName, projectName, StringComparison.Ordinal);
            string target = Path.GetFullPath(Path.Combine(destinationRoot, targetRelative));
            if (!IsInside(destinationRoot, target))
                throw new InvalidOperationException("模板文件超出目标目录: " + relative);

            string? targetDirectory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(targetDirectory)) Directory.CreateDirectory(targetDirectory);

            if (IsTextFile(source))
                File.WriteAllText(target, TemplateProcessor.ProcessText(File.ReadAllText(source), replacements, symbols));
            else
                File.Copy(source, target, overwrite: true);
        }
    }

    static bool IsExcluded(string relativePath)
    {
        string first = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return first == "bin" || first == "obj" || first == TemplateCatalog.ConfigDirectory || first == ".DS_Store";
    }

    static bool IsInside(string root, string path) =>
        path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
        string.Equals(path, root, StringComparison.Ordinal);

    static bool IsTextFile(string path)
    {
        string extension = Path.GetExtension(path);
        if (extension.Length > 0) return s_textExtensions.Contains(extension);
        // .gitignore、.editorconfig 这类无扩展名的文本文件
        return Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal);
    }

    internal static bool IsValidProjectName(string name)
    {
        // 项目名同时是目录名、程序集名、根命名空间与前缀：必须是单个合法的 C# 标识符。
        // 用与 .awaui 组件类名相同的规则（字母 / 下划线开头，之后字母 / 数字 / 下划线，且不是关键字），
        // 因此点号、路径分隔符、空格和 "A.9B" 这类分段命名都会被拒绝。
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return MarkupValidator.IsValidClassName(name);
    }
}
