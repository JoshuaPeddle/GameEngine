using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace GameEngine.Editor.Graph.Worker;

public static class PlayLoop
{
    private const int MaxLogLines = 50;

    public static int Run(string gameAssembly)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var printed = new StringWriter();
        var log = TextWriter.Synchronized(printed);
        Console.SetOut(log);
        Console.SetError(log);
        Console.SetIn(TextReader.Null);

        var requests = new BlockingCollection<string>();
        // On its own thread, so that this process ends with its owner even while the game is
        // stuck. Killed rather than exited: the game's own exit handlers must not hold it up.
        new Thread(() =>
        {
            try { while (input.ReadLine() is { } line) requests.Add(line); }
            catch (IOException) { }
            Process.GetCurrentProcess().Kill();
        })
        { IsBackground = true, Name = "play-requests" }.Start();

        PlaySession? session = null;
        foreach (var line in requests.GetConsumingEnumerable())
        {
            var request = JsonSerializer.Deserialize(line, PlayJson.Default.PlayRequest)!;
            PlayResponse response;
            try
            {
                // Before anything of the game is loaded: a constructor can already write a file.
                if (request is { Operation: PlayRequest.Start, AllowRealSaves: false } && !GameEngine.Editor.PlayWorker.GameFolders.AreApart())
                {
                    output.WriteLine(PlayJson.LinePrefix + JsonSerializer.Serialize(new PlayResponse { Id = request.Id, WouldUseRealFiles = true }, PlayJson.Default.PlayResponse));
                    continue;
                }
                if (request.Operation == PlayRequest.Start) session = PlaySession.Start(gameAssembly, request);
                response = (session ?? throw new InvalidOperationException("No scene has been started.")).Handle(request);
            }
            catch (Exception problem) { response = new PlayResponse { Id = request.Id, Error = Explain(problem) }; }

            lock (log)
            {
                if (printed.GetStringBuilder().Length > 0)
                {
                    response.Log = printed.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(MaxLogLines).ToArray();
                    printed.GetStringBuilder().Clear();
                }
            }
            output.WriteLine(PlayJson.LinePrefix + JsonSerializer.Serialize(response, PlayJson.Default.PlayResponse));
        }
        return 0;
    }

    private static string Explain(Exception problem)
    {
        while (problem is TargetInvocationException { InnerException: { } inner }) problem = inner;
        return $"{problem.GetType().Name}: {problem.Message}";
    }
}
