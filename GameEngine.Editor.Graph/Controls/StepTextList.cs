using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GameEngine.Editor.Graph.Layout;

namespace GameEngine.Editor.Graph.Controls;

// The page on screen as lines of text, in reading order: for a screen reader, for the keyboard,
// and for anyone who would sooner read a list than a drawing.
public sealed class StepTextList : ListBox
{
    public sealed record Line(GraphNode Node, GraphRow? Row, string Text)
    {
        public override string ToString() => Text;
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    public event Action<GraphNode, GraphRow?>? Chosen;
    public event Action<GraphNode, GraphRow?>? Opened;

    public StepTextList()
    {
        AutomationProperties.SetName(this, "Steps of the scene");
        FontSize = 12.5;
        // The item has the focus and would use these keys up to select itself.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        DoubleTapped += (_, _) => { if (SelectedItem is Line line) Opened?.Invoke(line.Node, line.Row); };
    }

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (item is Line line) AutomationProperties.SetName(container, line.Text.Trim());
    }

    public void Show(GraphView? view)
    {
        int at = SelectedIndex;
        ItemsSource = view == null ? [] : Lines(view);
        if (at >= 0 && at < ItemCount) SelectedIndex = at;
    }

    public static List<Line> Lines(GraphView view)
    {
        var lines = new List<Line>();
        foreach (var node in view.Nodes)
        {
            if (node.Title.Length > 0) lines.Add(new Line(node, null, node.Title + (node.Subtitle == null ? "" : $" ({node.Subtitle})")));
            string lead = "";
            foreach (var row in node.Rows)
            {
                if (!row.Continues) lead = row.Lead ?? "";
                string word = Rendering.GraphPainter.Word(row.Kind);
                lines.Add(new Line(node, row, "    " + (lead.Length > 0 ? lead + ": " : word is "IF" or "ONLY IF" or "ELSE" or "TRY" ? word.ToLowerInvariant() + " " : "") + row.Text));
            }
        }
        return lines;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (SelectedItem is not Line line || e.Key is not (Key.Enter or Key.Space)) return;
        if (e.Key == Key.Enter && (line.Row?.Target ?? line.Node.MethodId) != null) Opened?.Invoke(line.Node, line.Row);
        else Chosen?.Invoke(line.Node, line.Row);
        e.Handled = true;
    }
}
