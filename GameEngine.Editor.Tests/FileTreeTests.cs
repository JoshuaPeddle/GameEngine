using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Tests;

public class FileTreeTests
{
    private readonly List<string> _files = [];
    private CodeWorkspaceViewModel _code = null!;

    [SetUp]
    public void Open()
    {
        _files.Clear();
        _files.AddRange(["src/Hop/HopScene.cs", "src/Hop/Actors/Player.cs", "src/Hop/Actors/Coin.cs", "tests/Hop.Tests/HopTests.cs", "Build.cs"]);
        _code = new CodeWorkspaceViewModel();
        _code.Open(() => _files.Select(name => new CodeFile("/games/Hop/" + name, name)));
    }

    private string Outline(IEnumerable<FileNode>? nodes = null) => string.Join(" ", (nodes ?? _code.Tree.Roots).Select(node =>
        node.IsFolder ? $"{node.Name}{(node.IsExpanded ? "" : "(shut)")}[{Outline(node.Children)}]" : node.Name));

    private FileNode Node(string name) => FileTree.All(_code.Tree.Roots).Single(node => node.Name == name);

    [Test]
    public void FilesLieInTheirFoldersAndLongPathsWithNothingInThemAreOneStep() =>
        Assert.That(Outline(), Is.EqualTo("src/Hop[Actors(shut)[Coin.cs Player.cs] HopScene.cs] tests/Hop.Tests(shut)[HopTests.cs] Build.cs"));

    [Test]
    public void SelectingInTheTreeOpensTheFileAndOpeningAFileSelectsItInTheTree()
    {
        _code.Tree.Selected = Node("HopScene.cs");
        Assert.That(_code.SelectedFile?.Name, Is.EqualTo("src/Hop/HopScene.cs"));

        _code.SelectedFile = _code.Files.Single(file => file.Name.EndsWith("Coin.cs"));
        Assert.That(_code.Tree.Selected, Is.SameAs(Node("Coin.cs")));
        Assert.That(Node("Actors").IsExpanded, Is.True, "a file that opens is not hidden in a shut folder");
    }

    [Test]
    public void SelectingAFolderKeepsTheFileThatIsOpen()
    {
        _code.Tree.Selected = Node("HopScene.cs");
        _code.Tree.Selected = Node("Actors");

        Assert.That(_code.SelectedFile?.Name, Is.EqualTo("src/Hop/HopScene.cs"));
    }

    [Test]
    public void AFileThatComesOrGoesLeavesTheRestAsItWas()
    {
        var coin = Node("Coin.cs");
        _code.Tree.Selected = coin;
        Node("tests/Hop.Tests").IsExpanded = true;
        Node("tests/Hop.Tests").IsExpanded = false;

        _files.Add("src/Hop/Actors/Enemy.cs");
        _files.Remove("src/Hop/Actors/Player.cs");
        _code.RefreshFiles();

        Assert.Multiple(() =>
        {
            Assert.That(Outline(), Does.Contain("[Coin.cs Enemy.cs]"));
            Assert.That(Node("Coin.cs"), Is.SameAs(coin));
            Assert.That(_code.Tree.Selected, Is.SameAs(coin));
            Assert.That(Node("tests/Hop.Tests").IsExpanded, Is.False, "a folder that was shut by hand stays shut");
        });
    }

    [Test]
    public void AShutFolderStaysShutWhenFilesComeAlthoughTheOpenFileIsInIt()
    {
        _code.Tree.Selected = Node("Coin.cs");
        Node("src/Hop").IsExpanded = false;

        _files.Add("src/Hop/Actors/Enemy.cs");
        _code.RefreshFiles();

        Assert.That(Node("src/Hop").IsExpanded, Is.False);
        Assert.That(_code.Tree.Selected, Is.SameAs(Node("src/Hop")));
        Assert.That(_code.SelectedFile?.Name, Is.EqualTo("src/Hop/Actors/Coin.cs"));
    }

    [Test]
    public void AFolderShowsThatSomethingInItIsNotSaved()
    {
        var coin = _code.Files.Single(file => file.Name.EndsWith("Coin.cs"));
        _code.Tree.Mark(file => (file == coin, false));

        Assert.That(FileTree.All(_code.Tree.Roots).Where(node => node.IsUnsaved).Select(node => node.Name),
            Is.EqualTo(new[] { "src/Hop", "Actors", "Coin.cs" }));
    }
}
