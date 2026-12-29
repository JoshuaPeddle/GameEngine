using System.Text;

namespace GameEngine.Editor.Graph.Extraction;

internal static class Words
{
    public static string Split(string identifier)
    {
        identifier = identifier.Trim('_', '@');
        var text = new StringBuilder(identifier.Length + 8);
        for (int i = 0; i < identifier.Length; i++)
        {
            char c = identifier[i];
            bool starts = i > 0 && char.IsUpper(c)
                && (!char.IsUpper(identifier[i - 1]) || i + 1 < identifier.Length && char.IsLower(identifier[i + 1]));
            // "paddle1" is paddle number one; "x2" is just a name.
            bool number = char.IsDigit(c) && i > 2 && char.IsLetter(identifier[i - 1]) && char.IsLetter(identifier[i - 2]) && char.IsLetter(identifier[i - 3]);
            if (starts || c == '_' || number) text.Append(' ');
            if (c != '_') text.Append(c);
        }
        return text.ToString();
    }

    public static string Lower(string identifier) => string.Join(' ', Split(identifier).Split(' ',
        StringSplitOptions.RemoveEmptyEntries).Select(w => w.Length > 1 && w.All(c => char.IsUpper(c) || char.IsDigit(c))
            ? w : w.ToLowerInvariant()));

    public static string Sentence(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public static string Title(string identifier) => Sentence(Lower(identifier));

    // Tags are written for code ("siegeEnemy", "paddle1"); a shared first word is only a namespace.
    public static string Tag(string tag, string? prefix)
    {
        if (prefix != null && tag.Length > prefix.Length && tag.StartsWith(prefix, StringComparison.Ordinal) && !char.IsLower(tag[prefix.Length])) tag = tag[prefix.Length..];
        var text = new StringBuilder();
        foreach (char c in Split(tag))
        {
            if (char.IsDigit(c) && text.Length > 0 && char.IsLetter(text[^1])) text.Append(' ');
            text.Append(char.ToLowerInvariant(c));
        }
        return text.Length == 0 ? tag : text.ToString();
    }

    // "an int", "a coin".
    public static string A(string thing) => (thing.Length > 0 && thing[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? "an " : "a ") + thing;

    public static string Clip(string text, int length) =>
        text.Length <= length ? text : text[..(length - 1)].TrimEnd(' ', ',', '(') + "…";

    public static string ComponentName(string typeName) =>
        Lower(typeName.Length > 1 && typeName[0] == 'C' && char.IsUpper(typeName[1]) ? typeName[1..] : typeName);

    public static string Not(string claim)
    {
        foreach (var (found, replaced) in new[] { ("is ", "not "), ("has ", "has no "), ("can ", "cannot ") })
            if (claim.StartsWith(found, StringComparison.Ordinal)) return replaced + claim[found.Length..];
        if (claim.Contains(" and ", StringComparison.Ordinal) || claim.Contains(" or ", StringComparison.Ordinal)) return $"not ({claim})";
        foreach (var (found, replaced) in new[] { (" is ", " is not "), (" has ", " has no "), (" can ", " cannot ") })
            if (claim.IndexOf(found, StringComparison.Ordinal) is > 0 and var at) return claim[..at] + replaced + claim[(at + found.Length)..];
        return "not " + claim;
    }

    // "not (a and b)" and "x is not (> 3 and < 9)" already say where their brackets are.
    public static bool IsBracketed(string text) => IsBracketed(text, " or ") && IsBracketed(text, " and ");

    // True when the text is one pair of brackets and nothing outside them.
    public static bool IsWhole(string text)
    {
        int level = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '(') level++;
            else if (text[i] == ')' && --level == 0) return i == text.Length - 1;
        }
        return false;
    }

    public static bool IsBracketed(string text, string word)
    {
        int level = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '(') level++;
            else if (text[i] == ')') level--;
            else if (level == 0 && string.CompareOrdinal(text, i, word, 0, word.Length) == 0) return false;
        }
        return true;
    }

    // Joins conditions with "and", bracketing any that hold an "or" and saying each only once.
    public static string All(IEnumerable<string> conditions)
    {
        var parts = conditions.SelectMany(c => c.Contains(" or ", StringComparison.Ordinal) || c.Contains('(') ? [c] : c.Split(" and ")).Distinct().ToList();
        return string.Join(" and ", parts.Select(p => parts.Count > 1 && p.Contains(" or ", StringComparison.Ordinal) && !IsBracketed(p) ? $"({p})" : p));
    }

    public static string List(IReadOnlyList<string> items, string last = "or") => items.Count switch
    {
        0 => "",
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + $" {last} " + items[^1]
    };
}
