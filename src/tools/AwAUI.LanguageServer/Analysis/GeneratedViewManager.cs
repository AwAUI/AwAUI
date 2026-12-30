using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using AwAUI.LanguageServer.Workspace;
using AwAUI.Markup.Compiler;

namespace AwAUI.LanguageServer.Analysis;

/// <summary>
/// Manages read-only cached generated C# projection files (<c>*.awaui.g.cs</c>) on disk so
/// VS Code, Visual Studio, and JetBrains Rider can all open the exact source-generator C# output
/// for any <c>.awaui</c> file with native C# syntax highlighting and bidirectional caret sync.
/// Also supports reverse-mapping compiler-emitted <c>obj/.../AwAUI.Markup.Generator/.../*.g.cs</c>
/// files via their <c>#line</c> and <c>[ComponentSource]</c> directives.
/// </summary>
internal sealed class GeneratedViewManager
{
    sealed record GeneratedViewEntry(string AwauiFilePath, string AwauiUri, string GeneratedFilePath);

    static readonly object s_writeLock = new();
    static readonly Regex s_enhancedLineRegex = new(
        @"^\s*#line\s+\((?<sl>\d+)\s*,\s*(?<sc>\d+)\)\s*-\s*\((?<el>\d+)\s*,\s*(?<ec>\d+)\)\s+(?:\d+\s+)?""(?<path>[^""]+)""",
        RegexOptions.Compiled);
    static readonly Regex s_simpleLineRegex = new(
        @"^\s*#line\s+(?<sl>\d+)\s+""(?<path>[^""]+)""",
        RegexOptions.Compiled);
    static readonly Regex s_componentSourceRegex = new(
        @"ComponentSource\(\s*""(?<path>[^""]+)""\s*\)",
        RegexOptions.Compiled);

    readonly ConcurrentDictionary<string, GeneratedViewEntry> _byGeneratedPath = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Writes (or refreshes) the read-only generated C# file for <paramref name="doc"/> and returns its disk path.
    /// The file content is identical to <c>doc.Compilation.GeneratedCode</c> so all <see cref="SourceMapper"/>
    /// offsets align 1:1 with zero drift.
    /// </summary>
    public string? EnsureGeneratedFile(ProjectedDocument doc)
    {
        if (doc is null) return null;
        string sourceKey = !string.IsNullOrWhiteSpace(doc.FilePath)
            ? Path.GetFullPath(doc.FilePath!)
            : doc.Uri;

        string componentName = !string.IsNullOrWhiteSpace(doc.FilePath)
            ? Path.GetFileNameWithoutExtension(doc.FilePath!)
            : "Component";
        string dirKey = !string.IsNullOrWhiteSpace(doc.FilePath)
            ? (Path.GetDirectoryName(sourceKey) ?? "root")
            : "untitled";

        string dirHash = ComputeFnv1aHex(dirKey);
        string fileHash = ComputeFnv1aHex(sourceKey);
        string safeName = SanitizeSegment(componentName);
        string outDir = Path.Combine(Path.GetTempPath(), "awaui-lsp-generated", dirHash);
        string outPath = Path.Combine(outDir, $"{safeName}.{fileHash}.awaui.g.cs");
        string content = doc.Compilation.GeneratedCode ?? string.Empty;

        try
        {
            lock (s_writeLock)
            {
                Directory.CreateDirectory(outDir);
                bool writeNeeded = true;
                if (File.Exists(outPath))
                {
                    try
                    {
                        string existing = File.ReadAllText(outPath, Encoding.UTF8);
                        if (string.Equals(existing, content, StringComparison.Ordinal))
                            writeNeeded = false;
                        else
                            File.SetAttributes(outPath, FileAttributes.Normal);
                    }
                    catch
                    {
                        try { File.SetAttributes(outPath, FileAttributes.Normal); } catch { }
                    }
                }

                if (writeNeeded)
                {
                    File.WriteAllText(outPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    try { File.SetAttributes(outPath, FileAttributes.ReadOnly); } catch { }
                }
            }

            if (!string.IsNullOrWhiteSpace(doc.FilePath))
            {
                _byGeneratedPath[Path.GetFullPath(outPath)] = new GeneratedViewEntry(
                    Path.GetFullPath(doc.FilePath!),
                    doc.Uri,
                    Path.GetFullPath(outPath));
            }

            return outPath;
        }
        catch
        {
            return null;
        }
    }

    public bool IsGeneratedAwAuiFile(string? filePath, string? textOverride = null)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        string full;
        try { full = Path.GetFullPath(filePath!); }
        catch { return false; }

        if (_byGeneratedPath.ContainsKey(full))
            return true;

        if (full.EndsWith(".awaui.g.cs", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!full.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))
            return false;

        string? sample = textOverride;
        if (sample is null && File.Exists(full))
        {
            try
            {
                using var reader = new StreamReader(full, Encoding.UTF8);
                char[] buf = new char[4096];
                int n = reader.Read(buf, 0, buf.Length);
                sample = new string(buf, 0, n);
            }
            catch { return false; }
        }

        if (string.IsNullOrEmpty(sample)) return false;
        return sample!.Contains(".awaui\"", StringComparison.OrdinalIgnoreCase)
            || (sample.Contains("AwAUI.UI.ComponentSource(", StringComparison.Ordinal)
                && sample.Contains(".awaui", StringComparison.OrdinalIgnoreCase));
    }

    public bool TryResolveToAwaui(
        string generatedFilePath,
        LspPosition position,
        string? generatedTextOverride,
        AwAuiLanguageService service,
        out string? awauiFilePath,
        out string? awauiUri,
        out LspRange awauiRange)
    {
        awauiFilePath = null;
        awauiUri = null;
        awauiRange = new LspRange(new LspPosition(0, 0), new LspPosition(0, 0));

        string full;
        try { full = Path.GetFullPath(generatedFilePath); }
        catch { return false; }

        // 1. Live in-memory SourceMapper lookup (exact bidirectional mapping!)
        if (_byGeneratedPath.TryGetValue(full, out GeneratedViewEntry? entry))
        {
            awauiFilePath = entry.AwauiFilePath;
            awauiUri = entry.AwauiUri;

            ProjectedDocument? doc = service.GetOrProjectTemporaryDocument(entry.AwauiUri, entry.AwauiFilePath, textOverride: null);
            if (doc is not null)
            {
                int genOffset = SourceMapper.PositionToOffset(doc.Mapper.GeneratedSource, position);
                if (doc.Mapper.TryMapGeneratedToAwauiNearest(genOffset, out TextSpan awauiSpan, out _))
                {
                    awauiRange = SourceMapper.SpanToRange(doc.Mapper.AwauiSource, awauiSpan);
                    return true;
                }
            }
        }

        // 2. Fallback: parse `#line` directives / `[ComponentSource]` (works for compiler-emitted
        //    `obj/.../AwAUI.Markup.Generator/.../*.g.cs` files and across LSP restarts!)
        string? content = generatedTextOverride;
        if (content is null && File.Exists(full))
        {
            try { content = File.ReadAllText(full, Encoding.UTF8); }
            catch { return false; }
        }
        if (string.IsNullOrEmpty(content)) return awauiFilePath is not null;

        string[] lines = content!.Replace("\r\n", "\n").Split('\n');
        int targetLine = Math.Clamp(position.Line, 0, Math.Max(0, lines.Length - 1));

        string? foundPath = null;
        LspRange? foundRange = null;

        // Scan upwards from targetLine for the nearest active #line directive
        for (int i = targetLine; i >= 0; i--)
        {
            string lineText = lines[i];
            if (lineText.TrimStart().StartsWith("#line hidden", StringComparison.Ordinal))
                continue;

            Match em = s_enhancedLineRegex.Match(lineText);
            if (em.Success)
            {
                string p = UnescapeLineDirectivePath(em.Groups["path"].Value);
                if (p.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
                {
                    int sl = Math.Max(0, int.Parse(em.Groups["sl"].Value, CultureInfo.InvariantCulture) - 1);
                    int sc = Math.Max(0, int.Parse(em.Groups["sc"].Value, CultureInfo.InvariantCulture) - 1);
                    int el = Math.Max(sl, int.Parse(em.Groups["el"].Value, CultureInfo.InvariantCulture) - 1);
                    int ec = Math.Max(0, int.Parse(em.Groups["ec"].Value, CultureInfo.InvariantCulture) - 1);
                    foundPath = p;
                    foundRange = new LspRange(new LspPosition(sl, sc), new LspPosition(el, ec));
                    break;
                }
            }

            Match sm = s_simpleLineRegex.Match(lineText);
            if (sm.Success)
            {
                string p = UnescapeLineDirectivePath(sm.Groups["path"].Value);
                if (p.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
                {
                    int sl = Math.Max(0, int.Parse(sm.Groups["sl"].Value, CultureInfo.InvariantCulture) - 1);
                    int delta = Math.Max(0, targetLine - i - 1);
                    foundPath = p;
                    foundRange = new LspRange(new LspPosition(sl + delta, 0), new LspPosition(sl + delta, 0));
                    break;
                }
            }
        }

        // If caret is above all #line directives (e.g., imports/class header), scan forward for any .awaui #line or [ComponentSource]
        if (foundPath is null)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                Match em = s_enhancedLineRegex.Match(lines[i]);
                if (em.Success)
                {
                    string p = UnescapeLineDirectivePath(em.Groups["path"].Value);
                    if (p.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
                    {
                        foundPath = p;
                        break;
                    }
                }
                Match sm = s_simpleLineRegex.Match(lines[i]);
                if (sm.Success)
                {
                    string p = UnescapeLineDirectivePath(sm.Groups["path"].Value);
                    if (p.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
                    {
                        foundPath = p;
                        break;
                    }
                }
                Match cs = s_componentSourceRegex.Match(lines[i]);
                if (cs.Success)
                {
                    string p = UnescapeLineDirectivePath(cs.Groups["path"].Value);
                    if (p.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
                    {
                        foundPath = ResolveRelativeComponentSource(p, full, service);
                        break;
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(foundPath))
            return awauiFilePath is not null;

        string resolved = Path.IsPathRooted(foundPath!)
            ? foundPath!
            : (ResolveRelativeComponentSource(foundPath!, full, service) ?? foundPath!);

        if (!File.Exists(resolved))
            return awauiFilePath is not null;

        awauiFilePath = Path.GetFullPath(resolved);
        awauiUri = RoslynIntelliSense.PathToUri(awauiFilePath);
        if (foundRange is LspRange r)
            awauiRange = r;
        return true;
    }

    static string? ResolveRelativeComponentSource(string relPath, string generatedFilePath, AwAuiLanguageService service)
    {
        if (Path.IsPathRooted(relPath))
            return File.Exists(relPath) ? relPath : null;

        string? dir = Path.GetDirectoryName(generatedFilePath);
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir!, relPath);
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
            dir = Path.GetDirectoryName(dir);
        }

        if (!string.IsNullOrWhiteSpace(service.WorkspaceRoot))
        {
            string fromRoot = Path.Combine(service.WorkspaceRoot!, relPath);
            if (File.Exists(fromRoot))
                return Path.GetFullPath(fromRoot);
        }

        return null;
    }

    static string UnescapeLineDirectivePath(string raw) => raw.Replace("\\\\", "\\");

    static string ComputeFnv1aHex(string input)
    {
        uint h = 2166136261;
        string normalized = input.Replace('\\', '/');
        foreach (char c in normalized)
        {
            h ^= char.ToLowerInvariant(c);
            h *= 16777619;
        }
        return h.ToString("x8", CultureInfo.InvariantCulture);
    }

    static string SanitizeSegment(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (char.IsLetterOrDigit(c) || c is '.' or '_' or '-')
                sb.Append(c);
            else
                sb.Append('_');
        }
        return sb.Length > 0 ? sb.ToString() : "Component";
    }
}
