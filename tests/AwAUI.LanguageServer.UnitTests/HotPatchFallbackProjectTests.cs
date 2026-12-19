using AwAUI.LanguageServer.HotReload;
using AwAUI.LanguageServer.Workspace;

namespace AwAUI.LanguageServer.UnitTests;

/// <summary>
/// 设计时构建失败或超时时，项目上下文降级为「输出目录里的 dll」，其中没有框架引用。
/// 热补丁编译必须像基础编译一样补上运行时的可信程序集，否则连 System 命名空间都找不到（CI 上曾因此失败）。
/// </summary>
public class HotPatchFallbackProjectTests
{
    [Fact]
    public void Fallback_project_without_framework_references_still_compiles_a_patch()
    {
        string? repoRoot = FindRepoRoot();
        if (repoRoot is null) return;
        string projectDir = Path.Combine(repoRoot, "samples", "TodoApp");
        string appPath = Path.Combine(projectDir, "App.awaui");
        string? targetPath = Directory.Exists(Path.Combine(projectDir, "bin"))
            ? Directory.EnumerateFiles(Path.Combine(projectDir, "bin"), "TodoApp.dll", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        if (!File.Exists(appPath) || targetPath is null) return; // 示例尚未构建

        // 与 ProjectWorkspace 的降级上下文相同：输出目录里除目标程序集外的全部 dll
        var refs = Directory.EnumerateFiles(Path.GetDirectoryName(targetPath)!, "*.dll")
            .Where(p => !string.Equals(p, targetPath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.DoesNotContain(refs, p => Path.GetFileName(p) is "System.Runtime.dll" or "System.Private.CoreLib.dll");

        var sep = Path.DirectorySeparatorChar;
        var csFiles = Directory.EnumerateFiles(projectDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{sep}bin{sep}") && !p.Contains($"{sep}obj{sep}"))
            .ToList();

        var project = new ProjectContext(
            Path.Combine(projectDir, "TodoApp.csproj"), "TodoApp", "TodoApp", "net11.0", targetPath,
            Array.Empty<string>(), new[] { "AwAUI.Controls", "AwAUI.Controls.Primitives" },
            refs, csFiles, new[] { appPath }, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
            isFallback: true);

        string edited = File.ReadAllText(appPath).Replace(">Tasks</text>", ">Tasks Hot!</text>");
        var patch = HotPatchCompiler.CompileAwauiPatch(edited, appPath, project);
        Assert.True(patch.Ok, patch.Error);
    }

    static string? FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AwAUI.slnx"))) return dir.FullName;
        return null;
    }
}
