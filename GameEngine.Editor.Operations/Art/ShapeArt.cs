using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations.Catalog;
using SkiaSharp;

namespace GameEngine.Editor.Operations.Art;

public enum ShapeKind
{
    [Also("rectangle", "square", "roundrect", "roundedRect")]
    Rect,
    Circle,
    [Also("oval")]
    Ellipse,
    Line,
    [Also("poly", "triangle")]
    Polygon,
    Path,
    Text
}

public sealed record Shape : ITidied
{
    [Description("rect and ellipse take x, y, width and height; circle takes cx, cy and r; line takes two points and a stroke; polygon, path and text say below what they take.")]
    [Also("type", "shape")]
    public required ShapeKind Kind { get; init; }

    [Description("Left edge. For a circle or text, its centre.")]
    public float? X { get; init; }

    [Description("Top edge. For a circle, its centre. For text, its baseline.")]
    public float? Y { get; init; }

    public float? Width { get; init; }

    public float? Height { get; init; }

    [Description("circle: its middle, across.")]
    public float? Cx { get; init; }

    [Description("circle: its middle, down.")]
    public float? Cy { get; init; }

    [Description("circle: its radius.")]
    public float? R { get; init; }

    [Description("rect: how round the corners are.")]
    public float? Radius { get; init; }

    [Description("polygon: x and y of each corner in turn, like [0,0, 32,16, 0,32]. line: x and y of both ends.")]
    public float[]? Points { get; init; }

    [Also("d", "path")]
    [Description("path: SVG path data, like 'M4 28 L16 4 L28 28 Z'.")]
    public string? Data { get; init; }

    public string? Text { get; init; }

    [Also("fontSize")]
    [Description("text: size in pixels.")]
    public float? Size { get; init; }

    [Also("color", "colour", "fillColor")]
    [Description("Colour as #rrggbb, or #aarrggbb for a transparent one.")]
    public string? Fill { get; init; }

    [Description("Second colour, to fade to from top to bottom.")]
    public string? FillTo { get; init; }

    [Also("strokeColor", "outline")]
    [Description("Outline colour.")]
    public string? Stroke { get; init; }

    [Also("lineWidth")]
    public float? StrokeWidth { get; init; }

    [Also("rotation", "angle")]
    [Description("Degrees to turn it around the middle of the image.")]
    public float? Rotate { get; init; }

    /// <summary>Takes the words of SVG, which say the same with other numbers.</summary>
    public static void Tidy(JsonObject given)
    {
        // SVG's word for no colour. A shape without either is reported as invisible.
        foreach (var colour in new[] { "fill", "fillTo", "stroke" })
        {
            if (given.Word(colour) is "none" or "transparent")
                given.Remove(colour);
        }

        var kind = given.Word("kind");
        if (kind is "ellipse" or "oval" && given.Number("rx") is { } rx)
            Oval(given, given.Number("cx") ?? rx, given.Number("cy") ?? rx, rx, given.Number("ry") ?? rx);
        else if (kind is not ("polygon" or "path" or "text") && given.Number("rx") is { } corner)
        {
            given.Default("radius", corner);
            given.Drop("rx", "ry");
        }

        if (kind == "line" && (given.Number("x1"), given.Number("y1"), given.Number("x2"), given.Number("y2")) is ({ } x1, { } y1, { } x2, { } y2))
        {
            given["kind"] = "path";
            given["data"] = string.Create(CultureInfo.InvariantCulture, $"M{x1} {y1} L{x2} {y2}");
            given.Default("stroke", given["fill"]?.DeepClone());
            given.Drop("x1", "y1", "x2", "y2", "fill");
        }

        if (kind == "line" && given["points"] is JsonArray { Count: 4 } ends && Enumerable.Range(0, 4).All(index => ends[index] is JsonValue))
        {
            given["kind"] = "path";
            given["data"] = $"M{ends[0]} {ends[1]} L{ends[2]} {ends[3]}";
            given.Default("stroke", given["fill"]?.DeepClone());
            given.Drop("points", "fill");
        }

        if (given["points"] is JsonValue text && text.TryGetValue<string>(out var written))
            given["points"] = new JsonArray([.. written.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(number => JsonValue.Create(number))]);
        else if (given["points"] is JsonArray { Count: > 0 } points && points[0] is JsonArray or JsonObject)
            given["points"] = new JsonArray([.. ((JsonArray)given["points"]!).SelectMany(point =>
                point is JsonArray pair ? pair.Select(number => number?.DeepClone()) : [point?["x"]?.DeepClone(), point?["y"]?.DeepClone()])]);
    }

    private static void Oval(JsonObject given, double x, double y, double across, double down)
    {
        given.Drop("cx", "cy", "r", "radius", "rx", "ry");
        given["kind"] = "ellipse";
        given["x"] = x - across;
        given["y"] = y - down;
        given["width"] = across * 2;
        given["height"] = down * 2;
    }
}

public sealed record ShapeArt : ITidied
{
    [Description("Width of one frame in pixels.")]
    public required int Width { get; init; }

    [Description("Height in pixels. Defaults to the width.")]
    public required int Height { get; init; }

    [Also("shapes", "layers", "items", "elements")]
    [Description("One list of shapes per animation frame, drawn in order on a transparent background.")]
    public required Shape[][] Frames { get; init; }

    private const int MaxSide = 2048;

    public static void Tidy(JsonObject given)
    {
        var (wide, high) = given["size"] is JsonArray { Count: 2 } sides ? (sides[0], sides[1]) : (given["size"], given["size"]);
        if (given["size"] is { } size)
        {
            foreach (var (name, side) in new[] { ("width", wide), ("height", high) })
            {
                if (given[name] is { } other && other.ToJsonString() != side?.ToJsonString())
                    throw new OperationException($"The drawing's size is {size.ToJsonString()} and its {name} is {other.ToJsonString()}, which contradict each other. Give one of them.");
                given.Default(name, side?.DeepClone());
            }

            given.Drop("size");
        }

        given.Default("height", given["width"]?.DeepClone());
        given.Default("width", given["height"]?.DeepClone());

        // One frame, given without the list around it.
        if (given["frames"] is JsonArray { Count: > 0 } frames && frames[0] is JsonObject)
        {
            given.Remove("frames");
            given["frames"] = new JsonArray(frames);
        }
    }

    /// <param name="notes">What was not said and had to be decided.</param>
    public (SKBitmap Image, int Frames) Draw(List<string> notes)
    {
        if (Width is < 1 or > MaxSide || Height is < 1 or > MaxSide || Frames.Length is < 1 or > 64 || (long)Width * Frames.Length > 8192)
            throw new OperationException($"shapes needs 1 to 64 frames of at most {MaxSide} by {MaxSide} pixels, and at most 8192 pixels across all frames.");

        var image = new SKBitmap(new SKImageInfo(Width * Frames.Length, Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(image);
        canvas.Clear(SKColors.Transparent);

        for (var frame = 0; frame < Frames.Length; frame++)
        {
            for (var index = 0; index < Frames[frame].Length; index++)
            {
                canvas.Save();
                canvas.Translate(frame * Width, 0);
                canvas.ClipRect(new SKRect(0, 0, Width, Height));
                Draw(canvas, Frames[frame][index], $"shapes.frames[{frame}][{index}]", notes);
                canvas.Restore();
            }
        }

        return (image, Frames.Length);
    }

    private void Draw(SKCanvas canvas, Shape shape, string where, List<string> notes)
    {
        if (shape.Fill == null && shape.Stroke == null)
            throw new OperationException($"{where} needs a fill or a stroke, or it would be invisible.");

        using var outline = Outline(shape, where, notes);
        canvas.RotateDegrees(shape.Rotate ?? 0, Width / 2f, Height / 2f);

        if (shape.Fill is { } fill)
        {
            using var paint = new SKPaint { IsAntialias = true, Color = Colors.Parse(fill, where + ".fill") };
            if (shape.FillTo is { } to)
            {
                var bounds = outline.Bounds;
                paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, bounds.Top), new SKPoint(0, bounds.Bottom),
                    [paint.Color, Colors.Parse(to, where + ".fillTo")], SKShaderTileMode.Clamp);
            }

            canvas.DrawPath(outline, paint);
        }

        if (shape.Stroke is { } stroke)
        {
            using var paint = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round,
                StrokeWidth = shape.StrokeWidth ?? 2, Color = Colors.Parse(stroke, where + ".stroke")
            };
            canvas.DrawPath(outline, paint);
        }
    }

    // The same thing may be said twice, but not in two ways.
    private static float? One(string where, params (string Name, float? Value)[] ways)
    {
        var said = ways.Where(way => way.Value != null).ToArray();
        foreach (var other in said.Skip(1))
        {
            if (Math.Abs(other.Value!.Value - said[0].Value!.Value) > 0.001f)
                throw new OperationException(string.Create(CultureInfo.InvariantCulture,
                    $"{where} has {said[0].Name} {said[0].Value} and {other.Name} {other.Value}, which contradict each other. Give one of them."));
        }

        return said.Length > 0 ? said[0].Value : null;
    }

    private SKPath Outline(Shape shape, string where, List<string> notes)
    {
        float Need(float? value, string name) =>
            value ?? throw new OperationException($"{where} is a {shape.Kind.ToString().ToLowerInvariant()} and needs '{name}'.");

        SKRect Box()
        {
            var (x, y) = (Need(shape.X, "x"), Need(shape.Y, "y"));
            return new SKRect(x, y, x + Need(shape.Width, "width"), y + Need(shape.Height, "height"));
        }

        using var builder = new SKPathBuilder();
        switch (shape.Kind)
        {
            case ShapeKind.Rect:
                builder.AddRoundRect(new SKRoundRect(Box(), shape.Radius ?? 0));
                return builder.Detach();

            case ShapeKind.Circle:
                var radius = One(where, ("r", shape.R), ("radius", shape.Radius), ("width / 2", shape.Width / 2), ("height / 2", shape.Height / 2))
                    ?? throw new OperationException($"{where} is a circle and needs 'r'.");
                var (across, down) = (One(where, ("cx", shape.Cx), ("x", shape.X)), One(where, ("cy", shape.Cy), ("y", shape.Y)));
                if (across == null || down == null)
                    notes.Add($"{where} is a circle without {(across != null ? "cy" : down != null ? "cx" : "cx and cy")}, so it was put in the middle of the picture.");
                builder.AddCircle(across ?? Width / 2f, down ?? Height / 2f, radius);
                return builder.Detach();

            case ShapeKind.Line:
                throw new OperationException($"{where} is a line and needs 'points': x and y of both ends.");

            case ShapeKind.Ellipse:
                builder.AddOval(Box());
                return builder.Detach();

            case ShapeKind.Polygon:
                if (shape.Points is not { Length: >= 6 } points || points.Length % 2 != 0)
                    throw new OperationException($"{where} is a polygon and needs 'points': x and y for at least 3 corners.");
                builder.AddPoly([.. points.Chunk(2).Select(corner => new SKPoint(corner[0], corner[1]))], close: true);
                return builder.Detach();

            case ShapeKind.Path:
                return SKPath.ParseSvgPathData(shape.Data ?? throw new OperationException($"{where} is a path and needs 'data'."))
                    ?? throw new OperationException($"{where}.data is not valid SVG path data.");

            default:
                using (var font = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), shape.Size ?? 24))
                {
                    var text = shape.Text ?? throw new OperationException($"{where} is text and needs 'text'.");
                    return font.GetTextPath(text, new SKPoint(Need(shape.X, "x") - font.MeasureText(text) / 2, Need(shape.Y, "y")));
                }
        }
    }
}
