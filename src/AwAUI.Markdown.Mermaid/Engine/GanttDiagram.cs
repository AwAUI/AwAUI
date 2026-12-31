using System.Globalization;

namespace StreamMark.Mermaid.Engine;

internal static class GanttDiagram
{
    [Flags]
    private enum TaskTags : byte
    {
        None = 0,
        Done = 1,
        Active = 2,
        Crit = 4,
        Milestone = 8,
        Vert = 16,
    }

    private sealed class GanttTask
    {
        public required string Name { get; init; }
        public required int Section { get; init; }
        public TaskTags Tags { get; set; }
        public string[] After { get; set; } = [];
        public string[] Until { get; set; } = [];
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public double? Duration { get; set; }

        // Days since the first date of the chart
        public double Start { get; set; }
        public double End { get; set; }
    }

    private sealed class Calendar
    {
        public DateTime? Base { get; set; }
        public HashSet<DayOfWeek> Weekdays { get; } = [];
        public HashSet<DateTime> Dates { get; } = [];
        public bool HasExclusions => Weekdays.Count > 0 || Dates.Count > 0;

        public bool IsExcluded(double day)
        {
            var date = Base!.Value.AddDays(day).Date;
            return Weekdays.Contains(date.DayOfWeek) || Dates.Contains(date);
        }
    }

    // Keeps DateTime arithmetic and the day-by-day walk over excluded days bounded
    private const double MaxDays = 36_500;

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        string? axisFormat = null;
        string[] formats = DateFormats("YYYY-MM-DD");
        string excludes = string.Empty;
        var sections = new List<string> { string.Empty };
        var tasks = new List<GanttTask>();
        var byId = new Dictionary<string, GanttTask>(StringComparer.Ordinal);

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (MermaidText.TryKeyword(line, "title", out var rest)) { title = rest; continue; }
            if (MermaidText.TryKeyword(line, "dateFormat", out rest)) { formats = DateFormats(rest); continue; }
            if (MermaidText.TryKeyword(line, "axisFormat", out rest)) { axisFormat = rest; continue; }
            if (MermaidText.TryKeyword(line, "excludes", out rest)) { excludes += " " + rest; continue; }
            if (MermaidText.TryKeyword(line, "section", out rest)) { sections.Add(rest); continue; }
            if (IgnoredKeywords.Any(k => MermaidText.TryKeyword(line, k, out _))) continue;

            // The metadata follows the last colon that is not part of a time such as 12:30
            int colon = MetadataColon(line);
            if (colon <= 0) continue;
            var task = new GanttTask { Name = line[..colon].Trim(), Section = sections.Count - 1 };
            if (ParseMetadata(task, line[(colon + 1)..], formats) is { } id) byId[id] = task;
            tasks.Add(task);
        }
        if (tasks.Count == 0) return svg.Build(300, 100, doc.AccTitle ?? title, doc.AccDescr);

        var calendar = new Calendar { Base = tasks.Select(t => t.StartDate ?? t.EndDate).FirstOrDefault(d => d is not null)?.Date };
        ParseExclusions(excludes, formats, calendar);
        Schedule(tasks, byId, calendar);

        double minDay = tasks.Min(t => t.Start);
        double maxDay = tasks.Max(t => t.End);
        if (maxDay <= minDay) maxDay = minDay + 1;

        double pad = svg.Options.Padding;
        double labelColW = Math.Clamp(tasks.Max(t => SvgBuilder.MeasureText(t.Name, 12.5)) + 28, 120, 320);
        double chartW = 480;
        double rowH = 30;
        double sectionH = 26;
        double topY = pad + (string.IsNullOrWhiteSpace(title) ? 24 : 46);
        int headers = tasks.Select(t => t.Section).Distinct().Count(s => sections[s].Length > 0);
        double chartH = tasks.Count * rowH + headers * sectionH + 12;
        double canvasW = pad * 2 + labelColW + chartW + 16;
        double canvasH = topY + chartH + pad;

        svg.Title(canvasW, pad + 6, title);

        double chartX = pad + labelColW;
        double ToX(double day) => chartX + (day - minDay) / (maxDay - minDay) * chartW;
        double range = maxDay - minDay;
        double step = range >= 6 ? Math.Ceiling(range / 7) : range / 6;
        for (int t = 0; t * step <= range * 1.0001; t++)
        {
            double day = minDay + t * step;
            svg.Line(ToX(day), topY, ToX(day), topY + chartH, svg.Palette.ClusterBorderHex, 0.8, "3,3");
            string label = calendar.Base is { } origin ? FormatAxis(origin.AddDays(day), axisFormat, range) : $"D{Math.Round(day, 1).ToString("0.#", CultureInfo.InvariantCulture)}";
            svg.Text(ToX(day), topY - 10, label, 11, svg.Palette.MutedHex, "middle", "500");
        }

        double y = topY + 6;
        int section = -1;
        for (int i = 0; i < tasks.Count; i++)
        {
            var task = tasks[i];
            if (task.Section != section)
            {
                section = task.Section;
                if (sections[section].Length > 0)
                {
                    svg.Rect(pad, y, labelColW + chartW, sectionH - 4, svg.Palette.ClusterFillHex, null, 0, 3);
                    svg.Text(pad + 8, y + (sectionH - 4) * 0.5, sections[section], 12.5, svg.Palette.TextHex, "start", "700");
                    y += sectionH;
                }
            }
            svg.Text(chartX - 10, y + rowH * 0.5, task.Name, 12.5, svg.Palette.TextHex, "end", "500");

            double x = ToX(task.Start);
            string color = (task.Tags & TaskTags.Crit) != 0 ? "#ef4444" : (task.Tags & TaskTags.Done) != 0 ? svg.Palette.MutedHex : svg.Palette.SeriesColor(section);
            if ((task.Tags & TaskTags.Milestone) != 0)
            {
                double cx = ToX((task.Start + task.End) * 0.5), cy = y + rowH * 0.5;
                svg.Polygon([(cx, cy - 8), (cx + 8, cy), (cx, cy + 8), (cx - 8, cy)], (task.Tags & TaskTags.Crit) != 0 ? color : svg.Palette.AccentHex, svg.Palette.TextHex, 1.2);
            }
            else if ((task.Tags & TaskTags.Vert) != 0)
            {
                svg.Line(x, topY, x, topY + chartH, svg.Palette.AccentHex, 2);
            }
            else
            {
                bool active = (task.Tags & TaskTags.Active) != 0;
                svg.Rect(x, y + 5, Math.Max(3, ToX(task.End) - x), rowH - 10, color, active ? svg.Palette.TextHex : null, 1.4, 5, null, (task.Tags & TaskTags.Done) != 0 ? 0.55 : 0.9);
            }
            y += rowH;
        }

        return svg.Build(canvasW, canvasH, doc.AccTitle ?? title, doc.AccDescr);
    }

    private static readonly string[] IgnoredKeywords = ["inclusiveEndDates", "topAxis", "tickInterval", "todayMarker", "weekday", "weekend", "click", "includes"];

    private static int MetadataColon(string line)
    {
        for (int i = line.IndexOf(':'); i >= 0; i = line.IndexOf(':', i + 1))
        {
            bool isTime = i > 0 && i + 1 < line.Length && char.IsAsciiDigit(line[i - 1]) && char.IsAsciiDigit(line[i + 1]);
            if (!isTime) return i;
        }
        return line.IndexOf(':');
    }

    /// <summary>Reads <c>crit, done, id, start, end</c>, every part being optional, and returns the id.</summary>
    private static string? ParseMetadata(GanttTask task, string metadata, string[] formats)
    {
        string? id = null;
        foreach (var part in metadata.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            TaskTags tag = part.ToLowerInvariant() switch
            {
                "done" => TaskTags.Done,
                "active" => TaskTags.Active,
                "crit" => TaskTags.Crit,
                "milestone" => TaskTags.Milestone,
                "vert" => TaskTags.Vert,
                _ => TaskTags.None,
            };
            if (tag != TaskTags.None) task.Tags |= tag;
            else if (MermaidText.TryKeyword(part, "after", out var ids)) task.After = ids.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            else if (MermaidText.TryKeyword(part, "until", out ids)) task.Until = ids.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            else if (TryParseDuration(part, out double days)) task.Duration = days;
            else if (TryParseDate(part, formats, out var date))
            {
                if (task.StartDate is null && task.After.Length == 0) task.StartDate = date;
                else task.EndDate = date;
            }
            else id ??= part;
        }
        return id;
    }

    /// <summary>Tasks may refer to later ones, so the schedule is repeated until it settles; circular references are cut off.</summary>
    private static void Schedule(List<GanttTask> tasks, Dictionary<string, GanttTask> byId, Calendar calendar)
    {
        for (int pass = 0; pass < 10; pass++)
        {
            bool changed = false;
            double previousEnd = 0;
            foreach (var task in tasks)
            {
                double start = previousEnd;
                if (task.StartDate is { } date) start = Day(date);
                else if (task.After.Length > 0 && task.After.Any(byId.ContainsKey)) start = task.After.Where(byId.ContainsKey).Max(id => byId[id].End);

                double end;
                if (task.EndDate is { } endDate) end = Day(endDate);
                else if (task.Until.Length > 0 && task.Until.Any(byId.ContainsKey)) end = task.Until.Where(byId.ContainsKey).Min(id => byId[id].Start);
                else end = AddWorkingDays(start, task.Duration ?? ((task.Tags & (TaskTags.Milestone | TaskTags.Vert)) != 0 ? 0 : 1));

                start = Math.Clamp(start, -MaxDays, MaxDays);
                end = Math.Clamp(end, start, MaxDays);
                changed |= start != task.Start || end != task.End;
                (task.Start, task.End) = (start, end);
                previousEnd = end;
            }
            if (!changed) return;
        }

        double Day(DateTime date) => (date - calendar.Base!.Value).TotalDays;

        double AddWorkingDays(double start, double duration)
        {
            if (calendar.Base is null || !calendar.HasExclusions || duration > 1_000) return start + duration;
            double end = start + duration;
            // Every excluded day the task touches moves its end by one day
            for (double day = Math.Floor(start), guard = 0; day < end && guard < 5_000; day++, guard++)
            {
                if (calendar.IsExcluded(Math.Clamp(day, -MaxDays, MaxDays))) end++;
            }
            return end;
        }
    }

    private static void ParseExclusions(string text, string[] formats, Calendar calendar)
    {
        foreach (var token in text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Equals("weekends", StringComparison.OrdinalIgnoreCase))
            {
                calendar.Weekdays.Add(DayOfWeek.Saturday);
                calendar.Weekdays.Add(DayOfWeek.Sunday);
            }
            else if (char.IsAsciiLetter(token[0]) && Enum.TryParse<DayOfWeek>(token, ignoreCase: true, out var weekday))
            {
                calendar.Weekdays.Add(weekday);
            }
            else if (TryParseDate(token, formats, out var date))
            {
                calendar.Dates.Add(date.Date);
            }
        }
        if (calendar.Weekdays.Count == 7) calendar.Weekdays.Clear();
    }

    // ---------------------------------------------------------------- dates

    /// <summary>The declared day.js format, then the ISO forms people mix in.</summary>
    private static string[] DateFormats(string format) => [Translate(format.Trim()), "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss"];

    private static string Translate(string format)
    {
        if (format is "X" or "x") return format;
        var sb = new System.Text.StringBuilder(format.Length + 4);
        for (int i = 0; i < format.Length;)
        {
            char c = format[i];
            int run = 1;
            while (i + run < format.Length && format[i + run] == c) run++;
            string token = format.Substring(i, run);
            sb.Append(c switch
            {
                'Y' => new string('y', run),
                'D' => new string('d', Math.Min(run, 2)),
                'S' => new string('f', Math.Min(run, 3)),
                'A' or 'a' => "tt",
                'M' or 'H' or 'h' or 'm' or 's' => token,
                _ => char.IsAsciiLetter(c) ? $"'{token}'" : c is '\'' or '"' or '\\' or '%' ? string.Empty : token,
            });
            i += run;
        }
        // A single letter would be read as a standard format string
        return sb.Length == 1 ? "%" + sb : sb.ToString();
    }

    private static bool TryParseDate(string text, string[] formats, out DateTime date)
    {
        date = default;
        if (formats[0] is "X" or "x")
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double stamp)) return false;
            double seconds = formats[0] == "X" ? stamp : stamp / 1000;
            if (!(Math.Abs(seconds) < 1e11)) return false;
            date = DateTime.UnixEpoch.AddSeconds(seconds);
            return true;
        }
        return DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date) && date.Year is > 200 and < 9000;
    }

    /// <summary>Axis labels in the strftime notation of <c>axisFormat</c>.</summary>
    private static string FormatAxis(DateTime date, string? format, double range)
    {
        if (string.IsNullOrWhiteSpace(format)) return date.ToString(range < 2 ? "HH:mm" : "MM-dd", CultureInfo.InvariantCulture);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < format.Length && i < 64; i++)
        {
            if (format[i] != '%' || i + 1 >= format.Length)
            {
                sb.Append(format[i]);
                continue;
            }
            if (format[i + 1] == '-' && i + 2 < format.Length) i++;
            string? token = format[++i] switch
            {
                'Y' => "yyyy", 'y' => "yy", 'm' => "MM", 'd' => "dd", 'e' => "%d", 'b' => "MMM", 'B' => "MMMM", 'a' => "ddd", 'A' => "dddd",
                'H' => "HH", 'I' => "hh", 'M' => "mm", 'S' => "ss", 'L' => "fff", 'p' => "tt",
                _ => null,
            };
            if (token is not null) sb.Append(date.ToString(token, CultureInfo.InvariantCulture));
            else if (format[i] is 'W' or 'U' or 'V') sb.Append(ISOWeek.GetWeekOfYear(date).ToString("00", CultureInfo.InvariantCulture));
            else if (format[i] == 'j') sb.Append(date.DayOfYear.ToString("000", CultureInfo.InvariantCulture));
            else if (format[i] == '%') sb.Append('%');
        }
        return sb.ToString();
    }

    private static bool TryParseDuration(string token, out double days)
    {
        days = 0;
        int unit = token.Length;
        while (unit > 0 && char.IsAsciiLetter(token[unit - 1])) unit--;
        if (unit == 0 || unit == token.Length || !double.TryParse(token[..unit], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value)) return false;
        double scale = token[unit..] switch
        {
            "ms" => 1 / 86_400_000.0,
            "s" => 1 / 86_400.0,
            "m" => 1 / 1440.0,
            "h" => 1 / 24.0,
            "d" or "D" => 1,
            "w" or "W" => 7,
            "M" => 30,
            "y" or "Y" => 365,
            _ => 0,
        };
        days = Math.Min(value * scale, MaxDays);
        return scale > 0;
    }
}
