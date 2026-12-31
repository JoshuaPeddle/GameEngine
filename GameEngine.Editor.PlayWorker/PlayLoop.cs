using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace GameEngine.Editor.PlayWorker;

internal static class PlayLoop
{
    public static int Run(string gameAssembly)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var log = new PlayLog();
        Console.SetOut(log);
        Console.SetError(log);
        Console.SetIn(TextReader.Null);

        var requests = new BlockingCollection<string>();

        // Read on its own thread so that losing the parent ends this process even while a
        // scene is stuck in a loop on the main one.
        new Thread(() =>
        {
            while (input.ReadLine() is { } line)
                requests.Add(line);
            Environment.Exit(0);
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
                if (request is { Operation: PlayRequest.Start, RealSaves: false } && !GameFolders.AreApart())
                    throw new PlayException("On this computer a game cannot be given save folders of its own, so it would read and change what "
                        + "its player has saved. Nothing was started. Another state folder may help: --state, or GAMEENGINE_STATE_FOLDER.");
                if (request.Operation == PlayRequest.Start)
                    session = PlaySession.Start(gameAssembly, request, log);

                response = (session ?? throw new PlayException("No scene has been started.")).Handle(request);
            }
            catch (PlayException problem)
            {
                response = new PlayResponse { Id = request.Id, Error = problem.Message };
            }
            catch (Exception exception)
            {
                response = new PlayResponse { Id = request.Id, Error = Explain(exception) };
            }

            output.WriteLine(PlayJson.LinePrefix + JsonSerializer.Serialize(response, PlayJson.Default.PlayResponse));
        }

        return 0;
    }

    private static string Explain(Exception exception)
    {
        // These two only say that something else went wrong.
        var cause = exception;
        while (cause is TargetInvocationException or TypeInitializationException && cause.InnerException is { } inner)
            cause = inner;
        return cause switch
        {
            // Versions are compared before a game is started, so this is an engine that says it is
            // newer than it is, such as one built from an old branch.
            MissingMethodException or MissingFieldException or TypeLoadException when cause.Message.Contains("GameEngine.Core") =>
                "The engine this game was made with lacks something that playing needs. "
                + "project_configure with {\"updateEngine\":true} moves the game to the engine of this program, and undo takes that back.",
            MissingMethodException or MissingFieldException or TypeLoadException or FileNotFoundException => $"The game could not be loaded: {cause.Message}",
            _ => $"{cause.GetType().Name}: {cause.Message}"
        };
    }
}

internal sealed class PlayException(string message) : Exception(message);

internal sealed class PlayLog : TextWriter
{
    private const int MaxLines = 200;
    private const int MaxLineLength = 500;

    private readonly Queue<string> _lines = new();
    private readonly StringBuilder _current = new();
    private int _cut;
    private int _dropped;

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        lock (_lines)
        {
            if (value == '\n')
                Flush(_current.ToString().TrimEnd('\r'));
            else if (_current.Length < MaxLineLength)
                _current.Append(value);
            else
                _cut++;
        }
    }

    public (string[] Lines, int Dropped) Take()
    {
        lock (_lines)
        {
            if (_current.Length > 0)
                Flush(_current.ToString());

            var taken = (_lines.ToArray(), _dropped);
            _lines.Clear();
            _dropped = 0;
            return taken;
        }
    }

    private void Flush(string line)
    {
        _current.Clear();
        _lines.Enqueue(_cut == 0 ? line : $"{line}... ({_cut} more characters)");
        _cut = 0;
        if (_lines.Count <= MaxLines)
            return;

        _lines.Dequeue();
        _dropped++;
    }
}
