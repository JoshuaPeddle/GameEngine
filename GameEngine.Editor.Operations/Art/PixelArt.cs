using System.ComponentModel;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations.Catalog;
using SkiaSharp;

namespace GameEngine.Editor.Operations.Art;

public sealed record PixelArt : ITidied
{
    [Also("colors", "colours", "legend")]
    [Description("Colour of each character used in the frames, like { \"#\": \"#1d2b53\", \"o\": \"#ffa300\" }. A dot or a space is transparent.")]
    public required Dictionary<string, string> Palette { get; init; }

    [Also("rows", "grid", "pixels", "data")]
    [Description("One list of rows per animation frame, one character per pixel. Every row and frame is the same size. Example: [[\".##.\",\"#oo#\",\".##.\"]].")]
    public required string[][] Frames { get; init; }

    [Description("How many image pixels each drawn pixel becomes, 1 to 32. Defaults to 4.")]
    public int? Scale { get; init; }

    private const int MaxSide = 128;

    public static void Tidy(JsonObject given)
    {
        static JsonArray Rows(string picture) => new([.. picture.Trim('\n').Split('\n').Select(row => JsonValue.Create(row.TrimEnd('\r')))]);

        if (given["frames"] is JsonValue one && one.TryGetValue<string>(out var picture))
            given["frames"] = new JsonArray(Rows(picture));
        else if (given["frames"] is JsonArray { Count: > 0 } frames && frames.All(frame => frame is JsonValue value && value.TryGetValue<string>(out _)))
        {
            // Either the rows of one frame, or whole frames with line breaks in them.
            var texts = frames.Select(frame => frame!.GetValue<string>()).ToArray();
            given["frames"] = texts.Any(text => text.Contains('\n'))
                ? new JsonArray([.. texts.Select(Rows)])
                : new JsonArray(new JsonArray([.. texts.Select(text => JsonValue.Create(text))]));
        }
    }
    private const int MaxStrip = 8192;

    public (SKBitmap Image, int Frames) Draw()
    {
        var scale = Scale ?? 4;
        if (scale is < 1 or > 32)
            throw new OperationException($"pixels.scale must be from 1 to 32, but was {scale}.");
        if (Frames.Length is 0 or > 64 || Frames[0].Length == 0)
            throw new OperationException("pixels.frames needs 1 to 64 frames with at least one row each.");

        var (width, height) = (Frames[0][0].Length, Frames[0].Length);
        if (width is 0 or > MaxSide || height > MaxSide)
            throw new OperationException($"A frame can be at most {MaxSide} by {MaxSide} characters, but the first is {width} by {height}.");

        if ((long)width * scale * Frames.Length > MaxStrip || height * scale > MaxStrip)
            throw new OperationException(
                $"The frames side by side would be {(long)width * scale * Frames.Length}x{height * scale} pixels, and at most {MaxStrip} fit on a side. Use a smaller scale or fewer frames.");

        var colors = Palette.ToDictionary(entry => Key(entry.Key), entry => Colors.Parse(entry.Value, $"pixels.palette[\"{entry.Key}\"]"));
        using var image = new SKBitmap(new SKImageInfo(width * Frames.Length, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        image.Erase(SKColors.Transparent);

        for (var frame = 0; frame < Frames.Length; frame++)
        {
            if (Frames[frame].Length != height)
                throw new OperationException($"pixels.frames[{frame}] has {Frames[frame].Length} rows, but the first frame has {height}.");

            for (var y = 0; y < height; y++)
            {
                var row = Frames[frame][y];
                if (row.Length != width)
                    throw new OperationException($"pixels.frames[{frame}][{y}] is {row.Length} characters long, but the first row is {width}.");

                for (var x = 0; x < width; x++)
                {
                    if (row[x] is '.' or ' ')
                        continue;
                    if (!colors.TryGetValue(row[x], out var color))
                        throw new OperationException($"pixels.frames[{frame}][{y}] uses '{row[x]}', which is not in the palette. It has: {string.Join(" ", colors.Keys)}.");

                    image.SetPixel(frame * width + x, y, color);
                }
            }
        }

        return (image.Resize(image.Info.WithSize(image.Width * scale, image.Height * scale), SKSamplingOptions.Default), Frames.Length);
    }

    private static char Key(string key) => key.Length == 1 && key is not "." and not " "
        ? key[0]
        : throw new OperationException($"pixels.palette key '{key}' is not allowed: use one character that is not a dot or a space.");
}

internal static class Colors
{
    public static SKColor Parse(string text, string where) => SKColor.TryParse(text, out var color)
        ? color
        : throw new OperationException($"{where} is '{text}', which is not a colour. Use #rrggbb, or #aarrggbb for a transparent one.");
}
