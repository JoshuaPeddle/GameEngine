using System.Diagnostics;
using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using GameEngine.Demo;
using GameEngine.Demo.Emberbrook;

public static class ScriptStatsBenchmark
{
    private const double Step = 1.0 / 120;
    private const int Rounds = 40;
    private const double RoundSeconds = 0.012;

    public static void Run(bool describe)
    {
        if (describe)
        {
            Describe(new BadScene());
            foreach (var type in typeof(ScenePong).Assembly.GetTypes().Where(IsPlayable))
                Describe((Scene)Activator.CreateInstance(type)!);
            return;
        }

        Console.WriteLine("workload,off_ns,on_ns,added_ns,added_percent_of_frame_budget");
        Compare("Pong frame", () => new ScenePong());
        Compare("Side scroller frame", () => new SceneSideScroll2());
        Compare("Void Siege frame", () => new SceneVoidSiege());
        Compare("Emberbrook frame", () => new SceneEmberbrook(new NoSaves()));
        Compare("1000 bodies, 8 spawn per frame", () => new ScriptingBenchmark.BodiesScene(8));
        Compare("100000 component lookups in Update", () => new LookupScene());
    }

    // Both engines run the same scene in the same process, taking turns, so a busy machine
    // slows them alike. Each takes the median of its turns.
    private static void Compare(string workload, Func<Scene> create)
    {
        using var plain = Load(create());
        using var watched = Load(create());
        var off = new double[Rounds];
        var on = new double[Rounds];
        watched.StartScriptStats();
        for (var warm = Stopwatch.StartNew(); warm.Elapsed.TotalSeconds < 1;)
        {
            Time(plain, 50);
            Time(watched, 50);
        }

        int frames = Math.Max(20, (int)(RoundSeconds * 1e9 / Time(plain, 400)));
        for (int round = -4; round < Rounds; round++)
        {
            double offTime = Time(plain, frames);
            watched.StartScriptStats();
            Time(watched, 10);
            double onTime = Time(watched, frames);
            watched.StopScriptStats();
            if (round < 0) continue;
            off[round] = offTime;
            on[round] = onTime;
        }

        Array.Sort(off);
        Array.Sort(on);
        double added = on[Rounds / 2] - off[Rounds / 2];
        Console.WriteLine(FormattableString.Invariant(
            $"\"{workload}\",{off[Rounds / 2]:F0},{on[Rounds / 2]:F0},{added:F0},{added / (Step * 1e9) * 100:F3}"));
    }

    private static double Time(Engine engine, int frames)
    {
        long began = Stopwatch.GetTimestamp();
        for (int i = 0; i < frames; i++)
        {
            if (engine.Tick(Step)) continue;
            if (engine.Fault is { } fault) throw new InvalidOperationException(fault.ToString());
            engine.NotifyFirstPresent();
        }

        return Stopwatch.GetElapsedTime(began).TotalNanoseconds / frames;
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

    private static void Describe(Scene scene)
    {
        using var engine = Load(scene);
        engine.StartScriptStats();
        Time(engine, 240);
        var report = engine.StopScriptStats()!;
        Console.WriteLine(report.ToText());
        Console.WriteLine();
        if (scene is BadScene) Console.WriteLine(report.ToJson(indented: true));
    }

    private static bool IsPlayable(Type type) =>
        type.IsSubclassOf(typeof(Scene)) && !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) != null;

    private class LookupScene : Scene
    {
        public override void Initialize(EntityManager entities, InputManager input,
            AudioSystem? audio, Action<Scene?> resetScene)
        {
            for (int i = 0; i < 2_000; i++)
                entities.CreateEntity("enemy").With(new CTransform(new Vec2(i % 50 * 40, i / 50 * 40)));
        }

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            var enemies = entities.GetEntitiesWithTag("enemy");
            for (int pass = 0; pass < 50; pass++)
                for (int i = 0; i < enemies.Count; i++)
                    enemies[i].GetComponent<CTransform>().Rotation = pass;
        }
    }

    private sealed class BadScene : LookupScene
    {
        private int close;

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            UpdateEnemies(entities);
            CountPairs(entities);
        }

        private void UpdateEnemies(EntityManager entities)
        {
            for (int i = 0; i < 400; i++)
#pragma warning disable GAME007 // The mistake this scene is here to make.
                foreach (var entity in entities.GetEntities())
#pragma warning restore GAME007
                    if (entity.Id == i) close++;
        }

        private void CountPairs(EntityManager entities)
        {
            using var _ = Measure();
            var enemies = entities.GetEntitiesWithTag("enemy");
            for (int i = 0; i < 300; i++)
                for (int j = 0; j < enemies.Count; j++)
                    if (enemies[i].GetComponent<CTransform>().Position.X < enemies[j].GetComponent<CTransform>().Position.X) close++;
        }
    }

    private sealed class NoSaves : IEmberbrookSaveStore
    {
        public void Write(EmberbrookSave save) { }
        public EmberbrookSave Read() => throw new FileNotFoundException("The benchmark keeps no saves.");
    }
}
