namespace GameEngine.Editor.Mcp;

internal static class Arguments
{
    private static readonly string[] Alone = ["--help", "--version", "--list-tools", "--replace"];

    /// <summary>Takes the options, each with its value, from between the words around them.</summary>
    public static (IReadOnlyList<string> Words, IReadOnlyList<string> Options) Split(string[] arguments)
    {
        var words = new List<string>();
        var options = new List<string>();
        for (var index = 0; index < arguments.Length; index++)
        {
            if (!arguments[index].StartsWith("--", StringComparison.Ordinal))
            {
                words.Add(arguments[index]);
                continue;
            }

            options.Add(arguments[index]);
            var optionalValue = arguments[index] is "--write" or "--remove" && (index + 1 == arguments.Length || arguments[index + 1].StartsWith("--", StringComparison.Ordinal));
            if (!Alone.Contains(arguments[index]) && !optionalValue && index + 1 < arguments.Length)
                options.Add(arguments[++index]);
        }

        return (words, options);
    }

    public static string? ValueOf(this IReadOnlyList<string> options, string name)
    {
        for (var index = 0; index + 1 < options.Count; index++)
        {
            if (options[index] == name && !options[index + 1].StartsWith("--", StringComparison.Ordinal))
                return options[index + 1];
        }

        return null;
    }
}
