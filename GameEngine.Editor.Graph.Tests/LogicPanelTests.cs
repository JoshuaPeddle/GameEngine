using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GameEngine.Editor.Graph.Controls;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;
using GameEngine.Editor.Graph.Tests;
using Microsoft.CodeAnalysis.CSharp;

[assembly: AvaloniaTestApplication(typeof(HeadlessApp))]

namespace GameEngine.Editor.Graph.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<Themed>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    public sealed class Themed : Application
    {
        public override void Initialize() => Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
    }
}

public class LogicPanelTests
{
    private static (Window Window, LogicPanel Panel) Open(string scene)
    {
        var panel = new LogicPanel();
        var window = new Window { Width = 1500, Height = 900, Content = panel };
        window.Show();
        Wait(panel.OpenAsync(Sources.Demo, scene));
        return (window, panel);
    }

    private static void Wait(Task task)
    {
        while (!task.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
        Dispatcher.UIThread.RunJobs();
        task.GetAwaiter().GetResult();
    }

    private static Point On(Window window, LogicPanel panel, SkiaSharp.SKPoint graph)
    {
        var local = new Point(graph.X * panel.Canvas.Zoom + panel.Canvas.Pan.X, graph.Y * panel.Canvas.Zoom + panel.Canvas.Pan.Y);
        return panel.Canvas.TranslatePoint(local, window)!.Value;
    }

    [AvaloniaTest]
    public void ClickingAStepShowsWhereItComesFrom()
    {
        var (window, panel) = Open("SceneSnake");
        SourceSpan? picked = null;
        panel.SourcePicked += span => picked = span;
        var node = panel.Canvas.Graph!.Nodes.First(n => n.Rows.Any(r => r.Text.Contains("Remove the food", StringComparison.Ordinal)));
        panel.Canvas.Look(new SkiaSharp.SKPoint(100 - node.Bounds.Left, 100 - node.Bounds.Top), 1);
        var row = node.Rows.First(r => r.Text.Contains("Remove the food", StringComparison.Ordinal));
        var at = On(window, panel, new SkiaSharp.SKPoint(node.Bounds.Left + 90, node.Bounds.Top + row.Top + 6));

        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);

        Assert.That(picked?.FileName, Is.EqualTo("SceneSnake.cs"));
        Assert.That(File.ReadLines(picked!.FilePath).ElementAt(picked.StartLine - 1), Does.Contain("theFood.Active = false"));
    }

    [AvaloniaTest]
    public void ZoomingKeepsThePointUnderThePointer()
    {
        var (_, panel) = Open("ScenePong");
        var at = new Point(300, 200);
        var before = panel.Canvas.ToGraph(at);

        panel.Canvas.ZoomAt(at, panel.Canvas.Zoom * 1.7f);

        var after = panel.Canvas.ToGraph(at);
        Assert.That(after.X, Is.EqualTo(before.X).Within(0.01));
        Assert.That(after.Y, Is.EqualTo(before.Y).Within(0.01));
    }

    [AvaloniaTest]
    public void PlayingFeedsTheGraph()
    {
        var (window, panel) = Open("ScenePong");
        Wait(panel.StartPlayingAsync(selfDriven: false));
        for (int i = 0; i < 120; i++) Wait(panel.StepAsync(1 / 60.0));
        Dispatcher.UIThread.RunJobs();

        Assert.That(panel.Canvas.State.Count, Is.Not.Null);
        Assert.That(panel.Canvas.Graph!.Nodes.SelectMany(n => n.Rows).Any(r => r.Site >= 0 && panel.Canvas.State.Count!(r.Site) is > 0), Is.True);
        using var frame = window.CaptureRenderedFrame();
        Assert.That(frame, Is.Not.Null);

        panel.StopPlaying();
        Assert.That(panel.Canvas.State.Heat, Is.Null);
    }

    [AvaloniaTest]
    public void OpeningAnAreaOfALargeSceneAndGoingBack()
    {
        var (_, panel) = Open("SceneEmberbrook");
        int overview = panel.Canvas.Graph!.Nodes.Count;

        panel.Open(new LogicPage.Area("Bank"));

        Assert.That(panel.Canvas.Graph!.Nodes.Select(n => n.Title), Does.Contain("Withdraw"));
        panel.Open(new LogicPage.Overview());
        Assert.That(panel.Canvas.Graph!.Nodes, Has.Count.EqualTo(overview));
    }

    private static LogicProject Edited(string file, Func<string, string> edit)
    {
        var compilation = Sources.Demo.Compilation;
        var tree = compilation.SyntaxTrees.Single(t => Path.GetFileName(t.FilePath) == file);
        return LogicProject.From(Sources.Demo.ProjectPath, compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(edit(tree.ToString()), (CSharpParseOptions)tree.Options, tree.FilePath, System.Text.Encoding.UTF8)));
    }

    [AvaloniaTest]
    public void AnEditKeepsThePageAndThePlaceOnIt()
    {
        var (_, panel) = Open("SceneSnake");
        var page = new LogicPage.Event("frame");
        panel.Open(page);
        panel.Canvas.Look(new SkiaSharp.SKPoint(-40, 25), 0.8f);

        Wait(panel.UpdateAsync(Edited("SceneSnake.cs", s => s.Replace("cSnake.Score++;", "cSnake.Score += 7;"))));

        Assert.That(panel.Page, Is.EqualTo(page));
        Assert.That(panel.Canvas.Pan, Is.EqualTo(new SkiaSharp.SKPoint(-40, 25)));
        Assert.That(panel.Scene!.Methods.Values.SelectMany(m => m.Body.Descendants()).Texts(), Does.Contain("Snake head score +7"));
    }

    [AvaloniaTest]
    public void CodeInTheMiddleOfBeingTypedLeavesAGraphAndSaysSo()
    {
        var (_, panel) = Open("SceneSnake");
        string whole = Sources.Demo.Compilation.SyntaxTrees.Single(t => Path.GetFileName(t.FilePath) == "SceneSnake.cs").ToString();
        for (int cut = whole.IndexOf("Initialize(", StringComparison.Ordinal); cut < whole.Length; cut += whole.Length / 9)
        {
            int at = cut;
            Assert.That(() => Wait(panel.UpdateAsync(Edited("SceneSnake.cs", s => s[..at]))), Throws.Nothing);
            Assert.That(panel.Canvas.Graph!.Nodes, Is.Not.Empty);
        }
        Assert.That(panel.Status, Does.Contain("last version without any"));

        Wait(panel.StartPlayingAsync(selfDriven: false));
        Assert.That(panel.IsPlaying, Is.True);
        Assert.That(panel.Status, Does.Contain("last version without errors"));
        panel.StopPlaying();
    }

    [AvaloniaTest]
    public void AGameThatIsAlreadyBrokenOpensWithAWarningAndDoesNotPlay()
    {
        var panel = new LogicPanel();
        new Window { Width = 1500, Height = 900, Content = panel }.Show();
        Wait(panel.OpenAsync(Edited("SceneSnake.cs", s => s.Replace("cSnake.Score++;", "cSnake.Score++")), "SceneSnake"));

        Assert.That(panel.Status, Does.Contain("1 error"));
        Assert.That(panel.Canvas.Graph!.Nodes, Is.Not.Empty);
        Wait(panel.StartPlayingAsync(selfDriven: false));
        Assert.That(panel.IsPlaying, Is.False);
        Assert.That(panel.Status, Does.Contain("until its code compiles").And.Contain("SceneSnake.cs:"));
    }

    [AvaloniaTest]
    public void ASceneThatVanishesWhileTypingStaysOnScreen()
    {
        var (_, panel) = Open("SceneSnake");
        int nodes = panel.Canvas.Graph!.Nodes.Count;

        Wait(panel.UpdateAsync(Edited("SceneSnake.cs", s => s.Replace("class SceneSnake : Scene", "class SceneSna"))));

        Assert.That(panel.Canvas.Graph!.Nodes, Has.Count.EqualTo(nodes));
        Assert.That(panel.Status, Does.Contain("not in the code right now"));
    }

    [AvaloniaTest]
    public void ReadingALargeSceneDoesNotHoldUpTheWindow()
    {
        var panel = new LogicPanel();
        new Window { Width = 1500, Height = 900, Content = panel }.Show();
        var reading = panel.OpenAsync(Sources.Demo, "SceneEmberbrook");

        Assert.That(reading.IsCompleted, Is.False);
        Assert.That(panel.Status, Does.Contain("Reading"));
        Wait(reading);
        Assert.That(panel.Scene!.Name, Is.EqualTo("SceneEmberbrook"));
    }

    [AvaloniaTest]
    public void PickingAnotherSceneWhileOneIsReadShowsTheLastOnePicked()
    {
        var (_, panel) = Open("ScenePong");
        var first = panel.OpenSceneAsync("SceneEmberbrook");
        var second = panel.OpenSceneAsync("SceneSnake");
        Wait(Task.WhenAll(first, second));

        Assert.That(panel.Scene!.Name, Is.EqualTo("SceneSnake"));
    }

    [AvaloniaTest]
    public void PlayingEmberbrookIsSafeAndSaysSo()
    {
        var (_, panel) = Open("SceneEmberbrook");
        Wait(panel.StartPlayingAsync(selfDriven: false));

        Assert.That(panel.IsPlaying, Is.True);
        Assert.That(panel.Status, Does.Contain("temporary folder").And.Contain("your permissions").And.Contain("not a sandbox"));
        panel.StopPlaying();
    }

    [AvaloniaTest]
    public void ALineOfCodeLeadsToItsStep()
    {
        var (_, panel) = Open("SceneSnake");
        string file = Sources.Demo.Compilation.SyntaxTrees.Single(t => Path.GetFileName(t.FilePath) == "SceneSnake.cs").FilePath;
        int line = File.ReadLines(file).ToList().FindIndex(l => l.Contains("theFood.Active = false", StringComparison.Ordinal)) + 1;

        Assert.That(panel.ShowLine(file, line), Is.True);
        Assert.That(panel.Canvas.State.SelectedRow?.Text, Is.EqualTo("Remove the food"));
        Assert.That(panel.ShowLine(file, 1), Is.False);
    }

    [AvaloniaTest]
    public void WhatPlayIsNotIsSaidBeforeItIsPressed()
    {
        var (window, panel) = Open("ScenePong");
        string Said() => string.Join('\n', window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
        Assert.That(Said(), Does.Contain("not a sandbox for code you do not trust"));

        panel.ShowsPlay = false;
        Assert.That(Said(), Does.Not.Contain("sandbox"));
    }

    [AvaloniaTest]
    public void OnWindowsPlayIsOffAndSaysWhy()
    {
        var (window, panel) = Open("ScenePong");
        var play = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Play and trace"));
        string Said() => string.Join('\n', window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));

        panel.IsWindows = true;
        Assert.That(play.IsEnabled, Is.False);
        Assert.That(Said(), Does.Contain("Play is not available on Windows yet").And.Not.Contain("sandbox"));

        // However it is started.
        Wait(panel.StartPlayingAsync(selfDriven: false));
        Assert.That((panel.IsPlaying, panel.Status), Is.EqualTo((false, "Play is not available on Windows yet: the game would use your real saves instead of a temporary folder.")));

        panel.AllowRealSaves = true;
        Assert.That(play.IsEnabled, Is.True);
        Assert.That(Said(), Does.Contain("not a sandbox"));
    }

    [AvaloniaTest]
    public void AHostCanShowTheGraphWithoutPlay()
    {
        var (window, panel) = Open("ScenePong");
        panel.ShowsPlay = false;

        Assert.That(window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content), Does.Not.Contain("Play and trace"));
        Assert.That(panel.Canvas.Graph!.Nodes, Is.Not.Empty);
    }

    [AvaloniaTest]
    public void AGameThatNeverFinishesDoesNotHoldUpTheWindow()
    {
        var panel = new LogicPanel();
        new Window { Width = 1500, Height = 900, Content = panel }.Show();
        Wait(panel.OpenAsync(Edited("SceneSnake.cs", s => s.Replace("cSnake.TimeSinceLastMove += (float)deltaSeconds;", "while (cSnake.Score > -1) { }")), "SceneSnake"));
        Wait(panel.StartPlayingAsync(selfDriven: false));
        panel.Preview.Game!.StepLimit = TimeSpan.FromSeconds(1.5);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var step = panel.StepAsync(1 / 60.0);
        panel.Open(new LogicPage.Event("frame"));
        Dispatcher.UIThread.RunJobs();
        Assert.That(clock.ElapsedMilliseconds, Is.LessThan(1000));
        Assert.That(step.IsCompleted, Is.False);

        Wait(step);
        Assert.That(panel.Status, Does.Contain("never ends"));
        panel.StopPlaying();
    }

    // A snake that gets 77 points while Escape or 1 is held.
    private static (Window Window, LogicPanel Panel) PlayWithKeys(string keys)
    {
        var panel = new LogicPanel();
        var window = new Window { Width = 1500, Height = 900, Content = panel };
        window.Show();
        Wait(panel.OpenAsync(Edited("SceneSnake.cs", s => s.Replace("inputManager.AddAction(GeKeys.W, \"Up\");",
            $"inputManager.AddAction(GeKeys.W, \"Up\"); inputManager.MapKeys(\"More\", {keys}); inputManager.BindAction(\"More\", held => cSnake.Score = held ? 77 : 5);")), "SceneSnake"));
        Wait(panel.StartPlayingAsync(selfDriven: false));
        Assert.That(panel.Preview.Game?.Problem, Is.Null);
        return (window, panel);
    }

    private static bool HasMore(LogicPanel panel)
    {
        Wait(panel.StepAsync(1 / 60.0));
        var asked = panel.Preview.Game!.AskAsync(new Worker.PlayRequest { Id = 0, Operation = Worker.PlayRequest.Describe });
        Wait(asked);
        TestContext.Out.WriteLine("SEEN " + string.Join(" | ", asked.Result!.Description!.Split((char)10).Where(l => l.Contains("77") || l.Contains("Score"))));
        return asked.Result!.Description!.Contains("77", StringComparison.Ordinal);
    }

    [AvaloniaTest]
    public void ThePreviewTakesOnlyTheKeysTheGameUses()
    {
        var (window, panel) = PlayWithKeys("GeKeys.D1");
        bool escaped = false;
        window.KeyDown += (_, e) => escaped |= e is { Key: Key.Escape, Handled: false };

        window.KeyPress(Key.NumPad1, RawInputModifiers.None, PhysicalKey.NumPad1, null);
        Assert.That(HasMore(panel), Is.True);
        window.KeyPress(Key.D1, RawInputModifiers.None, PhysicalKey.Digit1, null);
        window.KeyRelease(Key.NumPad1, RawInputModifiers.None, PhysicalKey.NumPad1, null);
        Assert.That(HasMore(panel), Is.True, "the other 1 is still held");
        window.KeyRelease(Key.D1, RawInputModifiers.None, PhysicalKey.Digit1, null);
        Assert.That(HasMore(panel), Is.False);

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.That(escaped, Is.True);
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.That(panel.Preview.IsFocused, Is.False, "Tab moves the focus on");
        panel.StopPlaying();
    }

    [AvaloniaTest]
    public void ShiftEscapeLeadsOutOfAGameThatTakesEveryKey()
    {
        var (window, panel) = PlayWithKeys("GeKeys.Escape, GeKeys.Tab, GeKeys.Shift, GeKeys.Enter");
        panel.Canvas.Focus();
        panel.Preview.Focus();

        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.That(HasMore(panel), Is.True);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.That(panel.Preview.IsFocused, Is.True);

        window.KeyPress(Key.LeftShift, RawInputModifiers.Shift, PhysicalKey.ShiftLeft, null);
        window.KeyPress(Key.Escape, RawInputModifiers.Shift, PhysicalKey.Escape, null);
        Assert.That(panel.Canvas.IsFocused, Is.True);
        Assert.That(HasMore(panel), Is.False, "Shift is not left down in the game");

        // Where it came from can be gone by now.
        panel.Preview.Focus();
        panel.Canvas.IsVisible = false;
        window.KeyPress(Key.Escape, RawInputModifiers.Shift, PhysicalKey.Escape, null);
        Assert.That(panel.Preview.IsFocused, Is.False);
        panel.StopPlaying();
    }
}
