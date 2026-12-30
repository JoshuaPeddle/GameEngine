using System.ComponentModel;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Packaging;

namespace GameEngine.Editor.Operations.Surface;

internal sealed class ReleaseOperations(EditorSession session)
{
    [Operation("release_check", "Check what stands in the way of a release", ReadOnly = true, Idempotent = true)]
    [Description("Lists what would make a store or a build refuse the game (blocker), what would ship but look unfinished (warning), and what only a person can do, such as opening a store account (person). Each has a fix. It does not compile or test; use game_build and tests_run for that.")]
    public async Task<OperationResult> Check(
        [Description("Platforms to check. Defaults to all the project has.")] GamePlatform[]? platforms = null,
        CancellationToken cancellation = default)
    {
        var project = session.Require();
        project.Refresh();
        var chosen = platforms is { Length: > 0 } ? platforms.Distinct().ToArray() : [.. project.Game.Heads.Keys.Order()];
        var findings = await ReleaseCheck.RunAsync(project, chosen, cancellation);
        var blockers = findings.Count(finding => finding.Kind == FindingKind.Blocker);

        return OperationResult.Of(
            blockers == 0 ? "Nothing in the project blocks a release." : blockers == 1 ? "1 problem blocks a release." : $"{blockers} problems block a release.",
            new { ready = blockers == 0, platforms = chosen, findings });
    }

    [Operation("release_build", "Build a release package", OpenWorld = true, Idempotent = true)]
    [Description("Builds an optimized package for one platform into the project's artifacts folder: desktop (a program that needs nothing installed), browser (a zip for any web host or itch.io), Android (.apk to install or .aab for Google Play) or iOS (.ipa when signed, otherwise a simulator app). Nothing is uploaded. 'signing' says whose key the finished file carries, read back from the file. The first build for a platform downloads its packages and can take several minutes; it continues as a job.")]
    public async Task<OperationResult> Build(
        GamePlatform platform,
        [Description("Desktop only: osx-arm64, osx-x64, win-x64, win-arm64, linux-x64 or linux-arm64. Defaults to this machine's.")] string? runtime = null,
        [Description("Android only: make an .aab for Google Play instead of an .apk.")] bool? appBundle = null,
        [Description("Android only: name of the user's signing file, without its extension, to sign with their own key. The user sets it up with --signing-file when starting the server. Without it, a debug key that stores refuse is used.")] string? androidSigning = null,
        [Description("iOS only: make a signed .ipa for devices.")] IosSigning? iosSigning = null,
        [Description("Seconds to wait before answering that the job is still running, 0 to 300. Defaults to 45. Then ask job_wait.")] int? waitSeconds = null,
        CancellationToken cancellation = default)
    {
        var project = session.Require();
        project.Refresh();
        Check(project, platform, runtime, appBundle, androidSigning, iosSigning);

        if (await ReleaseCheck.MissingToolsAsync(platform, cancellation) is { Count: > 0 } missing)
        {
            return OperationResult.Of($"This machine cannot build {platform}.", new
            {
                succeeded = false,
                reason = "machine",
                missing = missing.Select(check => new { check.Name, check.Detail, check.Fix }),
                elsewhere = File.Exists(Path.Combine(project.Files.Root, ".github", "workflows", "publish.yml"))
                    ? "The project's .github/workflows/publish.yml builds every platform on GitHub when a tag like v1.0.0 is pushed. Its iOS job compiles but does not sign."
                    : "Build it on a machine that has them, such as a macos-latest runner for iOS."
            });
        }

        var order = new ReleaseOrder(platform, runtime, appBundle ?? false, androidSigning, iosSigning);
        return await session.Jobs.RunAsync($"Building {platform}", project.State.Jobs, waitSeconds, async (progress, stop) =>
        {
            var outcome = await new ReleaseBuilder(project, session.Signing).BuildAsync(order, progress, stop);
            return outcome.Package is { } package
                ? OperationResult.Of($"Built {package.Path}, {package.Bytes / 1024.0 / 1024:0.0} MB.", new { succeeded = true, package, outcome.Seconds })
                : OperationResult.Of($"The {platform} build failed.", new
                {
                    succeeded = false,
                    reason = "build",
                    errors = outcome.Diagnostics.Take(50),
                    log = outcome.Log.Length > 0 ? outcome.Log : null,
                    outcome.Seconds
                });
        }, cancellation);
    }

    private static void Check(
        OpenProject project, GamePlatform platform, string? runtime, bool? appBundle, string? androidSigning, IosSigning? iosSigning)
    {
        if (!project.Game.Heads.ContainsKey(platform))
            throw new OperationException($"This project has no {platform} version. It has: {string.Join(", ", project.Game.Heads.Keys.Order())}.");

        if (runtime != null && platform != GamePlatform.Desktop)
            throw new OperationException("runtime is only for desktop.");
        if (runtime != null && !ReleaseBuilder.DesktopRuntimes.Contains(runtime))
            throw new OperationException($"runtime '{runtime}' is not known. Use one of {string.Join(", ", ReleaseBuilder.DesktopRuntimes)}.");
        if ((appBundle != null || androidSigning != null) && platform != GamePlatform.Android)
            throw new OperationException("appBundle and androidSigning are only for android.");
        if (iosSigning != null && platform != GamePlatform.Ios)
            throw new OperationException("iosSigning is only for ios.");
    }
}
