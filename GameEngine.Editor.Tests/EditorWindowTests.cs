using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.VisualTree;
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
}
