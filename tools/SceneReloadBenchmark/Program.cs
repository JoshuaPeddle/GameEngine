using System.Diagnostics;
using System.Text;
using GameEngine.Core;
using GameEngine.Editor.Magic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: SceneReloadBenchmark <project.csproj> <SceneName>");
    return 1;
}

string project = Path.GetFullPath(args[0]);
string sceneName = args[1];
var assets = new FileAssetSource(Path.GetDirectoryName(project));

var open = new double[5];
var discover = new double[open.Length];
var compile = new double[open.Length];
var start = new double[open.Length];
for (int i = 0; i < open.Length; i++)
{
    await using var compiler = new SceneProjectCompiler(project);
    open[i] = await Time(() => compiler.InitializeAsync());
    discover[i] = await Time(() => compiler.DiscoverScenesAsync());
    SceneCompilationResult? result = null;
    compile[i] = await Time(async () => result = await compiler.CompileAsync());
    var type = result!.SceneTypes.Single(candidate => candidate.Name == sceneName);
    using var engine = new Engine(audioEnabled: false, assetSource: assets);
    start[i] = await Time(() =>
    {
        engine.ChangeScene((Scene)Activator.CreateInstance(type)!);
        engine.Tick(0);
        return Task.CompletedTask;
    });
    if (engine.Fault is { } fault) throw new InvalidOperationException(fault.ToString());
}

Console.WriteLine("stage,first_ms,median_ms,min_ms,max_ms");
Report("reload: open the project", open);
Report("reload: discover scenes", discover);
Report("reload: compile and load", compile);
Report("start the scene", start);

await using (var editor = new SceneProjectCompiler(project))
{
    var scene = (await editor.DiscoverScenesAsync()).Single(candidate => candidate.Name == sceneName);
    try
    {
        double milliseconds = await Time(() => editor.UpdateSceneAsync(scene, scene.Source + "\n"));
        Console.WriteLine(FormattableString.Invariant($"UpdateSceneAsync succeeded in {milliseconds:F0} ms"));
    }
    catch (SceneCompilationException failure)
    {
        Console.WriteLine("UpdateSceneAsync failed: " + failure.Diagnostics[0]);
    }
}

using var workspace = MSBuildWorkspace.Create();
var opened = await workspace.OpenProjectAsync(project);
await opened.GetCompilationAsync();
var document = opened.Documents.Single(candidate => candidate.Name == sceneName + ".cs");
string source = (await document.GetTextAsync()).ToString();
var edits = new double[20];
for (int i = 0; i < edits.Length; i++)
{
    var text = SourceText.From(source + $"\ninternal static class Edit{i};\n", Encoding.UTF8);
    edits[i] = await Time(async () =>
    {
        var compilation = await document.WithText(text).Project.GetCompilationAsync();
        using var assembly = new MemoryStream();
        using var symbols = new MemoryStream();
        var emitted = compilation!.Emit(assembly, symbols);
        if (!emitted.Success) throw new InvalidOperationException(emitted.Diagnostics[0].ToString());
    });
}
Report("incremental edit with an encoding", edits);
return 0;

static async Task<double> Time(Func<Task> work)
{
    long began = Stopwatch.GetTimestamp();
    await work();
    return Stopwatch.GetElapsedTime(began).TotalMilliseconds;
}

static void Report(string stage, double[] values)
{
    double first = values[0];
    Array.Sort(values);
    Console.WriteLine(FormattableString.Invariant(
        $"{stage},{first:F0},{values[values.Length / 2]:F0},{values[0]:F0},{values[^1]:F0}"));
}
