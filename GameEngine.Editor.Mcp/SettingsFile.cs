using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameEngine.Editor.Mcp;

// Another program's settings, which its user also writes by hand. Only this server's own entry is
// touched: everything else keeps its order, its spacing and its comments.
internal static class SettingsFile
{
    public const string UsualKey = "mcpServers";

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonReaderOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private sealed record Entry(int Start, int End);

    private sealed record Found(int RootOpen, bool RootEmpty, int? ServersOpen, bool ServersEmpty, Entry? Own, int OwnValue);

    /// <summary>Where a file keeps its servers: under the usual name, or under "servers" when it does so already.</summary>
    public static string KeyIn(string text)
    {
        const string other = "servers";
        if (string.IsNullOrWhiteSpace(text) || JsonNode.Parse(text, documentOptions: Documents) is not JsonObject settings || settings.ContainsKey(UsualKey))
            return UsualKey;

        // Any program may have "servers" of another kind, so they have to look like these.
        return settings[other] is JsonObject servers && servers.Count > 0
            && servers.All(server => server.Value is JsonObject one && (one.ContainsKey("command") || one.ContainsKey("url"))) ? other : UsualKey;
    }

    public static bool Has(string text, string key, string name) =>
        !string.IsNullOrWhiteSpace(text) && Find(Encoding.UTF8.GetBytes(text), key, name).Own != null;

    /// <summary>The text with the entry in it, or null when it is there already.</summary>
    public static string? With(string text, string key, string name, JsonObject entry)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new JsonObject { [key] = new JsonObject { [name] = entry.DeepClone() } }.ToJsonString(Readable) + "\n";

        var bytes = Encoding.UTF8.GetBytes(text);
        var found = Find(bytes, key, name);
        var unit = Indent(text);
        string Value(int depth) => entry.ToJsonString(Readable).ReplaceLineEndings("\n" + string.Concat(Enumerable.Repeat(unit, depth)));
        string Quoted(string word) => JsonSerializer.Serialize(word, Readable);

        string changed;
        if (found.Own is { } own)
        {
            // Whoever uses the client may have added to the entry what only that client knows, such as a
            // list of allowed tools. So only what this program has to say is changed in it.
            if (bytes[found.OwnValue] != '{')
                changed = Splice(bytes, found.OwnValue, own.End, Value(2));
            else
            {
                changed = text;
                foreach (var (field, value) in entry.Reverse())
                    changed = SetField(changed, key, name, field, value!, unit);
                if (changed == text)
                    return null;
            }
        }
        else if (found.ServersOpen is { } open)
        {
            var place = AfterRemark(bytes, open);
            changed = Splice(bytes, place, place, $"\n{unit}{unit}{Quoted(name)}: {Value(2)}{(!found.ServersEmpty ? "," : Closes(bytes, place) ? $"\n{unit}" : string.Empty)}");
        }
        else
        {
            var place = AfterRemark(bytes, found.RootOpen);
            changed = Splice(bytes, place, place,
                $"\n{unit}{Quoted(key)}: {{\n{unit}{unit}{Quoted(name)}: {Value(2)}\n{unit}}}{(!found.RootEmpty ? "," : Closes(bytes, place) ? "\n" : string.Empty)}");
        }

        return Checked(text, changed, key, name, entry);
    }

    private static string SetField(string text, string key, string name, string field, JsonNode value, string unit)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var start = Find(bytes, key, name).OwnValue;
        var reader = new Utf8JsonReader(bytes.AsSpan(start), Lenient);
        reader.Read();
        var open = start + (int)reader.BytesConsumed;
        var isEmpty = true;
        var written = value.ToJsonString(Readable).ReplaceLineEndings("\n" + unit + unit + unit);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            isEmpty = false;
            var isWanted = reader.ValueTextEquals(field);
            reader.Read();
            var from = start + (int)reader.TokenStartIndex;
            reader.Skip();
            var to = start + (int)reader.BytesConsumed;
            if (isWanted)
                return JsonNode.DeepEquals(JsonNode.Parse(bytes.AsSpan(from, to - from), documentOptions: Documents), value) ? text : Splice(bytes, from, to, written);
        }

        var place = AfterRemark(bytes, open);
        return Splice(bytes, place, place, $"\n{unit}{unit}{unit}{JsonSerializer.Serialize(field, Readable)}: {written}"
            + (!isEmpty ? "," : Closes(bytes, place) ? $"\n{unit}{unit}" : string.Empty));
    }

    /// <summary>The text without the entry, or null when it has none.</summary>
    public static string? Without(string text, string key, string name)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var bytes = Encoding.UTF8.GetBytes(text);
        if (Find(bytes, key, name).Own is not { } own)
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

        return Checked(text, Splice(bytes, start, end, string.Empty), key, name, null);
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

    public static JsonDocumentOptions Documents => new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static Found Find(byte[] bytes, string key, string name)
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
            var isServers = reader.ValueTextEquals(key);
            reader.Read();
            if (!isServers)
            {
                reader.Skip();
                continue;
            }

            if (reader.TokenType != JsonTokenType.StartObject || serversOpen != null)
                throw new JsonException($"it does not hold one object of servers under \"{key}\"");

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

    // A remark behind an opening bracket belongs to it and stays there.
    private static int AfterRemark(byte[] bytes, int open)
    {
        var end = Array.IndexOf(bytes, (byte)'\n', open);
        if (end < 0)
            return open;
        if (end > open && bytes[end - 1] == '\r')
            end--;
        return Encoding.UTF8.GetString(bytes.AsSpan(open, end - open)).TrimStart().StartsWith("//", StringComparison.Ordinal) ? end : open;
    }

    // Whether the closing bracket follows on the same line, and has to be moved to one of its own.
    private static bool Closes(byte[] bytes, int place)
    {
        while (place < bytes.Length && bytes[place] is (byte)' ' or (byte)'\t')
            place++;
        return place < bytes.Length && bytes[place] is not ((byte)'\r' or (byte)'\n');
    }

    private static string Splice(byte[] bytes, int start, int end, string text) =>
        Encoding.UTF8.GetString(bytes.AsSpan(0, start)) + text + Encoding.UTF8.GetString(bytes.AsSpan(end));

    // Rather nothing than a file that its program no longer reads, or reads differently.
    private static string Checked(string before, string after, string key, string name, JsonObject? entry)
    {
        var expected = JsonNode.Parse(before, documentOptions: Documents)!.AsObject();
        if (expected[key] == null && entry != null)
            expected[key] = new JsonObject();
        if (entry != null && expected[key]!.AsObject()[name] is JsonObject there)
        {
            foreach (var (field, value) in entry)
                there[field] = value?.DeepClone();
        }
        else if (entry != null)
            expected[key]!.AsObject()[name] = entry.DeepClone();
        else
            expected[key]!.AsObject().Remove(name);

        if (!JsonNode.DeepEquals(expected, JsonNode.Parse(after, documentOptions: Documents)) || (IsStrict(before) && !IsStrict(after)))
            throw new JsonException("its layout is too unusual to change safely");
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
