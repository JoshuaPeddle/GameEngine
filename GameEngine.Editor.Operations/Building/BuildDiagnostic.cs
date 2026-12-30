using System.Text.RegularExpressions;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Building;

public sealed partial record BuildDiagnostic(
    string Severity, string Code, string Message, string? File = null, int? Line = null, int? Column = null)
{
    public bool IsError => Severity == "error";

    // MSBuild's canonical format: where : error CODE: message [project].
    public static IReadOnlyList<BuildDiagnostic> Parse(IEnumerable<string> output, ConfinedFolder files) =>
        [.. output.Select(line => Parse(line, files)).OfType<BuildDiagnostic>().Distinct().OrderByDescending(d => d.IsError)];

    private static BuildDiagnostic? Parse(string line, ConfinedFolder files)
    {
        var match = Canonical().Match(line);
        if (!match.Success)
            return null;

        return new BuildDiagnostic(
            match.Groups["severity"].Value,
            match.Groups["code"].Success ? match.Groups["code"].Value : "BUILD",
            match.Groups["message"].Value.Trim(),
            Locate(match.Groups["origin"].Value.Trim(), files),
            Number(match.Groups["line"]),
            Number(match.Groups["column"]));
    }

    private static int? Number(Group group) => group.Success ? int.Parse(group.Value) : null;

    private static string? Locate(string origin, ConfinedFolder files)
    {
        if (!Path.IsPathRooted(origin))
            return null;

        return files.Contains(origin) ? files.Relative(origin) : Path.GetFileName(origin);
    }

    [GeneratedRegex(@"^\s*(?<origin>[^:(]*(:[\\/][^:(]*)?)(\((?<line>\d+)(,(?<column>\d+))?[^)]*\))?\s*:\s*(?<severity>error|warning)\s*(?<code>[A-Za-z]+\d+)?\s*:\s*(?<message>.*?)(\s*\[[^\]]*proj[^\]]*\])?$")]
    private static partial Regex Canonical();
}
