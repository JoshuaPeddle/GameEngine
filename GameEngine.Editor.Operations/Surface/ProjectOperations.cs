using System.ComponentModel;
using GameEngine.Editor.Operations.Building;
using GameEngine.Editor.Operations.Catalog;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Reference;
using GameEngine.Editor.Operations.Packaging;

namespace GameEngine.Editor.Operations.Surface;

internal sealed class ProjectOperations(EditorSession session)
{
    [Operation("project_create", "Create a game project", OpenWorld = false)]
    [Description("Makes a new 2D game in the projects folder and opens it. It starts as a small working game (one scene, one level, a movable player, passing tests) with desktop, browser, Android and iOS versions, and carries its own copy of the engine packages. Replace its scene, level and tests with the game you want, or start empty.")]
    public async Task<OperationResult> Create(
        [Description("Project and C# namespace name: letters, digits, underscores and dots, starting with a letter. Example: SpaceJelly.")] string name,
        [Description("Name players see. Defaults to the project name.")] string? displayName = null,
        [Description("Store identifier like com.mystudio.spacejelly, the same on Android and iOS. Without one the project keeps a placeholder that stores reject.")] string? applicationId = null,
        [Description("Which way a phone is held. Defaults to any.")] GameOrientation? orientation = null,
        [Description("Start with an empty scene, without the sample's level, pictures, sound and tests. Better for a game that is nothing like the sample. Defaults to false.")] bool? empty = null,
        CancellationToken cancellation = default)
    {
        // Everything that can be refused is refused before there is a project to clean up.
        var settings = new ProjectSettings.Values(
            displayName ?? name,
            applicationId ?? ProjectSettings.PlaceholderPrefix + new string([.. name.Where(char.IsAsciiLetterOrDigit)]).ToLowerInvariant(),
            "1.0", 1, orientation);
        ProjectSettings.Validate(settings);
        session.RequireIdle();

        var packages = session.Packages ?? throw new OperationException(
            "New projects need the engine's NuGet packages, which were not found beside this server. The doctor operation says how to add them.");

        var created = await ProjectCreator.CreateAsync(session.Projects.Root, name, packages, session.Options.StateFolder, cancellation, empty == true);
        if (!created.Success)
            throw new OperationException(created.Message.Replace(session.Projects.Root + Path.DirectorySeparatorChar, string.Empty));

        var project = await session.OpenAsync(name);

        // Part of making the project, so not something undo should take apart.
        foreach (var change in new ProjectSettings(project).Change(settings))
            Workspace.ChangeJournal.Replace(project.Files.ResolveForWriting(change.Path), change.Content);

        // Nobody else has touched it yet, so its files may be replaced or deleted unread.
        foreach (var file in project.Files.Files())
            project.Journal.Seen[file] = Workspace.ChangeJournal.RevisionOf(file)!;

        return OperationResult.Of($"Created {name} with engine {packages.Version} and opened it.{Warning(packages)}", Describe(project));
    }

    [Operation("project_open", "Open a project", Idempotent = true)]
    [Description("Opens a game in the projects folder; the other operations then act on it. Without a name, lists the projects and says which is open. Opening another project stops a running game.")]
    public async Task<OperationResult> Open(
        [Description("Folder name of the project.")] string? name = null)
    {
        if (name == null)
        {
            var names = GameProject.List(session.Projects);
            var open = session.Current == null ? null : Path.GetFileName(session.Current.Files.Root);
            return OperationResult.Of(
                $"{names.Count} project{(names.Count == 1 ? "" : "s")} in the projects folder; {(open == null ? "none is open" : $"{open} is open")}.",
                new { projects = names, open });
        }

        var project = await session.OpenAsync(name);
        var standing = BuildMemory.Of(project);
        var (engine, ours) = (EngineUpgrade.VersionOf(project), session.Packages?.Version);
        var other = engine != null && ours != null && engine != ours
            ? $" It is built with engine {engine}, and this server brings {(EngineUpgrade.IsOlder(ours, engine) ? "the older " : string.Empty)}{ours}; project_configure with updateEngine moves it, when that is wanted."
            : string.Empty;
        return OperationResult.Of($"Opened {project.Game.Name}.{(standing == null ? string.Empty : " " + standing.Says)}{other}", Describe(project, standing));
    }

    [Operation("project_inspect", "Look over the open project", ReadOnly = true, Idempotent = true)]
    [Description("Describes the open project: scenes, levels, assets, platforms, tests, identifiers and settings, plus content problems such as a level the engine would refuse or a texture file that is missing.")]
    public OperationResult Inspect()
    {
        var project = session.Require();
        project.Refresh();
        var problems = ContentCheck.Run(project);
        var description = Describe(project);
        return OperationResult.Of(
            $"{project.Game.Name}: {project.Game.Scenes().Count} scenes, {project.Game.Levels().Count} levels, {problems.Count} content problems.",
            new { project = description, contentProblems = problems });
    }

    [Operation("project_configure", "Change name, identifiers, version, orientation, icon or engine", Idempotent = true)]
    [Description("Sets the game's display name, store identifier, version, build number, orientation or icon in every platform's own files at once. Only what is given changes. Can also move the game to the engine this server brings. Undoable.")]
    public async Task<OperationResult> Configure(
        [Description("Name players see, 1 to 60 characters.")] string? displayName = null,
        [Description("Store identifier like com.mystudio.spacejelly. It cannot change after the first store release.")] string? applicationId = null,
        [Description("Version players see, like 1.0 or 1.2.3.")] string? version = null,
        [Description("Whole number that has to go up with every store upload.")] int? buildNumber = null,
        GameOrientation? orientation = null,
        [Description("Path in the project of a square picture for the app icon, at least 512 pixels, better 1024. Every platform's icon is made from it.")] string? icon = null,
        [Description("Use the engine that comes with this server, in place of the one the game was made with. Run the tests afterwards.")] bool? updateEngine = null,
        CancellationToken cancellation = default)
    {
        var project = session.Require();
        project.Refresh();
        var wanted = new ProjectSettings.Values(displayName, applicationId, version, buildNumber, orientation);
        if (wanted == new ProjectSettings.Values(null, null, null, null, null) && icon == null && updateEngine != true)
            throw new OperationException("Give at least one of displayName, applicationId, version, buildNumber, orientation, icon or updateEngine.");

        var settings = new ProjectSettings(project);
        IReadOnlyList<Workspace.FileChange> changes = settings.Change(wanted);
        if (icon != null)
            changes = Combine(changes, AppIcon.Change(project, await File.ReadAllBytesAsync(FileOperations.Existing(project, icon), cancellation), changes));

        var engineBefore = EngineUpgrade.VersionOf(project);
        var warning = string.Empty;
        var raised = new List<string>();
        if (updateEngine == true)
        {
            var packages = session.Packages ?? throw new OperationException("This server has no engine packages to update to. The doctor operation says how to add them.");
            changes = [.. changes, .. EngineUpgrade.Change(project, packages, raised)];
            warning = Warning(packages);
        }

        var changed = await project.Journal.CommitAsync(updateEngine == true ? "update the engine" : "change project settings", changes, cancellation);
        return OperationResult.Of(
            changed.Count == 0 ? "The settings already had those values."
                : $"{Moved(engineBefore, EngineUpgrade.VersionOf(project))}{(raised.Count > 0 ? $"With it, {string.Join("; ", raised)}. " : string.Empty)}Changed {changed.Count} {(changed.Count == 1 ? "file" : "files")}: {string.Join(", ", changed)}.{warning}",
            new { settings = settings.Read(), engine = EngineUpgrade.VersionOf(project), changed });
    }

    private static string Warning(EnginePackages packages) => packages.Overshadowed() is { } problem ? " Warning: " + problem : string.Empty;

    private static string Moved(string? from, string? to) =>
        from == to || from == null || to == null ? string.Empty
        : EngineUpgrade.IsOlder(to, from)
            ? $"Warning: the game went back from engine {from} to the older {to}, which may lack what the game uses. Build and test it, or undo this. "
            : $"The game moved from engine {from} to {to}. ";

    // The icon and the settings both touch some of the same files, and the icon was worked out
    // on top of the settings.
    private static IReadOnlyList<Workspace.FileChange> Combine(
        IReadOnlyList<Workspace.FileChange> settings, IReadOnlyList<Workspace.FileChange> icon) =>
        [.. settings.Where(change => icon.All(other => other.Path != change.Path)), .. icon];

    [Operation("engine_reference", "Look up the engine", ReadOnly = true, Idempotent = true)]
    [Description("Explains how to write games for this engine. Topics: 'overview' (start here: how a game fits together, with a complete example scene), 'look' (read it before the first scene too: a polished game with pixel art, light, animation and a HUD, as a complete example), 'components', 'input', 'physics', 'levels', 'assets', 'testing', 'effects', 'types' (every public type). Or give type names, such as Entity or CameraEffects, for their public members; SkiaSharp's types are here too. Ask for everything you need at once.")]
    public OperationResult Reference(
        [Also("topic", "types", "names", "type")] [Description("Topics and type names, like [\"overview\", \"input\", \"CText\"].")] string[] topics)
    {
        if (topics.Length == 0)
            throw new OperationException($"Name at least one topic or type. Topics: {string.Join(", ", EngineReference.Topics)}.");

        var found = new List<string>();
        var unknown = new List<string>();
        foreach (var topic in topics.Distinct())
        {
            try
            {
                found.Add($"# {topic}\n{EngineReference.Read(topic)}");
            }
            catch (OperationException problem)
            {
                unknown.Add(InTheProject(topic) is { } file ? $"{topic} is not part of the engine. It is in this project: {file}." : problem.Message);
            }
        }

        if (found.Count == 0)
            throw new OperationException(string.Join("\n", unknown));

        return OperationResult.Of(unknown.Count == 0 ? $"Reference: {string.Join(", ", topics)}." : $"Reference, without {unknown.Count} of {topics.Distinct().Count()} that were not found.",
            new { notFound = unknown.Count > 0 ? unknown : null, text = string.Join("\n\n", found) });
    }

    private string? InTheProject(string type) => session.Current is { } project
        ? project.Files.Files().FirstOrDefault(file => Path.GetFileName(file).Equals(type + ".cs", StringComparison.OrdinalIgnoreCase)) is { } full ? project.Files.Relative(full) : null
        : null;

    [Operation("doctor", "Check what this machine can do", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Tries out what building, playing, testing and packaging need on this machine (SDKs, workloads, rendering, fonts, network, disk) and says how to fix each gap. Its only network use is one request to nuget.org.")]
    public async Task<OperationResult> Doctor(CancellationToken cancellation = default)
    {
        var checks = await Building.Doctor.RunAsync(session, cancellation);
        bool Has(params string[] names) => names.All(name => checks.Any(check => check.Name == name && check.Ok));

        var problems = checks.Count(check => !check.Ok);
        return OperationResult.Of(problems == 0 ? "Everything is in place." : $"{problems} of {checks.Count} checks found a gap.", new
        {
            can = new
            {
                createProjects = Has("dotnet-sdk", "engine-packages", "state-folder"),
                play = Has("dotnet-sdk", "rendering", "state-folder"),
                test = Has("dotnet-sdk", "rendering", "loopback-sockets"),
                packageDesktop = Has("dotnet-sdk"),
                packageBrowser = Has("dotnet-sdk"),
                packageAndroid = Has("workload-android", "java", "android-sdk"),
                packageIos = Has("workload-ios", "xcode")
            },
            checks
        });
    }

    private const int MaxNames = 100;

    private static int? NotShown(int count) => count > MaxNames ? count - MaxNames : null;

    internal static object Describe(OpenProject project, BuildStanding? standing = null)
    {
        var game = project.Game;
        var settings = new ProjectSettings(project);
        object assets;
        try
        {
            var manifest = ContentCheck.ReadManifest(project);
            assets = manifest == null
                ? "This project has no assets.json."
                : new
                {
                    textures = manifest.Textures.Count,
                    animations = manifest.Animations.Select(animation => animation.Name).Take(MaxNames),
                    animationsNotShown = NotShown(manifest.Animations.Count),
                    sounds = manifest.Sounds.Select(sound => sound.Name).Take(MaxNames),
                    soundsNotShown = NotShown(manifest.Sounds.Count)
                };
        }
        catch (OperationException problem)
        {
            assets = problem.Message;
        }

        return new
        {
            build = standing == null ? null : new { changes = standing.ChangesSinceItLastDid, standing.Errors },
            name = game.Name,
            engine = EngineUpgrade.VersionOf(project),
            gameFolder = game.RelativeFolder.TrimEnd('/'),
            startScene = game.StartScene(),
            scenes = game.Scenes(),
            levels = game.Levels(),
            assets,
            platforms = game.Heads.OrderBy(head => head.Key).ToDictionary(
                head => head.Key.ToString().ToLowerInvariant(), head => project.Files.Relative(head.Value)),
            tests = game.TestProjects.Select(project.Files.Relative),
            settings = settings.Read(),
            settingsProblems = settings.Disagreements() is { Count: > 0 } disagreements ? disagreements : null
        };
    }
}
