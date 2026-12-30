using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Mcp.Tests;

public class ConfinedFolderTests
{
    private TemporaryFolder _temporary = null!;
    private ConfinedFolder _folder = null!;

    [SetUp]
    public void MakeAProjectNextToSomethingPrivate()
    {
        _temporary = new TemporaryFolder();
        _temporary.Write("private/secret.txt", "secret");
        _temporary.Write("project/scene.cs", "class Scene {}");
        _folder = new ConfinedFolder(Path.Combine(_temporary.Path, "project"));
    }

    [TearDown]
    public void Clean() => _temporary.Dispose();

    [TestCase("../private/secret.txt")]
    [TestCase("sub/../../private/secret.txt")]
    [TestCase("..\\private\\secret.txt")]
    [TestCase("/etc/passwd")]
    [TestCase("~/secret")]
    [TestCase("C:/Windows/win.ini")]
    [TestCase("scene.cs:stream")]
    [TestCase("...")]
    [TestCase("")]
    public void RefusesAPathThatCouldLeaveTheProject(string path)
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => _folder.ResolveForReading(path), Throws.TypeOf<OperationException>());
            Assert.That(() => _folder.ResolveForWriting(path), Throws.TypeOf<OperationException>());
        });
    }

    [Test]
    [Platform(Exclude = "Win", Reason = "Making a symbolic link needs a privilege there.")]
    public void RefusesALinkThatLeadsOutside()
    {
        var project = _folder.Root;
        var outside = Path.Combine(_temporary.Path, "private");
        File.CreateSymbolicLink(Path.Combine(project, "file-link"), Path.Combine(outside, "secret.txt"));
        Directory.CreateSymbolicLink(Path.Combine(project, "folder-link"), outside);
        Directory.CreateSymbolicLink(Path.Combine(project, "chained-link"), Path.Combine(project, "folder-link"));
        File.CreateSymbolicLink(Path.Combine(project, "relative-link"), "../private/secret.txt");
        File.CreateSymbolicLink(Path.Combine(project, "dangling-link"), Path.Combine(outside, "not-there-yet.txt"));
        Directory.CreateSymbolicLink(Path.Combine(project, "loop"), Path.Combine(project, "loop"));

        Assert.Multiple(() =>
        {
            foreach (var path in new[]
                     {
                         "file-link", "folder-link/secret.txt", "chained-link/secret.txt", "relative-link", "dangling-link",
                         "folder-link/new.txt", "loop/x"
                     })
                Assert.That(() => _folder.ResolveForWriting(path), Throws.TypeOf<OperationException>(), path);
            Assert.That(_folder.Files().Select(_folder.Relative), Is.EqualTo(new[] { "scene.cs" }), "listing does not follow links");
        });
    }

    [Test]
    [Platform(Exclude = "Win", Reason = "Making a symbolic link needs a privilege there.")]
    public void FollowsALinkThatStaysInsideButStillProtectsWhatItPointsAt()
    {
        _temporary.Write("project/.git/config", "[core]");
        File.CreateSymbolicLink(Path.Combine(_folder.Root, "alias.cs"), Path.Combine(_folder.Root, "scene.cs"));
        Directory.CreateSymbolicLink(Path.Combine(_folder.Root, "innocent"), Path.Combine(_folder.Root, ".git"));

        Assert.Multiple(() =>
        {
            Assert.That(_folder.ResolveForReading("alias.cs"), Is.EqualTo(Path.Combine(_folder.Root, "scene.cs")));
            Assert.That(() => _folder.ResolveForWriting("innocent/hooks/pre-commit"), Throws.TypeOf<OperationException>());
        });
    }

    [TestCase(".git/config", "git")]
    [TestCase(".GIT/hooks/pre-commit", "git")]
    [TestCase("release.keystore", "signing keys")]
    [TestCase("keys/AuthKey.p8", "signing keys")]
    [TestCase(".env", "signing keys")]
    [TestCase(".env.production", "signing keys")]
    public void KeepsAwayFromGitAndCredentials(string path, string reason)
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => _folder.ResolveForReading(path), Throws.TypeOf<OperationException>().With.Message.Contains(reason));
            Assert.That(() => _folder.ResolveForWriting(path), Throws.TypeOf<OperationException>().With.Message.Contains(reason));
        });
    }

    [Test]
    public void ReadsBuildOutputButDoesNotWriteIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => _folder.ResolveForReading("bin/Debug/log.txt"), Throws.Nothing);
            Assert.That(() => _folder.ResolveForWriting("bin/Debug/log.txt"), Throws.TypeOf<OperationException>());
        });
    }
}
