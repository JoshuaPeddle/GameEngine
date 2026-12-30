using System.Text.Json;
using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace GameEngine.Core.Tests.Integration;

public class ScriptStatsTests
{
    private const double Step = 1.0 / 120;
    private const int WorldSize = 1_000;
    private const double TinyBudget = 1e-7;

    private sealed class CMark : Component;

    private class World(int size = WorldSize) : Scene
    {
        public override void Initialize(EntityManager entities, InputManager input,
            AudioSystem? audio, Action<Scene?> resetScene)
        {
            for (int i = 0; i < size; i++)
                entities.CreateEntity("enemy").With(new CTransform(new Vec2(i % 40 * 40, i / 40 * 40)));
        }
    }

    private sealed class RenamesAndSearches : World
    {
        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            entities.GetEntityWithTag("enemey");
            UpdateEnemies(entities);
        }

        private static void UpdateEnemies(EntityManager entities)
        {
            for (int i = 0; i < 200; i++)
            {
                var target = entities.GetEntitiesWithTag("enemy")[0];
                target.Tag = "target";
                target.Tag = "enemy";
            }
        }
    }

    private sealed class WalksInsideALoop : World
    {
        public int Seen;

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            entities.GetEntityWithTag("enemy");
            CountNeighbours(entities);
        }

        private void CountNeighbours(EntityManager entities)
        {
            for (int i = 0; i < 100; i++)
                foreach (var entity in entities.GetEntities())
                    if (entity.Active) Seen++;
        }
    }

    private sealed class LooksUpInANestedLoop() : World(300)
    {
        public double Sum;

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            var enemies = entities.GetEntitiesWithTag("enemy");
            for (int i = 0; i < enemies.Count; i++)
                for (int j = 0; j < enemies.Count; j++)
                    Sum += enemies[i].GetComponent<CTransform>().Position.X - enemies[j].GetComponent<CTransform>().Position.X;
        }
    }

    private sealed class MarksInsideALoop : World
    {
        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            foreach (var enemy in entities.GetEntitiesWithTag("enemy"))
            {
                if (enemy.Id >= 50) break;
                if (enemy.HasComponent<CMark>()) enemy.RemoveComponent<CMark>();
                else enemy.AddComponent<CMark>();
                entities.GetEntitiesWithComponents<CMark, CTransform>();
            }
        }
    }

    private sealed class DecodesEveryFrame : World
    {
        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            using var assets = new Assets("assets.json", AssetSource);
            assets.GetAnimation("Boss", new Vec2(64, 64));
        }
    }

    private sealed class ComputesInAMeasuredMethod : World
    {
        public double Result;

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) => PlanPaths();

        private void PlanPaths()
        {
            using var _ = Measure();
            for (int i = 0; i < 20_000; i++) Result += Math.Sin(i + Result);
        }
    }

    private sealed class OneHugeBox : Scene
    {
        public override void Initialize(EntityManager entities, InputManager input,
            AudioSystem? audio, Action<Scene?> resetScene)
        {
            entities.CreateEntity("floor").With(new CTransform(new Vec2(-5_000, -900)))
                .With(new CBoundingBox(new Vec2(5_000, 10), blockVision: false, blockMove: true));
            for (int i = 0; i < 400; i++)
                entities.CreateEntity("pebble").With(new CTransform(new Vec2(i % 20 * 20, i / 20 * 20)))
                    .With(new CBoundingBox(new Vec2(4, 4), blockVision: false, blockMove: false));
        }
    }

    private sealed class SlowAction : World
    {
        public double Result;

        public override void Initialize(EntityManager entities, InputManager input,
            AudioSystem? audio, Action<Scene?> resetScene)
        {
            base.Initialize(entities, input, audio, resetScene);
            input.OnPressed(GeKeys.Space, () =>
            {
                for (int i = 0; i < 50_000; i++) Result += Math.Sin(i + Result);
            });
        }
    }

    private sealed class WellBehaved : World
    {
        private Entity player = null!;

        public override void Initialize(EntityManager entities, InputManager input,
            AudioSystem? audio, Action<Scene?> resetScene)
        {
            base.Initialize(entities, input, audio, resetScene);
            player = entities.CreateEntity("player").With(new CTransform(Vec2.Zero)).With<CMark>();
        }

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            var target = player.GetComponent<CTransform>().Position;
            foreach (var (_, _, transform) in entities.GetEntitiesWithComponents<CMark, CTransform>())
                transform.Position = target;
            entities.RequireEntityWithTag("player");
        }
    }

    private static Engine Load(Scene scene, int warmUpFrames = 5)
    {
        var engine = new Engine(null, audioEnabled: false, new DelegateAssetSource(OpenAsset));
        engine.SizeChanged(scene.VirtualWidth, scene.VirtualHeight);
        engine.ChangeScene(scene);
        engine.Tick(Step);
        engine.NotifyFirstPresent();
        Run(engine, warmUpFrames);
        return engine;
    }

    private static void Run(Engine engine, int frames)
    {
        for (int i = 0; i < frames; i++) Assert.That(engine.Tick(Step), Is.True, () => $"{engine.Fault}");
    }

    private static ScriptReport Report(Scene scene, int frames = 30, double? budget = TinyBudget)
    {
        using var engine = Load(scene);
        engine.StartScriptStats(new ScriptStatsOptions { BudgetSeconds = budget });
        Run(engine, frames);
        return engine.StopScriptStats()!;
    }

    private static Stream OpenAsset(string path)
    {
        if (path.EndsWith(".json", StringComparison.Ordinal))
            return new MemoryStream("""
                { "textures": { "Boss": "boss.png" },
                  "animations": { "Boss": { "texture": "Boss", "frames": 1, "frameDelayMs": 0 } } }
                """u8.ToArray());
        using var bitmap = new SKBitmap(256, 256);
        return new MemoryStream(bitmap.Encode(SKEncodedImageFormat.Png, 100).ToArray());
    }

    [Test]
    public void NothingIsKeptUntilAsked()
    {
        using var engine = Load(new WellBehaved());
        Assert.Multiple(() =>
        {
            Assert.That(engine.ScriptStats, Is.Null);
            Assert.That(engine.StopScriptStats(), Is.Null);
            Assert.That(engine.EntityManager.GetEntities(), Is.InstanceOf<List<Entity>>());
        });
    }

    [Test]
    public void RepeatedSearchesAreNamedWithTheirMethodAndTag()
    {
        var report = Report(new RenamesAndSearches());
        var culprit = report.Culprits[0];
        Assert.Multiple(() =>
        {
            Assert.That(culprit.Operation, Is.EqualTo(ScriptOperation.TagSearch));
            Assert.That(culprit.Method, Is.EqualTo("UpdateEnemies"));
            Assert.That(culprit.Line, Is.GreaterThan(0));
            Assert.That(culprit.Scope, Is.EqualTo("RenamesAndSearches.Update"));
            Assert.That(culprit.Message, Does.Contain("200 times a frame").And.Contain("200,000 entities").And.Contain("'enemy'"));
            Assert.That(culprit.Fix, Does.Contain("instead of changing their tags"));
        });
    }

    [Test]
    public void ATagNobodyHasIsListedAndIsNotAScan()
    {
        var report = Report(new RenamesAndSearches(), frames: 10);
        var missed = report.Operations.Single(use => use.Misses > 0);
        Assert.That((missed.Detail, missed.Method, missed.Misses, missed.Count), Is.EqualTo(("enemey", "Update", 10L, 0L)));
    }

    [Test]
    public void AWalkInsideALoopIsNamedRatherThanTheOtherQueries()
    {
        var report = Report(new WalksInsideALoop());
        var culprit = report.Culprits[0];
        Assert.Multiple(() =>
        {
            Assert.That(culprit.Method, Is.EqualTo("CountNeighbours"));
            Assert.That(culprit.Message, Does.Contain("walked every entity 100 times a frame"));
            Assert.That(report.PeakCounts.EntityScans, Is.EqualTo(100));
            Assert.That(report.PeakCounts.EntitiesVisited, Is.EqualTo(100 * WorldSize));
        });
    }

    [Test]
    public void LookupsInANestedLoopAreCountedAndExplained()
    {
        var report = Report(new LooksUpInANestedLoop());
        Assert.Multiple(() =>
        {
            Assert.That(report.PeakCounts.ComponentLookups, Is.EqualTo(300 * 300 * 2));
            Assert.That(report.Culprits[0].Kind, Is.EqualTo(ScriptCulpritKind.GameCode));
            Assert.That(report.Culprits[0].Message, Does.Contain("looked up a component 180,000 times a frame"));
            Assert.That(report.Culprits[0].Fix, Is.Null.Or.Contains("look each one up once"), "a busy machine may not prove it");
        });
    }

    [Test]
    public void AQueryRebuiltInsideALoopIsNamed()
    {
        var report = Report(new MarksInsideALoop());
        var rebuild = report.Operations.Single(use => use.Operation == ScriptOperation.QueryRebuild);
        Assert.Multiple(() =>
        {
            Assert.That(report.PeakCounts.QueryRebuilds, Is.EqualTo(50));
            Assert.That(report.PeakCounts.ComponentChanges, Is.EqualTo(50));
            Assert.That(rebuild.Method, Is.EqualTo("Update"));
            Assert.That(rebuild.Detail, Is.EqualTo("CMark"));
        });
    }

    [Test]
    public void DecodingEveryFrameIsNamedAndSoIsTheFile()
    {
        var report = Report(new DecodesEveryFrame());
        Assert.Multiple(() =>
        {
            Assert.That(report.Culprits[0].Operation, Is.EqualTo(ScriptOperation.AssetDecode));
            Assert.That(report.Culprits[0].Message, Does.Contain("2 times a frame").And.Contain("'Boss@64x64'"));
            Assert.That(report.Culprits[0].Fix, Does.Contain("Initialize"));
            Assert.That(report.PeakCounts.AssetDecodes, Is.EqualTo(2));
            Assert.That(report.PeakCounts.FileReads, Is.EqualTo(2));
        });
    }

    [Test]
    public void AMeasuredMethodIsNamedEvenWhenItAsksNothingOfTheEngine()
    {
        var culprit = Report(new ComputesInAMeasuredMethod()).Culprits[0];
        Assert.Multiple(() =>
        {
            Assert.That(culprit.Scope, Is.EqualTo("ComputesInAMeasuredMethod.Update > PlanPaths"));
            Assert.That(culprit.Fix, Is.Null, "nothing counted proves what is wrong with it");
        });
    }

    [Test]
    public void OneHugeBoxThatSpreadsTheCollisionGridIsNamed()
    {
        var report = Report(new OneHugeBox());
        Assert.Multiple(() =>
        {
            Assert.That(report.Culprits[0].Scope, Is.EqualTo("PhysicsSystem"));
            Assert.That(report.Culprits[0].Fix, Does.Contain("'floor'"));
            Assert.That(report.PeakCounts.CollisionPairs, Is.GreaterThan(400 * 8));
        });
    }

    [Test]
    public void ASlowKeyPressIsNamedByItsAction()
    {
        using var engine = Load(new SlowAction());
        engine.StartScriptStats(new ScriptStatsOptions { BudgetSeconds = TinyBudget });
        engine.Systems.Get<InputSystem>().KeyDown(GeKeys.Space);
        Run(engine, 1);
        Assert.That(engine.StopScriptStats()!.Culprits[0].Scope, Is.EqualTo("InputSystem > Space"));
    }

    [Test]
    public void AWellBehavedSceneHasNoCulpritsAndPassesStrictLimits()
    {
        var report = Report(new WellBehaved(), frames: 120, budget: 0.5);
        Assert.Multiple(() =>
        {
            Assert.That(report.SlowFrames, Is.Zero);
            Assert.That(report.Culprits, Is.Empty);
            Assert.That(report.WorstFrames, Is.Empty);
            Assert.That(report.ToText(), Does.Contain("120 frames of game logic, none over"));
            Assert.That(report.PeakCounts.ComponentLookups, Is.EqualTo(1));
        });
        new ScriptLimits { EntityScans = 0, QueryRebuilds = 0, AssetDecodes = 0, FileReads = 0 }.Check(report);
    }

    [Test]
    public void ALimitNamesTheCodeThatBrokeIt()
    {
        var report = Report(new RenamesAndSearches());
        var failure = Assert.Throws<ScriptLimitException>(() => new ScriptLimits { EntityScans = 0 }.Check(report));
        Assert.That(failure!.Message, Does.Contain("entity scans: 200, limit 0").And.Contain("'enemy' in UpdateEnemies, line"));
    }

    [Test]
    public void ALimitCannotPassOnNoFrames()
    {
        using var engine = Load(new WellBehaved());
        engine.StartScriptStats();
        Assert.Throws<ScriptLimitException>(() => new ScriptLimits().Check(engine.StopScriptStats()!));
    }

    [Test]
    public void CountsRepeatExactly()
    {
        var first = Report(new WalksInsideALoop()).PeakCounts;
        var second = Report(new WalksInsideALoop()).PeakCounts;
        Assert.That(second with { AllocatedBytes = 0 }, Is.EqualTo(first with { AllocatedBytes = 0 }));
    }

    [Test]
    public void WhatHappensOutsideAFrameIsNotCounted()
    {
        using var engine = Load(new WellBehaved());
        engine.StartScriptStats();
        for (int i = 0; i < 10; i++)
        {
            Run(engine, 1);
            engine.EntityManager.GetEntityWithTag("nobody");
            foreach (var entity in engine.EntityManager.GetEntities()) entity.TryGetComponent<CMark>();
        }

        var counts = engine.StopScriptStats()!.PeakCounts;
        Assert.That((counts.EntityScans, counts.ComponentLookups), Is.EqualTo((0L, 1L)));
    }

    private sealed class DecodesOnLoad : Scene
    {
        public override void Initialize(EntityManager entities, InputManager input,
            AudioSystem? audio, Action<Scene?> resetScene)
        {
            using var _ = Measure();
            LoadAssets();
        }
    }

    [Test]
    public void LoadingASceneIsNotASlowFrame()
    {
        using var engine = Load(new WellBehaved());
        var stats = engine.StartScriptStats();
        Run(engine, 2);
        engine.ChangeScene(new DecodesOnLoad());
        Assert.That(engine.Tick(Step), Is.False);
        engine.NotifyFirstPresent();
        Run(engine, 2);
        var report = stats.CreateReport();
        Assert.That((report.Scene, report.Frames, report.PeakCounts.AssetDecodes), Is.EqualTo(("DecodesOnLoad", 4, 0L)));
    }

    [Test]
    public void PostedWorkIsNamed()
    {
        using var engine = Load(new WellBehaved());
        engine.StartScriptStats(new ScriptStatsOptions { BudgetSeconds = TinyBudget });
        engine.Post(running => { for (int i = 0; i < 200; i++) running.EntityManager.GetEntities().ToList(); });
        Run(engine, 1);
        Assert.That(engine.StopScriptStats()!.Culprits[0].Scope, Is.EqualTo("Posted work"));
    }

    [Test]
    public void AnIndexedLoopCountsAsAWalkAndASingleReadDoesNot()
    {
        using var engine = Load(new WellBehaved());
        var stats = engine.StartScriptStats();
        engine.Post(running =>
        {
            var entities = running.EntityManager.GetEntities();
            _ = entities[0];
            _ = entities.Count;
            _ = entities.Count();
        });
        Run(engine, 1);
        Assert.That(stats.CreateReport().PeakCounts.EntityScans, Is.Zero);
        engine.Post(running =>
        {
            var entities = running.EntityManager.GetEntities();
            for (int i = 0; i < entities.Count; i++) _ = entities[i];
        });
        Run(engine, 1);
        Assert.That(stats.CreateReport().PeakCounts.EntityScans, Is.EqualTo(1));
    }

    [Test]
    public void ASlowFrameIsAnnouncedAtMostOnceASecond()
    {
        using var engine = Load(new RenamesAndSearches());
        var announced = new List<ScriptFrame>();
        engine.StartScriptStats(new ScriptStatsOptions { BudgetSeconds = TinyBudget, OnSlowFrame = announced.Add });
        Run(engine, 200);
        Assert.Multiple(() =>
        {
            Assert.That(announced, Has.Count.EqualTo(2));
            Assert.That(announced[0].ToText(), Does.Contain("UpdateEnemies"));
        });
    }

    [Test]
    public void OnlyTheWorstFramesAreKept()
    {
        using var engine = Load(new WellBehaved());
        var stats = engine.StartScriptStats(new ScriptStatsOptions { BudgetSeconds = TinyBudget, WorstFrames = 3 });
        Run(engine, 40);
        var report = stats.CreateReport();
        Assert.Multiple(() =>
        {
            Assert.That(report.WorstFrames, Has.Count.EqualTo(3));
            Assert.That(report.WorstFrames.Select(frame => frame.Seconds), Is.Ordered.Descending);
            Assert.That(report.WorstFrames[0].Seconds, Is.EqualTo(report.WorstSeconds));
        });
        stats.Reset();
        Assert.That(stats.CreateReport().Frames, Is.Zero);
    }

    private sealed class Recursive : Scene
    {
        public override void Initialize(EntityManager entities, InputManager input,
            AudioSystem? audio, Action<Scene?> resetScene) { }

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) => Descend(500);

        private int Descend(int remaining)
        {
            using var _ = Measure();
            return remaining == 0 ? 0 : 1 + Descend(remaining - 1);
        }
    }

    [Test]
    public void ARecursiveMeasuredMethodIsCountedOnce()
    {
        var report = Report(new Recursive(), frames: 30);
        var scopes = report.Scopes.Where(scope => scope.Kind == ScriptScopeKind.Measured).ToList();
        Assert.That(scopes.Select(scope => scope.Name), Is.EqualTo(new[] { "Recursive.Update > Descend" }));
        Assert.That(scopes[0].Seconds, Is.LessThanOrEqualTo(report.WorstSeconds));
    }

    private sealed class Throws : Scene
    {
        public override void Initialize(EntityManager entities, InputManager input,
            AudioSystem? audio, Action<Scene?> resetScene) { }

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            Measure();
            throw new InvalidOperationException("broken");
        }
    }

    [Test]
    public void AFaultWhileMeasuringLeavesTheEngineUsable()
    {
        using var engine = Load(new WellBehaved());
        var stats = engine.StartScriptStats();
        engine.ChangeScene(new Throws());
        engine.Tick(Step);
        engine.NotifyFirstPresent();
        engine.Tick(Step);
        Assert.That(engine.Fault, Is.Not.Null);
        engine.ChangeScene(new WellBehaved());
        engine.Tick(Step);
        engine.NotifyFirstPresent();
        Run(engine, 3);
        Assert.That(stats.CreateReport().Frames, Is.EqualTo(3));
    }

    private static readonly ScriptCounts EveryCount = new()
    {
        EntityScans = 1, EntitiesVisited = 1, QueryRebuilds = 1, ComponentLookups = 1, EntitiesCreated = 1, ComponentChanges = 1,
        AssetDecodes = 1, FileReads = 1, CollisionPairs = 1, Contacts = 1, AllocatedBytes = 1
    };

    [Test]
    public void ReportsSurviveJsonAndKeepTheirDocumentedShape()
    {
        var report = Report(new RenamesAndSearches());
        string json = report.ToJson();
        TestContext.Out.WriteLine(report.ToText());
        using var document = JsonDocument.Parse(json);
        Assert.Multiple(() =>
        {
            Assert.That(ScriptReport.FromJson(json).ToJson(), Is.EqualTo(json));
            Assert.That(ScriptReport.FromJson(report.ToJson(indented: true)).ToJson(), Is.EqualTo(json));
            Assert.That(Names(document.RootElement), Is.EqualTo(
                "version scene debugBuild frames slowFrames budgetSeconds averageSeconds worstSeconds peakCounts culprits worstFrames scopes operations"));
            Assert.That(Names(document.RootElement.GetProperty("peakCounts")), Does.StartWith("entityScans entitiesVisited"));
            Assert.That(Names(JsonDocument.Parse(JsonSerializer.Serialize(EveryCount, ScriptReportJson.Default.ScriptCounts)).RootElement),
                Is.EqualTo("entityScans entitiesVisited queryRebuilds componentLookups entitiesCreated componentChanges assetDecodes "
                + "fileReads collisionPairs contacts allocatedBytes"));
            Assert.That(Names(document.RootElement.GetProperty("culprits")[0]), Is.EqualTo(
                "kind scope method line operation seconds share message fix"));
            Assert.That(Names(document.RootElement.GetProperty("worstFrames")[0]), Is.EqualTo(
                "number simulatedSeconds seconds garbageCollectionSeconds compilationSeconds counts culprits scopes"));
            Assert.That(Names(document.RootElement.GetProperty("scopes")[0]), Is.EqualTo(
                "name kind calls seconds selfSeconds worstSeconds counts"));
            Assert.That(Names(document.RootElement.GetProperty("operations")[0]), Is.EqualTo(
                "operation scope method line detail count mostInOneFrame entitiesVisited misses seconds"));
        });

        static string Names(JsonElement element) => string.Join(' ', element.EnumerateObject().Select(property => property.Name));
    }
}
