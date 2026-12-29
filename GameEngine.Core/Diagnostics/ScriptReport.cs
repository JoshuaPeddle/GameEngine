using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameEngine.Core;

public enum ScriptScopeKind
{
    /// <summary>A scene's Update.</summary>
    Scene,

    /// <summary>A system the game added.</summary>
    System,

    /// <summary>What the game bound to an action or a pointer event.</summary>
    Input,

    /// <summary>Work handed to <see cref="Engine.Post"/>.</summary>
    PostedWork,

    /// <summary>A stretch of game code that called Measure.</summary>
    Measured,

    /// <summary>A system that ships with the engine.</summary>
    EngineSystem,

    /// <summary>The engine adding and removing entities at the end of a frame.</summary>
    EngineWork
}

public enum ScriptOperation
{
    /// <summary>A search by tag that no cached result could answer.</summary>
    TagSearch,

    /// <summary>A walk over everything <see cref="EntityManager.GetEntities()"/> returns.</summary>
    EntityWalk,

    /// <summary>A component query whose cached list was out of date.</summary>
    QueryRebuild,

    /// <summary>An image decoded or resized.</summary>
    AssetDecode,

    /// <summary>A file opened through the asset source.</summary>
    FileRead
}

public enum ScriptCulpritKind
{
    Operation,
    GameCode,
    EngineSystem,
    GarbageCollection
}

/// <summary>
/// What game code asked of the engine. Exact and repeatable, unlike times. JSON leaves out a count
/// of zero.
/// </summary>
public sealed record ScriptCounts
{
    /// <summary>Tag searches the cache could not answer, plus walks over every entity.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long EntityScans { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long EntitiesVisited { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long QueryRebuilds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long ComponentLookups { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long EntitiesCreated { get; init; }

    /// <summary>Components added to, replaced on or removed from entities already in the world.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long ComponentChanges { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long AssetDecodes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long FileReads { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long CollisionPairs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long Contacts { get; init; }

    /// <summary>Close to repeatable, but .NET may allocate less once it has optimised a method.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long AllocatedBytes { get; init; }
}

/// <summary>One of the things slow frames spent their time on.</summary>
public sealed record ScriptCulprit
{
    public required ScriptCulpritKind Kind { get; init; }

    /// <summary>Where it ran, outermost first: <c>"BattleScene.Update > UpdateEnemies"</c>.</summary>
    public required string Scope { get; init; }

    /// <summary>The method that asked, when the engine was told.</summary>
    public string? Method { get; init; }
    public int? Line { get; init; }
    public ScriptOperation? Operation { get; init; }

    /// <summary>Seconds in an average slow frame.</summary>
    public required double Seconds { get; init; }

    /// <summary>The part of the slow frames' time this took, from 0 to 1.</summary>
    public required double Share { get; init; }
    public required string Message { get; init; }

    /// <summary>What to change. Absent when the counts do not prove what is wrong.</summary>
    public string? Fix { get; init; }
}

/// <summary>A system, a scene's Update, an input action or a measured method.</summary>
public sealed record ScriptScope
{
    public required string Name { get; init; }
    public required ScriptScopeKind Kind { get; init; }

    /// <summary>In a report, the most times it ran in any one frame.</summary>
    public required long Calls { get; init; }

    /// <summary>In a report, the average over every frame. In a frame, that frame's own time.</summary>
    public required double Seconds { get; init; }

    /// <summary>The part of <see cref="Seconds"/> not spent in a scope inside this one.</summary>
    public required double SelfSeconds { get; init; }
    public required double WorstSeconds { get; init; }

    /// <summary>What this scope asked for itself. In a report, the most of each in any one frame.</summary>
    public required ScriptCounts Counts { get; init; }
}

/// <summary>A costly operation and the line of game code that asked for it.</summary>
public sealed record ScriptOperationUse
{
    public required ScriptOperation Operation { get; init; }
    public required string Scope { get; init; }
    public string? Method { get; init; }
    public int? Line { get; init; }

    /// <summary>The tag, asset or file most recently asked for.</summary>
    public string? Detail { get; init; }
    public required long Count { get; init; }
    public required long MostInOneFrame { get; init; }
    public required long EntitiesVisited { get; init; }

    /// <summary>Times a tag was asked for that no entity had. Cheap, but often a misspelling.</summary>
    public required long Misses { get; init; }

    /// <summary>Total over every frame. A walk is not timed, because its body is the game's own code.</summary>
    public required double Seconds { get; init; }
}

public sealed record ScriptFrame
{
    /// <summary>Counted from 1 when the stats were started or reset.</summary>
    public required int Number { get; init; }
    public required double SimulatedSeconds { get; init; }

    /// <summary>Time in game logic, without compilation.</summary>
    public required double Seconds { get; init; }
    public required double GarbageCollectionSeconds { get; init; }
    public required double CompilationSeconds { get; init; }
    public required ScriptCounts Counts { get; init; }
    public required IReadOnlyList<ScriptCulprit> Culprits { get; init; }
    public required IReadOnlyList<ScriptScope> Scopes { get; init; }

    public string ToText() => ScriptReportText.Write(this);
}

/// <summary>
/// Where game logic spent its time, and why. Plain data: the shape is documented in
/// <c>docs/19-script-reports.md</c>, and <see cref="Version"/> changes if a field is ever removed
/// or given another meaning.
/// </summary>
public sealed record ScriptReport
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public string? Scene { get; init; }

    /// <summary>The scene was compiled without optimisation, so its times are far above a release's.</summary>
    public bool DebugBuild { get; init; }
    public required int Frames { get; init; }
    public required int SlowFrames { get; init; }
    public required double BudgetSeconds { get; init; }
    public required double AverageSeconds { get; init; }
    public required double WorstSeconds { get; init; }

    /// <summary>The most of each in any one frame.</summary>
    public required ScriptCounts PeakCounts { get; init; }

    /// <summary>What the slow frames spent their time on, largest first. Empty when none were slow.</summary>
    public required IReadOnlyList<ScriptCulprit> Culprits { get; init; }

    /// <summary>The slowest frames that went over the budget, slowest first.</summary>
    public required IReadOnlyList<ScriptFrame> WorstFrames { get; init; }
    public required IReadOnlyList<ScriptScope> Scopes { get; init; }
    public required IReadOnlyList<ScriptOperationUse> Operations { get; init; }

    public string ToText() => ScriptReportText.Write(this);

    public string ToJson(bool indented = false) => JsonSerializer.Serialize(this,
        indented ? ScriptReportJson.Indented.ScriptReport : ScriptReportJson.Compact.ScriptReport);

    public static ScriptReport FromJson(string json)
    {
        var report = JsonSerializer.Deserialize(json, ScriptReportJson.Default.ScriptReport)
            ?? throw new InvalidDataException("A script report must be a JSON object.");
        return report.Version == CurrentVersion ? report
            : throw new InvalidDataException($"This is a version {report.Version} script report, and this engine reads version {CurrentVersion}.");
    }
}

/// <summary>Generated serialisation for reports, for a host that writes them as part of something larger.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ScriptReport))]
[JsonSerializable(typeof(ScriptFrame))]
public partial class ScriptReportJson : JsonSerializerContext
{
    private static ScriptReportJson? compact;
    private static ScriptReportJson? indented;

    internal static ScriptReportJson Compact => compact ??= Readable(indent: false);
    internal static ScriptReportJson Indented => indented ??= Readable(indent: true);

    // The default encoder writes every quote in a message as \u0027.
    private static ScriptReportJson Readable(bool indent) => new(new JsonSerializerOptions(Default.GeneratedSerializerOptions!)
    {
        WriteIndented = indent,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });
}
