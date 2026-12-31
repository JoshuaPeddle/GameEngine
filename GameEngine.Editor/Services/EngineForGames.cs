using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Services
{
    /// <summary>
    /// The engine that a new game gets. A published editor brings it along. One that was started from
    /// the engine's source code has none beside it, so it is packed from there, as it is at that moment.
    /// </summary>
    public static class EngineForGames
    {
        private const string Program = "GameEngine.Editor.Desktop";

        private static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);

        public static async Task<EnginePackages> FindAsync(Action<string> say, string? start = null, CancellationToken cancellation = default)
        {
            if (start == null && EnginePackages.Find(null) is { } besideUs)
                return besideUs;

            // Without it a game could still be made, by a template that was installed on this computer at some
            // time, but its engine would be one that nobody can download.
            var source = SourceAbove(start ?? AppContext.BaseDirectory) ?? throw new OperationException(
                "This copy of the editor came without the engine, so it cannot make a game. Download the editor again, and keep its files together.");

            say("Packing the engine from its source code. This takes a moment.");
            var project = Path.Combine(source, Program, Program + ".csproj");
            var outcome = await ProcessRunner.RunAsync(ProcessRunner.DotNet,
                ["build", project, "-c", "Release", "-t:PackEnginePackages", "-nologo", "-v", "quiet"], source, Patience, cancellation);
            var made = Path.Combine(source, Program, "obj", "engine-packages");
            var folder = Directory.Exists(made)
                ? Directory.EnumerateDirectories(made).FirstOrDefault(version => File.Exists(Path.Combine(version, "complete")))
                : null;
            if (outcome.ExitCode != 0 || folder == null)
                throw new OperationException($"The engine could not be packed from its source code, so no game was made. {outcome.Tail(5)}");

            return EnginePackages.Find(folder)!;
        }

        /// <summary>The engine's own repository, if a program runs from inside it.</summary>
        public static string? SourceAbove(string folder)
        {
            for (var at = new DirectoryInfo(folder); at != null; at = at.Parent)
            {
                if (File.Exists(Path.Combine(at.FullName, "packaging", "EnginePackages.targets")))
                    return at.FullName;
            }

            return null;
        }
    }
}
