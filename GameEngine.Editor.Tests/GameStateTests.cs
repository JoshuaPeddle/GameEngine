using System.Reflection;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Tests;

// Building and playing the sample games from the top of the window, as a person would.
public class GameStateTests
{
    private AssetEditorWindow _window = null!;

    private AssetEditorViewModel Editor => (AssetEditorViewModel)_window.DataContext!;

    private static string Demo => Path.Combine(
        typeof(GameStateTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(data => data.Key == "RepositoryRoot").Value!,
        "GameEngine.Demo", "GameEngine.Demo.csproj");

    [TearDown]
    public void Close() => _window?.Close();

    private async Task Until(Func<bool> condition, string what, int seconds = 90)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < end)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(20);
        }

        Assert.That(condition(), Is.True, $"{what}; it is {Editor.Game.Phase}: {Editor.Game.Text}. {Editor.LevelEditor.Status.Message}");
    }

    private void Play() => Editor.Game.PlayCommand.Execute().Subscribe(new Ignore());

    [AvaloniaTest]
    public async Task PlayBuildsAndRunsFromAnyViewAndStopsWhenTheLevelViewIsLeft()
    {
        _window = new AssetEditorWindow();
        _window.Show();
        Assert.That((Editor.Game.Phase, Editor.Game.CanPlay), Is.EqualTo((GamePhase.NoGame, false)));

        Editor.ProjectEditor.ProjectFolderPath = Demo;
        Editor.SelectedTab = (int)EditorTab.Code;
        Assert.That(Editor.Game.Phase, Is.EqualTo(GamePhase.NotBuilt));

        Play();
        await Until(() => Editor.Game.Phase == GamePhase.Running, "it runs");
        Assert.That(Editor.SelectedTab, Is.EqualTo((int)EditorTab.Level));
        await Until(HasPicture, "the game is drawn");

        var reached = false;
        _window.AddHandler(InputElement.KeyDownEvent, (_, key) => reached = key.Handled, RoutingStrategies.Bubble, handledEventsToo: true);
        _window.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.None);
        _window.KeyReleaseQwerty(PhysicalKey.W, RawInputModifiers.None);
        Assert.That(reached, Is.True, "the keyboard goes to the game");

        Play();
        Assert.That(Editor.Game.Phase, Is.EqualTo(GamePhase.Paused));

        Editor.SelectedTab = (int)EditorTab.Code;
        await Until(() => Editor.Game.Phase == GamePhase.Ready, "nobody sees it, so it does not go on");

        Play();
        await Until(() => Editor.Game.Phase == GamePhase.Running && HasPicture(), "it was built already, and runs again");
    }

    private bool HasPicture()
    {
        Dispatcher.UIThread.RunJobs();
        var view = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_window).OfType<Controls.EngineView>().SingleOrDefault();
        return view is { IsRunningAScene: true };
    }

    private sealed class Ignore : IObserver<ReactiveUI.Primitives.RxVoid>
    {
        public void OnNext(ReactiveUI.Primitives.RxVoid value) { }

        public void OnError(Exception error) => Assert.Fail(error.Message);

        public void OnCompleted() { }
    }
}
