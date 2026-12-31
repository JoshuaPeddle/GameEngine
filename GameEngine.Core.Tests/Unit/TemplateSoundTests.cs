using System.Text.RegularExpressions;

namespace GameEngine.Core.Tests.Unit;

// New games carry the phone and browser sound backends as source, because those cannot be packed
// on every machine that makes a game. This keeps the copies from falling behind the originals.
public partial class TemplateSoundTests
{
    [TestCase("GameEngine.Audio.Android/AndroidAudioBackend.cs", "Android/AndroidAudioBackend.cs")]
    [TestCase("GameEngine.Audio.Android/AndroidAudioFocus.cs", "Android/AndroidAudioFocus.cs")]
    [TestCase("GameEngine.Audio.Apple/AppleAudioBackend.cs", "iOS/AppleAudioBackend.cs")]
    [TestCase("GameEngine.Runner.Avalonia/GameEngine.Runner.Avalonia.Browser/WebAudioBackend.cs", "Browser/WebAudioBackend.cs")]
    [TestCase("GameEngine.Runner.Avalonia/GameEngine.Runner.Avalonia.Browser/wwwroot/audioInterop.js", "Browser/wwwroot/audioInterop.js")]
    [TestCase("GameEngine.Runner.Avalonia/GameEngine.Runner.Avalonia.Browser/BrowserSaves.cs", "Browser/BrowserSaves.cs")]
    public void TheTemplatesCopyIsTheSame(string original, string copy)
    {
        var root = Root();

        Assert.That(Read(Path.Combine(root, "templates/game/src/GameTemplate." + copy)), Is.EqualTo(Read(Path.Combine(root, original))),
            $"Copy {original} over it, keeping its namespace and 'internal'.");
    }

    private static string Read(string file) =>
        Different().Replace(File.ReadAllText(file).TrimStart('\uFEFF').Replace("\r\n", "\n"), string.Empty).Trim();

    private static string Root()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "GameEngine.sln")))
            folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) ?? throw new DirectoryNotFoundException("GameEngine.sln");
        return folder;
    }

    [GeneratedRegex(@"^namespace .*$|\b(public|internal) (?=sealed|static|class|interface|partial|enum)", RegexOptions.Multiline)]
    private static partial Regex Different();
}
