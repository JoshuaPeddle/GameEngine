using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace GameEngine.Editor.Operations.Packaging;

/// <summary>The licence texts that have to go with a game, and the packages whose terms someone has to look up.</summary>
public sealed record Notices(string Text, IReadOnlyList<string> Unknown);

// Nearly every licence of what a game is made of asks for one thing: that its text goes along.
// What a build really used is in NuGet's own record of it, so the list is never out of date.
public static partial class GameNotices
{
    public const string FileName = "THIRD-PARTY-NOTICES.txt";

    // Packages that do not say in their own files what their source says.
    private static readonly Dictionary<string, (string Licence, string Copyright)[]> KnownFromSource = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ppy.SDL2-CS"] =
        [
            ("Zlib", "SDL2#, the C# wrapper: Copyright (c) 2013-2024 Ethan Lee"),
            ("Zlib", "SDL2, the library it brings: Copyright (C) 1997-2024 Sam Lantinga")
        ],
        ["NLayer"] = [("MIT", "Copyright (c) 2018 Mark Heath, Andrew Ward & Contributors")]
    };

    /// <param name="assetsFile">project.assets.json, which a restore writes.</param>
    /// <param name="runtime">The platform that is packed, like osx-arm64, or null when there is only one.</param>
    public static Notices Collect(string assetsFile, string? runtime)
    {
        using var record = JsonDocument.Parse(File.ReadAllText(assetsFile));
        var root = record.RootElement;
        var folders = root.GetProperty("packageFolders").EnumerateObject().Select(folder => folder.Name).ToArray();
        var targets = root.GetProperty("targets").EnumerateObject().ToArray();
        var target = targets.FirstOrDefault(each => runtime != null && each.Name.EndsWith("/" + runtime, StringComparison.Ordinal));
        if (target.Value.ValueKind == JsonValueKind.Undefined)
            target = targets.MaxBy(each => each.Name.Length);

        var dotnet = Runtime(root, runtime).ToArray();
        var packages = target.Value.EnumerateObject().Where(Ships).Select(library => library.Name)
            .Concat(dotnet).Distinct().Order(StringComparer.OrdinalIgnoreCase);

        var text = new StringBuilder("This game contains the software below. Each part belongs to its authors and is used under the terms that follow it.\n");
        var unknown = new List<string>();
        foreach (var package in packages)
        {
            var (name, version) = (package.Split('/')[0], package.Split('/')[1]);
            var folder = folders.Select(root => Path.Combine(root, name.ToLowerInvariant(), version.ToLowerInvariant())).FirstOrDefault(Directory.Exists);
            text.Append($"\n{new string('=', 78)}\n{name} {version}\n{new string('=', 78)}\n\n");
            if (Terms(name, folder) is { } terms)
                text.Append(terms.Trim()).Append('\n');
            else
            {
                unknown.Add(name);
                text.Append($"Its package does not include its terms. They are at {Fact(folder, "licenseUrl") ?? Fact(folder, "projectUrl") ?? $"https://www.nuget.org/packages/{name}/{version}"}\n");
            }
        }

        // For browsers and phones .NET comes with the SDK and not from NuGet, whose record is then
        // silent about it. Its terms lie beside the SDK.
        if (dotnet.Length == 0)
        {
            text.Append($"\n{new string('=', 78)}\n.NET {Environment.Version}\n{new string('=', 78)}\n\n");
            var terms = new[] { "LICENSE.txt", "ThirdPartyNotices.txt" }.Select(file => Path.Combine(DotNetFolder, file)).Where(File.Exists).Select(File.ReadAllText).ToArray();
            if (terms.Length == 0)
                unknown.Add(".NET");
            text.Append(terms.Length > 0 ? string.Join("\n\n", terms).Replace("\r\n", "\n").Trim() : "Its terms are at https://github.com/dotnet/runtime").Append('\n');
        }

        return new Notices(text.ToString(), unknown);
    }

    // This program runs on shared/Microsoft.NETCore.App/<version> of the same installation.
    private static string DotNetFolder => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));

    private static bool Ships(JsonProperty library) =>
        library.Value.TryGetProperty("type", out var type) && type.GetString() == "package"
        && new[] { "runtime", "native", "runtimeTargets" }.Any(kind =>
            library.Value.TryGetProperty(kind, out var files) && files.EnumerateObject().Any(file => !file.Name.EndsWith("_._", StringComparison.Ordinal)));

    // A game that brings .NET along brings its terms along.
    private static IEnumerable<string> Runtime(JsonElement root, string? runtime) =>
        root.GetProperty("project").GetProperty("frameworks").EnumerateObject()
            .SelectMany(framework => framework.Value.TryGetProperty("downloadDependencies", out var packages) ? packages.EnumerateArray().ToArray() : [])
            .Select(package => (Name: package.GetProperty("name").GetString()!, Version: package.GetProperty("version").GetString()!))
            .Where(package => package.Name.StartsWith("Microsoft.NETCore.App.Runtime.", StringComparison.OrdinalIgnoreCase)
                && (runtime == null || package.Name.EndsWith("." + runtime, StringComparison.OrdinalIgnoreCase)))
            .Select(package => $"{package.Name}/{package.Version.Trim('[', ']', '(', ')').Split(',')[0].Trim()}");

    private static string? Terms(string name, string? folder)
    {
        if (KnownFromSource.TryGetValue(name, out var known))
            return string.Join("\n\n", known.Select(part => $"{part.Copyright}\n\n{Standard(part.Licence)}"));
        if (folder == null)
            return null;

        var files = Directory.EnumerateFiles(folder).Concat(Directory.EnumerateDirectories(folder).Where(sub => LicenceFolder().IsMatch(Path.GetFileName(sub))).SelectMany(Directory.EnumerateFiles))
            .Where(file => LicenceFile().IsMatch(Path.GetFileName(file))).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length > 0)
            return string.Join("\n\n", files.Select(file => File.ReadAllText(file).TrimStart('\uFEFF').Replace("\r\n", "\n").Trim()));

        return Fact(folder, "license") is { } licence && Standard(licence) is { } standard
            ? $"{Fact(folder, "copyright") ?? $"Copyright (c) {Fact(folder, "authors")}"}\n\n{standard}"
            : null;
    }

    private static string? Fact(string? folder, string fact)
    {
        var description = folder == null ? null : Directory.EnumerateFiles(folder, "*.nuspec").FirstOrDefault();
        return description == null ? null
            : XDocument.Load(description).Descendants().FirstOrDefault(element => element.Name.LocalName == fact)?.Value.Trim() is { Length: > 0 } value ? value : null;
    }

    private static string? Standard(string licence)
    {
        using var text = typeof(GameNotices).Assembly.GetManifestResourceStream($"licence/{licence}.txt");
        return text == null ? null : new StreamReader(text).ReadToEnd().Trim();
    }

    [GeneratedRegex(@"^(licen[sc]e|third[-_]?party|notice|copying|copyright)[^/]*$", RegexOptions.IgnoreCase)]
    private static partial Regex LicenceFile();

    [GeneratedRegex(@"^licen[sc]es?$", RegexOptions.IgnoreCase)]
    private static partial Regex LicenceFolder();
}
