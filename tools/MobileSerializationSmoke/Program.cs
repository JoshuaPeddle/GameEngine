using System.Text.Json;
using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using GameEngine.Core.Utils;
using GameEngine.Demo.Emberbrook;

if (JsonSerializer.IsReflectionEnabledByDefault) throw new InvalidOperationException("Reflection serialization must be disabled.");
var directory = Path.Combine(Path.GetTempPath(), "ge-aot-" + Guid.NewGuid().ToString("N"));
try
{
    var level = new LevelBuilder("AOT round trip")
        .AddProperty("nested", new Dictionary<string, object> { ["values"] = new object[] { 7, true, "saved", 1.5, null! } })
        .AddEntity("player", e => e.AddTransform(3, 4, 45, 2, -1, 2).AddBoundingBox(8, 9).AddInput()
            .AddMovement().AddGravity().AddAnimation("player"))
        .AddEntity("label", e => e.AddText("Saved", 16))
        .AddEntity("camera", e => e.AddCamera(1, 2, 1.5)).Build();
    level.SaveToFile(Path.Combine(directory, "level.json"));
    var restored = LevelFile.LoadFromJson(File.ReadAllText(Path.Combine(directory, "level.json")));
    restored.Validate();
    if (restored.Entities.Count != 3 || restored.Metadata.Name != level.Metadata.Name ||
        ((JsonElement)restored.Metadata.Properties["nested"]).GetProperty("values")[0].GetInt32() != 7)
        throw new InvalidOperationException("Level round trip failed.");
    restored.SaveToFile(Path.Combine(directory, "level.json"));
    var save = new EmberbrookWorld().Capture() with { Coins = 50, MiningXp = 60, Ore = 4, BankedOre = 7 };
    var store = new EmberbrookFileSaveStore(Path.Combine(directory, "save.json"));
    store.Write(save);
    if (store.Read() != save) throw new InvalidOperationException("Save round trip failed.");
    if (JsonSerializer.Deserialize(JsonSerializer.Serialize(save, EmberbrookSaveJson.Default.EmberbrookSave),
        EmberbrookSaveJson.Default.EmberbrookSave) != save) throw new InvalidOperationException("Browser save round trip failed.");
    using var engine = new Engine(audioEnabled: false);
    engine.ChangeScene(new WalksInALoop());
    engine.Tick(1.0 / 60);
    engine.NotifyFirstPresent();
    engine.StartScriptStats(new ScriptStatsOptions { BudgetSeconds = 1e-9 });
    for (int i = 0; i < 10; i++) engine.Tick(1.0 / 60);
    var report = engine.StopScriptStats()!;
    var culprit = ScriptReport.FromJson(report.ToJson(indented: true)).Culprits.Single(found => found.Operation == ScriptOperation.EntityWalk);
    if (culprit.Method != nameof(WalksInALoop.UpdateEnemies) || culprit.Fix == null)
        throw new InvalidOperationException($"The script report lost its culprit:{Environment.NewLine}{report.ToText()}");
    Console.WriteLine(report.ToText());
    Console.WriteLine("PASS: NativeAOT level, metadata, component builder, demo save and script report round trips with JSON reflection disabled.");
}
finally
{
    if (Directory.Exists(directory)) Directory.Delete(directory, true);
}

internal sealed class WalksInALoop : Scene
{
    public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> resetScene)
    {
        for (int i = 0; i < 500; i++) entities.CreateEntity("enemy").With(new CTransform(Vec2.Zero));
    }

    public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) => UpdateEnemies(entities);

    internal static void UpdateEnemies(EntityManager entities)
    {
        for (int i = 0; i < 100; i++)
            foreach (var entity in entities.GetEntities()) entity.Active &= entity.Id >= 0;
    }
}
