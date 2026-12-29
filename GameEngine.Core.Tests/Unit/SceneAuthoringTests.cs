using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace GameEngine.Core.Tests.Unit;

public class SceneAuthoringTests
{
    private sealed class ScriptedScene(Action<ScriptedScene>? start = null) : Scene
    {
        public Action<ScriptedScene>? OnUpdate;
        public int Unloads;
        public Action<ScriptedScene>? OnUnload;
        public bool FailToUnload;
        public EntityManager World => Entities;
        public InputManager Keys => Input;
        public AudioSystem? Sound => Audio;
        public Assets Manifest() => LoadAssets();
        public void GoTo(Scene scene) => ChangeScene(scene);
        public Action<Scene?>? Reset;

        public override void Initialize(EntityManager entities, InputManager input,
            AudioSystem? audio, Action<Scene?> resetScene)
        {
            Reset = resetScene;
            start?.Invoke(this);
        }

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) =>
            OnUpdate?.Invoke(this);

        public override void Unload()
        {
            Unloads++;
            OnUnload?.Invoke(this);
            if (FailToUnload) throw new InvalidOperationException("unload exploded");
        }
    }

    private static Engine Running(Scene scene, IAssetSource? assets = null)
    {
        var engine = new Engine(audioEnabled: false, assetSource: assets);
        engine.ChangeScene(scene);
        Settle(engine);
        return engine;
    }

    private static void Settle(Engine engine)
    {
        engine.Tick(0.01);
        engine.NotifyFirstPresent();
    }

    [Test]
    public void AnEntityIsBuiltInOneExpression()
    {
        var entities = new EntityManager();
        var transform = new CTransform(new Vec2(10, 20));
        var entity = entities.CreateEntity("box")
            .With(transform)
            .With(new CBoundingBox(new Vec2(40, 60), false, false))
            .With<CInput>();

        Assert.Multiple(() =>
        {
            Assert.That(entity.GetComponent<CTransform>(), Is.SameAs(transform));
            Assert.That(entity.HasComponent<CInput>(), Is.True);
            Assert.That(entity.Center, Is.EqualTo(new Vec2(30, 50)));
            Assert.That(entities.CreateEntity("dot").With(new CTransform(Vec2.One)).Center, Is.EqualTo(Vec2.One));
        });
    }

    [Test]
    public void ADestroyedEntityLeavesTheWorldAtTheEndOfTheFrame()
    {
        var entities = new EntityManager();
        var entity = entities.CreateEntity("coin");
        entities.Update();
        entity.Destroy();
        Assert.That(entities.GetEntityWithTag("coin"), Is.SameAs(entity));
        entities.Update();
        Assert.That(entities.GetEntityWithTag("coin"), Is.Null);
    }

    [Test]
    public void AContactMatchesItsTagsInEitherOrder()
    {
        var entities = new EntityManager();
        var player = entities.CreateEntity("player");
        var coin = entities.CreateEntity("coin");
        var contact = new CollisionEvent(coin, player, Vec2.One, new Vec2(1, 0), new Vec2(2, 0));

        Assert.That(contact.TryMatch("player", "coin", out var first, out var second), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(first, Is.SameAs(player));
            Assert.That(second, Is.SameAs(coin));
            Assert.That(contact.VelocityOf(player), Is.EqualTo(new Vec2(2, 0)));
            Assert.That(contact.VelocityOf(coin), Is.EqualTo(new Vec2(1, 0)));
            Assert.That(contact.TryMatch("player", "enemy", out _, out _), Is.False);
            Assert.That(contact.TryGetOther(player, out var touched) ? touched : null, Is.SameAs(coin));
            Assert.That(contact.TryGetOther(entities.CreateEntity("bystander"), out _), Is.False);
            Assert.That(() => contact.VelocityOf(entities.CreateEntity("bystander")), Throws.ArgumentException);
        });
    }

    [Test]
    public void AContactWithADestroyedEntityDoesNotMatch()
    {
        var entities = new EntityManager();
        var player = entities.CreateEntity("player");
        var coin = entities.CreateEntity("coin");
        var contact = new CollisionEvent(player, coin, Vec2.One, Vec2.Zero, Vec2.Zero);
        coin.Destroy();

        Assert.Multiple(() =>
        {
            Assert.That(contact.TryMatch("player", "coin", out var first, out _), Is.False);
            Assert.That(first, Is.Null);
            Assert.That(contact.TryGetOther(player, out _), Is.False);
            Assert.That(contact.TryGetOther(coin, out _), Is.False);
        });
    }

    [Test]
    public void OnPressedRunsOncePerPressHoweverLongTheKeyIsHeld()
    {
        var input = new InputManager();
        int jumps = 0;
        input.OnPressed(GeKeys.Space, () => jumps++);

        input.HandleKeyPress(GeKeys.Space);
        for (int i = 0; i < 5; i++) input.DoActions();
        input.HandleKeyRelease(GeKeys.Space);
        input.DoActions();
        Assert.That(jumps, Is.EqualTo(1));

        input.HandleKeyPress(GeKeys.Space);
        input.HandleKeyRelease(GeKeys.Space);
        input.DoActions();
        input.DoActions();
        Assert.That(jumps, Is.EqualTo(2), "a tap shorter than a frame still counts");
    }

    [Test]
    public void OnPressedNamesTheActionNobodyMapped()
    {
        var input = new InputManager();
        input.MapKeys("Jump", GeKeys.Space, GeKeys.W);

        Assert.That(() => input.OnPressed("Jmp", () => { }),
            Throws.ArgumentException.With.Message.Contains("Did you mean 'Jump'?"));
    }

    [Test]
    public void AKeyCannotDriveTwoActions()
    {
        var input = new InputManager();
        input.MapKeys("Jump", GeKeys.Space);

        Assert.That(() => input.MapKeys("Fire", GeKeys.F, GeKeys.Space),
            Throws.InvalidOperationException.With.Message.Contains("already drives the action 'Jump'"));
        input.HandleKeyPress(GeKeys.F);
        Assert.That(input.IsActionActive("Fire"), Is.False, "a refused mapping leaves none of its keys behind");
        Assert.That(() => input.MapKeys("Jump", GeKeys.Space, GeKeys.W), Throws.Nothing);
    }

    [TestCase(GeKeys.W, GeKeys.Up)]
    [TestCase(GeKeys.S, GeKeys.Down)]
    [TestCase(GeKeys.A, GeKeys.Left)]
    [TestCase(GeKeys.D, GeKeys.Right)]
    public void DirectionsFollowLettersAndArrows(GeKeys letter, GeKeys arrow)
    {
        var entity = new EntityManager().CreateEntity("player").With<CInput>();
        var held = entity.GetComponent<CInput>();
        var input = new InputManager();
        input.MapDirections(entity);

        foreach (var key in new[] { letter, arrow })
        {
            input.HandleKeyPress(key);
            input.DoActions();
            Assert.That((held.Up, held.Down, held.Left, held.Right), Is.EqualTo(
                (arrow == GeKeys.Up, arrow == GeKeys.Down, arrow == GeKeys.Left, arrow == GeKeys.Right)));
            input.HandleKeyRelease(key);
            input.DoActions();
            Assert.That(held.Any, Is.False);
        }
    }

    [Test]
    public void RequiringAnEntitySaysWhyItIsMissing()
    {
        var entities = new EntityManager();
        entities.CreateEntity("player");

        Assert.That(() => entities.RequireEntityWithTag("player"),
            Throws.InstanceOf<EntityNotFoundException>().With.Message.Contains("created this frame"));
        entities.Update();
        Assert.That(entities.RequireEntityWithTag("player").Tag, Is.EqualTo("player"));
        Assert.That(() => entities.RequireEntityWithTag("palyer"),
            Throws.InstanceOf<EntityNotFoundException>().With.Message.Contains("Did you mean 'player'?"));
    }

    [Test]
    public void AMissingComponentErrorListsWhatTheEntityHas()
    {
        var entity = new EntityManager().CreateEntity("player").With(new CTransform(Vec2.Zero)).With<CInput>();

        Assert.That(() => entity.GetComponent<CMovement>(),
            Throws.Exception.With.Message.Contains("It has CTransform, CInput."));
    }

    [Test]
    public void AMissingAssetErrorSuggestsTheNameThatExists()
    {
        var assets = new Assets("assets.json", new OneTexture());

        Assert.Multiple(() =>
        {
            Assert.That(() => assets.GetAnimation("Playr"), Throws.InstanceOf<KeyNotFoundException>()
                .With.Message.Contains("no animation named 'Playr'").And.Message.Contains("Did you mean 'Player'?"));
            Assert.That(() => assets.GetTexture("nothing"), Throws.InstanceOf<AssetNotFoundException>());
            Assert.That(() => assets.GetSound("nothing"), Throws.InstanceOf<AssetNotFoundException>());
        });
    }

    [Test]
    public void TextColorAndDegreesReadAsTheyAreUsed()
    {
        var text = new CText("hi", 12) { Color = SKColors.Red };
        Assert.That(text.Paint.Color, Is.EqualTo(SKColors.Red));
        Assert.That(new Vec2(0, 2).AngleDegrees, Is.EqualTo(90).Within(1e-9));
    }

    [Test]
    public void ASceneReachesItsEngineOnlyOnceItHasOne()
    {
        var scene = new ScriptedScene();
        Assert.That(() => scene.World, Throws.InvalidOperationException);

        using var engine = Running(scene);
        Assert.Multiple(() =>
        {
            Assert.That(scene.World, Is.SameAs(engine.EntityManager));
            Assert.That(scene.Keys, Is.SameAs(engine.InputManager));
            Assert.That(scene.Sound, Is.Null);
        });
    }

    [Test]
    public void ScenesTheGameMovesThroughShareAssetsAndAHostStartsFresh()
    {
        var seen = new List<Assets>();
        ScriptedScene Loading() => new(scene => seen.Add(scene.Manifest()));
        var source = new OneTexture();
        using var engine = Running(Loading(), source);

        engine.ResetScene(Loading());
        Settle(engine);
        var third = Loading();
        third.OnUpdate = scene => { scene.OnUpdate = null; scene.GoTo(Loading()); };
        engine.ResetScene(third);
        Settle(engine);
        Settle(engine);
        Settle(engine);
        Assert.That(seen, Has.Count.EqualTo(4));
        Assert.That(seen.Distinct().Count(), Is.EqualTo(1));
        Assert.That(source.TextureReads, Is.EqualTo(1));

        engine.ChangeScene(Loading());
        Settle(engine);
        Assert.That(seen[^1], Is.Not.SameAs(seen[0]), "an editor changing the scene must see edited files");
    }

    [Test]
    public void ChangingSceneKeepsTheWorldUntilTheNextOneIsReady()
    {
        var next = new ScriptedScene(scene => scene.World.CreateEntity("next"));
        var first = new ScriptedScene(scene => scene.World.CreateEntity("first"));
        using var engine = Running(first);
        first.OnUpdate = scene => scene.GoTo(next);

        engine.Tick(0.01);
        Assert.That(engine.EntityManager.GetEntityWithTag("first"), Is.Not.Null);
        Settle(engine);
        Assert.That(engine.EntityManager.GetEntityWithTag("first"), Is.Null);
        Assert.That(engine.EntityManager.GetEntityWithTag("next"), Is.Not.Null);
    }

    [Test]
    public void ASceneUnloadsOnceWhenReplacedResetOrDisposed()
    {
        var first = new ScriptedScene();
        var second = new ScriptedScene();
        var engine = Running(first);
        engine.ResetScene();
        Settle(engine);
        Assert.That(first.Unloads, Is.EqualTo(1), "a reset runs Unload before Initialize");
        engine.ChangeScene(second);
        Settle(engine);
        Assert.That((first.Unloads, second.Unloads), Is.EqualTo((2, 0)));
        engine.Dispose();
        engine.Dispose();
        Assert.That((first.Unloads, second.Unloads), Is.EqualTo((2, 1)));
    }

    [Test]
    public void ASceneThatFailedToStartIsNotUnloaded()
    {
        var broken = new ScriptedScene(_ => throw new InvalidOperationException("no"));
        using var engine = Running(broken);
        engine.ChangeScene(new ScriptedScene());
        Settle(engine);
        Assert.That(broken.Unloads, Is.Zero);
        Assert.That(engine.Fault, Is.Null);
    }

    [Test]
    public void AFailingUnloadIsReportedAndTheNextSceneStillStarts()
    {
        using var engine = Running(new ScriptedScene { FailToUnload = true });
        var reported = new List<EngineFault>();
        engine.FaultAction = reported.Add;
        var next = new ScriptedScene(scene => scene.World.CreateEntity("next"));

        engine.ChangeScene(next);
        Settle(engine);

        Assert.That(reported.Select(fault => (fault.Operation, fault.SceneName)),
            Is.EqualTo(new[] { ("scene unload", nameof(ScriptedScene)) }));
        Assert.That(engine.Fault, Is.Null);
        Assert.That(engine.EntityManager.GetEntityWithTag("next"), Is.Not.Null);
        Assert.That(engine.Tick(0.01), Is.True);
    }

    [TestCase("reset")]
    [TestCase("reset to itself")]
    [TestCase("reset from the host")]
    [TestCase("change")]
    [TestCase("change from the host")]
    [TestCase("dispose")]
    public void ASceneUnloadsWithItsWorldIntact(string how)
    {
        var worlds = new List<bool>();
        var leaving = new ScriptedScene(scene => scene.World.CreateEntity("mine"))
        {
            OnUnload = scene => worlds.Add(scene.World.GetEntityWithTag("mine") != null)
        };
        using var engine = Running(leaving);
        var next = new ScriptedScene();
        leaving.OnUpdate = scene =>
        {
            scene.OnUpdate = null;
            if (how == "reset") scene.Reset!(next);
            if (how == "reset to itself") scene.Reset!(null);
            if (how == "change") scene.GoTo(next);
            Assert.That(worlds, Is.Empty, "a scene is not unloaded in the middle of its own Update");
        };
        if (how == "reset from the host") engine.ResetScene(next);
        if (how == "change from the host") engine.ChangeScene(next);

        Settle(engine);
        Settle(engine);
        if (how == "dispose") engine.Dispose();

        Assert.That(worlds, Is.EqualTo(new[] { true }));
    }

    [Test]
    public void AReplacedSceneCannotReplaceTheLiveOne()
    {
        var old = new ScriptedScene();
        var live = new ScriptedScene();
        using var engine = Running(old);
        engine.ChangeScene(live);
        Settle(engine);

        old.GoTo(new ScriptedScene());
        Settle(engine);
        Assert.That(live.Unloads, Is.Zero);

        engine.Dispose();
        Assert.That(() => old.GoTo(new ScriptedScene()), Throws.Nothing);
    }

    private static readonly Vec2 Doubled = new(4, 4);

    [Test]
    public void DisposingTheEngineReleasesTheAssetsItShared()
    {
        Assets? shared = null;
        var engine = Running(new ScriptedScene(scene => shared = scene.Manifest()), new OneTexture());
        var texture = shared!.GetTexture("Tex");
        var scaled = shared.GetAnimation("Player", Doubled).Texture;

        engine.Dispose();

        Assert.That((texture.Handle, scaled.Handle), Is.EqualTo((IntPtr.Zero, IntPtr.Zero)));
        Assert.That(() => shared.GetAnimation("Player"),
            Throws.InstanceOf<ObjectDisposedException>().With.Message.Contains("LoadAssets"));
    }

    private static ScriptedScene Drawing() => new(scene =>
        scene.World.CreateEntity("player").With(new CTransform(Vec2.Zero))
            .With(new CAnimation(scene.Manifest().GetAnimation("Player"))));

    [Test]
    public void ASnapshotBeingPaintedKeepsItsAssetsUntilItIsReleased()
    {
        var engine = Running(Drawing(), new OneTexture());
        var texture = engine.GetRenderSnapshot().Entries[0].Animation!.Value.Texture;

        engine.Dispose();
        Assert.That(texture.Handle, Is.Not.EqualTo(IntPtr.Zero));

        engine.ReleaseRenderSnapshot();
        Assert.That(texture.Handle, Is.EqualTo(IntPtr.Zero));
        Assert.That(engine.GetRenderSnapshot().Entries.Length, Is.Zero);
    }

    [Test]
    public void AssetsAHostReplacedAreReleasedOnceNoSnapshotCanDrawThem()
    {
        using var engine = Running(Drawing(), new OneTexture());
        var texture = engine.GetRenderSnapshot().Entries[0].Animation!.Value.Texture;

        engine.ChangeScene(Drawing());
        Settle(engine);
        Settle(engine);
        Assert.That(texture.Handle, Is.Not.EqualTo(IntPtr.Zero), "the reader still holds the old frame");

        var current = engine.GetRenderSnapshot().Entries[0].Animation!.Value.Texture;
        Assert.That(texture.Handle, Is.EqualTo(IntPtr.Zero));
        Assert.That(current.Handle, Is.Not.EqualTo(IntPtr.Zero));
    }

    private static void Paint(Engine engine, RenderSnapshot snapshot)
    {
        using var surface = SKSurface.Create(new SKImageInfo(16, 16));
        engine.Systems.Get<RenderSystem>().DrawEntitiesToCanvas(surface.Canvas, snapshot);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ASceneThatKeptItsAssetsIsToldWhenTheyAreGone(bool scaled)
    {
        Assets? kept = null;
        var scene = new ScriptedScene(scene =>
        {
            kept ??= scene.Manifest();
            var player = scaled ? kept.GetAnimation("Player", Doubled) : kept.GetAnimation("Player");
            scene.World.CreateEntity("player").With(new CTransform(Vec2.Zero)).With(new CAnimation(player));
        });
        using var engine = Running(scene, new OneTexture());

        engine.ChangeScene(scene);
        engine.Tick(0.01);

        Assert.That(engine.Fault?.Operation, Is.EqualTo("scene initialization"));
        Assert.That(engine.Fault?.Exception, Is.InstanceOf<ObjectDisposedException>());
        Assert.That(engine.Fault?.Exception.Message, Does.Contain("LoadAssets"));
        Paint(engine, engine.GetRenderSnapshot());
    }

    [Test]
    public void AnAnimationWhoseTextureIsGoneIsNotDrawn()
    {
        Animation? kept = null;
        var scene = new ScriptedScene(scene =>
        {
            kept ??= scene.Manifest().GetAnimation("Player");
            scene.World.CreateEntity("player").With(new CTransform(Vec2.Zero)).With(new CAnimation(kept));
        });
        using var engine = Running(scene, new OneTexture());
        engine.ChangeScene(scene);
        Settle(engine);
        Settle(engine);

        var snapshot = engine.GetRenderSnapshot();
        Assert.That(snapshot.Entries[0].Animation!.Value.Texture.Handle, Is.EqualTo(IntPtr.Zero));
        Assert.That(() => Paint(engine, snapshot), Throws.Nothing);
    }

    [Test]
    public void ASecondReaderCannotReleaseTexturesWhileTheFirstIsPainting()
    {
        using var engine = Running(Drawing(), new OneTexture());
        var held = engine.GetRenderSnapshot();
        var texture = held.Entries[0].Animation!.Value.Texture;
        engine.ChangeScene(Drawing());
        Settle(engine);
        Task? second = null;
        bool aliveWhilePainting = false;
        engine.RenderOptions.DrawStats = (in RenderFrameStats _, ReadOnlySpan<double> _) =>
        {
            second = Task.Run(engine.GetRenderSnapshot);
            second.Wait(100);
            aliveWhilePainting = texture.Handle != IntPtr.Zero;
        };

        Paint(engine, held);
        engine.RenderOptions.DrawStats = null;
        second!.Wait();

        Assert.That(aliveWhilePainting, Is.True);
        Assert.That(texture.Handle, Is.EqualTo(IntPtr.Zero));
        Assert.That(() => Paint(engine, held), Throws.Nothing);
    }

    [Test]
    public void ASceneBeingUnloadedCannotChooseWhatComesNext()
    {
        int unwanted = 0;
        var leaving = new ScriptedScene { OnUnload = scene => scene.GoTo(new ScriptedScene(_ => unwanted++)) };
        var next = new ScriptedScene();
        var engine = Running(leaving);
        engine.ChangeScene(next);
        Settle(engine);
        Settle(engine);
        Assert.That((unwanted, next.Unloads), Is.EqualTo((0, 0)));

        next.OnUnload = scene => scene.GoTo(new ScriptedScene());
        var faults = new List<EngineFault>();
        engine.FaultAction = faults.Add;
        engine.Dispose();
        Assert.That(next.Unloads, Is.EqualTo(1));
        Assert.That(faults, Is.Empty);
    }

    private sealed class OneTexture : IAssetSource
    {
        public int TextureReads { get; private set; }

        public Stream Open(string path)
        {
            if (path == "assets.json")
                return new MemoryStream("""
                    { "textures": { "Tex": "tex.png" },
                      "animations": { "Player": { "texture": "Tex", "frames": 1, "frameDelayMs": 0 } } }
                    """u8.ToArray());

            TextureReads++;
            using var bitmap = new SKBitmap(2, 2);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return new MemoryStream(data.ToArray());
        }
    }
}
