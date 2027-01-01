using System.Text.Json.Nodes;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using GameEngine.Core.Utils;
using SkiaSharp;
using Pointer = GameEngine.Core.Pointer;

namespace GameEngine.Editor.PlayWorker;

internal sealed class PlaySession
{
    private readonly Engine _engine;
    private readonly Scene _startScene;
    private readonly PlayLog _log;
    private readonly double _tickSeconds;
    private readonly SoundRecorder _sounds;
    private readonly HashSet<GeKeys> _held = [];
    private readonly List<double> _tickMilliseconds = [];
    private long _tick;
    private long _allocatedBytes;
    private double _drawMilliseconds;
    private string? _problem;

    // Looked up, because the engine here is the game's own and an older one has no such method.
    private readonly Action? _releaseSnapshot;

    private PlaySession(Engine engine, Scene scene, PlayLog log, SoundRecorder sounds, int tickRate)
    {
        _engine = engine;
        _startScene = scene;
        _log = log;
        _sounds = sounds;
        _tickSeconds = 1.0 / tickRate;
        _releaseSnapshot = typeof(Engine).GetMethod("ReleaseRenderSnapshot", Type.EmptyTypes)?.CreateDelegate<Action>(engine);
        _slow = new SlowScripts(engine);
        _slow.Start();
    }

    // For the answer to the first request only.
    private string? _note;
    private readonly HashSet<string> _said = [];
    private readonly SlowScripts _slow;

    public static PlaySession Start(string gameAssembly, PlayRequest request, PlayLog log)
    {
        var folder = Path.GetDirectoryName(gameAssembly)!;
        var context = AssemblyLoadContext.GetLoadContext(typeof(PlaySession).Assembly)!;
        var scene = request.Level != null
            ? new LevelPreviewScene(request.Level, request.Width ?? 1600, request.Height ?? 1600)
            : CreateScene(context.LoadFromAssemblyPath(gameAssembly), request.Scene);

        var seedNote = ApplySeed(scene, request.Seed);

        var sounds = new SoundRecorder();
        AudioBackends.Factory = () => sounds;

        var engine = new Engine(audioEnabled: true, assetSource: new GameFiles(folder));
        engine.RenderOptions.DrawBoundingBoxes = false;
        engine.SizeChanged(scene.VirtualWidth, scene.VirtualHeight);
        engine.ChangeScene(scene);
        engine.Tick(0);
        engine.NotifyFirstPresent();

        return new PlaySession(engine, scene, log, sounds, request.TickRate) { _note = seedNote };
    }

    public PlayResponse Handle(PlayRequest request)
    {
        _tickMilliseconds.Clear();
        _allocatedBytes = 0;
        var images = new List<PlayImage>();
        var notes = new JsonArray();
        if (_note != null)
            notes.Add(_note);
        _note = null;

        var left = PlayRequest.MostScreenshots;
        var lastTaken = false;
        for (var index = 0; index < request.Steps.Length; index++)
        {
            var next = index + 1 < request.Steps.Length ? request.Steps[index + 1] : null;
            Run(request.Steps[index], next);

            lastTaken = request.Steps[index].Screenshot == true && left-- > 0;
            if (lastTaken)
                images.Add(Capture(request.View));
        }

        if (left < 0)
            notes.Add($"Only the first {PlayRequest.MostScreenshots} of {PlayRequest.MostScreenshots - left} screenshots were taken, which is all one call takes. For the others, go on with play_step.");

        if (request.FinalScreenshot && !lastTaken)
            images.Add(Capture(request.View));

        var describe = new PlayDescription(_engine, CurrentScene, request.View);
        var state = describe.ToJson(_tick, _tick * _tickSeconds, _problem);
        PlayDescription.AddTimings(state, _tickMilliseconds, _allocatedBytes, images.Count > 0 ? _drawMilliseconds : null);
        PlayDescription.AddLogs(state, _log, _sounds);
        foreach (var note in describe.TooLarge().Concat(describe.NotMoving()).Concat(describe.LargerThanTheyAre()).Concat(describe.PaintedInOne(_repaints >= 3)).Where(_said.Add))
            notes.Add(note);
        if (_slow.Report() is { } slow)
        {
            state["slowScripts"] = slow;
            if (_said.Add("slow"))
                notes.Add("The game's own code takes longer than a tick should. 'slowScripts' says which part, and what to do where that is known. This is a debug build, which is slower than a released game.");
        }

        if (notes.Count > 0)
            state["notes"] = notes;

        return new PlayResponse { Id = request.Id, State = state, Images = [.. images] };
    }

    // Engine keeps its current scene private; the name is what tells an agent that a menu
    // handed over to a level, so the start scene is only the fallback.
    private Scene CurrentScene =>
        typeof(Engine).GetField("currentScene", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(_engine) as Scene
        ?? _startScene;

    private void Run(PlayStep step, PlayStep? next)
    {
        var ticks = step.Ticks ?? (step.Drag != null ? 10 : step.Tap != null ? 2 : 1);
        var hold = Keys(step);

        foreach (var key in hold.Where(_held.Add))
            _engine.Systems.Get<InputSystem>().KeyDown(key);

        var from = step.Tap ?? step.Drag?.From;
        if (from != null)
            Point(Pointer.PointerEventType.Press, from);

        for (var tick = 1; tick <= ticks; tick++)
        {
            if (step.Drag is { } drag)
            {
                var progress = (double)tick / ticks;
                Point(Pointer.PointerEventType.Move, new PlayPoint(
                    drag.From.X + (drag.To.X - drag.From.X) * progress,
                    drag.From.Y + (drag.To.Y - drag.From.Y) * progress));
            }

            Tick();
        }

        var to = step.Tap ?? step.Drag?.To;
        if (to != null)
            Point(Pointer.PointerEventType.Release, to);

        var stillHeld = next == null ? [] : Keys(next);
        foreach (var key in hold.Where(key => !stillHeld.Contains(key)))
        {
            _held.Remove(key);
            _engine.Systems.Get<InputSystem>().KeyUp(key);
        }
    }

    private static HashSet<GeKeys> Keys(PlayStep step) =>
        (step.Hold ?? []).Select(name => Enum.Parse<GeKeys>(name, ignoreCase: true)).ToHashSet();

    private void Point(Pointer.PointerEventType type, PlayPoint point) =>
        _engine.InputManager.HandlePointerEvent(type, new Pointer.PointerEvent(new Vec2(point.X, point.Y), 0, isCaptured: true));

    private void Tick()
    {
        _tick++;
        _sounds.Tick = _tick;

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        _engine.Tick(_tickSeconds);
        _tickMilliseconds.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        _allocatedBytes += GC.GetAllocatedBytesForCurrentThread() - allocated;

        // A scene change holds the simulation until the host has painted it once.
        var resolution = _engine.InputManager.VirtualResolution;
        if (resolution != _engine.InputManager.RealResolution)
            _engine.SizeChanged((int)resolution.X, (int)resolution.Y);
        _engine.NotifyFirstPresent();

        _problem ??= FindNonFiniteEntity();
        WatchForRepainting();
    }

    // A title screen is one picture as well, so only one that keeps changing counts.
    private int _repaints;
    private int? _lastPaint;

    private void WatchForRepainting()
    {
        if (_tick % 5 != 0 || _repaints >= 3)
            return;

        if (PlayDescription.WholePicture(_engine, CurrentScene) is not { } entity)
        {
            _lastPaint = null;
            return;
        }

        var hash = new HashCode();
        hash.AddBytes(entity.GetComponent<CAnimation>().Texture.GetPixelSpan());
        var paint = hash.ToHashCode();
        if (_lastPaint is { } last && last != paint)
            _repaints++;
        _lastPaint = paint;
    }

    private string? FindNonFiniteEntity()
    {
        foreach (var entity in _engine.EntityManager.GetEntities())
        {
            if (!entity.TryGetComponent<CTransform>(out var transform))
                continue;

            if (double.IsFinite(transform.Position.X + transform.Position.Y + transform.Velocity.X + transform.Velocity.Y))
                continue;

            return $"Entity '{entity.Tag}' (id {entity.Id}) has a position or velocity that is not a finite number, "
                + $"first seen on tick {_tick}.";
        }

        return null;
    }

    private PlayImage Capture(PlayView view)
    {
        var size = _engine.InputManager.VirtualResolution;
        var scale = Math.Min(1, (view.ImageSize ?? 640) / Math.Max(size.X, size.Y));
        var width = Math.Max(1, (int)Math.Round(size.X * scale));
        var height = Math.Max(1, (int)Math.Round(size.Y * scale));

        using var surface = SKSurface.Create(new SKImageInfo(width, height))
            ?? throw new PlayException($"Could not allocate a {width}x{height} screenshot.");

        surface.Canvas.Clear(SKColors.Black);
        _engine.RenderOptions.DrawBoundingBoxes = view.ShowBoxes == true;

        var started = Stopwatch.GetTimestamp();
        _engine.Systems.Get<RenderSystem>()
            .DrawEntitiesToCanvas(surface.Canvas, _engine.GetRenderSnapshot(), new SKRect(0, 0, width, height));
        _drawMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _releaseSnapshot?.Invoke();

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new PlayImage(_tick, width, height, data.ToArray());
    }

    private static Scene CreateScene(Assembly game, string? name)
    {
        var scenes = game.GetTypes().Where(type => type.IsSubclassOf(typeof(Scene)) && !type.IsAbstract).ToList();
        var startable = scenes.Where(type => type.GetConstructor(Type.EmptyTypes) != null).ToList();
        var known = startable.Count == 0 ? "none" : string.Join(", ", startable.Select(type => type.Name).Order());

        if (name == null && startable.Count == 1)
            name = startable[0].Name;

        if (name == null)
            throw new PlayException($"Name the scene to start. Scenes in this game: {known}.");

        var match = startable.FirstOrDefault(type => type.Name == name || type.FullName == name);
        if (match != null)
            return (Scene)Activator.CreateInstance(match)!;

        throw new PlayException(scenes.Any(type => type.Name == name || type.FullName == name)
            ? $"Scene '{name}' has no parameterless constructor, so it cannot be started on its own. Scenes that can: {known}."
            : $"This game has no scene called '{name}'. Scenes in this game: {known}.");
    }

    private static string? ApplySeed(Scene scene, int? seed)
    {
        if (seed == null)
            return null;

        var property = scene.GetType().GetProperty("Seed", BindingFlags.Instance | BindingFlags.Public);
        if (property is not { CanWrite: true } || property.PropertyType != typeof(int))
            return $"{scene.GetType().Name} takes no seed, so it was played without one, and chance may turn out differently next time. "
                + "To change that, give it 'public int Seed { get; set; }' and build its Random from that.";

        property.SetValue(scene, seed.Value);
        return null;
    }
}

internal sealed class LevelPreviewScene(string levelPath, int width, int height) : Scene
{
    public override int VirtualWidth => width;

    public override int VirtualHeight => height;

    public override void Initialize(
        EntityManager entityManager, InputManager inputManager, AudioSystem? audioPlayer, Action<Scene?> resetScene) =>
        LevelManager.LoadLevelIntoScene(levelPath, entityManager, inputManager, audioPlayer,
            new Assets(AssetManifest.DefaultFileName, AssetSource));
}

internal sealed class SoundRecorder : SilentAudioBackend
{
    private const int MaxSounds = 100;

    private readonly List<string> _played = [];
    private int _notListed;

    public long Tick { get; set; }

    public override string Name => "recording";

    public override bool TryPlay(int voice, string soundName, string path, SoundType soundType, float volume, int priority)
    {
        if (_played.Count < MaxSounds)
            _played.Add($"{soundName} at tick {Tick}");
        else
            _notListed++;
        return true;
    }

    public string[] Take()
    {
        if (_notListed > 0)
            _played.Add($"and {_notListed} more");
        var taken = _played.ToArray();
        _played.Clear();
        _notListed = 0;
        return taken;
    }
}
