namespace GameEngine.Editor.Operations.Surface;

// When text to replace is not in a file, it is nearly always there in a slightly other form.
// Showing that form saves reading the file again to find out.
internal static class NearestText
{
    private const int MostLines = 12;
    private const int LongestLine = 300;

    public static string To(string find, string text)
    {
        var wanted = Lines(find);
        var lines = Lines(text);

        for (var start = 0; start + wanted.Length <= lines.Length; start++)
        {
            if (wanted.Select((line, offset) => line.Trim() == lines[start + offset].Trim()).All(same => same))
                return "It differs only in indentation or spaces at the ends of lines. The file has:\n" + Show(lines, start, wanted.Length);
        }

        // Lined up by its most telling line, the longest one.
        var anchor = Enumerable.Range(0, wanted.Length).MaxBy(index => wanted[index].Trim().Length);
        var best = Enumerable.Range(0, lines.Length)
            .Select(index => (Index: index, Score: Likeness(wanted[anchor].Trim(), lines[index].Trim())))
            .DefaultIfEmpty().MaxBy(candidate => candidate.Score);

        return best.Score < 0.5
            ? "Nothing in it is much like that text. Read the file again."
            : "The nearest text in the file is:\n" + Show(lines, Math.Max(0, best.Index - anchor), wanted.Length);
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Trim('\n').Split('\n');

    private static string Show(string[] lines, int start, int count) => string.Join('\n', lines.Skip(start).Take(Math.Min(count, MostLines)))
        + (count > MostLines ? $"\n(and {count - MostLines} more lines)" : string.Empty);

    // Shared pairs of letters: cheap, and does not mind words that moved.
    private static double Likeness(string one, string other)
    {
        if (one.Length < 2 || other.Length < 2)
            return one == other ? 1 : 0;

        var pairs = Pairs(one);
        var shared = 0;
        foreach (var (pair, count) in Pairs(other))
            shared += Math.Min(count, pairs.GetValueOrDefault(pair));
        return 2.0 * shared / (Math.Min(one.Length, LongestLine) + Math.Min(other.Length, LongestLine) - 2);
    }

    private static Dictionary<(char, char), int> Pairs(string text)
    {
        var pairs = new Dictionary<(char, char), int>();
        for (var index = 1; index < Math.Min(text.Length, LongestLine); index++)
        {
            var pair = (text[index - 1], text[index]);
            pairs[pair] = pairs.GetValueOrDefault(pair) + 1;
        }

        return pairs;
    }
}
