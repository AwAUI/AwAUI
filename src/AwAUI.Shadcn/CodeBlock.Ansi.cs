using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace AwAUI.Shadcn;

public sealed partial class CodeBlock
{
    // Only interpret foreground colors and text intensity. Terminal control sequences never execute.
    struct AnsiStyle
    {
        static readonly Regex Rendition = new(@"\x1B\[([0-9;]*)m", RegexOptions.CultureInvariant);
        string? _color;
        string? _intensity;

        internal static string PlainText(string text) => Rendition.Replace(text, "");

        internal void Tokenize(string line, List<(string? Class, string Text)> tokens)
        {
            int start = 0;
            foreach (Match match in Rendition.Matches(line))
            {
                if (match.Index > start) tokens.Add((Classes, line[start..match.Index]));
                Apply(match.Groups[1].Value);
                start = match.Index + match.Length;
            }
            if (start < line.Length) tokens.Add((Classes, line[start..]));
        }

        readonly string? Classes => _intensity is null ? _color :
            _color is null ? _intensity : _color + " " + _intensity;

        void Apply(string parameters)
        {
            string[] codes = parameters.Split(';');
            for (int i = 0; i < codes.Length; i++)
            {
                if (!int.TryParse(codes[i], out int code) && codes[i].Length != 0) continue;
                switch (code)
                {
                    case 0: this = default; break;
                    case 1: _intensity = "font-bold"; break;
                    case 2: _intensity = "opacity-60"; break;
                    case 22: _intensity = null; break;
                    case 39: _color = null; break;
                    case 38 or 48 or 58:
                        // Skip an indexed or RGB color as a unit so values do not become unrelated styles.
                        if (i + 1 < codes.Length) i += codes[i + 1] == "2" ? 4 : 2;
                        break;
                    case 30 or 90: _color = "text-muted-foreground"; break;
                    case 31 or 91: _color = "text-red-600 dark:text-red-400"; break;
                    case 32 or 92: _color = "text-green-600 dark:text-green-400"; break;
                    case 33 or 93: _color = "text-amber-600 dark:text-amber-400"; break;
                    case 34 or 94: _color = "text-blue-600 dark:text-blue-400"; break;
                    case 35 or 95: _color = "text-purple-600 dark:text-purple-400"; break;
                    case 36 or 96: _color = "text-cyan-600 dark:text-cyan-400"; break;
                    case 37 or 97: _color = "text-foreground"; break;
                }
            }
        }
    }
}
