using System.Numerics;
using GameEngine.Core;
using GameEngine.Core.Components;
using Headless3D;
using SkiaSharp;
using static GameEngine.Core.Pointer;

namespace Proof3D;

// Both layers show the number of the tick that made them, as eight squares each: white is 1, black is 0.
// The 2D layer does so at its top and at its bottom, so that a torn one would show too.
public sealed class ProofScene : Scene3D
{
    public const int Bits = 8;
    private const int Sprites = 20;
    private static readonly SKRect Button = new(1040, 300, 1240, 390);
    private readonly List<CTransform> _sprites = [];
    private readonly Random _more = new(9);
    private Model[] _kinds = [];
    private readonly CAnimation[] _marks2D = new CAnimation[Bits];
    private readonly CAnimation[] _marksTop = new CAnimation[Bits];
    private readonly Thing[] _marks3D = new Thing[Bits];
    private Animation _white = null!, _black = null!;
    private CText _text = null!, _status = null!;
    private CTransform _ring = null!;
    private Thing _ball = null!;
    private double _time;
    private float _orbit = 0.4f;
    private Vec2? _dragged;

    public override int VirtualWidth => 1280;
    public override int VirtualHeight => 720;

    public int Ticks { get; private set; }
    public float Aspect { get; set; } = 1280f / 720;
    public int Taps2D { get; private set; }
    public int Taps3D { get; private set; }
    public string LastTap { get; private set; } = "";
    // Like most games: the 2D layer changes once a second, not in every frame.
    public bool Calm { get; set; }
    // A 2D layer like a full inventory over a see-through sheet: every pixel is blended, with 120 more sprites and 24 lines of text.
    public bool Heavy
    {
        set
        {
            foreach (var entity in _heavy) entity.Destroy();
            _heavy.Clear();
            if (!value) return;
            Entity Put(double x, double y, Component what) { var made = Entities.CreateEntity("heavy").With(new CTransform(new Vec2(x, y)) { Layer = -1 }).With(what); _heavy.Add(made); return made; }
            Put(640, 360, new CAnimation(Square(1280, new SKColor(20, 30, 60, 60))));
            for (int i = 0; i < 120; i++) Put(60 + i % 20 * 61, 420 + i / 20 * 48, new CAnimation(Square(40, SKColor.FromHsv(i * 3, 60, 90, 150))));
            for (int i = 0; i < 24; i++) Put(170 + i % 4 * 310, 220 + i / 4 * 30, new CText($"Line {i}: some text that a game might show", 18) { Color = SKColors.White });
        }
    }
    private readonly List<Entity> _heavy = [];

    public string Status { set => _status.Text = value; }
    public event Action<string>? Tapped;

    public IEnumerable<(Vector2 In3D, Vector2 In2D)> MarkPlaces()
    {
        for (int i = 0; i < Bits; i++)
            if (World.Camera.Project(_marks3D[i].At, Aspect) is { } place) yield return (place, new Vector2((470 + i * 48) / 1280f, 640 / 720f));
    }

    protected override void Build(World3D world)
    {
        _sprites.Clear();
        world.Sky = Sky.Clear;
        world.Fog = new Fog(70, 260);
        static float Height(float x, float z) => MathF.Min(1, MathF.Max(0, (x * x + z * z - 300) * 0.0006f)) * (6 * MathF.Sin(x * 0.05f) * MathF.Cos(z * 0.04f) + 5);
        world.Ground(400, "#7fae5c", 0, Height, 5);
        var random = new Random(5);
        float Any(float span) => (random.NextSingle() - 0.5f) * span;
        var kinds = _kinds = Enumerable.Range(0, 24).Select(i => i % 4 == 0 ? Load("house") : Load("tree")).ToArray();
        for (int i = 0; i < 2100; i++)
        {
            float x = Any(320), z = Any(320);
            if (x * x + z * z < 200 || MathF.Abs(MathF.Sqrt(x * x + z * z) - 15) < 7) continue;
            var thing = world.Place($"thing {i}", kinds[i % (i % 7 == 0 ? 24 : 23)], new Vector3(x, world.GroundAt(x, z) - 0.3f, z), Any(360));
            thing.Scale = 0.7f + random.NextSingle() * 0.6f;
        }
        var crate = new Model("crate", [new Part("box", [1.6f, 1.6f, 1.6f], [0, 0.8f, 0], Color: "#c98f4e")]);
        for (int i = 0; i < 5; i++) world.Place($"crate {i}", crate, new Vector3(-6 + i * 3, 0, 0), i * 17);
        _ball = world.Place("ball", new Model("ball", [new Part("sphere", [1.4f, 1.4f, 1.4f], Color: "#e0433a")]), new Vector3(0, 3, 0), floats: true);
        for (int i = 0; i < 6; i++) world.Lamps.Add(new Lamp(new Vector3(-9 + i * 3.6f, 1.6f, 3), 7, i % 2 == 0 ? "#ffd070" : "#70c8ff", 0.8f));
        var mark = new Model("mark", [new Part("box", [0.045f, 0.045f, 0.002f], Color: "#ffffff", Glow: 1)]);
        for (int i = 0; i < Bits; i++) _marks3D[i] = world.Place($"mark {i}", mark, Vector3.Zero, floats: true);

        (_white, _black) = (Square(36, SKColors.White), Square(36, SKColors.Black));
        CText Text(double x, double y, int size, string text)
        {
            var made = new CText(text, size) { Color = SKColors.White };
            Entities.CreateEntity("text").With(new CTransform(new Vec2(x, y))).With(made);
            return made;
        }
        for (int i = 0; i < Sprites; i++)
        {
            var place = new CTransform(new Vec2(0, 0));
            _sprites.Add(place);
            Entities.CreateEntity("sprite").With(place).With(new CAnimation(Square(44, SKColor.FromHsv(i * 18, 70, 95, 200))));
        }
        Entities.CreateEntity("ring").With(_ring = new CTransform(new Vec2(0, 0))).With(new CAnimation(Square(120, SKColors.Yellow, round: true)));
        for (int i = 0; i < Bits; i++)
        {
            Entities.CreateEntity("mark").With(new CTransform(new Vec2(470 + i * 48, 640))).With(_marks2D[i] = new CAnimation(_black));
            Entities.CreateEntity("mark").With(new CTransform(new Vec2(470 + i * 48, 18))).With(_marksTop[i] = new CAnimation(_black));
        }
        _text = Text(640, 60, 40, "");
        _status = Text(640, 110, 22, "");
        Entities.CreateEntity("button").With(new CTransform(new Vec2(Button.MidX, Button.MidY))).With(new CAnimation(Plate()));
        Text(Button.MidX, Button.MidY + 12, 34, "2D button");
        Input.BindPointerAction(PointerEventType.Press, Pressed);
        Input.BindPointerAction(PointerEventType.Move, e => { if (_dragged is { } from) { _orbit += (float)(e.Position.X - from.X) * 0.004f; _dragged = e.Position; } });
        Input.BindPointerAction(PointerEventType.Release, _ => _dragged = null);
        Input.BindPointerAction(PointerEventType.Cancel, _ => _dragged = null);
        Step(world, 0);
    }

    private static Animation Square(int side, SKColor color, bool round = false)
    {
        var bitmap = new SKBitmap(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { Color = color, IsAntialias = true, Style = round ? SKPaintStyle.Stroke : SKPaintStyle.Fill, StrokeWidth = 6 };
        if (round) canvas.DrawCircle(side / 2f, side / 2f, side / 2f - 4, paint); else canvas.DrawRect(0, 0, side, side, paint);
        return new Animation(bitmap, 1, 1000);
    }

    // More trees and houses, to use up the frame.
    public void Add(int count)
    {
        for (int i = 0; i < count; i++)
        {
            float x = (_more.NextSingle() - 0.5f) * 200, z = (_more.NextSingle() - 0.5f) * 200;
            if (x * x + z * z < 484) continue;
            World.Place("more", _kinds[i % 23], new Vector3(x, World.GroundAt(x, z) - 0.3f, z), i * 37);
        }
    }

    private static Animation Plate()
    {
        var bitmap = new SKBitmap(new SKImageInfo((int)Button.Width, (int)Button.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { Color = new SKColor(20, 40, 70, 190), IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(0, 0, Button.Width, Button.Height), 18, 18, paint);
        return new Animation(bitmap, 1, 1000);
    }

    private void Pressed(PointerEvent e)
    {
        if (Button.Contains((float)e.Position.X, (float)e.Position.Y)) { Taps2D++; LastTap = "button"; }
        else
        {
            _dragged = e.Position;
            var place = ToPicture(e.Position);
            var along = World.Camera.Through(place, Aspect);
            var hit = World.Pick(World.Camera.At, along);
            if (hit is null && along.Y < 0) { Taps3D++; LastTap = "ground"; }
            else if (hit is null) LastTap = "sky";
            else { Taps3D++; LastTap = hit.Name; if (hit.Name.StartsWith("crate", StringComparison.Ordinal)) hit.Tint = hit.Tint == Vector3.One ? new Vector3(0.4f, 1.6f, 0.5f) : Vector3.One; }
        }
        Tapped?.Invoke($"{LastTap} at {e.Position.X:0},{e.Position.Y:0}; 2D {Taps2D}, 3D {Taps3D}");
    }

    // The 2D layer keeps its shape inside the screen, and the 3D picture fills it.
    private Vector2 ToPicture(Vec2 place)
    {
        const float Shape = 1280f / 720;
        float x = (float)place.X / 1280, y = (float)place.Y / 720;
        return Aspect > Shape ? new Vector2(0.5f + (x - 0.5f) * Shape / Aspect, y) : new Vector2(x, 0.5f + (y - 0.5f) * Aspect / Shape);
    }

    private Vec2 ToLayer(Vector2 place)
    {
        const float Shape = 1280f / 720;
        return Aspect > Shape ? new Vec2((0.5f + (place.X - 0.5f) * Aspect / Shape) * 1280, place.Y * 720) : new Vec2(place.X * 1280, (0.5f + (place.Y - 0.5f) * Shape / Aspect) * 720);
    }

    protected override void Step(World3D world, float seconds)
    {
        _time += seconds;
        Ticks++;
        float t = (float)_time;
        _orbit += seconds * 0.12f;
        _ball.At = new Vector3(5 * MathF.Sin(t * 1.7f), 3.2f + MathF.Abs(2 * MathF.Sin(t * 2.6f)), 2 * MathF.Cos(t * 1.7f));
        var at = new Vector3(15 * MathF.Sin(_orbit), 5.5f, 15 * MathF.Cos(_orbit));
        world.Camera = new Camera3D(at, new Vector3(0, 2.2f, 0), 55);
        var (right, up, ahead) = world.Camera.Axes();
        float heading = MathF.Atan2(ahead.X, -ahead.Z) * 180 / MathF.PI, pitch = MathF.Asin(ahead.Y) * 180 / MathF.PI;
        for (int i = 0; i < Bits; i++)
        {
            bool on = (Ticks >> i & 1) == 1;
            _marks3D[i].At = at + ahead * 1.2f + right * ((i - 3.5f) * 0.065f) - up * 0.36f;
            (_marks3D[i].Heading, _marks3D[i].Pitch, _marks3D[i].Tint) = (heading, pitch, on ? Vector3.One : Vector3.Zero);
            if (!Calm) _marks2D[i].Animation = _marksTop[i].Animation = on ? _white : _black;
        }
        if (Calm)
        {
            if (Ticks % 60 == 0) _text.Text = $"Second {Ticks / 60}   2D {Taps2D}   3D {Taps3D}";
            return;
        }
        for (int i = 0; i < _sprites.Count; i++) _sprites[i].Position = new Vec2(640 + 560 * Math.Sin(_time * 0.9 + i * 0.314), 190 + 60 * Math.Sin(_time * 2.1 + i * 0.6));
        if (world.Camera.Project(_ball.At, Aspect) is { } seen) _ring.Position = ToLayer(seen);
        _text.Text = $"Tick {Ticks}   2D {Taps2D}   3D {Taps3D}";
    }
}
