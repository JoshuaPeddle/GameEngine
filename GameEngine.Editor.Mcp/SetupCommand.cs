using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations.Catalog;

namespace GameEngine.Editor.Mcp;

// Says how a client starts this server. It changes nothing unless it is asked to, and then it has
// the client's own command do it where there is one.
internal static class SetupCommand
{
    private const int LongestWaitSeconds = 330;

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int Run(IReadOnlyList<string> words, IReadOnlyList<string> options)
    {
        var (key, timeoutKey) = (options.ValueOf("--key"), options.ValueOf("--timeout-key"));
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

                    Any other client, in the file where it keeps its servers, or
                    '{Product.Command} setup json --write <file>':

                    {Json(server, key, timeoutKey)}

                    '{Product.Command} doctor --config <file>' then starts it from that file, as the client will.

                    With --remove in place of --write, each of them takes the entry out again.

                    {Limits}
                    Then ask the agent to run doctor, and for a game.
                    """);
                return 0;

            case ["claude"]:
                return Do(remove ? ["claude", "mcp", "remove", Product.Command, "--scope", "user"] : Claude(server), write || remove);

            case ["codex"]:
                return Do(remove ? ["codex", "mcp", "remove", Product.Command] : Codex(server), write || remove);

            case ["json"] when write || remove:
                return Change(options.ValueOf(write ? "--write" : "--remove"), key, write ? Entry(server, timeoutKey) : null);

            case ["json"]:
                Console.WriteLine(Json(server, key, timeoutKey));
                Console.Error.WriteLine(Limits);
                return 0;

            case ["names"]:
                var names = OperationCatalog.Describe(operations => operations.Select(operation => options.ValueOf("--prefix") + operation.Name).ToArray());
                Console.WriteLine(string.Join('\n', names));
                Console.WriteLine();
                Console.WriteLine(string.Join(',', names));
                return 0;

            default:
                Console.Error.WriteLine($"setup knows claude, codex, json and names{(words.Count > 0 ? $", but not '{string.Join(' ', words)}'" : ", and needs one of them to know what to write")}. Any other client takes json.");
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

    private static string Limits =>
        $"A call takes up to {LongestWaitSeconds} seconds when the agent asks to wait that long, and up to 60 otherwise. Clients name that setting "
        + $"differently, so it is only in the entry with --timeout-key <name>. A client that allows each tool by name gets them from '{Product.Command} setup names'.";

    private static JsonObject Entry(string[] server, string? timeoutKey)
    {
        var entry = new JsonObject
        {
            ["command"] = server[0],
            ["args"] = new JsonArray([.. server.Skip(1).Select(part => JsonValue.Create(part))])
        };
        if (timeoutKey != null)
            entry[timeoutKey] = LongestWaitSeconds * (timeoutKey.EndsWith("ms", StringComparison.OrdinalIgnoreCase) || timeoutKey.Contains("milli", StringComparison.OrdinalIgnoreCase) ? 1000 : 1);
        return entry;
    }

    private static string Json(string[] server, string? key, string? timeoutKey) => Json(Entry(server, timeoutKey), key);

    private static string Json(JsonObject entry, string? key) =>
        new JsonObject { [key ?? SettingsFile.UsualKey] = new JsonObject { [Product.Command] = entry.DeepClone() } }.ToJsonString(Readable);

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

    private static int Change(string? file, string? key, JsonObject? entry)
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
            key ??= SettingsFile.KeyIn(text);
            var changed = entry != null ? SettingsFile.With(text, key, Product.Command, entry) : SettingsFile.Without(text, key, Product.Command);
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
            var wasThere = SettingsFile.Has(text, key, Product.Command);
            Console.WriteLine($"{(entry == null ? "Removed" : wasThere ? "Updated" : "Added")} '{Product.Command}' {(entry == null ? "from" : wasThere ? "in" : "to")} {file}."
                + (isFirst ? $" What it was before is in {copy}." : File.Exists(copy) ? $" {copy} is still from before the first change." : string.Empty)
                + (wasThere && entry != null ? " Your own additions to the entry are as they were." : string.Empty)
                + (entry != null ? $"\nIf the client allows tools one by one, '{Product.Command} setup names' prints them. '{Product.Command} doctor --config {file}' tries the entry out." : string.Empty));
            return 0;
        }
        catch (Exception problem) when (problem is JsonException or IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            Console.Error.WriteLine($"{file} was left as it is: {problem.Message.TrimEnd('.')}.{(entry != null ? $" This is what belongs in it:\n{Json(entry, key)}" : " Take the entry out by hand.")}");
            return 1;
        }
    }
}
