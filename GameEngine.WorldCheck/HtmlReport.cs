using System.Globalization;
using System.Net;
using System.Text;

namespace GameEngine.WorldCheck;

public static class HtmlReport
{
    private const string Style = """
        :root{--page:#f9f9f9;--card:#fff;--ink:#191919;--soft:#666;--line:#e7e7e7;--mark:#257de0;--band:#b6d5f8}
        @media(prefers-color-scheme:dark){:root{--page:#0b0b0b;--card:#191919;--ink:#efefef;--soft:#9c9c9c;--line:#303030;--mark:#338ced;--band:#0f4a96}}
        *{box-sizing:border-box}body{margin:0;background:var(--page);color:var(--ink);font:15px/1.5 system-ui,sans-serif}main{max-width:1320px;margin:0 auto;padding:28px 20px 60px}
        h1{font-size:26px;margin:0 0 4px}h2{font-size:19px;margin:36px 0 8px}h3{font-size:16px;margin:0 0 4px}p{margin:4px 0 10px;max-width:80ch}.soft{color:var(--soft)}
        .card{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:14px 16px;margin:12px 0;overflow-x:auto}table{border-collapse:collapse;width:100%}
        th,td{text-align:left;padding:6px 10px;border-bottom:1px solid var(--line);vertical-align:top}th{font-weight:600;color:var(--soft);font-size:13px}td.n{text-align:right;font-variant-numeric:tabular-nums}
        img{max-width:100%;height:auto;border-radius:4px}.tag{display:inline-block;border:1px solid var(--line);border-radius:10px;padding:0 8px;font-size:12.5px;margin-right:4px}
        .bar{position:relative;width:170px;height:16px}.bar i{position:absolute;top:7px;height:2px;left:0;right:0;background:var(--line)}.bar b{position:absolute;top:5px;height:6px;border-radius:3px;background:var(--band)}.bar u{position:absolute;top:3px;width:10px;height:10px;margin-left:-5px;border-radius:5px;background:var(--mark)}
        """;

    public static readonly IReadOnlyDictionary<Cause, string> Causes = new Dictionary<Cause, string>
    {
        [Cause.Processing] = "processing: the package differs from the data it was made from",
        [Cause.Drawing] = "drawing: the game does not draw what its package says",
        [Cause.Data] = "data: the package differs from the real place",
        [Cause.Change] = "change: the evidence and the data are from different years",
        [Cause.Unclear] = "unclear: the evidence disagrees with itself or is weaker than the source"
    };

    private static readonly (string, string)[] Meanings =
    [
        ("trees cover", "share of the ground, roofs left out, that lies under tree crowns seen from straight above, in squares of 24 m. It is an area, not a count of trees or of squares that hold a tree."),
        ("roads offset", "distance from the stored middle of the road to the real one, sideways."),
        ("roads platform", "the widest the paving can be, from kerb to kerb or from shoulder to shoulder. Only a stored road wider than that is an error."),
        ("buildings roof shape", "for buildings of 250 m2 and more: the roof is at least this far off over a quarter of its area."),
        ("parking lot", "part of a flat, paved lot that is stored as bushes although the height data shows things as high as vehicles."),
        ("within tolerance", "share of the measured places, or of the measured road length. Drawn tiles count for the part of the town they stand for."),
        ("confidence", "chance that the error is larger than the tolerance, given the stated accuracy of the evidence.")
    ];

    public static void Save(Report r, IReadOnlyList<Finding> worst, IReadOnlyList<Finding> examples, string path, Comparison? comparison, IReadOnlyList<Judgement> judgements, IReadOnlyList<string>? photos = null)
    {
        var h = new StringBuilder();
        static string E(string s) => WebUtility.HtmlEncode(s);
        static string N(double v) => double.IsFinite(v) ? v.ToString("0.##", CultureInfo.InvariantCulture) : "";
        h.Append($"<!DOCTYPE html><html lang=en><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><title>{E(r.Name)}: world check</title><style>{Style}</style><main>");
        h.Append($"<h1>{E(r.Name)}: where the game differs from the real place</h1><p class=soft>{r.Measurements:N0} measurements, {r.FindingCount:N0} differences beyond tolerance, {r.Captures} captures, {r.Mode} run, seed {r.Seed}{(r.Build.Length > 0 ? ". Game: " + E(r.Build) : "")}</p>");
        h.Append("<p>A place is listed only when the error is larger than the tolerance and the measuring error together. Scores against data the game was built from can show mistakes in the making, never that the world is realistic.</p>");

        if (r.Shifts.Length > 0)
        {
            h.Append("<h2>One move that fixes many places</h2><div class=card><ul>");
            foreach (var s in r.Shifts) h.Append($"<li>{E(s.What)}{(s.Independent ? "" : " (not independent evidence)")}</li>");
            h.Append("</ul></div>");
        }
        foreach (var a in r.NamedAreas)
        {
            h.Append($"<h2>{E(a.Name)}</h2><p class=soft>A named area, looked at whole in every run. {a.Findings} differences, visibility sum {N(a.Notice)}.</p><div class=card><table><tr><th>What<th>Compared<th>With<th>Within tolerance<th>Typical difference<th>Samples</tr>");
            foreach (var s in a.Scores) h.Append($"<tr><td>{E(s.Theme)} {E(s.Quantity.Replace('_', ' '))}<td>{s.Compared}, {s.Proves}<td>{E(s.Against)}<td class=n>{s.Within:0%} ({s.WithinLow:0%} to {s.WithinHigh:0%})<td class=n>{(s.Unit.Length == 0 ? "" : $"{N(s.Bias)} {E(s.Unit)}")}<td class=n>{s.Samples}</tr>");
            h.Append("</table><ul>").Append(string.Concat(a.Worst.Select(w => $"<li>{E(w)}</li>"))).Append("</ul></div>");
        }
        h.Append("<h2>Repeated mistakes</h2><p class=soft>Each line is probably one thing to fix. Sorted by how much a driver would notice in total.</p><div class=card><table><tr><th>What<th>Places<th>Typical error (middle 80%)<th>Cause<th>Example</tr>");
        foreach (var p in r.Patterns.Take(30))
        {
            var example = examples.FirstOrDefault(f => f.Pattern == p.Id && f.Picture is not null);
            h.Append($"<tr><td>{E(p.What)}<td class=n>{p.Wrong} of {p.Measured}<td class=n>{(p.Unit.Length == 0 ? "" : $"{N(p.TypicalError)} {E(p.Unit)} ({N(p.SpreadLow)} to {N(p.SpreadHigh)})")}<td>{p.Cause.ToString().ToLowerInvariant()}<td>{(example is null ? "" : $"<a href='{E(example.Picture!)}'>picture</a>")}</tr>");
        }
        h.Append("</table></div>");

        h.Append("<h2>The worst places</h2><p class=soft>Ranked by the size of the error as seen from the nearest road, how busy and prominent the place is, and how sure the measurement is. At most two of each kind of mistake. Cyan: package outlines. Orange: evidence.</p>");
        int k = 0;
        foreach (var f in worst)
        {
            h.Append($"<div class=card><h3>{++k}. {E(f.What)}</h3><p><span class=tag>{f.Cause.ToString().ToLowerInvariant()}</span><span class=tag>{(f.Independent ? "independent evidence" : f.Cause == Cause.Drawing ? "game against its package" : "game's own source")}</span><span class=tag>confidence {f.Confidence:0%}</span> {E(f.Street)}, x {N(f.X)}, y {N(f.Y)}, {N(f.RoadDistance)} m from the road<br><span class=soft>{E(f.Reason)}</span></p>");
            if (f.Picture is not null) h.Append($"<img loading=lazy src='{E(f.Picture)}' alt='{E(f.What)}'>");
            h.Append("</div>");
        }

        foreach (var (proves, title, note) in new[] { ("realism", "Against independent evidence of the real place", "Only this table says anything about realism."), ("drawing", "What the game draws, against its own package", "Differences here are drawing errors."), ("processing", "The package, against the data it was made from", "Good scores here are expected and prove no realism.") })
        {
            h.Append($"<h2>{title}</h2><p class=soft>{note}</p><div class=card>");
            var rows = r.Scores.Where(s => s.Proves == proves).ToArray();
            if (rows.Length == 0) { h.Append("<p>Nothing was measured.</p></div>"); continue; }
            h.Append("<table><tr><th>What<th>Compared with<th>Within tolerance, 95% range<th><th>Tolerance<th>Typical difference (95% range)<th>9 of 10 below<th>Own measuring error<th>Samples<th>Roads covered<th>Date</tr>");
            foreach (var s in rows)
                h.Append($"<tr><td>{E(s.Theme)} {E(s.Quantity.Replace('_', ' '))}{(s.Compared == "capture" && proves == "realism" ? " as drawn" : "")}<td>{E(s.Against)}<td><div class=bar title='{s.WithinLow:0%} to {s.WithinHigh:0%}'><i></i><b style='left:{s.WithinLow * 100:0.#}%;width:{Math.Max(1, (s.WithinHigh - s.WithinLow) * 100):0.#}%'></b><u style='left:{s.Within * 100:0.#}%'></u></div><td class=n>{s.Within:0.0%} ({s.WithinLow:0%} to {s.WithinHigh:0%}){(s.WithinAfterRemoval is { } w ? $"<br><span class=soft>{w:0.0%} if the map's own shift of {N(Math.Sqrt(s.RemovedEast * s.RemovedEast + s.RemovedNorth * s.RemovedNorth))} m is left out</span>" : "")}<td class=n>{(s.Unit.Length == 0 ? "" : $"{N(s.Tolerance)} {E(s.Unit)}")}<td class=n>{(s.Unit.Length == 0 ? "" : $"{N(s.Bias)} ({N(s.BiasLow)} to {N(s.BiasHigh)})")}<td class=n>{(s.Unit.Length == 0 ? "" : N(s.P90))}<td class=n>{(s.Unit.Length == 0 ? "" : N(s.MeasuringError))}<td class=n>{s.Samples:N0}<td class=n>{s.Coverage:0%}<td>{E(s.Date)}</tr>");
            h.Append("</table></div>");
        }
        h.Append("<h2>Where the errors are</h2><p class=soft>Darker squares hold more and larger visible errors. Numbers are the worst places above. A pale square can also mean that nothing was measured there.</p><div class=card><img src='heat.png' alt='Map of errors'></div>");
        h.Append("<h2>What the words mean</h2><div class=card><ul>").Append(string.Concat(Meanings.Select(m => $"<li><b>{m.Item1}</b>: {m.Item2}</li>"))).Append("</ul></div>");
        h.Append("<h2>What this run cannot say</h2><div class=card><ul>").Append(string.Concat(r.NotChecked.Select(n => $"<li>{E(n)}</li>"))).Append("</ul></div>");
        if (photos is { Count: > 0 })
            h.Append("<h2>Beside photos</h2><p class=soft>From the same camera place, for a reader to judge. Credits and licences are in the photo layer.</p>").Append(string.Concat(photos.Select(p => $"<div class=card><img loading=lazy src='{E(p)}' alt='Photo beside the game'></div>")));
        if (judgements.Count > 0)
        {
            h.Append("<h2>Judged by a reader</h2><p class=soft>Answers to picture questions from a person or an AI model. They are opinions, kept apart from the measurements and not part of any score.</p><div class=card><table><tr><th>Question<th>Answer<th>Sure<th>Note<th>By</tr>");
            foreach (var j in judgements) h.Append($"<tr><td>{E(j.Id)}<td>{E(j.Answer)}<td class=n>{j.Confidence:0%}<td>{E(j.Note)}<td>{E(j.By)}</tr>");
            h.Append("</table></div>");
        }
        if (comparison is not null) h.Append("<h2>Since the last run</h2>").Append(Changes(comparison));
        h.Append("<h2>Evidence used</h2><div class=card><table><tr><th>Layer<th>Theme<th>Role<th>Date<th>Accuracy<th>Roads covered<th>Used to build<th>Licence</tr>");
        foreach (var l in r.Layers) h.Append($"<tr><td>{E(l.Id)}<td>{E(l.Theme)}<td>{l.Role}<td>{E(l.Date)}<td class=n>{N(l.AccuracyM)} m<td class=n>{l.Coverage:0%}<td>{E(l.UsedToBuild)}<td>{E(l.Licence)}</tr>");
        h.Append("</table></div>");
        if (r.Facts.Length > 0) h.Append("<h2>Published totals beside the package</h2><p class=soft>The published numbers may cover another area, so these are for a reader to weigh.</p><div class=card><ul>").Append(string.Concat(r.Facts.Select(n => $"<li>{E(n)}</li>"))).Append("</ul></div>");
        var noted = r.Layers.Where(l => l.Note is not null).ToArray();
        if (noted.Length > 0) h.Append("<h2>Limits of the evidence</h2><div class=card><ul>").Append(string.Concat(noted.Select(l => $"<li><b>{E(l.Id)}</b>: {E(l.Note!)}</li>"))).Append("</ul></div>");
        if (r.Notes.Length > 0) h.Append("<h2>Notes</h2><div class=card><ul>").Append(string.Concat(r.Notes.Take(60).Select(n => $"<li>{E(n)}</li>"))).Append("</ul></div>");
        h.Append("<h2>Kinds of cause</h2><div class=card><ul>").Append(string.Concat(Causes.Values.Select(c => $"<li>{c}</li>"))).Append("</ul></div></main></html>");
        File.WriteAllText(path, h.ToString());
    }

    public static void SaveComparison(Comparison c, string path) =>
        File.WriteAllText(path, $"<!DOCTYPE html><html lang=en><meta charset=utf-8><title>World check: before and after</title><style>{Style}</style><main><h1>Before and after</h1><p class=soft>{WebUtility.HtmlEncode(c.Before)} compared with {WebUtility.HtmlEncode(c.After)}</p>{Changes(c)}</main></html>");

    private static string Changes(Comparison c)
    {
        var h = new StringBuilder("<div class=card>");
        foreach (string w in c.Warnings) h.Append($"<p><b>Careful:</b> {WebUtility.HtmlEncode(w)}</p>");
        h.Append($"<p>{c.Fixed} places fixed, {c.Better} better, {c.Unchanged} unchanged, {c.Worse} worse, {c.New} new. {c.NotMeasuredAgain} earlier places were not measured again and {c.NotMeasuredBefore} listed now were not measured before; neither counts as progress or regression.</p><table><tr><th>Score<th>Before<th>After<th>Verdict</tr>");
        foreach (var s in c.Scores.Where(s => s.Verdict != "same")) h.Append($"<tr><td>{WebUtility.HtmlEncode(s.Score)}<td class=n>{s.Before:0.0%}<td class=n>{s.After:0.0%}<td>{s.Verdict}</tr>");
        h.Append("</table>");
        foreach (var (title, list) in new[] { ("New", c.NewFindings), ("Fixed", c.FixedFindings) })
            if (list.Length > 0) h.Append($"<h3>{title}</h3><ul>").Append(string.Concat(list.Take(15).Select(f => $"<li>{WebUtility.HtmlEncode($"{f.What} ({f.Street}, {f.X:0}, {f.Y:0})")}</li>"))).Append("</ul>");
        return h.Append("</div>").ToString();
    }
}

public sealed class Question
{
    public string Id { get; init; } = "";
    public string[] Pictures { get; init; } = [];
    public string Text { get; init; } = "";
    public string[] Options { get; init; } = [];
}

public sealed class Judgement
{
    public string Id { get; init; } = "";
    public string Answer { get; init; } = "";
    public double Confidence { get; init; }
    public string Note { get; init; } = "";
    public string By { get; init; } = "";
}
