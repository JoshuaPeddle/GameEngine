using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameEngine.Editor.Graph.Worker;

// A variable to read after every step: which stage of the game it is in.
public sealed record PlayWatch(string Holder, string Member);

public sealed record PlayPointer(string Type, double X, double Y);

// Settable, because generated deserialization drops the defaults of init-only properties.
public sealed record PlayRequest
{
    public const string Start = "start";
    public const string Advance = "advance";
    public const string Describe = "describe";

    public required int Id { get; set; }
    public required string Operation { get; set; }
    public string? Scene { get; set; }
    public PlayWatch[] Watch { get; set; } = [];
    // One entry for each tick to run, in seconds.
    public double[] Ticks { get; set; } = [];
    public string[] KeysDown { get; set; } = [];
    public string[] KeysUp { get; set; } = [];
    public bool ReleaseAllKeys { get; set; }
    public PlayPointer[] Pointer { get; set; } = [];
    public int Width { get; set; }
    public int Height { get; set; }
    // A file both processes map: the counters first, then the picture. Null when neither is wanted.
    public string? Shared { get; set; }
    public bool Picture { get; set; }
    // Play even where the game would be given the player's own folders.
    public bool AllowRealSaves { get; set; }
    // Also answer with a fingerprint of the whole game after each tick.
    public bool Digest { get; set; }
}

public sealed record PlayResponse
{
    public required int Id { get; set; }
    // Set when the request could not be carried out. A game that fails is an answer with a Fault.
    public string? Error { get; set; }
    // Set when nothing of the game was run, because its files could not be kept apart.
    public bool WouldUseRealFiles { get; set; }
    public string? Fault { get; set; }
    public string? Scene { get; set; }
    public long?[] Watched { get; set; } = [];
    public string[] Digests { get; set; } = [];
    public string? Description { get; set; }
    public string[] Log { get; set; } = [];
    // The keys the scene uses just now. Null when the game's engine is too old to say.
    public string[]? MappedKeys { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PlayRequest))]
[JsonSerializable(typeof(PlayResponse))]
public sealed partial class PlayJson : JsonSerializerContext
{
    // Marks an answer on stdout; anything else there was printed by the game.
    public const string LinePrefix = "@play ";
}

// Where things are in the shared file.
public static class SharedLayout
{
    // Static class the traced build carries, with the counters in its field `Counts`.
    public const string Probe = "GameEngineLogicProbe";
    public const int Header = 16;

    public static long Size(int counters, int width, int height) => Header + 4L * counters + 4L * width * height;
    public static long Picture(int counters) => Header + 4L * counters;
}
