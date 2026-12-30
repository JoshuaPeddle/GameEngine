using System.Text.Json;

namespace GameEngine.WorldCheck;

public sealed class RunOptions
{
    public string Output { get; init; } = "";
    public bool Quick { get; init; }
    public bool Capture { get; init; } = true;
    public string? Captures { get; init; }
    public string[] Only { get; init; } = [];
    public int? Seed { get; init; }
    public int Top { get; init; } = 30;
    public string? Before { get; init; }
    public string? Answers { get; init; }
    public bool Table { get; init; }
    public bool KeepCaptures { get; init; }
    public Action<string>? Progress { get; init; }
}

public sealed class RunSummary
{
    public string Report { get; init; } = "";
    public string Page { get; init; } = "";
    public int Measurements { get; init; }
    public int Findings { get; init; }
    public Tally[] Totals { get; init; } = [];
    public string[] Shifts { get; init; } = [];
    public string[] Patterns { get; init; } = [];
    public string[] Worst { get; init; } = [];
    public string[] NotChecked { get; init; } = [];
}

// The whole procedure in one call, for the command line and for tools that wrap the library.
public static class CheckRun
{
    private const int MostPairs = 40;

    public static RunSummary Run(CheckConfig config, RunOptions options)
    {
        string At(string name) => Path.Combine(options.Output, name);
        void Say(string text) => options.Progress?.Invoke(text);
        if (options.Only.FirstOrDefault(o => WorldChecker.Checks.All(k => k.Theme != o)) is { } unknown) throw new ArgumentException($"\"{unknown}\" is not a check. There are: {string.Join(", ", WorldChecker.Checks.Select(k => k.Theme))}.");
        Directory.CreateDirectory(options.Output);
        var context = config.Open(options.Quick, options.Seed, options.Only);
        string? captures = options.Captures;
        if (captures is null && options.Capture && config.CaptureCommand is { Length: > 0 } command)
        {
            var plan = SamplePlanner.Plan(context, options.Quick ? config.QuickTiles : config.FullTiles);
            plan.Save(At("requests.json"));
            captures = At("captures");
            Say($"Asking the game for {plan.Requests.Length} captures");
            WorldChecker.Capture(command, At("requests.json"), captures, TimeSpan.FromSeconds(config.CaptureTimeoutS));
        }
        if (captures is not null)
        {
            string requests = File.Exists(At("requests.json")) && options.Captures is null ? At("requests.json") : Path.Combine(captures, "requests.json");
            if (!File.Exists(requests)) requests = Path.Combine(captures, "..", "requests.json");
            WorldChecker.LoadTops(context, RequestFile.Load(requests), captures);
            Say($"{context.Tops.Count} captures read");
        }

        var report = WorldChecker.Run(context, config.Name, m => { if (options.Table) WorldChecker.SaveTable(m, At("measurements.csv")); });
        Say($"{report.Measurements} measurements, {report.FindingCount} differences; drawing pictures");
        Directory.CreateDirectory(At("pictures"));
        var pictures = new Pictures(context);
        var worst = report.Worst(options.Top).ToList();
        var examples = report.Patterns.Take(30).Select(p => report.Findings.First(f => f.Pattern == p.Id)).ToList();
        foreach (var f in worst.Concat(examples).DistinctBy(f => f.Rank))
        {
            f.Picture = $"pictures/{f.Rank:00000}.jpg";
            pictures.Save(f, At(f.Picture));
        }
        pictures.SaveHeatMap(report, At("heat.png"));
        var photos = Checks.StreetCheck.Photos(context).ToArray();
        if (photos.Length > MostPairs)
        {
            // Drawing hundreds of pairs takes far longer than measuring them, so the photos with the most noticeable differences go first.
            var notice = report.Findings.Where(f => f.Theme == "views").GroupBy(f => f.Subject.Split('/')[0]).ToDictionary(g => g.Key, g => g.Sum(f => f.Notice));
            report.Notes = [.. report.Notes, $"{photos.Length} photos were measured; picture pairs are drawn only for the {MostPairs} with the most noticeable differences."];
            photos = [.. photos.OrderByDescending(p => notice.GetValueOrDefault(p.Id)).Take(MostPairs)];
        }
        report.Save(At("report.json"));
        foreach (var (layer, photo, id) in photos) pictures.SavePhotoPair(layer, photo, id, At($"pictures/{id}.jpg"));
        var questions = photos.Select(p => new Question
        {
            Id = p.Id, Pictures = [$"pictures/{p.Id}.jpg"], Options = ["nothing important is wrong", "something important is wrong", "cannot tell"],
            Text = $"A photo of the real place ({p.Photo.Text("date", "date unknown")}), then the game's data and, if present, what the game draws from the same camera. Which visible things are missing, extra, too large, too small or in the wrong place? Name them in the note. Ignore vehicles, weather and the season, and remember that newer or older buildings may be a real change."
        }).Concat(worst.Select(f => new Question
        {
            Id = f.Subject + "/" + f.Quantity, Pictures = [f.Picture!], Options = ["real error", "not an error", "cannot tell"],
            Text = $"The panels show one place from above: first the evidence, then the game's data, then (if present) what the game draws. The checker says: {f.What}. Is that right?"
        }));
        File.WriteAllBytes(At("questions.json"), JsonSerializer.SerializeToUtf8Bytes(questions, Json.Options));
        var judgements = options.Answers is { } a ? JsonSerializer.Deserialize<Judgement[]>(File.ReadAllBytes(a), Json.Options) ?? [] : [];
        HtmlReport.Save(report, worst, examples, At("report.html"), options.Before is { } before ? Comparison.Of(Report.Load(before), report) : null, judgements, [.. photos.Select(p => $"pictures/{p.Id}.jpg")]);
        // A full run writes gigabytes. The pictures in the report already hold what a reader needs.
        if (options.Captures is null && captures is not null && !options.KeepCaptures) Directory.Delete(captures, true);
        return new RunSummary
        {
            Report = Path.GetFullPath(At("report.json")), Page = Path.GetFullPath(At("report.html")), Measurements = report.Measurements, Findings = report.FindingCount, Totals = report.Totals, Shifts = [.. report.Shifts.Select(s => s.What)],
            Patterns = [.. report.Patterns.Take(15).Select(p => $"{p.Cause}: {p.What}")], Worst = [.. worst.Take(10).Select(f => FormattableString.Invariant($"{f.Cause}: {f.What} ({f.Street}, {f.X:0}, {f.Y:0})"))], NotChecked = report.NotChecked
        };
    }
}
