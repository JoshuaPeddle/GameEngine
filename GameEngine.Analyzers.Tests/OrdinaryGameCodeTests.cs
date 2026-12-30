namespace GameEngine.Analyzers.Tests;

/// <summary>
/// Correct code of the kinds games are full of. An agent does what a warning tells it to, so a
/// warning on any of these would make a working game worse.
/// </summary>
public class OrdinaryGameCodeTests
{
    private const string Manifest = """
        { "textures": { "TexPlayer": "p.png" }, "animations": { "Player": { "texture": "TexPlayer", "frames": 1 } } }
        """;

    private const string Level = """{ "entities": [ { "tag": "pickup", "components": [] }, { "tag": "wall", "components": [] } ] }""";

    private static string[] Scene(string update, string members = "") => InUpdate(update, members).Diagnose();

    private static GameProject InUpdate(string update, string members = "") => GameProject.Scene($$"""
        private readonly Queue<Entity> waiting = [];
        private readonly List<string> parts = ["a.json", "b.json"];
        private readonly Random random = new(1);
        private Assets art = null!;
        private InputManager keys = null!;
        private int next;
        private bool shielded;
        {{members}}
        public override void Update(EntityManager world, SystemContainer systems, double deltaSeconds)
        {
            seconds += deltaSeconds;
            {{update}}
        }
        """);

    private const string Explode = """
        private void Explode(Entity at)
        {
            foreach (var other in entities.GetEntities())
                if (other.Center.DistanceTo(at.Center) < 50 && other != at) other.Destroy();
        }
        """;

    [TestCase("foreach (var e in world.GetEntitiesWithComponents<CEnemy>()) if (e.Item2.Health <= 0) foreach (var o in world.GetEntities()) next += o.Id;",
        TestName = "an explosion when an enemy dies")]
    [TestCase("foreach (var e in world.GetEntitiesWithTag(\"player\")) { if (e.Active) continue; foreach (var o in world.GetEntities()) next += o.Id; }",
        TestName = "a walk after continue")]
    [TestCase("while (waiting.Count > 0) { waiting.Dequeue(); foreach (var o in world.GetEntities()) next += o.Id; }",
        TestName = "a walk for each thing in a queue")]
    [TestCase("while (waiting.TryDequeue(out var e)) Explode(e);", TestName = "a helper for each thing in a queue")]
    [TestCase("foreach (var e in world.GetEntitiesWithTag(\"player\")) if (!e.Active) Explode(e);", TestName = "a helper called on a condition")]
    [TestCase("for (int pass = 0; pass < 2; pass++) foreach (var o in world.GetEntities()) next += o.Id * pass;", TestName = "two passes over the world")]
    [TestCase("foreach (var e in world.GetEntitiesWithTag(\"player\")) { foreach (var o in world.GetEntities()) next += o.Id; break; }",
        TestName = "a loop that stops after one pass")]
    [TestCase("foreach (var e in world.GetEntitiesWithTag(\"player\")) foreach (var o in world.GetEntities()) next += o.Id - e.Id;",
        TestName = "a walk for each player, of whom there is one")]
    [TestCase("for (int i = 0; i < parts.Count; i++) foreach (var o in world.GetEntities()) next += o.Id;", TestName = "a walk for each of a short list")]
    [TestCase("foreach (var contact in systems.Get<PhysicsSystem>().CollisionEvents) if (contact.TryMatch(\"player\", \"player\", out var a, out _)) Explode(a);",
        TestName = "an explosion on a contact")]
    [TestCase("foreach (var o in world.GetEntities()) { if (o.Tag == \"player\") continue; next += o.Id; }", TestName = "everything except the player")]
    [TestCase("foreach (var o in world.GetEntities()) { if (o.TryGetComponent<CEnemy>(out var c)) next += c.Health; next++; }", TestName = "every entity, with more for some")]
    [TestCase("if (seconds > 1) { seconds = 0; foreach (var o in world.GetEntities()) if (o.Tag == \"player\") next++; }", TestName = "a search once a second")]
    [TestCase("if (next == 0) return; foreach (var o in world.GetEntities()) if (o.Tag == \"player\") next++;", TestName = "a search after an early return")]
    [TestCase("next = shielded ? world.GetEntities().Count(o => o.Tag == \"player\") : 0;", TestName = "a search on one side of a choice")]
    public void Walking(string update) => Assert.That(Scene(update, Explode), Is.Empty);

    [TestCase("var text = File.ReadAllText(parts[next++]); if (next == parts.Count) ChangeScene(new TestScene());",
        TestName = "a loading screen reading one file a frame")]
    [TestCase("LevelManager.LoadLevelIntoScene(parts[next++], world, keys, null, art); if (next == parts.Count) ChangeScene(new TestScene());",
        TestName = "a loading screen building one level a frame")]
    [TestCase("LevelManager.LoadLevelIntoScene(\"levels/1.json\", world, keys, null, art); ChangeScene(new TestScene());",
        TestName = "a scene that loads and leaves in one frame")]
    [TestCase("if (next < parts.Count) art = new Assets(parts[next++], AssetSource);", TestName = "a loader that stops when done")]
    [TestCase("using var picture = SKBitmap.Decode(parts[next++ % parts.Count]);", TestName = "a slide show")]
    [TestCase("using var picture = new SKBitmap(64, 64); next += picture.Width;", TestName = "a new picture drawn every frame")]
    [TestCase("using var log = File.OpenRead(\"log.txt\"); next += (int)log.Length;", TestName = "a file watched for changes")]
    [TestCase("switch (next) { case 0: art = new Assets(\"a.json\", AssetSource); next++; break; }", TestName = "a loader run by a state")]
    [TestCase("if (!shielded) { Load(); shielded = true; }", TestName = "loading once through a helper")]
    [TestCase("art ??= LoadAssets();", TestName = "loading on first use")]
    [TestCase("if (shielded) throw new InvalidOperationException(); art = new Assets(\"a.json\", AssetSource);", TestName = "loading after a guard that throws")]
    public void Loading(string update) =>
        Assert.That(Scene(update, "private void Load() => art = new Assets(\"a.json\", AssetSource);"), Is.Empty);

    [TestCase("private const string Prefix = \"enemy\"; private void Add(int i) => entities.CreateEntity(Prefix + i);", TestName = "a constant and a number")]
    [TestCase("private const string Prefix = \"enemy\"; private void Add(int i) => entities.CreateEntity($\"{Prefix}{i}\");", TestName = "a constant inside an interpolation")]
    [TestCase("private void Add(int i) => entities.CreateEntity(string.Format(\"enemy{0}\", i));", TestName = "string.Format")]
    [TestCase("private void Add(int i) => entities.CreateEntity(string.Concat(\"enemy\", i.ToString()));", TestName = "string.Concat")]
    [TestCase("private void Add() { foreach (var line in File.ReadAllLines(\"spawns.txt\")) entities.CreateEntity(line); }", TestName = "tags from a data file")]
    [TestCase("private void Add(GeKeys key) => entities.CreateEntity(key.ToString());", TestName = "tags from an enum")]
    [TestCase("private readonly string[] names = [\"enemy\" + 3]; private void Add() { foreach (var name in names) entities.CreateEntity(name); }", TestName = "tags from a list")]
    [TestCase("private void Add(int i) { var tag = \"enemy\"; tag += i; entities.CreateEntity(tag); }", TestName = "a tag added to")]
    [TestCase("private void Add(int i) => player.Tag = \"enemy\" + i;", TestName = "a rename")]
    [TestCase("public void Add(string tag) => entities.CreateEntity(tag);", TestName = "a helper other projects can call")]
    [TestCase("private void Add(Func<string, Entity> make) => make(\"x\"); private void All() => Add(entities.CreateEntity);", TestName = "creating through a delegate")]
    [TestCase("private void Load(Assets a, InputManager k) => LevelManager.LoadLevelIntoScene(\"stages/1.json\", entities, k, null, a);", TestName = "a level in a folder the compiler is not shown")]
    [TestCase("private void Load(Assets a, InputManager k, int n) => LevelManager.LoadLevelIntoScene($\"levels/{n}.json\", entities, k, null, a);", TestName = "a level chosen at run time")]
    [TestCase("private void Load() => new LevelBuilder(\"x\").AddEntity(\"enemy\" + 3, e => { });", TestName = "a level put together in code")]
    public void Tags(string members) =>
        Assert.That(GameProject.Scene($$"""
            {{members}}
            private void Start() => entities.CreateEntity("enemy2");
            private Entity? Find() => entities.GetEntityWithTag("enemy3");
            """).WithFile("/game/levels/1.json", Level).Diagnose(), Is.Empty);

    [Test]
    public void TagsCreatedInAnotherProject() =>
        Assert.That(GameProject.Scene("private Entity? Find() => entities.GetEntityWithTag(\"players\");")
            .WithProject("public static class Party { public static void Add(EntityManager entities) => entities.CreateEntity(\"players\"); }")
            .Diagnose(), Is.Empty);

    [Test]
    public void TagsCreatedByAHelperInAnotherFile() =>
        Assert.That(GameProject.Scene("""
            private void Start() { Spawner.Enemy(entities, "enemy2"); Spawner.Boss(entities); }
            private Entity? Find() => entities.GetEntityWithTag("enemy3") ?? entities.GetEntityWithTag("boss");
            """).WithSource("""
            internal static class Spawner
            {
                private static int count = 2;
                public static Entity Enemy(EntityManager entities, string tag) => entities.CreateEntity(tag + ++count);
                public static Entity Boss(EntityManager entities) => Named(entities, "boss");
                private static Entity Named(EntityManager entities, string name) => entities.CreateEntity(name);
            }
            """).Diagnose(), Is.Empty);

    [TestCase("private Animation Art(Assets assets) => assets.GetAnimation(\"Boss\"); public Animation Boss(Assets assets) => Art(assets);",
        TestName = "assets handed in from outside")]
    [TestCase("public Assets Shared { get; set; } = null!; private Animation Art() => Shared.GetAnimation(\"Boss\");", TestName = "assets set from outside")]
    [TestCase("private Animation Art(bool dlc) { var assets = dlc ? LoadAssets(\"dlc.json\") : LoadAssets(); return assets.GetAnimation(\"Boss\"); }",
        TestName = "assets from one of two manifests")]
    [TestCase("private readonly Dictionary<string, Assets> packs = []; private Animation Art() => packs[\"dlc\"].GetAnimation(\"Boss\");", TestName = "assets kept in a dictionary")]
    public void Art(string members) =>
        Assert.That(GameProject.Scene(members + " private Animation Known() => LoadAssets().GetAnimation(\"Player\");")
            .WithFile("/game/assets.json", Manifest).Diagnose(), Is.Empty);

    [Test]
    public void AssetsLoadedInAnotherProject() =>
        Assert.That(GameProject.Scene("private Animation Art() => Library.Open(AssetSource).GetAnimation(\"Boss\");")
            .WithProject("public static class Library { public static Assets Open(IAssetSource source) => new Assets(\"library.json\", source); }")
            .WithFile("/game/assets.json", Manifest).Diagnose(), Is.Empty);

    [TestCase("player.Active = false; if (shielded) player.Active = true;", "", TestName = "a removal taken back at once")]
    [TestCase("Hurt(player); if (shielded) player.Active = true;", "private void Hurt(Entity e) { if (next++ > 3) e.Destroy(); }", TestName = "a removal in a helper taken back")]
    [TestCase("foreach (var e in world.GetEntities()) { if (e.Id == 3) e.Active = true; if (e.Id < 9) e.Destroy(); }", "", TestName = "a loop that removes and restores")]
    [TestCase("player.Active = seconds < 10; if (shielded) player.Active = true;", "", TestName = "a removal that depends")]
    [TestCase("var spark = world.CreateEntity(\"spark\").With<CEnemy>(); spark.Active = true;", "", TestName = "an entity just created")]
    [TestCase("player = world.CreateEntity(\"spark\"); player.Active = true;", "", TestName = "a field just given a new entity")]
    [TestCase("Spark().Active = true;", "private Entity Spark() => entities.CreateEntity(\"spark\");", TestName = "an entity straight from a helper that creates it")]
    [TestCase("var spark = Spark(); spark.Active = true;", "private Entity Spark() => entities.CreateEntity(\"spark\");", TestName = "an entity a helper created")]
    [TestCase("Show(world.CreateEntity(\"spark\"));", "private void Show(Entity e) => e.Active = true;", TestName = "a new entity handed to a helper")]
    [TestCase("player.Destroy(); if (shielded) Restore();", "private void Restore() => player.Active = true;", TestName = "a removal a helper takes back")]
    [TestCase("player.Destroy(); if (shielded) Show(player);", "private void Show(Entity e) => e.Active = true;", TestName = "a removal a helper takes back for the entity it is given")]
    [TestCase("Hurt(player); if (shielded) Rescue();", "private void Hurt(Entity e) { if (next++ > 3) e.Destroy(); } private void Restore() => player.Active = true; private void Rescue() => Restore();", TestName = "a removal taken back two helpers down")]
    [TestCase("next++;", "public void Show(Entity e) => e.Active = true;", TestName = "a helper that other classes can call")]
    public void Lifetimes(string update, string members) => Assert.That(Scene(update, members), Is.Empty);

    [Test]
    public void ABindingThatEndsWithItsComponent() =>
        Assert.That(GameProject.Scene("""
            private void Jump() => seconds++;
            private void Stun() => player.RemoveComponent<CInput>();
            partial void Bind(InputManager input)
            {
                input.MapKeys("Jump", GeKeys.Space);
                input.ActionMapper.MapActionToComponent<CInput>("Jump", player, (_, active) => { if (active) Jump(); }, oneShot: true);
            }
            """).Diagnose(), Is.Empty);

    [Test]
    public void AGameSplitOverSeveralFiles() =>
        Assert.That(GameProject.Of("""
            public abstract class LevelScene : Scene
            {
                protected Assets Art = null!;
                protected Entity Hero = null!;
                protected abstract string LevelPath { get; }

                public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
                {
                    Art = LoadAssets();
                    LevelManager.LoadLevelIntoScene(LevelPath, entities, input, audio, Art);
                    Hero = Prefabs.Hero(entities, Art);
                    input.MapDirections(Hero);
                    input.OnPressed(GeKeys.Space, () => Prefabs.Shot(entities, Hero.Center));
                }

                public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
                {
                    foreach (var contact in systems.Get<PhysicsSystem>().CollisionEvents)
                        if (contact.TryMatch(Tags.Hero, Tags.Pickup, out _, out var pickup)) pickup.Destroy();
                    if (entities.GetEntitiesWithTag(Tags.Pickup).Count == 0) ChangeScene(Next());
                }

                protected abstract Scene Next();
            }

            public partial class CaveScene : LevelScene
            {
                protected override string LevelPath => "levels/cave.json";
                protected override Scene Next() => new CaveScene();
            }
            """).WithSource("""
            public static class Tags { public const string Hero = "hero"; public const string Pickup = "pickup"; public const string Shot = "shot"; }

            public static class Prefabs
            {
                public static Entity Hero(EntityManager entities, Assets art) => entities.CreateEntity(Tags.Hero)
                    .With(new CTransform(Vec2.Zero)).With(new CAnimation(art.GetAnimation("Player"))).With<CInput>();

                public static Entity Shot(EntityManager entities, Vec2 from) => entities.CreateEntity(Tags.Shot).With(new CTransform(from));
            }
            """).WithSource("""
            public partial class CaveScene
            {
                private double dark;

                public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
                {
                    base.Update(entities, systems, deltaSeconds);
                    dark += deltaSeconds;
                    if (dark < 5) return;
                    dark = 0;
                    foreach (var entity in entities.GetEntities())
                        if (entity.Tag == Tags.Shot) entity.Destroy();
                }
            }
            """).WithFile("/game/assets.json", Manifest).WithFile("/game/levels/cave.json", Level).Diagnose(), Is.Empty);

    [Test]
    public void SystemsThatDoWorkEveryFrame() =>
        Assert.That(GameProject.Of("""
            public class CHoming : Component { public string Target = ""; }

            public class HomingSystem : ISystem
            {
                private readonly Dictionary<string, Entity?> found = [];

                public void Update(EntityManager entities, double deltaSeconds)
                {
                    found.Clear();
                    foreach (var (entity, homing, transform) in entities.GetEntitiesWithComponents<CHoming, CTransform>())
                    {
                        if (!found.TryGetValue(homing.Target, out var target)) found[homing.Target] = target = entities.GetEntityWithTag(homing.Target);
                        if (target is not { Active: true }) { entity.Destroy(); continue; }
                        transform.Velocity = target.Center - transform.Position;
                    }
                }
            }

            public class CleanupSystem : ISystem
            {
                public void Update(EntityManager entities, double deltaSeconds)
                {
                    foreach (var entity in entities.GetEntities())
                        if (entity.TryGetComponent<CTransform>(out var transform) && transform.Position.Y > 2_000 || entity.Tag == "gone") entity.Destroy();
                }
            }
            """).Diagnose(), Is.Empty);
}
