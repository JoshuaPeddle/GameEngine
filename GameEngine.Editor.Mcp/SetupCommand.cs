using System.Diagnostics;
using System.Text;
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
        var (write, remove) = (options.Contains("--write"), options.Contains("--remove"));
        if (write && remove)
        {
            Console.Error.WriteLine("Give --write or --remove, not both.");
            return 1;
        }

        switch (words)
        {
            case [] when !write && !remove:
                Console.WriteLine($"""
                    Games are kept in {projects}. Choose another folder with --projects.

                    Claude Code, or let '{Product.Command} setup claude --write' do it:

                      {Shown(Claude(server))}

                    Codex, or '{Product.Command} setup codex --write':

                      {Shown(Codex(server))}

                    Any other client, in the file where it keeps "mcpServers", or
                    '{Product.Command} setup json --write <file>':

                    {Json(server)}

                    With --remove in place of --write, each of them takes the entry out again.

                    A client that allows each tool by name gets the names from '{Product.Command} --list-tools'.
                    Then ask the agent to run doctor, and for a game.
                    """);
                return 0;

            case ["claude"]:
                return Do(remove ? ["claude", "mcp", "remove", Product.Command, "--scope", "user"] : Claude(server), write || remove);

            case ["codex"]:
                return Do(remove ? ["codex", "mcp", "remove", Product.Command] : Codex(server), write || remove);

            case ["json"] when write || remove:
                return Change(options.ValueOf(write ? "--write" : "--remove"), write ? Entry(server) : null);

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

    private static int Change(string? file, JsonObject? entry)
    {
        if (file == null)
        {
            Console.Error.WriteLine($"Say which file: setup json {(entry != null ? "--write" : "--remove")} <file>");
            return 1;
        }

        try
        {
            var exists = File.Exists(file);
            var bytes = exists ? File.ReadAllBytes(file) : [];
            var hasMark = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
            var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(hasMark ? bytes.AsSpan(3) : bytes);
            var changed = entry != null ? SettingsFile.With(text, Product.Command, entry) : SettingsFile.Without(text, Product.Command);
            if (changed == null)
            {
                Console.WriteLine(entry != null ? $"{file} already has '{Product.Command}' as it should be." : $"{file} has no '{Product.Command}' to remove.");
                return 0;
            }

            // The first copy is the one from before this program was here. A later one would replace it.
            var copy = file + ".before";
            var isFirst = exists && !File.Exists(copy);
            if (isFirst)
                File.Copy(file, copy);
            SettingsFile.Write(file, changed, hasMark);
            Console.WriteLine($"{(entry != null ? "Added" : "Removed")} '{Product.Command}' {(entry != null ? "to" : "from")} {file}."
                + (isFirst ? $" What it was before is in {copy}." : File.Exists(copy) ? $" {copy} is still from before the first change." : string.Empty));
            return 0;
        }
        catch (Exception problem) when (problem is JsonException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            Console.Error.WriteLine($"{file} was left as it is: {problem.Message}");
            return 1;
        }
    }
}
