using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;
using GameEngine.Editor.Graph.Worker;

namespace GameEngine.Editor.Graph.Tests;

// The graph is read from code, so running the code is the independent check on it.
[Parallelizable(ParallelScope.All)]
public class TraceTests
{
    private const double Frame = 1 / 60.0;

    private static Task<PlayedScene> Start(string name, out Extraction.ExtractedScene scene)
    {
        scene = Sources.Demo.Extract(name);
        return TracedScene.Compile(Sources.Demo.Compilation, scene, Sources.Demo.Folder).StartAsync(1280, 800);
    }

    private static Task<PlayResponse?> Tick(PlayedScene game, string? down = null, string? up = null, int ticks = 1) => game.AskAsync(new PlayRequest
    {
        Id = 0, Operation = PlayRequest.Advance, Ticks = Enumerable.Repeat(Frame, ticks).ToArray(), KeysDown = down == null ? [] : [down], KeysUp = up == null ? [] : [up]
    });

    [Test]
    public async Task EveryPhaseChangeSeenInPlayIsOnTheGraph()
    {
        using var game = await Start("SceneVoidSiege", out var extracted);
        var known = extracted.Logic.Machines.Single().Transitions.Select(t => (t.From, t.To)).ToHashSet();
        string Phase() => game.CurrentStages()!.Single().Split(':')[^1];
        var seen = new List<(string, string)>();
        string last = Phase();
        foreach (var key in new[] { "Space", "F" })
        {
            await Tick(game, down: key);
            for (int i = 0; i < 60 * 90 && last != "Defeat"; i++)
            {
                await Tick(game, up: i == 5 ? key : null);
                string now = Phase();
                if (now != last) seen.Add((last, now));
                bool cleared = now == "Upgrade" && last != now;
                last = now;
                if (cleared) break;
            }
        }

        Assert.That(seen, Has.Count.GreaterThan(1));
        Assert.That(seen.Where(s => !known.Contains(s)), Is.Empty);
    }

    [TestCase("SceneVoidSiege", "state:Phase:Ready")]
    [TestCase("SceneVoidBastion", "state:Phase:Planning")]
    public async Task ARunningSceneSaysWhichStageItIsIn(string name, string expected)
    {
        using var game = await Start(name, out _);

        Assert.That(game.CurrentStages(), Is.EqualTo(new[] { expected }));
    }

    [Test]
    public async Task AStepLightsUpWhenItsCodeRunsAndOnlyThen()
    {
        using var game = await Start("SceneVoidSiege", out var extracted);
        var start = extracted.Logic.Methods.Values.Single(m => m.Title == "Start wave").Body.Steps.OfType<ActionStep>().First(s => s.Kind == StepKind.State);
        var heat = new HeatMap(game.Counts.Length);
        for (int i = 0; i < 30; i++) { await Tick(game); heat.Update(game.Counts, Frame); }
        Assert.That(heat[start.Site], Is.Zero);

        await Tick(game, down: "Space");
        heat.Update(game.Counts, Frame);

        Assert.That(game.Counts[start.Site], Is.EqualTo(1));
        Assert.That(heat[start.Site], Is.GreaterThan(0.9f));
    }

    [Test]
    public async Task ThePictureComesAcross()
    {
        using var game = await Start("SceneVoidSiege", out _);
        await game.AskAsync(new PlayRequest { Id = 0, Operation = PlayRequest.Advance, Ticks = [Frame, Frame], Picture = true });
        using var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(game.Width, game.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));
        game.ReadPicture(bitmap.GetPixels(), bitmap.RowBytes);

        Assert.That(bitmap.Pixels.Distinct().Count(), Is.GreaterThan(50));
    }

    // The engine clears to white, which would be two bright bars in the editor.
    [Test]
    public async Task BesideTheGameItIsBlack()
    {
        using var game = await Start("SceneVoidSiege", out _);
        game.Resize(900, 200);
        await game.AskAsync(new PlayRequest { Id = 0, Operation = PlayRequest.Advance, Ticks = [Frame], Picture = true });
        using var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(game.Width, game.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));
        game.ReadPicture(bitmap.GetPixels(), bitmap.RowBytes);

        Assert.That(new[] { bitmap.GetPixel(5, 100), bitmap.GetPixel(894, 100) }, Is.All.EqualTo(SkiaSharp.SKColors.Black));
        Assert.That(bitmap.Pixels.Distinct().Count(), Is.GreaterThan(50));
    }
}
