using System;
using System.Collections.Generic;
using System.IO;

namespace AwAUI.Cli;

internal static class AgentCommand
{
    const string Usage = "awaui agent init [directory] [--target codex|claude|both]";
    const string Marker = "<!-- awaui-debug -->";
    const string RulesMarker = "<!-- awaui-rules -->";

    const string RulesSnippet =
        RulesMarker + "\n" +
        "## AwAUI Coding & Performance Guardrails\n" +
        "- **Intrinsics & casing**: Only 7 runtime-supported intrinsic tags exist (`div`, `text`, `span`, `img`, `input`, `textarea`, `svg`; `<path>` inside `<svg>` only; `<canvas>` reports `AW4012`) using lowercase `class=\"...\"`; C#/`.awaui` components use PascalCase `Class=\"...\"`.\n" +
        "- **State & `PropsEqual` stability**: Prefer `[State]` / `[Computed]` / `[Motion]` in `.awaui` `@code` over eager field initializers. Never pass loop-capturing lambdas (`() => Select(item)`) or fresh `.ToList()` collections as child props in `@foreach`; pass data props + stable method groups. Use `{ get; set; }` for mutable props (`init` changes remount subtrees). Read `.Peek()` / `Reactive.Untrack(...)` outside `Build()`, and wrap multi-state writes in `Reactive.Batch(...)`.\n" +
        "- **Zero-rebuild 60–120fps updates**: Never mutate `State<T>.Value` inside `UIClock.Schedule`, `OnPointerMove`, or `OnScroll`, and never read `ScrollController.ReactiveOffset*` in `Build()`. Drive transforms, opacity, and scroll-linked effects with `[Motion]` + `BindVisual` / `Element.SetVisualOverride(in VisualProps)` (use `SetStyleOverride` only for layout-dimension springs). Call `SetPointerCapture` during pointer drags and dispose timers in `OnUnmount()`.\n" +
        "- **Lists & virtualization**: Always put stable `@key` on `@foreach` items. Virtualize collections over ~100 items with `ItemsRepeater` with an explicit constrained viewport (`height`/`max-height` or `flex: 1; min-height: 0`), fixed `ItemHeight`, and cached `ItemTemplate`/`ItemKey` delegates. Keep list rows free of per-row `style=\"...\"`, `id`, `position: relative`, `opacity < 1`, or `transform` to preserve O(1) StyleSharing and O(log N) culling/hit-testing.\n" +
        "- **Styling, text, images & MVVM**: Prefer static CSS classes (`ClassValue.Cx`) over interpolated `style=\"...\"`; avoid universal selectors like `.list :nth-child(odd)` (write `.list > .row:nth-child(odd)`), heavy `backdrop-filter`, and unnecessary `position: sticky` on scroll views; use `rgba(...)` instead of `opacity < 1` on non-leaf containers. Use `Text.BindFormatted` + `contain: layout size` for fast-changing numbers, set `<Image Width Height />` + stable `key` on `ImageSource.FromBytes`/`FromStream`, and use compiled `ObservableStateAdapter.For(...)` disposed in `OnUnmount()` instead of reflection string-path `Binding` or `ToState`/`ToComputed`.\n" +
        "- **Full AI reference**: `https://awaui.com/llms/rules.txt` (or `/llms.txt` for task-scoped packs; append `?locale=zh-CN` for Chinese).\n";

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
                    string block = prefix + Marker + Environment.NewLine +
                        $"For AwAUI desktop UI changes, use the awaui-debug skill ({file}). " +
                        "Reuse a live session, snapshot before editing and verify the hot-reloaded UI before finishing." + Environment.NewLine;
                    File.AppendAllText(note, block);
                    text += block;
                }
                if (!text.Contains(RulesMarker, StringComparison.Ordinal))
                {
                    string prefix = text.Length == 0 ? "" : Environment.NewLine;
                    File.AppendAllText(note, prefix + RulesSnippet.Replace("\n", Environment.NewLine, StringComparison.Ordinal));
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
