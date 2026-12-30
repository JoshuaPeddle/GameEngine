using System.Text.RegularExpressions;
using Microsoft.Build.Framework;

namespace GameEngine.Analyzers;

/// <summary>
/// Picks the soft rules this build can show as warnings without any of them failing it. A build
/// started with -warnaserror cannot, and a project that sets a rule's severity decides for itself.
/// </summary>
public sealed class SoftRules : ITask
{
    public IBuildEngine? BuildEngine { get; set; }
    public ITaskHost? HostObject { get; set; }

    public ITaskItem[] ConfigFiles { get; set; } = [];
    public string? WarningsAsErrors { get; set; }

    /// <summary>
    /// Whether the build was started with -warnaserror. MSBuild answers this wrongly in a project
    /// that lists any warnings of its own as errors, as the SDK does, so StrictBuild.proj asks it.
    /// </summary>
    [Output]
    public bool Strict { get; set; }

    [Output]
    public string[] Shown { get; private set; } = [];

    public bool Execute()
    {
        Strict |= BuildEngine is IBuildEngine8 engine && engine.ShouldTreatWarningAsError("GAME000");
#pragma warning disable RS1035 // This is a step of the build, not an analyzer.
        string settings = string.Concat(ConfigFiles.Select(file => file.GetMetadata("FullPath")).Where(File.Exists).Select(File.ReadAllText));
#pragma warning restore RS1035
        Shown = [.. Rules.Soft.Where(id => !Strict && !IsNamed(WarningsAsErrors, id)
            && !Regex.IsMatch(settings, $@"^\s*dotnet_diagnostic\.{id}\.severity\s*=", RegexOptions.IgnoreCase | RegexOptions.Multiline))];
        return true;
    }

    private static bool IsNamed(string? list, string id) => list?.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0;
}
