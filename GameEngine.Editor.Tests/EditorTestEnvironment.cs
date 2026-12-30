using GameEngine.Editor.Services;
using NUnit.Framework.Interfaces;
using ReactiveUI;
using ReactiveUI.Builder;
using ReactiveUI.Primitives.Concurrency;

[assembly: GameEngine.Editor.Tests.FreshSettings]

namespace GameEngine.Editor.Tests;

[SetUpFixture]
public class EditorTestEnvironment
{
    [OneTimeSetUp]
    public void RunReactiveCommandsInline()
    {
        RxAppBuilder.CreateReactiveUIBuilder()
            .WithCoreServices()
            .BuildApp();

        RxSchedulers.MainThreadScheduler = ImmediateSequencer.Instance;
        RxSchedulers.TaskpoolScheduler = ImmediateSequencer.Instance;
    }

    internal static string SettingsFolder { get; } = Directory.CreateTempSubdirectory("ge-settings-").FullName;

    [OneTimeTearDown]
    public void ForgetSettings() => Directory.Delete(SettingsFolder, recursive: true);
}

// Tests must neither read nor change how the editor of the person running them is set up, and one
// must not find the panes as another left them.
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class FreshSettingsAttribute : Attribute, ITestAction
{
    public ActionTargets Targets => ActionTargets.Test;

    public void BeforeTest(ITest test) => EditorSettings.Current = new EditorSettings(
        Directory.CreateDirectory(Path.Combine(EditorTestEnvironment.SettingsFolder, Guid.NewGuid().ToString("N"))).FullName);

    public void AfterTest(ITest test) { }
}

public sealed class StubFilePicker : IFilePickerService
{
    public string? ImagePath { get; set; }

    public string? ProjectPath { get; set; }

    public string? FolderPath { get; set; }

    public Task<string?> PromptForImagePath() => Task.FromResult(ImagePath);

    public Task<string?> PromptForProjectPath() => Task.FromResult(ProjectPath);

    public Task<string?> PromptForFolderPath() => Task.FromResult(FolderPath);
}
