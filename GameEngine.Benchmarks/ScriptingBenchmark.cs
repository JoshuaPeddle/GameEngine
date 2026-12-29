using System.Diagnostics;
using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using GameEngine.Demo;
using GameEngine.Demo.Emberbrook;

public static class ScriptingBenchmark
{
    private const int WorldSize = 1_000;
    private const int Samples = 15;
    private const double SampleSeconds = 0.04;
    private const double Step = 1.0 / 120;

    private static object? sink;

    private sealed class CBullet : Component;

    public static void Run()
    {
        Console.WriteLine("workload,median_ns,min_ns,max_ns,bytes_per_operation");
        Components();
        Queries();
        Lifetimes();
        SystemsAlone();
        Frames();
        DemoFrames();
        SceneLoads();
        GC.KeepAlive(sink);
    }

    private static void Components()
    {
        var world = World();
        var entities = world.GetEntities();
        Measure("get 3 components on 1000 entities", () =>
        {
            double total = 0;
            for (int i = 0; i < entities.Count; i++)
            {
                var entity = entities[i];
                total += entity.GetComponent<CTransform>().Position.X
                    + entity.GetComponent<CBoundingBox>().Size.X
                    + entity.GetComponent<CMovement>().Speed;
            }
            sink = total > 0 ? entities : null;
        });
        Measure("miss 1 component on 1000 entities", () =>
        {
            int found = 0;
            for (int i = 0; i < entities.Count; i++)
                if (entities[i].TryGetComponent<CGravity>(out _)) found++;
            sink = found > 0 ? null : entities;
        });
    }

    private static void Queries()
    {
        var world = World();
        Measure("cached query, one component", () => sink = world.GetEntitiesWithComponents<CTransform>());
        Measure("cached query, two components", () => sink = world.GetEntitiesWithComponents<CMovement, CTransform>());
        Measure("cached query, tag", () => sink = world.GetEntitiesWithTag("body"));
        var last = world.CreateEntity("last");
        last.AddComponent(new CTransform(Vec2.Zero));
        world.Update();
        Measure("find one entity by tag, 1000 before it", () => sink = world.GetEntityWithTag("last"));

        Measure("list a tag nobody has, 1000 entities", () => sink = world.GetEntitiesWithTag("missing"));

        var churned = World();
        Measure("6 queries after an unrelated component is added", () =>
        {
            var entity = churned.GetEntities()[0];
            entity.AddComponent<CBullet>();
            EngineQueries(churned);
        });
    }

    private static void Lifetimes()
    {
        Measure("spawn and despawn 1000 entities", () =>
        {
            var world = World();
            foreach (var entity in world.GetEntities())
                entity.Active = false;
            world.Update();
            sink = world;
        });

        var steady = World();
        Entity? bullet = null;
        Measure("spawn 1 and despawn 1 beside 1000, then 6 queries", () =>
        {
            if (bullet != null) bullet.Active = false;
            bullet = SpawnBullet(steady, 0);
            steady.Update();
            EngineQueries(steady);
        });
    }

    private static void EngineQueries(EntityManager world)
    {
        sink = world.GetEntitiesWithComponents<CTransform>();
        sink = world.GetEntitiesWithComponents<CMovement, CTransform>();
        sink = world.GetEntitiesWithComponents<CBoundingBox, CTransform>();
        sink = world.GetEntitiesWithComponents<CGravity, CTransform>();
        sink = world.GetEntitiesWithComponent<CAnimation>();
        sink = world.GetEntitiesWithTag("body");
    }

    private static void SystemsAlone()
    {
        var world = World();
        var movement = new MovementSystem();
        var physics = new PhysicsSystem();
        var animation = new AnimationSystem();
        Measure("MovementSystem, 1000 bodies", () => movement.Update(world, Step));
        Measure("PhysicsSystem, 1000 bodies", () => physics.Update(world, Step));
        var scattered = SceneFactory.CreatePhysicsEntities(WorldSize);
        var scatteredPhysics = new PhysicsSystem();
        Measure("PhysicsSystem, 1000 scattered bodies", () => scatteredPhysics.Update(scattered, Step));
        Measure("AnimationSystem, no animations", () => animation.Update(world, Step));

        var input = new InputManager();
        for (int i = 0; i < 8; i++)
        {
            input.AddAction((GeKeys)i, "action" + i);
            input.BindAction("action" + i, active => { });
        }
        Measure("InputManager.DoActions, 8 bindings", input.DoActions);
    }

    private static void Frames()
    {
        Measure("Engine.Tick, 1000 bodies, nothing spawns", Frame(new BodiesScene(0)));
        Measure("Engine.Tick, 1000 bodies, 1 spawns per frame", Frame(new BodiesScene(1)));
        Measure("Engine.Tick, 1000 bodies, 8 spawn per frame", Frame(new BodiesScene(8)));
    }

    private static void DemoFrames()
    {
        Measure("Pong frame", Frame(new ScenePong()));
        Measure("Snake frame", Frame(new SceneSnake()));
        Measure("Side scroller frame", Frame(new SceneSideScroll2()));
        Measure("Emberbrook frame", Frame(new SceneEmberbrook(new NoSaves())));

        MeasureRuns("Void Siege combat frame", ticks: 1_200, () =>
        {
            var engine = Load(new SceneVoidSiege());
            engine.Systems.Get<InputSystem>().KeyDown(GeKeys.Space);
            return engine;
        });
    }

    private static void SceneLoads()
    {
        var engine = Load(new SceneMenu());
        Action<Scene?> change = engine.ResetScene;
        Measure("restart Void Salvage", () => Restart(engine, change, new SceneVoidSalvage()));
        Measure("restart Void Siege", () => Restart(engine, change, new SceneVoidSiege()));
    }

    private static void Restart(Engine engine, Action<Scene?> change, Scene scene)
    {
        change(scene);
        engine.Tick(Step);
        engine.NotifyFirstPresent();
        if (engine.Fault is { } fault)
            throw new InvalidOperationException(fault.ToString());
    }

    private static Action Frame(Scene scene)
    {
        var engine = Load(scene);
        return () =>
        {
            if (engine.Tick(Step)) return;
            if (engine.Fault is { } fault) throw new InvalidOperationException(fault.ToString());
            engine.NotifyFirstPresent();
        };
    }

    private static Engine Load(Scene scene)
    {
        var engine = new Engine(audioEnabled: false);
        engine.SizeChanged(scene.VirtualWidth, scene.VirtualHeight);
        engine.ChangeScene(scene);
        engine.Tick(Step);
        engine.NotifyFirstPresent();
        return engine;
    }

    private static EntityManager World()
    {
        var world = new EntityManager();
        Populate(world);
        world.Update();
        return world;
    }

    private static void Populate(EntityManager world)
    {
        for (int i = 0; i < WorldSize; i++)
        {
            var entity = world.CreateEntity("body");
            entity.AddComponent(new CTransform(new Vec2(i % 40 * 40, i / 40 * 40)));
            entity.AddComponent(new CBoundingBox(new Vec2(16, 16), blockVision: false, blockMove: false));
            entity.AddComponent(new CMovement(0, 100));
        }
    }

    private static Entity SpawnBullet(EntityManager world, int index)
    {
        var bullet = world.CreateEntity("bullet");
        bullet.AddComponent(new CTransform(new Vec2(-200 - index * 40, -200)));
        bullet.AddComponent(new CBoundingBox(new Vec2(8, 8), blockVision: false, blockMove: false));
        bullet.AddComponent(new CMovement(0, 100));
        bullet.AddComponent<CBullet>();
        return bullet;
    }

    internal sealed class BodiesScene(int spawnsPerFrame) : Scene
    {
        private readonly Queue<Entity> bullets = [];

        public override void Initialize(EntityManager entities, InputManager input,
            AudioSystem? audio, Action<Scene?> resetScene) => Populate(entities);

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            for (int i = 0; i < spawnsPerFrame; i++)
                bullets.Enqueue(SpawnBullet(entities, i));
            while (bullets.Count > spawnsPerFrame * 4)
                bullets.Dequeue().Active = false;
        }
    }

    private sealed class NoSaves : IEmberbrookSaveStore
    {
        public void Write(EmberbrookSave save) { }
        public EmberbrookSave Read() => throw new FileNotFoundException("The benchmark keeps no saves.");
    }

    private static void Measure(string workload, Action operation)
    {
        for (int i = 0; i < 3; i++) operation();
        int operations = Calibrate(operation);
        var nanoseconds = new double[Samples];
        long allocated = 0;
        for (int sample = 0; sample < Samples; sample++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long began = Stopwatch.GetTimestamp();
            for (int i = 0; i < operations; i++) operation();
            nanoseconds[sample] = Stopwatch.GetElapsedTime(began).TotalNanoseconds / operations;
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Report(workload, nanoseconds, allocated / ((double)Samples * operations));
    }

    private static void MeasureRuns(string workload, int ticks, Func<Engine> load)
    {
        var nanoseconds = new double[Samples];
        long allocated = 0;
        for (int sample = -1; sample < Samples; sample++)
        {
            using var engine = load();
            long before = GC.GetAllocatedBytesForCurrentThread();
            long began = Stopwatch.GetTimestamp();
            for (int i = 0; i < ticks; i++) engine.Tick(Step);
            if (sample < 0) continue;
            nanoseconds[sample] = Stopwatch.GetElapsedTime(began).TotalNanoseconds / ticks;
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Report(workload, nanoseconds, allocated / ((double)Samples * ticks));
    }

    private static void Report(string workload, double[] nanoseconds, double bytes)
    {
        Array.Sort(nanoseconds);
        Console.WriteLine(FormattableString.Invariant(
            $"\"{workload}\",{nanoseconds[Samples / 2]:F1},{nanoseconds[0]:F1},{nanoseconds[^1]:F1},{bytes:F0}"));
    }

    private static int Calibrate(Action operation)
    {
        var warm = Stopwatch.StartNew();
        int count = 0;
        while (warm.Elapsed.TotalSeconds < 0.4)
        {
            operation();
            count++;
        }
        return Math.Max(1, (int)(count * SampleSeconds / 0.4));
    }
}
