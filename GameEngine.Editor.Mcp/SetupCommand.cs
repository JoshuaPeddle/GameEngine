using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameEngine.Editor.Mcp;

// Says how a client starts this server. It changes nothing unless it is asked to, and then it has
// the client's own command do it where there is one.
internal static class SetupCommand
{
    private const int LongestWaitSeconds = 330;

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int Run(IReadOnlyList<string> words, IReadOnlyList<string> options)
    {
        var projects = Path.GetFullPath(options.ValueOf("--projects") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games"));
        string[] server = [.. ThisProgram(), "mcp", "--projects", projects];
        var write = options.Contains("--write");

        switch (words)
        {
            case [] when !write:
                Console.WriteLine($"""
                    Games are kept in {projects}. Choose another folder with --projects.

                    Claude Code, or let '{Product.Command} setup claude --write' do it:

                      {Shown(Claude(server))}

                    Codex, or '{Product.Command} setup codex --write':

                      {Shown(Codex(server))}

                    Any other client, in the file where it keeps "mcpServers", or
                    '{Product.Command} setup json --write <file>':

                    {Json(server)}

                    A client that allows each tool by name gets the names from '{Product.Command} --list-tools'.
                    Then ask the agent to run doctor, and for a game.
                    """);
                return 0;

            case ["claude"]:
                return Do(Claude(server), write);

            case ["codex"]:
                return Do(Codex(server), write);

            case ["json"] when write:
                return AddTo(options.ValueOf("--write"), server);

            case ["json"]:
                Console.WriteLine(Json(server));
                return 0;

            default:
                Console.Error.WriteLine($"setup knows claude, codex and json{(words.Count > 0 ? $", but not '{string.Join(' ', words)}'" : ", and needs one of them to know what to write")}. Any client that reads \"mcpServers\" takes json.");
                return 1;
        }
    }

    // As an installed command it is a program of its own; otherwise dotnet runs its assembly.
    private static string[] ThisProgram()
    {
        var program = Environment.ProcessPath!;
        return Path.GetFileNameWithoutExtension(program) == "dotnet" ? [program, typeof(SetupCommand).Assembly.Location] : [program];
    }

    private static string[] Claude(string[] server) => ["claude", "mcp", "add", Product.Command, "--scope", "user", "--", .. server];

    private static string[] Codex(string[] server) => ["codex", "mcp", "add", Product.Command, "--", .. server];

    private static JsonObject Entry(string[] server) => new()
    {
        ["command"] = server[0],
        ["args"] = new JsonArray([.. server.Skip(1).Select(part => JsonValue.Create(part))]),
        ["timeoutSeconds"] = LongestWaitSeconds
    };

    private static string Json(string[] server) =>
        new JsonObject { ["mcpServers"] = new JsonObject { [Product.Command] = Entry(server) } }.ToJsonString(Readable);

    private static string Shown(string[] command) => string.Join(' ', command.Select(part => part.Contains(' ') ? $"\"{part}\"" : part));

    private static int Do(string[] command, bool write)
    {
        if (!write)
        {
            Console.WriteLine(Shown(command));
            return 0;
        }

        try
        {
            using var client = Process.Start(new ProcessStartInfo(command[0], command[1..]) { UseShellExecute = false })!;
            client.WaitForExit();
            return client.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"'{command[0]}' is not installed or not on the PATH. This is what it would be asked to do:\n{Shown(command)}");
            return 1;
        }
    }

    private static int AddTo(string? file, string[] server)
    {
        if (file == null)
        {
            Console.Error.WriteLine("Say which file: setup json --write <file>");
            return 1;
        }

        try
        {
            var exists = File.Exists(file);
            if ((exists ? JsonNode.Parse(File.ReadAllText(file)) : new JsonObject()) is not JsonObject settings || (settings["mcpServers"] ??= new JsonObject()) is not JsonObject servers)
                throw new JsonException("it does not hold an object of servers under \"mcpServers\"");

            servers[Product.Command] = Entry(server);
            if (exists)
                File.Copy(file, file + ".before", overwrite: true);
            File.WriteAllText(file, settings.ToJsonString(Readable) + "\n");
            Console.WriteLine($"Added '{Product.Command}' to {file}.{(exists ? $" What it was before is in {file}.before." : string.Empty)}");
            return 0;
        }
        catch (Exception problem) when (problem is JsonException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{file} was left as it is: {problem.Message}");
            return 1;
        }
    }
}
