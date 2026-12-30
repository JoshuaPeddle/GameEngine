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

    private void Open()
    {
        _folder = Directory.CreateTempSubdirectory("ge-graph-").FullName;
        File.WriteAllText(PathOf("Hop.csproj"), "<Project />");
        File.WriteAllText(PathOf("HopScene.cs"), Scene);
        File.WriteAllText(PathOf("Rules.cs"), Rules);
        File.WriteAllText(PathOf("MenuScene.cs"), Other);
        File.WriteAllText(PathOf("Choices.cs"), "public class Choices { private int picked; public void Pick() => picked = 2; }");
        Show(PathOf("Hop.csproj"), (project, _) => { _opened++; return Task.FromResult(LogicProject.From(project, Compile())); });
    }

    private void Show(string project, Func<string, CancellationToken, Task<LogicProject>>? open)
    {
        _opened = 0;
        _window = new AssetEditorWindow { Width = 1500, Height = 900 };
        _window.Show();
        Editor.ProjectEditor.ProjectFolderPath = project;
        Editor.Live.Open(project, Path.Combine(Path.GetTempPath(), "ge-graph-state-" + Guid.NewGuid().ToString("N")));
        Editor.SelectedTab = (int)EditorTab.Code;
        Dispatcher.UIThread.RunJobs();
        _panel = _window.GetVisualDescendants().OfType<CodeAndGraph>().Single();
        _panel.OpenProject = open;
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
            Thread.Sleep(10);
        }
    }

    private void Edit(string file)
    {
        Editor.Code.Show(PathOf(file));
        Wait(() => _panel.IsSettled && Graph.Scene != null);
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
        Wait(() => Editor.Code.Document!.FilePath.EndsWith("Rules.cs", StringComparison.Ordinal) && Code.SelectedText == "lives++;");

        Assert.That(Code.TextArea.Caret.Line, Is.EqualTo(6));
        Assert.That(Graph.Scene!.Name, Is.EqualTo("HopScene"));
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
        Open();
        Editor.SelectedTab = (int)EditorTab.Level;
        Dispatcher.UIThread.RunJobs();
        for (var i = 0; i < 20; i++)
        {
            _panel.Tick();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.That(_opened, Is.Zero);
    }

    [AvaloniaTest]
    public void PlayIsNotOfferedYet()
    {
        Open();
        Edit("HopScene.cs");

        Assert.That(_window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content), Does.Not.Contain("Play and trace"));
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

        var slowest = TimeSpan.Zero;
        var clock = Stopwatch.StartNew();
        var typed = 0;
        while (clock.Elapsed < TimeSpan.FromSeconds(8))
        {
            // Bursts with a pause long enough for a reading to start, so that typing meets it.
            var began = Stopwatch.GetTimestamp();
            Code.Document.Insert(at + typed++, "a");
            Editor.Live.Tick();
            _panel.Tick();
            Dispatcher.UIThread.RunJobs();
            var took = Stopwatch.GetElapsedTime(began);
            if (took > slowest)
                slowest = took;
            Thread.Sleep(typed % 10 == 0 ? 900 : 30);
        }

        TestContext.Out.WriteLine($"{typed} key presses, the slowest took {slowest.TotalMilliseconds:0} ms");
        Assert.That(slowest.TotalMilliseconds, Is.LessThan(150));
        Assert.That(File.ReadAllText(file), Does.Not.StartWith("/"));
    }
}
