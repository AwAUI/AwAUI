using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
#if NET11_0_OR_GREATER
using System.Text.Json.Serialization;
#endif
using System.Threading.Tasks;

namespace AwAUI.Cli;

#if NET11_0_OR_GREATER
internal sealed class ComponentFileDto
{
    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("content")]
    public string? Content { get; set; }
}

internal sealed class ComponentItemDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("dependencies")]
    public string?[]? Dependencies { get; set; }

    [JsonPropertyName("files")]
    public ComponentFileDto?[]? Files { get; set; }
}

internal sealed class ComponentRegistryEnvelopeDto
{
    [JsonPropertyName("components")]
    public ComponentItemDto?[]? Components { get; set; }
}

/// <summary><c>registry.json</c> 顶层载荷 C# 15 联合体（直接组件数组或含 <c>components</c> 的包装对象；.NET 11 STJ 原生零 <c>JsonDocument</c> 缓冲）。</summary>
internal union ComponentRegistryPayload(ComponentItemDto?[], ComponentRegistryEnvelopeDto);
#endif

/// <summary>组件注册表读取失败。</summary>
public sealed class RegistryException : Exception
{
    public RegistryException(string message) : base(message)
    {
    }

    public RegistryException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>组件模板中的单个文件。</summary>
public sealed class ComponentFile
{
    public ComponentFile(string relativePath, string content)
    {
        RelativePath = relativePath ?? throw new ArgumentNullException(nameof(relativePath));
        Content = content ?? throw new ArgumentNullException(nameof(content));
    }

    /// <summary>相对于组件输出目录的路径（例如 <c>Button.awaui</c>）。</summary>
    public string RelativePath { get; }

    /// <summary>文件内容。</summary>
    public string Content { get; }
}

/// <summary>一个可安装的 AwAUI / Shadcn 组件定义。</summary>
public sealed class ComponentDefinition
{
    public ComponentDefinition(
        string name,
        string description,
        IReadOnlyList<string> dependencies,
        IReadOnlyList<ComponentFile> files)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Description = description ?? string.Empty;
        Dependencies = dependencies ?? Array.Empty<string>();
        Files = files ?? throw new ArgumentNullException(nameof(files));
    }

    public string Name { get; }
    public string Description { get; }
    public IReadOnlyList<string> Dependencies { get; }
    public IReadOnlyList<ComponentFile> Files { get; }
}

/// <summary>
/// 组件目录：优先从仓库 <c>src/AwAUI.Shadcn/</c> 读取真实组件源码，
/// 仓库不可见时回退到内置模板；也支持通过 <c>--registry</c> 加载本地 JSON 或远程 URL。
/// </summary>
public static class ComponentRegistry
{
    static readonly (string Name, string Description, string[] Dependencies, string[] Files)[] s_shadcnSpecs =
    {
        ("alert", "Displays a callout for user attention.", Array.Empty<string>(),
            new[] { "Alert.awaui", "AlertTitle.awaui", "AlertDescription.awaui", "AlertVariant.cs" }),
        ("avatar", "An image element with a fallback for representing the user.", Array.Empty<string>(),
            new[] { "Avatar.awaui", "AvatarImage.awaui", "AvatarFallback.awaui", "AvatarBadge.awaui", "AvatarGroup.awaui", "AvatarGroupCount.awaui", "AvatarSize.cs" }),
        ("badge", "Displays a badge or a component that looks like a badge.", Array.Empty<string>(),
            new[] { "Badge.awaui", "BadgeVariant.cs" }),
        ("button", "Displays a button or a component that looks like a button.", Array.Empty<string>(),
            new[] { "Button.awaui", "ButtonVariants.cs" }),
        ("card", "Displays a card with header, content, and footer.", Array.Empty<string>(),
            new[] { "Card.awaui", "CardHeader.awaui", "CardTitle.awaui", "CardDescription.awaui", "CardAction.awaui", "CardContent.awaui", "CardFooter.awaui" }),
        ("checkbox", "A control that allows the user to toggle between checked and not checked.", Array.Empty<string>(),
            new[] { "Checkbox.awaui" }),
        ("dialog", "A window overlaid on either the primary window or another dialog window.", Array.Empty<string>(),
            new[] { "Dialog.awaui", "DialogTrigger.awaui", "DialogPortal.cs", "DialogOverlay.awaui", "DialogContent.cs", "DialogHeader.awaui", "DialogFooter.awaui", "DialogTitle.awaui", "DialogDescription.awaui", "DialogClose.awaui", "DialogAttributes.cs" }),
        ("input", "Displays a form input field or a component that looks like an input field.", Array.Empty<string>(),
            new[] { "Input.awaui" }),
        ("kbd", "Displays textual user input from a keyboard.", Array.Empty<string>(),
            new[] { "Kbd.awaui", "KbdGroup.awaui" }),
        ("label", "Renders an accessible label associated with controls.", Array.Empty<string>(),
            new[] { "Label.awaui" }),
        ("progress", "Displays an indicator showing the completion progress of a task.", Array.Empty<string>(),
            new[] { "Progress.awaui" }),
        ("separator", "Visually or semantically separates content.", Array.Empty<string>(),
            new[] { "Separator.awaui", "SeparatorOrientation.cs" }),
        ("skeleton", "Use to show a placeholder while content is loading.", Array.Empty<string>(),
            new[] { "Skeleton.awaui" }),
        ("spinner", "Displays a loading spinner indicator.", Array.Empty<string>(),
            new[] { "Spinner.awaui" }),
        ("switch", "A control that allows the user to toggle between checked and not checked.", Array.Empty<string>(),
            new[] { "Switch.awaui", "SwitchSize.cs" }),
        ("textarea", "Displays a form textarea or a component that looks like a textarea.", Array.Empty<string>(),
            new[] { "Textarea.awaui" }),
        ("toggle", "A two-state button that can be either on or off.", Array.Empty<string>(),
            new[] { "Toggle.awaui", "ToggleVariants.cs", "ToggleHost.cs" }),
    };

    /// <summary>加载组件目录；<paramref name="registry"/> 为 null 或 <c>"builtin"</c> 时使用内置目录。</summary>
    public static IReadOnlyList<ComponentDefinition> Load(string? registry)
    {
        if (string.IsNullOrWhiteSpace(registry) ||
            string.Equals(registry, AwAuiConfig.DefaultRegistry, StringComparison.OrdinalIgnoreCase))
        {
            return LoadBuiltin();
        }

        return LoadFromRegistrySource(registry);
    }

    /// <summary>按名称查找组件（不区分大小写）；找不到返回 null。</summary>
    public static ComponentDefinition? Find(IReadOnlyList<ComponentDefinition> components, string name)
    {
        if (components is null) throw new ArgumentNullException(nameof(components));
        if (name is null) throw new ArgumentNullException(nameof(name));

        foreach (ComponentDefinition component in components)
        {
            if (string.Equals(component.Name, name, StringComparison.OrdinalIgnoreCase))
                return component;
        }
        return null;
    }

    /// <summary>在祖先目录中查找仓库的 <c>src/AwAUI.Shadcn/</c>。</summary>
    public static string? FindShadcnSourceRoot(string baseDirectory, string currentDirectory)
    {
        ReadOnlySpan<string?> starts = [baseDirectory, currentDirectory];
        foreach (string? start in starts)
        {
            if (string.IsNullOrEmpty(start)) continue;
            DirectoryInfo? directory;
            try
            {
                directory = new DirectoryInfo(Path.GetFullPath(start));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                continue;
            }

            for (int depth = 0; directory is not null && depth < 10; depth++, directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "src", "AwAUI.Shadcn");
                if (File.Exists(Path.Combine(candidate, "AwAUI.Shadcn.csproj")))
                    return candidate;
            }
        }
        return null;
    }

    static IReadOnlyList<ComponentDefinition> LoadBuiltin()
    {
        string? shadcnRoot = FindShadcnSourceRoot(AppContext.BaseDirectory, Environment.CurrentDirectory);
        var list = new List<ComponentDefinition>(s_shadcnSpecs.Length);

        foreach (var spec in s_shadcnSpecs)
        {
            if (shadcnRoot is not null)
            {
                var files = new List<ComponentFile>(spec.Files.Length);
                bool allExist = true;
                foreach (string fileName in spec.Files)
                {
                    string path = Path.Combine(shadcnRoot, fileName);
                    if (!File.Exists(path))
                    {
                        allExist = false;
                        break;
                    }
                    files.Add(new ComponentFile(fileName, File.ReadAllText(path)));
                }
                if (allExist)
                {
                    list.Add(new ComponentDefinition(spec.Name, spec.Description, spec.Dependencies, files));
                    continue;
                }
            }

            list.Add(BuildFallbackComponent(spec.Name, spec.Description, spec.Dependencies));
        }

        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return list;
    }

    static IReadOnlyList<ComponentDefinition> LoadFromRegistrySource(string source)
    {
        string json;
        if (Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                json = client.GetStringAsync(uri).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                throw new RegistryException("无法从远程注册表获取数据 '" + source + "': " + ex.Message, ex);
            }
        }
        else
        {
            string filePath = uri is not null && uri.IsFile ? uri.LocalPath : Path.GetFullPath(source);
            if (!File.Exists(filePath))
                throw new RegistryException("找不到注册表文件: " + filePath);
            try
            {
                json = File.ReadAllText(filePath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new RegistryException("无法读取注册表文件 '" + filePath + "': " + ex.Message, ex);
            }
        }

        return ParseRegistryJson(json, source);
    }

    static IReadOnlyList<ComponentDefinition> ParseRegistryJson(string json, string source)
    {
#if NET11_0_OR_GREATER
        ComponentRegistryPayload payload;
        try
        {
            payload = JsonSerializer.Deserialize(json, TemplateJsonContext.Default.ComponentRegistryPayload);
        }
        catch (JsonException ex)
        {
            // 若是合法 JSON 但顶层 token 类型既非数组也非对象（例如数字/布尔/字符串），保留原有的结构诊断信息
            if (IsValidJsonScalar(json))
                throw new RegistryException("注册表 JSON 必须是数组或包含 components 数组的对象: " + source, ex);
            throw new RegistryException("注册表不是合法 JSON '" + source + "': " + ex.Message, ex);
        }

        ComponentItemDto?[] items = payload switch
        {
            ComponentItemDto?[] arr => arr,
            ComponentRegistryEnvelopeDto { Components: { } arr } => arr,
            _ => throw new RegistryException("注册表 JSON 必须是数组或包含 components 数组的对象: " + source),
        };

        List<ComponentDefinition> list = [with(capacity: items.Length)];
        foreach (ComponentItemDto? item in items)
        {
            if (item is null)
                throw new RegistryException("注册表组件条目必须是 JSON 对象: " + source);

            if (string.IsNullOrWhiteSpace(item.Name))
                throw new RegistryException("注册表组件缺少字符串字段 name: " + source);

            string name = item.Name;
            string description = item.Description ?? string.Empty;

            List<string> deps = [];
            if (item.Dependencies is { } rawDeps)
            {
                deps = [with(capacity: rawDeps.Length)];
                foreach (string? dep in rawDeps)
                {
                    if (!string.IsNullOrWhiteSpace(dep))
                        deps.Add(dep);
                }
            }

            if (item.Files is not { } rawFiles)
                throw new RegistryException("注册表组件 '" + name + "' 缺少 files 数组: " + source);

            List<ComponentFile> files = [with(capacity: rawFiles.Length)];
            foreach (ComponentFileDto? file in rawFiles)
            {
                if (file is null)
                    throw new RegistryException("注册表组件 '" + name + "' 的文件条目必须是对象: " + source);
                if (string.IsNullOrWhiteSpace(file.Path))
                    throw new RegistryException("注册表组件 '" + name + "' 的文件条目缺少 path: " + source);
                if (file.Content is null)
                    throw new RegistryException("注册表组件 '" + name + "' 的文件条目缺少 content: " + source);
                files.Add(new ComponentFile(file.Path, file.Content));
            }

            list.Add(new ComponentDefinition(name, description, deps, files));
        }

        list.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return list;
#else
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new RegistryException("注册表不是合法 JSON '" + source + "': " + ex.Message, ex);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            JsonElement items;
            if (root.ValueKind == JsonValueKind.Array)
            {
                items = root;
            }
            else if (root.ValueKind == JsonValueKind.Object &&
                     root.TryGetProperty("components", out JsonElement componentsProp) &&
                     componentsProp.ValueKind == JsonValueKind.Array)
            {
                items = componentsProp;
            }
            else
            {
                throw new RegistryException("注册表 JSON 必须是数组或包含 components 数组的对象: " + source);
            }

            var list = new List<ComponentDefinition>();
            foreach (JsonElement item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    throw new RegistryException("注册表组件条目必须是 JSON 对象: " + source);

                if (!item.TryGetProperty("name", out JsonElement nameEl) ||
                    nameEl.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(nameEl.GetString()))
                {
                    throw new RegistryException("注册表组件缺少字符串字段 name: " + source);
                }

                string name = nameEl.GetString()!;
                string description = item.TryGetProperty("description", out JsonElement descEl) &&
                                     descEl.ValueKind == JsonValueKind.String
                    ? descEl.GetString() ?? string.Empty
                    : string.Empty;

                var deps = new List<string>();
                if (item.TryGetProperty("dependencies", out JsonElement depsEl) &&
                    depsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement dep in depsEl.EnumerateArray())
                    {
                        if (dep.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(dep.GetString()))
                            deps.Add(dep.GetString()!);
                    }
                }

                if (!item.TryGetProperty("files", out JsonElement filesEl) ||
                    filesEl.ValueKind != JsonValueKind.Array)
                {
                    throw new RegistryException("注册表组件 '" + name + "' 缺少 files 数组: " + source);
                }

                var files = new List<ComponentFile>();
                foreach (JsonElement fileEl in filesEl.EnumerateArray())
                {
                    if (fileEl.ValueKind != JsonValueKind.Object)
                        throw new RegistryException("注册表组件 '" + name + "' 的文件条目必须是对象: " + source);
                    if (!fileEl.TryGetProperty("path", out JsonElement pathEl) ||
                        pathEl.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(pathEl.GetString()))
                    {
                        throw new RegistryException("注册表组件 '" + name + "' 的文件条目缺少 path: " + source);
                    }
                    if (!fileEl.TryGetProperty("content", out JsonElement contentEl) ||
                        contentEl.ValueKind != JsonValueKind.String)
                    {
                        throw new RegistryException("注册表组件 '" + name + "' 的文件条目缺少 content: " + source);
                    }
                    files.Add(new ComponentFile(pathEl.GetString()!, contentEl.GetString()!));
                }

                list.Add(new ComponentDefinition(name, description, deps, files));
            }

            list.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
            return list;
        }
#endif
    }

#if NET11_0_OR_GREATER
    static bool IsValidJsonScalar(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object);
        }
        catch (JsonException)
        {
            return false;
        }
    }
#endif

    static ComponentDefinition BuildFallbackComponent(string name, string description, string[] dependencies)
    {
        string pascal = ToPascalCase(name);
        string content =
            "<button class=\"inline-flex items-center justify-center rounded-md text-sm font-medium\">\n" +
            "    @Children\n" +
            "</button>\n" +
            "\n" +
            "@code {\n" +
            "    public NodeList? Children { get; set; }\n" +
            "}\n";
        if (name != "button")
        {
            content =
                "<div class=\"aw-" + name + "\">\n" +
                "    @Children\n" +
                "</div>\n" +
                "\n" +
                "@code {\n" +
                "    public NodeList? Children { get; set; }\n" +
                "}\n";
        }

        return new ComponentDefinition(
            name,
            description,
            dependencies,
            new[] { new ComponentFile(pascal + ".awaui", content) });
    }

    static string ToPascalCase(string kebab)
    {
        if (kebab.Length == 0) return string.Empty;
        Span<char> buf = kebab.Length <= 128 ? stackalloc char[kebab.Length] : new char[kebab.Length];
        int written = 0;
        bool capitalizeNext = true;
        foreach (char c in kebab)
        {
            if (c is '-' or '_')
            {
                capitalizeNext = true;
                continue;
            }
            buf[written++] = capitalizeNext ? char.ToUpperInvariant(c) : c;
            capitalizeNext = false;
        }
        return written == 0 ? string.Empty : new string(buf[..written]);
    }
}
