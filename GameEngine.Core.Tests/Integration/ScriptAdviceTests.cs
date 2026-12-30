using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace GameEngine.Core.Tests.Integration;

/// <summary>
/// An agent does what a report tells it to, so a fix may be offered only when the counts prove it.
/// </summary>
public class ScriptAdviceTests
{
    private const double Step = 1.0 / 120;

    private sealed class CMark : Component;

    private sealed class Play(Action<Play> update, int entities = 1_000) : Scene
    {
        public EntityManager World => Entities;
        public int Frame;
        public double Sum;

        public Assets NewAssets(string manifest) => new(manifest, AssetSource);
        public Stream Open(string path) => AssetSource.Open(path);
        public ScriptMeasurement Time(string name) => Measure(name);

        public override void Initialize(EntityManager entityManager, InputManager input, AudioSystem? audio, Action<Scene?> reset)
        {
            for (int i = 0; i < entities; i++)
                entityManager.CreateEntity("enemy").With(new CTransform(new Vec2(i % 40 * 40, i / 40 * 40)));
        }

        public override void Update(EntityManager entityManager, SystemContainer systems, double deltaSeconds)
        {
            Frame++;
            update(this);
        }

        public void Think(int rounds)
        {
            for (int i = 0; i < rounds; i++) Sum += Math.Sin(i + Sum);
        }
    }

    private static Stream Files(string path)
    {
        if (path.Contains("missing", StringComparison.Ordinal)) throw new FileNotFoundException(path);
        if (path.EndsWith(".json", StringComparison.Ordinal))
            return new MemoryStream("""{ "textures": { "Boss": "boss.png", "Tree": "tree.png" } }"""u8.ToArray());
        using var bitmap = new SKBitmap(200, 200);
        return new MemoryStream(bitmap.Encode(SKEncodedImageFormat.Png, 100).ToArray());
    }

    private static Engine Load(Scene scene)
    {
        var engine = new Engine(null, audioEnabled: false, new DelegateAssetSource(Files));
        engine.SizeChanged(scene.VirtualWidth, scene.VirtualHeight);
        engine.ChangeScene(scene);
        engine.Tick(Step);
        engine.NotifyFirstPresent();
        Run(engine, 5);
        return engine;
    }

    private static void Run(Engine engine, int frames)
    {
        for (int i = 0; i < frames; i++) Assert.That(engine.Tick(Step), Is.True, () => $"{engine.Fault}");
    }

    private static ScriptReport Report(Action<Play> update, int frames = 40, int entities = 1_000)
    {
        using var engine = Load(new Play(update, entities));
        engine.StartScriptStats(new ScriptStatsOptions { BudgetSeconds = 1e-7 });
        Run(engine, frames);
        return engine.StopScriptStats()!;
    }

    private static void Spawn(Play play)
    {
        play.World.CreateEntity("bullet").With(new CTransform(Vec2.Zero)).With<CMark>();
        foreach (var bullet in play.World.GetEntitiesWithTag("bullet")) play.Sum += bullet.Id;
        foreach (var (_, _, transform) in play.World.GetEntitiesWithComponents<CMark, CTransform>()) play.Sum += transform.Position.X;
    }

    [Test]
    public void AGameThatSpawnsEveryFramePassesTheLimitsTheTemplateSets() =>
        Assert.Multiple(() =>
        {
            var report = Report(Spawn);
            Assert.That(() => new ScriptLimits { AssetDecodes = 0, FileReads = 0 }.Check(report), Throws.Nothing);
            Assert.That(report.PeakCounts.EntityScans, Is.EqualTo(1), "a spawned tag is searched for once, which is not a fault");
            Assert.That(report.PeakCounts.QueryRebuilds, Is.EqualTo(1));
        });

    [Test]
    public void AGameThatSpawnsEveryFrameIsGivenNothingToFix() =>
        Assert.That(Report(Spawn).Culprits.Select(culprit => culprit.Fix), Is.All.Null);

    [Test]
    public void SeveralPassesOfRealWorkAreNotBlamedOnTheWalk()
    {
        var culprit = Report(play =>
        {
            for (int phase = 0; phase < 3; phase++)
                foreach (var entity in play.World.GetEntities()) play.Think(60);
        }).Culprits[0];
        Assert.Multiple(() =>
        {
            Assert.That(culprit.Fix, Is.Null);
            Assert.That(culprit.Operation, Is.Null, "the walk is where the time went, not why");
            Assert.That(culprit.Line, Is.Not.Null, "the loop is still worth pointing at");
            Assert.That(culprit.Message, Does.Contain("Measure()"));
        });
    }

    [Test]
    public void ManyWalksAreNamedButTheGameDecidesWhatToDo()
    {
        var culprit = Report(play =>
        {
            for (int i = 0; i < 400; i++)
                foreach (var entity in play.World.GetEntities())
                    if (entity.Id == i) play.Sum++;
        }, frames: 240).Culprits[0];
        Assert.Multiple(() =>
        {
            Assert.That(culprit.Line, Is.Not.Null);
            Assert.That(culprit.Message, Does.Contain("400 times a frame").And.Contain("visiting 400,000 entities"));
            Assert.That(culprit.Fix, Is.Null);
        });
    }

    [Test]
    public void SearchingForManyTagsOnOneLineIsNotToldToSearchOnce()
    {
        var report = Report(play =>
        {
            var world = play.World;
            for (int i = 0; i < 200; i++) world.GetEntities()[i].Tag = $"enemy{i}-{play.Frame}";
            for (int i = 0; i < 200; i++) play.Sum += world.GetEntitiesWithTag($"enemy{i}-{play.Frame}").Count;
        });
        Assert.That(report.Culprits.Where(culprit => culprit.Operation == ScriptOperation.TagSearch).Select(culprit => culprit.Fix), Is.All.Null);
    }

    [Test]
    public void ALoadingScreenIsNotToldToLoadInInitialize()
    {
        var report = Report(play => { using var stream = play.Open($"part{play.Frame}.png"); play.Sum += stream.Length; });
        Assert.That(report.Culprits.Select(culprit => culprit.Fix), Is.All.Null);
    }

    [Test]
    public void DecodingTheSameImagesAgainIsToldToKeepThem()
    {
        var report = Report(play => play.NewAssets("assets.json").Dispose());
        Assert.That(report.Culprits[0].Fix, Does.Contain("Initialize"));
    }

    [Test]
    public void TwoLargeBoxesAreNotToldThatSplittingOneHelps()
    {
        using var engine = Load(new TwoFloors());
        engine.StartScriptStats(new ScriptStatsOptions { BudgetSeconds = 1e-7 });
        Run(engine, 20);
        Assert.That(engine.StopScriptStats()!.Culprits.Select(culprit => culprit.Fix), Is.All.Null);
    }

    private sealed class TwoFloors : Scene
    {
        public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
        {
            for (int i = 0; i < 2; i++)
                entities.CreateEntity("floor").With(new CTransform(new Vec2(-5_000, -900 - i * 100)))
                    .With(new CBoundingBox(new Vec2(5_000, 10), blockVision: false, blockMove: true));
            for (int i = 0; i < 400; i++)
                entities.CreateEntity("pebble").With(new CTransform(new Vec2(i % 20 * 20, i / 20 * 20)))
                    .With(new CBoundingBox(new Vec2(4, 4), blockVision: false, blockMove: false));
        }
    }

    [Test]
    public void AFileThatWillNotOpenIsCountedAndDoesNotHideWhatFollows()
    {
        var report = Report(play =>
        {
            try { play.Open("missing.png"); }
            catch (FileNotFoundException) { }
            Rename(play.World);
        });
        Assert.Multiple(() =>
        {
            Assert.That(report.PeakCounts.FileReads, Is.EqualTo(1));
            Assert.That(report.Culprits.Any(culprit => culprit.Operation == ScriptOperation.TagSearch), Is.True, report.ToText());
        });

        static void Rename(EntityManager world)
        {
            for (int i = 0; i < 300; i++)
            {
                var enemy = world.GetEntitiesWithTag("enemy")[0];
                enemy.Tag = "target";
                enemy.Tag = "enemy";
            }
        }
    }

    [Test]
    public void AnImageThatWillNotLoadDoesNotHideWhatFollows()
    {
        var report = Report(play =>
        {
            try { play.NewAssets("missing.json"); }
            catch (FileNotFoundException) { }
            play.NewAssets("assets.json").Dispose();
        });
        Assert.That(report.Operations.Single(use => use.Operation == ScriptOperation.AssetDecode).Seconds, Is.GreaterThan(0));
    }

    [Test, Retry(3)]
    public void MeasuringAHotMethodIsMostlyLeftOutAndTheCallsAreReported()
    {
        const int calls = 20_000;
        const int frames = 200;
        using var engine = Load(new Play(play =>
        {
            for (int i = 0; i < calls; i++)
                using (play.Time("Hot")) play.Sum++;
        }, entities: 1));
        engine.StartScriptStats(new ScriptStatsOptions { BudgetSeconds = 1e-7 });
        Run(engine, frames);
        engine.ScriptStats!.Reset();
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        Run(engine, frames);
        double spent = System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalSeconds / frames;
        var report = engine.StopScriptStats()!;

        TestContext.Out.WriteLine($"{spent / calls * 1e9:F0} ns a call, of which {report.AverageSeconds / calls * 1e9:F0} ns is reported. {report.Culprits[0].Message}");
        Assert.Multiple(() =>
        {
            Assert.That(report.Scopes.Single(scope => scope.Name.EndsWith("> Hot", StringComparison.Ordinal)).Calls, Is.EqualTo(calls));
            Assert.That(report.AverageSeconds, Is.LessThan(spent * 0.75));
        });

        NeedsAnOptimisedBuild();
        Assert.Multiple(() =>
        {
            Assert.That(report.Culprits[0].Message, Does.Contain("is the cost of measuring Play.Update > Hot, which ran 20,000 times a frame"));
            Assert.That(report.Culprits[0].Fix, Does.StartWith("Take Measure() out of Hot"));
        });
    }

    [Test]
    public void ANoticeThatThrowsFaultsTheEngineAndLeavesTheCountsRight()
    {
        using var engine = Load(new Play(play => play.World.GetEntities().ToList()));
        var stats = engine.StartScriptStats(new ScriptStatsOptions
        {
            BudgetSeconds = 1e-9,
            OnSlowFrame = _ => throw new InvalidOperationException("from the notice")
        });
        Assert.DoesNotThrow(() => engine.Tick(Step));
        Assert.Multiple(() =>
        {
            Assert.That(engine.Fault?.Exception.Message, Is.EqualTo("from the notice"));
            Assert.That(stats.CreateReport().PeakCounts.EntityScans, Is.EqualTo(1));
        });
        engine.ChangeScene(new Play(play => play.World.GetEntities().ToList()));
        engine.Tick(Step);
        engine.NotifyFirstPresent();
        engine.Tick(Step);
        Assert.That(stats.CreateReport().PeakCounts.EntityScans, Is.EqualTo(1));
    }

    private sealed class LeavesOneOpen(bool alwaysAtTheTop) : Scene
    {
        private IEnumerator<int>? steps;

        public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset) =>
            entities.CreateEntity("one");

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            if (steps == null || alwaysAtTheTop)
            {
                (steps ??= Steps().GetEnumerator()).MoveNext();
                return;
            }

            using var outer = Measure("Outer");
            using var inner = Measure("Inner");
            steps.MoveNext();
            entities.GetEntities().ToList();
        }

        private IEnumerable<int> Steps()
        {
            while (true)
                using (Measure("Step"))
                    yield return 0;
        }
    }

    [Test]
    public void AMeasurementLeftOpenEndsWithItsScope()
    {
        using var engine = Load(new LeavesOneOpen(alwaysAtTheTop: true));
        engine.StartScriptStats();
        Run(engine, 10);
        var names = engine.StopScriptStats()!.Scopes.Select(scope => scope.Name).ToList();
        Assert.That(names, Does.Contain("Entity updates").And.None.Contains("> Entity updates"));
    }

    [Test]
    public void AMeasurementEndedInALaterFrameLeavesOpenOnesAlone()
    {
        using var engine = Load(new LeavesOneOpen(alwaysAtTheTop: false));
        engine.ChangeScene(new LeavesOneOpen(alwaysAtTheTop: false));
        engine.Tick(Step);
        engine.NotifyFirstPresent();
        engine.StartScriptStats();
        Run(engine, 2);
        var walk = engine.StopScriptStats()!.Operations.Single();
        Assert.That(walk.Scope, Does.StartWith("LeavesOneOpen.Update > Outer > Inner"));
    }

    [Test]
    public void AReportFromANewerEngineIsRefused()
    {
        string json = Report(Spawn, frames: 1).ToJson();
        string newer = json.Replace("\"version\":1,", "\"version\":99,", StringComparison.Ordinal);
        Assert.That(() => ScriptReport.FromJson(newer), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("99"));
    }

    [Test]
    public void ALoopIsNeverSaidToTakeLongerThanItsScope()
    {
        var report = Report(play =>
        {
            foreach (var entity in play.World.GetEntities())
            {
                using (play.Time("Inside")) play.Think(20);
                if (entity.Id % 50 == 0) play.World.GetEntitiesWithTag($"nobody{entity.Id}");
            }

            play.Think(8_000);
        });
        var outer = report.Culprits.Where(culprit => culprit.Scope == "Play.Update").ToList();
        foreach (var culprit in outer)
        {
            var times = System.Text.RegularExpressions.Regex.Matches(culprit.Message, @"([\d.]+) ms")
                .Select(match => double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
            Assert.That(times.Skip(1), Is.All.LessThanOrEqualTo(times[0]), culprit.Message);
        }

        Assert.That(outer, Is.Not.Empty, report.ToText());
    }

    [Test]
    public void TagsFlippedBackAndForthKeepTheirFix()
    {
        var report = Report(play =>
        {
            for (int i = 0; i < 200; i++)
            {
                string tag = i % 2 == 0 ? "enemy" : "target";
                var found = play.World.GetEntitiesWithTag(tag);
                if (found.Count > 0) found[0].Tag = i % 2 == 0 ? "target" : "enemy";
            }
        });
        Assert.That(report.Culprits.Single(culprit => culprit.Operation == ScriptOperation.TagSearch).Fix, Does.Contain("changing their tags"));
    }

    private static string Advice(Action<Play> update)
    {
        using var engine = Load(new Play(update, entities: 1));
        engine.StartScriptStats(new ScriptStatsOptions { BudgetSeconds = 1e-9 });
        Run(engine, 200);
        engine.ScriptStats!.Reset();
        Run(engine, 100);
        return engine.StopScriptStats()!.ToText();
    }

    [System.Diagnostics.Conditional("DEBUG")]
    private static void NeedsAnOptimisedBuild() => Assert.Ignore(
        "This advice depends on the share of the time that reading the clock takes. In a Debug build the code around it is so slow that the share is too small. Run it with -c Release.");

    // Another program taking the processor for a moment makes that share too small as well, so these try again.
    [Test, Retry(3)]
    public void ARecursiveMeasuredMethodIsToldWhatMeasuringItCosts()
    {
        NeedsAnOptimisedBuild();
        Assert.That(Advice(play => Descend(play, 900)), Does.Contain("is the cost of measuring").And.Contain("901 times a frame"));

        static void Descend(Play play, int remaining)
        {
            using var _ = play.Time("Descend");
            if (remaining > 0) Descend(play, remaining - 1);
        }
    }

    [Test, Retry(3)]
    public void MeasuringAFewHundredTimesIsAdmittedToo()
    {
        NeedsAnOptimisedBuild();
        Assert.That(Advice(play =>
        {
            for (int i = 0; i < 900; i++)
                using (play.Time("Small")) play.Sum++;
        }), Does.Contain("is the cost of measuring"));
    }

    [Test]
    public void MeasuringRealWorkIsNotBlamedOnTheMeasuring() =>
        Assert.That(Advice(play =>
        {
            for (int i = 0; i < 20; i++)
                using (play.Time("Large")) play.Think(5_000);
        }), Does.Not.Contain("cost of measuring"));
}
