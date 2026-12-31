using System;
using System.IO;
using System.Threading.Tasks;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Services
{
    /// <summary>
    /// Fetches the packages of a game that has never been built on this machine. Without them the
    /// compiler finds no engine and reports hundreds of errors that are none.
    /// </summary>
    public static class PackageRestore
    {
        private static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

        public static bool IsNeeded(string projectFile)
        {
            var folder = Path.GetDirectoryName(projectFile)!;
            return File.Exists(projectFile)
                && !File.Exists(Path.Combine(folder, "obj", "project.assets.json"))
                && File.ReadAllText(projectFile).Contains("Sdk=", StringComparison.Ordinal);
        }

        public static async Task RunAsync(string projectFile)
        {
            var outcome = await ProcessRunner.RunAsync(ProcessRunner.DotNet,
                ["restore", projectFile, "-nologo", "-v", "quiet"], Path.GetDirectoryName(projectFile)!, Patience, default);
            if (outcome.ExitCode != 0)
                throw new OperationException($"its packages could not be fetched. {outcome.Tail(3)}");
        }
    }
}
