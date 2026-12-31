using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;

namespace GameEngine.Editor.Mcp;

// The server's operations as one command each: JSON in, JSON out, images as files. For shells,
// scripts and agents that have no MCP client.
internal static class OperationCommand
{
    private static readonly string[] NeedsNoProject = ["doctor", "engine_reference"];

    public static async Task<int> RunAsync(IReadOnlyList<string> words, IReadOnlyList<string> options)
    {
        // Whatever else writes to the console while an operation runs must not end up in the JSON.
        var output = Console.Out;
        Console.SetOut(Console.Error);

        using var stopping = new CancellationTokenSource();
        var stoppedBy = 0;
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, signal => Stop(signal, 130));
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal => Stop(signal, 143));

        try
        {
            var images = options.ValueOf("--images");
            var rest = new List<string>();
            for (var index = 0; index < options.Count; index += 2)
            {
                if (options[index] != "--images")
                    rest.AddRange(options.Skip(index).Take(2));
            }

            if (images != null)
                CheckWritable(images);
            if (words[0] == "operations")
            {
                output.WriteLine(List(words.ElementAtOrDefault(1)));
                return 0;
            }

            var (settings, project) = SessionArguments.Parse(NeedsNoProject.Contains(words[0]) ? WithAFolder(rest) : rest);
            await using var session = new EditorSession(settings);
            if (project != null)
                await session.OpenAsync(project);

            var operation = Find(OperationCatalog.For(session), words[0]);
            var result = await operation.InvokeAsync(ReadArguments(words.ElementAtOrDefault(1)), stopping.Token);

            // A job dies with this process, so there is nobody to come back and ask for it.
            while (result.Data["status"]?.GetValue<string>() == "running")
                result = await session.Jobs.WaitAsync(result.Data["job"]!.GetValue<string>(), null, 300, stopping.Token);

            if (result.Images.Count > 0)
                Save(result, operation.Name, images ?? Path.GetTempPath());

            output.WriteLine(result.ToJson());
            return result.Failed ? 1 : 0;
        }
        catch (OperationCanceledException) when (stoppedBy != 0)
        {
            return Fail("The command was stopped before it finished. What it had changed so far can be undone with undo.", stoppedBy);
        }
        catch (Exception problem)
        {
            if (problem is not OperationException || problem is UnexpectedException)
                Console.Error.WriteLine(problem is UnexpectedException unexpected ? unexpected.Detail : problem.ToString());
            return Fail(problem is OperationException ? problem.Message : $"{problem.GetType().Name}: {problem.Message}", 1);
        }

        int Fail(string message, int code)
        {
            output.WriteLine(new JsonObject { ["error"] = message }.ToJsonString(OperationJson.Options));
            return code;
        }

        void Stop(PosixSignalContext signal, int code)
        {
            signal.Cancel = true;
            stoppedBy = code;
            stopping.Cancel();
        }
    }

    /// <summary>Asking about the machine or the engine works without saying where the games are.</summary>
    internal static IReadOnlyList<string> WithAFolder(IReadOnlyList<string> options) => options.Contains("--projects")
        ? options
        : [.. options, "--projects", Path.Combine(Path.GetTempPath(), "game-editor-no-projects")];

    private static void CheckWritable(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.Create(Path.Combine(folder, "." + Guid.NewGuid().ToString("n")), 1, FileOptions.DeleteOnClose).Dispose();
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            throw new OperationException($"--images {folder} cannot be written to: {problem.Message}");
        }
    }

    // What was done stands even when a picture of it cannot be saved, so that is said beside it.
    private static void Save(OperationResult result, string operation, string folder)
    {
        var saved = new JsonArray();
        try
        {
            foreach (var image in result.Images)
            {
                var file = Path.GetFullPath(Path.Combine(folder, $"{operation}-{Guid.NewGuid().ToString("n")[..8]}{(image.MediaType == "image/png" ? ".png" : ".jpg")}"));
                File.WriteAllBytes(file, image.Bytes);
                saved.Add(new JsonObject { ["caption"] = image.Caption, ["file"] = file });
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            result.Data["imagesProblem"] = problem.Message;
        }

        result.Data["images"] = saved;
    }

    private static Dictionary<string, JsonElement> ReadArguments(string? given)
    {
        var text = given == "-" ? Console.In.ReadToEnd() : given;
        if (string.IsNullOrWhiteSpace(text))
            return [];

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(text) ?? [];
        }
        catch (JsonException problem)
        {
            throw new OperationException($"The arguments are not a JSON object: {problem.Message}");
        }
    }

    private static Operation Find(IReadOnlyList<Operation> operations, string name) =>
        operations.FirstOrDefault(operation => operation.Name == name)
        ?? throw new OperationException($"There is no operation '{name}'. Operations: {string.Join(", ", operations.Select(operation => operation.Name))}.");

    private static string List(string? name) => OperationCatalog.Describe(operations =>
    {
        object listed = name == null
            ? operations.Select(operation => new { operation.Name, operation.Facts.Title, operation.Facts.ReadOnly, operation.Facts.Destructive })
            : new { name, Find(operations, name).Description, arguments = Find(operations, name).Schema };
        return JsonSerializer.Serialize(listed, new JsonSerializerOptions(OperationJson.Options) { WriteIndented = true });
    });
}
