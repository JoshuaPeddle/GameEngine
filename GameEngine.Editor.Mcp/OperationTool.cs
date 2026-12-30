using System.Text.Json;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace GameEngine.Editor.Mcp;

// One operation as an MCP tool. Everything the tool does is the operation's; this only
// translates between the two vocabularies.
internal sealed class OperationTool(Operation operation, TextWriter log) : McpServerTool
{
    public override Tool ProtocolTool { get; } = new()
    {
        Name = operation.Name,
        Title = operation.Facts.Title,
        Description = operation.Description,
        InputSchema = JsonSerializer.SerializeToElement(operation.Schema),
        Annotations = new ToolAnnotations
        {
            Title = operation.Facts.Title,
            ReadOnlyHint = operation.Facts.ReadOnly,
            DestructiveHint = operation.Facts.Destructive,
            IdempotentHint = operation.Facts.Idempotent,
            OpenWorldHint = operation.Facts.OpenWorld
        }
    };

    public override IReadOnlyList<object> Metadata => [];

    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
    {
        var arguments = request.Params?.Arguments?.ToDictionary(argument => argument.Key, argument => argument.Value) ?? [];
        try
        {
            var result = await operation.InvokeAsync(arguments, cancellationToken);
            return new CallToolResult { Content = [Text(result.ToJson()), .. result.Images.SelectMany(Show)] };
        }
        catch (OperationException problem)
        {
            return Failed(problem.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await log.WriteLineAsync($"{operation.Name} failed: {exception}");
            return Failed($"{operation.Name} failed unexpectedly: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static IEnumerable<ContentBlock> Show(OperationImage image) =>
        [Text(image.Caption), ImageContentBlock.FromBytes(image.Bytes, image.MediaType)];

    private static CallToolResult Failed(string message) => new() { IsError = true, Content = [Text(message)] };

    private static TextContentBlock Text(string text) => new() { Text = text };
}
