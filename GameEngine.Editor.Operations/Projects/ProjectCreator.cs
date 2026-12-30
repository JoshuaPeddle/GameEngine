using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Projects;

public sealed record NewProjectResult(bool Success, string Message, string? ProjectPath = null);

// Runs the same dotnet new template a person would run from a terminal, so a project made in
// the editor, by an agent or by hand is the same thing.
public static class ProjectCreator
{
    public const string TemplateShortName = "gameengine-game";
    public const string TemplatePackageId = "GameEngine.Templates";

    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(2);

    public static string InstallHint =>
        "The project template is missing. It comes with the engine packages beside this program; the doctor operation says what is there.";

    public static string? Validate(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Give the game a name.";

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
            return "A game name cannot contain path separators or other invalid file characters.";

        if (!char.IsLetter(name[0]) && name[0] != '_')
            return "A game name has to start with a letter, because it becomes a C# namespace.";

        if (!name.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '.'))
            return "A game name can only contain letters, digits, underscores and dots.";

        if (name.EndsWith('.') || name.Contains(".."))
            return "A game name cannot end in a dot or contain two dots in a row.";

        return null;
    }

    public static string ProjectPathFor(string parentFolder, string name) =>
        Path.Combine(parentFolder, name, "src", name, name + ".csproj");

    /// <summary>
    /// Creates a game. With engine packages the project carries its own copy of them and needs
    /// nothing installed; without, the template has to be installed for this user already.
    /// </summary>
    public static async Task<NewProjectResult> CreateAsync(
        string parentFolder, string name, EnginePackages? packages = null, string? stateFolder = null,
        CancellationToken cancellation = default, bool empty = false)
    {
        if (Validate(name) is { } invalid)
            return new NewProjectResult(false, invalid);

        if (!Directory.Exists(parentFolder))
            return new NewProjectResult(false, $"'{parentFolder}' does not exist.");

        var target = Path.Combine(parentFolder, name);
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            return new NewProjectResult(false, $"'{target}' already exists and is not empty.");

        // Built beside its destination and moved into place, so a failed or cancelled run
        // leaves nothing that looks like a project.
        var building = Path.Combine(parentFolder, $".creating-{Guid.NewGuid():n}");
        try
        {
            string[] arguments = ["new", TemplateShortName, "-n", name, "-o", building];
            if (empty)
                arguments = [.. arguments, "--empty"];
            if (packages != null)
                arguments = [.. arguments, "--engine-version", packages.Version, "--no-restore", "--no-update-check",
                    "--debug:custom-hive", await InstallTemplateAsync(packages, stateFolder ?? ProjectState.DefaultFolder(), cancellation)];

            var outcome = await ProcessRunner.RunAsync(ProcessRunner.DotNet, arguments, parentFolder, Patience, cancellation);
            if (outcome.ExitCode != 0)
                return new NewProjectResult(false, Explain(outcome));

            if (packages != null)
                IncludePackages(building, packages);

            if (Directory.Exists(target))
                Directory.Delete(target);
            Directory.Move(building, target);
        }
        catch (OperationException problem)
        {
            return new NewProjectResult(false, problem.Message);
        }
        finally
        {
            if (Directory.Exists(building))
                Directory.Delete(building, recursive: true);
        }

        var projectPath = ProjectPathFor(parentFolder, name);
        return File.Exists(projectPath)
            ? new NewProjectResult(true, $"Created {name}.", projectPath)
            : new NewProjectResult(false, $"The template ran but {projectPath} is missing.");
    }

    private static string Explain(ProcessOutcome outcome)
    {
        var output = outcome.Tail(20);
        return output.Contains("No templates found", StringComparison.OrdinalIgnoreCase)
            ? $"The {TemplateShortName} template is not installed. {InstallHint}"
            : $"dotnet new failed: {outcome.Output.FirstOrDefault(line => line.Trim().Length > 0)?.Trim() ?? "no output"}";
    }

    // A template folder of our own, keyed by content: the user's installed templates are left
    // alone, and two versions of the engine never answer for each other.
    private static async Task<string> InstallTemplateAsync(EnginePackages packages, string stateFolder, CancellationToken cancellation)
    {
        var templates = Path.Combine(stateFolder, "templates", packages.TemplateFingerprint);
        using var held = await ProjectState.LockFileAsync(templates + ".lock", Patience, cancellation);

        var ready = Path.Combine(templates, "ready");
        if (File.Exists(ready))
            return templates;

        var outcome = await ProcessRunner.RunAsync(ProcessRunner.DotNet,
            ["new", "install", packages.Template, "--debug:custom-hive", templates], stateFolder, Patience, cancellation);

        if (outcome.ExitCode != 0)
            throw new OperationException($"The game template could not be prepared: {outcome.Tail(5)}");

        await File.WriteAllTextAsync(ready, packages.Version, cancellation);
        return templates;
    }

    // Package source mapping keeps the engine's names tied to the project's own folder, so a
    // package someone else publishes under one of them is never picked up. The user's feeds
    // are cleared for the same reason: a new game depends on nothing private.
    private static void IncludePackages(string project, EnginePackages packages)
    {
        var folder = Path.Combine(project, EnginePackages.FolderName);
        Directory.CreateDirectory(folder);
        foreach (var package in packages.ForProjects)
            File.Copy(package, Path.Combine(folder, Path.GetFileName(package)));

        File.WriteAllText(Path.Combine(project, "nuget.config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="{EnginePackages.FolderName}" value="{EnginePackages.FolderName}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
              </packageSources>
              <packageSourceMapping>
                <clear />
                <packageSource key="{EnginePackages.FolderName}">
                  <package pattern="GameEngine.*" />
                </packageSource>
                <packageSource key="nuget.org">
                  <package pattern="*" />
                </packageSource>
              </packageSourceMapping>
            </configuration>

            """);
    }
}
