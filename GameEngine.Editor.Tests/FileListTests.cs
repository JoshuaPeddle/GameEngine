using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GameEngine.Editor.Controls;
using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Tests;

public class FileListTests
{
    private readonly List<string> _files = [];
    private CodeWorkspaceViewModel _code = null!;
    private Window _window = null!;

    private FileList List => _window.GetVisualDescendants().OfType<FileList>().Single();

    private string? Chosen => _code.Tree.Selected?.Name;

    private void Open(params string[] files)
    {
        _files.Clear();
        _files.AddRange(files);
        _code = new CodeWorkspaceViewModel();
        _code.Open(() => _files.Select(name => new CodeFile("/games/Hop/" + name, name)));
        _window = new Window { Width = 900, Height = 600, Content = new CodePanel { DataContext = _code } };
        _window.Show();
        Settle();
    }

    [TearDown]
    public void Close() => _window.Close();

    private void Settle()
    {
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            _window.UpdateLayout();
        }
    }

    private FileRow Row(string name) => List.GetVisualDescendants().OfType<FileRow>().Single(row => row.IsVisible && row.DataContext is FileNode node && node.Name == name);

    private void Press(PhysicalKey key)
    {
        _window.KeyPressQwerty(key, RawInputModifiers.None);
        _window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Settle();
    }

    private void Click(Visual target, int times = 1)
    {
        var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), _window)!.Value;
        for (var i = 0; i < times; i++)
        {
            _window.MouseDown(at, MouseButton.Left);
            _window.MouseUp(at, MouseButton.Left);
        }

        Settle();
    }

    [AvaloniaTest]
    public void OfThousandsOfFilesOnlyThoseOnScreenAreMade()
    {
        Open([.. Enumerable.Range(0, 3000).Select(i => $"src/Hop/Many/File{i:0000}.cs"), "src/Hop/HopScene.cs"]);

        _code.SelectedFile = _code.Files.Single(file => file.Name.EndsWith("File2999.cs"));
        Settle();

        Assert.That(_code.Tree.Rows, Has.Count.EqualTo(3003));
        Assert.That(List.GetVisualDescendants().OfType<FileRow>().Count(), Is.LessThan(60));
        Assert.That(Row("File2999.cs").IsSelected, Is.True, "a file that opens is scrolled to");

        _code.Tree.Selected = _code.Tree.Rows[0];
        Settle();
        Assert.That(List.GetVisualDescendants().OfType<FileRow>().Where(row => row.IsVisible).Select(row => row.Bounds.Height).Distinct().ToList(), Has.Count.EqualTo(1),
            "folders and files are equally high, so that the scroll bar tells the truth");
    }

    [AvaloniaTest]
    public void TheArrowKeysOpenShutAndWalkFolders()
    {
        Open("src/Hop/Actors/Coin.cs", "src/Hop/Actors/Player.cs", "src/Hop/HopScene.cs");
        _code.SelectedFile = _code.Files.Single(file => file.Name.EndsWith("Coin.cs"));
        Settle();
        Row("Coin.cs").Focus();

        var steps = new List<string?>();
        foreach (var key in new[] { PhysicalKey.ArrowLeft, PhysicalKey.ArrowLeft, PhysicalKey.ArrowDown, PhysicalKey.ArrowUp, PhysicalKey.ArrowRight, PhysicalKey.ArrowRight, PhysicalKey.ArrowDown })
        {
            Press(key);
            steps.Add($"{Chosen} of {_code.Tree.Rows.Count}");
        }

        Assert.That(steps, Is.EqualTo(new[]
        {
            "Actors of 5", "Actors of 3", "HopScene.cs of 3", "Actors of 3", "Actors of 5", "Coin.cs of 5", "Player.cs of 5"
        }));
        Assert.That(Row("Player.cs").IsKeyboardFocusWithin, Is.True);
    }

    [AvaloniaTest]
    public void AFolderThatShutsIsChosenInPlaceOfTheFileInIt()
    {
        Open("src/Hop/Actors/Coin.cs", "src/Hop/HopScene.cs");
        _code.SelectedFile = _code.Files.Single(file => file.Name.EndsWith("Coin.cs"));
        Settle();

        Click(Row("Actors").GetVisualDescendants().OfType<ToggleButton>().Single());

        Assert.That(_code.Tree.Rows.Select(row => row.Name), Is.EqualTo(new[] { "src/Hop", "Actors", "HopScene.cs" }));
        Assert.That(Chosen, Is.EqualTo("Actors"));
        Assert.That(Row("Actors").IsSelected, Is.True);
        Assert.That(_code.SelectedFile?.Name, Does.EndWith("Coin.cs"), "the file stays open");
    }

    [AvaloniaTest]
    public void ADoubleClickOnItsNameOpensAFolder()
    {
        Open("src/Hop/Actors/Coin.cs", "src/Hop/HopScene.cs");
        var before = _code.Tree.Rows.Count;

        Click(Row("Actors").GetVisualDescendants().OfType<TextBlock>().Single(), times: 2);

        Assert.That(_code.Tree.Rows, Has.Count.Not.EqualTo(before));
    }

    [AvaloniaTest]
    public void FilesThatComeAndGoLeaveTheChosenOneWhereItIs()
    {
        Open("src/Hop/Actors/Coin.cs", "src/Hop/Actors/Player.cs", "src/Hop/HopScene.cs");
        _code.SelectedFile = _code.Files.Single(file => file.Name.EndsWith("Player.cs"));
        Settle();

        _files.Insert(0, "src/Hop/Actors/Bat.cs");
        _files.Remove("src/Hop/Actors/Coin.cs");
        _code.RefreshFiles();
        Settle();

        Assert.That(_code.Tree.Rows.Select(row => row.Name), Is.EqualTo(new[] { "src/Hop", "Actors", "Bat.cs", "Player.cs", "HopScene.cs" }));
        Assert.That(Row("Player.cs").IsSelected, Is.True);
        Assert.That(_code.SelectedFile?.Name, Does.EndWith("Player.cs"));
    }

    [AvaloniaTest]
    public void AScreenReaderHearsNamesAndWhetherAFolderIsOpen()
    {
        Open("src/Hop/Actors/Coin.cs", "src/Hop/HopScene.cs");
        var folder = ControlAutomationPeer.CreatePeerForElement(Row("Actors"));
        var states = (IExpandCollapseProvider)folder;
        states.Collapse();
        Settle();
        var shut = states.ExpandCollapseState;
        states.Expand();
        Settle();

        Assert.Multiple(() =>
        {
            Assert.That(folder.GetName(), Is.EqualTo("Actors"));
            Assert.That(folder.GetAutomationControlType(), Is.EqualTo(AutomationControlType.TreeItem));
            Assert.That(shut, Is.EqualTo(ExpandCollapseState.Collapsed));
            Assert.That(states.ExpandCollapseState, Is.EqualTo(ExpandCollapseState.Expanded));
            Assert.That(((IExpandCollapseProvider)ControlAutomationPeer.CreatePeerForElement(Row("Coin.cs"))).ExpandCollapseState, Is.EqualTo(ExpandCollapseState.LeafNode));
        });
    }
}
