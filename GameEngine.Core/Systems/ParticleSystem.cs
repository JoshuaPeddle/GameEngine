using SkiaSharp;

namespace GameEngine.Core.Systems;

public sealed class ParticleSystem : ISystem, IFrameActivitySource, IDisposable
{
    private readonly List<ParticleEmitter> _emitters = [];
    private ParticleStore? _store;
    private bool _disposed;

    public ParticleSystem(int capacity = 10000)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        Capacity = capacity;
    }

    public FrameActivity FrameActivity => (_store?.Count ?? 0) > 0 || _emitters.Exists(emitter => emitter.Enabled && emitter.Rate > 0)
        ? FrameActivity.Active : FrameActivity.Idle;

    public int Capacity { get; }
    public ParticleStore Store => _store ??= CreateStore();

    private ParticleStore CreateStore()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new ParticleStore(Capacity);
    }

    public ParticleEmitter CreateEmitter(ParticleOptions options, int seed = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(options);
        var emitter = new ParticleEmitter(Store, options, seed);
        _emitters.Add(emitter);
        return emitter;
    }

    public void Emit(ParticleOptions options, in ParticleSpawn particle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        particle.Validate();
        Store.Spawn(options, particle);
    }

    /// <summary>
    /// Throws a handful of sparks from a place: systems.Get&lt;ParticleSystem&gt;().Burst(at, 12, SKColors.Gold).
    /// </summary>
    /// <param name="position">Where they start.</param>
    /// <param name="count">How many.</param>
    /// <param name="color">Their color, which fades.</param>
    /// <param name="speed">How fast the quickest fly, in virtual pixels a second.</param>
    /// <param name="seconds">How long they last.</param>
    /// <param name="size">How large they start, in virtual pixels.</param>
    /// <param name="gravity">How hard they fall. Below 0 they rise, like smoke.</param>
    /// <param name="layer">Their layer. They are usually over everything.</param>
    /// <param name="isGlowing">Adds their color to what is behind them instead of covering it.</param>
    public void Burst(Vec2 position, int count, SKColor color, float speed = 80, float seconds = .5f, float size = 2,
        float gravity = 0, int layer = 100, bool isGlowing = false)
    {
        if (count <= 0 || seconds <= 0) return;
        var options = Simple(color, speed, seconds, size, gravity, layer, isGlowing);
        for (int i = 0; i < count; i++)
        {
            double angle = _random.NextDouble() * Math.Tau, pace = speed * (.3 + .7 * _random.NextDouble());
            Emit(options, new ParticleSpawn(position, new Vec2(Math.Cos(angle) * pace, Math.Sin(angle) * pace), seconds * (float)(.5 + .5 * _random.NextDouble())));
        }
    }

    /// <summary>
    /// Keeps sending sparks from a place, as embers from a fire do. Move the emitter with its Position, and stop it by
    /// setting its Rate to 0.
    /// </summary>
    public ParticleEmitter Stream(Vec2 position, double perSecond, SKColor color, float speed = 20, float seconds = 1, float size = 2,
        float gravity = -20, int layer = 100, bool isGlowing = false, float radius = 4)
    {
        var emitter = CreateEmitter(Simple(color, speed, seconds, size, gravity, layer, isGlowing) with { Shape = ParticleShape.Radius, Radius = radius }, _random.Next());
        emitter.Position = position;
        emitter.Rate = perSecond;
        return emitter;
    }

    private readonly Random _random = new(1);
    private readonly Dictionary<(SKColor, float, float, float, float, int, bool), ParticleOptions> _simple = [];

    // Particles with the same options are drawn in one go, so the same call has to give the same ones.
    private ParticleOptions Simple(SKColor color, float speed, float seconds, float size, float gravity, int layer, bool isGlowing)
    {
        var key = (color, speed, seconds, size, gravity, layer, isGlowing);
        if (_simple.TryGetValue(key, out var known)) return known;
        if (!float.IsFinite(speed) || speed < 0) throw new ArgumentOutOfRangeException(nameof(speed), speed, "Sparks need a speed of 0 or more.");
        if (!float.IsFinite(seconds) || seconds <= 0) throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "Sparks need to last longer than 0 seconds.");
        if (!float.IsFinite(size) || size < 0) throw new ArgumentOutOfRangeException(nameof(size), size, "Sparks need a size of 0 or more.");
        if (!float.IsFinite(gravity)) throw new ArgumentOutOfRangeException(nameof(gravity), gravity, "Gravity has to be a number.");
        if (_simple.Count >= 256) _simple.Clear();
        return _simple[key] = new ParticleOptions
        {
            Texture = Dot.Value, Region = new SKRect(0, 0, 4, 4), Blend = isGlowing ? SpriteBlend.Additive : default, Layer = layer,
            MaxSpeed = speed, Life = seconds, Gravity = new Vec2(0, gravity), StartColor = color, EndColor = color.WithAlpha(0),
            StartScale = size / 4, EndScale = size / 8
        };
    }

    private static readonly Lazy<SKImage> Dot = new(() =>
    {
        var bitmap = new SKBitmap(4, 4);
        bitmap.Erase(SKColors.White);
        bitmap.SetImmutable();
        return SKImage.FromBitmap(bitmap);
    });

    public void RemoveEmitter(ParticleEmitter emitter) => _emitters.Remove(emitter);

    public void Update(EntityManager entityManager, double deltaSeconds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        _store?.Update(deltaSeconds);
        foreach (var emitter in _emitters) emitter.Update(deltaSeconds);
    }

    internal void CopyTo(RenderSnapshot snapshot) => _store?.CopyTo(snapshot);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _emitters.Clear();
        _store?.Dispose();
    }
}
