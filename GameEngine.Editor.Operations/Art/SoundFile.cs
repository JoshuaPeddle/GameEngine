using System.Buffers.Binary;
using System.Text;

namespace GameEngine.Editor.Operations.Art;

// Looks through the whole of a sound file, not only at its first letters. A file that was cut
// off or is something else would otherwise fail in a player's hands, as silence.
public static class SoundFile
{
    /// <summary>The extension of the format a file claims to be, or null when it is no sound.</summary>
    public static string? KindOf(ReadOnlySpan<byte> content) =>
        content.Length > 12 && content.StartsWith("RIFF"u8) && content.Slice(8, 4).SequenceEqual("WAVE"u8) ? ".wav"
        : content.StartsWith("OggS"u8) ? ".ogg"
        : content.StartsWith("ID3"u8) || (content.Length > 2 && content[0] == 0xFF && (content[1] & 0xE0) == 0xE0) ? ".mp3"
        : null;

    /// <summary>The extension of a file that is whole, or a reason why it cannot be used.</summary>
    public static string Check(ReadOnlySpan<byte> content)
    {
        var kind = KindOf(content) ?? throw new OperationException("That is not a WAV, OGG or MP3 sound.");
        var problem = kind switch
        {
            ".wav" => WavProblem(content),
            ".ogg" => OggProblem(content),
            _ => Mp3Problem(content)
        };

        return problem == null ? kind : throw new OperationException($"That {kind[1..].ToUpperInvariant()} sound cannot be used: {problem}.");
    }

    private static string? WavProblem(ReadOnlySpan<byte> content)
    {
        var (hasFormat, position) = (false, 12L);
        while (position + 8 <= content.Length)
        {
            var name = Encoding.ASCII.GetString(content.Slice((int)position, 4));
            var size = BinaryPrimitives.ReadUInt32LittleEndian(content[(int)(position + 4)..]);
            if (position + 8 + size > content.Length)
                return "it is cut off";

            if (name == "fmt ")
            {
                if (size < 16)
                    return "its format is damaged";
                var format = content.Slice((int)position + 8, 16);
                if (BinaryPrimitives.ReadUInt16LittleEndian(format) is not (1 or 3 or 0xFFFE))
                    return "it is compressed; save it as plain PCM";
                if (BinaryPrimitives.ReadUInt16LittleEndian(format[2..]) is not (1 or 2) || BinaryPrimitives.ReadUInt32LittleEndian(format[4..]) is < 4000 or > 192_000)
                    return "it needs one or two channels at 4000 to 192000 Hz";
                hasFormat = true;
            }

            if (name == "data")
                return !hasFormat ? "its format is missing" : size == 0 ? "it is empty" : null;

            position += 8 + size + (size & 1);
        }

        return "it holds no sound";
    }

    private static string? OggProblem(ReadOnlySpan<byte> content)
    {
        var (position, pages) = (0, 0);
        while (position < content.Length)
        {
            if (content.Length - position < 27)
                return "it is cut off";
            if (!content[position..].StartsWith("OggS"u8))
                return "it is damaged";

            var segments = content[position + 26];
            var header = 27 + segments;
            if (content.Length - position < header)
                return "it is cut off";

            var body = 0;
            foreach (var length in content.Slice(position + 27, segments))
                body += length;
            if (content.Length - position < header + body)
                return "it is cut off";
            if (pages == 0 && !content.Slice(position + header, body).StartsWith("\u0001vorbis"u8))
                return "it is not Vorbis, the kind that every platform plays";

            position += header + body;
            pages++;
        }

        return pages < 3 ? "it is cut off" : null;
    }

    private static string? Mp3Problem(ReadOnlySpan<byte> content)
    {
        var position = 0;
        if (content.StartsWith("ID3"u8))
        {
            if (content.Length < 10)
                return "it is cut off";
            position = 10 + ((content[6] & 0x7F) << 21 | (content[7] & 0x7F) << 14 | (content[8] & 0x7F) << 7 | (content[9] & 0x7F));
        }

        // Some files leave a gap after the tags.
        for (var last = Math.Min(content.Length, position + 4096); position < last && FrameLength(content[position..]) == 0;)
            position++;

        var frames = 0;
        while (position < content.Length && FrameLength(content[position..]) is > 0 and var length)
        {
            if (position + length > content.Length)
                return frames > 0 ? null : "it is cut off";
            position += length;
            frames++;
        }

        return frames < 3 ? "it holds no MP3 frames" : null;
    }

    private static readonly int[] Mpeg1Rates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] Mpeg2Rates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
    private static readonly int[] Samples = [44_100, 48_000, 32_000];

    private static int FrameLength(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4 || frame[0] != 0xFF || (frame[1] & 0xE0) != 0xE0)
            return 0;

        var (version, layer, rate, samples) = ((frame[1] >> 3) & 3, (frame[1] >> 1) & 3, frame[2] >> 4, (frame[2] >> 2) & 3);
        if (version == 1 || layer != 1 || rate is 0 or 15 || samples == 3)
            return 0;

        var frequency = Samples[samples] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
        var bits = (version == 3 ? Mpeg1Rates : Mpeg2Rates)[rate] * 1000;
        return (version == 3 ? 144 : 72) * bits / frequency + ((frame[2] >> 1) & 1);
    }
}
