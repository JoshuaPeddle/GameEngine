using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;
using GameEngine.Core;
using GameEngine.Core.Utils;
using GameEngine.Editor.ImageGen;
using GameEngine.Editor.Operations.Art;
using GameEngine.Editor.Operations.Catalog;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using SkiaSharp;

namespace GameEngine.Editor.Operations.Surface;

public sealed record ImagePrompt
{
    [Description("What to draw. Say it is a single game sprite on a plain background for a character or an object.")]
    public required string Prompt { get; init; }

    [Description("What to avoid.")]
    public string? Avoid { get; init; }

    [Description("Side of the square image, a multiple of 64 from 256 to 1024. Defaults to 512.")]
    public int? Size { get; init; }

    [Description("Cut the subject out of its background. Defaults to true.")]
    public bool? RemoveBackground { get; init; }

    [Description("Checkpoint file name in ComfyUI. Defaults to Stable Diffusion 1.5.")]
    public string? Checkpoint { get; init; }

    [Description("Repeat a number to get the same picture again.")]
    public long? Seed { get; init; }
}

internal sealed partial class AssetOperations(EditorSession session)
{
    private const int MaxFileBytes = 20 * 1024 * 1024;
    private const int MaxInlineBytes = 5 * 1024 * 1024;
    private const int MaxImageSide = 8192;
    private const int MaxImagePixels = 4096 * 4096;

    [Operation("assets_list", "List the game's pictures and sounds", ReadOnly = true, Idempotent = true)]
    [Description("Lists every animation with its size and frames, every sound, which levels use them, files that nothing names, and problems such as a missing file.")]
    public OperationResult List()
    {
        var project = session.Require();
        project.Refresh();
        var manifest = ContentCheck.ReadManifest(project) ?? new AssetManifest();
        var levels = project.Game.Levels().ToDictionary(level => level, level => File.ReadAllText(Path.Combine(project.Files.Root, level)));

        string[] UsedIn(string name) => [.. levels.Where(level => level.Value.Contains($"\"{name}\"")).Select(level => Path.GetFileName(level.Key))];

        var animations = manifest.Animations.Select(animation =>
        {
            var file = manifest.Textures.FirstOrDefault(texture => texture.Name == animation.Texture)?.Path;
            using var codec = file == null ? null : Open(project, file);
            return new
            {
                name = animation.Name,
                file = file == null ? null : InProject(project, file),
                frameSize = codec == null ? null : $"{codec.Info.Width / animation.Frames}x{codec.Info.Height}",
                animation.Frames,
                frameDelayMs = animation.Frames > 1 ? animation.FrameDelayMs : (float?)null,
                levels = UsedIn(animation.Name)
            };
        }).ToArray();

        var named = manifest.Textures.Select(texture => texture.Path).Concat(manifest.Sounds.Select(sound => sound.Path)).ToHashSet();
        var unnamed = Directory.Exists(project.Game.AssetsFolder)
            ? project.Files.Files(project.Game.AssetsFolder)
                .Select(file => Path.GetRelativePath(project.Game.AssetsFolder, file).Replace('\\', '/')).Where(file => !named.Contains(file)).ToArray()
            : [];

        return OperationResult.Of($"{animations.Length} animations and {manifest.Sounds.Count} sounds.", new
        {
            animations,
            sounds = manifest.Sounds.Select(sound => new { sound.Name, file = InProject(project, sound.Path) }),
            filesNothingNames = unnamed.Length > 0 ? unnamed : null,
            withoutCredit = AssetSources.WithoutCredit(project, Names(manifest)) is { Count: > 0 } unsourced ? unsourced : null,
            problems = ContentCheck.Run(project)
        });
    }

    [Operation("asset_add", "Add or replace a picture or sound", OpenWorld = true,
        Example = """{"name":"Coin","shapes":{"width":32,"height":32,"frames":[[{"kind":"circle","cx":16,"cy":16,"r":14,"fill":"#ffcc00","stroke":"#805000"}]]}} or {"name":"Pickup","tones":[{"wave":"square","frequency":660,"seconds":0.07},{"wave":"square","frequency":990,"seconds":0.12}]} or {"name":"Hero","pixels":{"palette":{"#":"#1d2b53"},"frames":[[".##.","####"]]}}""")]
    [Description("Adds a picture or a sound to the game and names it in assets.json. Give exactly one source: a file, inline base64, pixels (pixel art as text), shapes (vector drawing), tones (a sound effect) or generate (an image from ComfyUI, when the user runs it). A picture becomes an animation called 'name', ready for CAnimation and GetAnimation(name); pictures are shown back. Undoable.")]
    public Task<OperationResult> Add(
        [Description("Name the game uses: letters, digits and underscores, like Player or CoinPickup.")] string name,
        [Description("Path in the project, or a full path inside the projects folder or a folder the server was started with --import-from. PNG, JPEG, WAV, OGG or MP3.")] string? file = null,
        [Description("The file itself as base64, up to 5 MB.")] string? base64 = null,
        [Description("Pixel art: a palette, and rows of characters for each frame.")] PixelArt? pixels = null,
        [Description("A vector drawing: a size, and a list of shapes for each frame.")] ShapeArt? shapes = null,
        [Also("sound", "notes")] [Description("Tones played one after another. A pickup: square 660 for 0.07 s, then square 990 for 0.12 s.")] Tone[]? tones = null,
        ImagePrompt? generate = null,
        [Description("For an imported picture that is a strip: how many frames it holds, left to right.")] int? frames = null,
        [Description("Milliseconds each frame shows. Defaults to 120.")] int? frameDelayMs = null,
        [Description("Replace the picture or sound that already has this name.")] bool? replace = null,
        [Description("For a file someone else made: who, where it is from and its licence, like 'Kenney, kenney.nl, CC0'. Kept in asset-sources.json.")] string? credit = null,
        [Description("Seconds to wait for a generated image before answering that the job is still running, 0 to 300. Defaults to 45.")] int? waitSeconds = null,
        CancellationToken cancellation = default)
    {
        var project = session.Require();
        project.Refresh();
        if (!AssetName().IsMatch(name))
            throw new OperationException($"name '{name}' is not allowed. Use letters, digits and underscores, starting with a letter.");

        var sources = new object?[] { file, base64, pixels, shapes, tones, generate }.Count(source => source != null);
        if (sources != 1)
            throw new OperationException($"Give exactly one of file, base64, pixels, shapes, tones or generate; {sources} were given.");
        if (frameDelayMs is < 1 or > 10_000)
            throw new OperationException("frameDelayMs must be from 1 to 10000.");

        if (generate != null)
        {
            return session.Jobs.RunAsync("Generating the image", project.State.Jobs, waitSeconds, async (progress, stop) =>
            {
                progress.Latest = "Waiting for ComfyUI.";
                // Chosen here and not by the generator, so that it can be written down.
                var wanted = generate with { Seed = generate.Seed ?? Random.Shared.NextInt64(1, uint.MaxValue) };
                return await AddImageAsync(project, name, await GenerateAsync(wanted, stop), 1, frameDelayMs, replace == true,
                    new AssetSource("generated", "ComfyUI", credit, wanted.Prompt, wanted.Avoid, wanted.Checkpoint ?? new ImageGenerationRequest().CheckpointName, wanted.Seed), stop);
            }, cancellation);
        }

        if (tones != null)
            return AddSoundAsync(project, name, ToneMaker.ToWav(tones), replace == true, new AssetSource("made from tones", Credit: credit), cancellation);

        var notes = new List<string>();
        if ((pixels?.Draw() ?? shapes?.Draw(notes)) is { } drawn)
        {
            if (pixels?.Repaired is { } repaired)
                notes.Add(repaired);
            using var image = drawn.Image;
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return AddImageAsync(project, name, data.ToArray(), drawn.Frames, frameDelayMs, replace == true,
                new AssetSource(pixels != null ? "drawn from pixels" : "drawn from shapes", Credit: credit), cancellation, notes);
        }

        var content = file != null ? ReadImport(project, file) : Decode(base64!);
        var source = new AssetSource(AssetSources.Imported, file == null ? null : Path.GetFileName(file), credit);
        return SoundFile.KindOf(content) != null
            ? AddSoundAsync(project, name, content, replace == true, source, cancellation)
            : AddImageAsync(project, name, content, frames ?? 1, frameDelayMs, replace == true, source, cancellation);
    }

    private static async Task<OperationResult> AddImageAsync(
        OpenProject project, string name, byte[] content, int frames, int? frameDelayMs, bool replace, AssetSource source, CancellationToken cancellation,
        IReadOnlyList<string>? notes = null)
    {
        var (type, size) = CheckImage(content);
        if (frames < 1 || size.Width % frames != 0)
            throw new OperationException($"The image is {size.Width} pixels wide, which does not divide into {frames} equal frames.");

        var (animation, path) = (name, string.Empty);
        var changed = await project.Journal.CommitAsync($"add picture {name}", () =>
        {
            var manifest = ReadManifest(project);
            var existing = manifest.Animations.FirstOrDefault(entry => Same(entry.Name, name));
            animation = existing?.Name ?? name;

            // A texture that another animation shows as well is not this one's to change.
            bool Shared(string texture) => manifest.Animations.Any(entry => entry != existing && Same(entry.Texture, texture));
            var texture = existing?.Texture ?? "Tex" + animation;
            for (var number = 2; Shared(texture); number++)
                texture = $"Tex{animation}{number}";

            var picture = manifest.Textures.FirstOrDefault(entry => Same(entry.Name, texture));
            CheckFree(existing?.Name ?? picture?.Name, name, replace);

            path = Place(project, manifest, picture?.Path, $"images/{animation}", type, replace);
            Put(manifest.Textures, new TextureEntry(picture?.Name ?? texture, path), entry => entry == picture);
            Put(manifest.Animations, new AnimationEntry(animation, picture?.Name ?? texture, frames, frames > 1 ? frameDelayMs ?? 120 : 0), entry => entry == existing);
            return Changes(project, manifest, path, content, picture?.Path, animation, source);
        }, cancellation);

        return OperationResult.Of($"Added {animation}, {frames} {(frames == 1 ? "frame" : "frames")} of {size.Width / frames}x{size.Height}.{Unsourced(source)}{string.Concat((notes ?? []).Take(5).Select(note => " " + note))}", new
        {
            animation, file = InProject(project, path), frameWidth = size.Width / frames, frameHeight = size.Height, frames, looks = PictureInWords.Of(content), changed
        }, content.Length <= 1024 * 1024 ? [new OperationImage(animation, content, type == ".png" ? "image/png" : "image/jpeg")] : []);
    }

    private static async Task<OperationResult> AddSoundAsync(
        OpenProject project, string name, byte[] content, bool replace, AssetSource source, CancellationToken cancellation)
    {
        var type = SoundFile.Check(content);
        var (sound, path) = (name, string.Empty);
        var changed = await project.Journal.CommitAsync($"add sound {name}", () =>
        {
            var manifest = ReadManifest(project);
            var existing = manifest.Sounds.FirstOrDefault(entry => Same(entry.Name, name));
            CheckFree(existing?.Name, name, replace);
            sound = existing?.Name ?? name;
            path = Place(project, manifest, existing?.Path, $"sounds/{sound}", type, replace);
            Put(manifest.Sounds, new SoundEntry(sound, path), entry => entry == existing);
            return Changes(project, manifest, path, content, existing?.Path, sound, source);
        }, cancellation);

        return OperationResult.Of($"Added sound {sound}, {content.Length / 1024.0:0} KB.{Unsourced(source)}", new { sound, file = InProject(project, path), changed });
    }

    // As the other operations take it, so that it can be passed on.
    private static string InProject(OpenProject project, string path) => project.Files.Relative(Path.Combine(project.Game.AssetsFolder, path));

    private static string Unsourced(AssetSource source) => source.Origin == AssetSources.Imported && source.Credit == null
        ? " If someone else made it, add it again with replace and a credit that names them and the licence."
        : string.Empty;

    // Opened in full: a picture that was cut off has a perfectly good beginning.
    private static (string Type, SKImageInfo Size) CheckImage(byte[] content)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(content));
        var type = codec?.EncodedFormat switch
        {
            SKEncodedImageFormat.Png => ".png",
            SKEncodedImageFormat.Jpeg => ".jpg",
            _ => throw new OperationException("That is not a PNG or JPEG image, or a WAV, OGG or MP3 sound.")
        };

        var size = codec!.Info;
        if (size.Width > MaxImageSide || size.Height > MaxImageSide || (long)size.Width * size.Height > MaxImagePixels)
            throw new OperationException(
                $"The image is {size.Width}x{size.Height}. The most is {MaxImageSide} on a side and {MaxImagePixels / 1_000_000} million pixels in all, which a phone still holds in memory.");

        using var picture = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var decoded = codec.GetPixels(picture.Info, picture.GetPixels());
        return decoded == SKCodecResult.Success ? (type, size)
            : throw new OperationException(decoded == SKCodecResult.IncompleteInput ? "The image is cut off." : $"The image is damaged ({decoded}).");
    }

    // Names and paths that differ only in case are the same name everywhere, whatever this
    // machine thinks, so that a project behaves the same on every other one.
    private static bool Same(string one, string other) => one.Equals(other, StringComparison.OrdinalIgnoreCase);

    // Where a file goes: over the one it replaces when it can, and never over someone else's.
    private static string Place(OpenProject project, AssetManifest manifest, string? replaced, string wanted, string type, bool replace)
    {
        var named = manifest.Textures.Select(texture => texture.Path).Concat(manifest.Sounds.Select(sound => sound.Path)).ToList();
        if (replaced != null && Same(Path.GetExtension(replaced), type) && named.Count(path => Same(path, replaced)) == 1)
            return replaced;

        var path = wanted + type;
        var relative = project.Game.RelativeFolder + "assets/" + path;
        if (named.FirstOrDefault(other => Same(other, path)) is { } taken)
            throw new OperationException($"assets/{taken} belongs to another picture or sound. Choose another name.");

        var there = project.Files.SpelledOtherwise(relative) ?? (File.Exists(project.Files.ResolveForReading(relative)) ? relative : null);
        if (there != null && !replace)
            throw new OperationException($"{there} already exists, though nothing names it. Set replace to true to overwrite it, or choose another name.");

        return there == null ? path : there[(project.Game.RelativeFolder.Length + "assets/".Length)..];
    }

    private static List<FileChange> Changes(
        OpenProject project, AssetManifest manifest, string path, byte[] content, string? replaced, string name, AssetSource source)
    {
        var assets = project.Game.RelativeFolder + "assets/";
        List<FileChange> changes =
        [
            new(assets + path, content),
            new(project.Files.Relative(project.Game.Manifest), Encoding.UTF8.GetBytes(manifest.ToJson())),
            new(AssetSources.PathIn(project), AssetSources.With(AssetSources.Read(project), name, source))
        ];

        var stillNamed = manifest.Textures.Select(texture => texture.Path).Concat(manifest.Sounds.Select(sound => sound.Path));
        if (replaced != null && !stillNamed.Any(other => Same(other, replaced)) && File.Exists(project.Files.ResolveForReading(assets + replaced)))
            changes.Add(new FileChange(assets + replaced, null));
        return changes;
    }

    private static SKCodec? Open(OpenProject project, string file)
    {
        var full = project.Files.ResolveForReading($"{project.Game.RelativeFolder}assets/{file}");
        return File.Exists(full) ? SKCodec.Create(full) : null;
    }

    private static IEnumerable<string> Names(AssetManifest manifest) =>
        manifest.Animations.Select(animation => animation.Name).Concat(manifest.Sounds.Select(sound => sound.Name));

    private static AssetManifest ReadManifest(OpenProject project) =>
        ContentCheck.ReadManifest(project) ?? throw new OperationException(
            $"This project has no {AssetManifest.DefaultFileName}. Its older assets.txt is still read by the engine but not edited here.");

    private static void CheckFree(string? taken, string name, bool replace)
    {
        if (taken != null && !replace)
            throw new OperationException(
                $"'{taken}' already exists{(taken == name ? string.Empty : ", and names that differ only in case count as the same")}. Set replace to true to replace it, or choose another name.");
    }

    private static void Put<T>(List<T> entries, T entry, Predicate<T> same)
    {
        var index = entries.FindIndex(same);
        if (index < 0)
            entries.Add(entry);
        else
            entries[index] = entry;
    }

    private byte[] ReadImport(OpenProject project, string file)
    {
        var full = Path.IsPathRooted(file) ? FindOutside(file) : FileOperations.Existing(project, file);
        if (new FileInfo(full).Length > MaxFileBytes)
            throw new OperationException($"{file} is larger than {MaxFileBytes / 1024 / 1024} MB.");

        return File.ReadAllBytes(full);
    }

    private string FindOutside(string file)
    {
        var real = ConfinedFolder.RealPath(file);
        var allowed = session.Options.ImportFolders.Where(Directory.Exists).Select(folder => new ConfinedFolder(folder)).Prepend(session.Projects);
        if (ConfinedFolder.IsSecret(Path.GetFileName(real)) || !allowed.Any(folder => folder.Contains(real)))
            throw new OperationException(
                $"'{file}' is outside the folders this server may read. Copy it into the projects folder, or start the server with --import-from and its folder.");

        return File.Exists(real) ? real : throw new OperationException($"'{file}' does not exist.");
    }

    private static byte[] Decode(string base64)
    {
        if (base64.Length > MaxInlineBytes * 4L / 3 + 4)
            throw new OperationException($"base64 holds more than {MaxInlineBytes / 1024 / 1024} MB. Use a file instead.");

        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw new OperationException("base64 is not valid base64. Give only the data, without a 'data:' prefix.");
        }
    }

    private static async Task<byte[]> GenerateAsync(ImagePrompt wanted, CancellationToken cancellation)
    {
        var size = wanted.Size ?? 512;
        if (size is < 256 or > 1024 || size % 64 != 0)
            throw new OperationException($"generate.size must be a multiple of 64 from 256 to 1024, but was {size}.");

        var client = new ComfyUiClient();
        if (await client.FindProblemAsync(cancellation) is { } problem)
            throw new OperationException(
                $"{problem} Image generation needs ComfyUI running where {ComfyUiClient.BaseUrlEnvironmentVariable} says, or at {ComfyUiClient.DefaultBaseUrl}. "
                + "Without it, draw with pixels or shapes, or import a file.");

        var request = new ImageGenerationRequest
        {
            PromptText = wanted.Prompt,
            NegativePrompt = wanted.Avoid ?? "text, watermark",
            Width = size,
            Height = size,
            RemoveBackground = wanted.RemoveBackground ?? true,
            Seed = wanted.Seed
        };
        if (wanted.Checkpoint != null)
            request.CheckpointName = wanted.Checkpoint;

        try
        {
            return await client.GenerateImageAsync(request).WaitAsync(cancellation);
        }
        catch (Exception failure) when (failure is HttpRequestException or TimeoutException or InvalidOperationException)
        {
            throw new OperationException(
                $"ComfyUI did not make the image: {failure.Message} It may lack the checkpoint, or the 'easy imageRemBg' node that removeBackground uses.");
        }
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,60}$")]
    private static partial Regex AssetName();
}
