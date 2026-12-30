using System.ComponentModel;
using SkiaSharp;

namespace GameEngine.Editor.Operations.Art;

public enum ShapeKind
{
    Rect,
    Ellipse,
    Polygon,
    Path,
    Text
}

public sealed record Shape
{
    public required ShapeKind Kind { get; init; }

    [Description("Left edge. For text, its horizontal centre.")]
    public float? X { get; init; }

    [Description("Top edge. For text, its baseline.")]
    public float? Y { get; init; }

    public float? Width { get; init; }

    public float? Height { get; init; }

    [Description("rect: how round the corners are.")]
    public float? Radius { get; init; }

    [Description("polygon: x and y of each corner in turn, like [0,0, 32,16, 0,32].")]
    public float[]? Points { get; init; }

    [Description("path: SVG path data, like 'M4 28 L16 4 L28 28 Z'.")]
    public string? Data { get; init; }

    public string? Text { get; init; }

    [Description("text: size in pixels.")]
    public float? Size { get; init; }

    [Description("Colour as #rrggbb, or #aarrggbb for a transparent one.")]
    public string? Fill { get; init; }

    [Description("Second colour, to fade to from top to bottom.")]
    public string? FillTo { get; init; }

    [Description("Outline colour.")]
    public string? Stroke { get; init; }

    public float? StrokeWidth { get; init; }

    [Description("Degrees to turn it around the middle of the image.")]
    public float? Rotate { get; init; }
}

public sealed record ShapeArt
{
    [Description("Width of one frame in pixels.")]
    public required int Width { get; init; }

    [Description("Height in pixels.")]
    public required int Height { get; init; }

    [Description("One list of shapes per animation frame, drawn in order on a transparent background.")]
    public required Shape[][] Frames { get; init; }

    private const int MaxSide = 2048;

    public (SKBitmap Image, int Frames) Draw()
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
                Draw(canvas, Frames[frame][index], $"shapes.frames[{frame}][{index}]");
                canvas.Restore();
            }
        }

        return (image, Frames.Length);
    }

    private void Draw(SKCanvas canvas, Shape shape, string where)
    {
        if (shape.Fill == null && shape.Stroke == null)
            throw new OperationException($"{where} needs a fill or a stroke, or it would be invisible.");

        using var outline = Outline(shape, where);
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

    private static SKPath Outline(Shape shape, string where)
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
