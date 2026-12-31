using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace GameEngine.WorldCheck;

public enum SampleFormat { U8, U16, I16, F32, Rgb8 }

public sealed unsafe class Raster : IDisposable
{
    private readonly byte[]? _bytes;
    private readonly MemoryMappedFile? _file;
    private readonly MemoryMappedViewAccessor? _view;
    private readonly byte* _start;
    private readonly GCHandle _pin;
    private readonly SampleFormat _format;
    private readonly double _scale = 1, _offset;
    private readonly double? _nodata;
    private readonly double[]? _map;
    // Metres as they are stored, with nothing to convert.
    private readonly bool _plain;

    private Raster(int width, int height, double spacing, double west, double north, SampleFormat format, double scale = 1, double offset = 0, double? nodata = null, Dictionary<string, int>? classes = null)
    {
        (Width, Height, Spacing, West, North, _format, _scale, _offset, _nodata) = (width, height, spacing, west, north, format, scale, offset, nodata);
        if (classes is null) return;
        _map = [.. Enumerable.Range(0, 256).Select(i => (double)(classes.TryGetValue(i.ToString(System.Globalization.CultureInfo.InvariantCulture), out int c) ? c : 0))];
    }

    public Raster(byte[] bytes, int width, int height, double spacing, double west, double north, SampleFormat format, double scale = 1, double offset = 0, double? nodata = null)
        : this(width, height, spacing, west, north, format, scale, offset, nodata)
    {
        if (bytes.LongLength < (long)width * height * Size(format)) throw new InvalidDataException($"Raster holds {bytes.LongLength} bytes, {width} x {height} needs {(long)width * height * Size(format)}.");
        _bytes = bytes;
        _pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        _start = (byte*)_pin.AddrOfPinnedObject();
        _plain = format == SampleFormat.F32 && scale == 1 && offset == 0 && nodata is null;
    }

    private Raster(string path, LayerInfo i, SampleFormat format) : this(i.Width, i.Height, i.Spacing, i.WestX, i.NorthY, format, i.Scale, i.Offset, i.Nodata, i.Classes)
    {
        long need = (long)Width * Height * Size(format), have = new FileInfo(path).Length;
        if (have != need) throw new InvalidDataException($"Layer \"{i.Id}\": {i.File} holds {have} bytes, {Width} x {Height} {i.Format} needs {need}.");
        _file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        _view = _file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        byte* p = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        _start = p;
    }

    public static Raster FromFloats(float[] values, int width, int height, double spacing, double west, double north) =>
        new(MemoryMarshal.AsBytes(values.AsSpan()).ToArray(), width, height, spacing, west, north, SampleFormat.F32);

    public static Raster Open(LayerInfo info, string path)
    {
        if (info.Spacing <= 0) throw new InvalidDataException($"Layer \"{info.Id}\": spacing must be above zero.");
        if (info.Format == "png" || info.Format is null && path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            using var bitmap = SKBitmap.Decode(path) ?? throw new InvalidDataException($"Layer \"{info.Id}\": {path} is not a readable picture.");
            bool grey = bitmap.ColorType == SKColorType.Gray8;
            var bytes = new byte[bitmap.Width * bitmap.Height * (grey ? 1 : 3)];
            if (grey) for (int r = 0; r < bitmap.Height; r++) Marshal.Copy(bitmap.GetPixels() + r * bitmap.RowBytes, bytes, r * bitmap.Width, bitmap.Width);
            else
            {
                var pixels = bitmap.Pixels;
                for (int k = 0; k < pixels.Length; k++) (bytes[3 * k], bytes[3 * k + 1], bytes[3 * k + 2]) = (pixels[k].Red, pixels[k].Green, pixels[k].Blue);
            }
            var raster = new Raster(bitmap.Width, bitmap.Height, info.Spacing, info.WestX, info.NorthY, grey ? SampleFormat.U8 : SampleFormat.Rgb8, info.Scale, info.Offset, info.Nodata, info.Classes);
            return raster.With(bytes);
        }
        var format = info.Format switch
        {
            "u8" => SampleFormat.U8, "u16" => SampleFormat.U16, "i16" => SampleFormat.I16, "f32" => SampleFormat.F32, "rgb8" => SampleFormat.Rgb8,
            _ => throw new InvalidDataException($"Layer \"{info.Id}\": format \"{info.Format}\" is not one of u8, u16, i16, f32, rgb8, png.")
        };
        if (!path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) return new Raster(path, info, format);
        var unpacked = new byte[(long)info.Width * info.Height * Size(format)];
        using (var zip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress)) zip.ReadExactly(unpacked);
        return new Raster(info.Width, info.Height, info.Spacing, info.WestX, info.NorthY, format, info.Scale, info.Offset, info.Nodata, info.Classes).With(unpacked);
    }

    private Raster(Raster like, byte[] bytes) : this(bytes, like.Width, like.Height, like.Spacing, like.West, like.North, like._format, like._scale, like._offset, like._nodata) => _map = like._map;
    private Raster With(byte[] bytes) => new(this, bytes);

    public int Width { get; }
    public int Height { get; }
    public double Spacing { get; }
    public double West { get; }
    public double North { get; }
    public bool Colour => _format == SampleFormat.Rgb8;
    public Box Bounds => new(West, North - (Height - 1) * Spacing, West + (Width - 1) * Spacing, North);
    private static int Size(SampleFormat f) => f switch { SampleFormat.U8 => 1, SampleFormat.Rgb8 => 3, SampleFormat.F32 => 4, _ => 2 };

    public double At(int col, int row)
    {
        if (col < 0 || row < 0 || col >= Width || row >= Height) return double.NaN;
        long i = (long)row * Width + col;
        double raw = _format switch
        {
            SampleFormat.U8 => _start[i],
            SampleFormat.U16 => ((ushort*)_start)[i],
            SampleFormat.I16 => ((short*)_start)[i],
            SampleFormat.F32 => ((float*)_start)[i],
            _ => 0.299 * _start[3 * i] + 0.587 * _start[3 * i + 1] + 0.114 * _start[3 * i + 2]
        };
        if (raw == _nodata) return double.NaN;
        return _map is not null ? _map[(int)raw] : raw * _scale + _offset;
    }

    public SKColor ColourAt(P2 p)
    {
        int c = (int)Math.Round((p.X - West) / Spacing), r = (int)Math.Round((North - p.Y) / Spacing);
        if (c < 0 || r < 0 || c >= Width || r >= Height) return SKColors.Empty;
        long i = 3 * ((long)r * Width + c);
        return new SKColor(_start[i], _start[i + 1], _start[i + 2]);
    }

    public double Nearest(P2 p) => At((int)Math.Round((p.X - West) / Spacing), (int)Math.Round((North - p.Y) / Spacing));

    public double Sample(P2 p)
    {
        double x = (p.X - West) / Spacing, y = (North - p.Y) / Spacing;
        int c = (int)Math.Floor(x), r = (int)Math.Floor(y);
        if (c < 0 || r < 0 || c >= Width || r >= Height) return double.NaN;
        double fx = x - c, fy = y - r;
        if (_plain && _map is null && fx > 0 && fy > 0 && c + 1 < Width && r + 1 < Height)
        {
            float* at = (float*)_start + (long)r * Width + c;
            return (at[0] * (1 - fx) + at[1] * fx) * (1 - fy) + (at[Width] * (1 - fx) + at[Width + 1] * fx) * fy;
        }
        double a = At(c, r), b = fx > 0 ? At(c + 1, r) : a, d = fy > 0 ? At(c, r + 1) : a, e = fx > 0 && fy > 0 ? At(c + 1, r + 1) : fx > 0 ? b : d;
        return (a * (1 - fx) + b * fx) * (1 - fy) + (d * (1 - fx) + e * fx) * fy;
    }

    public void Dispose()
    {
        if (_bytes is not null) _pin.Free();
        _view?.SafeMemoryMappedViewHandle.ReleasePointer();
        _view?.Dispose();
        _file?.Dispose();
    }
}
