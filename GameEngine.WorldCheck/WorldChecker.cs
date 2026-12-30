using System.Diagnostics;
using System.Text.Json;
using GameEngine.WorldCheck.Checks;

namespace GameEngine.WorldCheck;

public sealed class CheckConfig
{
    public string Name { get; init; } = "World";
    public string Package { get; init; } = "";
    public string? Sources { get; init; }
    public string[] References { get; init; } = [];
    public string[]? CaptureCommand { get; init; }
    public int CaptureTimeoutS { get; init; } = 1800;
    public double[]? Area { get; init; }
    public NamedArea[] NamedAreas { get; init; } = [];
    public int Seed { get; init; } = 1;
    public int QuickTiles { get; init; } = 40;
    public int FullTiles { get; init; } = 240;

    public static CheckConfig Load(string path)
    {
        var config = JsonSerializer.Deserialize<CheckConfig>(File.ReadAllBytes(path), Json.Strict) ?? throw new InvalidDataException($"{path} is empty.");
        if (config.CaptureTimeoutS <= 0) throw new InvalidDataException($"{path}: capture_timeout_s is {config.CaptureTimeoutS}; it must be more than 0.");
        foreach (var box in config.NamedAreas.Select(a => a.Box).Append(config.Area).OfType<double[]>())
            if (box.Length != 4 || !Limits.Sane(box) || box[0] >= box[2] || box[1] >= box[3]) throw new InvalidDataException($"{path}: an area must be [west, south, east, north] in local metres, at most {Limits.Widest / 1000:0} km wide. This one is [{string.Join(", ", box)}].");
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string At(string p) => Path.GetFullPath(Path.Combine(folder, p));
        return new CheckConfig
        {
            Name = config.Name, Package = At(config.Package), Sources = config.Sources is { } s ? At(s) : null, References = [.. config.References.Select(At)], CaptureCommand = config.CaptureCommand, CaptureTimeoutS = config.CaptureTimeoutS, Area = config.Area, NamedAreas = config.NamedAreas,
            Seed = config.Seed, QuickTiles = config.QuickTiles, FullTiles = config.FullTiles
        };
    }

    public CheckContext Open(bool quick = false, int? seed = null, IReadOnlyCollection<string>? only = null) => new(LayerSet.Load(Package), Sources is null ? null : LayerSet.Load(Sources), References.Select(LayerSet.Load),
        new CheckOptions { NamedAreas = NamedAreas, Seed = seed ?? Seed, Quick = quick, Only = only ?? [], Area = Area is { Length: 4 } a ? new Box(a[0], a[1], a[2], a[3]) : null });
}

public static class WorldChecker
{
    public static IReadOnlyCollection<string> Themes { get; } =
        ["roads", "road_surface", "paint", "sidewalks", "parking", "buildings", "trees", "water", "terrain", "surface_height", "canopy", "poles", "signs", "barriers", "airfield", "areas", "places", "image", "intensity", "landcover", "photos"];

    public static IReadOnlyList<IWorldCheck> Checks { get; } =
        [new RoadCheck(), new JunctionCheck(), new PaintCheck(), new BuildingCheck(), new TreeCheck(), new WireCheck(), new LotCheck(), new WaterCheck(), new TerrainCheck(), new PointCheck("poles", 10, 4), new PointCheck("signs", 15, 6), new SeamCheck(), new SurfaceCheck(), new StreetCheck()];

    public static void Capture(string[] command, string requests, string output, TimeSpan? limit = null, bool pass = true)
    {
        var time = limit ?? TimeSpan.FromMinutes(30);
        if (time <= TimeSpan.Zero) throw new ArgumentException("The time limit for captures must be more than 0.");
        Directory.CreateDirectory(output);
        var start = new ProcessStartInfo(command[0]) { WorkingDirectory = Path.GetDirectoryName(command[0]) is { Length: > 0 } d ? d : Environment.CurrentDirectory, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (string a in pass ? command[1..].Concat(["--requests", Path.GetFullPath(requests), "--out", Path.GetFullPath(output)]) : command[1..]) start.ArgumentList.Add(a);
        using var process = Started(start);
        // The game gets streams of its own. With ours, a process it leaves behind would keep whoever reads this tool's output waiting.
        string last = "";
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) last = " Its last message was: " + e.Data.Trim(); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.StandardInput.Close();
        // Waiting for the end of the output would wait for every process the game left behind, so only the game itself is watched.
        var clock = Stopwatch.StartNew();
        while (!process.HasExited && clock.Elapsed < time) Thread.Sleep(20);
        if (!process.HasExited)
        {
            process.Kill(true);
            throw new InvalidOperationException($"The capture command did not finish within {time.TotalSeconds:0} seconds and was stopped.{last}");
        }
        if (process.ExitCode != 0) throw new InvalidOperationException($"The capture command ended with code {process.ExitCode}.{last}");
    }

    private static Process Started(ProcessStartInfo start)
    {
        try { return Process.Start(start) ?? throw new InvalidOperationException($"The capture command {start.FileName} did not start."); }
        catch (System.ComponentModel.Win32Exception e) { throw new InvalidOperationException($"The capture command {start.FileName} cannot be started: {e.Message}"); }
    }

    public static void LoadTops(CheckContext c, RequestFile requests, string folder)
    {
        var loaded = LayerSet.Together(() => requests.Requests.Where(r => r.Kind == "top").AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(r => { var notes = new List<string>(); return (Frame: CaptureFrame.Load(folder, r, notes), Notes: notes); }).ToArray());
        c.Tops = [.. loaded.Select(l => l.Frame).OfType<CaptureFrame>()];
        c.Notes.AddRange(loaded.SelectMany(l => l.Notes));
        c.Views = requests.Requests.Where(r => r.Kind == "view").Select(r => (r.Id, View: LoadView(folder, r, c))).Where(v => v.View is not null).ToDictionary(v => v.Id, v => v.View!);
        c.ViewPictures = requests.Requests.Where(r => r.Kind == "view").Select(r => (r.Id, File: Path.Combine(folder, r.Id + ".color.png"))).Where(v => File.Exists(v.File)).ToDictionary(v => v.Id, v => v.File);
        if (requests.Requests.Select(r => Path.Combine(folder, r.Id + ".json")).FirstOrDefault(File.Exists) is not { } first) return;
        using var d = JsonDocument.Parse(File.ReadAllBytes(first));
        c.Build = string.Join(", ", new[] { "build", "package", "quality" }.Where(k => d.RootElement.TryGetProperty(k, out _)).Select(k => $"{k} {d.RootElement.GetProperty(k)}"));
    }

    private static ViewFrame? LoadView(string folder, CaptureRequest r, CheckContext c)
    {
        var flat = CaptureFrame.Load(folder, r, c.Notes);
        if (flat is null || r.Position is not { Length: 3 } p) return null;
        double Number(object o) => double.Parse(o.ToString()!, System.Globalization.CultureInfo.InvariantCulture);
        var at = new P2(Number(p[0]), Number(p[1]));
        string high = p[2].ToString()!;
        double z = high.StartsWith("ground", StringComparison.Ordinal) ? c.Ground(at) + (high.Contains('+') ? Number(high[(high.IndexOf('+') + 1)..]) : 0) : Number(high);
        var depth = CaptureFrame.Numbers<float>(Path.Combine(folder, r.Id + ".depth.f32"), flat.Width * flat.Height, c.Notes);
        return depth is null ? null : new ViewFrame(new Camera(at, z, r.Heading ?? 0, r.Pitch ?? 0, r.Roll ?? 0, r.Hfov ?? 60, flat.Width, flat.Height), flat.Class, depth);
    }

    public static Report Run(CheckContext c, string name, Action<IReadOnlyList<Measurement>>? inspect = null)
    {
        LayerSet.Together(() => { Registration.Estimate(c); return true; });
        var measurements = new List<Measurement>();
        var seconds = new Dictionary<string, double>();
        foreach (var check in Checks.Where(k => c.Options.Only.Count == 0 || c.Options.Only.Contains(k.Theme)))
        {
            long start = Stopwatch.GetTimestamp();
            measurements.AddRange(LayerSet.Together(() => check.Run(c).ToList()));
            seconds[check.Theme] = Math.Round(Stopwatch.GetElapsedTime(start).TotalSeconds, 1);
        }
        inspect?.Invoke(measurements);
        return Report.From(c, name, measurements, seconds);
    }

    public static void SaveTable(IReadOnlyList<Measurement> measurements, string path)
    {
        using var w = new StreamWriter(path);
        w.WriteLine("theme,quantity,kind,subject,street,x,y,tolerance,unit,stage,layer,independent,value,value_y,sigma,text");
        foreach (var m in measurements)
            foreach (var r in m.Readings)
                w.WriteLine(FormattableString.Invariant($"{m.Subject.Theme},{m.Quantity},{m.Subject.Kind},\"{m.Subject.Id}\",\"{m.Subject.Street}\",{m.Subject.Position.X:0.0},{m.Subject.Position.Y:0.0},{m.Tolerance:0.##},{m.Unit},{r.Stage},{r.Layer},{r.Independent},{r.X:0.###},{r.Y:0.###},{r.Sigma:0.###},{r.Text}"));
    }
}
