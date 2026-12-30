using System.Text;
using System.Text.RegularExpressions;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using SkiaSharp;

namespace GameEngine.Editor.Operations.Packaging;

// One square picture, in the size, shape and place each platform wants it.
public static partial class AppIcon
{
    public const string Source = "store/icon.png";
    public const int SmallestSource = 512;

    private const string IosSet = "Assets.xcassets/AppIcon.appiconset";

    public static IReadOnlyList<FileChange> Change(OpenProject project, byte[] image, IReadOnlyList<FileChange> pending)
    {
        using var source = SKBitmap.Decode(image) ?? throw new OperationException("The icon is not an image that can be read.");
        if (source.Width != source.Height || source.Width < SmallestSource)
            throw new OperationException($"The icon must be square and at least {SmallestSource} pixels, but is {source.Width}x{source.Height}.");

        var changes = new List<FileChange> { new(Source, Resize(source, 1024, opaque: false)) };

        if (Folder(project, GamePlatform.Android) is { } android)
            changes.Add(new FileChange($"{android}/Icon.png", Resize(source, 512, opaque: false)));

        if (Folder(project, GamePlatform.Desktop) is { } desktop)
            changes.Add(new FileChange($"{desktop}/icon.png", Resize(source, 256, opaque: false)));

        if (Folder(project, GamePlatform.Browser) is { } browser)
        {
            changes.Add(new FileChange($"{browser}/wwwroot/icon.png", Resize(source, 192, opaque: false)));
            AddText(project, pending, changes, $"{browser}/wwwroot/index.html", text => text.Contains("rel=\"icon\"")
                ? text
                : TitleLine().Replace(text, match => match.Value + match.Groups["indent"].Value + "<link rel=\"icon\" href=\"./icon.png\" />", 1));
        }

        if (Folder(project, GamePlatform.Ios) is { } ios)
        {
            // The App Store refuses an icon with any transparency in it.
            changes.Add(new FileChange($"{ios}/{IosSet}/AppIcon.png", Resize(source, 1024, opaque: true)));
            changes.Add(new FileChange($"{ios}/{IosSet}/Contents.json", Encoding.UTF8.GetBytes("""
                {
                  "images": [ { "filename": "AppIcon.png", "idiom": "universal", "platform": "ios", "size": "1024x1024" } ],
                  "info": { "author": "gameengine", "version": 1 }
                }

                """)));
            AddText(project, pending, changes, $"{ios}/Info.plist", text => text.Contains("XSAppIconAssets")
                ? text
                : text.Replace("<key>CFBundleDisplayName</key>", $"<key>XSAppIconAssets</key>\n\t<string>{IosSet}</string>\n\t<key>CFBundleDisplayName</key>"));
        }

        return changes;
    }

    public static bool IsSet(OpenProject project) => File.Exists(Path.Combine(project.Files.Root, Source));

    public static byte[] Resize(SKBitmap source, int size, bool opaque)
    {
        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, opaque ? SKAlphaType.Opaque : SKAlphaType.Premul));
        surface.Canvas.Clear(opaque ? SKColors.White : SKColors.Transparent);
        using var picture = SKImage.FromBitmap(source);

        // Pixel art stays crisp when it is enlarged; anything is smoothed when it is reduced.
        var sampling = source.Width < size
            ? new SKSamplingOptions(SKFilterMode.Nearest)
            : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        surface.Canvas.DrawImage(picture, new SKRect(0, 0, size, size), sampling);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static string? Folder(OpenProject project, GamePlatform platform) =>
        project.Game.Heads.TryGetValue(platform, out var head) ? project.Files.Relative(Path.GetDirectoryName(head)!) : null;

    private static void AddText(
        OpenProject project, IReadOnlyList<FileChange> pending, List<FileChange> changes, string path, Func<string, string> edit)
    {
        var full = Path.Combine(project.Files.Root, path);
        if (!File.Exists(full))
            return;

        var text = pending.FirstOrDefault(change => change.Path == path)?.Content is { } settled
            ? Encoding.UTF8.GetString(settled)
            : File.ReadAllText(full);
        changes.Add(new FileChange(path, Encoding.UTF8.GetBytes(edit(text))));
    }

    [GeneratedRegex(@"(?<indent>\r?\n[ \t]*)<title>[^<]*</title>")]
    private static partial Regex TitleLine();
}
