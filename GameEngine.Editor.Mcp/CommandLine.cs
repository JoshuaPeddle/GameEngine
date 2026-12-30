using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Mcp;

internal static class CommandLine
{
    public const string Usage = $"""
        GameEngine editor MCP server. Speaks the Model Context Protocol on stdin and stdout.

        usage: GameEngine.Editor.Mcp --projects <folder> [options]

          --projects <folder>         The folder that holds your games. Made if it does not exist.
                                      Files outside it are never read or written on request.
          --project <name>            Open this project straight away.
          --import-from <folder>      Also allow importing files from here. May be repeated.
          --pass-environment <name>   Share this environment variable with builds, tests and running
                                      games. They otherwise see only the usual ones, such as PATH and
                                      HOME. May be repeated.
          --signing-file <path>       A keystore.properties file (storeFile, storePassword, keyAlias,
                                      keyPassword) that only you can read, outside the projects folder.
                                      release_build may sign with it, by its name. May be repeated.
          --engine-packages <folder>  Engine packages for new projects. Defaults to the ones
                                      installed beside the server, or ${EnginePackages.FolderVariable}.
          --state <folder>            Where undo history and build output go. Defaults to your
                                      application data folder, or ${ProjectState.FolderVariable}.
          --help                      Show this.
        """;

    public static (EditorSessionOptions Options, string? Project) Parse(string[] arguments)
    {
        string? projects = null, project = null, packages = null, state = null;
        var imports = new List<string>();
        var shared = new List<string>();
        var signing = new List<string>();

        for (var index = 0; index < arguments.Length; index += 2)
        {
            var name = arguments[index];
            var value = index + 1 < arguments.Length ? arguments[index + 1] : throw new OperationException($"{name} needs a value.");
            switch (name)
            {
                case "--projects": projects = value; break;
                case "--project": project = value; break;
                case "--engine-packages": packages = value; break;
                case "--state": state = value; break;
                case "--import-from": imports.Add(value); break;
                case "--signing-file": signing.Add(value); break;
                case "--pass-environment": shared.Add(value); break;
                default: throw new OperationException($"Unknown option '{name}'. Run with --help for the options.");
            }
        }

        if (string.IsNullOrWhiteSpace(projects))
            throw new OperationException("--projects is needed: the folder that holds your games.");

        var folder = Expand(projects);
        Directory.CreateDirectory(folder);
        return (new EditorSessionOptions
        {
            ProjectsFolder = folder,
            ImportFolders = [.. imports.Select(Expand)],
            PassEnvironment = [.. shared],
            SigningFiles = [.. signing.Select(Expand)],
            EnginePackages = packages == null ? null : Expand(packages),
            StateFolder = state == null ? ProjectState.DefaultFolder() : Expand(state)
        }, project);
    }

    // Clients start the server without a shell, so nobody else has expanded a leading ~.
    private static string Expand(string path) => Path.GetFullPath(
        path == "~" || path.StartsWith("~/", StringComparison.Ordinal)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..]
            : path);
}
