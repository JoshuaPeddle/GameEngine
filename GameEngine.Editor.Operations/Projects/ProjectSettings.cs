using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Projects;

public enum GameOrientation
{
    Any,
    Landscape,
    Portrait
}

// The name, identifiers, version and orientation of a game, which each platform head keeps in
// its own file and format. Read from all of them and written to all of them together, because
// a store build that disagrees with itself is found out late.
public sealed partial class ProjectSettings(OpenProject project)
{
    public const string PlaceholderPrefix = "com.example.";

    private static readonly string[] AllOrientations =
        ["UIInterfaceOrientationPortrait", "UIInterfaceOrientationPortraitUpsideDown",
            "UIInterfaceOrientationLandscapeLeft", "UIInterfaceOrientationLandscapeRight"];

    // One place a setting is stored: the file, how to find the value, how to encode it there.
    private sealed record Spot(string File, string Pattern, Func<string, string> Encode, Func<string, string> Decode);

    public sealed record Values(
        string? DisplayName, string? ApplicationId, string? Version, int? BuildNumber, GameOrientation? Orientation);

    public Values Read() => new(
        ReadFirst(DisplayNameSpots()),
        ReadFirst(ApplicationIdSpots()),
        ReadFirst(VersionSpots()),
        int.TryParse(ReadFirst(BuildNumberSpots()), out var build) ? build : null,
        ReadOrientation());

    /// <summary>Platforms whose files disagree about a setting, in words.</summary>
    public IReadOnlyList<string> Disagreements()
    {
        var problems = new List<string>();
        foreach (var (name, spots) in new[]
                 {
                     ("application id", ApplicationIdSpots()), ("version", VersionSpots()), ("build number", BuildNumberSpots())
                 })
        {
            var found = spots.Select(spot => (spot.File, Value: ReadSpot(spot))).Where(spot => spot.Value != null).ToList();
            if (found.Select(spot => spot.Value).Distinct().Count() > 1)
                problems.Add($"The {name} differs: {string.Join(", ", found.Select(spot => $"{project.Files.Relative(spot.File)} says '{spot.Value}'"))}.");
        }

        return problems;
    }

    public IReadOnlyList<FileChange> Change(Values wanted)
    {
        Validate(wanted);

        var texts = new Dictionary<string, string>();
        Write(texts, DisplayNameSpots(), wanted.DisplayName, "display name");
        Write(texts, ApplicationIdSpots(), wanted.ApplicationId, "application id");
        Write(texts, VersionSpots(), wanted.Version, "version");
        Write(texts, BuildNumberSpots(), wanted.BuildNumber?.ToString(), "build number");
        if (wanted.Orientation is { } orientation)
            WriteOrientation(texts, orientation);

        return [.. texts.Select(text => new FileChange(project.Files.Relative(text.Key), Encoding.UTF8.GetBytes(text.Value)))];
    }

    public static void Validate(Values wanted)
    {
        if (wanted.DisplayName is { } name && (name.Trim().Length == 0 || name.Length > 60 || name.Any(char.IsControl)))
            throw new OperationException("displayName must be 1 to 60 characters on one line.");

        if (wanted.ApplicationId is { } id && !ApplicationIdFormat().IsMatch(id))
            throw new OperationException(
                $"applicationId '{id}' is not allowed. Use at least two parts separated by dots, each starting with a letter and "
                + "holding only letters and digits, like 'com.mystudio.mygame'. That is what both Android and iOS accept.");

        if (wanted.Version is { } version && !VersionFormat().IsMatch(version))
            throw new OperationException($"version '{version}' is not allowed. Use two or three numbers, like '1.0' or '1.2.3'.");

        if (wanted.BuildNumber is < 1 or > 2_100_000_000)
            throw new OperationException("buildNumber must be from 1 to 2100000000, and go up with every upload to a store.");
    }

    private string? Head(GamePlatform platform) =>
        project.Game.Heads.TryGetValue(platform, out var file) ? file : null;

    private IEnumerable<string> HeadFiles(GamePlatform platform, string name)
    {
        if (Head(platform) is not { } head)
            return [];

        return project.Files.Files(Path.GetDirectoryName(head)!).Where(file => Path.GetFileName(file) == name);
    }

    private static Spot Element(string file, string name) =>
        new(file, $"(?<=<{name}>)[^<]*(?=</{name}>)", SecurityEscape, System.Net.WebUtility.HtmlDecode!);

    private static Spot PlistString(string file, string key) =>
        new(file, $@"(?<=<key>{key}</key>\s*<string>)[^<]*(?=</string>)", SecurityEscape, System.Net.WebUtility.HtmlDecode!);

    private static Spot CSharpString(string file, string name) =>
        new(file, $"(?<=\\b{name} = \")([^\"\\\\]|\\\\.)*(?=\")",
            value => value.Replace("\\", "\\\\").Replace("\"", "\\\""), value => value.Replace("\\\"", "\"").Replace("\\\\", "\\"));

    private static string SecurityEscape(string value) => SecurityElement.Escape(value)!;

    private List<Spot> DisplayNameSpots() =>
    [
        .. HeadFiles(GamePlatform.Ios, "Info.plist").Select(file => PlistString(file, "CFBundleDisplayName")),
        .. HeadFiles(GamePlatform.Android, "AndroidManifest.xml")
            .Select(file => new Spot(file, "(?<=android:label=\")[^\"]*(?=\")", SecurityEscape, System.Net.WebUtility.HtmlDecode!)),
        .. HeadFiles(GamePlatform.Android, "MainActivity.cs").Select(file => CSharpString(file, "Label")),
        .. HeadFiles(GamePlatform.Browser, "index.html").Select(file => Element(file, "title")),
        .. HeadFiles(GamePlatform.Desktop, "Program.cs").Select(file => CSharpString(file, "WindowTitle"))
    ];

    private List<Spot> ApplicationIdSpots() =>
    [
        .. MobileHeads().Select(file => Element(file, "ApplicationId")),
        .. HeadFiles(GamePlatform.Desktop, "Program.cs").Concat(HeadFiles(GamePlatform.Browser, "Program.cs")).Select(file => CSharpString(file, "ApplicationId")),
        .. HeadFiles(GamePlatform.Ios, "Info.plist").Select(file => PlistString(file, "CFBundleIdentifier"))
    ];

    private List<Spot> VersionSpots() =>
    [
        .. MobileHeads().Select(file => Element(file, "ApplicationDisplayVersion")),
        .. HeadFiles(GamePlatform.Ios, "Info.plist").Select(file => PlistString(file, "CFBundleShortVersionString"))
    ];

    private List<Spot> BuildNumberSpots() =>
    [
        .. MobileHeads().Select(file => Element(file, "ApplicationVersion")),
        .. HeadFiles(GamePlatform.Ios, "Info.plist").Select(file => PlistString(file, "CFBundleVersion"))
    ];

    private IEnumerable<string> MobileHeads() =>
        new[] { Head(GamePlatform.Android), Head(GamePlatform.Ios) }.OfType<string>();

    private static string? ReadSpot(Spot spot)
    {
        var match = Regex.Match(File.ReadAllText(spot.File), spot.Pattern);
        return match.Success ? spot.Decode(match.Value) : null;
    }

    private static string? ReadFirst(List<Spot> spots) => spots.Select(ReadSpot).FirstOrDefault(value => value != null);

    private void Write(Dictionary<string, string> texts, List<Spot> spots, string? value, string setting)
    {
        if (value == null)
            return;

        var written = 0;
        foreach (var spot in spots)
        {
            var text = texts.GetValueOrDefault(spot.File) ?? File.ReadAllText(spot.File);
            var match = Regex.Match(text, spot.Pattern);
            if (!match.Success)
                continue;

            texts[spot.File] = text[..match.Index] + spot.Encode(value) + text[(match.Index + match.Length)..];
            written++;
        }

        if (written == 0)
            throw new OperationException(
                $"This project has nowhere to store a {setting}: it has none of the Android, iOS or browser files the template creates.");
    }

    private GameOrientation? ReadOrientation()
    {
        foreach (var file in HeadFiles(GamePlatform.Android, "MainActivity.cs"))
        {
            var match = ActivityOrientation().Match(File.ReadAllText(file));
            return !match.Success ? GameOrientation.Any
                : match.Value.Contains("Landscape") ? GameOrientation.Landscape
                : match.Value.Contains("Portrait") ? GameOrientation.Portrait
                : GameOrientation.Any;
        }

        foreach (var file in HeadFiles(GamePlatform.Ios, "Info.plist"))
        {
            var allowed = AllOrientations.Where(name => File.ReadAllText(file).Contains($"<string>{name}</string>")).ToArray();
            return allowed.All(name => name.Contains("Landscape")) ? GameOrientation.Landscape
                : allowed.All(name => name.Contains("Portrait")) ? GameOrientation.Portrait
                : GameOrientation.Any;
        }

        return null;
    }

    private void WriteOrientation(Dictionary<string, string> texts, GameOrientation orientation)
    {
        foreach (var file in HeadFiles(GamePlatform.Android, "MainActivity.cs"))
        {
            var text = ActivityOrientation().Replace(texts.GetValueOrDefault(file) ?? File.ReadAllText(file), string.Empty);
            if (orientation != GameOrientation.Any)
                text = MainLauncher().Replace(text, match =>
                    match.Value + match.Groups["indent"].Value + $"ScreenOrientation = ScreenOrientation.Sensor{orientation},", 1);

            texts[file] = text;
        }

        // An iPad app that does not turn every way has to say it takes the whole screen, or the
        // App Store refuses it.
        foreach (var file in HeadFiles(GamePlatform.Ios, "Info.plist"))
        {
            var text = FullScreen().Replace(texts.GetValueOrDefault(file) ?? File.ReadAllText(file), string.Empty);
            texts[file] = orientation == GameOrientation.Any
                ? text
                : PlistOrientations().Replace(text, match => $"<key>UIRequiresFullScreen</key>\n\t<true/>\n\t{match.Value}", 1);
        }

        var allowed = AllOrientations.Where(name => orientation == GameOrientation.Any || name.Contains(orientation.ToString()));
        foreach (var file in HeadFiles(GamePlatform.Ios, "Info.plist"))
        {
            texts[file] = PlistOrientations().Replace(texts.GetValueOrDefault(file) ?? File.ReadAllText(file), match =>
                match.Groups["open"].Value
                + string.Concat(allowed.Select(name => $"{match.Groups["indent"].Value}<string>{name}</string>"))
                + match.Groups["close"].Value);
        }
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]*(\.[A-Za-z][A-Za-z0-9]*)+$")]
    private static partial Regex ApplicationIdFormat();

    [GeneratedRegex(@"^\d{1,5}(\.\d{1,5}){1,2}$")]
    private static partial Regex VersionFormat();

    [GeneratedRegex(@"\r?\n[ \t]*ScreenOrientation = [\w.]+,")]
    private static partial Regex ActivityOrientation();

    [GeneratedRegex(@"<key>UIRequiresFullScreen</key>\s*<true/>\s*")]
    private static partial Regex FullScreen();

    [GeneratedRegex(@"(?<indent>\r?\n[ \t]*)MainLauncher = true,")]
    private static partial Regex MainLauncher();

    [GeneratedRegex(@"(?<open><key>UISupportedInterfaceOrientations(~ipad)?</key>\s*<array>)(?<indent>\s*)(<string>\w+</string>\s*)*?(?<close>\r?\n[ \t]*</array>)")]
    private static partial Regex PlistOrientations();
}
