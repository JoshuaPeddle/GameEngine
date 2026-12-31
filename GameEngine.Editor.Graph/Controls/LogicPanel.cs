using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Front;
using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Rendering;
using GameEngine.Editor.Graph.Runtime;

namespace GameEngine.Editor.Graph.Controls;

public abstract record LogicPage
{
    // What the game is about, before any of its steps.
    public sealed record Front : LogicPage;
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
    private readonly Button aboutGame = new() { Content = "About" };
    private readonly FrontPage front = new() { IsVisible = false };
    // The first picture of each scene that was asked for, and the version of the code it shows.
    private readonly Dictionary<string, (Bitmap Picture, LogicProject From)> pictures = [];
    private bool isTakingPicture;
    private readonly CheckBox asList = new() { Content = "As a list" };
    private readonly StepTextList list = new() { IsVisible = false, Background = Back };
    // What this is, for somebody who has never seen it.
    private readonly TextBlock about = new() { Foreground = Ink, FontSize = 12.5, Margin = new Thickness(12, 8, 12, 0), TextWrapping = TextWrapping.Wrap, Text = "What this scene does, in plain words, read from its code. Click a step to see its line." };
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
    private const string NoPlayNote = "Play is not available on Windows yet: the game would use your real saves instead of a temporary folder.";
    // Said before the button is pressed, since afterwards is too late.
    private readonly TextBlock playNote = new() { Foreground = Quiet, FontSize = 11, Margin = new Thickness(12, 0, 12, 6), TextWrapping = TextWrapping.Wrap, Text = PlayNote };
    // Brings that text back once it has been read. Until the first Play it stands there by itself.
    private readonly ToggleButton aboutPlay = new() { Content = "?", IsVisible = false, Padding = new Thickness(8, 4) };
    private bool hasPlayed;
    private readonly TextBlock legend = new() { Foreground = Quiet, FontSize = 11, Margin = new Thickness(12, 5), TextWrapping = TextWrapping.Wrap, Text = GraphPainter.RowsLegend };
    private readonly TextBlock nothingHere = new() { Foreground = Ink, FontSize = 13, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock howToGetIt = new() { Foreground = Quiet, FontSize = 13, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel nothing = new() { Spacing = 8, MaxWidth = 320, IsVisible = false, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private LogicProject? project;
    // The version of the code the graph on screen was read from.
    private LogicProject? shown;
    private ExtractedScene? scene;
    private CancellationTokenSource? reading;
    private CancellationTokenSource? starting;
    private bool filling;
    private readonly DockPanel left = new() { Background = Brush.Parse("#1D2027") };
    private readonly DockPanel middle = new();
    private readonly DockPanel right = new() { Background = Brush.Parse("#1D2027") };
    private readonly DockPanel bar = new() { Margin = new Thickness(12, 8), LastChildFill = true };
    private readonly WrapPanel tools = new() { ItemSpacing = 10, LineSpacing = 6 };
    // The version before the last edit, for as long as its changes are marked.
    private SceneLogic? previous;
    private readonly DispatcherTimer fading = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private DateTime changedAt;
    // An edit that came in while the game was running.
    private LogicProject? unread;
    private bool following;

    public LogicPanel() : this(new LogicWorkspace()) { }

    public LogicPanel(LogicWorkspace workspace)
    {
        this.workspace = workspace;
        Background = Back;
        sourceScroll = new ScrollViewer { Content = source, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        previewFrame = new Border { Child = Preview, Height = 270, Background = Brushes.Black, IsVisible = false };

        OfferPlay();
        var fit = new Button { Content = "Whole scene" };
        ToolTip.SetTip(fit, "Everything the scene does, seen from further away");
        fit.Click += (_, _) => { if (Page is not LogicPage.Overview) Open(new LogicPage.Overview()); Canvas.Fit(whole: true); };
        back.Click += (_, _) => { if (history.Count > 0) Open(history.Pop(), remember: false); };
        play.Click += (_, _) => { if (IsPlaying || starting != null) StopPlaying(); else _ = StartPlayingAsync(); };
        looks.IsCheckedChanged += (_, _) => Refresh(keepPlace: true);
        details.IsCheckedChanged += (_, _) => Refresh(keepPlace: true);
        scenes.SelectionChanged += (_, _) => { if (!filling && scenes.SelectedItem is string name) _ = OpenSceneAsync(name); };
        contents.SelectionChanged += (_, _) => { if (!filling && contents.SelectedItem is ListBoxItem { Tag: LogicPage page }) Open(page); };
        clock.Tick += (_, _) => { double seconds = Math.Min(elapsed.Elapsed.TotalSeconds, 1 / 20.0); if (Preview.IsStepping) return; elapsed.Restart(); _ = StepAsync(seconds); };
        Canvas.Selected += (node, row) => ShowSource(row?.Source ?? node?.Source);
        Canvas.Opened += OnOpened;

        fading.Tick += (_, _) => Fade();
        tools.Children.AddRange([aboutGame, looks, details, asList, fit, play, aboutPlay]);
        AutomationProperties.SetName(aboutPlay, "What Play does");
        ToolTip.SetTip(aboutPlay, PlayNote);
        aboutPlay.IsCheckedChanged += (_, _) => TellAboutPlay();
        ToolTip.SetTip(about, "Reading does not run the game's code. Opening a project evaluates its build files, as the editor always has.");
        AutomationProperties.SetName(scenes, "Scene shown in the graph");
        AutomationProperties.SetName(contents, "Parts of the scene");
        AutomationProperties.SetName(Canvas, "Drawing of the scene's steps");
        Canvas.MapChanged += () => AutomationProperties.SetItemStatus(Canvas, Canvas.MapPlace == null ? "All of it is on screen" : "Part of it is on screen, with a map of the scene");
        AutomationProperties.SetHelpText(Canvas, "Arrow keys move from step to step. Space goes to a step's code. Enter opens what it leads to. When only part of the scene is on screen, a small map of all of it stands at the edge; it is for the mouse. Turn on As a list to read the steps as text.");
        AutomationProperties.SetName(status, "What the graph shows");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        asList.IsCheckedChanged += (_, _) =>
        {
            ArrangePage();
            Explain();
            list.Show(list.IsVisible ? Canvas.Graph : null);
        };
        nothing.Children.AddRange([nothingHere, howToGetIt]);
        Canvas.Shown += view =>
        {
            if (list.IsVisible) list.Show(view);
            nothing.IsVisible = view.Nodes.All(n => n.Rows.Count == 0);
            (nothingHere.Text, howToGetIt.Text) = scene?.Logic.StepCount > 0
                ? ("Every step here is hidden right now", "Turn on Visual changes or Code details to see them.")
                : ("This scene does nothing of its own yet", "Its steps appear here as soon as its code does something.");
        };
        list.Chosen += (node, row) => Canvas.Select(node, row);
        list.PointerReleased += (_, _) => { if (list.SelectedItem is StepTextList.Line line) Canvas.Select(line.Node, line.Row); };
        list.Opened += OnOpened;
        ToolTip.SetTip(aboutGame, "What the game is about, on one page");
        aboutGame.Click += (_, _) => Open(new LogicPage.Front());
        front.Chosen += GoTo;
        front.PictureAsked += () => _ = TakePictureAsync();
        // After the layout and not during it: a text that goes in the middle of one leaves its gap
        // behind. What the others need for the new width is known by then too.
        SizeChanged += (_, _) => ExplainSoon();
        DockPanel.SetDock(back, Dock.Left);
        DockPanel.SetDock(tools, Dock.Right);
        heading.Margin = new Thickness(12, 0);
        bar.Children.AddRange([back, tools, heading]);

        DockPanel.SetDock(scenes, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        left.Children.AddRange([scenes, status, contents]);

        DockPanel.SetDock(previewFrame, Dock.Top);
        var whereBar = new Border { Padding = new Thickness(10, 7), Background = Brush.Parse("#262A33"), Child = where };
        DockPanel.SetDock(whereBar, Dock.Top);
        right.Children.AddRange([previewFrame, whereBar, sourceScroll]);

        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(playNote, Dock.Top);
        DockPanel.SetDock(legend, Dock.Bottom);
        DockPanel.SetDock(about, Dock.Top);
        middle.Children.AddRange([about, bar, playNote, legend, new Panel { Children = { Canvas, list, nothing, front } }]);

        grid.ColumnDefinitions = new ColumnDefinitions("230,*,0,0");
        var splitter = new GridSplitter { Background = Brush.Parse("#2B303A") };
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(splitter, 2);
        Grid.SetColumn(right, 3);
        grid.Children.AddRange([left, middle, splitter, right]);
        Content = grid;
        DetachedFromVisualTree += (_, _) => { reading?.Cancel(); fading.Stop(); StopPlaying(); };
        ShowSource(null);
    }

    public GraphCanvas Canvas { get; } = new();
    public GamePreview Preview { get; } = new();
    public SceneLogic? Scene => scene?.Logic;
    public string Status => status.Text ?? "";
    public LogicPage Page { get; private set; } = new LogicPage.Overview();
    public bool IsPlaying => Preview.Game != null;

    // The code has moved on from what is running, so its lines no longer match the graph's.
    public bool IsBehind => unread != null;

    // On a system where the game would still use the player's own folders, Play stays off unless
    // the host turns this on.
    public bool AllowRealSaves { get => allowRealSaves; set { allowRealSaves = value; OfferPlay(); } }

    private bool allowRealSaves;

    // Windows decides where a program's folders are without asking whoever started it, so a game
    // would write over the player's own saves. The game's process checks this again by itself.
    internal bool IsWindows { get => isWindows; set { isWindows = value; OfferPlay(); } }

    private bool isWindows = OperatingSystem.IsWindows();

    private void OfferPlay()
    {
        play.IsEnabled = CanPlayHere && scene != null;
        playNote.Text = CanPlayHere ? PlayNote : NoPlayNote;
        TellAboutPlay();
    }

    private bool CanPlayHere => !isWindows || allowRealSaves;

    private void TellAboutPlay()
    {
        aboutPlay.IsVisible = ShowsPlay && hasPlayed && CanPlayHere;
        playNote.IsVisible = ShowsPlay && !previewFrame.IsVisible && (!aboutPlay.IsVisible || aboutPlay.IsChecked == true);
    }

    // A host can show the graph alone, and add Play when it is ready to.
    public bool ShowsPlay { get => play.IsVisible; set { play.IsVisible = value; TellAboutPlay(); if (!value) StopPlaying(); } }

    private bool compact;

    // For a narrow place beside something else: no list of contents, and the choice of scene
    // and the tools in two rows above the graph.
    public bool IsCompact
    {
        get => compact;
        set
        {
            if (compact == value) return;
            compact = value;
            left.IsVisible = !value;
            grid.ColumnDefinitions[0].Width = new GridLength(value ? 0 : 230);
            if (value)
            {
                left.Children.Remove(scenes);
                left.Children.Remove(status);
                bar.Children.Remove(tools);
                scenes.Width = 190;
                scenes.Margin = new Thickness(10, 0, 0, 0);
                DockPanel.SetDock(scenes, Dock.Left);
                bar.Children.Insert(1, scenes);
                tools.Margin = new Thickness(12, 0, 12, 8);
                DockPanel.SetDock(tools, Dock.Top);
                middle.Children.Insert(2, tools);
                DockPanel.SetDock(status, Dock.Bottom);
                middle.Children.Insert(3, status);
                right.Children.Remove(previewFrame);
                previewFrame.Height = 230;
                DockPanel.SetDock(previewFrame, Dock.Top);
                middle.Children.Insert(middle.Children.Count - 1, previewFrame);
            }
            else
            {
                bar.Children.Remove(scenes);
                middle.Children.Remove(tools);
                middle.Children.Remove(status);
                middle.Children.Remove(previewFrame);
                previewFrame.Height = 270;
                right.Children.Insert(0, previewFrame);
                scenes.Width = double.NaN;
                scenes.Margin = new Thickness(10, 10, 10, 6);
                DockPanel.SetDock(scenes, Dock.Top);
                left.Children.Insert(0, scenes);
                left.Children.Insert(1, status);
                tools.Margin = default;
                DockPanel.SetDock(tools, Dock.Right);
                bar.Children.Insert(1, tools);
                if (scene != null) FillContents(scene.Logic);
            }
        }
    }

    // How long what an edit changed stays marked.
    public TimeSpan ChangesShownFor { get; set; } = TimeSpan.FromSeconds(6);

    // What the last edit changed. Empty once the marks have faded.
    public LogicChanges Changes { get; private set; } = LogicChanges.None;

    // The game the graph on screen was read from.
    public LogicProject? Shown => shown;

    // An editor that shows the code itself can turn the panel's own copy off.
    public bool ShowsSource { get; set; } = true;

    // Finds what a line of code became and selects it. Stays on the page that is open when the
    // line is on it, and opens the behaviour it belongs to when it is not.
    public bool ShowLine(string filePath, int line)
    {
        if (scene is not { Logic: var logic }) return false;
        following = true;
        try
        {
            if (Pick()) return true;
            var places = logic.Events.Select(e => (Page: (LogicPage)new LogicPage.Event(e.Id), e.Body, e.Source)).Concat(logic.Methods.Values.Select(m => (Page: (LogicPage)new LogicPage.Method(m.Id), m.Body, m.Source)));
            var page = places.SelectMany(p => p.Body.Descendants().Select(s => (p.Page, s.Source)).Append((p.Page, p.Source))).Where(p => Holds(p.Source)).OrderBy(p => p.Source.EndLine - p.Source.StartLine).FirstOrDefault().Page;
            if (page == null) return false;
            Open(page);
            Pick();
            return true;
        }
        finally { following = false; }

        bool Holds(SourceSpan? span) => span != null && span.StartLine <= line && span.EndLine >= line && string.Equals(span.FilePath, filePath, StringComparison.Ordinal);

        bool Pick()
        {
            if (Canvas.Graph is not { } graph) return false;
            var (node, row, _) = graph.Nodes.SelectMany(n => n.Rows.SelectMany(r => (r.Sources.Count > 0 ? r.Sources : r.Source is { } one ? [one] : []).Select(s => (Node: n, Row: (GraphRow?)r, Span: s)))
                    .Concat(n.Source is { } whole ? [(n, null, whole)] : []))
                .Where(p => Holds(p.Span)).OrderBy(p => p.Span.EndLine - p.Span.StartLine).ThenBy(p => p.Row == null ? 1 : 0).FirstOrDefault();
            if (node == null) return false;
            // Somebody went to a line that is in the graph, so that is what they want to see.
            if (Page is LogicPage.Front) { Open(new LogicPage.Overview()); return Pick(); }
            if (Canvas.State.SelectedNode != node.Id || Canvas.State.SelectedRow != row) Canvas.Select(node, row);
            Canvas.Reveal(node, row);
            return true;
        }
    }

    // Brings what the last edit changed into view, opening the behaviour when it is not on this page.
    public void RevealChanges()
    {
        if (!Changes.Any || scene is not { Logic: var logic }) return;
        if (Page is LogicPage.Front) Open(new LogicPage.Overview());
        if (Canvas.State.Changes is not { Any: true } && Changes.Changed.FirstOrDefault() is { } first) Open(logic.Methods.ContainsKey(first) ? new LogicPage.Method(first) : new LogicPage.Event(first));
        if (Canvas.State.Changes is not { Any: true } marks || Canvas.Graph is not { } graph) return;
        var node = graph.Nodes.FirstOrDefault(n => n.Rows.Any(marks.Rows.Contains)) ?? graph.Nodes.First(n => marks.Nodes.Contains(n.Id));
        var row = node.Rows.FirstOrDefault(marks.Rows.Contains);
        Canvas.Reveal(node, row);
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
        // Freshly cloned, its packages have never been fetched, and nothing in it can be recognised.
        status.Text = opened.Compilation.GetTypeByMetadataName("GameEngine.Core.Scene") == null
            ? "The engine could not be found from this project. Build it once, and its scenes appear here."
            : "This project has no scenes.";
        Say("There is nothing to show yet", status.Text);
        return Task.CompletedTask;
    }

    // The same game after an edit. The page, the place on it and the last graph that could be
    // read all stay until the new one is ready.
    public Task UpdateAsync(LogicProject edited)
    {
        // The counts on screen belong to the code that is running. Beside newer code they would be
        // put on the wrong steps, so the graph waits with it.
        if (IsPlaying || starting != null)
        {
            unread = edited;
            status.Text = "The code has changed since Play started. This is the version that is running; stop it to see the new one.";
            return Task.CompletedTask;
        }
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

    // `since` is the game before an edit, when the scene is opened because of that edit: what
    // it changed is marked.
    public Task OpenSceneAsync(string name, LogicProject? since = null)
    {
        StopPlaying();
        return ReadAsync(name, isEdit: false, since);
    }

    private void ListScenes(string? selected)
    {
        filling = true;
        var names = project?.Scenes.Select(s => s.Name).ToList() ?? [];
        if (scenes.ItemsSource is not List<string> listed || !listed.SequenceEqual(names)) scenes.ItemsSource = names;
        scenes.SelectedItem = selected;
        filling = false;
    }

    private async Task ReadAsync(string name, bool isEdit, LogicProject? since = null)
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
            if (!samePlace) { history.Clear(); toggled.Clear(); }
            var logic = read.Logic;
            var before = samePlace ? previous ?? scene!.Logic
                : since != null && since.Scenes.Any(s => s.Name == name) ? (await workspace.ReadAsync(since, name, cancel.Token)).Value?.Logic : null;
            var page = samePlace ? Page : new LogicPage.Front();
            var options = Options(logic, page);
            // Comparing and laying out a large scene takes longer than a key press may wait.
            var (view, changes, marks, brief) = await Task.Run(() =>
            {
                var told = page is LogicPage.Front ? BriefWriter.Write(read) : null;
                var laid = Build(logic, page, options);
                if (before == null) return (laid, LogicChanges.None, GraphChanges.None, told);
                var news = LogicChanges.Between(before, logic);
                return (laid, news, news.Any ? GraphChanges.Between(Build(before, page, options), laid, news.Changed) : GraphChanges.None, told);
            }, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            scene = read;
            OfferPlay();
            shown = from;
            Changes = changes;
            previous = changes.Any ? before : null;
            filling = true;
            scenes.SelectedItem = name;
            if (!compact) FillContents(logic);
            filling = false;
            Tell(logic, changes);
            // The reader may have turned the page while this one was being laid out.
            if (samePlace && Page != page || !Same(options, Options(logic, page))) Refresh(keepPlace: samePlace);
            else
            {
                Page = page;
                back.IsEnabled = history.Count > 0;
                heading.Text = Title(logic, page);
                Canvas.Show(view, samePlace, compact, StartOn(view, marks));
                Mark(marks);
                if (brief != null) ShowFront(brief);
                ArrangePage();
            }
            if (changes.Any) { changedAt = DateTime.UtcNow; fading.Start(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception problem) { Tell(problem); }
        finally { if (reading == cancel) reading = null; cancel.Dispose(); }
    }

    private static bool Same(ViewOptions a, ViewOptions b) => (a.ShowLooks, a.ShowCode, a.ExpandDepth) == (b.ShowLooks, b.ShowCode, b.ExpandDepth) && a.Toggled.SetEquals(b.Toggled);

    private static string Count(int number, string what) => $"{number} {what}{(number == 1 ? "" : "s")}";

    private void Tell(SceneLogic logic, LogicChanges changes)
    {
        int files = logic.Bodies.SelectMany(b => b.Descendants()).Select(s => s.Source.FilePath).Distinct().Count();
        var told = new List<string>();
        if (changes.Titles.Count > 0) told.Add("Changed: " + string.Join(", ", changes.Titles.Take(4)) + (changes.Titles.Count > 4 ? $" and {changes.Titles.Count - 4} more" : "") + ".");
        if (changes.Removed.Count > 0) told.Add("Gone: " + string.Join(", ", changes.Removed.Take(4)) + (changes.Removed.Count > 4 ? $" and {changes.Removed.Count - 4} more" : "") + ".");
        status.Text = told.Count > 0 ? string.Join(" ", told) : logic.StepCount == 0 ? "No steps yet." : $"{Count(logic.Events.Count, "trigger")} and {Count(logic.Methods.Count, "behaviour")}, read from {Count(files, "source file")}."
            + (logic.ErrorCount > 0 ? $" The code has {Errors(logic.ErrorCount)}, so parts may be missing or shown as code." : "");
        if (ending == null) return;
        status.Text = ending + "\n" + status.Text;
        ending = null;
    }

    private void Mark(GraphChanges marks) => Canvas.State = Canvas.State with { Changes = marks.Any ? marks : null, ChangeStrength = 1, SelectedRow = null };

    private void Fade()
    {
        double left = 1 - (DateTime.UtcNow - changedAt) / ChangesShownFor;
        if (left > 0) { Canvas.State = Canvas.State with { ChangeStrength = (float)Math.Min(1, left * 2) }; return; }
        fading.Stop();
        previous = null;
        Changes = LogicChanges.None;
        Canvas.State = Canvas.State with { Changes = null };
        if (scene != null && !IsPlaying) Tell(scene.Logic, Changes);
    }

    private static string Errors(int count) => count == 1 ? "1 error" : $"{count} errors";

    // For a host to say why there is nothing newer to show.
    // With nothing drawn yet it stands in the middle, where somebody looks for the graph.
    public void Tell(string message)
    {
        status.Text = message;
        if (Canvas.Graph == null) Say("There is nothing to show yet", message);
    }

    // Another game is being opened. The first reading takes seconds, more on a busy machine, and
    // the last game's graph must not stand there meanwhile.
    public void BeginReading()
    {
        StopPlaying();
        reading?.Cancel();
        (project, shown, scene, previous, unread) = (null, null, null, null, null);
        history.Clear();
        toggled.Clear();
        back.IsEnabled = false;
        heading.Text = "";
        ListScenes(null);
        contents.Items.Clear();
        foreach (var (picture, _) in pictures.Values) picture.Dispose();
        pictures.Clear();
        front.IsVisible = false;
        Canvas.Clear();
        list.Show(null);
        // Another game: whoever wrote it, what Play does has to be said again.
        hasPlayed = false;
        aboutPlay.IsChecked = false;
        OfferPlay();
        status.Text = "";
        Say("Reading the game's code\u2026", "The first time takes a few seconds.");
    }

    private void Say(string what, string how)
    {
        (nothingHere.Text, howToGetIt.Text) = (what, how);
        nothing.IsVisible = true;
    }

    private void Tell(Exception problem) => status.Text = "The graph could not be drawn: " + problem.Message;

    private void FillContents(SceneLogic logic)
    {
        contents.Items.Clear();
        Add("About the game", new LogicPage.Front());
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
        var options = Options(scene.Logic, Page);
        var view = Build(scene.Logic, Page, options);
        heading.Text = Title(scene.Logic, Page);
        var marks = previous != null ? GraphChanges.Between(Build(previous, Page, options), view, Changes.Changed) : GraphChanges.None;
        Canvas.Show(view, keepPlace, compact, StartOn(view, marks));
        Mark(marks);
        if (Page is LogicPage.Front) ShowFront(BriefWriter.Write(scene));
        ArrangePage();
    }

    // The front page lies over the drawing of the whole scene, which its lines lead into.
    private void ArrangePage()
    {
        bool isFront = Page is LogicPage.Front && scene != null;
        front.IsVisible = isFront;
        Canvas.Focusable = !isFront;
        looks.IsVisible = details.IsVisible = asList.IsVisible = !isFront;
        aboutGame.IsVisible = !isFront && scene != null;
        list.IsVisible = !isFront && asList.IsChecked == true;
        Canvas.IsVisible = !list.IsVisible;
        ExplainSoon();
    }

    private void ShowFront(GameBrief brief)
    {
        front.Show(brief);
        TellPicture();
    }

    // To the card a line is about, with the page to come back to.
    private void GoTo(BriefLine line)
    {
        Open(new LogicPage.Overview());
        if (line.Target == GameBrief.WholeScene) return;
        if (Canvas.Graph?.Nodes.FirstOrDefault(n => n.Id == line.Target) is { Style: NodeStyle.State } stage)
        {
            Highlight(stage, null);
            return;
        }
        var place = line.Step ?? line.Source;
        if (!ShowLine(place.FilePath, place.StartLine) && scene != null)
            Open(scene.Logic.Methods.ContainsKey(line.Target) ? new LogicPage.Method(line.Target) : new LogicPage.Event(line.Target));
        else if (Canvas.Graph?.Nodes.FirstOrDefault(n => n.Id == Canvas.State.SelectedNode) is { } found) RevealAgain(found, Canvas.State.SelectedRow);
    }

    // Selects and shows without moving the caret of an editor beside it.
    private void Highlight(GraphNode node, GraphRow? row)
    {
        following = true;
        try { Canvas.Select(node, row); }
        finally { following = false; }
        Canvas.Reveal(node, row);
        RevealAgain(node, row);
    }

    // The texts above the drawing come back when the front page goes, which leaves it less room.
    private void RevealAgain(GraphNode node, GraphRow? row) =>
        Dispatcher.UIThread.Post(() => { if (Canvas.Graph?.Nodes.Contains(node) == true && Canvas.State.SelectedNode == node.Id) Canvas.Reveal(node, row); }, DispatcherPriority.Background);

    private void TellPicture()
    {
        if (scene == null) return;
        bool has = pictures.TryGetValue(scene.Logic.Name, out var taken);
        front.ShowPicture(has ? taken.Picture : null, CanPlayHere && !isTakingPicture && (!has || taken.From != shown),
            isTakingPicture ? "Starting the game to take a picture…"
            : has ? taken.From == shown ? "The game, a third of a second after it starts" : "The game shortly after it starts, before the last change"
            : CanPlayHere ? "This runs the game for a moment, as Play does." : "No picture on Windows yet: the game would use your real saves.");
    }

    // Runs the scene for twenty frames, in a process and with folders of its own as Play does, and
    // keeps what it drew.
    public async Task TakePictureAsync()
    {
        if (isTakingPicture || !CanPlayHere || shown is not { } from || scene is not { } read) return;
        isTakingPicture = true;
        TellPicture();
        string? problem = null;
        try
        {
            (var traced, problem) = await workspace.CompileAsync(from, read.Logic.Name, CancellationToken.None);
            if (traced == null) return;
            using var game = await traced.StartAsync(1280, 800, allowRealSaves: AllowRealSaves);
            await game.AskAsync(new Worker.PlayRequest { Id = 0, Operation = Worker.PlayRequest.Advance, Ticks = [.. Enumerable.Repeat(1 / 60.0, 20)], Picture = true });
            problem = game.Problem;
            if (problem != null) return;
            var picture = new WriteableBitmap(new PixelSize(game.Width, game.Height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using (var pixels = picture.Lock()) game.ReadPicture(pixels.Address, pixels.RowBytes);
            if (pictures.Remove(read.Logic.Name, out var old)) old.Picture.Dispose();
            pictures[read.Logic.Name] = (picture, from);
        }
        catch (Exception failed) { problem = failed is TraceException ? failed.Message : "The game could not be started: " + (failed.InnerException ?? failed).Message; }
        finally
        {
            isTakingPicture = false;
            TellPicture();
            if (problem != null) front.ShowPicture(null, true, problem);
        }
    }

    // The note about brackets is for the drawing, and gives way to it where there is little room.
    // Playing ends in the middle of a layout too, when the window gets too small for the graph.
    private void ExplainSoon() => Dispatcher.UIThread.Post(Explain);

    // In a very small panel the line about what this is goes too.
    private void Explain()
    {
        if (Bounds.Height < 1) return;
        double taken = bar.DesiredSize.Height + (compact ? tools.DesiredSize.Height + status.DesiredSize.Height : 0) + (playNote.IsVisible ? playNote.DesiredSize.Height : 0) + (previewFrame.IsVisible && compact ? previewFrame.Height : 0);
        double left = Bounds.Height - taken;
        bool isPlayingBeside = compact && previewFrame.IsVisible;
        about.IsVisible = !isPlayingBeside && !front.IsVisible && left >= 240;
        legend.IsVisible = !list.IsVisible && !front.IsVisible && (isPlayingBeside || left >= 300);
    }

    // Beside the code a large scene cannot be read whole, so it opens on what changed last, or at
    // its beginning. The caret then takes it to the method it is in.
    private static GraphNode? StartOn(GraphView view, GraphChanges marks) =>
        view.Nodes.FirstOrDefault(n => n.Rows.Any(marks.Rows.Contains)) ?? view.Nodes.FirstOrDefault(n => marks.Nodes.Contains(n.Id));

    private ViewOptions Options(SceneLogic logic, LogicPage page) => new()
    {
        ShowLooks = looks.IsChecked == true, ShowCode = details.IsChecked == true,
        ExpandDepth = page is LogicPage.Everything && logic.StepCount <= 160 ? 6 : 0, Toggled = toggled.ToHashSet()
    };

    private static GraphView Build(SceneLogic logic, LogicPage page, ViewOptions options) => page switch
    {
        LogicPage.Everything => FlowBuilder.Everything(logic, options),
        LogicPage.Event e when logic.Events.FirstOrDefault(x => x.Id == e.Id) is { } item => FlowBuilder.Event(logic, item, options),
        LogicPage.Method m when logic.Methods.TryGetValue(m.Id, out var method) => FlowBuilder.Method(logic, method, options),
        LogicPage.Area a => OverviewBuilder.Area(logic, a.Name, options),
        _ => OverviewBuilder.Build(logic, options)
    };

    private static string? Title(SceneLogic logic, LogicPage page) => page switch
    {
        LogicPage.Everything => "Everything, step by step",
        LogicPage.Event e => logic.Events.FirstOrDefault(x => x.Id == e.Id)?.Title,
        LogicPage.Method m => logic.Methods.GetValueOrDefault(m.Id)?.Title,
        LogicPage.Area a => a.Name,
        LogicPage.Front => "About the game",
        _ => "Overview"
    };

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
        if (!CanPlayHere) { status.Text = NoPlayNote; return; }
        starting?.Cancel();
        ending = null;
        var cancel = starting = new CancellationTokenSource();
        try
        {
            play.Content = "Cancel";
            status.Text = "Getting " + read.Logic.Name + " ready to play…";
            var (traced, problem) = await workspace.CompileAsync(from, read.Logic.Name, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            if (traced == null) { status.Text = problem; play.Content = "Play and trace"; return; }
            previewFrame.IsVisible = true;
            hasPlayed = true;
            TellAboutPlay();
            Explain();
            await Preview.PlayAsync(traced, cancel.Token, AllowRealSaves);
            // Beside the code the graph needs the room, and the note was there before the press.
            status.Text = (from == project ? "Playing. " : "Playing the last version without errors. ") + (compact ? "Its saves go to a temporary folder." : PlayNote);
            legend.Text = GraphPainter.CountsLegend + (compact ? "" : "\n" + GraphPainter.RowsLegend);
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
        if (IsPlaying && scene != null) Tell(scene.Logic, LogicChanges.None);
        Preview.Dispose();
        Stopped = Preview.Ended;
        play.Content = "Play and trace";
        legend.Text = GraphPainter.RowsLegend;
        previewFrame.IsVisible = false;
        TellAboutPlay();
        ExplainSoon();
        Canvas.State = Canvas.State with { Heat = null, Count = null, Current = null };
        if (unread is { } edited) { unread = null; _ = UpdateAsync(edited); }
    }

    // Done when the last game's process is gone and its folder is deleted.
    public Task Stopped { get; private set; } = Task.CompletedTask;

    public async Task StepAsync(double seconds)
    {
        try
        {
            await Preview.StepAsync(seconds);
            if (Preview is not { Heat: { } heat, Game: { } game }) return;
            Canvas.State = Canvas.State with { Heat = site => heat[site], Count = heat.Count, Current = game.CurrentStages() };
            if (game.Problem is { } problem) EndWith(problem);
            else if (!game.IsOnTracedScene) status.Text = "The game has moved to another scene. Counts here stay as they were.";
        }
        catch (Exception problem) { EndWith("The game stopped: " + problem.Message); }
    }

    // It has ended by itself, so there is nothing left to stop. What happened stays readable, also
    // when an edit was waiting for the game to end and is shown now.
    private void EndWith(string problem)
    {
        bool editWaits = unread != null;
        StopPlaying();
        status.Text = problem;
        ending = editWaits ? problem : null;
    }

    private string? ending;

    // The side column takes room from the graph, so it waits until there is something in it.
    private void RevealSide()
    {
        // Beside something else there is no room for a third column; the game goes above the graph.
        if (compact || grid.ColumnDefinitions[3].Width.Value > 0) return;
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
        if (!following) SourcePicked?.Invoke(span);
    }
}
