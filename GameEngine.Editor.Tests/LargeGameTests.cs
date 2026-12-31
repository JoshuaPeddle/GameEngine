using Avalonia.Headless.NUnit;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Tests;

// What would be felt in a large game. Counted, and not timed, because time depends on what else runs.
public class LargeGameTests
{
    [AvaloniaTest]
    public async Task TheWindowDoesNotWaitWhileThousandsOfFilesAreLookedThrough()
    {
        var files = Enumerable.Range(0, 5000).Select(i => new CodeFile($"/games/Hop/File{i:0000}.cs", $"src/File{i:0000}.cs")).ToList();
        var threads = new List<int>();
        var code = new CodeWorkspaceViewModel();
        code.Open(() => { threads.Add(Environment.CurrentManagedThreadId); return files.ToList(); });

        files.Add(new CodeFile("/games/Hop/New.cs", "src/New.cs"));
        await code.LookForFilesAsync();

        Assert.That(code.Files, Has.Count.EqualTo(5001));
        Assert.That(code.Tree.Rows.Select(row => row.Name), Does.Contain("New.cs"));
        Assert.That(threads, Has.Count.EqualTo(2));
        Assert.That(threads[1], Is.Not.EqualTo(Environment.CurrentManagedThreadId));
    }

    [AvaloniaTest]
    public async Task WhatWasFoundForOneGameIsNotShownInAnother()
    {
        using var isOpenedElsewhere = new ManualResetEventSlim();
        var isFirst = true;
        var code = new CodeWorkspaceViewModel();
        code.Open(() =>
        {
            if (!isFirst)
                isOpenedElsewhere.Wait(TimeSpan.FromSeconds(10));
            isFirst = false;
            return Enumerable.Range(0, 600).Select(i => new CodeFile($"/games/One/{i}.cs", $"{i}.cs")).ToList();
        });

        var looking = code.LookForFilesAsync();
        code.Open(() => [new CodeFile("/games/Two/Only.cs", "Only.cs")]);
        isOpenedElsewhere.Set();
        await looking;

        Assert.That(code.Files.Select(file => file.Name), Is.EqualTo(new[] { "Only.cs" }));
    }

    [Test]
    public void AnEditIsShownOnceAndSavingDoesNotDrawTheLevelAgain()
    {
        var folder = Directory.CreateTempSubdirectory("ge-large-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "levels"));
            var file = Path.Combine(folder, "levels", "level1.json");
            string Level(int x) => $$"""{ "entities": [ { "tag": "a", "components": [ { "type": "CTransform", "position": { "x": {{x}}, "y": 0 } } ] }, { "tag": "b", "components": [] } ] }""";
            File.WriteAllText(file, Level(1));
            var level = new LevelDocumentViewModel(() => Path.Combine(folder, "Hop.csproj"), new EditorStatus());
            Assert.That(level.TryOpen(file), Is.True);
            var drawn = 0;
            level.DocumentChanged += () => drawn++;

            level.PlaceEntity("coin", new GameEngine.Core.Vec2(1, 2));
            Assert.That(drawn, Is.EqualTo(1));
            ObservableExtensions.Subscribe(level.SaveLevelFileCommand.Execute());
            Assert.That((drawn, level.HasUnsavedChanges), Is.EqualTo((1, false)));

            File.WriteAllText(file, Level(2));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
            Assert.That((level.CheckDisk(), drawn), Is.EqualTo((true, 2)));

            var (first, _) = level.Project();
            level.LevelEntities[1].Tag = "renamed";
            var (second, _) = level.Project();
            Assert.That(second.Entities[0].Components[0], Is.SameAs(first.Entities[0].Components[0]), "only what changed is read again");
            level.LevelEntities[0].Components[0].PosX = 9;
            Assert.That(level.Project().Level.Entities[0].Components[0].Data.GetProperty("position").GetProperty("x").GetDouble(), Is.EqualTo(9));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
