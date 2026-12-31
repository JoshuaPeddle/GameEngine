using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using GameEngine.Core;
using GameEngine.Core.Systems;

namespace GameEngine.Runner.Avalonia.Tests;

public class KeyboardTests
{
    private sealed class MappingScene(GeKeys[] keys) : Scene
    {
        public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
        {
            foreach (var key in keys) input.MapKeys(key.ToString(), key);
        }
    }

    // A game that uses only these keys, with a button before and one after it in the window.
    private sealed class Playing : IDisposable
    {
        private readonly Engine _engine = new(audioEnabled: false);
        private readonly Window _window;

        public Playing(params GeKeys[] mapped)
        {
            _engine.ChangeScene(new MappingScene(mapped));
            _engine.Tick(0);
            View = new GameView { Engine = _engine };
            _window = new Window { Width = 300, Height = 300, Content = new StackPanel { Children = { Before, View, After } } };
            _window.KeyDown += (_, e) => Left = e.Handled ? null : e.Key;
            _window.Show();
            View.Focus();
        }

        public GameView View { get; }
        public Button Before { get; } = new() { Content = "Before" };
        public Button After { get; } = new() { Content = "After" };
        public Key? Left { get; private set; }

        public bool Holds(GeKeys key) => _engine.InputManager.IsActionActive(key.ToString());

        public void Down(Key key, PhysicalKey physical = PhysicalKey.None, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Left = null;
            _window.KeyPress(key, modifiers, physical, null);
        }

        public void Up(Key key, PhysicalKey physical = PhysicalKey.None, RawInputModifiers modifiers = RawInputModifiers.None) =>
            _window.KeyRelease(key, modifiers, physical, null);

        public void Dispose()
        {
            _window.Content = null;
            _window.Close();
            _engine.Dispose();
        }
    }

    private static IEnumerable<TestCaseData> EveryKey()
    {
        foreach (var letter in Enumerable.Range('A', 26).Select(c => ((char)c).ToString()))
            yield return new TestCaseData(Enum.Parse<GeKeys>(letter), Enum.Parse<Key>(letter));
        for (int digit = 0; digit <= 9; digit++)
        {
            yield return new TestCaseData(Enum.Parse<GeKeys>($"D{digit}"), Enum.Parse<Key>($"D{digit}"));
            yield return new TestCaseData(Enum.Parse<GeKeys>($"D{digit}"), Enum.Parse<Key>($"NumPad{digit}"));
        }

        foreach (var (key, host) in new[]
        {
            (GeKeys.Space, Key.Space), (GeKeys.Up, Key.Up), (GeKeys.Down, Key.Down), (GeKeys.Left, Key.Left), (GeKeys.Right, Key.Right),
            (GeKeys.Enter, Key.Enter), (GeKeys.Enter, Key.Return), (GeKeys.Escape, Key.Escape), (GeKeys.Tab, Key.Tab), (GeKeys.Backspace, Key.Back),
            (GeKeys.Shift, Key.LeftShift), (GeKeys.Shift, Key.RightShift), (GeKeys.Ctrl, Key.LeftCtrl), (GeKeys.Ctrl, Key.RightCtrl)
        })
            yield return new TestCaseData(key, host);
    }

    [Test]
    public void NoKeyOfTheEngineIsLeftOutHere() =>
        Assert.That(EveryKey().Select(test => (GeKeys)test.Arguments[0]!).Distinct(), Is.EquivalentTo(Enum.GetValues<GeKeys>()));

    [AvaloniaTest, TestCaseSource(nameof(EveryKey))]
    public void AKeyReachesTheGame(GeKeys key, Key host)
    {
        using var game = new Playing(Enum.GetValues<GeKeys>());

        game.Down(host);
        Assert.That(Enum.GetValues<GeKeys>().Where(game.Holds), Is.EqualTo(new[] { key }));
        Assert.That(game.Left, Is.Null, "the window does not get it as well");
        game.Up(host);
        Assert.That(game.Holds(key), Is.False);
    }

    [AvaloniaTest]
    [TestCase(GeKeys.D1, Key.D1, PhysicalKey.Digit1, Key.NumPad1, PhysicalKey.NumPad1)]
    [TestCase(GeKeys.Enter, Key.Enter, PhysicalKey.Enter, Key.Enter, PhysicalKey.NumPadEnter)]
    [TestCase(GeKeys.Shift, Key.LeftShift, PhysicalKey.ShiftLeft, Key.RightShift, PhysicalKey.ShiftRight)]
    [TestCase(GeKeys.Ctrl, Key.LeftCtrl, PhysicalKey.ControlLeft, Key.RightCtrl, PhysicalKey.ControlRight)]
    public void ASharedKeyIsHeldUntilTheLastOfThemIsReleased(GeKeys key, Key one, PhysicalKey onePlace, Key other, PhysicalKey otherPlace)
    {
        var held = key == GeKeys.Shift ? RawInputModifiers.Shift : key == GeKeys.Ctrl ? RawInputModifiers.Control : RawInputModifiers.None;
        foreach (bool firstGoesFirst in new[] { true, false })
        {
            using var game = new Playing(key);
            game.Down(one, onePlace, held);
            game.Down(other, otherPlace, held);

            game.Up(firstGoesFirst ? one : other, firstGoesFirst ? onePlace : otherPlace, held);
            Assert.That(game.Holds(key), Is.True);
            game.Up(firstGoesFirst ? other : one, firstGoesFirst ? otherPlace : onePlace);
            Assert.That(game.Holds(key), Is.False);
        }
    }

    // macOS says nothing when the first of two goes up, and then names whichever was last.
    [AvaloniaTest]
    public void TwoShiftKeysThatAreReleasedAsOneLeaveNoneBehind()
    {
        using var game = new Playing(GeKeys.Shift, GeKeys.W);
        game.Down(Key.W, PhysicalKey.W);
        game.Down(Key.LeftShift, PhysicalKey.ShiftLeft, RawInputModifiers.Shift);
        game.Up(Key.RightShift, PhysicalKey.ShiftRight);

        Assert.That(game.Holds(GeKeys.Shift), Is.False);
        Assert.That(game.Holds(GeKeys.W), Is.True);
    }

    [AvaloniaTest]
    public void AKeyTheGameDoesNotUseStaysWithTheWindow()
    {
        using var game = new Playing(GeKeys.W);

        foreach (var key in new[] { Key.Escape, Key.Enter, Key.Back, Key.LeftShift, Key.D1, Key.A })
        {
            game.Down(key);
            Assert.That(game.Left, Is.EqualTo(key));
            game.Up(key);
        }

        game.Down(Key.Tab);
        Assert.That(game.After.IsFocused, Is.True, "Tab moves the focus on");
    }

    [AvaloniaTest]
    public void AGameThatUsesTabKeepsTheFocus()
    {
        using var game = new Playing(GeKeys.Tab);
        game.Down(Key.Tab);
        Assert.That(game.View.IsFocused, Is.True);
        Assert.That(game.Holds(GeKeys.Tab), Is.True);
    }

    [AvaloniaTest]
    public void ShortcutsAreLeftToTheWindowUnlessTheGamePlaysWithCtrl()
    {
        using var plain = new Playing(GeKeys.S);
        plain.Down(Key.S, PhysicalKey.S, RawInputModifiers.Control);
        Assert.That((plain.Holds(GeKeys.S), plain.Left), Is.EqualTo((false, (Key?)Key.S)));

        using var sneaking = new Playing(GeKeys.S, GeKeys.Ctrl);
        sneaking.Down(Key.S, PhysicalKey.S, RawInputModifiers.Meta);
        Assert.That(sneaking.Holds(GeKeys.S), Is.False, "Cmd is never the game's");
        sneaking.Down(Key.S, PhysicalKey.S, RawInputModifiers.Control);
        Assert.That(sneaking.Holds(GeKeys.S), Is.True);
    }

    [AvaloniaTest]
    public void AKeyHeldBeforeCtrlIsStillReleased()
    {
        using var game = new Playing(GeKeys.W);
        game.Down(Key.W, PhysicalKey.W);
        game.Up(Key.W, PhysicalKey.W, RawInputModifiers.Control);
        Assert.That(game.Holds(GeKeys.W), Is.False);
    }

    [AvaloniaTest]
    public void NothingStaysDownWhenTheFocusLeaves()
    {
        using var game = new Playing(GeKeys.Shift, GeKeys.W);
        game.Down(Key.W, PhysicalKey.W);
        game.Down(Key.LeftShift, PhysicalKey.ShiftLeft, RawInputModifiers.Shift);
        game.Before.Focus();
        Assert.That(game.Holds(GeKeys.W) || game.Holds(GeKeys.Shift), Is.False);
    }

    [TestCase("w", "KeyW", GeKeys.W)]
    [TestCase("W", "KeyW", GeKeys.W)]
    [TestCase("z", "KeyW", GeKeys.Z, TestName = "a French keyboard means the letter on the key")]
    [TestCase("ц", "KeyW", GeKeys.W, TestName = "an alphabet without W means the place")]
    [TestCase("1", "Digit1", GeKeys.D1)]
    [TestCase("!", "Digit1", GeKeys.D1, TestName = "Shift and 1")]
    [TestCase("&", "Digit1", GeKeys.D1, TestName = "1 on a French keyboard")]
    [TestCase("9", "Numpad9", GeKeys.D9)]
    [TestCase("ArrowUp", "Numpad8", GeKeys.Up, TestName = "the number pad without Num Lock")]
    [TestCase("Insert", "Numpad0", null)]
    [TestCase("Enter", "NumpadEnter", GeKeys.Enter)]
    [TestCase("Shift", "ShiftRight", GeKeys.Shift)]
    [TestCase("Control", "ControlLeft", GeKeys.Ctrl)]
    [TestCase("Escape", "Escape", GeKeys.Escape)]
    [TestCase("Tab", "Tab", GeKeys.Tab)]
    [TestCase("Backspace", "Backspace", GeKeys.Backspace)]
    [TestCase(" ", "Space", GeKeys.Space)]
    [TestCase("ArrowLeft", "ArrowLeft", GeKeys.Left)]
    [TestCase("F1", "F1", null)]
    [TestCase("Meta", "MetaLeft", null)]
    [TestCase(null, null, null)]
    public void ABrowsersKeyIsUnderstood(string? key, string? code, GeKeys? expected) =>
        Assert.That(BrowserKeyboard.KeyOf(key, code), Is.EqualTo(expected));

    [AvaloniaTest]
    public void TheBrowserKeepsWhatTheGameDoesNotUse()
    {
        using var game = new Playing(GeKeys.W, GeKeys.D1, GeKeys.Escape);

        Assert.That(BrowserKeyboard.Down("Tab", "Tab", false, false, false), Is.False);
        Assert.That(BrowserKeyboard.Down("w", "KeyW", false, true, false), Is.False, "Ctrl+W");
        Assert.That(game.Holds(GeKeys.W), Is.False);

        Assert.That(BrowserKeyboard.Down("Escape", "Escape", false, false, false), Is.True);
        Assert.That(BrowserKeyboard.Down("w", "KeyW", false, false, false), Is.False, "letters still reach a text box");
        Assert.That(new[] { GeKeys.W, GeKeys.Escape }.All(game.Holds), Is.True);

        BrowserKeyboard.Up("W", "KeyW", true, false, false);
        Assert.That(game.Holds(GeKeys.W), Is.False);
        BrowserKeyboard.ReleaseAll();
        Assert.That(game.Holds(GeKeys.Escape), Is.False);
    }

    [AvaloniaTest]
    public void ADigitPressedBeforeShiftIsReleasedAfterIt()
    {
        using var game = new Playing(GeKeys.D1, GeKeys.Shift);
        BrowserKeyboard.Down("1", "Digit1", false, false, false);
        BrowserKeyboard.Down("Shift", "ShiftLeft", true, false, false);
        BrowserKeyboard.Up("!", "Digit1", true, false, false);
        Assert.That((game.Holds(GeKeys.D1), game.Holds(GeKeys.Shift)), Is.EqualTo((false, true)));
    }

    [AvaloniaTest]
    public void AButtonOnTopOfTheGameKeepsItsKeysInABrowser()
    {
        using var game = new Playing(GeKeys.Enter, GeKeys.W);
        game.After.Focus();
        BrowserKeyboard.Down("Enter", "Enter", false, false, false);
        BrowserKeyboard.Down("w", "KeyW", false, false, false);
        Assert.That((game.Holds(GeKeys.Enter), game.Holds(GeKeys.W)), Is.EqualTo((false, true)));
    }

    // The page and Avalonia can both hear of one key.
    [AvaloniaTest]
    public void HearingOfAKeyTwiceLeavesNothingDown()
    {
        using var game = new Playing(GeKeys.A);
        game.Down(Key.A, PhysicalKey.A);
        BrowserKeyboard.Down("a", "KeyA", false, false, false);
        BrowserKeyboard.Up("a", "KeyA", false, false, false);
        Assert.That(game.Holds(GeKeys.A), Is.False);
    }
}
