using GameEngine.Core;
using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Rendering;
using GameEngine.Editor.Graph.Runtime;
using GameEngine.Editor.Graph.Worker;
using SkiaSharp;

namespace GameEngine.Editor.Graph.Desktop;

internal static class Exporter
{
    private const string Usage = """
        --export <folder> --project <file.csproj> [--scene <Name>] [--view overview|flow|<event or method title>]
                 [--expand <depth>] [--looks] [--code] [--scale <number>] [--play <seconds>] [--hold <key,key>]
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        try { return await ExportAsync(args); }
        catch (Exception problem) when (problem is ArgumentException or TraceException or FormatException or IOException or InvalidOperationException)
        {
            Console.Error.WriteLine(problem.Message);
            return 1;
        }
    }

    private static async Task<int> ExportAsync(string[] args)
    {
        string? folder = Value("--export"), path = Value("--project");
        if (folder == null || path == null) { Console.Error.WriteLine(Usage); return 2; }
        folder = Directory.CreateDirectory(folder).FullName;
        var project = await LogicProject.OpenAsync(path);
        var scenes = Value("--scene") is { } only ? only.Split(',') : project.Scenes.Select(s => s.Name).ToArray();
        var options = new ViewOptions { ShowLooks = args.Contains("--looks"), ShowCode = args.Contains("--code"), ExpandDepth = int.Parse(Value("--expand") ?? "0") };
        float scale = float.Parse(Value("--scale") ?? "1.5", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var name in scenes)
        {
            var extracted = project.Extract(name);
            var logic = extracted.Logic;
            string view = Value("--view") ?? "overview";
            var graph = view switch
            {
                "overview" => OverviewBuilder.Build(logic, options),
                "flow" => FlowBuilder.Everything(logic, options),
                _ when logic.Events.FirstOrDefault(e => e.Title == view) is { } item => FlowBuilder.Event(logic, item, options),
                _ when logic.Methods.Values.FirstOrDefault(m => m.Title == view) is { } method => FlowBuilder.Method(logic, method, options),
                _ => throw new ArgumentException($"'{view}' is not an event or method of {name}.")
            };
            var state = new PaintState();
            if (Value("--play") is { } seconds)
            {
                using var trace = await TracedScene.Compile(project.Compilation, extracted, project.Folder).StartAsync(1280, 800);
                var stages = await PlayAsync(trace, double.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture), Value("--hold"));
                var counts = trace.Counts.ToArray();
                state = new PaintState { Count = site => trace.Unmeasured.Contains(site) ? null : counts[site], Heat = site => counts[site] > 0 ? 0.35f : 0, Current = stages };
            }
            using var bitmap = GraphPainter.ToBitmap(graph, scale, state);
            string file = Path.Combine(folder, $"{name}-{string.Concat(view.Split(Path.GetInvalidFileNameChars())).Replace(' ', '-').ToLowerInvariant()}{(state.Count == null ? "" : "-played")}.png");
            using (var stream = File.Create(file)) bitmap.Encode(stream, SKEncodedImageFormat.Png, 100);
            Console.WriteLine($"{file}  {bitmap.Width}x{bitmap.Height}  {logic.Events.Count} events, {logic.Methods.Count} behaviours, {logic.StepCount} steps, {logic.Machines.Count} state machines");
        }
        return 0;

        string? Value(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static async Task<IReadOnlySet<string>> PlayAsync(PlayedScene game, double seconds, string? keys)
    {
        var held = (keys ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(k => Enum.Parse<GeKeys>(k).ToString()).ToArray();
        for (int frame = 0; frame < seconds * 60; frame++)
        {
            await game.AskAsync(new PlayRequest { Id = 0, Operation = PlayRequest.Advance, Ticks = [1 / 60.0], KeysDown = frame % 60 == 5 ? held : [], KeysUp = frame % 60 == 35 ? held : [] });
            if (game.Problem is { } problem) throw new InvalidOperationException(problem);
        }
        return game.CurrentStages() ?? new HashSet<string>();
    }
}
