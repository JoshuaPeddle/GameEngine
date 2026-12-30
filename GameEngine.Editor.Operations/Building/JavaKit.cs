using System.Text.RegularExpressions;

namespace GameEngine.Editor.Operations.Building;

// The JDK an Android build can use. Most machines that have one never set JAVA_HOME, and the
// newest one installed is often too new for the Android tools.
public static partial class JavaKit
{
    private const int Oldest = 17;
    private const int Newest = 21;

    public static (string Folder, int Version)? Find() => Candidates()
        .Select(folder => (Folder: folder, Version: VersionOf(folder)))
        .Where(kit => kit.Version is >= Oldest and <= Newest)
        .Select(kit => ((string, int)?)(kit.Folder, kit.Version!.Value))
        .FirstOrDefault();

    private static IEnumerable<string> Candidates()
    {
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } chosen)
            yield return chosen;

        foreach (var parent in new[] { "/Library/Java/JavaVirtualMachines", "/opt/homebrew/opt", "/usr/local/opt", "/usr/lib/jvm", @"C:\Program Files\Microsoft", @"C:\Program Files\Eclipse Adoptium" })
        {
            if (!Directory.Exists(parent))
                continue;

            foreach (var folder in Directory.EnumerateDirectories(parent)
                         .Where(folder => JdkName().IsMatch(Path.GetFileName(folder))).OrderDescending(StringComparer.Ordinal))
            {
                yield return folder;
                yield return Path.Combine(folder, "Contents", "Home");
                yield return Path.Combine(folder, "libexec", "openjdk.jdk", "Contents", "Home");
            }
        }

        yield return "/Applications/Android Studio.app/Contents/jbr/Contents/Home";
    }

    private static int? VersionOf(string folder)
    {
        var release = Path.Combine(folder, "release");
        if (!File.Exists(release) || !File.Exists(Path.Combine(folder, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac")))
            return null;

        return JavaVersion().Match(File.ReadAllText(release)) is { Success: true } match ? int.Parse(match.Groups[1].Value) : null;
    }

    [GeneratedRegex("(jdk|java|temurin|zulu)", RegexOptions.IgnoreCase)]
    private static partial Regex JdkName();

    [GeneratedRegex("JAVA_VERSION=\"(\\d+)")]
    private static partial Regex JavaVersion();
}
