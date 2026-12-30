using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Rendering;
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
    private readonly LogicWorkspace workspace;
    private const string PlayNote = "Play runs the game's own code with your permissions, like starting the game. Its saves go to a temporary folder. This is not a sandbox for code you do not trust.";
    // Said before the button is pressed, since afterwards is too late.
    private readonly TextBlock playNote = new() { Foreground = Quiet, FontSize = 11, Margin = new Thickness(12, 0, 12, 6), TextWrapping = TextWrapping.Wrap, Text = PlayNote };
    private readonly TextBlock legend = new() { Foreground = Quiet, FontSize = 11, Margin = new Thickness(12, 5), TextWrapping = TextWrapping.Wrap, Text = GraphPainter.RowsLegend };
    private LogicProject? project;
    // The version of the code the graph on screen was read from.
    private LogicProject? shown;
    private ExtractedScene? scene;
    private CancellationTokenSource? reading;
    private CancellationTokenSource? starting;
    private bool filling;

    public LogicPanel() : this(new LogicWorkspace()) { }

    public LogicPanel(LogicWorkspace workspace)
    {
        this.workspace = workspace;
        Background = Back;
        sourceScroll = new ScrollViewer { Content = source, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        previewFrame = new Border { Child = Preview, Height = 270, Background = Brushes.Black, IsVisible = false };

        var fit = new Button { Content = "Fit" };
        fit.Click += (_, _) => Canvas.Fit();
        back.Click += (_, _) => { if (history.Count > 0) Open(history.Pop(), remember: false); };
        play.Click += (_, _) => { if (IsPlaying || starting != null) StopPlaying(); else _ = StartPlayingAsync(); };
        looks.IsCheckedChanged += (_, _) => Refresh(keepPlace: true);
        details.IsCheckedChanged += (_, _) => Refresh(keepPlace: true);
        scenes.SelectionChanged += (_, _) => { if (!filling && scenes.SelectedItem is string name) _ = OpenSceneAsync(name); };
        contents.SelectionChanged += (_, _) => { if (!filling && contents.SelectedItem is ListBoxItem { Tag: LogicPage page }) Open(page); };
        clock.Tick += (_, _) => { double seconds = Math.Min(elapsed.Elapsed.TotalSeconds, 1 / 20.0); if (Preview.IsStepping) return; elapsed.Restart(); _ = StepAsync(seconds); };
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
        DockPanel.SetDock(playNote, Dock.Top);
        DockPanel.SetDock(legend, Dock.Bottom);
        middle.Children.AddRange([bar, playNote, legend, Canvas]);

        grid.ColumnDefinitions = new ColumnDefinitions("230,*,0,0");
        var splitter = new GridSplitter { Background = Brush.Parse("#2B303A") };
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(splitter, 2);
        Grid.SetColumn(right, 3);
        grid.Children.AddRange([left, middle, splitter, right]);
        Content = grid;
        DetachedFromVisualTree += (_, _) => { reading?.Cancel(); StopPlaying(); };
        ShowSource(null);
    }

    public GraphCanvas Canvas { get; } = new();
    public GamePreview Preview { get; } = new();
    public SceneLogic? Scene => scene?.Logic;
    public string Status => status.Text ?? "";
    public LogicPage Page { get; private set; } = new LogicPage.Overview();
    public bool IsPlaying => Preview.Game != null;

    // On a system where the game would still use the player's own folders, Play stays off unless
    // the host turns this on.
    public bool AllowRealSaves { get; set; }

    // A host can show the graph alone, and add Play when it is ready to.
    public bool ShowsPlay { get => play.IsVisible; set { play.IsVisible = playNote.IsVisible = value; if (!value) StopPlaying(); } }

    // An editor that shows the code itself can turn the panel's own copy off.
    public bool ShowsSource { get; set; } = true;

    // Finds the step for a line of code, opens the behaviour it is in and selects it.
    public bool ShowLine(string filePath, int line)
    {
        if (scene is not { Logic: var logic }) return false;
        var places = logic.Events.Select(e => (Page: (LogicPage)new LogicPage.Event(e.Id), e.Body)).Concat(logic.Methods.Values.Select(m => (Page: (LogicPage)new LogicPage.Method(m.Id), m.Body)));
        var (page, step) = places.SelectMany(p => p.Body.Descendants().Select(s => (p.Page, Step: s)))
            .Where(p => p.Step.Source.StartLine <= line && p.Step.Source.EndLine >= line && string.Equals(p.Step.Source.FilePath, filePath, StringComparison.Ordinal))
            .OrderBy(p => p.Step.Source.EndLine - p.Step.Source.StartLine).ThenBy(p => p.Page == Page ? 0 : 1).FirstOrDefault();
        if (step == null) return false;
        if (page != Page) Open(page);
        var node = Canvas.Graph?.Nodes.FirstOrDefault(n => n.Rows.Any(r => r.Source == step.Source) || n.Source == step.Source);
        if (node == null) return true;
        Canvas.Select(node, node.Rows.FirstOrDefault(r => r.Source == step.Source));
        return true;
    }

    // Raised when the reader picks a step, so an editor can move its own caret there.
    public event Action<SourceSpan>? SourcePicked;

    // Shows a game, starting with one of its scenes. Never throws: a problem is told in the panel.
    public Task OpenAsync(LogicProject opened, string? sceneName = null)
    {
        project = opened;
        sceneName ??= opened.Scenes.FirstOrDefault()?.Name;
        ListScenes(sceneName);
        if (sceneName != null) return OpenSceneAsync(sceneName);
        status.Text = "This project has no scenes.";
        return Task.CompletedTask;
    }

    // The same game after an edit. The page, the place on it and the last graph that could be
    // read all stay until the new one is ready.
    public Task UpdateAsync(LogicProject edited)
    {
        string? name = scene?.Logic.Name ?? scenes.SelectedItem as string;
        project = edited;
        if (name == null || edited.Scenes.All(s => s.Name != name))
        {
            if (name != null) { status.Text = $"{name} is not in the code right now. This is how it last was."; return Task.CompletedTask; }
            return OpenAsync(edited);
        }
        ListScenes(name);
        return ReadAsync(name, isEdit: true);
    }

    public Task OpenSceneAsync(string name)
    {
        StopPlaying();
        return ReadAsync(name, isEdit: false);
    }

    private void ListScenes(string? selected)
    {
        filling = true;
        scenes.ItemsSource = project?.Scenes.Select(s => s.Name).ToList();
        scenes.SelectedItem = selected;
        filling = false;
    }

    private async Task ReadAsync(string name, bool isEdit)
    {
        if (project is not { } from) return;
        reading?.Cancel();
        var cancel = reading = new CancellationTokenSource();
        try
        {
            status.Text = "Reading " + name + "…";
            if (isEdit) await Task.Delay(250, cancel.Token);
            var (read, problem) = await workspace.ReadAsync(from, name, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            if (read == null) { status.Text = problem + (scene != null ? " Showing the last version that could be read." : ""); return; }
            bool samePlace = isEdit && scene != null;
            if (samePlace && read.Logic.ErrorCount > 0)
            {
                status.Text = $"The code has {Errors(read.Logic.ErrorCount)} right now. This is the last version without any.";
                return;
            }
            scene = read;
            shown = from;
            if (!samePlace) { history.Clear(); toggled.Clear(); }
            filling = true;
            scenes.SelectedItem = name;
            FillContents(read.Logic);
            filling = false;
            var logic = read.Logic;
            int files = logic.Bodies.SelectMany(b => b.Descendants()).Select(s => s.Source.FilePath).Distinct().Count();
            status.Text = $"{logic.Events.Count} triggers and {logic.Methods.Count} behaviours, read from {files} source file{(files == 1 ? "" : "s")}."
                + (logic.ErrorCount > 0 ? $" The code has {Errors(logic.ErrorCount)}, so parts may be missing or shown as code." : "");
            if (samePlace) Refresh(keepPlace: true);
            else Open(new LogicPage.Overview(), remember: false);
        }
        catch (OperationCanceledException) { }
        catch (Exception problem) { Tell(problem); }
        finally { if (reading == cancel) reading = null; cancel.Dispose(); }
    }

    private static string Errors(int count) => count == 1 ? "1 error" : $"{count} errors";

    private void Tell(Exception problem) => status.Text = "The graph could not be drawn: " + problem.Message;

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
        try { Draw(keepPlace); }
        catch (Exception problem) { Tell(problem); }
    }

    private void Draw(bool keepPlace)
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

    // Plays the scene from a traced copy of its code, in a process of its own.
    public async Task StartPlayingAsync(bool selfDriven = true)
    {
        if (shown is not { } from || scene is not { } read) return;
        starting?.Cancel();
        var cancel = starting = new CancellationTokenSource();
        try
        {
            play.Content = "Cancel";
            status.Text = "Getting " + read.Logic.Name + " ready to play…";
            var (traced, problem) = await workspace.CompileAsync(from, read.Logic.Name, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            if (traced == null) { status.Text = problem; play.Content = "Play and trace"; return; }
            previewFrame.IsVisible = true;
            await Preview.PlayAsync(traced, cancel.Token, AllowRealSaves);
            status.Text = (from == project ? "Playing. " : "Playing the last version without errors. ") + PlayNote;
            legend.Text = GraphPainter.CountsLegend + "\n" + GraphPainter.RowsLegend;
            play.Content = "Stop";
            RevealSide();
            Preview.Focus();
            if (!selfDriven) return;
            elapsed.Restart();
            clock.Start();
        }
        catch (OperationCanceledException) { }
        catch (Exception problem)
        {
            StopPlaying();
            status.Text = problem is TraceException ? problem.Message : "The scene could not be played: " + (problem.InnerException ?? problem).Message;
        }
        finally { if (starting == cancel) starting = null; cancel.Dispose(); }
    }

    public void StopPlaying()
    {
        starting?.Cancel();
        starting = null;
        clock.Stop();
        Preview.Dispose();
        play.Content = "Play and trace";
        legend.Text = GraphPainter.RowsLegend;
        previewFrame.IsVisible = false;
        Canvas.State = Canvas.State with { Heat = null, Count = null, Current = null };
    }

    public async Task StepAsync(double seconds)
    {
        try
        {
            await Preview.StepAsync(seconds);
            if (Preview is not { Heat: { } heat, Game: { } game }) return;
            Canvas.State = Canvas.State with { Heat = site => heat[site], Count = heat.Count, Current = game.CurrentStages() };
            if (game.Problem is { } problem) { status.Text = problem; clock.Stop(); }
            else if (!game.IsOnTracedScene) status.Text = "The game has moved to another scene. Counts here stay as they were.";
        }
        catch (Exception problem) { clock.Stop(); status.Text = "The game stopped: " + problem.Message; }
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
        if (span != null && ShowsSource) RevealSide();
        source.Inlines!.Clear();
        if (span == null)
        {
            where.Text = "Source";
            source.Inlines.Add(new Run("Click a step to see its C#.\nDouble-click a card to open it.") { Foreground = Quiet });
            return;
        }
        where.Text = span.ToString();
        string text = shown?.Compilation.SyntaxTrees.FirstOrDefault(t => t.FilePath == span.FilePath)?.ToString() ?? span.Code;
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
