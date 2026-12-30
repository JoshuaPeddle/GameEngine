using System.Text.Json.Nodes;

namespace GameEngine.Editor.Operations.Workspace;

/// <summary>What opens a keystore. Held only for as long as one tool needs it.</summary>
public sealed record SigningKey(string Keystore, string StorePassword, string Alias, string KeyPassword)
{
    // A record prints its values, which these must never do.
    public override string ToString() => $"key '{Alias}'";
}

// The user's signing files, in the keystore.properties form that Google's own guide describes.
// They are named when the server starts and read only when something is signed, so that no
// password lies about in an environment while a project is being built. That narrows the
// opening and does not close it: a build runs with the user's rights, and whatever the user can
// read, it can read. A project nobody trusts belongs in a container that has no keys in it.
public sealed class SigningFiles
{
    private const int ShortestHidden = 4;

    public static readonly SigningFiles None = new([], null);

    private readonly Dictionary<string, string> _files = [];

    public SigningFiles(IEnumerable<string> files, ConfinedFolder? projects)
    {
        foreach (var file in files)
        {
            if (!File.Exists(file))
                throw new OperationException($"The signing file '{file}' does not exist.");
            if (projects?.Contains(file) == true)
                throw new OperationException($"The signing file '{file}' is in the projects folder, where every project could read it. Keep it somewhere else.");
            RequireOwnerOnly(file);

            var name = Path.GetFileNameWithoutExtension(file);
            if (!_files.TryAdd(name, file))
                throw new OperationException($"There are two signing files called '{name}'. Their names choose the key, so they have to differ.");
        }
    }

    public IReadOnlyCollection<string> Names => _files.Keys;

    public SigningKey Open(string name)
    {
        if (!_files.TryGetValue(name, out var file))
            throw new OperationException(_files.Count == 0
                ? "No signing file is set up. The user makes one with storeFile, storePassword, keyAlias and keyPassword, one 'name=value' per line, that only they can read, "
                    + "and starts the server with --signing-file and its path. Never ask for the passwords themselves."
                : $"There is no signing file called '{name}'. There is: {string.Join(", ", Names)}.");

        RequireOwnerOnly(file);
        var values = Read(file);
        string Need(string key) => values.TryGetValue(key, out var value) && value.Length > 0
            ? value
            : throw new OperationException($"The signing file '{name}' has no {key}. It needs storeFile, storePassword and keyAlias, and keyPassword if that differs.");

        var keystore = Path.GetFullPath(Need("storeFile"), Path.GetDirectoryName(Path.GetFullPath(file))!);
        if (!File.Exists(keystore))
            throw new OperationException($"The keystore that the signing file '{name}' names as storeFile does not exist.");
        return new SigningKey(keystore, Need("storePassword"), Need("keyAlias"), values.GetValueOrDefault("keyPassword") is { Length: > 0 } own ? own : Need("storePassword"));
    }

    /// <summary>
    /// The second layer: nothing should print a password, and if something does as it stands, it
    /// stops here. Something that sets out to disguise one gets past this.
    /// </summary>
    public string Hide(string text) => Hide(text, Passwords());

    public JsonObject Hide(JsonObject data)
    {
        var passwords = Passwords();
        if (passwords.Length > 0)
            HideIn(data, passwords);
        return data;
    }

    private string[] Passwords()
    {
        var passwords = new List<string>();
        foreach (var file in _files.Values)
        {
            try
            {
                passwords.AddRange(Read(file).Where(value => value.Key.EndsWith("Password", StringComparison.Ordinal)).Select(value => value.Value));
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
                // Gone since the start. There is nothing in it to hide, then.
            }
        }

        return [.. passwords.Where(password => password.Length >= ShortestHidden).Distinct().OrderByDescending(password => password.Length)];
    }

    private static Dictionary<string, string> Read(string file)
    {
        var values = new Dictionary<string, string>();
        foreach (var line in File.ReadAllLines(file))
        {
            var split = line.IndexOf('=');
            if (split > 0 && !line.TrimStart().StartsWith('#'))
                values[line[..split].Trim()] = line[(split + 1)..].Trim();
        }

        return values;
    }

    private static void RequireOwnerOnly(string file)
    {
        const UnixFileMode others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;
        if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(file) & others) != 0)
            throw new OperationException($"Others can read or change the signing file '{file}'. Take that away with: chmod 600 '{file}'");
    }

    private static string Hide(string text, string[] passwords)
    {
        foreach (var password in passwords)
            text = text.Replace(password, "[password]", StringComparison.Ordinal);
        return text;
    }

    private static void HideIn(JsonNode node, string[] passwords)
    {
        string? Hidden(JsonNode? value) =>
            value is JsonValue plain && plain.TryGetValue<string>(out var text) && Hide(text, passwords) is var hidden && hidden != text ? hidden : null;

        switch (node)
        {
            case JsonObject properties:
                foreach (var (name, value) in properties.ToArray())
                {
                    if (Hidden(value) is { } hidden)
                        properties[name] = hidden;
                    else if (value != null)
                        HideIn(value, passwords);
                }

                break;
            case JsonArray items:
                for (var index = 0; index < items.Count; index++)
                {
                    if (Hidden(items[index]) is { } hidden)
                        items[index] = hidden;
                    else if (items[index] is { } item)
                        HideIn(item, passwords);
                }

                break;
        }
    }
}
