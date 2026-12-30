using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Tests;

[Parallelizable(ParallelScope.All)]
public class ExtractionTests
{
    [Test]
    public void AKeyBoundThroughAHelperIsReadAtTheCaller()
    {
        var logic = Sources.Scene("""
            private Entity player = null!;
            private int wave;
            public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
            {
                player = entities.CreateEntity("player");
                Bind(input, GeKeys.Space, "Start", () => wave++);
                Bind(input, GeKeys.R, "Restart", () => reset(null));
            }
            private void Bind(InputManager input, GeKeys key, string name, Action run)
            {
                input.AddAction(key, name);
                input.ActionMapper.MapActionToComponent<CInput>(name, player, (_, active) => { if (active) run(); }, oneShot: true);
            }
            """).Scene.Logic;

        var keys = logic.Events.Where(e => e.Kind == TriggerKind.Key).ToList();
        Assert.That(keys.Select(k => k.Title), Is.EqualTo(new[] { "Space pressed", "R pressed" }));
        Assert.That(keys[0].Body.Steps.Texts(), Is.EqualTo(new[] { "Wave +1" }));
        Assert.That(keys[1].Body.Steps.Texts(), Is.EqualTo(new[] { "Restart this scene" }));
        Assert.That(keys[0].Source.StartLine, Is.LessThan(keys[1].Source.StartLine));
    }

    [Test]
    public void KeysStayApartWhenAHelperBuildsTheActionName()
    {
        var logic = Sources.Scene("""
            private int wave;
            public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
            {
                Bind(input, GeKeys.A, () => wave++);
                Bind(input, GeKeys.B, () => wave--);
            }
            private static void Bind(InputManager input, GeKeys key, Action run)
            {
                string name = "Probe" + key;
                input.AddAction(key, name);
                input.BindAction(name, held => { if (held) run(); });
            }
            """).Scene.Logic;

        Assert.That(logic.Events.Where(e => e.Kind == TriggerKind.Key).Select(e => (e.Title, e.Body.Steps.Texts().Single())),
            Is.EqualTo(new[] { ("While A is down", "Wave +1"), ("While B is down", "Wave -1") }));
    }

    [Test]
    public void AConditionTheCallerAlreadyDecidedIsLeftOut()
    {
        var logic = Sources.Scene("""
            private Entity player = null!;
            private bool open;
            private int wave;
            public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
            {
                player = entities.CreateEntity("player");
                Bind(input, GeKeys.Q, "Quit", () => wave = 0);
                Bind(input, GeKeys.E, "Eat", () => wave++);
            }
            private void Bind(InputManager input, GeKeys key, string name, Action run)
            {
                input.AddAction(key, name);
                input.ActionMapper.MapActionToComponent<CInput>(name, player, (_, active) => { if (active && (!open || key is GeKeys.Q)) run(); });
            }
            """).Scene.Logic;

        Assert.That(logic.Events.Single(e => e.Title == "While Q is down").Body.Steps, Has.All.InstanceOf<ActionStep>());
        var eat = (DecisionStep)logic.Events.Single(e => e.Title == "While E is down").Body.Steps.Single();
        Assert.That(eat.Branches.Single().Condition, Is.EqualTo("not open"));
    }

    [Test]
    public void TagTestsInEitherOrderReadAsOneCollision()
    {
        var logic = Sources.Update("""
            foreach (var hit in systems.Get<PhysicsSystem>().CollisionEvents)
            {
                bool aIsBall = hit.A.Tag.StartsWith("ball");
                bool bIsBall = hit.B.Tag.StartsWith("ball");
                bool aIsWall = hit.A.Tag == "wall";
                bool bIsWall = hit.B.Tag == "wall";
                if ((aIsBall && bIsWall) || (bIsBall && aIsWall)) score++;
            }
            """, "private int score;");

        Assert.That(logic.Frame().OfType<LoopStep>().Single().IsCollision, Is.True);
        Assert.That(logic.Frame().OfType<DecisionStep>().Single().Branches.Single().Condition, Is.EqualTo("any ball hits wall"));
    }

    [Test]
    public void AnEarlyReturnBecomesAGuardWithTheOppositeCondition()
    {
        var logic = Sources.Update("if (lives <= 0 || paused) return; score++;", "private int lives; private int score; private bool paused;");

        Assert.That(logic.Frame().OfType<GuardStep>().Single().Condition, Is.EqualTo("lives > 0 and not paused"));
    }

    [Test]
    public void ArithmeticKeepsItsGrouping()
    {
        var logic = Sources.Update("speed = (boost ? 190 + wave * 9 : 800) * 2;", "private double speed; private int wave; private bool boost;");

        Assert.That(logic.Frame().Texts(), Is.EqualTo(new[] { "Speed = (190 + wave × 9 if boost, otherwise 800) × 2" }));
    }

    [Test]
    public void TimersAreNamedByWhatTheyMean()
    {
        var logic = Sources.Update("cooldown = Math.Max(0, cooldown - deltaSeconds); if (cooldown <= 0) shots++;", "private double cooldown; private int shots;");

        Assert.That(logic.Frame().OfType<ActionStep>().First().Kind, Is.EqualTo(StepKind.Timer));
        Assert.That(logic.Frame().OfType<DecisionStep>().Single().Branches.Single().Condition, Is.EqualTo("cooldown has run out"));
    }

    [Test]
    public void ASpawnHelperIsShownWithTheTagEachCallerGivesIt()
    {
        var logic = Sources.Update("""Body("enemy"); Body("coin").Active = false;""", """
            private Entity Body(string tag)
            {
                var entity = Engine!.EntityManager.CreateEntity(tag);
                entity.AddComponent(new CTransform(Vec2.Zero));
                return entity;
            }
            """);

        Assert.That(logic.Frame().OfType<ActionStep>().Where(s => s.Kind == StepKind.Spawn).Select(s => s.Subject), Is.EqualTo(new[] { "enemy", "coin" }));
    }

    [Test]
    public void AHelperThatOnlyComputesHasNoNodeAndOneThatChangesStateInsideAConditionDoes()
    {
        var logic = Sources.Update("if (Take()) score += Twice(2);", """
            private int coins; private int score;
            private static int Twice(int value) => value * 2;
            private bool Take() { if (coins == 0) return false; coins--; return true; }
            """);

        Assert.That(logic.Methods.Values.Select(m => m.Title), Is.EqualTo(new[] { "Take" }));
        Assert.That(logic.Frame().OfType<ActionStep>().First().Target, Is.EqualTo(logic.Methods.Keys.Single()));
    }

    [Test]
    public void StagesAreFollowedThroughHelpersAndTheirArguments()
    {
        var logic = Sources.Update("""
            if (Phase != Stage.Play) return;
            if (lives <= 0) { Finish(false); return; }
            if (wave > 3) Finish(true);
            """, """
            private int lives; private int wave;
            public Stage Phase { get; private set; } = Stage.Play;
            private void Finish(bool won) => Phase = won ? Stage.Won : Stage.Lost;
            """, "public enum Stage { Ready, Play, Won, Lost }");

        var machine = logic.Machines.Single();
        Assert.That(machine.Initial, Is.EqualTo("Play"));
        Assert.That(machine.Transitions.Select(t => (t.From, t.To, t.Condition)), Is.EquivalentTo(new[] { ("Play", "Lost", "lives ≤ 0"), ("Play", "Won", "lives > 0 and wave > 3") }));
    }

    [Test]
    public void AnIsTestAgainstAStageReadsLikeAnEqualsTest()
    {
        var logic = Sources.Update("if (Phase is Stage.Play) Phase = Stage.Won;", "public Stage Phase { get; private set; }", "public enum Stage { Play, Won, Lost }");

        Assert.That(logic.Frame().OfType<DecisionStep>().Single().Branches.Single().Condition, Is.EqualTo("phase is Play"));
        Assert.That(logic.Machines.Single().Transitions.Select(t => (t.From, t.To)), Is.EqualTo(new[] { ("Play", "Won") }));
    }

    [Test]
    public void WhatIsNotUnderstoodIsKeptAndCounted()
    {
        var logic = Sources.Update("Console.WriteLine(score); score++;", "private int score;");

        Assert.That(logic.Frame().OfType<ActionStep>().Select(s => s.Kind), Is.EqualTo(new[] { StepKind.Code, StepKind.State }));
    }
}
