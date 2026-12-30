using System.Reflection;
using System.Runtime.InteropServices;
using GameEngine.Editor.Mcp;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

if (args.Contains("--help"))
{
    Console.WriteLine($"""
        GameEngine editor MCP server. Speaks the Model Context Protocol on stdin and stdout.

        usage: GameEngine.Editor.Mcp --projects <folder> [options]

        {SessionArguments.Usage}
          --list-tools                Print the names of the tools, one per line, and stop.
          --help                      Show this.
        """);
    return 0;
}

if (args.Contains("--list-tools"))
{
    Console.WriteLine(OperationCatalog.Describe(operations => string.Join('\n', operations.Select(operation => operation.Name))));
    return 0;
}

// Only the protocol may reach stdout. The transport takes the stream itself, so anything
// else that writes to the console ends up with the diagnostics.
var log = Console.Error;
Console.SetOut(log);

using var stopping = new CancellationTokenSource();
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);

try
{
    var (options, project) = SessionArguments.Parse(args);
    await using var session = new EditorSession(options);
    if (project != null)
        await session.OpenAsync(project);

    var server = new McpServerOptions
    {
        ServerInfo = new Implementation
        {
            Name = "gameengine-editor",
            Title = "GameEngine editor",
            Version = typeof(OperationTool).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0"
        },
        ServerInstructions =
            "Makes 2D games with GameEngine, from a new project to a tested game. Paths are relative to the open project. "
            + "engine_reference 'overview' explains how a game is written for this engine. "
            + "play_start and play_step run the game without a window and return screenshots and state. "
            + "Every change to a project can be undone. Builds and tests that take long answer with a job id for job_wait.",
        ToolCollection = []
    };

    foreach (var operation in OperationCatalog.For(session))
        server.ToolCollection.Add(new OperationTool(operation, log));

    await using var transport = new StdioServerTransport(server);
    await using var running = McpServer.Create(transport, server);
    await running.RunAsync(stopping.Token);
    return 0;
}
catch (OperationException problem)
{
    await log.WriteLineAsync(problem.Message);
    return 1;
}
catch (OperationCanceledException) when (stopping.IsCancellationRequested)
{
    return 0;
}

void Stop(PosixSignalContext signal)
{
    signal.Cancel = true;
    stopping.Cancel();
}
