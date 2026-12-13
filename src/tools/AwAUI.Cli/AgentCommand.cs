using System;
using System.Collections.Generic;
using System.IO;

namespace AwAUI.Cli;

internal static class AgentCommand
{
    const string Usage = "awaui agent init [directory] [--target codex|claude|both]";
    const string Marker = "<!-- awaui-debug -->";

    public static int Run(List<string> args, TextWriter output, TextWriter error)
    {
        if (args.Contains("--help") || args.Contains("-h")) { output.WriteLine(Usage); return 0; }
        try
        {
            if (args.Count == 0 || args[0] != "init") throw new ArgumentException(Usage);
            string target = "both";
            string? directory = null;
            for (int i = 1; i < args.Count; i++)
            {
                if (args[i] == "--target" && i + 1 < args.Count) target = args[++i];
                else if (directory == null && !args[i].StartsWith('-')) directory = args[i];
                else throw new ArgumentException(Usage);
            }
            if (target is not ("codex" or "claude" or "both")) throw new ArgumentException(Usage);
            string root = Path.GetFullPath(directory ?? Environment.CurrentDirectory);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
            using var reader = new StreamReader(typeof(AgentCommand).Assembly.GetManifestResourceStream("awaui-debug.md")!);
            string skill = reader.ReadToEnd();
            var installs = new List<(string File, string Instructions)>();
            if (target != "claude") installs.Add((".agents/skills/awaui-debug/SKILL.md", "AGENTS.md"));
            if (target != "codex") installs.Add((".claude/skills/awaui-debug/SKILL.md", "CLAUDE.md"));
            foreach (var (file, instructions) in installs)
            {
                CheckPath(root, file);
                CheckPath(root, instructions);
                string path = Path.Combine(root, file);
                if (File.Exists(path) && File.ReadAllText(path).ReplaceLineEndings() != skill.ReplaceLineEndings())
                    throw new IOException("Existing skill differs, not overwritten: " + path);
            }
            foreach (var (file, instructions) in installs)
            {
                string path = Path.Combine(root, file);
                string note = Path.Combine(root, instructions);
                if (!File.Exists(path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write));
                    writer.Write(skill);
                }
                string text = File.Exists(note) ? File.ReadAllText(note) : "";
                if (!text.Contains(Marker, StringComparison.Ordinal))
                {
                    string prefix = text.Length == 0 ? "" : Environment.NewLine + Environment.NewLine;
                    File.AppendAllText(note, prefix + Marker + Environment.NewLine +
                        $"For AwAUI desktop UI changes, use the awaui-debug skill ({file}). " +
                        "Reuse a live session, snapshot before editing and verify the hot-reloaded UI before finishing." + Environment.NewLine);
                }
                output.WriteLine($"Ready: {file} and {instructions}");
            }
            output.WriteLine("Start a new agent session in this project. Start the app once: awaui dev --agent <project>");
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine("awaui: " + ex.Message);
            return CliApplication.ExitFailure;
        }
    }

    static void CheckPath(string root, string file)
    {
        string path = root;
        foreach (string part in file.Split('/'))
        {
            path = Path.Combine(path, part);
            if (new FileInfo(path).LinkTarget != null) throw new IOException("Refusing to write through link: " + path);
        }
        if (Directory.Exists(path)) throw new IOException("Expected file: " + path);
    }
}
