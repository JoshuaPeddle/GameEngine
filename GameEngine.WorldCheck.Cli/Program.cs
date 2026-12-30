using System.Text.Json;
using GameEngine.WorldCheck;

const string Help = """
    worldcheck run CONFIG --out DIR [--quick] [--captures DIR] [--no-capture] [--only roads,buildings] [--seed N] [--top N] [--before REPORT] [--answers FILE] [--table] [--keep-captures]
        Checks a game world and writes report.json, report.html and pictures.
    worldcheck plan CONFIG --out FILE [--quick] [--seed N]
        Writes the capture requests of a run, for games that are captured by hand or on another machine.
    worldcheck compare BEFORE AFTER --out DIR
        Compares two report.json files.
    worldcheck test REPORT --limits FILE [--before REPORT]
        Ends with code 1 if a limit is broken.
    worldcheck prove [--out DIR] [--seed N] [--towns N]
        Plants known errors in invented worlds and reports how well the checker finds them.
    Every command prints JSON on the standard output and progress on the standard error.
    """;

string? Option(string name) => Array.IndexOf(args, "--" + name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
bool Flag(string name) => args.Contains("--" + name);
string Need(string name) => Option(name) ?? throw new ArgumentException($"--{name} is missing.");
string Positional(int i) => args.Length > i && !args[i].StartsWith("--", StringComparison.Ordinal) ? args[i] : throw new ArgumentException("A file name is missing.");
int? Whole(string name) => Option(name) is { } v ? int.Parse(v) : null;
void Print(object o) => Console.WriteLine(JsonSerializer.Serialize(o, Report.JsonOptions));

var flags = new Dictionary<string, string[]>
{
    ["run"] = ["out", "quick", "captures", "no-capture", "only", "seed", "top", "before", "answers", "table", "keep-captures"], ["plan"] = ["out", "quick", "seed"], ["compare"] = ["out"], ["test"] = ["limits", "before"], ["prove"] = ["out", "seed", "towns"]
};

try
{
    if (args.Length > 0 && flags.TryGetValue(args[0], out var known) && args.Skip(1).FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal) && !known.Contains(a[2..])) is { } wrong)
        throw new ArgumentException($"{wrong} is not a flag of \"{args[0]}\". There are: {string.Join(", ", known.Select(k => "--" + k))}.");
    switch (args.FirstOrDefault())
    {
        case "run":
            Print(CheckRun.Run(CheckConfig.Load(Positional(1)), new RunOptions
            {
                Output = Need("out"), Quick = Flag("quick"), Captures = Option("captures"), Capture = !Flag("no-capture"), Only = Option("only")?.Split(',') ?? [], Seed = Whole("seed"), Top = Whole("top") ?? 30,
                Before = Option("before"), Answers = Option("answers"), Table = Flag("table"), KeepCaptures = Flag("keep-captures"), Progress = Console.Error.WriteLine
            }));
            return 0;
        case "plan":
        {
            var config = CheckConfig.Load(Positional(1));
            var plan = SamplePlanner.Plan(config.Open(Flag("quick"), Whole("seed")), Flag("quick") ? config.QuickTiles : config.FullTiles);
            plan.Save(Need("out"));
            Print(new { requests = plan.Requests.Length, file = Path.GetFullPath(Need("out")) });
            return 0;
        }
        case "compare":
        {
            var comparison = Comparison.Of(Report.Load(Positional(1)), Report.Load(Positional(2)));
            Directory.CreateDirectory(Need("out"));
            File.WriteAllText(Path.Combine(Need("out"), "comparison.json"), JsonSerializer.Serialize(comparison, Report.JsonOptions));
            HtmlReport.SaveComparison(comparison, Path.Combine(Need("out"), "comparison.html"));
            Print(new { comparison.Fixed, comparison.Better, comparison.Unchanged, comparison.Worse, comparison.New, comparison.NotMeasuredAgain, comparison.NotMeasuredBefore, comparison.Warnings });
            return 0;
        }
        case "test":
        {
            var report = Report.Load(Positional(1));
            var failures = Thresholds.Load(Need("limits")).Failures(report, Option("before") is { } before ? Comparison.Of(Report.Load(before), report) : null);
            Print(new { passed = failures.Count == 0, failures });
            return failures.Count == 0 ? 0 : 1;
        }
        case "prove":
        {
            var proof = GameEngine.WorldCheck.Synthetic.Proof.Run(Whole("seed") ?? 1, Whole("towns") ?? 4);
            if (Option("out") is { } folder)
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "proof.json"), JsonSerializer.Serialize(proof, Report.JsonOptions));
            }
            Print(proof);
            return 0;
        }
        default:
            Console.Error.WriteLine(Help);
            return args.Length == 0 || args[0] is "help" or "--help" ? 0 : 2;
    }
}
catch (Exception e) when (e is ArgumentException or IOException or InvalidDataException or InvalidOperationException or JsonException or FormatException)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}
