using System.ComponentModel;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations.Catalog;

namespace GameEngine.Editor.Operations.Art;

public enum Wave
{
    [Also("sin")]
    Sine,
    Square,
    Triangle,
    [Also("sawtooth")]
    Saw,
    Noise
}

public sealed record Tone : ITidied
{
    [Also("type", "waveform", "shape")]
    [Description("sine is soft, square and saw are retro, noise is for hits and explosions. Defaults to square.")]
    public Wave? Wave { get; init; }

    [Also("freq", "hz", "pitch", "startFrequency", "from")]
    [Description("Pitch in hertz, 20 to 12000. 440 is a middle A. For noise, how bright it is.")]
    public required double Frequency { get; init; }

    [Also("endFrequency", "slideTo", "to", "end")]
    [Description("Pitch to slide to: up for a jump or pickup, down for a shot or a fall.")]
    public double? ToFrequency { get; init; }

    [Also("duration", "length")]
    [Description("Length, 0.01 to 5 seconds.")]
    public required double Seconds { get; init; }

    [Also("gain", "amplitude")]
    [Description("0 to 1. Defaults to 0.5.")]
    public double? Volume { get; init; }

    public static void Tidy(JsonObject given)
    {
        if (given.Number("ms", "durationMs", "milliseconds") is { } milliseconds)
            given.Default("seconds", milliseconds / 1000);
        given.Drop("ms", "durationMs", "milliseconds");
        if (given.Word("wave") == "noise")
            given.Default("frequency", 1000);
    }
}

// Small sound effects, computed. Fifteen lines of arithmetic cover what most small games
// need, and give an agent without a sound library something better than silence.
public static class ToneMaker
{
    private const int Rate = 44_100;
    private const double MaxSeconds = 30;

    public static byte[] ToWav(IReadOnlyList<Tone> tones)
    {
        if (tones.Count == 0 || tones.Sum(tone => tone.Seconds) > MaxSeconds)
            throw new OperationException($"tones needs at least one tone and at most {MaxSeconds} seconds in all.");

        var samples = tones.SelectMany(Play).ToArray();
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(Rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Length * 2);
        foreach (var sample in samples)
            writer.Write((short)(Math.Clamp(sample, -1, 1) * short.MaxValue));

        writer.Flush();
        return buffer.ToArray();
    }

    private static IEnumerable<double> Play(Tone tone, int index)
    {
        var volume = tone.Volume ?? 0.5;
        if (tone.Frequency is < 20 or > 12_000 || tone.ToFrequency is < 20 or > 12_000 || tone.Seconds is < 0.01 or > 5 || volume is < 0 or > 1)
            throw new OperationException($"tones[{index}] is out of range: frequency 20 to 12000, seconds 0.01 to 5, volume 0 to 1.");

        var count = (int)(tone.Seconds * Rate);
        var samples = new double[count];
        var random = new Random(index + 1);
        var (phase, held) = (0.0, 0.0);

        for (var sample = 0; sample < count; sample++)
        {
            var progress = (double)sample / count;
            var frequency = tone.Frequency * Math.Pow((tone.ToFrequency ?? tone.Frequency) / tone.Frequency, progress);
            phase += frequency / Rate;
            if (phase >= 1)
            {
                phase -= 1;
                held = random.NextDouble() * 2 - 1;
            }

            var shape = (tone.Wave ?? Wave.Square) switch
            {
                Wave.Sine => Math.Sin(phase * Math.Tau),
                Wave.Square => phase < 0.5 ? 0.6 : -0.6,
                Wave.Triangle => 4 * Math.Abs(phase - 0.5) - 1,
                Wave.Saw => (phase * 2 - 1) * 0.6,
                _ => held
            };

            // A few milliseconds in, and a fall to silence: without them every sound clicks.
            var envelope = Math.Min(1, sample / (Rate * 0.004)) * Math.Pow(1 - progress, 1.5);
            samples[sample] = shape * envelope * volume;
        }

        return samples;
    }
}
