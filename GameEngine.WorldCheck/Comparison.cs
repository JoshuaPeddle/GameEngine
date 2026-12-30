using System.Text.Json;

namespace GameEngine.WorldCheck;

public sealed class ScoreChange
{
    public string Score { get; init; } = "";
    public double Before { get; init; }
    public double After { get; init; }
    public string Verdict { get; init; } = "";
}

public sealed class Comparison
{
    public string Before { get; init; } = "";
    public string After { get; init; } = "";
    public string[] Warnings { get; init; } = [];
    public int Fixed { get; init; }
    public int New { get; init; }
    public int Worse { get; init; }
    public int Better { get; init; }
    public int Unchanged { get; init; }
    public int NotMeasuredAgain { get; init; }
    public int NotMeasuredBefore { get; init; }
    public ScoreChange[] Scores { get; init; } = [];
    public Finding[] NewFindings { get; init; } = [];
    public Finding[] FixedFindings { get; init; } = [];

    public static Comparison Of(Report before, Report after)
    {
        var warnings = new List<string>();
        if (before.Seed != after.Seed) warnings.Add("The two runs used different seeds, so they looked at different samples.");
        if (before.Mode != after.Mode) warnings.Add($"One run was {before.Mode}, the other {after.Mode}.");
        if (!before.Area.SequenceEqual(after.Area)) warnings.Add("The two runs covered different areas.");
        var lost = before.Layers.Select(l => l.Id).Except(after.Layers.Select(l => l.Id)).ToArray();
        var added = after.Layers.Select(l => l.Id).Except(before.Layers.Select(l => l.Id)).ToArray();
        if (lost.Length > 0) warnings.Add($"No longer used as evidence: {string.Join(", ", lost)}.");
        if (added.Length > 0) warnings.Add($"New evidence: {string.Join(", ", added)}. New findings against it are not regressions.");

        var open = after.Findings.GroupBy(f => (f.Key, f.Kind)).ToDictionary(g => g.Key, g => g.ToList());
        var (gone, unseen, newer) = (new List<Finding>(), 0, new List<Finding>());
        int worse = 0, better = 0, same = 0;
        foreach (var f in before.Findings)
        {
            var twin = open.GetValueOrDefault((f.Key, f.Kind))?.Where(o => o.Evidence == f.Evidence && Math.Abs(o.X - f.X) + Math.Abs(o.Y - f.Y) < 15).OrderBy(o => o.Subject == f.Subject ? 0 : 1).ThenBy(o => Math.Abs(o.X - f.X) + Math.Abs(o.Y - f.Y)).FirstOrDefault();
            if (twin is null) { if (Measured(after, f)) gone.Add(f); else unseen++; continue; }
            open[(f.Key, f.Kind)].Remove(twin);
            double change = Math.Abs(twin.Error) - Math.Abs(f.Error), noise = Math.Max(0.2, 0.15 * Math.Abs(f.Error));
            if (change > noise) worse++; else if (change < -noise) better++; else same++;
        }
        int unseenBefore = 0;
        foreach (var f in open.Values.SelectMany(l => l)) if (Measured(before, f)) newer.Add(f); else unseenBefore++;

        return new Comparison
        {
            Before = $"{before.Name} {before.Build}".Trim(), After = $"{after.Name} {after.Build}".Trim(), Warnings = [.. warnings], Fixed = gone.Count, New = newer.Count, Worse = worse, Better = better, Unchanged = same,
            NotMeasuredAgain = unseen, NotMeasuredBefore = unseenBefore, NewFindings = [.. newer.OrderByDescending(f => f.Notice)], FixedFindings = [.. gone.OrderByDescending(f => f.Notice)],
            Scores = [.. from b in before.Scores
                join a in after.Scores on (b.Theme, b.Quantity, b.Compared, b.Against, b.Independent) equals (a.Theme, a.Quantity, a.Compared, a.Against, a.Independent)
                select new ScoreChange { Score = $"{a.Theme} {a.Quantity}: {a.Compared} against {a.Against}", Before = b.Within, After = a.Within, Verdict = a.WithinLow > b.WithinHigh ? "better" : a.WithinHigh < b.WithinLow ? "worse" : a.Within == b.Within ? "same" : "no clear change" }]
        };
    }

    // A place that nobody looked at again is not a fixed place.
    private static bool Measured(Report r, Finding f)
    {
        if (f.Cause == Cause.Drawing) return r.Tiles.Any(t => Math.Abs(t[0] - f.X) < t[2] / 2 - 16 && Math.Abs(t[1] - f.Y) < t[2] / 2 - 16);
        return r.Scores.Any(s => s.Theme == f.Theme && s.Quantity == f.Quantity && s.Against == f.Evidence) && f.X >= r.Area[0] && f.X <= r.Area[2] && f.Y >= r.Area[1] && f.Y <= r.Area[3];
    }
}

public sealed class Limit
{
    public string Theme { get; init; } = "";
    public string Quantity { get; init; } = "";
    public string? Against { get; init; }
    public string Compared { get; init; } = "package";
    public double WithinAtLeast { get; init; }
    public int SamplesAtLeast { get; init; } = 30;
}

public sealed class Thresholds
{
    public Limit[] Limits { get; init; } = [];
    public int? NewFindingsAtMost { get; init; }

    public static Thresholds Load(string path) => JsonSerializer.Deserialize<Thresholds>(File.ReadAllBytes(path), Json.Strict) is { } t && (t.Limits.Length > 0 || t.NewFindingsAtMost is not null) ? t : throw new InvalidDataException($"{path} sets no limits.");

    // A limit fails only when the whole uncertainty range is below it, and a limit without enough samples fails too: unknown is not good.
    public List<string> Failures(Report report, Comparison? comparison)
    {
        var failures = new List<string>();
        foreach (var l in Limits)
        {
            var scores = report.Scores.Where(s => s.Theme == l.Theme && s.Quantity == l.Quantity && s.Compared == l.Compared && (l.Against is null || s.Against == l.Against)).ToArray();
            string name = $"{l.Theme} {l.Quantity}, {l.Compared}{(l.Against is null ? "" : " against " + l.Against)}";
            if (scores.Length == 0) { failures.Add($"{name}: not measured"); continue; }
            foreach (var s in scores)
                if (s.Samples < l.SamplesAtLeast) failures.Add($"{name}: only {s.Samples} samples against {s.Against}, {l.SamplesAtLeast} needed");
                else if (s.WithinHigh < l.WithinAtLeast) failures.Add(FormattableString.Invariant($"{name}: {s.Within:0.0%} within tolerance against {s.Against} (at most {s.WithinHigh:0.0%} with uncertainty), {l.WithinAtLeast:0.0%} needed"));
        }
        if (NewFindingsAtMost is { } most && comparison is not null && comparison.New + comparison.Worse > most) failures.Add($"{comparison.New} new and {comparison.Worse} worse places since the last run, {most} allowed");
        if (NewFindingsAtMost is not null && comparison is null) failures.Add("new_findings_at_most needs an earlier report to compare with");
        return failures;
    }
}
