using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;

namespace GameEngine.Editor.Graph.Controls;

public abstract record LogicPage
{
    public sealed record Overview : LogicPage;
    public sealed record Everything : LogicPage;
    public sealed record Event(string Id) : LogicPage;
    public sealed record Method(string Id) : LogicPage;
    public sealed record Area(string Name) : LogicPage;
}

// The whole tool as one control: what to look at on the left, the graph in the middle, the
// running game and the source on the right. It holds no window, so an editor can dock it.
public sealed class LogicPanel : UserControl
{
    private static readonly IBrush Back = Brush.Parse("#191C22");
    private static readonly IBrush Ink = Brush.Parse("#E8ECF3");
    private static readonly IBrush Quiet = Brush.Parse("#9AA5B8");

    private readonly ComboBox scenes = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(10, 10, 10, 6) };
    private readonly ListBox contents = new() { Background = Brushes.Transparent, Margin = new Thickness(4, 0) };
    private readonly TextBlock heading = new() { Foreground = Ink, FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button back = new() { Content = "Back", IsEnabled = false };
    private readonly Button play = new() { Content = "Play and trace" };
    private readonly CheckBox looks = new() { Content = "Visual changes" };
    private readonly CheckBox details = new() { Content = "Code details" };
    private readonly TextBlock status = new() { Foreground = Quiet, FontSize = 12, Margin = new Thickness(12, 6), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock where = new() { Foreground = Ink, FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly SelectableTextBlock source = new() { Foreground = Ink, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Menlo,Consolas,DejaVu Sans Mono,monospace"), FontSize = 11.5, Padding = new Thickness(10) };
    private readonly ScrollViewer sourceScroll;
    private readonly Border previewFrame;
    private readonly Grid grid = new();
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly System.Diagnostics.Stopwatch elapsed = new();

    private readonly Stack<LogicPage> history = new();
    private readonly HashSet<string> toggled = [];
    private LogicProject? project;
    private ExtractedScene? scene;
    private bool filling;

    public LogicPanel()
    {
        Background = Back;
        sourceScroll = new ScrollViewer { Content = source, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        previewFrame = new Border { Child = Preview, Height = 270, Background = Brushes.Black, IsVisible = false };

        var fit = new Button { Content = "Fit" };
        fit.Click += (_, _) => Canvas.Fit();
        back.Click += (_, _) => { if (history.Count > 0) Open(history.Pop(), remember: false); };
        play.Click += (_, _) => { if (IsPlaying) StopPlaying(); else StartPlaying(); };
        looks.IsCheckedChanged += (_, _) => Refresh(keepPlace: true);
        details.IsCheckedChanged += (_, _) => Refresh(keepPlace: true);
        scenes.SelectionChanged += (_, _) => { if (!filling && scenes.SelectedItem is string name) OpenScene(name); };
        contents.SelectionChanged += (_, _) => { if (!filling && contents.SelectedItem is ListBoxItem { Tag: LogicPage page }) Open(page); };
        clock.Tick += (_, _) => { double seconds = Math.Min(elapsed.Elapsed.TotalSeconds, 1 / 20.0); elapsed.Restart(); Step(seconds); };
        Canvas.Selected += (node, row) => ShowSource(row?.Source ?? node?.Source);
        Canvas.Opened += OnOpened;

        var bar = new DockPanel { Margin = new Thickness(12, 8), LastChildFill = true };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { looks, details, fit, play } };
        DockPanel.SetDock(back, Dock.Left);
        DockPanel.SetDock(tools, Dock.Right);
        heading.Margin = new Thickness(12, 0);
        bar.Children.AddRange([back, tools, heading]);

        var left = new DockPanel { Background = Brush.Parse("#1D2027") };
        DockPanel.SetDock(scenes, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        left.Children.AddRange([scenes, status, contents]);

        var right = new DockPanel { Background = Brush.Parse("#1D2027") };
        DockPanel.SetDock(previewFrame, Dock.Top);
        var whereBar = new Border { Padding = new Thickness(10, 7), Background = Brush.Parse("#262A33"), Child = where };
        DockPanel.SetDock(whereBar, Dock.Top);
        right.Children.AddRange([previewFrame, whereBar, sourceScroll]);

        var middle = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        middle.Children.AddRange([bar, Canvas]);

        grid.ColumnDefinitions = new ColumnDefinitions("230,*,0,0");
        var splitter = new GridSplitter { Background = Brush.Parse("#2B303A") };
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(splitter, 2);
        Grid.SetColumn(right, 3);
        grid.Children.AddRange([left, middle, splitter, right]);
        Content = grid;
        ShowSource(null);
    }

    public GraphCanvas Canvas { get; } = new();
    public GamePreview Preview { get; } = new();
    public SceneLogic? Scene => scene?.Logic;
    public LogicPage Page { get; private set; } = new LogicPage.Overview();
    public bool IsPlaying => Preview.Engine != null;

    // Raised when the reader picks a step, so an editor can move its own caret there.
    public event Action<SourceSpan>? SourcePicked;

    public void OpenProject(LogicProject opened, string? sceneName = null)
    {
        project = opened;
        filling = true;
        scenes.ItemsSource = opened.Scenes.Select(s => s.Name).ToList();
        sceneName ??= opened.Scenes.FirstOrDefault()?.Name;
        scenes.SelectedItem = sceneName;
        filling = false;
        if (sceneName != null) OpenScene(sceneName);
        else status.Text = "This project has no scenes.";
    }

    public void OpenScene(string name)
    {
        if (project == null) return;
        StopPlaying();
        scene = project.Extract(name);
        history.Clear();
        toggled.Clear();
        filling = true;
        scenes.SelectedItem = name;
        FillContents(scene.Logic);
        filling = false;
        var logic = scene.Logic;
        status.Text = $"{logic.Events.Count} triggers, {logic.Methods.Count} behaviours, read from {logic.Bodies.SelectMany(b => b.Descendants()).Select(s => s.Source.FilePath).Distinct().Count()} source files";
        Open(new LogicPage.Overview(), remember: false);
    }

    private void FillContents(SceneLogic logic)
    {
        contents.Items.Clear();
        Add("Overview", new LogicPage.Overview());
        bool large = logic.Methods.Values.Count(m => !m.IsCosmetic) > OverviewBuilder.LargeScene;
        if (!large) Add("Everything, step by step", new LogicPage.Everything());
        Head("TRIGGERS");
        foreach (var item in logic.Events.OrderBy(e => e.Kind is TriggerKind.Start or TriggerKind.Frame ? 0 : 1)) Add(item.Title, new LogicPage.Event(item.Id));
        foreach (var area in OverviewBuilder.Areas(logic))
        {
            Head(area == "Scene" ? "BEHAVIOURS" : area.ToUpperInvariant());
            if (large) Add("All of " + area, new LogicPage.Area(area));
            foreach (var method in logic.Methods.Values.Where(m => OverviewBuilder.AreaOf(logic, m) == area).OrderBy(m => m.Source.StartLine)) Add(method.Title, new LogicPage.Method(method.Id));
        }

        void Head(string text) => contents.Items.Add(new ListBoxItem { Content = new TextBlock { Text = text, Foreground = Quiet, FontSize = 10.5, FontWeight = FontWeight.Bold }, IsHitTestVisible = false, Focusable = false, Padding = new Thickness(10, 12, 0, 3), MinHeight = 0 });
        void Add(string text, LogicPage page) => contents.Items.Add(new ListBoxItem { Content = new TextBlock { Text = text, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = page, Padding = new Thickness(14, 4), MinHeight = 0 });
    }

    public void Open(LogicPage page, bool remember = true)
    {
        if (scene == null) return;
        if (remember && page != Page) history.Push(Page);
        if (page != Page) toggled.Clear();
        Page = page;
        back.IsEnabled = history.Count > 0;
        filling = true;
        contents.SelectedItem = contents.Items.OfType<ListBoxItem>().FirstOrDefault(i => page.Equals(i.Tag));
        filling = false;
        Refresh(keepPlace: false);
    }

    private void Refresh(bool keepPlace)
    {
        if (scene == null) return;
        var logic = scene.Logic;
        var options = new ViewOptions
        {
            ShowLooks = looks.IsChecked == true, ShowCode = details.IsChecked == true,
            ExpandDepth = Page is LogicPage.Everything && logic.StepCount <= 160 ? 6 : 0, Toggled = toggled.ToHashSet()
        };
        var view = Page switch
        {
            LogicPage.Everything => FlowBuilder.Everything(logic, options),
            LogicPage.Event e when logic.Events.FirstOrDefault(x => x.Id == e.Id) is { } item => FlowBuilder.Event(logic, item, options),
            LogicPage.Method m when logic.Methods.TryGetValue(m.Id, out var method) => FlowBuilder.Method(logic, method, options),
            LogicPage.Area a => OverviewBuilder.Area(logic, a.Name, options),
            _ => OverviewBuilder.Build(logic, options)
        };
        heading.Text = Page switch
        {
            LogicPage.Everything => "Everything, step by step",
            LogicPage.Event e => logic.Events.FirstOrDefault(x => x.Id == e.Id)?.Title,
            LogicPage.Method m => logic.Methods.GetValueOrDefault(m.Id)?.Title,
            LogicPage.Area a => a.Name,
            _ => "Overview"
        };
        Canvas.Show(view, keepPlace);
    }

    // A step inside a flow opens in place; a card or a line on an overview opens its own page.
    private void OnOpened(GraphNode node, GraphRow? row)
    {
        if (scene == null) return;
        bool flow = Page is LogicPage.Event or LogicPage.Method or LogicPage.Everything;
        if (flow && node.IsExpanded) { Toggle(node.Id); return; }
        if (flow && row?.Target is { } inline && scene.Logic.Methods.ContainsKey(inline)) { Open(new LogicPage.Method(inline)); return; }
        string? target = row?.Target ?? node.MethodId ?? node.Id;
        if (scene.Logic.Methods.ContainsKey(target)) Open(new LogicPage.Method(target));
        else if (scene.Logic.Events.Any(e => e.Id == target)) Open(new LogicPage.Event(target));
        else if (node.Id.StartsWith("area:", StringComparison.Ordinal)) Open(new LogicPage.Area(node.Id[5..]));
    }

    private void Toggle(string id)
    {
        if (!toggled.Remove(id)) toggled.Add(id);
        Refresh(keepPlace: true);
    }

    public void StartPlaying(bool selfDriven = true)
    {
        if (project == null || scene == null) return;
        try
        {
            Preview.Play(LogicTrace.Compile(project.Compilation, scene), scene.Logic, project.Folder);
        }
        catch (InvalidOperationException problem) { status.Text = problem.Message; return; }
        play.Content = "Stop";
        previewFrame.IsVisible = true;
        RevealSide();
        Preview.Focus();
        if (!selfDriven) return;
        elapsed.Restart();
        clock.Start();
    }

    public void StopPlaying()
    {
        clock.Stop();
        Preview.Dispose();
        play.Content = "Play and trace";
        previewFrame.IsVisible = false;
        Canvas.State = Canvas.State with { Heat = null, Count = null, Current = null };
    }

    public void Step(double seconds)
    {
        Preview.Step(seconds);
        if (Preview.Heat is not { } heat) return;
        Canvas.State = Canvas.State with { Heat = site => heat[site], Count = heat.Count, Current = Preview.Stages?.Current() };
        if (Preview.Problem is { } problem) { status.Text = problem; clock.Stop(); }
    }

    // The side column takes room from the graph, so it waits until there is something in it.
    private void RevealSide()
    {
        if (grid.ColumnDefinitions[3].Width.Value > 0) return;
        grid.ColumnDefinitions[2].Width = new GridLength(4);
        grid.ColumnDefinitions[3].Width = new GridLength(430);
    }

    private void ShowSource(SourceSpan? span)
    {
        if (span != null) RevealSide();
        source.Inlines!.Clear();
        if (span == null)
        {
            where.Text = "Source";
            source.Inlines.Add(new Run("Click a step to see its C#.\nDouble-click a card to open it.") { Foreground = Quiet });
            return;
        }
        where.Text = span.ToString();
        string text = project?.Compilation.SyntaxTrees.FirstOrDefault(t => t.FilePath == span.FilePath)?.ToString() ?? span.Code;
        var lines = text.Split('\n');
        const int around = 5;
        int from = Math.Max(1, span.StartLine - around), to = Math.Min(lines.Length, Math.Max(span.EndLine, span.StartLine) + around);
        to = Math.Min(to, from + 120);
        for (int n = from; n <= to; n++)
        {
            bool inside = n >= span.StartLine && n <= span.EndLine;
            source.Inlines.Add(new Run($"{n,4}  ") { Foreground = Brush.Parse(inside ? "#7CFFB2" : "#566072") });
            source.Inlines.Add(new Run(lines[n - 1].TrimEnd('\r') + (n < to ? "\n" : "")) { Foreground = inside ? Ink : Quiet, FontWeight = inside ? FontWeight.SemiBold : FontWeight.Normal });
        }
        sourceScroll.Offset = default;
        SourcePicked?.Invoke(span);
    }
}
