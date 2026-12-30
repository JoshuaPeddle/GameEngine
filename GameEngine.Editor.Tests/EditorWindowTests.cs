using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit;
using GameEngine.Editor.Controls;
using GameEngine.Editor.Tests;
using GameEngine.Editor.ViewModels;

[assembly: AvaloniaTestApplication(typeof(EditorWindowTests))]

namespace GameEngine.Editor.Tests;

// The real window, laid out and drawn without a display.
public class EditorWindowTests
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).UseSkia();

    [AvaloniaTest]
    public void EveryTabOpensAndDraws()
    {
        var window = new AssetEditorWindow();
        window.Show();

        foreach (var tab in Enum.GetValues<EditorTab>())
        {
            ((AssetEditorViewModel)window.DataContext!).SelectedTab = (int)tab;
            Assert.That(window.CaptureRenderedFrame(), Is.Not.Null, $"{tab}");
        }

        window.Close();
    }

    // What a screen reader says, and what an agent that works by looking at the screen finds.
    [AvaloniaTest]
    public void ControlsHaveNamesThatSayWhatTheyAre()
    {
        var window = new AssetEditorWindow();
        window.Show();
        ((AssetEditorViewModel)window.DataContext!).SelectedTab = (int)EditorTab.Level;
        window.CaptureRenderedFrame();

        var names = window.GetVisualDescendants().OfType<Control>().Select(AutomationProperties.GetName).OfType<string>().ToList();

        Assert.That(names, Is.SupersetOf(new[]
        {
            "Level file", "Scene", "Entities", "Add entity", "Remove entity", "Level canvas", "Add component", "Latest action"
        }));
        window.Close();
    }

    [AvaloniaTest]
    public async Task CodeIsColouredByWhatItMeans()
    {
        var panel = new CodePanel();
        var window = new Window { Width = 900, Height = 400, Content = panel };
        window.Show();
        var editor = panel.GetVisualDescendants().OfType<TextEditor>().Single();
        editor.Text = "// note\npublic class Player { string name = \"Ann\"; int lives = 3; }\n";

        // The colours come from a thread of their own, and now and then a line is drawn before they do and not again.
        var expected = new[] { "#ff6a9955", "#ff569cd6", "#ff4ec9b0", "#ffce9178", "#ffb5cea8" };
        string[] colours = [];
        for (int attempt = 0; attempt < 200 && expected.Except(colours).Any(); attempt++)
        {
            await Task.Delay(25);
            editor.TextArea.TextView.Redraw();
            window.CaptureRenderedFrame();
            colours = [.. editor.TextArea.TextView.VisualLines.SelectMany(line => line.Elements)
                .Select(element => element.TextRunProperties?.ForegroundBrush).OfType<ISolidColorBrush>().Select(brush => brush.Color.ToString())];
        }

        Assert.That(colours, Is.SupersetOf(expected), "comment, keyword, type, string and number");
        window.Close();
    }
}
