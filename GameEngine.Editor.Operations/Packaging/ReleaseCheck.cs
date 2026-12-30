using System.Text.RegularExpressions;
using GameEngine.Editor.Operations.Art;
using GameEngine.Editor.Operations.Building;
using GameEngine.Editor.Operations.Projects;

namespace GameEngine.Editor.Operations.Packaging;

public enum FindingKind
{
    /// <summary>A store, or the build, would refuse the game.</summary>
    Blocker,

    /// <summary>It would ship, but not the way anyone wants it to.</summary>
    Warning,

    /// <summary>Only a person can do or decide it.</summary>
    Person
}

public sealed record ReleaseFinding(FindingKind Kind, string Problem, string Fix, GamePlatform? Platform = null);

public static partial class ReleaseCheck
{
    [GeneratedRegex(@"^[^/\n]*\bDrawFps\s*=\s*false\b", RegexOptions.Multiline)]
    private static partial Regex HidesFps();

    public static async Task<IReadOnlyList<ReleaseFinding>> RunAsync(
        OpenProject project, IReadOnlyList<GamePlatform> platforms, CancellationToken cancellation)
    {
        var findings = new List<ReleaseFinding>();
        findings.AddRange(ContentCheck.Run(project).Select(problem =>
            new ReleaseFinding(FindingKind.Blocker, $"{problem.File}: {problem.Message}", "Correct the file.")));

        var settings = new ProjectSettings(project);
        var mobile = platforms.Any(platform => platform is GamePlatform.Android or GamePlatform.Ios);

        if (mobile)
        {
            if (settings.Read().ApplicationId?.StartsWith(ProjectSettings.PlaceholderPrefix, StringComparison.Ordinal) != false)
                findings.Add(new ReleaseFinding(FindingKind.Blocker, "The store identifier is still a placeholder.",
                    "Set applicationId with project_configure. It cannot change after the first release."));

            findings.AddRange(settings.Disagreements().Select(problem =>
                new ReleaseFinding(FindingKind.Blocker, problem, "Set the value again with project_configure, which writes it everywhere.")));
        }

        if (!AppIcon.IsSet(project))
            findings.Add(new ReleaseFinding(mobile ? FindingKind.Blocker : FindingKind.Warning, "The game still has the template's icon.",
                "Give project_configure an icon: a square picture in the project, 1024 pixels if possible."));

        if (!project.Files.Files(project.Game.Folder).Any(file => file.EndsWith(".cs", StringComparison.Ordinal) && HidesFps().IsMatch(File.ReadAllText(file))))
            findings.Add(new ReleaseFinding(FindingKind.Warning, "The game shows an FPS counter.",
                "Set Engine!.RenderOptions.DrawFps = false in the first scene's Initialize."));

        AddSoundFindings(project, platforms, findings);
        AddCreditFindings(project, findings);

        foreach (var platform in platforms)
        {
            if (!project.Game.Heads.ContainsKey(platform))
            {
                findings.Add(new ReleaseFinding(FindingKind.Blocker, $"This project has no {platform} version.", "New projects have all four.", platform));
                continue;
            }

            findings.AddRange((await MissingToolsAsync(platform, cancellation)).Select(check =>
                new ReleaseFinding(FindingKind.Blocker, $"This machine cannot build it: {check.Name}: {check.Detail}", check.Fix ?? "See doctor.", platform)));
        }

        if (platforms.Contains(GamePlatform.Desktop) && project.Game.Heads.TryGetValue(GamePlatform.Desktop, out var desktop)
            && !project.Files.Files(Path.GetDirectoryName(desktop)!).Any(file => file.EndsWith(".cs", StringComparison.Ordinal) && File.ReadAllText(file).Contains("WindowTitle")))
            findings.Add(new ReleaseFinding(FindingKind.Warning, "The desktop window shows the engine's title.",
                "Set App.WindowTitle in the desktop project's Program.cs, as new games do. Its icon is icon.png in that project, which project_configure makes; an older project also has to copy it to its output.", GamePlatform.Desktop));

        AddPersonalSteps(platforms, findings);
        return [.. findings.OrderBy(finding => finding.Kind)];
    }

    public static async Task<IReadOnlyList<DoctorCheck>> MissingToolsAsync(GamePlatform platform, CancellationToken cancellation)
    {
        string[] needed = platform switch
        {
            GamePlatform.Android => ["workload-android", "java", "android-sdk"],
            GamePlatform.Ios => ["workload-ios", "xcode"],
            _ => []
        };

        return needed.Length == 0
            ? []
            : [.. (await Doctor.ToolsAsync(cancellation)).Where(check => needed.Contains(check.Name) && !check.Ok)];
    }

    private static void AddCreditFindings(OpenProject project, List<ReleaseFinding> findings)
    {
        try
        {
            if (ContentCheck.ReadManifest(project) is not { } manifest)
                return;

            var names = manifest.Animations.Select(animation => animation.Name).Concat(manifest.Sounds.Select(sound => sound.Name));
            if (AssetSources.WithoutCredit(project, names) is { Count: > 0 } unsourced)
                findings.Add(new ReleaseFinding(FindingKind.Person, $"Nobody has said who made these imported files, or under which licence: {string.Join(", ", unsourced)}.",
                    $"Write a credit for each in {AssetSources.PathIn(project)}, and replace what may not be used."));
        }
        catch (OperationException problem)
        {
            findings.Add(new ReleaseFinding(FindingKind.Warning, problem.Message, "Correct the file."));
        }
    }

    private static void AddSoundFindings(OpenProject project, IReadOnlyList<GamePlatform> platforms, List<ReleaseFinding> findings)
    {
        try
        {
            if (ContentCheck.ReadManifest(project)?.Sounds.Count is null or 0)
                return;
        }
        catch (OperationException)
        {
            return;
        }

        var silent = platforms.Where(platform => project.Game.Heads.TryGetValue(platform, out var head)
            && !project.Files.Files(Path.GetDirectoryName(head)!)
                .Any(file => file.EndsWith(".cs", StringComparison.Ordinal) && File.ReadAllText(file).Contains("AudioBackends.Factory"))).ToArray();

        findings.AddRange(silent.Select(platform => new ReleaseFinding(FindingKind.Warning,
            "The game has sounds, but this version registers no audio backend, so it is silent.",
            "Set AudioBackends.Factory in its startup code, as new projects do. On desktop, GameEngine.Audio.Sdl provides one.", platform)));
    }

    private static void AddPersonalSteps(IReadOnlyList<GamePlatform> platforms, List<ReleaseFinding> findings)
    {
        if (platforms.Contains(GamePlatform.Android))
        {
            findings.Add(new ReleaseFinding(FindingKind.Person, "Google Play needs a developer account, an app record and an upload key.",
                "Create them in the Play Console. The key has to be valid until after 22 October 2033. release_build signs with it once the user has set up a signing file.", GamePlatform.Android));
        }

        if (platforms.Contains(GamePlatform.Ios))
        {
            findings.Add(new ReleaseFinding(FindingKind.Person, "The App Store needs a developer membership, an app record, a distribution certificate and a provisioning profile.",
                "Create them at developer.apple.com and App Store Connect. release_build signs with the names of the certificate and profile.", GamePlatform.Ios));
        }

        if (platforms.Any(platform => platform is GamePlatform.Android or GamePlatform.Ios))
        {
            findings.Add(new ReleaseFinding(FindingKind.Person, "Both stores ask for a privacy policy address, an age rating and answers about collected data.",
                "Decide them with the owner of the game. A game made here collects nothing unless code was added that does."));
        }
    }
}
