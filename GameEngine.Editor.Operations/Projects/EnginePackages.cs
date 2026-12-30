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
