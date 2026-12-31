using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GameEngine.Editor.Controls;
using GameEngine.Editor.Graph.Controls;
using GameEngine.Editor.Graph.Runtime;
using GameEngine.Editor.ViewModels;
using Microsoft.CodeAnalysis;
using ReactiveUI.Primitives;
using Microsoft.CodeAnalysis.CSharp;

namespace GameEngine.Editor.Tests;

// The graph beside the code editor, in the real window. An agent is anything that writes the
// project's files while the window is open.
public class LogicGraphTests
{
    private const string Scene = """
        using System; using GameEngine.Core; using GameEngine.Core.Systems;
        public class HopScene : Scene
        {
            private int score;
            private readonly Rules rules = new();
            public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset) { score = 0; }
            public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
            {
                if (score > 3)
                    Win();
                rules.Tick();
            }
            private void Win()
            {
                score = 100;
            }
        }
        """;

    private const string Rules = "public class Rules\n{\n    private int lives;\n    public void Tick()\n    {\n        lives++;\n    }\n}\n";

    private const string Other = """
        using System; using GameEngine.Core; using GameEngine.Core.Systems;
        public class MenuScene : Scene
        {
            private readonly Choices choices = new();
            public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset) => choices.Pick();
        }
        """;

    private string _folder = null!;
    private int _opened;
    private AssetEditorWindow _window = null!;
    private CodeAndGraph _panel = null!;

    private AssetEditorViewModel Editor => (AssetEditorViewModel)_window.DataContext!;
    private LogicPanel Graph => _panel.Graph;
    private string PathOf(string file) => Path.Combine(_folder, file);
    private IEnumerable<string> Rows => Graph.Canvas.Graph!.Nodes.SelectMany(node => node.Rows).Select(row => row.Text);
    private IEnumerable<string> Marked => Graph.Canvas.State.Changes?.Rows.Select(row => row.Text) ?? [];

    private void Open(EditorTab tab = EditorTab.Code)
    {
        _folder = Directory.CreateTempSubdirectory("ge-graph-").FullName;
        File.WriteAllText(PathOf("Hop.csproj"), "<Project />");
        File.WriteAllText(PathOf("HopScene.cs"), Scene);
        File.WriteAllText(PathOf("Rules.cs"), Rules);
        File.WriteAllText(PathOf("MenuScene.cs"), Other);
        File.WriteAllText(PathOf("Choices.cs"), "public class Choices { private int picked; public void Pick() => picked = 2; }");
        Show(PathOf("Hop.csproj"), (project, _) => { _opened++; return Task.FromResult(LogicProject.From(project, Compile())); }, tab);
    }

    private void Show(string project, Func<string, CancellationToken, Task<LogicProject>>? open, EditorTab tab = EditorTab.Code)
    {
        _opened = 0;
        _window = new AssetEditorWindow { Width = 1500, Height = 900 };
        _window.Show();
        Editor.SelectedTab = (int)EditorTab.Code;
        Dispatcher.UIThread.RunJobs();
        _panel = _window.GetVisualDescendants().OfType<CodeAndGraph>().Single();
        // Before there is a project, because the window's own timer may look for one at any moment.
        _panel.OpenProject = open;
        Editor.SelectedTab = (int)tab;
        Dispatcher.UIThread.RunJobs();
        Editor.ProjectEditor.ProjectFolderPath = project;
        Editor.Live.Open(project, Path.Combine(Path.GetTempPath(), "ge-graph-state-" + Guid.NewGuid().ToString("N")));
    }

    private CSharpCompilation Compile() => CSharpCompilation.Create("Hop",
        Directory.GetFiles(_folder, "*.cs").Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file)),
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    [TearDown]
    public void Close()
    {
        _window?.Close();
        if (_folder != null && Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
        _folder = null!;
    }

    // What the window's own timers do, until the graph has caught up.
    private void Wait(Func<bool> until, int seconds = 20)
    {
        var clock = Stopwatch.StartNew();
        while (!until())
        {
            if (clock.Elapsed.TotalSeconds > seconds)
                Assert.Fail($"Nothing came of it. The graph says: {Graph.Status}. Rows: {string.Join(" | ", Graph.Canvas.Graph?.Nodes.SelectMany(n => n.Rows).Select(r => r.Text) ?? [])}");
            Editor.Live.Tick();
            _panel.Tick();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(10);
        }
    }

    private void Edit(string file)
    {
        Editor.Code.Show(PathOf(file));
        Wait(() => _panel.IsSettled && Graph.Scene != null);
        // Most tests here are about the drawing behind the first page.
        if (Graph.Page is LogicPage.Front)
        {
            Graph.Open(new LogicPage.Overview(), remember: false);
            Render();
        }
    }

    private AvaloniaEdit.TextEditor Code => _window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single();

    [AvaloniaTest]
    public void TheGraphShowsTheSceneInTheFileBeingEdited()
    {
        Open();
        Edit("MenuScene.cs");
        Assert.That(Graph.Scene!.Name, Is.EqualTo("MenuScene"));

        Edit("HopScene.cs");
        Wait(() => Graph.Scene!.Name == "HopScene");
        Assert.That(Rows, Does.Contain("Win"));
        Assert.That(_opened, Is.EqualTo(1), "the project is opened once");
    }

    [AvaloniaTest]
    public void AFileThatIsNotASceneShowsTheSceneThatUsesIt()
    {
        Open();
        Edit("HopScene.cs");
        Edit("Rules.cs");
        Assert.That(Graph.Scene!.Name, Is.EqualTo("HopScene"));

        Editor.Code.Show(PathOf("Choices.cs"));
        Wait(() => Graph.Scene!.Name == "MenuScene");
    }

    [AvaloniaTest]
    public void TypingReachesTheGraphBeforeItIsSaved()
    {
        Open();
        Edit("HopScene.cs");

        Code.Document.Replace(Code.Text.IndexOf("score = 100", StringComparison.Ordinal), "score = 100".Length, "score = 250");
        Wait(() => Rows.Any(row => row.Contains("250")));

        Assert.That(File.ReadAllText(PathOf("HopScene.cs")), Does.Not.Contain("250"));
        Assert.That(Marked, Is.EqualTo(new[] { "Score = 250" }));
    }

    [AvaloniaTest]
    public void WhatAnAgentChangesIsMarkedAndNamedAndFades()
    {
        Open();
        Edit("HopScene.cs");
        Graph.ChangesShownFor = TimeSpan.FromSeconds(1.5);

        File.WriteAllText(PathOf("Rules.cs"), Rules.Replace("lives++;", "lives++;\n        if (lives > 9) lives = 0;"));
        Wait(() => Rows.Contains("Lives = 0"));

        Assert.That(Marked, Is.EqualTo(new[] { "Lives = 0" }));
        Assert.That(Graph.Status, Is.EqualTo("Changed: Tick."));
        Wait(() => Graph.Canvas.State.Changes == null);
        Assert.That(Graph.Status, Does.Not.Contain("Changed"));
    }

    [AvaloniaTest]
    public void AChangeThatTurnsTheEditorToAnotherSceneIsMarkedThere()
    {
        Open();
        Edit("HopScene.cs");

        File.WriteAllText(PathOf("Choices.cs"), "public class Choices { private int picked; public void Pick() => picked = 7; }");
        Editor.Code.Show(PathOf("Choices.cs"));
        Wait(() => Graph.Scene!.Name == "MenuScene" && Marked.Any());

        Assert.That(Marked, Is.EqualTo(new[] { "Picked = 7" }));
    }

    [AvaloniaTest]
    public void WhatIsFollowedIsLargeEnoughToRead()
    {
        Open();
        Edit("HopScene.cs");
        Graph.Canvas.Look(default, 0.2f);

        Code.TextArea.Caret.Line = 16;
        Wait(() => Graph.Canvas.Zoom >= GraphCanvas.Readable);
    }

    [AvaloniaTest]
    public void MovingCodeOrChangingACommentMarksNothing()
    {
        Open();
        Edit("HopScene.cs");

        File.WriteAllText(PathOf("HopScene.cs"), "// a note\n\n" + Scene);
        Wait(() => Graph.Scene!.Methods.Values.Single(m => m.Title == "Win").Source.StartLine == 15);

        Assert.That(Marked, Is.Empty);
    }

    [AvaloniaTest]
    public void HalfTypedCodeKeepsTheLastGraph()
    {
        Open();
        Edit("HopScene.cs");
        var before = Rows.ToList();

        Code.Document.Insert(Code.Text.IndexOf("score = 100", StringComparison.Ordinal), "if (");
        Wait(() => Graph.Status.Contains("last version without any", StringComparison.Ordinal));

        Assert.That(Rows, Is.EqualTo(before));
    }

    [AvaloniaTest]
    public void TheCaretLeadsToItsStep()
    {
        Open();
        Edit("HopScene.cs");

        Code.TextArea.Caret.Line = Code.Text.Split('\n').ToList().FindIndex(line => line.Contains("score = 100")) + 1;
        Wait(() => Graph.Canvas.State.SelectedRow?.Text == "Score = 100");

        Assert.That(Graph.Page, Is.EqualTo(new LogicPage.Overview()), "the page stays when the line is on it");
    }

    [AvaloniaTest]
    public void AStepLeadsToItsLineEvenInAnotherFile()
    {
        Open();
        Edit("HopScene.cs");
        var node = Graph.Canvas.Graph!.Nodes.First(n => n.Rows.Any(r => r.Text == "Lives +1"));

        Graph.Canvas.Select(node, node.Rows.First(r => r.Text == "Lives +1"));
        Wait(() => Editor.Code.Document!.FilePath.EndsWith("Rules.cs", StringComparison.Ordinal) && _panel.PointedLine == 6);

        Assert.That(Code.TextArea.Caret.Line, Is.EqualTo(6));
        Assert.That(Graph.Scene!.Name, Is.EqualTo("HopScene"));
    }

    // The reviewer's case: the same words in two methods, and the graph older than the code.
    [AvaloniaTest]
    public void AStepNeverLeadsIntoAnotherMethodWithTheSameWords()
    {
        Open();
        File.WriteAllText(PathOf("HopScene.cs"), Scene.Replace("    private void Win()", "    private void Lose()\n    {\n        score = 100;\n    }\n    private void Win()").Replace("        Win();", "        Win();\n        if (score < 0)\n            Lose();"));
        Edit("HopScene.cs");

        // Broken code keeps the last graph, while its lines move.
        Code.Document.Insert(Code.Text.IndexOf("    private int score;", StringComparison.Ordinal), "    void Broken( {\n\n\n\n");
        Wait(() => Graph.Status.Contains("last version without any", StringComparison.Ordinal));

        foreach (var method in new[] { "Win", "Lose" })
        {
            var node = Graph.Canvas.Graph!.Nodes.First(n => n.Title == method);
            Graph.Canvas.Select(node, node.Rows.First(r => r.Text == "Score = 100"));
            Wait(() => _panel.PointedLine > 0);
            var lines = Code.Text.Split('\n');
            Assert.That(lines.Take(_panel.PointedLine).Last(l => l.Contains("private void")), Does.Contain(method));
            Code.TextArea.Caret.Line = 1;
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    public void AStepThatIsGoneSaysSoAndMovesNothing()
    {
        Open();
        Edit("HopScene.cs");
        var node = Graph.Canvas.Graph!.Nodes.First(n => n.Title == "Win");
        var row = node.Rows.First(r => r.Text == "Score = 100");
        Code.Document.Replace(Code.Text.IndexOf("score = 100;", StringComparison.Ordinal), "score = 100;".Length, "score = ;");
        Code.TextArea.Caret.Line = 1;
        Dispatcher.UIThread.RunJobs();

        Graph.Canvas.Select(node, row);
        Wait(() => Graph.Status.Contains("has changed in Win", StringComparison.Ordinal));

        Assert.That((_panel.PointedLine, Code.TextArea.Caret.Line), Is.EqualTo((0, 1)));
    }

    [AvaloniaTest]
    public void TheCodeIsStillFollowedWithoutItsProjectFile()
    {
        Open();
        Edit("HopScene.cs");
        File.Delete(PathOf("Hop.csproj"));

        File.WriteAllText(PathOf("Rules.cs"), Rules.Replace("lives++;", "lives += 5;"));
        Wait(() => Rows.Contains("Lives +5"));
        Assert.That(_opened, Is.EqualTo(1));
    }

    [AvaloniaTest]
    public void AProjectThatIsNotThereIsNotCalledUpToDate()
    {
        Open();
        Edit("HopScene.cs");

        Editor.ProjectEditor.ProjectFolderPath = PathOf("Gone.csproj");
        _panel.Tick();

        Assert.That(_panel.IsSettled, Is.False);
        Assert.That(Graph.Status, Does.Contain("no project file"));
    }

    [AvaloniaTest]
    public void ThePanelSaysWhatItIsAndCanBeReadWithoutTheDrawing()
    {
        Open();
        Edit("HopScene.cs");
        var names = _panel.GetVisualDescendants().OfType<Control>().Select(Avalonia.Automation.AutomationProperties.GetName).OfType<string>().ToList();
        Assert.That(names, Is.SupersetOf(new[] { "Scene shown in the graph", "Drawing of the scene's steps", "Logic graph" }));
        Assert.That(_panel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text), Has.Some.StartsWith("What this scene does, in plain words"));

        _panel.GetVisualDescendants().OfType<CheckBox>().Single(b => Equals(b.Content, "As a list")).IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        var list = _panel.GetVisualDescendants().OfType<StepTextList>().Single();
        var peer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(list);
        Assert.That(Spoken(peer).ToList(), Has.Some.Contains("if score > 3: Win"));

        Assert.That(list.GetRealizedContainers().Select(c => Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(c).GetName()), Has.Some.EqualTo("Win").And.None.Empty, "an item says its own name");

        list.SelectedItem = list.Items.OfType<StepTextList.Line>().First(l => l.Text.Trim() == "Score = 100");
        list.ScrollIntoView(list.SelectedIndex);
        Dispatcher.UIThread.RunJobs();
        Assert.That(list.ContainerFromIndex(list.SelectedIndex)!.Focus(), Is.True);
        _window.KeyPress(Avalonia.Input.Key.Space, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Space, " ");
        Wait(() => _panel.PointedLine == 15);

        static IEnumerable<string> Spoken(Avalonia.Automation.Peers.AutomationPeer peer) => peer.GetChildren().SelectMany(child => Spoken(child).Prepend(child.GetName()));
    }

    [AvaloniaTest]
    public void TheGraphCanBeWalkedWithTheKeyboard()
    {
        Open();
        Edit("HopScene.cs");
        Graph.Canvas.Focus();

        void Key(Avalonia.Input.Key key, Avalonia.Input.PhysicalKey physical) { _window.KeyPress(key, Avalonia.Input.RawInputModifiers.None, physical, null); Dispatcher.UIThread.RunJobs(); }
        var reached = new HashSet<string>();
        for (var i = 0; i < 40; i++)
        {
            Key(Avalonia.Input.Key.Down, Avalonia.Input.PhysicalKey.ArrowDown);
            if (Graph.Canvas.State.SelectedRow?.Text is not { } text)
                continue;
            reached.Add(text);
            if (text == "Score = 100")
                break;
        }

        Assert.That(reached, Is.SupersetOf(new[] { "Win", "Score = 100" }));
        Assert.That(_panel.PointedLine, Is.Zero, "moving about goes nowhere yet");
        Key(Avalonia.Input.Key.Space, Avalonia.Input.PhysicalKey.Space);
        Wait(() => _panel.PointedLine == 15);

        Graph.Canvas.Focus();
        Key(Avalonia.Input.Key.Enter, Avalonia.Input.PhysicalKey.Enter);
        Assert.That(Graph.Page, Is.InstanceOf<LogicPage.Method>());
    }

    [AvaloniaTest]
    public void ASmallWindowKeepsTheCodeUsable()
    {
        Open();
        Edit("HopScene.cs");
        _window.Width = 760;
        _window.Height = 480;
        Dispatcher.UIThread.RunJobs();
        _window.CaptureRenderedFrame();

        var toggle = _panel.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(b => Equals(b.Content, "Graph"));
        Assert.That((Code.IsEffectivelyVisible, Graph.IsEffectivelyVisible, toggle.IsEffectivelyVisible), Is.EqualTo((true, false, true)));
        Assert.That(Code.Bounds.Width, Is.GreaterThan(400));
        Assert.That(Overlaps(toggle, _panel.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "CaretStatus")), Is.False);

        toggle.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.That((Code.IsEffectivelyVisible, Graph.IsEffectivelyVisible), Is.EqualTo((false, true)));
        Assert.That(Graph.Bounds.Width, Is.GreaterThan(600));

        var win = Graph.Canvas.Graph!.Nodes.First(n => n.Title == "Win");
        Graph.Canvas.Select(win, win.Rows.First(r => r.Text == "Score = 100"));
        Wait(() => _panel.PointedLine == 15 && Code.IsEffectivelyVisible);

        _window.Width = 1500;
        Dispatcher.UIThread.RunJobs();
        _window.CaptureRenderedFrame();
        Assert.That((Code.IsEffectivelyVisible, Graph.IsEffectivelyVisible), Is.EqualTo((true, true)));

        bool Overlaps(Control a, Control b) => Place(a).Intersects(Place(b));
        Avalonia.Rect Place(Control c) => new(Avalonia.VisualExtensions.TranslatePoint(c, default, _window)!.Value, c.Bounds.Size);
    }

    // The largest scene, so that nothing fits by luck.
    [AvaloniaTest]
    public void ALargeSceneOpensReadableAndCardsAreShownWhole()
    {
        var root = typeof(LogicGraphTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepositoryRoot").Value!;
        Show(Path.Combine(root, "GameEngine.Demo", "GameEngine.Demo.csproj"), null);
        Editor.Code.Show(Path.Combine(root, "GameEngine.Demo", "SceneEmberbrook.cs"));
        Wait(() => _panel.IsSettled && Graph.Scene?.Name == "SceneEmberbrook", 90);
        Graph.Open(new LogicPage.Overview(), remember: false);
        Render();
        var canvas = Graph.Canvas;
        Assert.That(canvas.Zoom, Is.GreaterThanOrEqualTo(GraphCanvas.Readable));
        Assert.That(canvas.Graph!.Nodes.Any(IsWhole), Is.True, "it opens on a card, not between them");

        var card = canvas.Graph.Nodes.Where(n => n.Rows.Count > 1 && n.Bounds.Height * canvas.Zoom < canvas.Bounds.Height - 60).Last();
        canvas.Reveal(card, card.Rows[0]);
        Wait(() => IsWhole(card));

        Press("Whole scene");
        Assert.That(canvas.Zoom, Is.LessThan(GraphCanvas.Readable));
        Assert.That(canvas.Graph.Nodes.All(IsWhole), "the whole scene means all of it");

        bool IsWhole(GameEngine.Editor.Graph.Layout.GraphNode node)
        {
            var (left, right) = (node.Bounds.Left * canvas.Zoom + canvas.Pan.X, node.Bounds.Right * canvas.Zoom + canvas.Pan.X);
            var (top, bottom) = (node.Bounds.Top * canvas.Zoom + canvas.Pan.Y, node.Bounds.Bottom * canvas.Zoom + canvas.Pan.Y);
            return left >= 0 && right <= canvas.Bounds.Width && top >= 0 && bottom <= canvas.Bounds.Height;
        }

        void Press(string name)
        {
            _panel.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, name)).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
    }

    // Somebody has dragged the graph to look at something. Neither their typing nor an agent's edit
    // may pull it back to where the caret happens to be; moving the caret does.
    [TestCase("typing"), TestCase("an agent")]
    [AvaloniaTest]
    public void OnlyTheCaretMovesTheViewBackToItself(string editedBy)
    {
        Open();
        Edit("HopScene.cs");
        Code.TextArea.Caret.Line = LineOf("private void Win()");
        Wait(() => Graph.Canvas.State.SelectedNode != null);
        var canvas = Graph.Canvas;
        canvas.Look(new SkiaSharp.SKPoint(-3000, -2000), 1);
        var before = Graph.Shown;

        if (editedBy == "typing")
        {
            Code.TextArea.Focus();
            _window.KeyTextInput(" ");
        }
        else
            File.WriteAllText(PathOf("HopScene.cs"), Scene.Replace("    private int score;", "    // a note from somebody else\n    private int score;"));

        Wait(() => _panel.IsSettled && Graph.Shown != before, 60);
        Pump(600);
        Assert.That((canvas.Pan, canvas.Zoom), Is.EqualTo((new SkiaSharp.SKPoint(-3000, -2000), 1f)));

        Code.TextArea.Caret.Line = LineOf("public override void Update(");
        Wait(() => canvas.Pan != new SkiaSharp.SKPoint(-3000, -2000));
    }

    [AvaloniaTest]
    public void ASceneWithNothingInItSaysSo()
    {
        Open();
        File.WriteAllText(PathOf("HopScene.cs"), Scene[..Scene.IndexOf("    private int score;", StringComparison.Ordinal)] + "    public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset) { }\n}\n");
        Edit("HopScene.cs");

        IEnumerable<string> Said() => _panel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "");
        Assert.That(Graph.Canvas.Graph!.Nodes.Any(n => n.Rows.Count > 0), Is.False);
        Assert.That(Said(), Has.Some.Contains("does nothing of its own yet"));

        Editor.Code.Show(PathOf("MenuScene.cs"));
        Wait(() => Graph.Scene!.Name == "MenuScene");
        Assert.That(Said(), Has.None.Contains("does nothing of its own yet"));
    }

    [AvaloniaTest]
    public void TheBorderStaysWhereItWasPut()
    {
        Open();
        Edit("HopScene.cs");
        Drag(-120);
        var put = Graph.Bounds.Width;
        var toggle = _panel.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(b => Equals(b.Content, "Graph"));

        toggle.IsChecked = false;
        Render();
        toggle.IsChecked = true;
        Render();
        Assert.That(Graph.Bounds.Width, Is.EqualTo(put).Within(2), "after hiding the graph and showing it again");

        var width = _window.Width;
        _window.Width = 760;
        Render();
        _window.Width = width;
        Render();
        Assert.That(Graph.Bounds.Width, Is.EqualTo(put).Within(2), "after a small window");

        toggle.IsChecked = false;
        _window.Width = 760;
        Render();
        _window.Width = width;
        Render();
        Assert.That(Graph.IsEffectivelyVisible, Is.False, "a graph that was hidden by hand stays hidden");
    }

    // The list of files is part of the code's side, and must not eat up what is kept for the code.
    [AvaloniaTest]
    public void TheCodeCannotBeSqueezedAway()
    {
        Open();
        Edit("HopScene.cs");
        Drag(-900);
        Assert.That(Code.Bounds.Width, Is.GreaterThan(320));
        Drag(1200);
        Assert.That(Graph.Bounds.Width, Is.GreaterThan(320));
    }

    [AvaloniaTest]
    public void TheBorderBetweenCodeAndGraphCanBeDragged()
    {
        Open();
        Edit("HopScene.cs");
        var (before, middle) = (Graph.Bounds.Width, Middle());
        Drag(-60);
        Assert.That(Graph.Bounds.Width, Is.EqualTo(before + 60).Within(8));
        Assert.That(Middle(), Is.EqualTo(middle).Within(1), "the same part of the graph stays in the middle");

        double Middle() => (Graph.Canvas.Bounds.Width / 2 - Graph.Canvas.Pan.X) / Graph.Canvas.Zoom;
    }

    private void Drag(double by)
    {
        var border = _panel.GetVisualDescendants().OfType<GridSplitter>().Single(s => Avalonia.Automation.AutomationProperties.GetName(s) == "Border between code and graph");
        var from = Avalonia.VisualExtensions.TranslatePoint(border, new Avalonia.Point(2, 200), _window)!.Value;
        _window.MouseDown(from, Avalonia.Input.MouseButton.Left);
        _window.MouseMove(from.WithX(from.X + by / 2));
        _window.MouseMove(from.WithX(from.X + by));
        _window.MouseUp(from.WithX(from.X + by), Avalonia.Input.MouseButton.Left);
        Render();
    }

    private void Render()
    {
        Dispatcher.UIThread.RunJobs();
        _window.CaptureRenderedFrame();
        Dispatcher.UIThread.RunJobs();
    }

    private void Pump(int milliseconds)
    {
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < milliseconds; Thread.Sleep(5))
        {
            _panel.Tick();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private int LineOf(string code) => Code.Document.GetLineByOffset(Code.Text.IndexOf(code, StringComparison.Ordinal)).LineNumber;

    [AvaloniaTest]
    public void TheMapInTheCornerLeadsToAnyPartOfALargeScene()
    {
        var root = typeof(LogicGraphTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepositoryRoot").Value!;
        Show(Path.Combine(root, "GameEngine.Demo", "GameEngine.Demo.csproj"), null);
        Editor.Code.Show(Path.Combine(root, "GameEngine.Demo", "SceneEmberbrook.cs"));
        Wait(() => _panel.IsSettled && Graph.Scene?.Name == "SceneEmberbrook", 90);
        Graph.Open(new LogicPage.Overview(), remember: false);
        Render();
        Render();
        var canvas = Graph.Canvas;
        var map = canvas.MapPlace!.Value;

        var bottom = Avalonia.VisualExtensions.TranslatePoint(canvas, new Avalonia.Point(map.MidX, map.Bottom - 7), _window)!.Value;
        _window.MouseDown(bottom, Avalonia.Input.MouseButton.Left);
        _window.MouseUp(bottom, Avalonia.Input.MouseButton.Left);
        Render();
        var middle = (canvas.Bounds.Height / 2 - canvas.Pan.Y) / canvas.Zoom;
        Assert.That(middle, Is.EqualTo(canvas.Graph!.Bounds.Bottom).Within(canvas.Graph.Bounds.Height * 0.03));
        Assert.That(canvas.State.SelectedNode, Is.Null, "a click on the map is not a click on a card under it");

        // A card that is shown is not left under the map.
        foreach (var node in canvas.Graph.Nodes.Where(n => n.Rows.Count > 0 && n.Bounds.Height * canvas.Zoom < canvas.Bounds.Height - 60))
        {
            canvas.Reveal(node, node.Rows[0]);
            for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 400; Thread.Sleep(5))
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }

            var place = new SkiaSharp.SKRect(node.Bounds.Left * canvas.Zoom + canvas.Pan.X, node.Bounds.Top * canvas.Zoom + canvas.Pan.Y, node.Bounds.Right * canvas.Zoom + canvas.Pan.X, node.Bounds.Bottom * canvas.Zoom + canvas.Pan.Y);
            Assert.That(canvas.MapPlace is { } corner && corner.IntersectsWith(place), Is.False, node.Title);
            Assert.That(place.Left >= 0 && place.Right <= canvas.Bounds.Width && place.Top >= 0 && place.Bottom <= canvas.Bounds.Height, node.Title);
        }

        // With a card everywhere there is no free place. Then the card shows through, and it is the
        // card that is clicked.
        var tallest = canvas.Graph.Nodes.MaxBy(n => n.Bounds.Height)!;
        canvas.Look(new SkiaSharp.SKPoint(-tallest.Bounds.Left * 4 + 20, -tallest.Bounds.Top * 4 - 200), 4);
        Assert.That(canvas.MapIsFaint, Is.True);
        var over = canvas.MapPlace!.Value;
        var onCard = Avalonia.VisualExtensions.TranslatePoint(canvas, new Avalonia.Point(over.MidX, over.MidY), _window)!.Value;
        _window.MouseMove(onCard);
        Assert.That(canvas.MapIsFaint, Is.True);
        _window.MouseDown(onCard, Avalonia.Input.MouseButton.Left);
        _window.MouseUp(onCard, Avalonia.Input.MouseButton.Left);
        // Half a second after a click the card is brought into view, so where the view is then says
        // nothing. A click on the map never selects, as seen above.
        Assert.That(canvas.State.SelectedNode, Is.EqualTo(tallest.Id));

        canvas.Fit(whole: true);
        Assert.That(canvas.MapPlace, Is.Null, "nothing to show when all of it is on screen");
    }

    [AvaloniaTest]
    public void WhileAGameIsReadItSaysSoAndShowsNoOther()
    {
        Open();
        Edit("HopScene.cs");
        StartPlaying();
        Press(PlayButton);
        Assert.That(PermissionText(), Is.False, "said once for this game");
        var go = new TaskCompletionSource();
        _panel.OpenProject = async (project, _) => { await go.Task; return LogicProject.From(project, Compile()); };
        File.WriteAllText(PathOf("Other.csproj"), "<Project />");
        Editor.ProjectEditor.ProjectFolderPath = PathOf("Other.csproj");
        Pump(300);

        string Said() => string.Join('\n', _panel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
        Assert.That(Said(), Does.Contain("Reading the game's code"));
        Assert.That((Graph.Canvas.Graph, Graph.Scene), Is.EqualTo(((object?)null, (object?)null)), "not the last game's graph");
        Assert.That(PlayButton.IsEnabled, Is.False, "there is nothing to play yet");
        Assert.That(PermissionText(), Is.True, "another game, so it is said again");

        go.SetResult();
        Wait(() => Graph.Scene?.Name == "HopScene");
        Assert.That(Said(), Does.Not.Contain("Reading the game's code"));
        Assert.That(PlayButton.IsEnabled, Is.True);

        bool PermissionText() => Said().Contains("not a sandbox", StringComparison.Ordinal);
        Assert.That(Rows, Does.Contain("Score = 100"));
    }

    private Button LineOnPage(string begins) => _panel.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b)?.StartsWith(begins, StringComparison.Ordinal) == true);

    private void OpenPage(string file)
    {
        Open();
        Editor.Code.Show(PathOf(file));
        Wait(() => _panel.IsSettled && Graph.Scene != null);
    }

    [AvaloniaTest]
    public void AGameOpensOnThePageAboutItAndEachLineLeadsIntoTheGraph()
    {
        OpenPage("HopScene.cs");
        var page = _panel.GetVisualDescendants().OfType<FrontPage>().Single();
        Assert.That((Graph.Page, page.IsEffectivelyVisible), Is.EqualTo(((LogicPage)new LogicPage.Front(), true)));

        // The only thing this little game has to tell: nothing ends it.
        Press(LineOnPage("Nothing found"));
        Assert.That((page.IsVisible, Graph.Page), Is.EqualTo((false, (LogicPage)new LogicPage.Overview())));

        Press(_panel.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Back")));
        Assert.That((page.IsVisible, Graph.Page), Is.EqualTo((true, (LogicPage)new LogicPage.Front())));
    }

    [AvaloniaTest]
    public void ALineSelectsTheStepItIsAboutAndLeavesTheCaretAlone()
    {
        var root = typeof(LogicGraphTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepositoryRoot").Value!;
        Show(Path.Combine(root, "GameEngine.Demo", "GameEngine.Demo.csproj"), null);
        Editor.Code.Show(Path.Combine(root, "GameEngine.Demo", "SceneVoidSiege.cs"));
        Wait(() => _panel.IsSettled && Graph.Scene?.Name == "SceneVoidSiege", 90);

        Press(LineOnPage("Wave, out of 5"));
        Pump(600);
        var canvas = Graph.Canvas;
        var card = canvas.Graph!.Nodes.Single(n => n.Id == canvas.State.SelectedNode);
        Assert.That(card.Title, Is.EqualTo("Start wave"));
        Assert.That(canvas.State.SelectedRow!.Text, Does.Contain("Wave +1"));
        Assert.That(canvas.Pan.Y + card.Bounds.Top * canvas.Zoom, Is.InRange(0, canvas.Bounds.Height - 40), "and it is on the screen");
        Assert.That(Code.TextArea.Caret.Line, Is.EqualTo(1));

        Graph.Open(new LogicPage.Front());
        Press(LineOnPage("Victory"));
        Assert.That(canvas.State.SelectedNode, Is.EqualTo("state:Phase:Victory"));
    }

    // It runs somebody's code, so not before they ask.
    [AvaloniaTest]
    public void ThePictureIsTakenOnlyWhenItIsAskedFor()
    {
        OpenPage("HopScene.cs");
        Pump(500);
        var picture = _panel.GetVisualDescendants().OfType<FrontPage>().Single().GetVisualDescendants().OfType<Image>().Single();
        Assert.That(picture.Source, Is.Null);

        Press(_panel.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Show the game")));
        Wait(() => picture.Source != null, 60);
        Assert.That((picture.IsEffectivelyVisible, Graph.IsPlaying), Is.EqualTo((true, false)));
        Assert.That(_panel.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && Equals(b.Content, "Take it again")), Is.False, "it shows the code as it is");
    }

    // The page follows an edit. Going to a line of code, or an agent that is followed, leads into the graph.
    [AvaloniaTest]
    public void ThePageKeepsUpAndGivesWayToTheGraph()
    {
        OpenPage("HopScene.cs");
        var page = _panel.GetVisualDescendants().OfType<FrontPage>().Single();
        File.WriteAllText(PathOf("HopScene.cs"), Scene.Replace("rules.Tick();", "rules.Tick();\n        if (score > 50) reset(new HopScene());").Replace("{ score = 0; }", "{ score = 0; this.reset = reset; }").Replace("private int score;", "private int score; private Action<Scene?> reset = null!;"));
        Wait(() => page.Brief!.All.SelectMany(s => s.Lines).Any(l => l.Lead == "It starts over"));
        Assert.That(page.Brief!.All.SelectMany(s => s.Lines).Single(l => l.Lead == "It starts over").Shown, Is.EqualTo("when score > 50"));
        Assert.That(Graph.Page, Is.EqualTo(new LogicPage.Front()));

        Code.TextArea.Caret.Line = LineOf("score = 100;");
        Wait(() => Graph.Page is LogicPage.Overview && Graph.Canvas.State.SelectedRow?.Text == "Score = 100");

        Graph.Open(new LogicPage.Front());
        Editor.Live.Follow = true;
        File.WriteAllText(PathOf("Rules.cs"), Rules.Replace("lives++;", "lives += 5;"));
        Wait(() => Graph.Page is not LogicPage.Front && Marked.Any());
    }

    // A game that was just cloned: nothing has fetched the engine yet.
    [AvaloniaTest]
    public void AProjectThatWasNeverBuiltSaysSoAndAppearsAfterTheBuild()
    {
        Open();
        var built = false;
        _panel.OpenProject = (project, _) => Task.FromResult(LogicProject.From(project, built ? Compile() : Compile().RemoveAllReferences()));
        Editor.Code.Show(PathOf("HopScene.cs"));
        Wait(() => Graph.Status.Contains("Build it once", StringComparison.Ordinal));

        built = true;
        Directory.CreateDirectory(PathOf("obj"));
        File.WriteAllText(PathOf("obj/project.assets.json"), "{}");
        Wait(() => Graph.Scene?.Name == "HopScene");
    }

    // Going to a line must not leave its text selected, or the next key would replace it.
    [AvaloniaTest]
    public void TypingAfterGoingToALineKeepsThatLine()
    {
        Open();
        Edit("HopScene.cs");
        var node = Graph.Canvas.Graph!.Nodes.First(n => n.Rows.Any(r => r.Text == "Score = 100"));
        Graph.Canvas.Select(node, node.Rows.First(r => r.Text == "Score = 100"));
        Wait(() => _panel.PointedLine > 0);

        Code.TextArea.Focus();
        _window.KeyTextInput("/");
        Dispatcher.UIThread.RunJobs();

        Assert.That(Code.Text, Does.Contain("/score = 100;"));
        Assert.That(_panel.PointedLine, Is.Zero, "the mark goes once the person works there");
    }

    [AvaloniaTest]
    public void FilesThatComeAndGoAreFollowed()
    {
        Open();
        Edit("HopScene.cs");

        File.WriteAllText(PathOf("Extra.cs"), "public static class Extra { public static int Total; public static void Boost() => Total++; }");
        File.WriteAllText(PathOf("HopScene.cs"), Scene.Replace("score = 100;", "Extra.Boost();"));
        Wait(() => Rows.Contains("Total +1"));

        File.WriteAllText(PathOf("HopScene.cs"), Scene);
        File.Delete(PathOf("Extra.cs"));
        Wait(() => Rows.Contains("Score = 100"));
        Assert.That(Graph.Shown!.Compilation.SyntaxTrees.Select(tree => Path.GetFileName(tree.FilePath)), Does.Not.Contain("Extra.cs"));
    }

    [AvaloniaTest]
    public void NothingIsReadWhileTheGraphCannotBeSeen()
    {
        Open(EditorTab.Level);
        // Longer than a reading would need to begin. At once, there would be none to see yet.
        Pump(1000);
        Assert.That(_opened, Is.Zero);

        Editor.SelectedTab = (int)EditorTab.Code;
        Dispatcher.UIThread.RunJobs();
        Edit("HopScene.cs");
        Assert.That(_opened, Is.EqualTo(1));
    }

    private Button PlayButton => _window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Content is "Play and trace" or "Stop" or "Cancel");

    private void Press(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    private int StartPlaying()
    {
        Press(PlayButton);
        Wait(() => Graph.IsPlaying && Graph.Preview.Game != null, 60);
        return Graph.Preview.Game!.ProcessId;
    }

    private static bool IsGone(int id)
    {
        try { using var process = Process.GetProcessById(id); return process.HasExited; }
        catch (Exception over) when (over is ArgumentException or InvalidOperationException) { return true; }
    }

    private bool Counts(string row, Func<long, bool> enough) => Graph.Canvas.State.Count is { } count
        && Graph.Canvas.Graph!.Nodes.SelectMany(n => n.Rows).FirstOrDefault(r => r.Text == row) is { } found && count(found.Site) is { } runs && enough(runs);

    [AvaloniaTest]
    public void PlayRunsTheGameBesideItsCodeAndCountsItsSteps()
    {
        Open();
        Edit("HopScene.cs");
        Assert.That(_window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? ""), Has.Some.Contains("not a sandbox"), "said before the first press");

        var id = StartPlaying();
        Assert.That(id, Is.Not.EqualTo(Environment.ProcessId));
        Assert.That(Graph.Status, Does.Contain("temporary folder"));
        Wait(() => Counts("Lives +1", runs => runs > 10));

        Press(PlayButton);
        Wait(() => !Graph.IsPlaying && Graph.Stopped.IsCompleted && IsGone(id));
        Assert.That(Graph.Canvas.State.Count, Is.Null);

        // Read once, it makes room, and a small mark beside the button brings it back.
        bool Told() => _window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text?.Contains("not a sandbox", StringComparison.Ordinal) == true);
        Assert.That(Told(), Is.False);
        _panel.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "What Play does").IsChecked = true;
        Assert.That(Told(), Is.True);
    }

    [AvaloniaTest]
    public void AnEditDuringPlayWaitsSoThatCountsStayOnTheirSteps()
    {
        Open();
        Edit("HopScene.cs");
        StartPlaying();

        File.WriteAllText(PathOf("Rules.cs"), Rules.Replace("lives++;", "lives += 2;\n        lives++;"));
        Wait(() => Graph.IsBehind);
        Assert.That(Rows, Has.None.Contains("Lives +2"));
        Assert.That(Graph.Status, Does.Contain("has changed since Play started"));

        Press(PlayButton);
        Wait(() => Rows.Any(row => row.Contains("Lives +2", StringComparison.Ordinal)));
    }

    [AvaloniaTest]
    public void AnotherFileDoesNotCutTheGameShort()
    {
        Open();
        Edit("HopScene.cs");
        var id = StartPlaying();

        Editor.Code.Show(PathOf("MenuScene.cs"));
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 1500; Thread.Sleep(10))
        {
            _panel.Tick();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.That((Graph.Scene!.Name, IsGone(id)), Is.EqualTo(("HopScene", false)));
        Press(PlayButton);
        Wait(() => Graph.Scene!.Name == "MenuScene");
    }

    // Its Stop button goes with it.
    [TestCase("hiding the graph"), TestCase("a small window"), TestCase("another project")]
    [AvaloniaTest]
    public void AGameThatCannotBeSeenAnyMoreEnds(string because)
    {
        Open();
        Edit("HopScene.cs");
        var id = StartPlaying();
        var folder = Graph.Preview.Game!.Folder;

        if (because == "hiding the graph")
            _panel.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(b => Equals(b.Content, "Graph")).IsChecked = false;
        else if (because == "a small window")
            _window.Width = 760;
        else
        {
            File.WriteAllText(PathOf("Other.csproj"), "<Project />");
            Editor.ProjectEditor.ProjectFolderPath = PathOf("Other.csproj");
        }

        Wait(() => IsGone(id) && !Directory.Exists(folder));
        Assert.That(Graph.IsPlaying, Is.False);
        Assert.That(Graph.Status, Does.Not.Contain("Playing"));
    }

    [TestCase(false), TestCase(true)]
    [AvaloniaTest]
    public void LeavingTheTabOrTheEditorEndsTheGame(bool closes)
    {
        Open();
        Edit("HopScene.cs");
        var id = StartPlaying();
        var folder = Graph.Preview.Game!.Folder;

        if (closes)
            _window.Close();
        else
            Editor.SelectedTab = (int)EditorTab.Level;
        for (var clock = Stopwatch.StartNew(); !(IsGone(id) && !Directory.Exists(folder)) && clock.Elapsed.TotalSeconds < 20; Thread.Sleep(20))
            Dispatcher.UIThread.RunJobs();

        Assert.That((IsGone(id), Directory.Exists(folder)), Is.EqualTo((true, false)));
        Assert.That(Graph.Status, Does.Not.Contain("Playing"));
    }

    [AvaloniaTest]
    public void AGameThatHangsLeavesTheEditorUsable()
    {
        Open();
        File.WriteAllText(PathOf("Rules.cs"), Rules.Replace("lives++;", "while (lives >= 0) { }"));
        Edit("HopScene.cs");
        var id = StartPlaying();
        var folder = Graph.Preview.Game!.Folder;

        Wait(() =>
        {
            var began = Stopwatch.GetTimestamp();
            Dispatcher.UIThread.RunJobs();
            Assert.That(Stopwatch.GetElapsedTime(began).TotalSeconds, Is.LessThan(1), "the window has to answer meanwhile");
            return Graph.Status.Contains("never ends", StringComparison.Ordinal);
        });
        // Nothing is left to stop: the button plays again, and the folder is gone by itself.
        Assert.That(PlayButton.Content, Is.EqualTo("Play and trace"));
        Wait(() => IsGone(id) && !Directory.Exists(folder));
        Assert.That(Graph.Status, Does.Contain("never ends"));
    }

    [AvaloniaTest]
    public void WhatTheGameSavesIsNotWhereThePlayersSavesAre()
    {
        var name = "ge-graph-save-" + Guid.NewGuid().ToString("N");
        var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name);
        Open();
        File.WriteAllText(PathOf("Rules.cs"), Rules.Replace("lives++;", $"lives++; var f = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), \"{name}\"); System.IO.File.WriteAllText(f, \"played\");"));
        Edit("HopScene.cs");
        StartPlaying();

        var folder = Graph.Preview.Game!.Folder;
        Wait(() => Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories).Any());
        Assert.That(File.Exists(real), Is.False);
    }

    // The narrowest graph in a low window: the drawing keeps the room, and the texts give way.
    [AvaloniaTest]
    public void ALowWindowKeepsRoomForTheDrawing()
    {
        Open();
        Edit("HopScene.cs");
        _window.Width = 1040;
        _window.Height = 520;
        Render();
        Assert.That(Graph.IsEffectivelyVisible, Is.True, "just wide enough for both");
        _panel.CodeShare = 0.95;
        Render();
        Render();

        Assert.That(Graph.Bounds.Width, Is.LessThan(400));
        Pump(1000);
        // A share and not a number of pixels: the texts that have to stay need more lines in the wider
        // default font of Linux. With all of them it was a third.
        Assert.That(Graph.Canvas.Bounds.Height / Graph.Bounds.Height, Is.GreaterThan(0.45), $"{Graph.Canvas.Bounds.Size} of {Graph.Bounds.Size}");
        Assert.That(PlayButton.IsEffectivelyVisible, Is.True);
    }

    // Real key presses, while readings of 1.5 seconds each are started and overtaken.
    [AvaloniaTest]
    public void NothingTypedIsLostHoweverSlowTheReadingIs()
    {
        Open();
        Edit("HopScene.cs");
        var readings = 0;
        _panel.BeforeReading = cancel => { Interlocked.Increment(ref readings); return Task.Delay(1500, cancel); };
        var at = Code.Text.IndexOf("score = 100;", StringComparison.Ordinal);
        Code.TextArea.Caret.Offset = at;
        Code.TextArea.Focus();
        var expected = Code.Text;

        const string Typed = "score += 7; lives(); score -= 2; // and a note that goes on for a while ";
        for (var i = 0; i < Typed.Length; i++)
        {
            _window.KeyTextInput(Typed[i].ToString());
            expected = expected.Insert(at + i, Typed[i].ToString());
            for (var pause = Stopwatch.StartNew(); pause.ElapsedMilliseconds < (i % 12 == 11 ? 700 : 15);)
            {
                Editor.Live.Tick();
                _panel.Tick();
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(5);
            }

            Assert.That(Code.Text, Is.EqualTo(expected), $"after key {i}");
        }

        TestContext.Out.WriteLine($"{readings} readings were started while typing");
        Assert.That(readings, Is.GreaterThan(1));
        Assert.That(Editor.Code.Document!.SourceCode, Is.EqualTo(expected));
        ObservableExtensions.Subscribe(Editor.Code.Document.SaveCommand.Execute());
        Wait(() => !Editor.Code.Document.IsDirty);
        Assert.That(File.ReadAllText(PathOf("HopScene.cs")), Is.EqualTo(expected));
    }

    // What GitHub's machine did: a reading there takes longer than the typist's longest pause.
    [AvaloniaTest]
    public void TheGraphKeepsUpWithATypistWhoNeverPausesForLong()
    {
        Open();
        Edit("HopScene.cs");
        _panel.BeforeReading = cancel => Task.Delay(1500, cancel);
        var at = Code.Text.IndexOf("score = 100;", StringComparison.Ordinal);
        var before = Graph.Shown;

        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 9;)
        {
            Code.Document.Insert(at, " ");
            for (var pause = Stopwatch.StartNew(); pause.ElapsedMilliseconds < 600;)
            {
                _panel.Tick();
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(5);
            }
        }

        Assert.That(Graph.Shown, Is.Not.SameAs(before), "nine seconds of typing never reached the graph");
    }

    // The largest scene there is, typed into without a pause. Each key press has to be handled
    // about as fast as without the graph.
    [AvaloniaTest]
    public void TypingInTheLargestSceneIsNeverHeldUp()
    {
        var root = typeof(LogicGraphTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepositoryRoot").Value!;
        Show(Path.Combine(root, "GameEngine.Demo", "GameEngine.Demo.csproj"), null);
        var file = Path.Combine(root, "GameEngine.Demo", "SceneEmberbrook.cs");
        Editor.Code.Show(file);
        Wait(() => _panel.IsSettled && Graph.Scene?.Name == "SceneEmberbrook", 90);
        // In a comment, so that every version compiles and is read and laid out to the end.
        var at = Code.Text.IndexOf("private void Save()", StringComparison.Ordinal);
        Code.Document.Insert(at, "// \n");
        at += 3;
        var start = Code.Text;

        var typed = 0;
        var (keysWith, keysWithout, keyPress) = (new List<double>(), new List<double>(), 0.0);
        var (landings, landed, before) = (new List<double>(), false, 0.0);
        Graph.Canvas.Shown += _ => landed = true;
        Type(10);
        landings.Clear();
        before = 0;
        // In turns, so that other work on the machine meets both alike. It can only add to a wait,
        // so the calmest round of each says what the graph itself costs.
        var (with, without) = (new List<List<double>>(), new List<List<double>>());
        for (var round = 0; round < 4; round++)
        {
            Shown(true);
            with.Add(Type(20));
            keysWith.Add(keyPress);
            // Or the last graph would land in a round that is meant to be without one.
            for (var clock = Stopwatch.StartNew(); !_panel.IsSettled; Thread.Sleep(5))
            {
                Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(60));
                Busy(() => { }, []);
            }

            Shown(false);
            without.Add(Type(20));
            keysWithout.Add(keyPress);
        }

        Shown(true);
        var expected = start.Insert(at, new string('a', typed));
        Assert.That(Code.Text == expected, "the editor holds exactly what was typed");
        // However slow the machine is, the graph ends up at what the editor says.
        Wait(() => _panel.IsSettled, 120);
        Assert.That(Graph.Shown!.Compilation.SyntaxTrees.First(tree => tree.FilePath.EndsWith("SceneEmberbrook.cs", StringComparison.Ordinal)).ToString() == expected, "the graph was read from what the editor holds");

        foreach (var (name, rounds) in new[] { ("with the graph", with), ("without", without) })
            TestContext.Out.WriteLine($"key presses wait {name}, in ms, middle / 99th of 100 / longest, by round: {string.Join(", ", rounds.Select(Told))}");
        TestContext.Out.WriteLine($"a key press itself, middle, by round: {string.Join(", ", keysWith.Select(k => $"{k:0.0}"))} with the graph, {string.Join(", ", keysWithout.Select(k => $"{k:0.0}"))} without");
        // A little on most of the time, a little on every key, and a freeze each time a new graph
        // lands, which the first two would not notice. Each landing is timed by itself, and the
        // middle one counts: other work on the machine slows some of them, a freeze slows them all.
        Assert.That(with.Min(Slow), Is.LessThan(Math.Max(50, without.Min(Slow) * 3)));
        Assert.That(keysWith.Min(), Is.LessThan(keysWithout.Min() + 15));
        landings.Sort();
        TestContext.Out.WriteLine($"a new graph lands, in ms: {string.Join(", ", landings.Select(l => $"{l:0}"))}");
        Assert.That(landings, Has.Count.GreaterThanOrEqualTo(6));
        Assert.That(landings[landings.Count / 2], Is.LessThan(250));

        void Shown(bool shown)
        {
            _window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(b => Equals(b.Content, "Graph")).IsChecked = shown;
            Dispatcher.UIThread.RunJobs();
        }

        static double Slow(List<double> took) => took[took.Count * 99 / 100];

        // Bursts of keys with pauses for a reading to run in. Whatever the window does in one go,
        // a key pressed at that moment has to wait for, so all of it is measured.
        List<double> Type(int keys)
        {
            var (took, pressed) = (new List<double>(), new List<double>());
            for (var i = 0; i < keys; i++)
            {
                Busy(() => Code.Document.Insert(at + typed++, "a"), took);
                pressed.Add(took[^1]);
                for (var pause = Stopwatch.StartNew(); pause.ElapsedMilliseconds < (typed % 10 == 0 ? 2500 : 60);)
                {
                    Thread.Sleep(5);
                    Busy(() => { }, took);
                }
            }

            pressed.Sort();
            keyPress = pressed[pressed.Count / 2];
            took.Sort();
            return took;
        }

        void Busy(Action first, List<double> took)
        {
            var began = Stopwatch.GetTimestamp();
            first();
            Editor.Live.Tick();
            _panel.Tick();
            Dispatcher.UIThread.RunJobs();
            var lasted = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
            took.Add(lasted);
            // What a landing sets off can run right behind it.
            if (landed)
                landings.Add(lasted);
            else if (before > 0)
                landings[^1] = Math.Max(before, lasted);
            (before, landed) = (landed ? lasted : 0, false);
            // Painting is not part of it: outside tests that happens on a thread of its own.
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        static string Told(List<double> took) => $"{took[took.Count / 2]:0.0} / {took[took.Count * 99 / 100]:0.0} / {took[^1]:0.0}";
        Assert.That(File.ReadAllText(file), Does.Not.Contain("// aaa"));
    }
}
