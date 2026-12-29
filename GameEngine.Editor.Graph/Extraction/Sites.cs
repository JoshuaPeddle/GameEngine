using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace GameEngine.Editor.Graph.Extraction;

// Where a count is taken: as a statement starts, as an expression is evaluated, when control
// comes out of a statement, on entering a body, or when a named method is run as a callback.
public enum Place { Before, Value, After, Body, Callback }

public readonly record struct SiteKey(SyntaxNode Node, Place Place);

internal sealed class SiteMap
{
    private readonly Dictionary<SiteKey, int> ids = [];
    private readonly Dictionary<int, ImmutableHashSet<int>> readers = [];

    public IReadOnlyDictionary<SiteKey, int> All => ids;

    // A helper read once per caller is still one piece of code. Its count covers every caller,
    // so it must not be shown as if it belonged to one of them.
    public IReadOnlySet<int> Shared => readers.Where(r => r.Value.Count > 1).Select(r => r.Key).ToHashSet();

    public int Get(SyntaxNode node, Place place, Binding scope)
    {
        var key = new SiteKey(node, place);
        if (!ids.TryGetValue(key, out int id)) ids[key] = id = ids.Count;
        readers[id] = readers.GetValueOrDefault(id, []).Add(scope.Reading);
        return id;
    }
}
