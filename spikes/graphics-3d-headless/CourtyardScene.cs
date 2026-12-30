using System.Numerics;
using GameEngine.Core;
using GameEngine.Core.Components;

namespace Headless3D;

public sealed class CourtyardScene : Scene3D
{
    private static readonly string[] Map = ["#########", "#k..#..k#", "#.#.#.#.#", "#.#...#.#", "#.###.#.#", "#...#...#", "#.#.#.#k#", "#.#@..#.#", "#########"];
    private readonly List<Thing> keys = [];
    private Lamp lamp = null!;
    private CText score = null!;
    private Vector3 player;
    private float heading;

    public override int VirtualWidth => 960;
    public override int VirtualHeight => 540;

    protected override void Build(World3D world)
    {
        world.Sky = Sky.Night;
        world.Sun = null;
        world.Fog = new Fog(3, 16);
        world.Ground(40, "#6d6a62");
        Model wall = Load("wall"), key = Load("key");
        world.PlaceRows(Map, cell: 2, (symbol, at) =>
        {
            if (symbol == '#') world.Place("wall", wall, at, solid: true);
            if (symbol == 'k') keys.Add(world.Place("key", key, at + new Vector3(0, 1.1f, 0), floats: true));
            if (symbol == '@') player = at;
        });
        world.Lamps.Add(lamp = new Lamp(player, 9, "#ffd9a0", 1.6f));
        Entities.CreateEntity("hud").With(new CTransform(new Vec2(110, 40))).With(score = new CText("", 30) { Color = SkiaSharp.SKColors.White });
        Input.MapKeys("ahead", GeKeys.W, GeKeys.Up);
        Input.MapKeys("left", GeKeys.A, GeKeys.Left);
        Input.MapKeys("right", GeKeys.D, GeKeys.Right);
    }

    protected override void Step(World3D world, float seconds)
    {
        heading += ((Input.IsActionActive("right") ? 1 : 0) - (Input.IsActionActive("left") ? 1 : 0)) * 120 * seconds;
        var ahead = Vector3.TransformNormal(-Vector3.UnitZ, Model.Turned(heading));
        if (Input.IsActionActive("ahead")) player = world.Walk(player, ahead * 3 * seconds, radius: 0.4f);
        foreach (var key in keys) key.Heading += 90 * seconds;
        foreach (var key in keys.Where(k => Vector3.Distance(k.At, player) < 1.4f).ToArray()) { keys.Remove(key); world.Things.Remove(key); }
        score.Text = $"Keys left {keys.Count}";
        var eye = player + new Vector3(0, 1.6f, 0);
        lamp.At = eye;
        world.Camera = new Camera3D(eye, eye + ahead, View: 70);
    }
}
