using System.Text.Json;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;

// The editor's operations as one command each: JSON in, JSON out, images as files. For shells,
// scripts and agents that have no MCP client.
const string Usage = $$"""
    usage: GameEngine.Editor.Cli --projects <folder> [options] <operation> [arguments as JSON, or - to read them from stdin]
           GameEngine.Editor.Cli operations [name]     list the operations, or show one with its arguments

    {{SessionArguments.Usage}}
      --images <folder>           Save screenshots and pictures here. Defaults to the temporary folder.

    Each command is a session of its own, so name the project with --project. A running game does not
    outlive its command: give play_start its steps, and continue with "recording": "last".
    Prints one JSON object. Exits with 0, or with 1 and an "error" when the operation was refused.
    """;

if (args.Length == 0 || args.Contains("--help"))
{
    Console.WriteLine(Usage);
    return args.Length == 0 ? 2 : 0;
}

// Whatever else writes to the console while an operation runs must not end up in the JSON.
var output = Console.Out;
Console.SetOut(Console.Error);

using var stopping = new CancellationTokenSource();
Console.CancelKeyPress += (_, signal) =>
{
    signal.Cancel = true;
    stopping.Cancel();
};

try
{
    var options = new List<string>();
    var images = Path.GetTempPath();
    var index = 0;
    for (; index < args.Length && args[index].StartsWith("--", StringComparison.Ordinal); index += 2)
    {
        if (args[index] == "--images" && index + 1 < args.Length)
            images = args[index + 1];
        else
            options.AddRange(args.Skip(index).Take(2));
    }

    if (index >= args.Length)
        throw new OperationException("Name an operation. 'operations' lists them.");

    if (args[index] == "operations")
    {
        output.WriteLine(List(args.ElementAtOrDefault(index + 1)));
        return 0;
    }

    var (settings, project) = SessionArguments.Parse(options);
    await using var session = new EditorSession(settings);
    if (project != null)
        await session.OpenAsync(project);

    var operation = Find(OperationCatalog.For(session), args[index]);
    var result = await operation.InvokeAsync(ReadArguments(args.ElementAtOrDefault(index + 1)), stopping.Token);

    // A job dies with this process, so there is nobody to come back and ask for it.
    while (result.Data["status"]?.GetValue<string>() == "running")
        result = await session.Jobs.WaitAsync(result.Data["job"]!.GetValue<string>(), null, 300, stopping.Token);

    if (result.Images.Count > 0)
    {
        Directory.CreateDirectory(images);
        var saved = new JsonArray();
        foreach (var image in result.Images)
        {
            var file = Path.GetFullPath(Path.Combine(images, $"{operation.Name}-{Guid.NewGuid().ToString("n")[..8]}{(image.MediaType == "image/png" ? ".png" : ".jpg")}"));
            await File.WriteAllBytesAsync(file, image.Bytes);
            saved.Add(new JsonObject { ["caption"] = image.Caption, ["file"] = file });
        }

        result.Data["images"] = saved;
    }

    output.WriteLine(result.ToJson());
    return 0;
}
catch (OperationException problem)
{
    output.WriteLine(new JsonObject { ["error"] = problem.Message }.ToJsonString(OperationJson.Options));
    return 1;
}
catch (OperationCanceledException)
{
    return 130;
}

static Dictionary<string, JsonElement> ReadArguments(string? given)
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

static Operation Find(IReadOnlyList<Operation> operations, string name) =>
    operations.FirstOrDefault(operation => operation.Name == name)
    ?? throw new OperationException($"There is no operation '{name}'. Operations: {string.Join(", ", operations.Select(operation => operation.Name))}.");

static string List(string? name)
{
    var nowhere = Directory.CreateTempSubdirectory("gameengine-");
    try
    {
        var operations = OperationCatalog.For(new EditorSession(new EditorSessionOptions { ProjectsFolder = nowhere.FullName, StateFolder = nowhere.FullName }));
        object listed = name == null
            ? operations.Select(operation => new { operation.Name, operation.Facts.Title, operation.Facts.ReadOnly, operation.Facts.Destructive })
            : new { name, Find(operations, name).Description, arguments = Find(operations, name).Schema };
        return JsonSerializer.Serialize(listed, new JsonSerializerOptions(OperationJson.Options) { WriteIndented = true });
    }
    finally
    {
        nowhere.Delete(recursive: true);
    }
}
