using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Tests;

// Each test gives the reader one C# construct and states in full what the graph must say about
// it. The outline is compared whole, so a dropped or misplaced step fails too.
[Parallelizable(ParallelScope.All)]
public class TruthTests
{
    private const string Fields = """
        private int score; private int lives; private int wave; private bool paused; private bool debug; private bool armed;
        private Entity? boss; private List<int> queue = [];
        private void Win() => score++;
        private void Lose() => lives--;
        private bool Take() { if (lives == 0) return false; lives--; return true; }
        """;

    private static void Says(string body, string expected, string members = "", string outside = "") =>
        Assert.That(Outline.Of(Sources.Update(body, Fields + members, outside), "frame"), Is.EqualTo(expected.ReplaceLineEndings("\n")));

    [Test]
    public void ANullTestWithAnElseKeepsBothBranchesApart() => Says("if (boss != null) score++; else lives--;", """
        if there is a boss
          Score +1
        otherwise
          Lives -1
        """);

    [Test]
    public void ANullTestOnALocalIsStillACondition() => Says("var foe = boss; if (foe != null) score++; else lives--; if (foe == null) return; wave++;", """
        if there is a boss
          Score +1
        otherwise
          Lives -1
        only if there is a boss
        Wave +1
        """);

    [Test]
    public void ANullTestAloneIsStillACondition() => Says("if (boss != null) score++;", """
        if there is a boss
          Score +1
        """);

    [Test]
    public void AnActiveTestIsStillACondition() => Says("if (boss!.Active) score++; lives--;", """
        if boss is still active
          Score +1
        Lives -1
        """);

    [Test]
    public void AReturnInsideANestedIfGatesWhatFollows() => Says("if (paused) { if (!debug) return; wave++; } lives--;", """
        if paused
          only if debug
          Wave +1
        only if it did not stop above (it stops if paused and not debug)
        Lives -1
        """);

    [Test]
    public void AReturnAtDepthThreeGatesEveryLevel() => Says("if (paused) { if (debug) { if (armed) return; score++; } wave++; } lives--;", """
        if paused
          if debug
            only if not armed
            Score +1
          only if it did not stop above (it stops if debug and armed)
          Wave +1
        only if it did not stop above (it stops if paused and debug and armed)
        Lives -1
        """);

    [Test]
    public void AReturnInALoopStopsEverythingAndIsNotAContinue() => Says("foreach (var q in queue) { if (q == 3) return; score++; } lives--;", """
        For each q in queue
          only if q is not 3, otherwise everything here stops
          Score +1
        only if it did not stop inside the loop above
        Lives -1
        """);

    [Test]
    public void AContinueSkipsOneItem() => Says("foreach (var q in queue) { if (q == 3) continue; score++; } lives--;", """
        For each q in queue
          only if q is not 3, otherwise on to the next one
          Score +1
        Lives -1
        """);

    [Test]
    public void ABreakLeavesTheLoopOnly() => Says("foreach (var q in queue) { if (q == 3) break; score++; } lives--;", """
        For each q in queue
          only if q is not 3, otherwise leave the loop
          Score +1
        Lives -1
        """);

    [Test]
    public void AnElseIfThatReturnsGatesWhatFollows() => Says("if (paused) score++; else if (debug) return; lives--;", """
        if paused
          Score +1
        otherwise, if debug
          Stop here
        only if it did not stop above (it stops if not paused and debug)
        Lives -1
        """);

    [Test]
    public void AChainThatAlwaysReturnsGivesTheExactCondition() => Says("if (paused) { score++; return; } else if (debug) { wave++; return; } lives--;", """
        if paused
          Score +1
          Stop here
        otherwise, if debug
          Wave +1
          Stop here
        only if not paused and not debug
        Lives -1
        """);

    [Test]
    public void AnElseAfterAReturnRunsOnlyOtherwise() => Says("if (paused) return; else score++; lives--;", """
        if paused
          Stop here
        otherwise
          Score +1
        only if not paused
        Lives -1
        """);

    [Test]
    public void ThrowStopsLikeReturn() => Says("if (lives < 0) throw new InvalidOperationException(); score++;", """
        only if lives ≥ 0, otherwise it fails with an error
        Score +1
        """);

    [Test]
    public void ASwitchGuardIsKept() => Says("switch (wave) { case 1 when armed: score++; break; case 2: lives--; break; default: wave = 0; break; }", """
        if wave is 1 when armed
          Score +1
        if wave is 2
          Lives -1
        if wave is anything else
          Wave = 0
        """);

    [Test]
    public void ABreakInsideASwitchCaseLeavesOnlyTheSwitch() => Says("switch (wave) { case 1: if (armed) break; score++; break; } lives--;", """
        if wave is 1
          only if not armed, otherwise leave this choice
          Score +1
        Lives -1
        """);

    [Test]
    public void AReturnInsideASwitchGatesWhatFollows() => Says("switch (wave) { case 1: return; case 2: score++; break; } lives--;", """
        if wave is 1
          Stop here
        if wave is 2
          Score +1
        only if it did not stop above
        Lives -1
        """);

    [Test]
    public void CallsBehindAndRunOnlyWhenTheFirstPartHolds() => Says("if (armed && Take()) score++;", """
        if armed
          Take
        if armed and take
          Score +1
        """);

    [Test]
    public void CallsBehindOrRunOnlyWhenTheFirstPartFails() => Says("if (armed || Take()) score++;", """
        if not armed
          Take
        if armed or take
          Score +1
        """);

    [Test]
    public void OnlyOneArmOfAChoiceRuns() => Says("score = armed ? Big() : Small();", """
        if armed
          Big
        otherwise
          Small
        Score = big if armed, otherwise small
        """, "private int Big() { wave++; return 9; } private int Small() { lives++; return 1; }");

    [Test]
    public void AConditionalCallSaysWhatMustExist() => Says("holder?.Fill();", """
        if there is a holder
          Fill
        """, "private Holder? holder;", "public class Holder { public int Level; public void Fill() => Level++; }");

    [Test]
    public void CoalesceAssignmentHappensOnlyWhenMissing() => Says("name ??= Pick();", """
        if no name
          Pick
          Name = pick
        """, "private string? name; private string Pick() { wave++; return \"\"; }");

    [Test]
    public void AChangeBuriedInAnIndexIsShown() => Says("var next = queue[wave++ % 4];", """
        Wave +1
        """);

    [Test]
    public void ALaterElseIfWithACallKeepsItsPlace() => Says("if (paused) score++; else if (Take()) wave++;", """
        if paused
          Score +1
        otherwise
          Take
          if take
            Wave +1
        """);

    [Test]
    public void CatchRunsBecauseOfTheFailureNotTheGuardInsideTry() => Says(
        "try { if (score > 3) return; Win(); } catch (System.IO.IOException) { lives--; } finally { wave++; } score = 0;", """
        try
          only if score ≤ 3
          Win
        if that fails with IO exception
          Lives -1
        afterwards, even if it failed or stopped
          Wave +1
        only if it did not stop above
        Score = 0
        """);

    [Test]
    public void ACatchFilterIsKept() => Says("try { Win(); } catch (Exception e) when (armed) { lives--; }", """
        try
          Win
        if that fails with exception, when armed
          Lives -1
        """);

    [Test]
    public void LoopsThatAreNotPlainCountsShowTheirCode() => Says("for (int i = 0; i < wave; i += 2) score++; for (int i = 0; i < wave; i++) lives++; for (int i = 3; i > 0; i--) wave--;", """
        Loop: for (int i = 0; i < wave; i += 2)
          Score +1
        Repeat wave times
          Lives +1
        Loop: for (int i = 3; i > 0; i--)
          Wave -1
        """);

    [Test]
    public void ACountedRangeSaysExactlyWhereItEnds() => Says("for (int row = 1; row < wave; row++) score++; for (int row = -2; row <= 2; row++) lives++;", """
        For row from 1 up to but not including wave
          Score +1
        For row from -2 to 2
          Lives +1
        """);

    [Test]
    public void ACounterChangedInsideItsLoopIsNotAPlainCount() => Says("for (int i = 0; i < wave; i++) { if (armed) i++; score++; }", """
        Loop: for (int i = 0; i < wave; i++)
          Score +1
        """);

    [Test]
    public void AWhileConditionThatDoesSomethingShowsItEachRound() => Says("while (Take()) score++;", """
        Repeat while take
          Take (to check, every round)
          Score +1
        """);

    [Test]
    public void DoRunsBeforeItChecks() => Says("do score++; while (score < 9);", """
        Do once, then repeat while score < 9
          Score +1
        """);

    [Test]
    public void CompoundAssignmentsSayWhatTheyDo() => Says("score += 5; score -= wave; score *= 2; score %= 7; paused |= armed; score <<= 1;", """
        Score +5
        Take wave from score
        Score × 2
        code: score %= 7;
        Paused = yes if armed
        code: score <<= 1;
        """);

    [Test]
    public void AnUnknownCallIsShownAsCode() => Says("Console.WriteLine(score); GC.Collect(); score++;", """
        code: Console.WriteLine(score);
        code: GC.Collect();
        Score +1
        """);

    [Test]
    public void AHelperWhoseOnlyEffectsAreEngineCallsIsShown() => Says("Quiet();", """
        Quiet
        """, "private void Quiet() { Engine!.Systems.TryGet<AudioSystem>()?.StopAll(); }");

    [Test]
    public void EngineCallsThatRemoveOrStopAreShown() => Says("boss!.RemoveComponent<CInput>(); entities.Clear();", """
        Take input off boss
        Remove every entity
        """);

    [Test]
    public void WorkNobodyWaitsForIsShownAsGoingOn() => Says("_ = Go();", """
        Start go; the rest of it runs after its first wait
        """, "private async System.Threading.Tasks.Task Go() { await System.Threading.Tasks.Task.Delay(5); score++; }");

    [Test]
    public void CodeHandedToSomethingElseIsShownAsRunningLater() => Says("System.Threading.Tasks.Task.Run(() => score++);", """
        code: System.Threading.Tasks.Task.Run(() => score++);
        code given to task run, which decides when it runs
          Score +1
        """);

    [Test]
    public void ALocalActionRunsWhereItIsCalled() => Says("Action hit = () => score++; if (armed) hit();", """
        if armed
          Score +1
        """);

    [Test]
    public void AReassignedLocalIsNotTracedToItsFirstValue() => Says("var target = boss; if (armed) target = Engine!.EntityManager.CreateEntity(\"decoy\"); target!.Active = false;", """
        if armed
          Spawn decoy
        Remove target
        """);

    [Test]
    public void TagsInOneOrderOnlyAreNotReadAsEitherOrder() => Says("""
        foreach (var hit in systems.Get<PhysicsSystem>().CollisionEvents)
            if (hit.A.Tag == "ball" && hit.B.Tag == "wall") score++;
        """, """
        For each collision
          if the first thing is ball and the second thing is wall
            Score +1
        """);

    [Test]
    public void EitherTagIsNotAHit() => Says("""
        foreach (var hit in systems.Get<PhysicsSystem>().CollisionEvents)
            if (hit.A.Tag == "ball" || hit.B.Tag == "wall") score++;
        """, """
        For each collision
          if the first thing is ball or the second thing is wall
            Score +1
        """);

    [Test]
    public void AnOverrideIsShownInsteadOfTheBaseMethod()
    {
        var logic = Sources.Scene("""
            private int lives;
            public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset) { }
            protected override void OnTick() { lives--; }
            """, """
            public abstract class Base : Scene
            {
                protected int score;
                public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) { OnTick(); }
                protected virtual void OnTick() { score++; }
            }
            """, "Base").Scene.Logic;

        Assert.That(logic.Frame().OfType<ActionStep>().Single().Target is { } id ? Outline.Of(logic.Methods[id].Body) : "", Is.EqualTo("Lives -1"));
    }

    [Test]
    public void SeveralPossibleOverridesAreAllShown() => Says("foe!.Act();", """
        if foe is a grunt
          Act
        if foe is a tank
          Act
        """, "private Foe? foe;", """
        public abstract class Foe { public int Power; public abstract void Act(); }
        public class Grunt : Foe { public override void Act() => Power++; }
        public class Tank : Foe { public override void Act() => Power += 5; }
        """);

    [TestCase("held => { if (held) score = 1; else score = 2; }", false, "A, checked every frame", """
        if A is down
          Score = 1
        otherwise
          Score = 2
        """)]
    [TestCase("held => { if (held) score = 1; }", false, "While A is down", "Score = 1")]
    [TestCase("held => { if (!held) score = 1; }", false, "While A is up", "Score = 1")]
    [TestCase("held => { if (!held) return; score = 1; lives = 2; }", false, "While A is down", "Score = 1\nLives = 2")]
    [TestCase("held => armed = held", false, "A, checked every frame", "Armed = whether A is down")]
    [TestCase("held => score++", false, "A, checked every frame", "Score +1")]
    [TestCase("(_, held) => { if (held) score = 1; }", true, "A pressed", "Score = 1")]
    [TestCase("(_, held) => { if (!held) score = 1; }", true, "A let go", "Score = 1")]
    [TestCase("(_, held) => score++", true, "A pressed or let go", "Score +1")]
    [TestCase("(_, held) => { if (held) score = 1; else score = 2; }", true, "A pressed or let go", """
        if A was pressed
          Score = 1
        otherwise
          Score = 2
        """)]
    public void AKeyHandlerSaysWhenItReallyRuns(string handler, bool oneShot, string title, string expected)
    {
        string bind = oneShot ? $"input.ActionMapper.MapActionToComponent<CInput>(\"Go\", player, {handler}, oneShot: true);" : $"input.BindAction(\"Go\", {handler});";
        var logic = Sources.Scene($$"""
            private int score; private int lives; private bool armed;
            public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
            {
                var player = entities.CreateEntity("player");
                input.AddAction(GeKeys.A, "Go");
                {{bind}}
            }
            """).Scene.Logic;
        var trigger = logic.Events.Single(e => e.Kind == TriggerKind.Key);

        Assert.That(trigger.Title, Is.EqualTo(title));
        Assert.That(Outline.Of(trigger.Body), Is.EqualTo(expected.ReplaceLineEndings("\n")));
    }

    [Test]
    public void ACompoundStageChangeMovesOneStageOn()
    {
        var machine = Sources.Update("if (questStage == 0 && armed) questStage = 1; else if (questStage == 1 && debug) questStage += 1; else if (questStage == 2) score = questStage;",
            Fields + "private int questStage;").Machines.Single();

        Assert.That(machine.Transitions.Select(t => (t.From, t.To)), Is.EquivalentTo(new[] { ("Stage 0", "Stage 1"), ("Stage 1", "Stage 2") }));
    }

    [Test]
    public void AStageChangedByCodeThatRunsLaterIsOnTheMap()
    {
        var machine = Sources.Update("if (Phase == Stage.Ready) Phase = Stage.Play; if (Phase == Stage.Play && armed) System.Threading.Tasks.Task.Run(() => Phase = Stage.Won);",
            Fields + "public Stage Phase { get; private set; }", "public enum Stage { Ready, Play, Won }").Machines.Single();

        Assert.That(machine.Transitions.Select(t => t.To), Does.Contain("Won"));
    }

    [Test]
    public void AStageSetFromAValueThatCannotBeFollowedIsAdmitted()
    {
        var machine = Sources.Update("if (Phase == Stage.Ready) Phase = Stage.Play; if (armed) Phase = Load();",
            Fields + "public Stage Phase { get; private set; } private Stage Load() => (Stage)wave;", "public enum Stage { Ready, Play, Won }").Machines.Single();

        Assert.That(machine.NotFollowed.Single().Code, Does.Contain("Phase = Load()"));
    }

    [Test]
    public void TheFirstStageIsTheOneInitializeLeaves()
    {
        var machine = Sources.Scene("""
            public Stage Phase { get; private set; }
            public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset) { Phase = Stage.Play; }
            public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) { if (Phase == Stage.Play) Phase = Stage.Won; }
            """, "public enum Stage { Ready, Play, Won }").Scene.Logic.Machines.Single();

        Assert.That(machine.Initial, Is.EqualTo("Play"));
    }

    [TestCase("score = (int)Math.Floor(speed);", "Score = speed rounded down")]
    [TestCase("score = lives = wave++;", "Wave +1\nScore, lives = wave before its +1")]
    [TestCase("score += armed ? paused ? 1 : 2 : 3;", "Score: add (1 if paused, otherwise 2) if armed, otherwise 3")]
    [TestCase("score = -(lives + wave);", "Score = -(lives + wave)")]
    [TestCase("score = lives % 5 + 1;", "Score = (the remainder of lives ÷ 5) + 1")]
    [TestCase("speed = Math.Pow(0.8, wave);", "Speed = 0.8 to the power of wave")]
    [TestCase("score = wave % 5;", "Score = the remainder of wave ÷ 5")]
    [TestCase("score = (int)speed;", "Score = the whole part of speed")]
    public void ArithmeticIsPutInWordsWithoutLosingAnything(string code, string expected) => Says(code, expected, "private double speed;");

    [TestCase("if (queue.All(q => q == 3)) return;", "only if not (for every one in queue, it is 3)")]
    [TestCase("if (queue.Any(q => q == 3)) return;", "only if not (for at least one in queue, it is 3)")]
    [TestCase("if (IsLow(wave)) return;", "only if not (wave is low)")]
    [TestCase("if (!IsLow(wave)) return;", "only if wave is low")]
    [TestCase("if (IsBusy) return;", "only if not busy")]
    [TestCase("if (!(paused && debug)) return;", "only if paused and debug")]
    [TestCase("if (paused && debug) return;", "only if not paused or not debug")]
    [TestCase("if (paused && (debug || armed)) return;", "only if not paused or (not debug and not armed)")]
    [TestCase("if (wave is 1 or 2) return;", "only if wave is neither 1 nor 2")]
    [TestCase("if (wave is > 3 and < 9) return;", "only if wave is not (> 3 and < 9)")]
    [TestCase("if (!queue.Contains(3)) return;", "only if queue contains 3")]
    public void TurningAConditionRoundKeepsItsMeaning(string code, string expected) =>
        Says(code + " score++;", expected + "\nScore +1", "private static bool IsLow(int x) => x < 3; private bool IsBusy => paused;");

    [Test]
    public void AMatchedContactSaysWhoAndThatBothAreStillThere() => Says("""
        foreach (var hit in systems.Get<PhysicsSystem>().CollisionEvents)
        {
            if (!hit.TryMatch("player", "coin", out _, out var coin)) continue;
            coin.Destroy();
            score++;
        }
        """, """
        For each collision
          only if player hits coin, with neither gone yet, otherwise on to the next one
          Remove coin
          Score +1
        """);

    [Test]
    public void AMatchThatIsNotWantedIsTurnedRoundWhole() => Says("""
        foreach (var hit in systems.Get<PhysicsSystem>().CollisionEvents)
            if (hit.TryMatch("player", "coin", out _, out _)) continue; else score++;
        """, """
        For each collision
          if player hits coin, with neither gone yet
            On to the next one
          otherwise
            Score +1
        """);

    [Test]
    public void TheOtherSideOfAContactIsAskedForItsKind() => Says("""
        foreach (var hit in systems.Get<PhysicsSystem>().CollisionEvents)
        {
            if (!hit.TryGetOther(boss!, out var other)) continue;
            switch (other.Tag) { case "coin" or "killFloor": score++; break; case "goal": wave++; break; }
        }
        """, """
        For each collision
          only if boss hits something, with neither gone yet, otherwise on to the next one
          if other is coin or kill floor
            Score +1
          if other is goal
            Wave +1
        """);

    [Test]
    public void AnEntityBuiltInOneExpressionIsOneSpawn() => Says("""
        boss = entities.CreateEntity("boss").With(new CTransform(Vec2.Zero)).With<CInput>();
        entities.CreateEntity("coin").With(new CTransform(boss.Center));
        boss.With(new CMovement(1, 2));
        """, """
        Spawn boss
        Spawn coin
        """);

    [Test]
    public void AVariableThatNowHoldsSomethingElseIsNotTheSpawn() => Says("""
        var foe = entities.CreateEntity("foe");
        foe = boss!;
        foe.With(new CMovement(1, 2)).With<CInput>();
        """, """
        Spawn foe
        Give foe movement
        Give foe input
        """);

    [Test]
    public void AComponentGoesToTheRightOneOfTwoAlike()
    {
        var spawns = Sources.Update("""
            var left = entities.CreateEntity("wall");
            var right = entities.CreateEntity("wall");
            left.With(new CMovement(1, 2)).With<CInput>();
            """).Frame().OfType<ActionStep>().ToList();

        Assert.That(spawns.Select(s => s.Extra), Is.EqualTo(new[] { "with movement, input", null }));
    }

    [TestCase("foe = entities.CreateEntity(\"foe\"); foe.With(new CMovement(1, 2));", "Spawn foe")]
    [TestCase("foe = entities.CreateEntity(\"foe\"); this.foe = boss!; foe.With(new CMovement(1, 2));", "Spawn foe\nFoe = boss\nGive foe movement")]
    public void AFieldIsTheSpawnOnlyWhileItCanHoldNothingElse(string code, string expected) => Says(code, expected, "private Entity foe = null!;");

    [Test]
    public void AComponentAddedOnlySometimesIsNotFoldedIntoTheSpawn() => Says("""
        var foe = entities.CreateEntity("foe").With(new CTransform(Vec2.Zero));
        if (armed) foe.With(new CMovement(1, 2));
        if (paused) return;
        foe.AddComponent<CInput>();
        """, """
        Spawn foe
        if armed
          Give foe movement
        only if not paused
        Give foe input
        """);

    [Test]
    public void AChainThatDoesMoreThanBuildKeepsTheRest() => Says("""
        entities.CreateEntity(Name()).With(new CTransform(Vec2.Zero)).Destroy();
        """, """
        Name
        Spawn name
        Remove name
        """, "private string Name() { wave++; return \"x\"; }");

    [TestCase("score = (int)boss!.Center.X;", "Score = the whole part of centre of boss X")]
    [TestCase("lives = (int)boss!.GetComponent<CTransform>().Velocity.AngleDegrees;", "Lives = the whole part of angle of boss velocity in degrees")]
    public void TheNewMeasuresReadInWords(string code, string expected) => Says(code, expected);

    [Test]
    public void TheNewSceneHelpersAreTriggersAndMoves()
    {
        var logic = Sources.Scene("""
            private int score; private bool ready;
            public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
            {
                var player = Entities.CreateEntity("player").With<CInput>();
                Input.MapDirections(player);
                Input.MapKeys("Fire", GeKeys.F, GeKeys.G);
                Input.OnPressed("Fire", () => score++);
                Input.OnPressed(GeKeys.Q, () => ChangeScene(new Other()));
                Input.ActionMapper.MapActionToComponent<CInput>("Fire", player, (_, held) => { if (!held || !ready) return; score = 9; });
            }
            public override void Unload() { score = 0; }
            """, "public class Other : Scene { public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r) { } }").Scene.Logic;

        Assert.That(logic.Events.Where(e => e.Id != "start").Select(e => $"{e.Title}: {Outline.Of(e.Body)}"), Is.EqualTo(new[]
        {
            "W or Up, checked every frame: Player up = whether W or Up is down",
            "S or Down, checked every frame: Player down = whether S or Down is down",
            "A or Left, checked every frame: Player left = whether A or Left is down",
            "D or Right, checked every frame: Player right = whether D or Right is down",
            "F or G pressed: Score +1",
            "Q pressed: Go to other (unless this scene is already being left)",
            "While F or G is down: only if ready\nScore = 9",
            "Scene is left: Score = 0"
        }));
    }

    [Test]
    public void EveryNthReadsAsAMultiple() => Says("if (wave % 5 == 0) score++;", """
        if wave is a multiple of 5
          Score +1
        """);
}
