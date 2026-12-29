using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using GameEngine.Editor.Graph.Controls;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Tests;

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
        for (int i = 0; i < 120; i++) panel.Step(1 / 60.0);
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
}
