using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.Loader;
using GameEngine.Core;
using GameEngine.Core.Systems;
using SkiaSharp;
using Pointer = GameEngine.Core.Pointer;

namespace GameEngine.Editor.Graph.Worker;

internal sealed class PlaySession
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly Engine engine;
    private readonly Scene start;
    private readonly PlayWatch[] watch;
    private readonly int[] counts;
    private readonly StateDigest digest;
    // Looked up, because the engine here is the game's own and an older one has no such methods.
    private readonly Action? releaseSnapshot;
    private readonly Func<GeKeys, bool>? isMapped;
    private MemoryMappedFile? file;
    private MemoryMappedViewAccessor? shared;
    private string? mapped;

    private PlaySession(Engine engine, Scene start, Assembly game, PlayWatch[] watch)
    {
        this.engine = engine;
        this.start = start;
        this.watch = watch;
        counts = game.GetType(SharedLayout.Probe)?.GetField("Counts")?.GetValue(null) as int[] ?? [];
        digest = new StateDigest(game);
        releaseSnapshot = typeof(Engine).GetMethod("ReleaseRenderSnapshot", Type.EmptyTypes)?.CreateDelegate<Action>(engine);
        isMapped = typeof(InputManager).GetMethod("IsMapped", [typeof(GeKeys)])?.CreateDelegate<Func<GeKeys, bool>>(engine.InputManager);
    }

    public static PlaySession Start(string gameAssembly, PlayRequest request)
    {
        var game = AssemblyLoadContext.GetLoadContext(typeof(PlaySession).Assembly)!.LoadFromAssemblyPath(gameAssembly);
        var type = game.GetType(request.Scene ?? "") ?? throw new InvalidOperationException($"This game has no scene called '{request.Scene}'.");
        if (type.GetConstructor(Type.EmptyTypes) == null) throw new InvalidOperationException($"{type.Name} needs something passed to its constructor, so it cannot be played on its own.");
        var scene = (Scene)Activator.CreateInstance(type)!;

        var engine = new Engine(audioEnabled: false, assetSource: new FileAssetSource(Path.GetDirectoryName(gameAssembly)));
        engine.RenderOptions.DrawFps = false;
        engine.SizeChanged(Math.Max(1, request.Width), Math.Max(1, request.Height));
        engine.ChangeScene(scene);
        engine.Tick(0);
        engine.NotifyFirstPresent();
        return new PlaySession(engine, scene, game, request.Watch);
    }

    // The engine keeps its current scene private; a menu may have handed over to a level.
    private Scene Current => typeof(Engine).GetField("currentScene", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(engine) as Scene ?? start;

    public PlayResponse Handle(PlayRequest request)
    {
        if (request is { Width: > 0, Height: > 0 }) engine.SizeChanged(request.Width, request.Height);
        var input = engine.Systems.TryGet<InputSystem>();
        if (request.ReleaseAllKeys) engine.InputManager.ReleaseAllKeys();
        foreach (var key in request.KeysDown) if (Enum.TryParse<GeKeys>(key, out var down)) input?.KeyDown(down);
        foreach (var key in request.KeysUp) if (Enum.TryParse<GeKeys>(key, out var up)) input?.KeyUp(up);
        foreach (var at in request.Pointer)
        {
            var point = new Pointer.PointerEvent(new Vec2(at.X, at.Y));
            if (at.Type == "press") input?.PointerPressed(point);
            else if (at.Type == "move") input?.PointerMoved(point);
            else if (at.Type == "release") input?.PointerReleased(point);
        }

        var digests = new List<string>();
        foreach (double seconds in request.Ticks)
        {
            engine.Tick(seconds);
            // A scene change holds the game until its first picture has been shown.
            engine.NotifyFirstPresent();
            if (request.Digest) digests.Add(digest.Hash(engine, Current));
        }
        if (request.Shared != null) Share(request);

        var playing = Current;
        return new PlayResponse
        {
            Id = request.Id, Fault = engine.Fault?.ToString(), Scene = playing.GetType().FullName, Watched = watch.Select(w => Read(playing, w)).ToArray(),
            MappedKeys = isMapped == null ? null : [.. Enum.GetValues<GeKeys>().Where(isMapped).Select(key => key.ToString())],
            Digests = [.. digests], Description = request.Operation == PlayRequest.Describe ? digest.Describe(engine, playing) : null
        };
    }

    private unsafe void Share(PlayRequest request)
    {
        long size = SharedLayout.Size(counts.Length, request.Width, request.Height);
        if (mapped != request.Shared)
        {
            shared?.Dispose();
            file?.Dispose();
            file = MemoryMappedFile.CreateFromFile(request.Shared!, FileMode.Open, null, size);
            shared = file.CreateViewAccessor(0, size);
            mapped = request.Shared;
        }
        shared!.WriteArray(SharedLayout.Header, counts, 0, counts.Length);
        if (!request.Picture || engine.Systems.TryGet<RenderSystem>() is not { } renderer) return;
        byte* start = null;
        shared.SafeMemoryMappedViewHandle.AcquirePointer(ref start);
        try
        {
            var info = new SKImageInfo(request.Width, request.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, (nint)(start + SharedLayout.Picture(counts.Length)), info.RowBytes);
            surface.Canvas.Clear(SKColors.Black);
            // The engine clears to white, also beside the game where its shape and the preview's differ.
            var options = engine.RenderOptions;
            if (options.ScalingStrategy == ScalingStrategy.Letterbox)
            {
                float scale = Math.Min((float)request.Width / options.VirtualWidth, (float)request.Height / options.VirtualHeight);
                float width = options.VirtualWidth * scale, height = options.VirtualHeight * scale;
                surface.Canvas.ClipRect(SKRect.Create((request.Width - width) / 2, (request.Height - height) / 2, width, height));
            }
            renderer.DrawEntitiesToCanvas(surface.Canvas, engine.GetRenderSnapshot(), SKRect.Create(request.Width, request.Height));
            surface.Canvas.Flush();
            releaseSnapshot?.Invoke();
        }
        finally { shared.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    private static long? Read(Scene scene, PlayWatch watch)
    {
        if (Holder(scene, watch.Holder) is not { } holder) return null;
        for (var type = holder.GetType(); type != null; type = type.BaseType)
        {
            object? value = type.GetField(watch.Member, Any) is { } field ? field.GetValue(holder)
                : type.GetProperty(watch.Member, Any) is { CanRead: true } property ? property.GetValue(holder) : null;
            if (value != null) return Convert.ToInt64(value);
        }
        return null;
    }

    private static object? Holder(Scene scene, string typeName)
    {
        for (var type = scene.GetType(); type != null; type = type.BaseType)
        {
            if (type.FullName == typeName) return scene;
            foreach (var field in type.GetFields(Any | BindingFlags.DeclaredOnly))
                if (field.FieldType.FullName == typeName) return field.GetValue(scene);
        }
        return null;
    }

    // The owner gives this process folders of its own, but a system can decide some of them
    // without asking the environment. What the game would really get is checked, not assumed.
    public static bool FilesAreApart()
    {
        if (Environment.GetEnvironmentVariable("SCENE_LOGIC_RUN") is not { Length: > 0 } run) return false;
        Environment.SpecialFolder[] asked = [Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.MyDocuments];
        string root = Path.GetFullPath(run) + Path.DirectorySeparatorChar;
        return asked.Select(Environment.GetFolderPath).Append(Path.GetTempPath()).All(f => f.Length == 0 || Path.GetFullPath(f).StartsWith(root, StringComparison.OrdinalIgnoreCase));
    }
}
