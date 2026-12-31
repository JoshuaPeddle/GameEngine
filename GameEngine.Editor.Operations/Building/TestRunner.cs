using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GameEngine.Editor.Operations.Play;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.PlayWorker;

namespace GameEngine.Editor.Operations.Building;

public sealed record TestFailure(string Name, string Message, string? Where);

public sealed record TestOutcome(
    bool Succeeded, int Passed, int Failed, int Skipped, double Seconds,
    IReadOnlyList<TestFailure> Failures, IReadOnlyList<BuildDiagnostic> Errors, IReadOnlyList<BuildDiagnostic> Warnings)
{
    /// <summary>Where the tests saved, in one line.</summary>
    public string? Saves { get; init; }
}

public static partial class TestRunner
{
    private const int MaxFailures = 20;

    private static readonly TimeSpan LockPatience = TimeSpan.FromMinutes(5);

    public static async Task<TestOutcome> RunAsync(
        OpenProject project, string? filter, TimeSpan timeout, JobBoard.Progress progress, CancellationToken cancellation,
        PlaySaves saves = PlaySaves.Fresh)
    {
        if (project.Game.TestProjects.Count == 0)
            throw new OperationException("This project has no test project. The template makes one under tests/.");

        if (filter != null && !TestName().IsMatch(filter))
            throw new OperationException($"filter '{filter}' is not allowed. Give part of a test or class name, using only letters, digits, dots and underscores.");

        using var held = await project.State.LockAsync("build", LockPatience, cancellation);

        var outcomes = new List<TestOutcome>();
        foreach (var tests in project.Game.TestProjects)
            outcomes.Add(await RunOneAsync(project, tests, filter, timeout, progress, saves, cancellation));

        return new TestOutcome(
            outcomes.All(outcome => outcome.Succeeded),
            outcomes.Sum(outcome => outcome.Passed),
            outcomes.Sum(outcome => outcome.Failed),
            outcomes.Sum(outcome => outcome.Skipped),
            Math.Round(outcomes.Sum(outcome => outcome.Seconds), 1),
            [.. outcomes.SelectMany(outcome => outcome.Failures)],
            [.. outcomes.SelectMany(outcome => outcome.Errors)],
            [.. outcomes.SelectMany(outcome => outcome.Warnings).Distinct()])
        {
            Saves = new OwnSaves(project, "tests").Say(saves)
        };
    }

    private static async Task<TestOutcome> RunOneAsync(
        OpenProject project, string tests, string? filter, TimeSpan timeout, JobBoard.Progress progress, PlaySaves saves, CancellationToken cancellation)
    {
        var results = Path.Combine(project.SessionFolder, "tests-" + Guid.NewGuid().ToString("n")[..6]);
        progress.Latest = $"Building and running {Path.GetFileNameWithoutExtension(tests)}.";

        string[] arguments = ["test", tests, "-nologo", "-v", "quiet", "--logger", "trx;LogFileName=results.trx", "--results-directory", results];

        if (filter != null)
            arguments = [.. arguments, "--filter", $"FullyQualifiedName~{filter}"];

        // As settings of the run, which reach only the process that runs the tests. The option
        // --environment would give the build before it an empty home too: it could not find the packages
        // that are on this computer, and without a network it could not get them either.
        if (saves != PlaySaves.Real)
        {
            var folders = new OwnSaves(project, "tests").Prepare(keep: saves == PlaySaves.Keep);
            arguments = [.. arguments, "--", .. folders.Select(folder => $"RunConfiguration.EnvironmentVariables.{folder.Key}={Escaped(folder.Value)}")];
        }

        try
        {
            var outcome = await ProcessRunner.RunAsync(ProcessRunner.DotNet, arguments, project.Files.Root, timeout, cancellation,
                line => progress.Latest = line, project.PassedEnvironment);

            var found = BuildDiagnostic.Parse(outcome.Output, project.Files);
            IReadOnlyList<BuildDiagnostic> warnings =
            [
                .. KeptWarnings.In(project, project.Game.Folder, found),
                .. KeptWarnings.In(project, Path.GetDirectoryName(Path.Combine(project.Files.Root, tests))!, found)
            ];

            var file = Path.Combine(results, "results.trx");
            var errors = found.Where(diagnostic => diagnostic.IsError).ToArray();
            BuildMemory.Keep(project, BuildMemory.Tests, File.Exists(file), errors);
            if (File.Exists(file) && Read(file, outcome, project.Files) is var read && (outcome.ExitCode == 0 || read.Passed + read.Failed + read.Skipped > 0))
                return read with { Warnings = warnings };

            if (errors.Length > 0)
                return new TestOutcome(false, 0, 0, 0, outcome.Duration.TotalSeconds, [], errors, warnings);

            throw new OperationException(outcome.ExitCode == 0 && filter != null
                ? $"No test name contains '{filter}'."
                : $"The tests did not run: {outcome.Tail(10)}");
        }
        finally
        {
            if (Directory.Exists(results))
                Directory.Delete(results, recursive: true);
        }
    }

    private static TestOutcome Read(string file, ProcessOutcome outcome, ConfinedFolder files)
    {
        var root = XDocument.Load(file).Root!;
        var xml = root.Name.Namespace;
        var results = root.Descendants(xml + "UnitTestResult").ToList();

        int Count(string state) => results.Count(result => (string?)result.Attribute("outcome") == state);

        var failures = results
            .Where(result => (string?)result.Attribute("outcome") == "Failed")
            .Take(MaxFailures)
            .Select(result => new TestFailure(
                (string?)result.Attribute("testName") ?? "?",
                Shorten(result.Descendants(xml + "Message").FirstOrDefault()?.Value.Trim() ?? "no message"),
                Where(result.Descendants(xml + "StackTrace").FirstOrDefault()?.Value, files)))
            .ToArray();

        var failed = Count("Failed");
        return new TestOutcome(outcome.ExitCode == 0 && failed == 0, Count("Passed"), failed,
            results.Count - Count("Passed") - failed, outcome.Duration.TotalSeconds, failures, [], []);
    }

    private static string? Where(string? stack, ConfinedFolder files)
    {
        foreach (Match frame in Frame().Matches(stack ?? string.Empty))
        {
            var file = frame.Groups["file"].Value;
            if (files.Contains(file))
                return string.Create(CultureInfo.InvariantCulture, $"{files.Relative(file)}:{frame.Groups["line"].Value}");
        }

        return null;
    }

    // The settings travel through MSBuild as one list.
    private static string Escaped(string value) => value.Replace("%", "%25").Replace(";", "%3B").Replace("@", "%40");

    private static string Shorten(string text) => Shortened.To(text, 1000);

    [GeneratedRegex(@"^[\w.]{1,200}$")]
    private static partial Regex TestName();

    [GeneratedRegex(@" in (?<file>[^\r\n]+):line (?<line>\d+)")]
    private static partial Regex Frame();
}
