using System.Numerics;

namespace Graphics3DSpike;

public static class Drive
{
    public const float Speed = 17;

    private static Vector3 Road(float z, float side = 0) => new(Renderer.RoadX(z) + side, 5 + 1.6f * MathF.Sin(z / 190), z);

    private static float Heading(float z) => MathF.Atan2(Renderer.RoadX(z - 0.5f) - Renderer.RoadX(z + 0.5f), -1);

    public static void PlaceCars(Renderer renderer, float time)
    {
        float lead = 40 - time * Speed;
        Vector4 Car(float z, float side, bool oncoming) => new(Road(z, side), Heading(z) + (oncoming ? MathF.PI : 0));
        renderer.Cars[0] = Car(lead, 1.7f, false);
        renderer.Cars[1] = Car(lead - 38, 1.7f, false);
        renderer.Cars[2] = Car(-420 + time * Speed, -1.7f, true);
        renderer.Cars[3] = Car(lead + 75, 1.7f, false);
    }

    public static Camera Hero(Double3 origin, Renderer renderer) => At(origin, renderer, new Vector3(3.6f, 1.25f, -5.2f), new Vector3(-1.4f, 0.75f, 3), 50);

    public static Camera Orbit(Double3 origin, Renderer renderer, float progress)
    {
        float ease = progress * progress * (3 - 2 * progress);
        float angle = float.Lerp(0.15f, 2.35f, ease), radius = float.Lerp(5.2f, 8.2f, ease), height = float.Lerp(0.85f, 2.6f, ease);
        return At(origin, renderer, new Vector3(MathF.Cos(angle) * radius, height, MathF.Sin(angle) * radius), new Vector3(0, 0.6f, 0), 48);
    }

    public static Camera Chase(Double3 origin, Renderer renderer) => At(origin, renderer, new Vector3(1.1f, 2.1f, 8.2f), new Vector3(-1.2f, 0.9f, -8), 55);

    public static Camera Aerial(Double3 origin, Renderer renderer) => At(origin, renderer, new Vector3(95, 62, 150), new Vector3(-160, 0, -260), 50);

    private static Camera At(Double3 origin, Renderer renderer, Vector3 offset, Vector3 target, float degrees)
    {
        var car = renderer.Cars[0];
        var turn = Matrix4x4.CreateRotationY(car.W + MathF.PI);
        var centre = new Vector3(car.X, car.Y, car.Z);
        var eye = centre + Vector3.Transform(offset, turn);
        eye.Y = MathF.Max(eye.Y, MathF.Max(renderer.HeightAt(eye.X, eye.Z), 0) + 0.45f);
        var look = centre + Vector3.Transform(target, turn);
        return new Camera(origin + new Double3(eye.X, eye.Y, eye.Z), look - eye, degrees * MathF.PI / 180);
    }
}
