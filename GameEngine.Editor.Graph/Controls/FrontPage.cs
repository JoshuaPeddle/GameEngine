using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using GameEngine.Editor.Graph.Front;
using GameEngine.Editor.Graph.Layout;

namespace GameEngine.Editor.Graph.Controls;

// What a game is about, on one page: how it goes, what a player can do, what counts and when it is
// over. Every line is a button that leads to its place in the graph, and "more" beside it has all
// of what the line leaves out.
public sealed class FrontPage : UserControl
{
    private static readonly IBrush Ink = Brush.Parse("#E8ECF3"), Quiet = Brush.Parse("#9AA5B8"), Lead = Brush.Parse("#F5B65A"), Said = Brush.Parse("#B9E4C9");
    private static readonly IBrush Card = Brush.Parse("#21252E"), Edge = Brush.Parse("#3A4150");

    private const double PictureWidth = 400, StoryWidth = 204, ColumnWidth = 306;

    private readonly StackPanel page = new() { Margin = new Thickness(14, 12, 14, 20), Spacing = 14 };
    private readonly StackPanel pictureSide = new() { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = PictureWidth };
    private readonly Button takePicture = new() { Content = "Show the game" };
    private readonly TextBlock aboutPicture = Text("", Quiet, 11.5);
    private readonly Image picture = new() { Stretch = Stretch.Uniform, IsVisible = false };
    private readonly GraphCanvas stages = new() { Focusable = false };

    public FrontPage()
    {
        Background = Brush.Parse("#191C22");
        AutomationProperties.SetName(this, "About the game");
        Content = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        takePicture.Click += (_, _) => PictureAsked?.Invoke();
        AutomationProperties.SetName(picture, "The game shortly after it starts");
        AutomationProperties.SetName(stages, "The stages of the game");
        stages.Selected += (node, _) => { if (node != null && Brief?.All.SelectMany(s => s.Lines).FirstOrDefault(l => l.Target == node.Id) is { } line) Chosen?.Invoke(line); };
        pictureSide.Children.AddRange([picture, takePicture, aboutPicture]);
    }

    public GameBrief? Brief { get; private set; }

    // A line was picked, to be shown in the graph.
    public event Action<BriefLine>? Chosen;

    // Somebody wants to see the game, which means running it.
    public event Action? PictureAsked;

    public void Show(GameBrief brief)
    {
        Brief = brief;
        page.Children.Clear();
        page.Children.Add(Head(brief));
        if (brief.Round is { } round) page.Children.Add(Stages(round));
        if (brief.Story.Count > 0)
        {
            page.Children.Add(Text("What there is to do, in the order the code allows it", Ink, 16, FontWeight.SemiBold));
            var cards = new WrapPanel { ItemSpacing = 10, LineSpacing = 10 };
            foreach (var chapter in brief.Story)
                cards.Children.Add(new Border { Width = StoryWidth, Background = Card, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 10), Child = Lines(chapter) });
            page.Children.Add(cards);
        }
        var columns = new WrapPanel { ItemSpacing = 14, LineSpacing = 16 };
        foreach (var section in brief.Sections.Where(s => s.Part != BriefPart.Round)) columns.Children.Add(new Border { Width = ColumnWidth, Child = Lines(section) });
        page.Children.Add(columns);
        page.Children.Add(Text(brief.Foot, Quiet, 11.5));
    }

    // The picture, or how to get one. `why` says what stands in the way.
    public void ShowPicture(IImage? image, bool canTake, string about)
    {
        picture.Source = image;
        picture.IsVisible = image != null;
        takePicture.IsVisible = canTake;
        takePicture.Content = image == null ? "Show the game" : "Take it again";
        aboutPicture.Text = about;
    }

    private Control Head(GameBrief brief)
    {
        (pictureSide.Parent as Panel)?.Children.Remove(pictureSide);
        var names = new StackPanel { Spacing = 4, MinWidth = 200, MaxWidth = 340 };
        names.Children.Add(Text(brief.Title, Ink, 24, FontWeight.SemiBold));
        foreach (var words in brief.Opening) names.Children.Add(Text($"“{words}”", Said, 13));
        return new WrapPanel { ItemSpacing = 20, LineSpacing = 10, Children = { names, pictureSide } };
    }

    private Control Stages(Model.StateMachine round)
    {
        (stages.Parent as Panel)?.Children.Remove(stages);
        var view = StateMap.Build(round);
        // Its heading is the one above it here.
        view.Nodes.RemoveAll(n => n.Id == "machine:" + round.Name);
        stages.Height = Math.Clamp(view.Bounds.Height * 0.66 + 30, 90, 240);
        stages.Show(view);
        stages.Fit(whole: true);
        return new StackPanel { Spacing = 6, Children = { Text("How a game goes", Ink, 16, FontWeight.SemiBold), stages } };
    }

    private Control Lines(BriefSection section)
    {
        var lines = new StackPanel { Spacing = 1 };
        lines.Children.Add(Text(section.Title, Ink, section.Part == BriefPart.Story ? 14 : 16, FontWeight.SemiBold, new Thickness(8, 0, 8, 0)));
        if (section.Note != null) lines.Children.Add(Text(section.Note, Quiet, 11.5, margin: new Thickness(8, 0, 8, 4)));
        foreach (var line in section.Lines) lines.Children.Add(Line(line));
        return lines;
    }

    private Control Line(BriefLine line)
    {
        var words = new StackPanel { Spacing = 1 };
        words.Children.Add(Text(line.Lead, Lead, 12.5, FontWeight.SemiBold));
        if (line.Shown.Length > 0) words.Children.Add(Text(Shown(line), Ink, 12.5));
        if (line.Quote != null) words.Children.Add(Text($"“{line.Quote}”", Said, 12.5));
        var go = new Button
        {
            Content = words, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(8, 5), CornerRadius = new CornerRadius(5),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(go, string.Join(". ", new[] { line.Lead, line.Shown, line.Quote == null ? "" : $"The game says: {line.Quote}" }.Where(s => s.Length > 0)));
        AutomationProperties.SetHelpText(go, "Shows it in the graph");
        go.Click += (_, _) => Chosen?.Invoke(line);
        if (line.Details.Count == 0) return go;

        var all = Text(string.Join("\n", line.Details), Quiet, 11.5, margin: new Thickness(8, 0, 8, 6));
        all.IsVisible = false;
        var more = new ToggleButton { Content = "more", FontSize = 11, Padding = new Thickness(6, 1), Background = Brushes.Transparent, Foreground = Quiet, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetName(more, $"All about {line.Lead}");
        more.IsCheckedChanged += (_, _) => { all.IsVisible = more.IsChecked == true; more.Content = all.IsVisible ? "less" : "more"; };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        Grid.SetColumn(more, 1);
        Grid.SetRow(all, 1);
        Grid.SetColumnSpan(all, 2);
        row.Children.AddRange([go, more, all]);
        return row;
    }

    // The mark for what is left out stays with the last word instead of starting a line.
    private static string Shown(BriefLine line) => char.ToUpperInvariant(line.Shown[0]) + (line.IsShort ? line.Shown[1..^2] + "\u00A0…" : line.Shown[1..]);

    private static TextBlock Text(string text, IBrush color, double size, FontWeight weight = FontWeight.Normal, Thickness margin = default) =>
        new() { Text = text, Foreground = color, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, Margin = margin };
}
