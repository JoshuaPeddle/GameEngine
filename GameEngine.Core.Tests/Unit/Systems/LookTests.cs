using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace GameEngine.Core.Tests.Unit.Systems;

/// <summary>What makes a game look good without a painter of its own: pixels, light, a HUD, and sprites that react.</summary>
public class LookTests
{
    private static readonly SKColor Grey = new(0xff808080);

    private sealed class Stage(Action<Engine, EntityManager> build) : Scene
    {
        public override int VirtualWidth => 80;
        public override int VirtualHeight => 40;
        public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
        {
            Engine!.RenderOptions.DrawFps = false;
            Engine.RenderOptions.DrawBoundingBoxes = false;
            build(Engine, entities);
        }
    }

    private static SKBitmap Draw(Action<Engine, EntityManager> build, int width = 80, int height = 40, int ticks = 1, Action<Engine>? then = null)
    {
        using var engine = new Engine(audioEnabled: false);
        engine.SizeChanged(width, height);
        engine.ChangeScene(new Stage(build));
        engine.Tick(1 / 120.0);
        engine.NotifyFirstPresent();
        for (int i = 0; i < ticks; i++) engine.Tick(1 / 120.0);
        then?.Invoke(engine);
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        engine.Systems.Get<RenderSystem>().DrawEntitiesToCanvas(canvas, engine.GetRenderSnapshot());
        return bitmap;
    }

    private static CAnimation Filled(int width, int height, SKColor color)
    {
        var canvas = new PixelCanvas(width, height);
        canvas.Clear(color);
        return new CAnimation(canvas.ToAnimation());
    }

    private static void Floor(EntityManager entities) =>
        entities.CreateEntity("floor").With(new CTransform(new Vec2(40, 20)) { Layer = -1 }).With(Filled(80, 40, Grey));

    // Half red and half blue, so that every wrong side and every blur shows.
    private static CAnimation TwoSided()
    {
        var canvas = new PixelCanvas(4, 4);
        canvas.Rect(0, 0, 2, 4, SKColors.Red);
        canvas.Rect(2, 0, 2, 4, SKColors.Blue);
        return new CAnimation(canvas.ToAnimation());
    }

    [TestCase(80, 40), TestCase(240, 120), TestCase(200, 100), TestCase(213, 107)]
    public void PixelArtKeepsItsEdges(int width, int height)
    {
        using var picture = Draw((engine, entities) =>
        {
            engine.RenderOptions.PixelArt = true;
            entities.CreateEntity("two").With(new CTransform(new Vec2(40.3, 20.4))).With(TwoSided());
        }, width, height);

        int row = height / 2, blurred = 0, red = 0, blue = 0;
        for (int x = 0; x < width; x++)
        {
            var color = picture.GetPixel(x, row);
            if (color == SKColors.Red) red++;
            else if (color == SKColors.Blue) blue++;
            else if (color != SKColors.White) blurred++;
        }

        Assert.Multiple(() =>
        {
            Assert.That(blurred, Is.LessThanOrEqualTo(width % 80 == 0 ? 0 : 3), "at most one smoothed column at each of three edges");
            Assert.That(red, Is.EqualTo(2 * width / 80.0).Within(1.6));
            Assert.That(blue, Is.EqualTo(red).Within(1));
        });
    }

    [Test]
    public void AMirroredPictureShowsItsOtherSide()
    {
        using var picture = Draw((_, entities) =>
        {
            entities.CreateEntity("plain").With(new CTransform(new Vec2(20, 20))).With(TwoSided());
            var mirrored = TwoSided();
            mirrored.FlipX = true;
            entities.CreateEntity("mirrored").With(new CTransform(new Vec2(60, 20))).With(mirrored);
        });
        Assert.That((picture.GetPixel(18, 20), picture.GetPixel(21, 20), picture.GetPixel(58, 20), picture.GetPixel(61, 20)),
            Is.EqualTo((SKColors.Red, SKColors.Blue, SKColors.Blue, SKColors.Red)));
    }

    [Test]
    public void AFlashFillsTheShapeAndPasses()
    {
        static void Build(Engine engine, EntityManager entities)
        {
            var picture = TwoSided();
            picture.Flash(SKColors.Lime, .05);
            entities.CreateEntity("hit").With(new CTransform(new Vec2(40, 20))).With(picture);
        }

        using var during = Draw(Build);
        using var after = Draw(Build, ticks: 12);
        Assert.Multiple(() =>
        {
            Assert.That(during.GetPixel(39, 20), Is.EqualTo(SKColors.Lime));
            Assert.That(during.GetPixel(30, 20), Is.EqualTo(SKColors.White), "only the shape");
            Assert.That(after.GetPixel(39, 20), Is.EqualTo(SKColors.Red));
        });
    }

    [Test]
    public void OffsetAndOpacityChangeOnlyThePicture()
    {
        using var picture = Draw((_, entities) =>
        {
            var high = TwoSided();
            high.Offset = new Vec2(0, -10);
            var faint = TwoSided();
            faint.Opacity = .5;
            entities.CreateEntity("high").With(new CTransform(new Vec2(20, 20))).With(high);
            entities.CreateEntity("faint").With(new CTransform(new Vec2(60, 20))).With(faint);
        });
        Assert.Multiple(() =>
        {
            Assert.That(picture.GetPixel(19, 10), Is.EqualTo(SKColors.Red));
            Assert.That(picture.GetPixel(19, 20), Is.EqualTo(SKColors.White));
            Assert.That(picture.GetPixel(59, 20).Green, Is.EqualTo(127).Within(2));
        });
    }

    [Test]
    public void LightHoldsBackTheDarkAndTheHudStaysOutOfBoth([Values] bool isPixelArt, [Values] bool hasCamera)
    {
        using var picture = Draw((engine, entities) =>
        {
            engine.RenderOptions.PixelArt = isPixelArt;
            engine.RenderOptions.Darkness = .9;
            Floor(entities);
            entities.CreateEntity("lamp").With(new CTransform(new Vec2(60, 20))).With(new CLight(15, SKColors.White));
            entities.CreateEntity("hearts").With(new CTransform(new Vec2(4, 4)) { OnScreen = true, Layer = -5 }).With(Filled(4, 4, Grey));
            if (hasCamera) entities.CreateEntity("camera").With(new CCamera { Position = new Vec2(60, 20) });
        });
        int lampX = hasCamera ? 40 : 60, farX = hasCamera ? 70 : 20;
        if (hasCamera) farX = 10;
        Assert.Multiple(() =>
        {
            Assert.That(picture.GetPixel(lampX, 20).Red, Is.GreaterThan(Grey.Red - 10), "at the lamp it is as painted, or brighter");
            Assert.That(picture.GetPixel(farX, 30).Red, Is.LessThan(40), "far from it, it is dark");
            Assert.That(picture.GetPixel(4, 4), Is.EqualTo(Grey), "the HUD is as painted, whatever its layer and wherever the camera is");
        });
    }

    [Test]
    public void WithoutDarknessNothingChangesAndALightOnlyAdds()
    {
        using var plain = Draw((_, entities) => Floor(entities));
        using var lit = Draw((_, entities) =>
        {
            Floor(entities);
            entities.CreateEntity("lamp").With(new CTransform(new Vec2(60, 20))).With(new CLight(15, SKColors.Red));
        });
        Assert.Multiple(() =>
        {
            Assert.That(plain.GetPixel(20, 20), Is.EqualTo(Grey));
            Assert.That(lit.GetPixel(20, 20), Is.EqualTo(Grey));
            Assert.That(lit.GetPixel(60, 20).Red, Is.GreaterThan(Grey.Red + 30));
            Assert.That(lit.GetPixel(60, 20).Green, Is.EqualTo(Grey.Green).Within(1));
        });
    }

    [Test]
    public void PixelLettersAreSharpAndMeasured()
    {
        using var picture = Draw((engine, entities) =>
        {
            engine.RenderOptions.PixelArt = true;
            entities.CreateEntity("text").With(new CTransform(new Vec2(10, 20))).With(new CText("KEY: 3", 8) { Color = SKColors.Black, TextAlign = SKTextAlign.Left });
        });
        var colors = picture.Pixels.Distinct().ToArray();
        var inked = Enumerable.Range(0, 80).Where(x => Enumerable.Range(0, 40).Any(y => picture.GetPixel(x, y) == SKColors.Black)).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(colors, Is.EquivalentTo(new[] { SKColors.Black, SKColors.White }), "no smoothed edge");
            Assert.That((inked[0], inked[^1]), Is.EqualTo((10, 10 + PixelFont.Measure("KEY: 3") - 1)));
            Assert.That(PixelFont.Measure("crème brûlée"), Is.EqualTo(PixelFont.Measure("creme brulee")));
            Assert.That(PixelFont.Measure("A", 3), Is.EqualTo(15));
        });
    }

    [Test]
    public void EveryLetterDiffersFromEveryOther()
    {
        var shapes = new Dictionary<string, char>();
        for (char letter = '!'; letter <= '~'; letter++)
        {
            var canvas = new PixelCanvas(8, 8);
            canvas.Text(letter.ToString(), 0, 0, SKColors.Black);
            var dots = Enumerable.Range(0, 64).Where(i => canvas[i % 8, i / 8] == SKColors.Black).Select(i => i.ToString()).ToList();
            Assert.That(dots, Is.Not.Empty, $"'{letter}'");
            Assert.That(shapes.TryAdd(string.Join(" ", dots), letter), Is.True, $"'{letter}' looks like '{(shapes.TryGetValue(string.Join(" ", dots), out var other) ? other : ' ')}'");
        }
    }

    [Test]
    public void ACanvasPaintsWhatItIsTold()
    {
        var canvas = new PixelCanvas(12, 8);
        canvas.Clear(SKColors.Black);
        canvas.Rect(-3, -3, 5, 5, SKColors.Red);
        canvas.Rows(["ab", " a"], new Dictionary<char, SKColor> { ['a'] = SKColors.Lime, ['b'] = SKColors.Blue }, 4, 4, flipX: true);
        canvas[20, 20] = SKColors.Red;
        canvas.Line(11, 0, 11, 7, SKColors.Yellow);
        canvas[0, 7] = SKColors.White.WithAlpha(128);
        Assert.Multiple(() =>
        {
            Assert.That(canvas[1, 1], Is.EqualTo(SKColors.Red));
            Assert.That(canvas[2, 2], Is.EqualTo(SKColors.Black));
            Assert.That((canvas[4, 4], canvas[5, 4], canvas[4, 5], canvas[5, 5]), Is.EqualTo((SKColors.Blue, SKColors.Lime, SKColors.Lime, SKColors.Black)));
            Assert.That(canvas[11, 7], Is.EqualTo(SKColors.Yellow));
            Assert.That(canvas[0, 7].Red, Is.EqualTo(128).Within(1));
            Assert.That(canvas.ToAnimation(3, 90).frameWidth, Is.EqualTo(4));
            Assert.Throws<ArgumentException>(() => canvas.ToAnimation(5));
        });
    }

    [Test]
    public void SparksFlyInOneLineAndEmbersKeepComing()
    {
        using var burst = Draw((_, entities) => Floor(entities), ticks: 2, then: engine =>
        {
            engine.Systems.Get<ParticleSystem>().Burst(new Vec2(40, 20), 40, SKColors.Red, speed: 30);
            for (int i = 0; i < 6; i++) engine.Tick(1 / 120.0);
        });
        using var stream = Draw((engine, entities) =>
        {
            Floor(entities);
            engine.Systems.Get<ParticleSystem>().Stream(new Vec2(40, 30), 200, SKColors.Lime);
        }, ticks: 60);
        Assert.Multiple(() =>
        {
            Assert.That(burst.Pixels.Count(c => c.Red > 200 && c.Green < 100), Is.GreaterThan(15));
            Assert.That(stream.Pixels.Count(c => c.Green > 200 && c.Red < 100), Is.GreaterThan(15));
        });
    }

    [Test]
    public void DrawingALitSceneAllocatesNextToNothing()
    {
        using var engine = new Engine(audioEnabled: false);
        engine.ChangeScene(new Stage((e, entities) =>
        {
            e.RenderOptions.PixelArt = true;
            e.RenderOptions.Darkness = .8;
            Floor(entities);
            for (int i = 0; i < 20; i++) entities.CreateEntity("lamp").With(new CTransform(new Vec2(i * 4, 20))).With(new CLight(12, SKColors.Orange) { Flicker = .3 });
            entities.CreateEntity("text").With(new CTransform(new Vec2(40, 10)) { OnScreen = true }).With(new CText("SCORE", 8) { Shadow = SKColors.Black });
        }));
        engine.Tick(1 / 120.0);
        engine.NotifyFirstPresent();
        engine.Tick(1 / 120.0);
        using var bitmap = new SKBitmap(160, 80);
        using var canvas = new SKCanvas(bitmap);
        var renderer = engine.Systems.Get<RenderSystem>();
        for (int i = 0; i < 20; i++) renderer.DrawEntitiesToCanvas(canvas, engine.GetRenderSnapshot());
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) renderer.DrawEntitiesToCanvas(canvas, engine.GetRenderSnapshot());
        Assert.That((GC.GetAllocatedBytesForCurrentThread() - before) / 100, Is.LessThan(4096));
    }

    [Test]
    public void ALevelCanHoldLampsAndAHud()
    {
        var factory = new ComponentFactory(null!);
        Component Make(string type, string json) => factory.CreateComponent(type, System.Text.Json.JsonDocument.Parse(json).RootElement);
        var light = (CLight)Make("CLight", """{ "type": "CLight", "radius": 40, "color": "#ff8000", "castsShadows": true, "flicker": 0.2 }""");
        var place = (CTransform)Make("CTransform", """{ "type": "CTransform", "position": { "x": 1, "y": 2 }, "onScreen": true }""");
        Assert.Multiple(() =>
        {
            Assert.That((light.Radius, light.Color, light.Strength, light.Flicker), Is.EqualTo((40.0, new SKColor(0xffff8000), 1.0, 0.2)));
            Assert.That((place.OnScreen, light.CastsShadows), Is.EqualTo((true, true)));
            Assert.That(() => Make("CLight", """{ "type": "CLight", "color": "warm" }"""), Throws.Exception.With.Message.Contains("#ffb060"));
        });
    }

    [Test]
    public void PicturesNobodyDrawsAnyMoreAreLetGo()
    {
        Entity? ground = null;
        using var engine = new Engine(audioEnabled: false);
        engine.SizeChanged(80, 40);
        engine.ChangeScene(new Stage((_, entities) => ground = entities.CreateEntity("ground").With(new CTransform(new Vec2(40, 20))).With(Filled(80, 40, Grey))));
        engine.Tick(1 / 120.0);
        engine.NotifyFirstPresent();
        using var bitmap = new SKBitmap(80, 40);
        using var canvas = new SKCanvas(bitmap);
        var renderer = engine.Systems.Get<RenderSystem>();
        var kept = (System.Collections.IDictionary)typeof(RenderSystem).GetField("_immutableImages", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(renderer)!;
        for (int i = 0; i < 600; i++)
        {
            ground!.RemoveComponent<CAnimation>();
            ground.With(Filled(80, 40, new SKColor((byte)i, 100, 100)));
            engine.Tick(1 / 120.0);
            renderer.DrawEntitiesToCanvas(canvas, engine.GetRenderSnapshot());
        }

        Assert.Multiple(() =>
        {
            Assert.That(kept.Count, Is.LessThanOrEqualTo(120));
            Assert.That(bitmap.GetPixel(40, 20), Is.EqualTo(new SKColor(599 % 256, 100, 100)), "and the last one is there");
        });
    }

    [TestCase(20, 40, 20, true), TestCase(0, 40, 20, false), TestCase(20, 4000, 20, false), TestCase(20, 95, 20, true)]
    public void OnlyAFlickerThatCanBeSeenKeepsAStillGameDrawing(double radius, double x, double y, bool draws)
    {
        using var engine = new Engine(audioEnabled: false);
        engine.SizeChanged(80, 40);
        engine.ChangeScene(new Stage((_, entities) => entities.CreateEntity("lamp").With(new CTransform(new Vec2(x, y))).With(new CLight(radius, SKColors.White) { Flicker = .3 })));
        for (int i = 0; i < 120; i++) { engine.Present(1 / 60.0); engine.NotifyFirstPresent(); }

        int frames = 0;
        for (int i = 0; i < 30; i++) if (engine.Present(1 / 60.0)) frames++;

        Assert.That(frames, draws ? Is.GreaterThan(20) : Is.Zero);
    }

    [Test]
    public void AFlickerIsLookedForWhereTheCameraIs([Values] bool isThere)
    {
        using var engine = new Engine(audioEnabled: false);
        engine.SizeChanged(80, 40);
        engine.ChangeScene(new Stage((_, entities) =>
        {
            entities.CreateEntity("camera").With(new CCamera { Position = new Vec2(4000, 2000), Zoom = 2 });
            entities.CreateEntity("lamp").With(new CTransform(isThere ? new Vec2(4010, 2005) : new Vec2(40, 20))).With(new CLight(5, SKColors.White) { Flicker = .3 });
        }));
        for (int i = 0; i < 120; i++) { engine.Present(1 / 60.0); engine.NotifyFirstPresent(); }

        int frames = 0;
        for (int i = 0; i < 30; i++) if (engine.Present(1 / 60.0)) frames++;

        Assert.That(frames, isThere ? Is.GreaterThan(20) : Is.Zero);
    }

    [Test]
    public void SparksThatLastNoTimeAreNoneAndNonsenseIsNamed()
    {
        using var engine = new Engine(audioEnabled: false);
        engine.ChangeScene(new Stage((_, _) => { }));
        engine.Tick(1 / 120.0);
        var sparks = engine.Systems.Get<ParticleSystem>();

        Assert.Multiple(() =>
        {
            Assert.That(() => sparks.Burst(default, 5, SKColors.Red, seconds: 0), Throws.Nothing);
            Assert.That(() => sparks.Burst(default, -5, SKColors.Red), Throws.Nothing);
            Assert.That(() => sparks.Burst(default, 5, SKColors.Red, speed: float.NaN), Throws.InstanceOf<ArgumentOutOfRangeException>().With.Property("ParamName").EqualTo("speed"));
            Assert.That(() => sparks.Burst(default, 5, SKColors.Red, seconds: float.NaN), Throws.InstanceOf<ArgumentOutOfRangeException>().With.Property("ParamName").EqualTo("seconds"));
            Assert.That(() => sparks.Stream(default, 5, SKColors.Red, size: float.NaN), Throws.InstanceOf<ArgumentOutOfRangeException>().With.Property("ParamName").EqualTo("size"));
        });
    }

    [Test]
    public void WhatStandsOnTheScreenIsPickedThereAndFirst()
    {
        var entities = new EntityManager();
        var hud = entities.CreateEntity("hud").With(new CTransform(new Vec2(10, 10)) { OnScreen = true }).With(Filled(8, 8, Grey));
        var floor = entities.CreateEntity("floor").With(new CTransform(new Vec2(500, 500))).With(Filled(80, 40, Grey));
        entities.Update();
        var snapshot = new RenderSnapshot();
        entities.BuildRenderSnapshot(snapshot);

        Assert.Multiple(() =>
        {
            Assert.That(RenderSystem.PickTopmost(snapshot, new Vec2(500, 500), new Vec2(10, 10)), Is.EqualTo(hud.Id));
            Assert.That(RenderSystem.PickTopmost(snapshot, new Vec2(500, 500), new Vec2(40, 20)), Is.EqualTo(floor.Id));
            Assert.That(RenderSystem.PickTopmost(snapshot, new Vec2(10, 10)), Is.Null);
        });
    }

    // Seen in a game: "THE FOREST GLOWS ? PRESS R", where a long dash was meant.
    [TestCase("glows \u2014 press R", "glows - press R"), TestCase("it\u2019s \u201Cyours\u201D\u2026", "it's \"yours\"..."), TestCase("caf\u00E9 \u00D73", "cafe x3"),
     TestCase("\u00C6r\u00F8 stra\u00DFe", "AEro strasse"), TestCase("\u2665", "?")]
    public void WhatTheFontLacksIsDrawnPlain(string written, string plain)
    {
        using var asWritten = Draw((engine, entities) => Write(engine, entities, written), 160, 40);
        using var asPlain = Draw((engine, entities) => Write(engine, entities, plain), 160, 40);

        Assert.Multiple(() =>
        {
            Assert.That(asWritten.Bytes, Is.EqualTo(asPlain.Bytes));
            Assert.That(PixelFont.Measure(written), Is.EqualTo(PixelFont.Measure(plain)));
            Assert.That(asPlain.Pixels.Distinct().Count(), Is.GreaterThan(1), "something is drawn");
        });

        static void Write(Engine engine, EntityManager entities, string text)
        {
            engine.RenderOptions.PixelArt = true;
            entities.CreateEntity("text").With(new CTransform(new Vec2(40, 20))).With(new CText(text, 8) { Color = SKColors.Black });
        }
    }

    private static Entity Wall(EntityManager entities, double x, double y, double width, double height, bool blocks = true) =>
        entities.CreateEntity("wall").With(new CTransform(new Vec2(x, y))).With(new CBoundingBox(new Vec2(width, height), blockVision: blocks, blockMove: true));

    // A lamp at 20,20 and a post from 38 to 42, on a floor of 80 by 40.
    private static SKBitmap Post(bool isPixelArt, bool casts = true, bool blocks = true, double darkness = .8) => Draw((engine, entities) =>
    {
        engine.RenderOptions.PixelArt = isPixelArt;
        engine.RenderOptions.Darkness = darkness;
        Floor(entities);
        Wall(entities, 38, 18, 4, 4, blocks);
        entities.CreateEntity("lamp").With(new CTransform(new Vec2(20, 20))).With(new CLight(70, SKColors.White) { CastsShadows = casts });
    });

    [Test]
    public void WhatBlocksSightThrowsAShadowAndIsLitItself([Values] bool isPixelArt)
    {
        using var shadowed = Post(isPixelArt);
        using var open = Post(isPixelArt, casts: false);

        Assert.Multiple(() =>
        {
            Assert.That(shadowed.GetPixel(55, 20).Red, Is.LessThan(open.GetPixel(55, 20).Red - 20), "behind the post");
            Assert.That(Far(shadowed.GetPixel(40, 20), open.GetPixel(40, 20)), Is.LessThanOrEqualTo(Rounding), "the post itself");
            Assert.That(Far(shadowed.GetPixel(30, 20), open.GetPixel(30, 20)), Is.LessThanOrEqualTo(Rounding), "before it");
            Assert.That(Far(shadowed.GetPixel(55, 34), open.GetPixel(55, 34)), Is.LessThanOrEqualTo(Rounding), "beside the shadow");
            Assert.That(Far(shadowed.GetPixel(10, 20), open.GetPixel(10, 20)), Is.LessThanOrEqualTo(Rounding), "on the other side");
        });
    }

    // A light with shadows is painted in five parts and two passes, and every part is rounded to a whole shade,
    // on some processors up and on others down. Shadows are told from that by being far darker.
    private const int Rounding = 5 * 2;

    private static int Far(SKColor one, SKColor other) =>
        Math.Max(Math.Abs(one.Red - other.Red), Math.Max(Math.Abs(one.Green - other.Green), Math.Abs(one.Blue - other.Blue)));

    [Test]
    public void OnlyALightThatIsToldToAndABoxThatBlocksSightMakeShadows()
    {
        using var plain = Post(true, casts: false);
        using var glass = Post(true, blocks: false);
        using var day = Post(true, darkness: 0);
        using var dayPlain = Post(true, casts: false, darkness: 0);

        Assert.Multiple(() =>
        {
            Assert.That(glass.Bytes, Is.EqualTo(plain.Bytes));
            Assert.That(Far(day.GetPixel(40, 5), dayPlain.GetPixel(40, 5)), Is.LessThanOrEqualTo(Rounding));
            Assert.That(day.GetPixel(55, 20), Is.EqualTo(Grey), "without darkness, only what the light adds is missing");
        });
    }

    // From right beside a long wall the shadow is nearly half the world, and no corner of it may be lit.
    [TestCase(40, 18.5), TestCase(8, 18.5), TestCase(72, 19.9), TestCase(40, 5)]
    public void NothingShinesThroughAWall(double x, double y)
    {
        using var picture = Draw((engine, entities) =>
        {
            engine.RenderOptions.Darkness = .8;
            Floor(entities);
            Wall(entities, -40, 20, 160, 2);
            entities.CreateEntity("lamp").With(new CTransform(new Vec2(x, y))).With(new CLight(90, SKColors.White) { CastsShadows = true });
        });
        using var dark = Draw((engine, entities) => { engine.RenderOptions.Darkness = .8; Floor(entities); });

        for (int row = 24; row < 40; row += 5)
            for (int column = 0; column < 80; column += 4)
                Assert.That(picture.GetPixel(column, row), Is.EqualTo(dark.GetPixel(column, row)), $"at {column},{row}");
    }

    [Test]
    public void ShadowsFollowTheCameraAndALampOnAWallStillShines()
    {
        void Place(Engine engine, EntityManager entities, double x, double y, bool inWall)
        {
            engine.RenderOptions.Darkness = .8;
            entities.CreateEntity("floor").With(new CTransform(new Vec2(x + 40, y + 20)) { Layer = -1 }).With(Filled(80, 40, Grey));
            Wall(entities, x + 38, y + 18, 4, 4);
            entities.CreateEntity("lamp").With(new CTransform(new Vec2(x + (inWall ? 40 : 20), y + 20))).With(new CLight(70, SKColors.White) { CastsShadows = true });
        }

        using var here = Draw((engine, entities) => Place(engine, entities, 0, 0, false));
        using var there = Draw((engine, entities) =>
        {
            Place(engine, entities, 1000, 500, false);
            entities.CreateEntity("camera").With(new CCamera { Position = new Vec2(1040, 520) });
        });
        using var onWall = Draw((engine, entities) => Place(engine, entities, 0, 0, true));

        Assert.Multiple(() =>
        {
            Assert.That(there.Bytes, Is.EqualTo(here.Bytes));
            Assert.That(onWall.GetPixel(55, 20).Red, Is.GreaterThan(here.GetPixel(55, 20).Red + 20));
        });
    }
}
