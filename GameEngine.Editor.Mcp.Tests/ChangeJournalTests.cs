using System.Text;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Mcp.Tests;

public class ChangeJournalTests
{
    private TemporaryFolder _temporary = null!;
    private ConfinedFolder _files = null!;
    private ProjectState _state = null!;
    private ChangeJournal _journal = null!;

    [SetUp]
    public void MakeAProject()
    {
        _temporary = new TemporaryFolder();
        _temporary.Write("project/a.txt", "one");
        _files = new ConfinedFolder(Path.Combine(_temporary.Path, "project"));
        _state = new ProjectState(Path.Combine(_temporary.Path, "state"), _files.Root);
        _journal = new ChangeJournal(_files, _state);
    }

    [TearDown]
    public void Clean() => _temporary.Dispose();

    private string Read(string path) => File.ReadAllText(Path.Combine(_files.Root, path));

    private bool Exists(string path) => File.Exists(Path.Combine(_files.Root, path));

    private static FileChange Change(string path, string? content, string? revision = null) =>
        new(path, content == null ? null : Encoding.UTF8.GetBytes(content), revision);

    private Task Commit(params FileChange[] changes) => _journal.CommitAsync("test", changes, default);

    [Test]
    public async Task UndoAndRedoWalkThroughEditsCreationsAndDeletions()
    {
        await Commit(Change("a.txt", "two"), Change("new/b.txt", "made"));
        await Commit(Change("a.txt", null));
        Assert.That(Exists("a.txt"), Is.False);

        await _journal.UndoAsync(default);
        Assert.That(Read("a.txt"), Is.EqualTo("two"));
        await _journal.UndoAsync(default);
        Assert.That((Read("a.txt"), Exists("new/b.txt")), Is.EqualTo(("one", false)));

        await _journal.RedoAsync(default);
        await _journal.RedoAsync(default);
        Assert.That((Exists("a.txt"), Read("new/b.txt")), Is.EqualTo((false, "made")));
    }

    [Test]
    public async Task AnotherSessionCanUndoWhatThisOneDid()
    {
        await Commit(Change("a.txt", "two"));

        await new ChangeJournal(_files, new ProjectState(Path.Combine(_temporary.Path, "state"), _files.Root)).UndoAsync(default);

        Assert.That(Read("a.txt"), Is.EqualTo("one"));
    }

    [Test]
    public async Task UndoRefusesToTakeAwaySomeoneElsesChange()
    {
        await Commit(Change("a.txt", "two"), Change("b.txt", "made"));
        File.WriteAllText(Path.Combine(_files.Root, "a.txt"), "typed by a person");

        Assert.That(async () => await _journal.UndoAsync(default),
            Throws.TypeOf<OperationException>().With.Message.Contains("a.txt has been changed since"));
        Assert.That((Read("a.txt"), Exists("b.txt")), Is.EqualTo(("typed by a person", true)), "nothing is half undone");
    }

    [Test]
    public async Task ABlockedChangeCanBeSkippedToReachTheOnesBefore()
    {
        await Commit(Change("b.txt", "first"));
        await Commit(Change("b.txt", "second"));
        await Commit(Change("a.txt", "two"));
        File.WriteAllText(Path.Combine(_files.Root, "a.txt"), "typed by a person");

        Assert.That(async () => await _journal.UndoAsync(default), Throws.TypeOf<OperationException>().With.Message.Contains("skipBlocked"));
        var (undone, skipped) = await _journal.UndoAsync(default, skipBlocked: true);
        await _journal.UndoAsync(default);

        Assert.Multiple(() =>
        {
            Assert.That(undone.Files[0].Path, Is.EqualTo("b.txt"));
            Assert.That(skipped, Has.Count.EqualTo(1));
            Assert.That((Read("a.txt"), Exists("b.txt")), Is.EqualTo(("typed by a person", false)));
        });
    }

    [Test]
    public async Task AChangeThatWasRecordedButOnlyHalfWrittenCanStillBeUndone()
    {
        await Commit(Change("a.txt", "two"), Change("b.txt", "made"));
        File.WriteAllText(Path.Combine(_files.Root, "a.txt"), "one");

        await _journal.UndoAsync(default);

        Assert.That((Read("a.txt"), Exists("b.txt")), Is.EqualTo(("one", false)), "a crash between the record and the last file leaves exactly this");
    }

    [Test]
    public async Task AHistoryThatNamesAFileInsteadOfAHashIsNotFollowed()
    {
        _temporary.Write("outside.txt", "secret");
        await Commit(Change("a.txt", "two"));
        var journal = Path.Combine(_state.History, "journal.json");
        var before = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(journal))!;
        before["entries"]![0]!["files"]![0]!["before"] = Path.Combine(_temporary.Path, "outside.txt");
        await File.WriteAllTextAsync(journal, before.ToJsonString());

        Assert.That(async () => await _journal.UndoAsync(default), Throws.TypeOf<OperationException>());
        Assert.That(Read("a.txt"), Is.EqualTo("two"));
    }

    // Player.png and player.png are one file on a Mac or Windows and two on Linux, so a project
    // that holds both, or a change that names both, does not survive moving between them.
    [TestCase("A.txt")]
    [TestCase("Sub/b.txt")]
    public async Task APathThatDiffersOnlyInCaseFromAFileIsRefused(string path)
    {
        await Commit(Change("sub/b.txt", "kept"));

        Assert.That(async () => await Commit(Change(path, "lost")), Throws.TypeOf<OperationException>().With.Message.Contains("differs only in case"));
        Assert.That((Read("a.txt"), Read("sub/b.txt")), Is.EqualTo(("one", "kept")));
    }

    [Test]
    public void AChangeThatNamesTheSameFileTwiceIsRefused()
    {
        Assert.That(async () => await Commit(Change("New.txt", "x"), new FileChange("new.txt", null)),
            Throws.TypeOf<OperationException>().With.Message.Contains("twice"));
        Assert.That(Exists("New.txt"), Is.False);
    }

    [Test]
    [Platform(Exclude = "Win", Reason = "Rights work differently there.")]
    public void AStateFolderOfSomeoneElseIsNotUsed()
    {
        if (Environment.UserName == "root")
            Assert.Ignore("Everything belongs to root.");

        Assert.That(() => new ProjectState("/usr", _files.Root), Throws.TypeOf<OperationException>().With.Message.Contains("belongs to someone else"));
    }

    [Test]
    public void ManyCanClearTheSameOldResultsAway()
    {
        for (var round = 0; round < 40; round++)
        {
            for (var file = 0; file < 20; file++)
                _temporary.Write($"state/projects/project-old/jobs/{file}.json", "{}");
            var folder = Path.Combine(_temporary.Path, "state", "projects", "project-old");

            Assert.That(() => Parallel.For(0, 8, _ => ProjectState.DeleteOldResults(folder)), Throws.Nothing);
            Assert.That(Directory.Exists(Path.Combine(folder, "jobs")), Is.False);
        }
    }

    [Test]
    public async Task WhatASessionThatWasKilledLeftBehindIsRemovedAtTheNextStart()
    {
        var left = Path.Combine(_temporary.Path, "state", "projects", "other-project", "sessions", "dead-1234", "release-abc");
        Directory.CreateDirectory(left);
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(left)!, DateTime.UtcNow.AddHours(-1));
        await using var session = new EditorSession(new EditorSessionOptions
        {
            ProjectsFolder = Directory.CreateDirectory(Path.Combine(_temporary.Path, "games")).FullName, StateFolder = Path.Combine(_temporary.Path, "state")
        });

        Assert.That(() => Directory.Exists(Path.GetDirectoryName(left)), Is.False.After(5000, 50), "no project has to be opened for it");
    }

    [Test]
    public void AStaleRevisionWritesNothingAtAll()
    {
        Assert.That(async () => await Commit(Change("b.txt", "made"), Change("a.txt", "two", "000000000000")),
            Throws.TypeOf<OperationException>().With.Message.Contains("has changed since revision"));
        Assert.That((Read("a.txt"), Exists("b.txt")), Is.EqualTo(("one", false)));
    }

    [Test]
    public async Task ANewChangeForgetsWhatWasUndone()
    {
        await Commit(Change("a.txt", "two"));
        await _journal.UndoAsync(default);
        await Commit(Change("a.txt", "three"));

        Assert.That(async () => await _journal.RedoAsync(default), Throws.TypeOf<OperationException>().With.Message.Contains("nothing to redo"));
    }

    [Test]
    public async Task WritingTheSameContentIsNotAChange()
    {
        var changed = await _journal.CommitAsync("same", [Change("a.txt", "one")], default);

        Assert.Multiple(() =>
        {
            Assert.That(changed, Is.Empty);
            Assert.That(_journal.Next().Undo, Is.Null);
        });
    }

    [Test]
    public async Task ManySessionsWritingAtOnceLoseNothing()
    {
        await Task.WhenAll(Enumerable.Range(0, 20).Select(index =>
            new ChangeJournal(_files, _state).CommitAsync($"file {index}", [Change($"many/{index}.txt", $"{index}")], default)));

        for (var index = 0; index < 20; index++)
            await _journal.UndoAsync(default);

        Assert.That(_journal.Next().Undo, Is.Null);
        Assert.That(Directory.EnumerateFiles(Path.Combine(_files.Root, "many")), Is.Empty);
    }

    [Test]
    [Platform(Exclude = "Win")]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task KeepsAScriptRunnable()
    {
        var script = Path.Combine(_files.Root, "a.txt");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        await Commit(Change("a.txt", "two"));

        Assert.That(File.GetUnixFileMode(script).HasFlag(UnixFileMode.UserExecute), Is.True);
    }
}
