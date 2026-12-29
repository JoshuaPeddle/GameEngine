using System.Text;
using System.Text.Json;
using GameEngine.Editor.PlayWorker;

namespace GameEngine.Editor.Operations.Workspace;

public sealed record ActivityEvent(
    DateTimeOffset At, string Session, string Operation, bool Succeeded, string Summary, string[] Files);

// One line per operation, in the words a person would use. The editor shows it live, and it
// is what someone reads afterwards when nobody was watching.
public sealed class ActivityLog(ProjectState state, string session)
{
    private const long MaxBytes = 5 * 1024 * 1024;

    public void Record(string operation, bool succeeded, string summary, IReadOnlyList<string> files)
    {
        var line = JsonSerializer.Serialize(
            new ActivityEvent(DateTimeOffset.UtcNow, session, operation, succeeded, Shorten(summary), [.. files]),
            OperationJson.Options);

        try
        {
            if (File.Exists(state.Activity) && new FileInfo(state.Activity).Length > MaxBytes)
                File.Move(state.Activity, state.Activity + ".old", overwrite: true);

            using var stream = new FileStream(state.Activity, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            stream.Write(Encoding.UTF8.GetBytes(line + "\n"));
        }
        catch (IOException)
        {
            // The work itself has already succeeded; a full disk must not turn it into a failure.
        }
    }

    public IReadOnlyList<ActivityEvent> Recent(int count)
    {
        if (!File.Exists(state.Activity))
            return [];

        using var stream = new FileStream(state.Activity, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var last = new Queue<string>();
        while (reader.ReadLine() is { } line)
        {
            last.Enqueue(line);
            if (last.Count > count)
                last.Dequeue();
        }

        return [.. last.Select(Parse).OfType<ActivityEvent>()];
    }

    private static ActivityEvent? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<ActivityEvent>(line, OperationJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Shorten(string text) => Shortened.To(text, 400);
}
