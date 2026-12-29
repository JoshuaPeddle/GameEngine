using System.Text;

namespace GameEngine.Analyzers;

// A compiler plug-in cannot count on a JSON library being there to load, and the names in two
// small file formats are all that is needed. Objects become dictionaries, arrays become lists,
// strings stay strings and every other value is null.
internal sealed class JsonNames
{
    private readonly string text;
    private int position;

    private JsonNames(string text) => this.text = text;

    public static Dictionary<string, object?>? ReadObject(string text)
    {
        try { return new JsonNames(text).ReadValue(0) as Dictionary<string, object?>; }
        catch (FormatException) { return null; }
    }

    private object? ReadValue(int depth)
    {
        if (depth > 64) throw new FormatException();
        switch (Peek())
        {
            case '{':
                var members = new Dictionary<string, object?>(StringComparer.Ordinal);
                position++;
                while (Peek() != '}')
                {
                    string name = ReadString();
                    Take(':');
                    members[name] = ReadValue(depth + 1);
                    if (Peek() == ',') position++;
                }

                position++;
                return members;
            case '[':
                var items = new List<object?>();
                position++;
                while (Peek() != ']')
                {
                    items.Add(ReadValue(depth + 1));
                    if (Peek() == ',') position++;
                }

                position++;
                return items;
            case '"':
                return ReadString();
            default:
                int began = position;
                while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] is '-' or '+' or '.')) position++;
                if (position == began) throw new FormatException();
                return null;
        }
    }

    private string ReadString()
    {
        Take('"');
        var value = new StringBuilder();
        while (position < text.Length && text[position] != '"')
        {
            char next = text[position++];
            if (next != '\\')
            {
                value.Append(next);
                continue;
            }

            if (position >= text.Length) throw new FormatException();
            char escaped = text[position++];
            if (escaped == 'u')
            {
                if (position + 4 > text.Length) throw new FormatException();
                value.Append((char)Convert.ToInt32(text.Substring(position, 4), 16));
                position += 4;
                continue;
            }

            value.Append(escaped switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', _ => escaped });
        }

        Take('"');
        return value.ToString();
    }

    private void Take(char expected)
    {
        if (Peek() != expected) throw new FormatException();
        position++;
    }

    private char Peek()
    {
        while (position < text.Length)
        {
            if (char.IsWhiteSpace(text[position]) || text[position] == '\uFEFF') position++;
            else if (Follows("//")) SkipPast("\n");
            else if (Follows("/*")) SkipPast("*/");
            else return text[position];
        }

        throw new FormatException();
    }

    private bool Follows(string expected) => string.CompareOrdinal(text, position, expected, 0, expected.Length) == 0;

    private void SkipPast(string end)
    {
        int found = text.IndexOf(end, position, StringComparison.Ordinal);
        position = found < 0 ? text.Length : found + end.Length;
    }
}
