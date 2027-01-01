using System.Globalization;
using System.Text;
using SkiaSharp;

namespace GameEngine.Core;

/// <summary>
/// Letters of five by seven pixels that stay sharp at any whole size. A text of size 8 is drawn pixel for
/// pixel, 16 at twice that. Accents are left out, long dashes, curly quotes and the like are drawn as the plain
/// ones, and what has no letter shows as a question mark.
/// </summary>
public static class PixelFont
{
    public const int Height = 7;
    private const int Gap = 1;
    private const int Space = 3;
    private const int MostTexts = 512;

    // Five columns a letter, from ' ' to '~'. The lowest bit is the top.
    private const string Columns =
        "0000000000" + "00005F0000" + "0007000700" + "147F147F14" + "242A7F2A12" + "2313086462" + "3649552250" + "0005030000"
        + "001C224100" + "0041221C00" + "14083E0814" + "08083E0808" + "0050300000" + "0808080808" + "0060600000" + "2010080402"
        + "3E5149453E" + "00427F4000" + "4261514946" + "2141454B31" + "1814127F10" + "2745454539" + "3C4A494930" + "0171090503"
        + "3649494936" + "064949291E" + "0036360000" + "0056360000" + "0814224100" + "1414141414" + "0041221408" + "0201510906"
        + "324979413E" + "7E1111117E" + "7F49494936" + "3E41414122" + "7F4141221C" + "7F49494941" + "7F09090901" + "3E4149497A"
        + "7F0808087F" + "00417F4100" + "2040413F01" + "7F08142241" + "7F40404040" + "7F020C027F" + "7F0408107F" + "3E4141413E"
        + "7F09090906" + "3E4151215E" + "7F09192946" + "4649494931" + "01017F0101" + "3F4040403F" + "1F2040201F" + "3F4038403F"
        + "6314081463" + "0708700807" + "6151494543" + "007F414100" + "0204081020" + "0041417F00" + "0402010204" + "4040404040"
        + "0001020400" + "2054545478" + "7F48444438" + "3844444420" + "384444487F" + "3854545418" + "087E090102" + "0C5252523E"
        + "7F08040478" + "00447D4000" + "2040443D00" + "7F10284400" + "00417F4000" + "7C04180478" + "7C08040478" + "3844444438"
        + "7C14141408" + "081414187C" + "7C08040408" + "4854545420" + "043F444020" + "3C4040207C" + "1C2040201C" + "3C4030403C"
        + "4428102844" + "0C5050503C" + "4464544C44" + "0008364100" + "00007F0000" + "0041360800" + "0804081008";

    private static readonly byte[][] Letters = Read();
    private static readonly Dictionary<string, (SKPath Shape, int Width)> Shapes = [];

    private static byte[][] Read()
    {
        var all = Convert.FromHexString(Columns);
        var letters = new byte[all.Length / 5][];
        for (int i = 0; i < letters.Length; i++)
        {
            var columns = all.AsSpan(i * 5, 5);
            int first = columns.IndexOfAnyExcept((byte)0), last = columns.LastIndexOfAnyExcept((byte)0);
            letters[i] = first < 0 ? new byte[Space] : columns[first..(last + 1)].ToArray();
        }

        return letters;
    }

    /// <summary>How many of its own pixels a text of this size gets for each pixel of the font.</summary>
    public static int ScaleFor(float size) => Math.Max(1, (int)MathF.Round(size / 8));

    public static int Measure(string text, int scale = 1)
    {
        int width = 0;
        foreach (char letter in Plain(text)) width += LetterFor(letter).Length + Gap;
        return Math.Max(0, width - Gap) * scale;
    }

    // Calls back for every set pixel, from the top left of the text.
    internal static void Each(string text, Action<int, int> pixel)
    {
        int x = 0;
        foreach (char letter in Plain(text))
        {
            var columns = LetterFor(letter);
            for (int column = 0; column < columns.Length; column++)
                for (int row = 0; row < Height; row++)
                    if ((columns[column] & 1 << row) != 0) pixel(x + column, row);
            x += columns.Length + Gap;
        }
    }

    /// <summary>Draws a text on its baseline, like the system font does.</summary>
    internal static void Draw(SKCanvas canvas, string text, float x, float baseline, float size, SKTextAlign align, SKPaint paint)
    {
        if (text.Length == 0) return;
        // Held while drawing as well: another engine's renderer may be the one that clears out the old shapes.
        lock (Shapes) DrawShape(canvas, ShapeOf(text), x, baseline, size, align, paint);
    }

    private static void DrawShape(SKCanvas canvas, (SKPath Shape, int Width) text, float x, float baseline, float size, SKTextAlign align, SKPaint paint)
    {
        var (shape, width) = text;
        int scale = ScaleFor(size);
        float left = align switch { SKTextAlign.Left => x, SKTextAlign.Right => x - width * scale, _ => x - width * scale / 2f };
        canvas.Save();
        canvas.Translate(MathF.Round(left), MathF.Round(baseline) - Height * scale);
        canvas.Scale(scale);
        canvas.DrawPath(shape, paint);
        canvas.Restore();
    }

    private static (SKPath Shape, int Width) ShapeOf(string text)
    {
        if (Shapes.TryGetValue(text, out var known)) return known;
        // A game that counts up makes a new text every tick.
        if (Shapes.Count >= MostTexts)
        {
            foreach (var old in Shapes.Values) old.Shape.Dispose();
            Shapes.Clear();
        }

        using var builder = new SKPathBuilder();
        Each(text, (x, y) => builder.AddRect(SKRect.Create(x, y, 1, 1)));
        return Shapes[text] = (builder.Detach(), Measure(text));
    }

    private static byte[] LetterFor(char letter) => Letters[letter is >= ' ' and <= '~' ? letter - ' ' : '?' - ' '];

    private static string Plain(string text)
    {
        if (Ascii.IsValid(text)) return text;
        var plain = new StringBuilder(text.Length);
        foreach (char letter in text.Normalize(NormalizationForm.FormD))
            if (letter <= '~') plain.Append(letter);
            else if (CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark) plain.Append(InPlainLetters(letter));
        return plain.ToString();
    }

    // What people and assistants write without thinking of the font. The rest is a question mark, which is seen.
    private static string InPlainLetters(char letter) => letter switch
    {
        '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2014' or '\u2015' or '\u2212' => "-",
        '\u2018' or '\u2019' or '\u201A' or '\u2032' => "'",
        '\u201C' or '\u201D' or '\u201E' or '\u2033' or '\u00AB' or '\u00BB' => "\"",
        '\u2026' => "...",
        '\u00A0' or '\u2009' or '\u202F' => " ",
        '\u00B7' or '\u2022' => "*",
        '\u00D7' => "x",
        '\u2190' => "<",
        '\u2192' => ">",
        '\u00C6' => "AE",
        '\u00E6' => "ae",
        '\u00D8' => "O",
        '\u00F8' => "o",
        '\u0152' => "OE",
        '\u0153' => "oe",
        '\u00DF' => "ss",
        _ => "?"
    };
}
