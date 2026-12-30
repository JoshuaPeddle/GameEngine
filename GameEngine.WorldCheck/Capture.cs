using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using SkiaSharp;

namespace GameEngine.WorldCheck;

public sealed class CaptureRequest
{
    public string Id { get; init; } = "";
    public string Kind { get; init; } = "top";
    public double[]? Center { get; init; }
    public double? SizeM { get; init; }
    public object[]? Position { get; init; }
    public double? Heading { get; init; }
    public double? Pitch { get; init; }
    public double? Roll { get; init; }
    public double? Hfov { get; init; }
    public object Pixels { get; init; } = 1024;
    public string? LocalTime { get; init; }
    public int[]? Hide { get; init; }
    public string? Stratum { get; init; }
    public double? Weight { get; init; }

    public (int Width, int Height) Size() => Pixels switch
    {
        int n => (n, n),
        int[] p => (p[0], p[1]),
        System.Text.Json.JsonElement { ValueKind: JsonValueKind.Array } e => (e[0].GetInt32(), e[1].GetInt32()),
        System.Text.Json.JsonElement e => (e.GetInt32(), e.GetInt32()),
        _ => throw new InvalidDataException($"Request {Id}: pixels must be a number or a pair.")
    };

    public static CaptureRequest Top(string id, P2 centre, double size, int pixels, int[]? hide = null) =>
        new() { Id = id, Center = [Math.Round(centre.X, 2), Math.Round(centre.Y, 2)], SizeM = size, Pixels = pixels, Hide = hide };

    public static CaptureRequest View(string id, P2 at, double aboveGround, double heading, double hfov, int width, int height, double pitch = 0, double roll = 0) => new()
    {
        Id = id, Kind = "view", Position = [Math.Round(at.X, 2), Math.Round(at.Y, 2), FormattableString.Invariant($"ground+{aboveGround:0.##}")], Heading = heading, Pitch = pitch, Roll = roll, Hfov = hfov,
        Pixels = new[] { width, height }
    };
}

public sealed class RequestFile
{
    public string Format { get; init; } = "world-check-requests";
    public int Version { get; init; } = 1;
    public CaptureRequest[] Requests { get; init; } = [];

    public void Save(string path) => File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(this, Json.Options));
    public static RequestFile Load(string path) => JsonSerializer.Deserialize<RequestFile>(File.ReadAllBytes(path), Json.Options) ?? new();
}

// Heights are kept in centimetres and object ids through a table, because a full run holds hundreds of these.
public sealed class CaptureFrame
{
    private readonly ushort[]? _heights, _objects;
    private readonly uint[] _ids = [];
    private readonly double _lowest;

    public CaptureFrame(byte[] classes, float[]? heights = null, uint[]? objects = null)
    {
        Class = classes;
        if (heights is not null)
        {
            _lowest = heights.Where(float.IsFinite).DefaultIfEmpty(0).Min();
            _heights = [.. heights.Select(h => float.IsFinite(h) ? (ushort)Math.Clamp(Math.Round((h - _lowest) * 100) + 1, 1, ushort.MaxValue) : (ushort)0)];
        }
        if (objects is null) return;
        _ids = [.. objects.Distinct().Take(ushort.MaxValue)];
        var table = _ids.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => (ushort)p.i);
        _objects = [.. objects.Select(o => table.GetValueOrDefault(o))];
    }

    public required string Id { get; init; }
    public required P2 Centre { get; init; }
    public required double Size { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public byte[] Class { get; }
    public string? ColourPath { get; init; }
    public double Weight { get; init; } = 1;
    public string Stratum { get; init; } = "";
    public bool TreesHidden { get; init; }
    public bool HasHeights => _heights is not null;
    public bool HasObjects => _objects is not null;
    public uint ObjectAt(int pixel) => _objects is null ? 0 : _ids[_objects[pixel]];
    public double HeightAt(int pixel) => _heights is null || _heights[pixel] == 0 ? double.NaN : _lowest + (_heights[pixel] - 1) / 100.0;

    public double Step => Size / Width;
    public Box Bounds => Box.Around(Centre, Size / 2);

    public int Pixel(P2 p)
    {
        int c = (int)Math.Floor((p.X - Centre.X + Size / 2) / Step), r = (int)Math.Floor((Centre.Y + Size / 2 - p.Y) / Step);
        return c < 0 || r < 0 || c >= Width || r >= Height ? -1 : r * Width + c;
    }

    public P2 At(int pixel) => new(Centre.X - Size / 2 + (pixel % Width + 0.5) * Step, Centre.Y + Size / 2 - (pixel / Width + 0.5) * Step);
    public byte ClassAt(P2 p) => Pixel(p) is >= 0 and var i ? Class[i] : Classes.None;
    public double HeightAt(P2 p) => Pixel(p) is >= 0 and var i ? HeightAt(i) : double.NaN;

    public static CaptureFrame? Load(string folder, CaptureRequest request, List<string> notes)
    {
        string At(string suffix) => Path.Combine(folder, request.Id + suffix);
        if (!File.Exists(At(".class.png")))
        {
            notes.Add($"Capture {request.Id}: {(File.Exists(At(".json")) ? Error(At(".json")) : "nothing was written")}");
            return null;
        }
        using var bitmap = Picture(At(".class.png"), request, notes);
        if (bitmap is null) return null;
        int w = bitmap.Width, h = bitmap.Height;
        var cls = new byte[w * h];
        if (bitmap.ColorType == SKColorType.Gray8) for (int r = 0; r < h; r++) Marshal.Copy(bitmap.GetPixels() + r * bitmap.RowBytes, cls, r * w, w);
        else { var pixels = bitmap.Pixels; for (int i = 0; i < cls.Length; i++) cls[i] = pixels[i].Red; }
        if (cls.Any(c => c >= Classes.Names.Length)) { notes.Add($"Capture {request.Id}: class numbers above {Classes.Names.Length - 1}; the picture is not a class picture."); return null; }
        return new CaptureFrame(cls, Numbers<float>(At(".height.f32"), w * h, notes), Numbers<uint>(At(".object.u32"), w * h, notes))
        {
            Id = request.Id, Centre = request.Center is { } c0 ? new P2(c0[0], c0[1]) : default, Size = request.SizeM ?? 0, Width = w, Height = h,
            ColourPath = File.Exists(At(".color.png")) ? At(".color.png") : null, Weight = request.Weight ?? 1, Stratum = request.Stratum ?? "", TreesHidden = request.Hide?.Contains(Classes.Tree) == true
        };
    }

    // The size is checked before anything is unpacked, so a wrong or hostile file costs nothing.
    private static SKBitmap? Picture(string path, CaptureRequest request, List<string> notes)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null) { notes.Add($"Capture {request.Id}: the class picture cannot be read."); return null; }
        var (w, h) = request.Size();
        if (codec.Info.Width != w || codec.Info.Height != h) { notes.Add($"Capture {request.Id}: the class picture is {codec.Info.Width} x {codec.Info.Height}, {w} x {h} was asked for."); return null; }
        var bitmap = new SKBitmap(codec.Info);
        if (codec.GetPixels(codec.Info, bitmap.GetPixels()) == SKCodecResult.Success) return bitmap;
        bitmap.Dispose();
        notes.Add($"Capture {request.Id}: the class picture is cut short or damaged.");
        return null;
    }

    private static string Error(string path)
    {
        using var d = JsonDocument.Parse(File.ReadAllBytes(path));
        return d.RootElement.TryGetProperty("error", out var e) ? e.ToString() : "no class picture was written";
    }

    internal static T[]? Numbers<T>(string path, int count, List<string> notes) where T : unmanaged
    {
        byte[] bytes;
        if (File.Exists(path)) bytes = File.ReadAllBytes(path);
        else if (File.Exists(path + ".gz"))
        {
            using var zip = new GZipStream(File.OpenRead(path + ".gz"), CompressionMode.Decompress);
            var room = new byte[count * Marshal.SizeOf<T>() + 1];
            int read = zip.ReadAtLeast(room, room.Length, false);
            bytes = room[..read];
        }
        else return null;
        if (bytes.Length == count * Marshal.SizeOf<T>()) return MemoryMarshal.Cast<byte, T>(bytes).ToArray();
        notes.Add($"{Path.GetFileName(path)} holds {bytes.Length} bytes, {count * Marshal.SizeOf<T>()} expected; ignored.");
        return null;
    }

    public void Save(string folder)
    {
        SaveClasses(Path.Combine(folder, Id + ".class.png"), Class, Width, Height);
        var heights = Enumerable.Range(0, Class.Length).Select(i => (float)HeightAt(i)).ToArray();
        var objects = Enumerable.Range(0, Class.Length).Select(ObjectAt).ToArray();
        File.WriteAllBytes(Path.Combine(folder, Id + ".height.f32"), MemoryMarshal.AsBytes(heights.AsSpan()).ToArray());
        File.WriteAllBytes(Path.Combine(folder, Id + ".object.u32"), MemoryMarshal.AsBytes(objects.AsSpan()).ToArray());
    }

    public static void SaveClasses(string path, byte[] classes, int width, int height)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Gray8, SKAlphaType.Opaque));
        for (int r = 0; r < height; r++) Marshal.Copy(classes, r * width, bitmap.GetPixels() + r * bitmap.RowBytes, width);
        using var file = File.Create(path);
        bitmap.Encode(file, SKEncodedImageFormat.Png, 90);
    }
}
