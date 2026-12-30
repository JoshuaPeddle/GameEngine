using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations.Catalog;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace GameEngine.Editor.Mcp;

// Starts the server the way a client will: from the client's own file, with the command, arguments,
// folder and variables written there. What works here and not in the client is the client's side.
internal static class ClientCheck
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    public static async Task<int> RunAsync(IReadOnlyList<string> options)
    {
        var file = options.ValueOf("--config");
        if (file == null)
            return Failed("entry", "Say which file: doctor --config <file>");

        string? command = null;
        var said = new Queue<string>();
        try
        {
            var text = File.ReadAllText(file);
            var key = options.ValueOf("--key") ?? SettingsFile.KeyIn(text);
            var settings = JsonNode.Parse(text, documentOptions: SettingsFile.Documents) as JsonObject;
            if (settings?[key] is not JsonObject servers)
                return Failed("entry", $"{file} has no \"{key}\". '{Product.Command} setup json --write {file}' adds it, or --key <name> says what this client calls it.");
            if (servers[Product.Command] is not JsonObject entry)
                return Failed("entry", $"\"{key}\" in {file} has no \"{Product.Command}\"{(servers.Count > 0 ? $", only {string.Join(", ", servers.Select(server => server.Key))}" : string.Empty)}. '{Product.Command} setup json --write {file}' adds it.");

            command = entry["command"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(command))
                return Failed("entry", "It has no \"command\".");
            string[] arguments = [.. (entry["args"] as JsonArray ?? []).Select(argument => argument!.GetValue<string>())];
            Say("entry", $"{command} {string.Join(' ', arguments)}");

            var began = Stopwatch.StartNew();
            using var patience = new CancellationTokenSource(Patience);
            await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
            {
                Command = command,
                Arguments = arguments,
                WorkingDirectory = entry["cwd"]?.GetValue<string>(),
                EnvironmentVariables = (entry["env"] as JsonObject)?.ToDictionary(variable => variable.Key, variable => variable.Value?.GetValue<string>()),
                StandardErrorLines = line =>
                {
                    lock (said)
                    {
                        said.Enqueue(line);
                        if (said.Count > 5)
                            said.Dequeue();
                    }
                }
            }), cancellationToken: patience.Token);
            var server = client.ServerInfo;
            Say("start", $"{server?.Title ?? server?.Name} {server?.Version} answered after {began.Elapsed.TotalSeconds:0.0} seconds.");

            var tools = await client.ListToolsAsync(cancellationToken: patience.Token);
            Say("tools", $"{tools.Count}. A client that allows each by name gets them from '{Product.Command} setup names'.");

            var answer = await client.CallToolAsync("project_open", new Dictionary<string, object?>(), cancellationToken: patience.Token);
            var summary = JsonNode.Parse(answer.Content.OfType<TextContentBlock>().First().Text)!["summary"]!.GetValue<string>();
            Say("call", $"project_open says: {summary}");
        }
        catch (JsonException problem)
        {
            return Failed("entry", $"{file} cannot be read as JSON: {problem.Message}");
        }
        catch (InvalidOperationException problem) when (command == null)
        {
            return Failed("entry", $"\"command\" has to be a text and \"args\" a list of texts: {problem.Message}");
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException && command == null)
        {
            return Failed("entry", problem.Message);
        }
        catch (Exception problem) when (problem is IOException or InvalidOperationException or McpException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            string last;
            lock (said)
                last = string.Join('\n', said);
            return Failed("start", (problem is OperationCanceledException ? $"No answer within {Patience.TotalSeconds:0} seconds." : problem.GetBaseException().Message)
                + (last.Length > 0 ? $"\n         It said: {last.Replace("\n", "\n                  ")}" : string.Empty) + Hint(command));
        }

        Console.WriteLine($"""

            What the client has to live with:
            time     A call answers within about 45 seconds, and up to 300 when the agent asks to wait that long.
            size     An answer has at most {Operation.MaxResultCharacters:N0} characters.
            pictures play_start, play_step and asset_add send PNG pictures beside the text, and the text says what
                     is in them, for a client that does not pass pictures on.
            rules    This check does not know the client's own rules, such as a list of allowed tools or a
                     shorter time limit. When everything here is ok and the client still refuses, look there.
            """);
        return 0;
    }

    private static string Hint(string? command) =>
        command is not null && (command.StartsWith('~') || command.Contains('$') || command.Contains('%'))
            ? "\n         A client starts this without a shell, so ~ and variables are not filled in. Write the complete path."
        : command is not null && !Path.IsPathFullyQualified(command)
            ? $"\n         A client may not know where to look for '{command}'. Write the complete path; '{Product.Command} setup json' prints it."
        : command is not null && !File.Exists(command) ? $"\n         There is no file {command}."
        : string.Empty;

    private static void Say(string what, string detail) => Console.WriteLine($"ok       {what}: {detail}");

    private static int Failed(string what, string detail)
    {
        Console.WriteLine($"missing  {what}: {detail}");
        return 1;
    }
}
