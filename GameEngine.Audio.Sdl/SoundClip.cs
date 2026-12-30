using System.Buffers.Binary;
using System.Text;
using NLayer;
using NVorbis;

namespace GameEngine.Audio.Sdl
{
    /// <summary>A decoded sound: interleaved stereo at the rate the device plays.</summary>
    public sealed class SoundClip
    {
        public const int Rate = 44_100;
        public const int Channels = 2;

        private SoundClip(short[] samples) => Samples = samples;

        internal short[] Samples { get; }

        public double Seconds => (double)Samples.Length / Channels / Rate;

        /// <summary>Reads WAV, OGG Vorbis or MP3, by what the file holds and not by its name.</summary>
        public static SoundClip Decode(byte[] file)
        {
            ArgumentNullException.ThrowIfNull(file);

            if (file.AsSpan().StartsWith("RIFF"u8))
                return DecodeWav(file);

            using var stream = new MemoryStream(file, writable: false);
            if (file.AsSpan().StartsWith("OggS"u8))
            {
                using var vorbis = new VorbisReader(stream, closeOnDispose: false);
                return Convert(ReadAll(vorbis.ReadSamples), vorbis.Channels, vorbis.SampleRate);
            }

            using var mp3 = new MpegFile(stream);
            return Convert(ReadAll(mp3.ReadSamples), mp3.Channels, mp3.SampleRate);
        }

        private static float[] ReadAll(Func<float[], int, int, int> read)
        {
            var samples = new List<float>();
            var buffer = new float[16_384];
            for (int count; (count = read(buffer, 0, buffer.Length)) > 0;)
                samples.AddRange(buffer.AsSpan(0, count));
            return [.. samples];
        }

        private static SoundClip DecodeWav(ReadOnlySpan<byte> file)
        {
            int channels = 0, rate = 0, bits = 0;
            bool isFloat = false;

            for (int position = 12; position + 8 <= file.Length;)
            {
                string name = Encoding.ASCII.GetString(file.Slice(position, 4));
                long size = BinaryPrimitives.ReadUInt32LittleEndian(file[(position + 4)..]);
                var content = file[(position + 8)..];
                if (size < content.Length)
                    content = content[..(int)size];

                if (name == "fmt ")
                {
                    int format = BinaryPrimitives.ReadUInt16LittleEndian(content);
                    channels = BinaryPrimitives.ReadUInt16LittleEndian(content[2..]);
                    rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(content[4..]);
                    bits = BinaryPrimitives.ReadUInt16LittleEndian(content[14..]);

                    // The extensible form keeps the real format where the plain one ends.
                    if (format == 0xFFFE && content.Length >= 26)
                        format = BinaryPrimitives.ReadUInt16LittleEndian(content[24..]);
                    isFloat = format == 3;
                    if (format is not (1 or 3) || channels < 1 || rate < 1 || bits is not (8 or 16 or 24 or 32))
                        throw new NotSupportedException($"This WAV file uses format {format} with {bits} bits, which is not plain PCM.");
                }

                if (name == "data" && channels > 0)
                    return Convert(ReadPcm(content, bits, isFloat), channels, rate);

                position = (int)Math.Min(file.Length, position + 8 + size + (size & 1));
            }

            throw new InvalidDataException("This WAV file holds no sound.");
        }

        private static float[] ReadPcm(ReadOnlySpan<byte> content, int bits, bool isFloat)
        {
            int width = bits / 8;
            var samples = new float[content.Length / width];
            for (int index = 0; index < samples.Length; index++)
            {
                var sample = content.Slice(index * width, width);
                samples[index] = bits switch
                {
                    8 => (sample[0] - 128) / 128f,
                    16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32_768f,
                    24 => ((sample[0] << 8 | sample[1] << 16 | sample[2] << 24) >> 8) / 8_388_608f,
                    _ => isFloat ? BinaryPrimitives.ReadSingleLittleEndian(sample) : BinaryPrimitives.ReadInt32LittleEndian(sample) / 2_147_483_648f
                };
            }

            return samples;
        }

        private static SoundClip Convert(float[] samples, int channels, int rate)
        {
            int frames = samples.Length / channels;
            var converted = new short[(int)((long)frames * Rate / rate) * Channels];
            for (int frame = 0; frame < converted.Length / Channels; frame++)
            {
                double source = (double)frame * rate / Rate;
                int before = (int)source;
                int after = Math.Min(before + 1, frames - 1);
                float share = (float)(source - before);

                for (int side = 0; side < Channels; side++)
                {
                    int channel = Math.Min(side, channels - 1);
                    float value = samples[before * channels + channel] * (1 - share) + samples[after * channels + channel] * share;
                    converted[frame * Channels + side] = (short)Math.Clamp(MathF.Round(value * -(float)short.MinValue), short.MinValue, short.MaxValue);
                }
            }

            return new SoundClip(converted);
        }
    }
}
