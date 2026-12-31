using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using GameEngine.Editor.Controls;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Tests;

// The real window, with a person at the keyboard while an assistant changes the same game.
public class FollowTests
{
    private string _folder = null!;
    private AssetEditorWindow _window = null!;

    private AssetEditorViewModel Editor => (AssetEditorViewModel)_window.DataContext!;

    private string State => Path.Combine(_folder, "state");

    private TextEditor Code => _window.GetVisualDescendants().OfType<CodePanel>().Single().GetVisualDescendants().OfType<TextEditor>().Single();

    [SetUp]
    public void Open()
    {
        _folder = ConfinedFolder.RealPath(Directory.CreateTempSubdirectory("ge-follow-").FullName);
        Write("Hop.slnx", "<Solution />");
        Write("src/Hop/Hop.csproj", "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
        Write("src/Hop/A.cs", "// a\n");
        Write("src/Hop/B.cs", "// b\n");
        Write("src/Hop/levels/level1.json", """{ "entities": [ { "tag": "player", "components": [ { "type": "CTransform", "position": { "x": 40, "y": 60 } } ] } ] }""");

        _window = new AssetEditorWindow { Width = 1300, Height = 800 };
        _window.Show();
        Editor.ProjectEditor.ProjectFolderPath = Path.Combine(_folder, "src", "Hop", "Hop.csproj");
        Editor.Live.Open(Editor.ProjectEditor.ProjectFolderPath, State);
        Editor.Live.Follow = true;
        Editor.Code.Show(Path.Combine(_folder, "src", "Hop", "A.cs"));
        Editor.SelectedTab = (int)EditorTab.Code;
        Settle();
    }

    [TearDown]
    public void Close()
    {
        _window.Close();
        Directory.Delete(_folder, recursive: true);
    }

    private void Write(string name, string text)
    {
        var path = Path.Combine(_folder, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void Settle()
    {
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private void AssistantChanges(string name, string text, string operation = "files_edit")
    {
        Write(name, text);
        new ActivityLog(new ProjectState(State, _folder), "agent").Record(operation, true, $"Edited {name}.", [name]);
        Editor.Live.Tick();
        Settle();
    }

    private void Type(string letters)
    {
        _window.KeyTextInput(letters);
        Settle();
    }

    private string? OpenFile => Editor.Code.SelectedFile?.Name;

    [AvaloniaTest]
    public void WhatSomebodyTypesStaysInTheFileTheyTypeIn()
    {
        Code.TextArea.Focus();
        Type("one ");
        AssistantChanges("src/Hop/B.cs", "// changed\n");
        Type("two ");

        Assert.Multiple(() =>
        {
            Assert.That(OpenFile, Is.EqualTo("src/Hop/A.cs"));
            Assert.That(Code.Text, Does.StartWith("one two // a"));
            Assert.That(File.ReadAllText(Path.Combine(_folder, "src", "Hop", "B.cs")), Is.EqualTo("// changed\n"));
            Assert.That(Editor.Live.WaitingText, Is.EqualTo("B.cs changed"));
            Assert.That(_window.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "WaitingStep").IsEffectivelyVisible, Is.True);
        });
    }

    [AvaloniaTest]
    public void AfterSavingAndAPauseItIsShownAndLettersTypedThenLandNowhere()
    {
        Code.TextArea.Focus();
        Type("one ");
        AssistantChanges("src/Hop/B.cs", "// changed\n");

        _window.TypingPause = TimeSpan.Zero;
        Editor.Live.Tick();
        Settle();
        Assert.That((OpenFile, Editor.Live.WaitingText), Is.EqualTo(("src/Hop/A.cs", "B.cs changed")), "somebody who thinks for a while goes on where they were");

        Editor.Code.Document!.Save();
        Settle();
        Editor.Live.Tick();
        Settle();
        Type("two ");

        Assert.Multiple(() =>
        {
            Assert.That(OpenFile, Is.EqualTo("src/Hop/B.cs"));
            Assert.That(Code.Text, Is.EqualTo("// changed\n"));
            Assert.That(Editor.Live.Waiting, Is.Null);
            Assert.That(Editor.Code.Unsaved, Is.Empty);
            Assert.That(File.ReadAllText(Path.Combine(_folder, "src", "Hop", "A.cs")), Is.EqualTo("one // a\n"));
        });
    }

    [AvaloniaTest]
    public void ShowItGoesThereAtOnce()
    {
        Code.TextArea.Focus();
        Type("one ");
        AssistantChanges("src/Hop/B.cs", "// changed\n");

        var button = _window.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "WaitingStep").GetVisualDescendants().OfType<Button>().Single();
        var at = Avalonia.VisualExtensions.TranslatePoint(button, new Avalonia.Point(10, 10), _window)!.Value;
        _window.MouseDown(at, MouseButton.Left);
        _window.MouseUp(at, MouseButton.Left);
        Settle();
        Type("two ");

        Assert.That((OpenFile, Code.Text, Editor.Live.Waiting), Is.EqualTo(("src/Hop/B.cs", "// changed\n", (ActivityItem?)null)));
    }

    [AvaloniaTest]
    public void AFieldOfTheLevelKeepsTheKeyboardToo()
    {
        Editor.SelectedTab = (int)EditorTab.Level;
        Editor.LevelEditor.Level.TryOpen(Path.Combine(_folder, "src", "Hop", "levels", "level1.json"));
        Editor.LevelEditor.Level.SelectedLevelEntity = Editor.LevelEditor.Level.LevelEntities[0];
        Settle();
        var field = _window.GetVisualDescendants().OfType<TextBox>().First(box => box.IsEffectivelyVisible && box.IsEffectivelyEnabled && !box.IsReadOnly);
        field.Focus();
        Type("7");

        AssistantChanges("src/Hop/B.cs", "// changed\n");

        Assert.That((Editor.SelectedTab, field.IsKeyboardFocusWithin, Editor.Live.WaitingText), Is.EqualTo(((int)EditorTab.Level, true, "B.cs changed")));
    }

    [AvaloniaTest]
    public void WithoutAnybodyTypingItIsFollowedAtOnce()
    {
        AssistantChanges("src/Hop/B.cs", "// changed\n");
        Assert.That((OpenFile, Editor.Live.Waiting), Is.EqualTo(("src/Hop/B.cs", (ActivityItem?)null)));
    }

    [AvaloniaTest]
    public void AChangeToTheFileInWhichSomebodyTypesNeedsNoWaiting()
    {
        Code.TextArea.Focus();
        _window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        AssistantChanges("src/Hop/A.cs", "// other\n");

        Assert.That((Code.Text, Editor.Live.Waiting, Code.TextArea.IsKeyboardFocusWithin), Is.EqualTo(("// other\n", (ActivityItem?)null, true)));
    }

    private void Undo()
    {
        Code.Undo();
        Settle();
    }

    [AvaloniaTest]
    public void WhatWasTypedCanBeUndoneAfterLookingAtAnotherFile()
    {
        Code.TextArea.Focus();
        Type("one ");
        Editor.Code.Show(Path.Combine(_folder, "src", "Hop", "B.cs"));
        Settle();
        Assert.That((Code.Text, Code.CanUndo), Is.EqualTo(("// b\n", false)), "there is nothing to undo in a file that was only opened");

        Editor.Code.Show(Path.Combine(_folder, "src", "Hop", "A.cs"));
        Settle();
        Assert.That((Code.Text, Code.CaretOffset), Is.EqualTo(("one // a\n", 4)));
        Undo();

        Assert.That(Code.Text, Is.EqualTo("// a\n"));
    }

    [AvaloniaTest]
    public void AnAssistantsChangeCanBeUndoneLikeOnesOwnAndThenWhatWasTypedBefore()
    {
        Code.TextArea.Focus();
        Type("one ");
        Editor.Code.Document!.Save();
        Settle();
        AssistantChanges("src/Hop/A.cs", "one // a\n// theirs\n");
        Assert.That((Code.Text, Code.CaretOffset), Is.EqualTo(("one // a\n// theirs\n", 4)));

        Undo();
        Assert.That((Code.Text, Editor.Code.Document.IsDirty), Is.EqualTo(("one // a\n", true)));
        Undo();
        Assert.That(Code.Text, Is.EqualTo("// a\n"));
    }

    // Quitting the program, as with Cmd+Q: the system asks the application, and that closes the windows.
    [AvaloniaTest]
    public void QuittingAsksAboutUnsavedWorkToo()
    {
        using var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var windows = (ICollection<Window>)typeof(ClassicDesktopStyleApplicationLifetime).GetField("_windows", Hidden)!.GetValue(lifetime)!;
        // What the lifetime does for windows that open and close while it runs.
        windows.Add(_window);
        _window.Closed += (_, _) => windows.Remove(_window);
        Code.TextArea.Focus();
        Type("one ");

        Assert.That((Quit(), _window.IsVisible, Editor.AsksBeforeClosing), Is.EqualTo((false, true, true)));

        Editor.Code.Document!.Save();
        Settle();
        Assert.That((Editor.Code.Document.SaveProblem, Editor.Code.Document.IsDirty), Is.EqualTo(((string?)null, false)));
        Assert.That(Quit(), Is.True, Editor.UnsavedSummary);
        Assert.That(_window.IsVisible, Is.False);

        bool Quit()
        {
            var asked = new ShutdownRequestedEventArgs();
            typeof(ClassicDesktopStyleApplicationLifetime).GetMethod("OnShutdownRequested", Hidden)!.Invoke(lifetime, [null, asked]);
            Settle();
            return !asked.Cancel;
        }
    }
}
