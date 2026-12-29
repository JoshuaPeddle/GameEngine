using System.Globalization;
using System.Text;

namespace GameEngine.Core;

internal static class ScriptReportText
{
    public static string Write(ScriptReport report)
    {
        var text = new StringBuilder();
        text.Append(report.Scene ?? "No scene").Append(": ").Append(Count(report.Frames, "frame")).Append(" of game logic, ")
            .Append(report.SlowFrames == 0 ? "none" : Number(report.SlowFrames))
            .Append(" over the ").Append(Milliseconds(report.BudgetSeconds)).Append(" budget. Average ")
            .Append(Milliseconds(report.AverageSeconds)).Append(", worst ")
            .Append(Milliseconds(report.WorstSeconds)).AppendLine(".");
        if (report.DebugBuild) text.AppendLine("This is a Debug build, so a release takes much less time. The counts are the same.");
        Culprits(text, report.Culprits);
        if (report.WorstFrames is [var worst, ..])
            text.Append("Worst frame: number ").Append(Number(worst.Number)).Append(", ")
                .Append(worst.SimulatedSeconds.ToString("F2", CultureInfo.InvariantCulture)).Append(" s in, ")
                .Append(Milliseconds(worst.Seconds)).AppendLine(".");
        return text.Append("Most in one frame: ").Append(Counts(report.PeakCounts)).Append('.').ToString();
    }

    public static string Write(ScriptFrame frame)
    {
        var text = new StringBuilder();
        text.Append("Frame ").Append(Number(frame.Number)).Append(" spent ").Append(Milliseconds(frame.Seconds))
            .AppendLine(" in game logic.");
        Culprits(text, frame.Culprits);
        return text.Append("It asked for: ").Append(Counts(frame.Counts)).Append('.').ToString();
    }

    private static void Culprits(StringBuilder text, IReadOnlyList<ScriptCulprit> culprits)
    {
        for (int i = 0; i < culprits.Count; i++)
        {
            text.Append(i + 1).Append(". ").Append(Percent(culprits[i].Share)).Append(": ").AppendLine(culprits[i].Message);
            if (culprits[i].Fix is { } fix) text.Append("   Fix: ").AppendLine(fix);
        }
    }

    private static string Counts(ScriptCounts counts)
    {
        var parts = new List<string>();
        Mention(counts.EntityScans, "entity scan");
        Mention(counts.QueryRebuilds, "query rebuild");
        Mention(counts.ComponentLookups, "component lookup");
        Mention(counts.EntitiesCreated, "entity created", "entities created");
        Mention(counts.ComponentChanges, "component change");
        Mention(counts.AssetDecodes, "image decode");
        Mention(counts.FileReads, "file read");
        Mention(counts.CollisionPairs, "collision pair");
        parts.Add($"{Size(counts.AllocatedBytes)} allocated");
        return string.Join(", ", parts);

        void Mention(long count, string one, string? many = null)
        {
            if (count > 0) parts.Add(Count(count, one, many));
        }
    }

    public static string Count(long count, string one, string? many = null) =>
        $"{Number(count)} {(count == 1 ? one : many ?? one + "s")}";

    public static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Milliseconds(double seconds) =>
        (seconds * 1000).ToString("0.00", CultureInfo.InvariantCulture) + " ms";

    public static string Size(long bytes) => bytes < 10_000 ? $"{Number(bytes)} bytes"
        : bytes < 10_000_000 ? $"{Number(bytes / 1000)} KB" : $"{Number(bytes / 1_000_000)} MB";

    private static string Percent(double share) => (share * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
}
