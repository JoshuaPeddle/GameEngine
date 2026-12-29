using System.Text.Json.Nodes;

namespace GameEngine.Editor.Operations.Workspace;

// The variables the user declared for signing when starting the server, and the only ones a
// caller may name. Without that list, a caller could have any variable of the user read by
// calling it a password.
public sealed class Secrets(IReadOnlyCollection<string> declared)
{
    private const int ShortestHidden = 4;

    public static readonly Secrets None = new([]);

    public string Value(string variable)
    {
        if (!declared.Contains(variable))
            throw new OperationException(
                $"{variable} was not declared for signing. The user has to start the server with --signing-variable {variable}. "
                + (declared.Count == 0 ? "None is declared." : $"Declared: {string.Join(", ", declared)}."));

        return Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value
            ? value
            : throw new OperationException($"The environment variable {variable} is empty or not set for this server. Set it where the client starts the server; never pass the value itself.");
    }

    /// <summary>
    /// The second layer: nothing should print these values, and if something does they stop here.
    /// </summary>
    public string Hide(string text)
    {
        foreach (var (name, value) in Values())
            text = text.Replace(value, $"[{name}]", StringComparison.Ordinal);
        return text;
    }

    public JsonObject Hide(JsonObject data)
    {
        if (Values().Any())
            HideIn(data);
        return data;
    }

    private IEnumerable<(string Name, string Value)> Values() => declared
        .Select(name => (name, Environment.GetEnvironmentVariable(name) ?? string.Empty))
        .Where(secret => secret.Item2.Length >= ShortestHidden)
        .OrderByDescending(secret => secret.Item2.Length);

    private void HideIn(JsonNode node)
    {
        switch (node)
        {
            case JsonObject properties:
                foreach (var (name, value) in properties.ToArray())
                {
                    if (Hidden(value) is { } hidden)
                        properties[name] = hidden;
                    else if (value != null)
                        HideIn(value);
                }

                break;
            case JsonArray items:
                for (var index = 0; index < items.Count; index++)
                {
                    if (Hidden(items[index]) is { } hidden)
                        items[index] = hidden;
                    else if (items[index] is { } item)
                        HideIn(item);
                }

                break;
        }
    }

    private string? Hidden(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && Hide(text) is var hidden && hidden != text ? hidden : null;
}
