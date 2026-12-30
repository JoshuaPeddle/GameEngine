using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameEngine.Editor.Mcp;

// Another program's settings, which its user also writes by hand. Only this server's own entry is
// touched: everything else keeps its order, its spacing and its comments.
internal static class SettingsFile
{
    private const string Servers = "mcpServers";

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonReaderOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private sealed record Entry(int Start, int End);

    private sealed record Found(int RootOpen, bool RootEmpty, int? ServersOpen, bool ServersEmpty, Entry? Own, int OwnValue);

    /// <summary>The text with the entry in it, or null when it is there already.</summary>
    public static string? With(string text, string name, JsonObject entry)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new JsonObject { [Servers] = new JsonObject { [name] = entry.DeepClone() } }.ToJsonString(Readable) + "\n";

        var bytes = Encoding.UTF8.GetBytes(text);
        var found = Find(bytes, name);
        var unit = Indent(text);
        string Value(int depth) => entry.ToJsonString(Readable).ReplaceLineEndings("\n" + string.Concat(Enumerable.Repeat(unit, depth)));
        var key = JsonSerializer.Serialize(name, Readable);

        string changed;
        if (found.Own is { } own)
        {
            if (JsonNode.DeepEquals(JsonNode.Parse(bytes.AsSpan(found.OwnValue, own.End - found.OwnValue), documentOptions: Documents), entry))
                return null;
            changed = Splice(bytes, found.OwnValue, own.End, Value(2));
        }
        else if (found.ServersOpen is { } open)
            changed = Splice(bytes, open, open, $"\n{unit}{unit}{key}: {Value(2)}{(found.ServersEmpty ? $"\n{unit}" : ",")}");
        else
            changed = Splice(bytes, found.RootOpen, found.RootOpen,
                $"\n{unit}\"{Servers}\": {{\n{unit}{unit}{key}: {Value(2)}\n{unit}}}{(found.RootEmpty ? "\n" : ",")}");

        return Checked(text, changed, name, entry);
    }

    /// <summary>The text without the entry, or null when it has none.</summary>
    public static string? Without(string text, string name)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var bytes = Encoding.UTF8.GetBytes(text);
        if (Find(bytes, name).Own is not { } own)
            return null;

        // Its comma goes with it: the one after it, or before it when it is the last.
        var (start, end) = (own.Start, own.End);
        var after = end;
        while (after < bytes.Length && char.IsWhiteSpace((char)bytes[after]))
            after++;
        var before = start - 1;
        while (before >= 0 && char.IsWhiteSpace((char)bytes[before]))
            before--;
        if (after < bytes.Length && bytes[after] == ',')
            (start, end) = (before + 1, after + 1);
        else
            start = before >= 0 && bytes[before] == ',' ? before : before + 1;

        return Checked(text, Splice(bytes, start, end, string.Empty), name, null);
    }

    /// <summary>Replaces a file in one step, so that no other program ever reads half of it.</summary>
    public static void Write(string file, string text, bool withMark)
    {
        // Settings are often a link into a folder that is kept under version control.
        var target = File.ResolveLinkTarget(file, returnFinalTarget: true)?.FullName ?? Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var fresh = $"{target}.{Guid.NewGuid():N}.new";
        try
        {
            File.WriteAllText(fresh, text, new UTF8Encoding(withMark));
            if (File.Exists(target) && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(fresh, File.GetUnixFileMode(target));
            File.Move(fresh, target, overwrite: true);
        }
        finally
        {
            File.Delete(fresh);
        }
    }

    private static JsonDocumentOptions Documents => new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static Found Find(byte[] bytes, string name)
    {
        var reader = new Utf8JsonReader(bytes, Lenient);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("it does not hold a JSON object");

        var rootOpen = (int)reader.BytesConsumed;
        var (rootEmpty, serversEmpty, ownValue) = (true, true, 0);
        int? serversOpen = null;
        Entry? own = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            rootEmpty = false;
            var isServers = reader.ValueTextEquals(Servers);
            reader.Read();
            if (!isServers)
            {
                reader.Skip();
                continue;
            }

            if (reader.TokenType != JsonTokenType.StartObject || serversOpen != null)
                throw new JsonException($"it does not hold one object of servers under \"{Servers}\"");

            serversOpen = (int)reader.BytesConsumed;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                serversEmpty = false;
                var (isOwn, start) = (reader.ValueTextEquals(name), (int)reader.TokenStartIndex);
                reader.Read();
                var value = (int)reader.TokenStartIndex;
                reader.Skip();
                if (!isOwn)
                    continue;
                if (own != null)
                    throw new JsonException($"it has more than one \"{name}\"");
                (own, ownValue) = (new Entry(start, (int)reader.BytesConsumed), value);
            }
        }

        // Anything after the object is refused here.
        while (reader.Read())
        {
        }

        return new Found(rootOpen, rootEmpty, serversOpen, serversEmpty, own, ownValue);
    }

    private static string Splice(byte[] bytes, int start, int end, string text) =>
        Encoding.UTF8.GetString(bytes.AsSpan(0, start)) + text + Encoding.UTF8.GetString(bytes.AsSpan(end));

    // Rather nothing than a file that its program no longer reads, or reads differently.
    private static string Checked(string before, string after, string name, JsonObject? entry)
    {
        var expected = JsonNode.Parse(before, documentOptions: Documents)!.AsObject();
        if (expected[Servers] == null && entry != null)
            expected[Servers] = new JsonObject();
        if (entry != null)
            expected[Servers]!.AsObject()[name] = entry.DeepClone();
        else
            expected[Servers]!.AsObject().Remove(name);

        if (!JsonNode.DeepEquals(expected, JsonNode.Parse(after, documentOptions: Documents)) || (IsStrict(before) && !IsStrict(after)))
            throw new JsonException("its layout is too unusual to change safely. Add the entry by hand");
        return before.Contains("\r\n") ? after.ReplaceLineEndings("\r\n") : after;
    }

    private static bool IsStrict(string text)
    {
        try
        {
            JsonNode.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // As the file does it, from its first indented line.
    private static string Indent(string text)
    {
        var line = text.Split('\n').FirstOrDefault(line => line.Length > 0 && line[0] is ' ' or '\t' && line.TrimStart().StartsWith('"'));
        return line == null ? "  " : line[..^line.TrimStart().Length];
    }
}
