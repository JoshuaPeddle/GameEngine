using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace GameEngine.Editor.PlayWorker;

public sealed record PlayPoint(
    [property: Description("Horizontal position in the scene's virtual pixels.")] double X,
    [property: Description("Vertical position in the scene's virtual pixels, down from the top.")] double Y);

public sealed record PlayDrag(PlayPoint From, PlayPoint To);

public sealed record PlayStep
{
    [Description("Ticks to simulate in this step. Defaults to 1, or 2 for a tap and 10 for a drag.")]
    public int? Ticks { get; init; }

    [Description("Keys held down for the whole step: A to Z, D0 to D9 or 0 to 9, Space, Enter, Escape, Shift, Ctrl, Tab, Backspace, Up, Down, Left, Right. A key also held in the next step is not released in between.")]
    public string[]? Hold { get; init; }

    [Description("Press the pointer here when the step starts and release it when the step ends.")]
    public PlayPoint? Tap { get; init; }

    /// <summary>The engine's name of a key: "1" can only mean D1.</summary>
    public static string KeyName(string name) => name is [>= '0' and <= '9'] ? "D" + name : name;

    [Description("Press at 'from', move in a straight line over the step, release at 'to'.")]
    public PlayDrag? Drag { get; init; }

    [Description("Take a screenshot when this step ends. Only the first 4 of a call are taken, and one of how it ends.")]
    public bool? Screenshot { get; init; }
}

public sealed record PlayView
{
    [Description("Entity tags to describe in full. Omit for every tag that has at most 3 entities.")]
    public string[]? Tags { get; init; }

    [Description("Most entities to describe in full. Defaults to 20, at most 200.")]
    public int? Limit { get; init; }

    [Description("Outline every bounding box in screenshots.")]
    public bool? ShowBoxes { get; init; }

    [Description("Longest side of a screenshot in pixels. Defaults to 640, at most 1600.")]
    public int? ImageSize { get; init; }
}

// Settable rather than init-only: source-generated deserialization drops the defaults of
// init-only properties a message leaves out.
public sealed record PlayRequest
{
    public const string Start = "start";
    public const string Advance = "advance";
    public const int MostScreenshots = 4;

    public required int Id { get; set; }
    public required string Operation { get; set; }
    public string? Scene { get; set; }
    public string? Level { get; set; }
    public int? Seed { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int TickRate { get; set; } = 60;
    public PlayStep[] Steps { get; set; } = [];
    public PlayView View { get; set; } = new();
    public bool FinalScreenshot { get; set; } = true;
}

public sealed record PlayImage(long Tick, int Width, int Height, byte[] Png);

public sealed record PlayResponse
{
    public required int Id { get; set; }

    // Set when the request itself could not be carried out. A scene that faults is a
    // successful request whose state says so.
    public string? Error { get; set; }

    public JsonObject? State { get; set; }
    public PlayImage[] Images { get; set; } = [];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PlayRequest))]
[JsonSerializable(typeof(PlayResponse))]
public sealed partial class PlayJson : JsonSerializerContext
{
    // Marks a protocol line on stdout. Anything else there is output from native code or from
    // a scene that opened the stream itself, and is treated as a log line.
    public const string LinePrefix = "@play ";
}
