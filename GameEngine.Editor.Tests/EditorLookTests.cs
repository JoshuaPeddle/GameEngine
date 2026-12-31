using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GameEngine.Editor.Controls;
using GameEngine.Editor.Magic;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.Services;
using GameEngine.Editor.Theme;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Tests;

// Every view is drawn at a usual and at a small size and then measured: nothing to press is too
// small, nothing runs out of the window and every text stands out from what is behind it. Set
// GE_EDITOR_PICTURES to a folder to keep the pictures.
public class EditorLookTests
{
    private const double SmallestTarget = 28;
    private const double LeastContrast = 4.5;

    private static readonly Size[] Sizes = [new(1440, 900), new(1000, 700)];

    private string _folder = null!;
    private AssetEditorWindow _window = null!;

    private AssetEditorViewModel Editor => (AssetEditorViewModel)_window.DataContext!;

    [SetUp]
    public void MakeGame()
    {
        _folder = Directory.CreateTempSubdirectory("ge-look-").FullName;
        Write("Hop.csproj", "<Project />");
        Write("HopScene.cs", "public class HopScene\n{\n    private int score;\n}\n");
        Write("Actors/Player.cs", "public class Player\n{\n}\n");
        Write("assets.json", """{ "textures": {}, "animations": {}, "sounds": {} }""");
        Write("levels/level1.json", """
            { "metadata": { "name": "One" }, "entities": [
              { "tag": "player", "components": [ { "type": "CTransform", "position": { "x": 40, "y": 60 } }, { "type": "CBoundingBox", "size": { "x": 32, "y": 32 }, "blockVision": false, "blockMovement": true }, { "type": "CMovement", "speed": 4, "maxSpeed": 9 } ] },
              { "tag": "wall", "components": [ { "type": "CTransform", "position": { "x": 2, "y": 2 } } ] } ] }
            """);
    }

    [TearDown]
    public void Close()
    {
        _window?.Close();
        Directory.Delete(_folder, recursive: true);
    }

    private void Write(string path, string text)
    {
        var full = Path.Combine(_folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private void Show(Size size, bool withGame)
    {
        _window = new AssetEditorWindow { Width = size.Width, Height = size.Height };
        _window.Show();
        if (withGame)
        {
            var project = Path.Combine(_folder, "Hop.csproj");
            Editor.ProjectEditor.ProjectFolderPath = project;
            Editor.Live.Open(project, Path.Combine(_folder, "state"));
            Editor.Code.Show(Path.Combine(_folder, "HopScene.cs"));
            Editor.LevelEditor.Level.TryOpen(Path.Combine(_folder, "levels", "level1.json"));
        }

        Settle();
    }

    private static void Settle()
    {
        for (var round = 0; round < 3; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static IEnumerable<TestCaseData> Views() =>
        from tab in Enum.GetValues<EditorTab>()
        from size in Sizes
        from withGame in new[] { true, false }
        select new TestCaseData(tab, size, withGame).SetArgDisplayNames($"{tab}", $"{size.Width}x{size.Height}", withGame ? "game" : "empty");

    [AvaloniaTest]
    [TestCaseSource(nameof(Views))]
    public void AViewIsReadableAndCanBeUsed(EditorTab tab, Size size, bool withGame)
    {
        Show(size, withGame);
        Editor.SelectedTab = (int)tab;
        Settle();

        using var picture = _window.CaptureRenderedFrame()!;
        if (Environment.GetEnvironmentVariable("GE_EDITOR_PICTURES") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            picture.Save(Path.Combine(folder, $"{tab}-{size.Width}x{size.Height}{(withGame ? "" : "-empty")}.png"), PngBitmapEncoderOptions.Default);
        }

        var parts = _window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible && control.Bounds is { Width: > 0, Height: > 0 }).ToList();
        var targets = parts.Where(IsTarget).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(targets.Where(control => Math.Round(control.Bounds.Height, 1) < SmallestTarget).Select(Describe), Is.Empty, "too small to press");
            Assert.That(targets.Where(IsOutside).Select(Describe), Is.Empty, "outside the window");
            Assert.That(targets.Where(control => NameOf(control).Length == 0).Select(Describe), Is.Empty, "without a name for a screen reader");
            Assert.That(parts.OfType<TextBlock>().Where(IsTooFaint).Select(Describe), Is.Empty, "too faint to read");
        });
    }

    // The parts of a control that a person sees as one are measured as one.
    private static bool IsTarget(Control control) =>
        control is Button or ComboBox or TextBox or CheckBox or RadioButton or ListBoxItem or TabItem
        && control.TemplatedParent is null or ItemsPresenter;

    // Buttons are asked for what a screen reader is told. It does not look for a text inside them.
    private static string NameOf(Control control) => control switch
    {
        Button => ControlAutomationPeer.CreatePeerForElement(control).GetName() is { } name && name != control.GetType().Name && !name.StartsWith("Avalonia.", StringComparison.Ordinal) ? name : string.Empty,
        _ => AutomationProperties.GetName(control) ?? (control switch
        {
            HeaderedContentControl { Header: string header } => header,
            ContentControl { Content: string content } => content,
            _ => null
        }) ?? control.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)) ?? string.Empty
    };

    // What a scrolling pane holds may go on below its edge.
    private bool IsOutside(Control control)
    {
        if (control.FindAncestorOfType<ScrollViewer>() != null)
            return false;

        var bounds = new Rect(control.TranslatePoint(default, _window)!.Value, control.Bounds.Size);
        return bounds.Right > _window.Bounds.Width + 0.5 || bounds.Bottom > _window.Bounds.Height + 0.5 || bounds.X < -0.5;
    }

    private static string Describe(Control control) =>
        $"{control.GetType().Name} '{(control as TextBlock)?.Text ?? NameOf(control)}' {control.Bounds.Width:0}x{control.Bounds.Height:0}";

    private static bool IsTooFaint(TextBlock text) =>
        !string.IsNullOrWhiteSpace(text.Text) && text.IsEffectivelyEnabled
        && text.Foreground is ISolidColorBrush ink && Behind(text) is { } behind
        && Contrast(ink.Color, behind) < LeastContrast;

    // Null where a picture lies behind the text, whose colours are the game's own.
    private static Color? Behind(Visual visual)
    {
        for (var at = visual.GetVisualParent(); at != null; at = at.GetVisualParent())
        {
            var brush = at switch
            {
                Border border => border.Background,
                ContentPresenter presenter => presenter.Background,
                Panel panel => panel.Background,
                TemplatedControl control => control.Background,
                _ => null
            };
            if (brush is ISolidColorBrush { Color.A: 255 } solid)
                return solid.Color;
            if (brush is not null and not ISolidColorBrush)
                return null;
        }

        return null;
    }

    private static double Contrast(Color one, Color other)
    {
        static double Part(byte value) => value / 255.0 is var share && share <= 0.03928 ? share / 12.92 : Math.Pow((share + 0.055) / 1.055, 2.4);
        static double Light(Color color) => 0.2126 * Part(color.R) + 0.7152 * Part(color.G) + 0.0722 * Part(color.B);

        var (a, b) = (Light(one), Light(other));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    [AvaloniaTest]
    public void WhatIsWrittenOnAChosenRowIsReadableToo()
    {
        Show(Sizes[0], withGame: true);
        string[] operations = ["level_edit", "files_edit", "asset_add", "play_start", "game_build", "undo", ActivityItem.SavedHere, "project_open"];
        foreach (var operation in operations)
        {
            Editor.Live.Activity.Add(new ActivityItem(new ActivityEvent(DateTimeOffset.UtcNow, "agent", operation, operation != "undo", "Something was done.", ["assets/a.png"]), isNew: false));
            Editor.LevelEditor.SceneCatalog.Diagnostics.Add(new CompileDiagnostic(operation == "undo" ? "warning" : "error", "CS1002", "; expected", "HopScene.cs", 3, 5));
        }

        typeof(LiveProjectViewModel).GetProperty(nameof(LiveProjectViewModel.HasAssistant))!.SetValue(Editor.Live, true);
        typeof(SceneCatalogViewModel).GetProperty(nameof(SceneCatalogViewModel.HasDiagnostics))!.SetValue(Editor.LevelEditor.SceneCatalog, true);
        var lower = _window.GetVisualDescendants().OfType<LowerPane>().Single();
        lower.SetFolded(false);
        Settle();

        foreach (var problems in new[] { false, true })
        {
            Editor.ShowsProblems = problems;
            Settle();
            var list = lower.GetVisualDescendants().OfType<ListBox>().Single(list => list.IsEffectivelyVisible);
            for (var row = 0; row < list.ItemCount; row++)
            {
                list.SelectedIndex = row;
                Settle();
                Assert.That(list.ContainerFromIndex(row)!.GetVisualDescendants().OfType<TextBlock>().Where(IsTooFaint).Select(Describe), Is.Empty, $"row {row}, problems: {problems}");
            }
        }
    }

    [AvaloniaTest]
    public void WithoutAGraphicsChipItSaysSoOnce()
    {
        var before = Console.Error;
        var said = new StringWriter();
        Console.SetError(said);
        try
        {
            Show(Sizes[0], withGame: false);
            Settle();
            Editor.SelectedTab = (int)EditorTab.Level;
            Settle();
        }
        finally
        {
            Console.SetError(before);
        }

        Assert.That(said.ToString().Split('\n').Count(line => line.Contains(DrawingNote.OnTheProcessor)), Is.EqualTo(1));
    }

    [AvaloniaTest]
    public void APaneKeepsTheSizeItWasGiven()
    {
        Show(Sizes[0], withGame: false);
        Editor.SelectedTab = (int)EditorTab.Level;
        Settle();
        Find("WorkspaceGrid").ColumnDefinitions[0].Width = new GridLength(275);
        Settle();
        _window.Close();

        EditorSettings.Current = new EditorSettings(EditorSettings.Current.Folder);
        Show(Sizes[0], withGame: false);
        Editor.SelectedTab = (int)EditorTab.Level;
        Settle();

        Assert.That(Find("WorkspaceGrid").ColumnDefinitions[0].ActualWidth, Is.EqualTo(275));

        Grid Find(string name) => _window.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == name);
    }

    [AvaloniaTest]
    public void ADamagedSettingsFileIsNoReasonNotToStart()
    {
        File.WriteAllText(Path.Combine(EditorSettings.Current.Folder, "layout.json"), """{ "level.entities": "wide" """);
        EditorSettings.Current = new EditorSettings(EditorSettings.Current.Folder);

        Show(Sizes[1], withGame: false);

        Assert.That(_window.IsVisible, Is.True);
    }

    [AvaloniaTest]
    public void TheSelectedEntityIsOutlinedInThePictureAndALevelIsThereAtOnceWhenOneComesBack()
    {
        Show(Sizes[0], withGame: true);
        Editor.SelectedTab = (int)EditorTab.Level;
        var level = Editor.LevelEditor.Level;
        level.SelectedLevelEntity = level.LevelEntities[0];
        Assert.That(() => { Settle(); return Outlined(); }, Is.GreaterThan(20).After(5000, 50));

        level.SelectedLevelEntity = null;
        Settle();
        Assert.That(Outlined(), Is.Zero);

        level.SelectedLevelEntity = level.LevelEntities[0];
        Editor.SelectedTab = (int)EditorTab.Project;
        Settle();
        Editor.SelectedTab = (int)EditorTab.Level;
        Settle();
        Assert.That(Outlined(), Is.GreaterThan(20), "without waiting for the level to be loaded again");
    }

    [AvaloniaTest]
    public void TheTabKeyGoesFromFieldToFieldOfAComponent()
    {
        Show(Sizes[0], withGame: true);
        Editor.SelectedTab = (int)EditorTab.Level;
        Editor.LevelEditor.Level.SelectedLevelEntity = Editor.LevelEditor.Level.LevelEntities[0];
        Settle();
        _window.GetVisualDescendants().OfType<TextBox>().First(field => field.IsEffectivelyVisible && AutomationProperties.GetName(field) == "Position X").Focus();

        _window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Tab, Avalonia.Input.RawInputModifiers.None);

        Assert.That(_window.FocusManager?.GetFocusedElement() is Control now ? AutomationProperties.GetName(now) : null, Is.EqualTo("Position Y"));
    }

    [AvaloniaTest]
    public void ProblemsAreMarkedWhereTheyAreAndMoveWithTheCode()
    {
        Show(Sizes[0], withGame: true);
        Editor.SelectedTab = (int)EditorTab.Code;
        Settle();
        var panel = _window.GetVisualDescendants().OfType<CodePanel>().Single();
        var code = _window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single();
        Assert.That(() => { Settle(); return code.Text; }, Does.Contain("score").After(5000, 20));
        var scene = Path.Combine(_folder, "HopScene.cs");

        Editor.Code.Problems =
        [
            new CompileDiagnostic("CS0246", "error", "What is this?", scene, 3, 17),
            new CompileDiagnostic("CS1002", "error", "; expected", scene, 1, 22),
            new CompileDiagnostic("CS0103", "error", "Elsewhere", Path.Combine(_folder, "Actors", "Player.cs"), 1, 1)
        ];
        var score = code.Text.IndexOf("score", StringComparison.Ordinal);
        Assert.Multiple(() =>
        {
            Assert.That(panel.Problems.Count, Is.EqualTo(2), "only those of the open file");
            Assert.That(panel.Problems.At(score + 2)?.Message, Is.EqualTo("What is this?"));
            Assert.That(panel.Problems.At(0), Is.Null);
        });

        code.Document.Insert(0, "// a new first line\n");
        Assert.That(panel.Problems.At(score + 22)?.Message, Is.EqualTo("What is this?"));
        Assert.That(() => { Settle(); return _window.CaptureRenderedFrame(); }, Throws.Nothing);

        Editor.Code.Problems = [];
        Assert.That(panel.Problems.Count, Is.Zero);
    }

    // The colours are worked out in the background and can arrive just when a line is laid out.
    // Once in a dozen openings or so that used to leave lines without any, so it takes many.
    [AvaloniaTest]
    public void EveryLineOfAnOpenedFileGetsItsColours()
    {
        for (var file = 0; file < 2; file++)
            Write($"Many{file}.cs", string.Concat(Enumerable.Range(0, 60).Select(line => $"public class Part{line}Of{file} {{ public int Number => {line}; }}\n")));
        Show(Sizes[0], withGame: true);
        Editor.SelectedTab = (int)EditorTab.Code;
        Settle();
        var view = _window.GetVisualDescendants().OfType<AvaloniaEdit.Rendering.TextView>().Single();

        for (var opening = 0; opening < 60; opening++)
        {
            Editor.Code.Show(Path.Combine(_folder, $"Many{opening % 2}.cs"));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 4000 && (!view.Document.Text.Contains($"Of{opening % 2} ") || Grey() > 0))
            {
                Settle();
                Thread.Sleep(5);
            }

            Assert.That(Grey(), Is.Zero, $"lines without colours after opening {opening}");
        }

        int Grey()
        {
            view.EnsureVisualLines();
            return view.VisualLines.Count(line => line.FirstDocumentLine.Length > 0
                && line.Elements.Select(element => element.TextRunProperties.ForegroundBrush?.ToString()).Distinct().Count() < 2);
        }
    }

    // How many points of the picture have the colour that says: this is what you chose.
    private int Outlined()
    {
        var canvas = _window.GetVisualDescendants().OfType<EngineView>().Single();
        var corner = canvas.TranslatePoint(default, _window)!.Value;
        using var frame = _window.CaptureRenderedFrame()!;
        using var stream = new MemoryStream();
        frame.Save(stream, PngBitmapEncoderOptions.Default);
        using var picture = SkiaSharp.SKBitmap.Decode(stream.ToArray());
        var count = 0;
        for (var y = (int)corner.Y; y < corner.Y + canvas.Bounds.Height; y++)
        for (var x = (int)corner.X; x < corner.X + canvas.Bounds.Width; x++)
            count += picture.GetPixel(x, y) == new SkiaSharp.SKColor(0x7F, 0xB2, 0xFF) ? 1 : 0;
        return count;
    }

    private LowerPane Lower => _window.GetVisualDescendants().OfType<LowerPane>().Single();

    private void Press(string name)
    {
        _window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();
    }

    private void AssistantWorks()
    {
        var state = new ProjectState(Path.Combine(_folder, "state"), new ConfinedFolder(GameProject.RootOf(Path.Combine(_folder, "Hop.csproj"))).Root);
        new ActivityLog(state, "assistant").Record("level_edit", true, "Added 1 entity.", ["levels/level1.json"]);
        Editor.Live.Tick();
        Settle();
    }

    [AvaloniaTest]
    public void TheLowerPaneIsOneLineUntilAnAssistantWorksOrProblemsAreAskedFor([Values] bool problems)
    {
        Show(Sizes[0], withGame: true);
        Assert.That((Lower.IsFolded, Lower.Bounds.Height), Is.EqualTo((true, 36)));

        if (problems)
            Editor.ShowProblems();
        else
            AssistantWorks();
        Settle();

        Assert.That((Lower.IsFolded, Lower.Bounds.Height), Is.EqualTo((false, 168)));
    }

    [AvaloniaTest]
    public void ALowerPaneThatWasFoldedByHandStaysFolded()
    {
        Show(Sizes[0], withGame: true);
        AssistantWorks();
        Press("FoldButton");
        Assert.That(Lower.IsFolded, Is.True);

        Thread.Sleep(5);
        AssistantWorks();

        Assert.That(Lower.IsFolded, Is.True);
    }

    [AvaloniaTest]
    public void TheLowerPaneStartsAsItWasLeftByHandAndOnlyThen([Values] bool byHand)
    {
        Show(Sizes[0], withGame: true);
        if (byHand)
            Press("FoldButton");
        else
            AssistantWorks();
        Assert.That(Lower.IsFolded, Is.False);
        _window.Close();

        EditorSettings.Current = new EditorSettings(EditorSettings.Current.Folder);
        Show(Sizes[0], withGame: true);

        Assert.That(Lower.IsFolded, Is.EqualTo(!byHand));
    }

    [AvaloniaTest]
    public void EveryIconHasADrawing() =>
        Assert.That(Enum.GetValues<IconKind>().Where(kind => !Icon.Has(kind)), Is.Empty);
}
