using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace GameEngine.Editor.Mcp.Tests;

// The real server in its own process, spoken to over the real protocol.
public sealed class EditorServer : IAsyncDisposable
{
    private static readonly Lazy<Task<string>> Packages = new(PackEngineAsync);

    public static Task<string> PackagesAsync() => Packages.Value;

    private readonly McpClient _client;

    private EditorServer(McpClient client) => _client = client;

    public static string Assembly => Path.Combine(AppContext.BaseDirectory, "GameEngine.Editor.Mcp.dll");

    public static async Task<EditorServer> StartAsync(
        string projects, string state, IDictionary<string, string?>? environment = null, params string[] more)
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "gameengine-editor",
            Command = "dotnet",
            Arguments = [Assembly, "mcp", "--projects", projects, "--state", state, "--engine-packages", await Packages.Value, .. more],
            EnvironmentVariables = environment ?? new Dictionary<string, string?>(),
            StandardErrorLines = line => TestContext.Progress.WriteLine($"server: {line}")
        });

        return new EditorServer(await McpClient.CreateAsync(transport));
    }

    public McpClient Client => _client;

    public async Task<CallToolResult> CallAsync(string tool, object arguments, CancellationToken cancellation = default) =>
        await _client.CallToolAsync(new CallToolRequestParams
        {
            Name = tool,
            Arguments = JsonSerializer.SerializeToElement(arguments).EnumerateObject()
                .ToDictionary(property => property.Name, property => property.Value)
        }, cancellation);

    /// <summary>Calls a tool that has to succeed, waiting for its job if it becomes one.</summary>
    public async Task<JsonObject> DoAsync(string tool, object arguments)
    {
        var result = await CallAsync(tool, arguments);
        var answer = Json(result, tool);
        while (answer["status"]?.GetValue<string>() == "running")
            answer = Json(await CallAsync("job_wait", new { job = answer["job"]!.GetValue<string>() }), tool);
        return answer;
    }

    public async Task<string> FailAsync(string tool, object arguments)
    {
        var result = await CallAsync(tool, arguments);
        Assert.That(result.IsError, Is.True, $"{tool} should have been refused, but answered {TextOf(result)}");
        return TextOf(result);
    }

    public static string TextOf(CallToolResult result) => result.Content.OfType<TextContentBlock>().First().Text;

    private static JsonObject Json(CallToolResult result, string tool)
    {
        Assert.That(result.IsError, Is.Not.True, $"{tool}: {TextOf(result)}");
        return JsonNode.Parse(TextOf(result))!.AsObject();
    }

    public ValueTask DisposeAsync() => _client.DisposeAsync();

    // A generated game restores the engine as packages, so there have to be some made from
    // this very source. CI can hand over the ones it already packed.
    private static async Task<string> PackEngineAsync()
    {
        if (Environment.GetEnvironmentVariable("GAMEENGINE_PACKAGES") is { Length: > 0 } packed)
            return packed;

        var facts = typeof(EditorServer).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToDictionary(fact => fact.Key, fact => fact.Value!);
        var folder = Directory.CreateTempSubdirectory("ge-mcp-packages-").FullName;
        var version = $"0.1.0-test.{DateTime.UtcNow:yyyyMMddHHmmss}";

        foreach (var project in new[]
                 {
                     "GameEngine.Core", "GameEngine.Audio.Sdl", "GameEngine.UI.Avalonia",
                     "GameEngine.Runner.Avalonia/GameEngine.Runner.Avalonia", "templates/GameEngine.Templates.csproj"
                 })
        {
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, WorkingDirectory = facts["RepositoryRoot"] };
            foreach (var argument in new[]
                     {
                         "pack", project, "-c", facts["Configuration"], "-nologo", "-v", "quiet",
                         $"-p:PackageVersion={version}", "-p:IncludeSymbols=false", "-o", folder
                     })
                start.ArgumentList.Add(argument);

            using var pack = Process.Start(start)!;
            var output = await pack.StandardOutput.ReadToEndAsync();
            await pack.WaitForExitAsync();
            Assert.That(pack.ExitCode, Is.Zero, output);
        }

        return folder;
    }
}
