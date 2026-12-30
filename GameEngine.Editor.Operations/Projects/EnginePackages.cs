using System.Security.Cryptography;

namespace GameEngine.Editor.Operations.Projects;

// The engine as NuGet packages, plus the template that makes a new game. A project gets its
// own copy, so it builds on another machine, in a container and in CI without this one.
public sealed class EnginePackages
{
    public const string FolderVariable = "GAMEENGINE_PACKAGES";
    public const string FolderName = "engine-packages";

    private const string TemplatePackage = "GameEngine.Templates.";

    private EnginePackages(string folder, string template)
    {
        Folder = folder;
        Template = template;
        Version = Path.GetFileNameWithoutExtension(template)[TemplatePackage.Length..];
    }

    public string Folder { get; }

    public string Template { get; }

    public string Version { get; }

    public string TemplateFingerprint =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Template)))[..12];

    public IEnumerable<string> ForProjects =>
        Directory.EnumerateFiles(Folder, $"GameEngine.*.{Version}.nupkg").Where(file => file != Template).Order();

    /// <summary>
    /// What to say when NuGet keeps another build under the same version. It would use that one, and a
    /// new game would have an engine from before without anyone noticing.
    /// </summary>
    public string? Overshadowed(string? cache = null)
    {
        cache ??= Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } chosen ? chosen
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

        var others = new List<string>();
        foreach (var package in ForProjects)
        {
            var name = Path.GetFileName(package)[..^$".{Version}.nupkg".Length].ToLowerInvariant();
            var kept = Path.Combine(cache, name, Version.ToLowerInvariant());
            var checksum = Path.Combine(kept, $"{name}.{Version.ToLowerInvariant()}.nupkg.sha512");
            if (File.Exists(checksum) && File.ReadAllText(checksum).Trim() != Convert.ToBase64String(SHA512.HashData(File.ReadAllBytes(package))))
                others.Add(kept);
        }

        return others.Count == 0 ? null
            : $"NuGet has another build of engine {Version} and will use that one, not the one in this tool. "
              + $"Pack the tool under a version number that was not used before, or delete {string.Join(" and ", others)}.";
    }

    public static EnginePackages? Find(string? configured)
    {
        var chosen = configured ?? Environment.GetEnvironmentVariable(FolderVariable);
        if (!string.IsNullOrWhiteSpace(chosen))
            return Open(chosen) ?? throw new OperationException(
                $"'{chosen}' holds no {TemplatePackage}*.nupkg. It has to contain the engine packages and the template, all at one version.");

        return Open(Path.Combine(AppContext.BaseDirectory, FolderName));
    }

    private static EnginePackages? Open(string folder)
    {
        if (!Directory.Exists(folder))
            return null;

        var template = Directory.EnumerateFiles(folder, TemplatePackage + "*.nupkg")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        return template == null ? null : new EnginePackages(Path.GetFullPath(folder), Path.GetFullPath(template));
    }
}
