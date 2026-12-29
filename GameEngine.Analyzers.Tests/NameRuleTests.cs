namespace GameEngine.Analyzers.Tests;

public class NameRuleTests
{
    private const string Manifest = """
        {
          // comments and trailing commas are allowed
          "textures": { "TexPlayer": "player.png" },
          "animations": { "Player": { "texture": "TexPlayer", "frames": 1 }, "Enemy": { "texture": "TexPlayer", "frames": 1 }, },
          "sounds": { "Hit": "hit.wav" }
        }
        """;

    private static string[] WithManifest(string load, string name) => GameProject.Scene($$"""
        private Animation Art() { var assets = {{load}}; return assets.GetAnimation({{name}}); }
        """).WithFile("/game/assets.json", Manifest).Diagnose();

    [Test]
    public void AnAssetMissingFromTheManifestIsReportedWithASuggestion() =>
        Assert.That(WithManifest("LoadAssets()", "\"Plyaer\""), Is.EqualTo(new[]
        {
            "GAME001: No animation is named 'Plyaer' in assets.json, so this throws when it runs. Did you mean 'Player'?"
        }));

    [Test]
    public void AnAssetOfAnotherKindIsStillMissing() =>
        Assert.That(WithManifest("LoadAssets()", "\"TexPlayer\""), Is.One("GAME001: No animation is named 'TexPlayer'"));

    [TestCase("LoadAssets()", "\"Player\"", TestName = "a declared name")]
    [TestCase("LoadAssets()", "\"Pla\" + seconds", TestName = "a name put together at run time")]
    [TestCase("LoadAssets(\"other.json\")", "\"Boss\"", TestName = "a manifest the compiler was not shown")]
    [TestCase("LoadAssets(Environment.MachineName)", "\"Boss\"", TestName = "a manifest chosen at run time")]
    [TestCase("new Assets(\"assets.txt\", AssetSource)", "\"Boss\"", TestName = "a manifest in the old format")]
    public void AnAssetIsNotReportedFor(string load, string name) => Assert.That(WithManifest(load, name), Is.Empty);

    [Test]
    public void WithoutAManifestNothingIsSaidAboutAssets() =>
        Assert.That(GameProject.Scene("private Animation Art() => LoadAssets().GetAnimation(\"Boss\");").Diagnose(), Is.Empty);

    [Test]
    public void AManifestThatCannotBeReadSilencesTheRule() =>
        Assert.That(GameProject.Scene("private Animation Art() => LoadAssets().GetAnimation(\"Boss\");")
            .WithFile("/game/assets.json", "{ \"animations\": { ").Diagnose(), Is.Empty);

    [Test]
    public void AnAssetNameIsCorrected() =>
        Assert.That(GameProject.Scene("private Animation Art() => LoadAssets().GetAnimation(\"Plyaer\");")
            .WithFile("/game/assets.json", Manifest).Fix(new SuggestedNameFix()), Does.Contain("GetAnimation(\"Player\")"));

    [TestCase("entities.GetEntityWithTag(\"plyaer\")")]
    [TestCase("entities.GetEntitiesWithTag(\"plyaer\")")]
    [TestCase("entities.RequireEntityWithTag(tag: \"plyaer\")")]
    [TestCase("player.Tag == \"plyaer\"")]
    [TestCase("default(CollisionEvent).TryMatch(\"plyaer\", \"player\", out var a, out var b)")]
    public void AMisspelledTagIsReported(string lookup) =>
        Assert.That(GameProject.Scene($"private object? Look() => {lookup};").Diagnose(), Is.EqualTo(new[]
        {
            "GAME002: Nothing in this project creates an entity tagged 'plyaer', so this never finds one. Did you mean 'player'?"
        }));

    [TestCase("private object? Look() => entities.GetEntityWithTag(\"player\");", TestName = "a tag that is created")]
    [TestCase("private object? Look() => entities.GetEntityWithTag(\"treasure\");", TestName = "a tag like no other")]
    [TestCase("private object? Look() => entities.GetEntityWithTag(\"player2\"); private void Add(int i) => entities.CreateEntity(\"player\" + i);",
        TestName = "a tag put together from text and a number")]
    [TestCase("private object? Look() => entities.GetEntityWithTag(\"player2\"); private void Add(int i) => entities.CreateEntity($\"player{i}\");",
        TestName = "a tag put together by interpolation")]
    [TestCase("private object? Look() => entities.GetEntityWithTag(\"layer\"); private void Add(string t) => entities.CreateEntity(t); private void All() => Add(\"layer\");",
        TestName = "a tag passed through a helper")]
    [TestCase("private const string Payer = \"payer\"; private object? Look() => entities.GetEntityWithTag(Payer);",
        TestName = "a tag held in a constant")]
    [TestCase("private object? Look() => entities.GetEntityWithTag(\"players\"); private void Rename() => player.Tag = \"players\";",
        TestName = "a tag given later")]
    [TestCase("private object? Look() => entities.GetEntityWithTag(\"plyaer\"); private void Load(InputManager i, Assets a) => LevelManager.LoadLevelIntoScene(\"levels/1.json\", entities, i, null, a);",
        TestName = "a level the compiler was not shown")]
    public void ATagIsNotReportedFor(string members) => Assert.That(GameProject.Scene(members).Diagnose(), Is.Empty);

    [Test]
    public void TagsInLevelsAreKnownAndSuggested()
    {
        const string level = """{ "entities": [ { "tag": "pickup", "components": [] }, { "tag": "payer" } ] }""";
        var found = GameProject.Scene("""
            private object? Look() => entities.GetEntityWithTag("pikup") ?? entities.GetEntityWithTag("payer");
            """).WithFile("/game/levels/1.json", level).Diagnose();
        Assert.That(found, Is.One("GAME002", "'pikup'", "'pickup'"));
    }

    [Test]
    public void ATagIsCorrected() =>
        Assert.That(GameProject.Scene("private object? Look() => entities.GetEntityWithTag(\"plyaer\");").Fix(new SuggestedNameFix()),
            Does.Contain("GetEntityWithTag(\"player\")"));
}
