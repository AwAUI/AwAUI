using System.Globalization;

namespace StreamMark.Mermaid.Engine;

internal static class JourneyDiagram
{
    private const double CardW = 132;
    private const double CardGap = 16;
    private const double ScoreStep = 15;
    private const double DotStep = 12;

    private sealed record TaskItem(int Section, string Label, int Score, int[] Actors);

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        List<string> sections = [""];
        List<TaskItem> tasks = [];
        List<string> actors = [];
        var actorIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        int maxNodes = svg.Options.Limits.MaxNodes;

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (MermaidText.TryKeyword(line, "title", out var rest)) { title = MermaidText.CleanLabel(rest); continue; }
            if (MermaidText.TryKeyword(line, "section", out rest)) { sections.Add(MermaidText.CleanLabel(rest)); continue; }

            int colon = line.IndexOf(':');
            if (colon <= 0 || tasks.Count >= maxNodes) continue;
            int second = line.IndexOf(':', colon + 1);
            var scoreText = second < 0 ? line.AsSpan(colon + 1) : line.AsSpan(colon + 1, second - colon - 1);
            int score = MermaidText.TryNumber(scoreText, out double parsed) ? (int)Math.Clamp(Math.Round(parsed), 1, 5) : 3;
            List<int> taskActors = [];
            if (second > 0)
            {
                foreach (var name in MermaidText.SplitList(line[(second + 1)..], maxCount: maxNodes))
                {
                    if (!actorIndex.TryGetValue(name, out int index))
                    {
                        if (actors.Count >= maxNodes) continue;
                        actorIndex[name] = index = actors.Count;
                        actors.Add(name);
                    }
                    taskActors.Add(index);
                }
            }
            tasks.Add(new TaskItem(sections.Count - 1, MermaidText.CleanLabel(line[..colon]), score, [.. taskActors]));
        }

        if (tasks.Count == 0) return svg.Build(280, 120, doc.AccTitle ?? title, doc.AccDescr);

        double pad = svg.Options.Padding;
        double canvasW = Math.Max(pad * 2 + tasks.Count * (CardW + CardGap) - CardGap, SvgBuilder.MeasureText(title, svg.FontSize + 3) + pad * 2);
        double y = pad + (string.IsNullOrWhiteSpace(title) ? 0 : 30);
        svg.Title(canvasW, pad + 6, title);

        List<(int Section, int Start, int Count, string Text)> groups = [];
        double sectionH = 0;
        for (int i = 0; i < tasks.Count;)
        {
            int end = i + 1;
            while (end < tasks.Count && tasks[end].Section == tasks[i].Section) end++;
            string name = sections[tasks[i].Section];
            if (name.Length > 0)
            {
                string text = SvgBuilder.WrapText(name, 12.5, GroupWidth(end - i) - 16);
                groups.Add((tasks[i].Section, i, end - i, text));
                sectionH = Math.Max(sectionH, SvgBuilder.MeasureMultiline(text, 12.5).Height + 13);
            }
            i = end;
        }
        foreach (var (section, start, count, text) in groups)
        {
            double x = CardX(start), w = GroupWidth(count);
            svg.Rect(x, y, w, sectionH, svg.Palette.SeriesColor(section - 1), null, 0, 6);
            svg.MultilineText(x + w * 0.5, y + sectionH * 0.5, text, 12.5, "#ffffff", "middle", "600");
        }
        if (groups.Count > 0) y += sectionH + 10;

        int dotsPerRow = (int)((CardW - 12) / DotStep);
        double cardH = 48;
        var labels = new string[tasks.Count];
        for (int i = 0; i < tasks.Count; i++)
        {
            labels[i] = SvgBuilder.WrapText(tasks[i].Label, 12, CardW - 16);
            cardH = Math.Max(cardH, DotsHeight(tasks[i]) + SvgBuilder.MeasureMultiline(labels[i], 12).Height + 18);
        }

        // Scores 5 to 1 on evenly spaced levels below the cards
        double levelsY = y + cardH + 26, baseline = levelsY + 4 * ScoreStep + 18;
        for (int score = 5; score >= 1; score--)
        {
            svg.Line(pad, LevelY(score), canvasW - pad, LevelY(score), svg.Palette.ClusterBorderHex, 0.7, "2,5");
        }
        svg.Line(pad, baseline, canvasW - pad, baseline, svg.Palette.LineHex, 1.5);

        for (int i = 0; i < tasks.Count; i++)
        {
            var task = tasks[i];
            double x = CardX(i), cx = x + CardW * 0.5, dots = DotsHeight(task), faceY = LevelY(task.Score);
            svg.Rect(x, y, CardW, cardH, svg.Palette.NodeFillHex, svg.Palette.NodeBorderHex, 1.2, 6);
            svg.MultilineText(cx, y + dots + (cardH - dots) * 0.5, labels[i], 12, svg.Palette.TextHex);
            for (int a = 0; a < task.Actors.Length; a++)
            {
                svg.Circle(x + 12 + a % dotsPerRow * DotStep, y + 11 + a / dotsPerRow * DotStep, 4.5, svg.Palette.SeriesColor(task.Actors[a] + 3), svg.Palette.BackgroundHex, 1);
            }
            svg.Line(cx, y + cardH, cx, faceY - 11, svg.Palette.LineHex, 1.0, "3,3");
            DrawFace(svg, cx, faceY, task.Score);
        }

        double legendX = pad, legendY = baseline + 20;
        for (int a = 0; a < actors.Count; a++)
        {
            double width = SvgBuilder.MeasureText(actors[a], 11.5) + 32;
            if (legendX > pad && legendX + width - 18 > canvasW - pad)
            {
                legendX = pad;
                legendY += 18;
            }
            svg.Circle(legendX + 5, legendY, 4.5, svg.Palette.SeriesColor(a + 3), null, 0);
            svg.Text(legendX + 14, legendY, actors[a], 11.5, svg.Palette.MutedHex, "start", "500");
            legendX += width;
        }
        double canvasH = (actors.Count > 0 ? legendY + 8 : baseline) + pad;
        return svg.Build(canvasW, canvasH, doc.AccTitle ?? title, doc.AccDescr);

        double CardX(int index) => pad + index * (CardW + CardGap);
        double LevelY(int score) => levelsY + (5 - score) * ScoreStep;
        static double GroupWidth(int count) => count * (CardW + CardGap) - CardGap;
        double DotsHeight(TaskItem task) => (task.Actors.Length + dotsPerRow - 1) / dotsPerRow * DotStep;
    }

    private static void DrawFace(SvgBuilder svg, double x, double y, int score)
    {
        string color = score >= 4 ? "#10b981" : score == 3 ? "#f59e0b" : "#ef4444";
        svg.Circle(x, y, 11, color, svg.Palette.BackgroundHex, 1.5);
        svg.Text(x, y, score.ToString(CultureInfo.InvariantCulture), 11, "#ffffff", "middle", "700");
    }
}
