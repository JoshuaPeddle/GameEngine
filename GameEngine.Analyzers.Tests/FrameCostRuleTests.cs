namespace GameEngine.Analyzers.Tests;

public class FrameCostRuleTests
{
    private static string[] Update(string body, string members = "") => InUpdate(body, members).Diagnose();

    private static GameProject InUpdate(string body, string members = "") => GameProject.Scene($$"""
        private bool loaded;
        private Assets? cache;
        private readonly Queue<string> waiting = [];
        private InputManager keys = null!;
        {{members}}
        public override void Update(EntityManager world, SystemContainer systems, double deltaSeconds)
        {
            {{body}}
        }
        """);

    [TestCase("var art = new Assets(\"a.json\", AssetSource);", "new Assets")]
    [TestCase("LevelManager.LoadLevelIntoScene(\"1.json\", world, keys, null, cache!);", "LevelManager.LoadLevelIntoScene")]
    [TestCase("using var picture = SKBitmap.Decode(\"boss.png\");", "SKBitmap.Decode")]
    [TestCase("var text = File.ReadAllText(\"score.txt\");", "File.ReadAllText")]
    [TestCase("seconds += AssetSource.Open(\"a.bin\").Length;", "IAssetSource.Open")]
    public void LoadingInEveryFrameIsReported(string body, string what) =>
        Assert.That(Update(body), Is.EqualTo(new[]
        {
            $"GAME006: {what} loads the same thing again in every frame, because TestScene.Update calls it unconditionally. "
            + "Do it in Initialize and keep the result in a field."
        }));

    [Test]
    public void LoadingInAMethodUpdateAlwaysCallsIsReported() =>
        Assert.That(Update("Draw();", "private void Draw() => Paint(); private void Paint() { using var p = SKBitmap.Decode(\"a.png\"); }"),
            Is.One("GAME006"));

    [Test]
    public void LoadingInACustomSystemIsReported() =>
        Assert.That(GameProject.Of("""
            public class PortraitSystem : ISystem
            {
                public void Update(EntityManager entities, double deltaSeconds) { using var p = SKBitmap.Decode("a.png"); }
            }
            """).Diagnose(), Is.One("GAME006", "PortraitSystem.Update"));

    [TestCase("if (!loaded) { loaded = true; cache = new Assets(\"a.json\", AssetSource); }", TestName = "loading behind a flag")]
    [TestCase("cache ??= new Assets(\"a.json\", AssetSource);", TestName = "loading into an empty cache")]
    [TestCase("cache = cache ?? new Assets(\"a.json\", AssetSource);", TestName = "loading into an empty cache, longhand")]
    [TestCase("if (loaded) return; loaded = true; cache = new Assets(\"a.json\", AssetSource);", TestName = "loading after an early return")]
    [TestCase("while (waiting.Count > 0) cache = new Assets(waiting.Dequeue(), AssetSource);", TestName = "working through a queue")]
    [TestCase("foreach (var name in waiting) cache = new Assets(name, AssetSource);", TestName = "working through a list")]
    [TestCase("Action later = () => cache = new Assets(\"a.json\", AssetSource); loaded = later != null;", TestName = "loading in a callback")]
    [TestCase("switch (seconds) { case 1: cache = new Assets(\"a.json\", AssetSource); break; }", TestName = "loading in one case")]
    [TestCase("LoadAssets();", TestName = "shared assets, which are decoded once")]
    public void LoadingIsNotReportedFor(string body) => Assert.That(Update(body), Is.Empty);

    [Test]
    public void LoadingOutsideUpdateIsNotReported() =>
        Assert.That(Update("seconds += deltaSeconds;", "private void Restart() { cache = new Assets(\"a.json\", AssetSource); }"), Is.Empty);

    [TestCase("foreach (var enemy in world.GetEntities()) { if (enemy.Tag == \"player\") seconds++; }", "GetEntitiesWithTag(\"player\")")]
    [TestCase("foreach (var enemy in world.GetEntities()) { if (enemy.Tag != \"player\") continue; seconds++; }", "GetEntitiesWithTag(\"player\")")]
    [TestCase("foreach (var enemy in world.GetEntities()) if (enemy.TryGetComponent<CEnemy>(out var e)) seconds += e.Health;", "GetEntitiesWithComponents<CEnemy>()")]
    [TestCase("foreach (var enemy in world.GetEntities()) { if (!enemy.HasComponent<CEnemy>()) continue; seconds++; }", "GetEntitiesWithComponents<CEnemy>()")]
    [TestCase("seconds += world.GetEntities().Count(enemy => enemy.Active && enemy.Tag == \"player\");", "GetEntitiesWithTag(\"player\")")]
    [TestCase("foreach (var enemy in world.GetEntities()) { if (enemy.Tag is \"player\") seconds++; }", "GetEntitiesWithTag(\"player\")")]
    [TestCase("foreach (var enemy in world.GetEntities()) { if (enemy.Tag is not \"player\") continue; seconds++; }", "GetEntitiesWithTag(\"player\")")]
    [TestCase("var all = world.GetEntities(); foreach (var enemy in all) if (enemy.Tag == \"player\") seconds++;", "GetEntitiesWithTag(\"player\")")]
    [TestCase("var all = world.GetEntities(); for (int i = 0; i < all.Count; i++) { if (all[i].Tag == \"player\") seconds++; }", "GetEntitiesWithTag(\"player\")")]
    [TestCase("for (int i = 0; i < world.GetEntities().Count; i++) { if (world.GetEntities()[i].Tag == \"player\") seconds++; }", "GetEntitiesWithTag(\"player\")")]
    [TestCase("var all = world.GetEntities(); for (int i = 0; i < all.Count; i++) { var enemy = all[i]; if (!enemy.HasComponent<CEnemy>()) continue; seconds++; }", "GetEntitiesWithComponents<CEnemy>()")]
    [TestCase("var first = world.GetEntities().FirstOrDefault(enemy => enemy.Tag == \"player\");", "GetEntitiesWithTag(\"player\")")]
    public void WalkingEveryEntityToFindAFewIsReported(string body, string query) =>
        Assert.That(Update(body), Is.One("GAME007", query));

    [Test]
    public void TheWarningIsOnTheWalk() =>
        Assert.That(InUpdate("foreach (var e in world.GetEntities()) if (e.Tag == \"player\") seconds++;").TextUnder("GAME007"),
            Is.EqualTo("world.GetEntities()"));

    [Test]
    public void AWalkInAMethodUpdateAlwaysCallsIsReported() =>
        Assert.That(Update("Count();", "private void Count() => seconds += entities.GetEntities().Count(e => e.Tag == \"player\");"),
            Is.One("GAME007", "GetEntitiesWithTag(\"player\")"));

    [TestCase("foreach (var a in world.GetEntities()) foreach (var b in world.GetEntities()) seconds += a.Id * b.Id;", TestName = "every pair, which a game may need")]
    [TestCase("foreach (var entity in world.GetEntities()) seconds += entity.Id;", TestName = "one walk that uses every entity")]
    [TestCase("var all = world.GetEntities(); if (loaded) all = world.GetEntitiesWithTag(\"player\"); foreach (var enemy in all) if (enemy.Tag == \"player\") seconds++;", TestName = "a list that may be another")]
    [TestCase("foreach (var enemy in world.GetEntities()) { if (enemy.Tag is \"player\" or \"boss\") seconds++; }", TestName = "one of two tags")]
    [TestCase("var all = world.GetEntities(); for (int i = 0; i < 1; i++) { if (all[i].Tag == \"player\") seconds++; }", TestName = "looking at the first few")]
    [TestCase("var all = world.GetEntities(); for (int i = 0; i < all.Count; i++) { if (all[0].Tag == \"player\") seconds++; }", TestName = "looking at the same one each time")]
    [TestCase("var all = world.GetEntities(); for (int i = 0; i < all.Count; i++) { if (all[i].Tag == \"player\") seconds++; i += 4; }", TestName = "looking at every fifth")]
    [TestCase("seconds += world.GetEntities().Count;", TestName = "asking how many there are")]
    [TestCase("foreach (var entity in world.GetEntities()) { if (entity.Tag == \"player\") seconds++; seconds += entity.Id; }", TestName = "a filter on only part of the body")]
    [TestCase("foreach (var entity in world.GetEntities()) { if (entity.Tag == \"player\") seconds++; else seconds--; }", TestName = "a filter with another branch")]
    [TestCase("if (loaded) foreach (var entity in world.GetEntities()) if (entity.Tag == \"player\") seconds++;", TestName = "a walk behind a condition")]
    [TestCase("foreach (var entity in world.GetEntitiesWithTag(\"player\")) seconds += entity.Id;", TestName = "a cached query")]
    [TestCase("foreach (var entity in world.GetEntities()) if (entity.Tag == \"player\" || entity.Active) seconds++;", TestName = "a tag that is only one way to match")]
    public void WalkingIsNotReportedFor(string body) => Assert.That(Update(body), Is.Empty);

    [Test]
    public void AClassThatIsNotASceneMayDoAsItLikes() =>
        Assert.That(GameProject.Of("""
            public class Importer { public void Update(EntityManager entities) { using var p = SKBitmap.Decode("a.png"); } }
            """).Diagnose(), Is.Empty);
}
