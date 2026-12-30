namespace GameEngine.Core;

/// <summary>
/// The most of each a single frame may ask for. Leave out what does not matter. Meant for tests:
/// counts repeat exactly from run to run, where times do not.
/// </summary>
public sealed record ScriptLimits
{
    public long? EntityScans { get; init; }
    public long? QueryRebuilds { get; init; }
    public long? ComponentLookups { get; init; }
    public long? EntitiesCreated { get; init; }
    public long? ComponentChanges { get; init; }
    public long? AssetDecodes { get; init; }
    public long? FileReads { get; init; }
    public long? CollisionPairs { get; init; }
    public long? AllocatedBytes { get; init; }

    /// <summary>
    /// Throws a <see cref="ScriptLimitException"/> naming every limit a frame went over and the
    /// code that did it.
    /// </summary>
    public void Check(ScriptReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Frames == 0)
            throw new ScriptLimitException("No frames were measured. Start the stats after the scene has loaded, then run some frames.");

        var broken = new List<string>();
        var peak = report.PeakCounts;
        Compare("entity scans", EntityScans, peak.EntityScans, counts => counts.EntityScans,
            ScriptOperation.TagSearch, ScriptOperation.EntityWalk);
        Compare("query rebuilds", QueryRebuilds, peak.QueryRebuilds, counts => counts.QueryRebuilds, ScriptOperation.QueryRebuild);
        Compare("component lookups", ComponentLookups, peak.ComponentLookups, counts => counts.ComponentLookups);
        Compare("entities created", EntitiesCreated, peak.EntitiesCreated, counts => counts.EntitiesCreated);
        Compare("component changes", ComponentChanges, peak.ComponentChanges, counts => counts.ComponentChanges);
        Compare("image decodes", AssetDecodes, peak.AssetDecodes, counts => counts.AssetDecodes, ScriptOperation.AssetDecode);
        Compare("file reads", FileReads, peak.FileReads, counts => counts.FileReads, ScriptOperation.FileRead);
        Compare("collision pairs", CollisionPairs, peak.CollisionPairs, counts => counts.CollisionPairs);
        Compare("allocated bytes", AllocatedBytes, peak.AllocatedBytes, counts => counts.AllocatedBytes);

        if (broken.Count > 0)
            throw new ScriptLimitException($"{report.Scene ?? "The game"} asked for too much in one frame.{Environment.NewLine}"
                + string.Join(Environment.NewLine, broken));

        void Compare(string name, long? limit, long most, Func<ScriptCounts, long> count, params ScriptOperation[] operations)
        {
            if (limit is not { } allowed || most <= allowed) return;
            var uses = report.Operations.Where(use => operations.Contains(use.Operation))
                .OrderByDescending(use => use.MostInOneFrame).Select(Describe).ToList();
            if (uses.Count == 0) uses = Scopes(scope => scope.Kind is not (ScriptScopeKind.EngineWork or ScriptScopeKind.EngineSystem));
            if (uses.Count == 0) uses = Scopes(_ => true);
            broken.Add($"- {name}: {ScriptReportText.Number(most)}, limit {ScriptReportText.Number(allowed)}. Most from: {string.Join("; ", uses.Take(3))}.");

            List<string> Scopes(Func<ScriptScope, bool> include) => [.. report.Scopes
                .Where(scope => include(scope) && count(scope.Counts) > 0)
                .OrderByDescending(scope => count(scope.Counts))
                .Select(scope => $"{ScriptReportText.Number(count(scope.Counts))} in {scope.Name}")];
        }
    }

    private static string Describe(ScriptOperationUse use)
    {
        string detail = use.Detail == null ? string.Empty : $" for '{use.Detail}'";
        string where = use.Method == null ? use.Scope : $"{use.Method}, line {use.Line}, in {use.Scope}";
        return $"{ScriptReportText.Number(use.MostInOneFrame)}{detail} in {where}";
    }
}

public class ScriptLimitException(string message) : Exception(message);
