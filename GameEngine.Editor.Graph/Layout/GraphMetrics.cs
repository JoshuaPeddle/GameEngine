using SkiaSharp;

namespace GameEngine.Editor.Graph.Layout;

public static class GraphMetrics
{
    public const float LineHeight = 18;
    public const float Padding = 12;
    public const float ChipWidth = 58;
    // Kept clear on the right of every row for its run count, so playing never moves the graph.
    public const float CountWidth = 42;
    public const float Indent = 16;
    public const float MinimumWidth = 200;
    public const float MaximumWidth = 430;
    public const float SpineInset = 26;
    public const float RowGap = 5;

    private static readonly SKTypeface Regular = Face(SKFontStyle.Normal);
    private static readonly SKTypeface Bold = Face(SKFontStyle.Bold);

    public static SKFont TitleFont { get; } = Font(Bold, 14.5f);
    public static SKFont TextFont { get; } = Font(Regular, 13);
    public static SKFont LeadFont { get; } = Font(Bold, 12.5f);
    public static SKFont SmallFont { get; } = Font(Regular, 11.5f);
    public static SKFont CodeFont { get; } = Font(Mono(), 11.5f);
    public static SKFont ChipFont { get; } = Font(Bold, 9);

    private static SKTypeface Face(SKFontStyle style)
    {
        foreach (var family in new[] { "Helvetica Neue", "Segoe UI", "Inter", "Noto Sans", "DejaVu Sans", "Liberation Sans" })
            if (SKFontManager.Default.MatchFamily(family, style) is { } face && face.FamilyName == family) return face;
        return SKTypeface.Default;
    }

    private static SKTypeface Mono()
    {
        foreach (var family in new[] { "Menlo", "Consolas", "DejaVu Sans Mono", "Liberation Mono" })
            if (SKFontManager.Default.MatchFamily(family, SKFontStyle.Normal) is { } face && face.FamilyName == family) return face;
        return Regular;
    }

    private static SKFont Font(SKTypeface face, float size) => new(face, size) { Edging = SKFontEdging.Antialias, Subpixel = true };

    public static List<string> Wrap(string text, SKFont font, float width, int maximumLines = 4)
    {
        var lines = new List<string>();
        string line = "";
        foreach (var word in text.Split(' '))
        {
            string between = line.Length == 0 ? "" : " ";
            foreach (var part in Parts(word, font, width))
            {
                string candidate = line + between + part;
                if (line.Length > 0 && font.MeasureText(candidate) > width)
                {
                    lines.Add(line);
                    line = part;
                }
                else line = candidate;
                between = "";
            }
        }
        lines.Add(line);
        if (lines.Count > maximumLines)
        {
            lines.RemoveRange(maximumLines, lines.Count - maximumLines);
            string last = lines[^1];
            while (last.Length > 1 && font.MeasureText(last + "…") > width) last = last[..^1];
            lines[^1] = last + "…";
        }
        return lines;
    }

    // A word that is wider than the line, as code has them, may be broken where a reader would
    // pause, and anywhere when that is not enough.
    private static IEnumerable<string> Parts(string word, SKFont font, float width)
    {
        if (font.MeasureText(word) <= width) return [word];
        var parts = new List<string>();
        int from = 0;
        for (int i = 1; i <= word.Length; i++)
        {
            if (i < word.Length && "(.,;/".IndexOf(word[i - 1]) < 0) continue;
            string part = word[from..i];
            while (part.Length > 1 && font.MeasureText(part) > width)
            {
                int fits = Math.Max(1, font.BreakText(part, width));
                if (fits >= part.Length) break;
                parts.Add(part[..fits]);
                part = part[fits..];
            }
            parts.Add(part);
            from = i;
        }
        return parts;
    }

    private static SKFont Face(GraphRow row) => row.Kind is RowKind.Code or RowKind.Detail ? CodeFont : TextFont;

    public static void Measure(GraphNode node, float x, float y, float? width = null)
    {
        const float inner = Padding * 2;
        float content = Math.Max(TitleFont.MeasureText(node.Title), node.Subtitle == null ? 0 : SmallFont.MeasureText(node.Subtitle)) + inner + 6;
        foreach (var row in node.Rows)
            content = Math.Max(content, ChipWidth + Math.Max(row.Indent + Face(row).MeasureText(row.Text), row.Lead == null ? 0 : LeadFont.MeasureText(row.Lead)) + CountWidth + inner + 1);
        float actual = width ?? Math.Clamp(content, MinimumWidth, MaximumWidth);
        float room = actual - inner;

        node.TitleLines = Wrap(node.Title, TitleFont, room);
        node.SubtitleLines = node.Subtitle == null ? [] : Wrap(node.Subtitle, SmallFont, room);
        bool headed = node.Title.Length > 0;
        float top = headed ? 9 + node.TitleLines.Count * LineHeight + node.SubtitleLines.Count * 15 + 6 : 6;
        node.HeaderHeight = headed ? top : 0;
        if (node.Rows.Count > 0) top += headed ? 6 : 2;
        foreach (var row in node.Rows)
        {
            row.LeadLines = row.Lead == null ? [] : Wrap(row.Lead, LeadFont, room - ChipWidth - CountWidth);
            row.Lines = row.Text.Length == 0 ? [] : Wrap(row.Text, Face(row), room - ChipWidth - CountWidth - row.Indent);
            row.Top = top;
            row.Height = (row.LeadLines.Count + row.Lines.Count) * LineHeight + RowGap;
            top += row.Height;
        }
        node.Bounds = SKRect.Create(x, y, actual, top + (node.Rows.Count > 0 ? 5 : 0));
    }
}
