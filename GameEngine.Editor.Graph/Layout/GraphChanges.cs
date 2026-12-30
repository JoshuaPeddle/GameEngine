namespace GameEngine.Editor.Graph.Layout;

// The cards and rows of a drawing that were not in the one before it.
public sealed record GraphChanges(IReadOnlySet<string> Nodes, IReadOnlySet<GraphRow> Rows)
{
    public static GraphChanges None { get; } = new(new HashSet<string>(), new HashSet<GraphRow>());

    public bool Any => Nodes.Count + Rows.Count > 0;

    // `inside` names the behaviours that changed, for a card or row that only stands for one.
    public static GraphChanges Between(GraphView before, GraphView after, IReadOnlySet<string> inside)
    {
        var nodes = new HashSet<string>();
        var rows = new HashSet<GraphRow>();
        var titles = Count(before.Nodes.Select(n => (n.MethodId ?? "", n.Title)));
        var known = Count(before.Nodes.SelectMany(Told).Select(r => r.Said));
        foreach (var node in after.Nodes)
        {
            if (node.Title.Length > 0 && !Take(titles, (node.MethodId ?? "", node.Title))) nodes.Add(node.Id);
            foreach (var (said, row) in Told(node))
                if (!Take(known, said) || row.Target is { } target && node.Style != NodeStyle.State && node.MethodId == null && inside.Contains(target) && node.Rows.Count > 0 && node.Id.StartsWith("area:", StringComparison.Ordinal)) rows.Add(row);
        }
        return new GraphChanges(nodes, rows);
    }

    // A row under a condition named further up says that condition too. A card that stands for
    // one behaviour keeps its rows apart from equal ones on another.
    private static IEnumerable<((string Card, RowKind Kind, string Lead, string Text) Said, GraphRow Row)> Told(GraphNode node)
    {
        string lead = "";
        foreach (var row in node.Rows)
        {
            if (!row.Continues) lead = row.Lead ?? "";
            yield return ((node.MethodId ?? "", row.Kind, lead, row.Text), row);
        }
    }

    private static Dictionary<T, int> Count<T>(IEnumerable<T> items) where T : notnull => items.GroupBy(i => i).ToDictionary(g => g.Key, g => g.Count());

    private static bool Take<T>(Dictionary<T, int> left, T item) where T : notnull
    {
        if (left.GetValueOrDefault(item) == 0) return false;
        left[item]--;
        return true;
    }
}
