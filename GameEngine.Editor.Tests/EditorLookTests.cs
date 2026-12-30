using Avalonia;
using Avalonia.Automation;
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
        File.Delete(Path.Combine(EditorSettings.Current.Folder, "layout.json"));
        EditorSettings.Current = new EditorSettings(EditorSettings.Current.Folder);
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

    private static string NameOf(Control control) =>
        AutomationProperties.GetName(control) ?? (control switch
        {
            HeaderedContentControl { Header: string header } => header,
            ContentControl { Content: string content } => content,
            _ => null
        }) ?? control.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)) ?? string.Empty;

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
