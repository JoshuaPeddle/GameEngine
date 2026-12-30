namespace GameEngine.Analyzers;

internal static class Spelling
{
    // The same rule the engine applies to its runtime errors: only a plausible typo is offered.
    public static string? Closest(string written, IEnumerable<string> candidates)
    {
        string? best = null;
        int bestDistance = Math.Max(1, written.Length / 3) + 1;
        foreach (string candidate in candidates.OrderBy(name => name, StringComparer.Ordinal))
        {
            if (Math.Abs(candidate.Length - written.Length) >= bestDistance) continue;
            int distance = Distance(written, candidate);
            if (distance < bestDistance) (best, bestDistance) = (candidate, distance);
        }

        return best;
    }

    private static int Distance(string first, string second)
    {
        int[] previous = [.. Enumerable.Range(0, second.Length + 1)];
        for (int i = 0; i < first.Length; i++)
        {
            var current = new int[second.Length + 1];
            current[0] = i + 1;
            for (int j = 0; j < second.Length; j++)
            {
                int replace = previous[j] + (char.ToUpperInvariant(first[i]) == char.ToUpperInvariant(second[j]) ? 0 : 1);
                current[j + 1] = Math.Min(replace, Math.Min(previous[j + 1], current[j]) + 1);
            }

            previous = current;
        }

        return previous[second.Length];
    }
}
