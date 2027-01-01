using System.Runtime.InteropServices;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace GameEngine.Editor.Mcp;

// The operations as an MCP server on stdin and stdout.
internal static class ServerCommand
{
    public static async Task<int> RunAsync(IReadOnlyList<string> options)
    {
        // Only the protocol may reach stdout. The transport takes the stream itself, so anything
        // else that writes to the console ends up with the diagnostics.
        var log = Console.Error;
        Console.SetOut(log);

        using var stopping = new CancellationTokenSource();
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);

        try
        {
            var (settings, project) = SessionArguments.Parse(options);
            await using var session = new EditorSession(settings);
            if (project != null)
                await session.OpenAsync(project);

            var server = new McpServerOptions
            {
                ServerInfo = new Implementation
                {
                    Name = Product.Command + "-editor",
                    Title = Product.Name,
                    Version = Product.Version
                },
                ServerInstructions =
                    "Makes 2D games, from a new project to a tested package. Paths are relative to the open project. "
                    + "engine_reference 'overview' explains how a game is written for this engine, and 'look' how it is made to look good with entities, lights and painted scenery; read both before the first scene. "
                    + "play_start and play_step run the game without a window and return screenshots and state. "
                    + "Get a first version that can be played early, look at it, and improve it from there. "
                    + "Before you call a game done, play it as its player will: to the end and into a second round, with every key and touch it has, and show that its goal can be reached. "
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
    }
}
