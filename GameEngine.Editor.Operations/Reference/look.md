Making a polished game: pixel art, light, animation and a HUD. Read this before the first scene, because it decides how the game is built.

What makes a picture look rich is cheap here:
- Paint what stands still by code, once, with PixelCanvas: walls of stones that all differ, a floor with cracks, a sky. Loops and a seeded Random give hundreds of details. ToAnimation() makes it a picture for one entity on a low Layer.
- Put everything that moves, burns, can be picked up or walked into on entities of its own. The engine then moves, collides, sorts and lights it, levels and the editor can hold it, and it stays fast in a browser.
- RenderOptions.PixelArt = true with a small screen such as 480x270: every pixel is sharp and lands on a whole position, and text is drawn in pixel letters. Use sizes of 8, 16 and 24, and pictures with scale 1 in asset_add.
- RenderOptions.Darkness with a CLight on lamps, fires, the hero, shots and treasure. Nothing gives a place more mood for less work. Paint the ground as bright as by day and let the darkness do the rest, at .5 to .65: what is painted dark and then darkened again cannot be seen, and players get lost. PixelArt and Darkness stay as they are when the scene changes, so every scene sets both, a menu too.
- OnScreen = true for hearts, scores and frames: no camera moves them and no darkness covers them.

Do not paint the whole game into one picture every tick. It looks the same as this and costs a great deal: no levels, no editor, no lights, collisions and letters of your own, and a browser that stutters.

The short forms:
- var wall = new PixelCanvas(480, 270); wall.Rect, Oval, Line, Rows (pixel art from strings), Text, Glow, ShadeEdges; PixelCanvas.Shade(color, -.3) is darker, +.3 lighter; PixelCanvas.Mix(a, b, .5)
- new CAnimation(wall.ToAnimation())          for several frames side by side: canvas.ToAnimation(frames: 4, frameDelayMs: 90)
- new CLight(radius, color, strength) { Flicker = .3 }          Engine!.RenderOptions.Darkness = .7, DarknessColor
- new CLight(150, color) { CastsShadows = true }                 every CBoundingBox with blockVision: true (a wall, a trunk) throws a shadow in it. Best on the one light that moves, such as the hero's lantern: each such light costs several plain ones. Without it, light passes through walls
- picture.FlipX = true; picture.Flash(SKColors.White, .1); picture.Offset = new Vec2(0, -3); picture.Opacity = .5          picture is a CAnimation
- systems.Get<ParticleSystem>().Burst(at, 12, SKColors.Gold, speed: 80, isGlowing: true)          one handful of sparks
- Engine!.Systems.Get<ParticleSystem>().Stream(at, perSecond: 9, color)          embers, smoke, bubbles; in Initialize
- new CTransform(at) { OnScreen = true }          new CText("KEYS 3", 8) { Shadow = SKColors.Black, TextAlign = SKTextAlign.Left }

For rooms, floors and platforms, the level file holds walls, doors, monsters and keys, and the code paints what they look like. Then the editor shows the level, and changing it needs no code. How that fits together is at the end, after the complete scene.

Small things that players feel: a hop while walking, a flash and sparks on every hit, a short Engine!.CameraEffects.Shake, a shadow under whoever stands, and a different color for each area.

A complete scene in one place, without a level file. The ground is painted once, and the rest are entities:

using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace MyGame;

/// <summary>A clearing at night: walk to the wisps and gather them.</summary>
public class ClearingScene : Scene
{
    public override int VirtualWidth => 480;
    public override int VirtualHeight => 270;

    private static readonly Dictionary<char, SKColor> Ink = new()
    {
        ['#'] = new(0xff1a1420), ['r'] = new(0xffb8433c), ['R'] = new(0xffe8735a), ['s'] = new(0xfff0c8a0), ['b'] = new(0xff3d4f86), ['B'] = new(0xff6480b8),
        ['y'] = new(0xffffe08a), ['o'] = new(0xffff9a3c), ['w'] = new(0xfffff6d8), ['n'] = new(0xff5a3a2c), ['N'] = new(0xff8a5a3c), ['c'] = new(0xff9df2e6)
    };
    private static readonly string[] Walker =
    [
        "....####....", "...#rrRR#...", "..#rrrRRR#..", "..#rssssR#..", "..#r#ss#R#..", "..#rssssR#..", "...#ssss#...", "..#bbbbBB#..",
        ".#sbbbbBBs#.", ".#sbbyyBBs#.", "..#bbbbBB#..", "..#bbbbBB#..", "..#nn##NN#..", "...##..##..."
    ];
    private static readonly string[][] Fire =
    [
        ["......y.....", ".....yy.....", "....oyyo....", "...oowyoo...", "...owwwyo...", "..oowwwwoo..", ".nNoowwooNn.", "nNNnnNNnnNNn", ".nn..nn..nn."],
        [".....y......", "....yo......", "....oyyo....", "....owyyo...", "...oowwwoo..", "..oowwwwyo..", ".nNoowwooNn.", "nNNnnNNnnNNn", ".nn..nn..nn."],
        [".......y....", "....y.yy....", "....oyyoo...", "...oywwyo...", "..oowwwyo...", "..oywwwwoo..", ".nNoowwooNn.", "nNNnnNNnnNNn", ".nn..nn..nn."]
    ];

    private readonly List<Entity> wisps = [];
    private Entity walker = null!;
    private CAnimation walkerPicture = null!;
    private CLight lantern = null!;
    private CText count = null!;
    private double time;

    public int Seed { get; set; } = 1;
    public int Gathered { get; private set; }

    public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> resetScene)
    {
        Engine!.RenderOptions.DrawFps = false;
        Engine.RenderOptions.PixelArt = true;
        Engine.RenderOptions.Darkness = .72;

        // What never moves: painted once, and every stone and blade is different.
        entities.CreateEntity("ground").With(new CTransform(new Vec2(240, 135)) { Layer = -10 }).With(new CAnimation(PaintGround(new Random(Seed)).ToAnimation()));

        // What moves, burns or is walked into: entities with boxes and lights.
        var fire = entities.CreateEntity("fire").With(new CTransform(new Vec2(232, 128)) { Layer = 2 })
            .With(new CBoundingBox(new Vec2(16, 10), blockVision: false, blockMove: true)).With(new CAnimation(Draw(Fire, 90)))
            .With(new CLight(120, new SKColor(0xffff9a4a)) { Flicker = .3 });
        Engine.Systems.Get<ParticleSystem>().Stream(fire.Center, 9, new SKColor(0xffffb050), speed: 14, seconds: 1.6f, gravity: -26, isGlowing: true);

        walker = entities.CreateEntity("walker").With(new CTransform(new Vec2(150, 160)) { Layer = 3 })
            .With(new CBoundingBox(new Vec2(10, 8), blockVision: false, blockMove: false)).With(walkerPicture = new CAnimation(Draw([Walker], 0)))
            .With(lantern = new CLight(58, new SKColor(0xffffd890), .8)).With(new CMovement(900, 85)).With<CInput>();
        input.MapDirections(walker);

        foreach (var (x, y, width, height) in new[] { (0, 0, 480, 34), (0, 236, 480, 34), (0, 0, 46, 270), (434, 0, 46, 270) })
            entities.CreateEntity("wood").With(new CTransform(new Vec2(x, y))).With(new CBoundingBox(new Vec2(width, height), blockVision: false, blockMove: true));

        wisps.Clear();
        var random = new Random(Seed + 1);
        for (int i = 0; i < 7; i++)
            wisps.Add(entities.CreateEntity("wisp").With(new CTransform(new Vec2(random.Next(70, 400), random.Next(60, 215))) { Layer = 4 })
                .With(new CBoundingBox(new Vec2(6, 6), blockVision: false, blockMove: false)).With(new CAnimation(Draw([[".cc.", "cwwc", "cwwc", ".cc."]], 0)))
                .With(new CLight(40, new SKColor(0xff6fe8dc), .55)));

        // The screen's own things: no camera, no darkness.
        Gathered = 0;
        var bar = new PixelCanvas(480, 20);
        bar.Rect(0, 0, 480, 20, new SKColor(0xe0140f1c));
        bar.Rect(0, 19, 480, 1, new SKColor(0xff6b4a3a));
        bar.Rows([".cc.", "cwwc", "cwwc", ".cc."], Ink, 10, 8);
        entities.CreateEntity("bar").With(new CTransform(new Vec2(240, 10)) { OnScreen = true }).With(new CAnimation(bar.ToAnimation()));
        count = Write(entities, "0 / 7", 20, 14, SKTextAlign.Left);
        Write(entities, "THE CLEARING", 240, 14, SKTextAlign.Center).Color = new SKColor(0xffffd27a);
        Write(entities, "WASD TO WALK", 470, 14, SKTextAlign.Right).Color = new SKColor(0xff9c8f9c);
    }

    public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
    {
        time += deltaSeconds;
        var steps = walker.GetComponent<CInput>();
        bool isWalking = steps.Left || steps.Right || steps.Up || steps.Down;
        if (steps.Left != steps.Right) walkerPicture.FlipX = steps.Left;
        walkerPicture.Offset = new Vec2(0, -5 - (isWalking ? Math.Abs(Math.Sin(time * 12)) * 2 : 0));
        for (int i = 0; i < wisps.Count; i++)
            wisps[i].GetComponent<CAnimation>().Offset = new Vec2(Math.Sin(time * 1.3 + i) * 3, Math.Sin(time * 2.1 + i * 2) * 3);

        foreach (var contact in systems.Get<PhysicsSystem>().CollisionEvents)
        {
            if (!contact.TryMatch("walker", "wisp", out _, out var wisp)) continue;
            systems.Get<ParticleSystem>().Burst(wisp.Center, 18, new SKColor(0xff9df2e6), speed: 70, isGlowing: true);
            walkerPicture.Flash(new SKColor(0xffd8fffa), .08);
            Audio?.Play("Gather", SoundType.SoundEffect);
            wisps.Remove(wisp);
            wisp.Destroy();
            lantern.Radius += 9;
            count.Text = ++Gathered < 7 ? $"{Gathered} / 7" : "ALL GATHERED";
        }
    }

    private static PixelCanvas PaintGround(Random random)
    {
        var ground = new PixelCanvas(480, 270);
        var grass = new SKColor(0xff3f6b4a);
        ground.Clear(grass);
        for (int i = 0; i < 2600; i++)
            ground.Oval(random.Next(480), random.Next(270), random.Next(1, 7), random.Next(1, 3), PixelCanvas.Shade(grass, random.NextDouble() * .22 - .16));
        for (int x = 0; x < 480; x++)
        {
            int middle = 176 + (int)(Math.Sin(x * .021) * 22), half = 11 + random.Next(3);
            ground.Rect(x, middle - half, 1, 2 * half, new SKColor(0xff7c6048));
            for (int i = 0; i < 3; i++)
                ground.Oval(x, middle + random.Next(3 - half, half - 2), random.Next(1, 5), 1, PixelCanvas.Shade(new SKColor(0xff7c6048), random.NextDouble() * .24 - .16));
        }
        for (int i = 0; i < 500; i++)
        {
            int x = random.Next(480), y = random.Next(270), tall = random.Next(2, 5);
            ground.Line(x, y, x + random.Next(-1, 2), y - tall, PixelCanvas.Shade(grass, .1 + random.NextDouble() * .25));
        }
        for (int i = 0; i < 46; i++) Stone(random.Next(50, 430), random.Next(44, 228), random.Next(2, 6));
        for (int i = 0; i < 14; i++) Stone(240 + (int)(Math.Cos(i * .449) * 17), 136 + (int)(Math.Sin(i * .449) * 11), 3);

        // Trees from the back to the front, each with a shadow, a dark edge and light from above.
        for (int i = 0; i < 150; i++)
        {
            int y = i * 2 - 8, side = random.Next(4), x = side switch { 0 => random.Next(-6, 40), 1 => random.Next(442, 488), _ => random.Next(480) };
            if (side > 1 && y is > 22 and < 252) continue;
            int size = random.Next(13, 22);
            var leaves = PixelCanvas.Mix(new SKColor(0xff2c5a46), new SKColor(0xff4a6a34), random.NextDouble());
            ground.Oval(x + 3, y + size / 2 + 3, size, size / 2, new SKColor(0x70100c18));
            ground.Oval(x, y, size, size - 3, PixelCanvas.Shade(leaves, -.62));
            ground.Oval(x, y - 1, size - 1, size - 4, leaves);
            for (int leaf = 0; leaf < size * 3; leaf++)
            {
                double angle = random.NextDouble() * Math.Tau, out_ = Math.Sqrt(random.NextDouble()) * (size - 4);
                int lx = x + (int)(Math.Cos(angle) * out_), ly = y - 2 + (int)(Math.Sin(angle) * out_ * .8);
                ground.Oval(lx, ly, 2, 1, PixelCanvas.Shade(leaves, (y - ly) / (double)size * .35 + random.NextDouble() * .12 - .05));
            }
        }
        ground.ShadeEdges(40, .55);
        return ground;

        void Stone(int x, int y, int size)
        {
            var rock = PixelCanvas.Mix(new SKColor(0xff6f7486), new SKColor(0xff8a8078), random.NextDouble());
            ground.Oval(x + 1, y + 1, size, size / 2 + 1, new SKColor(0x80141020));
            ground.Oval(x, y, size, size / 2 + 1, PixelCanvas.Shade(rock, -.3));
            ground.Oval(x, y - 1, size - 1, size / 2, rock);
            ground.Rect(x - size / 2, y - size / 2, size / 2 + 1, 1, PixelCanvas.Shade(rock, .35));
        }
    }

    private static Animation Draw(string[][] frames, float delay)
    {
        int width = frames[0][0].Length;
        var canvas = new PixelCanvas(width * frames.Length, frames[0].Length);
        for (int i = 0; i < frames.Length; i++) canvas.Rows(frames[i], Ink, i * width, 0);
        return canvas.ToAnimation(frames.Length, delay);
    }

    private static CText Write(EntityManager entities, string text, int x, int y, SKTextAlign align)
    {
        var letters = new CText(text, 8) { Color = SKColors.White, TextAlign = align, Shadow = new SKColor(0xff000000) };
        entities.CreateEntity("text").With(new CTransform(new Vec2(x, y)) { OnScreen = true, Layer = 1 }).With(letters);
        return letters;
    }
}

Rooms from a level file, painted by code. level_edit made the level from a map, where # is {"tag":"wall","components":[{"type":"CBoundingBox","size":{"x":16,"y":16},"blockVision":true,"blockMovement":true}]}, * is {"tag":"lamp","components":[{"type":"CLight","radius":70,"color":"#ffa050","flicker":0.25}]} and @ is {"tag":"player","components":[{"type":"CBoundingBox","size":{"x":10,"y":8},"blockVision":false,"blockMovement":false}]}. The loader hands over every entity as it is made, so walls can be painted where they are, and the engine collides with them:

using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using GameEngine.Core.Utils;
using SkiaSharp;

namespace MyGame;

public class RoomsScene : Scene
{
    public override int VirtualWidth => 480;
    public override int VirtualHeight => 270;
    public int Level { get; set; } = 1;

    public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> resetScene)
    {
        Engine!.RenderOptions.DrawFps = false;
        Engine.RenderOptions.PixelArt = true;
        Engine.RenderOptions.Darkness = .6;

        var random = new Random(Level);
        var stone = Level switch { 1 => new SKColor(0xff7a8296), 2 => new SKColor(0xff6f8f74), _ => new SKColor(0xff9a7466) };
        var ground = new PixelCanvas(480, 270);
        for (int y = 0; y < 270; y += 12)
            for (int x = -(y / 12 % 2) * 12; x < 480; x += 24)
            {
                ground.Rect(x, y, 24, 12, PixelCanvas.Shade(stone, -.55));
                ground.Rect(x, y, 23, 11, PixelCanvas.Shade(stone, random.NextDouble() * .14 - .3));
            }

        var loader = LevelManager.CreateLoader(LoadAssets());
        loader.RegisterEntityHandler("wall", (wall, _, _) =>
        {
            var at = wall.GetComponent<CTransform>().Position;
            var size = wall.GetComponent<CBoundingBox>().Size;
            int x = (int)at.X, y = (int)at.Y, width = (int)size.X, height = (int)size.Y;
            ground.Rect(x, y + height, width, 5, new SKColor(0x70000000));
            ground.Rect(x, y, width, height, PixelCanvas.Shade(stone, random.NextDouble() * .1));
            ground.Rect(x, y, width, 2, PixelCanvas.Shade(stone, .35));
            ground.Rect(x, y + height - 4, width, 4, PixelCanvas.Shade(stone, -.35));
        });
        loader.RegisterEntityHandler("player", (player, _, _) =>
        {
            var body = new PixelCanvas(10, 14);
            body.Oval(5, 3, 3, 3, new SKColor(0xfff0c8a0));
            body.Rect(1, 6, 8, 7, new SKColor(0xff4f6fb0));
            player.With(new CAnimation(body.ToAnimation()) { Offset = new Vec2(0, -4) }).With(new CLight(110, new SKColor(0xffffe0b0), .8) { CastsShadows = true }).With(new CMovement(900, 90)).With<CInput>();
            player.GetComponent<CTransform>().Layer = 2;
            input.MapDirections(player);
        });
        loader.LoadLevel(LevelFile.LoadFromFile($"levels/level{Level}.json", AssetSource), entities, input, audio);

        entities.CreateEntity("ground").With(new CTransform(new Vec2(240, 135)) { Layer = -10 }).With(new CAnimation(ground.ToAnimation()));
    }
}
