using System.ComponentModel;
using System.Globalization;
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
        foreach (var name in new[] { "ms", "durationMs", "milliseconds" })
        {
            if (given.Number(name) is not { } milliseconds)
                continue;
            if (given.Number("seconds") is { } seconds && Math.Abs(seconds - milliseconds / 1000) > 0.0005)
                throw new OperationException(string.Create(CultureInfo.InvariantCulture,
                    $"A tone has {name} {milliseconds} and seconds {seconds}, which contradict each other. Give one of them."));
            given["seconds"] = milliseconds / 1000;
            given.Remove(name);
        }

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
        // Each by itself first, because a single wrong number usually makes the sum wrong as well.
        for (var index = 0; index < tones.Count; index++)
            Check(tones[index], index);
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

    private static void Check(Tone tone, int index)
    {
        var volume = tone.Volume ?? 0.5;
        string Wrong(string what, double value, string allowed) => $"tones[{index}].{what} is {value.ToString(CultureInfo.InvariantCulture)}, and has to be {allowed}.";
        if (tone.Seconds is < 0.01 or > 5)
            throw new OperationException(Wrong("seconds", tone.Seconds, "from 0.01 to 5")
                + (tone.Seconds is >= 10 and <= 5000 ? $" For {tone.Seconds.ToString(CultureInfo.InvariantCulture)} milliseconds, write {(tone.Seconds / 1000).ToString(CultureInfo.InvariantCulture)}." : string.Empty));
        if (tone.Frequency is < 20 or > 12_000)
            throw new OperationException(Wrong("frequency", tone.Frequency, "from 20 to 12000 hertz"));
        if (tone.ToFrequency is { } end and (< 20 or > 12_000))
            throw new OperationException(Wrong("toFrequency", end, "from 20 to 12000 hertz"));
        if (volume is < 0 or > 1)
            throw new OperationException(Wrong("volume", volume, "from 0 to 1"));
    }

    private static IEnumerable<double> Play(Tone tone, int index)
    {
        var volume = tone.Volume ?? 0.5;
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
