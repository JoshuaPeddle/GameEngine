namespace GameEngine.Audio.Sdl
{
    /// <summary>
    /// Adds up what every voice is playing. The game's thread sets voices and the device's thread
    /// asks for sound, so both take the same short lock.
    /// </summary>
    public sealed class SoundMixer(int voices)
    {
        // A sound that is not decoded yet starts when it is, unless that is so late that it no
        // longer belongs to what the player just saw. Music has no such moment to miss.
        private const double LongestWaitSeconds = 0.25;

        // Cutting a wave off in the middle, or changing its volume at once, is heard as a click.
        private const int FadeFrames = SoundClip.Rate / 200;
        private const float FadeStep = 1f / FadeFrames;

        // Where voices add up to more than fits, what is above this bends towards the most there is.
        // A sound that fits is never touched.
        private const float Knee = 0.8f;

        // The scale reaches one step further down than up.
        private const float Full = -(float)short.MinValue;
        private const double ReleaseSeconds = 0.3;

        private struct Voice
        {
            public Task<SoundClip?>? Clip;
            public int Position;
            public int Waited;
            public float Volume;
            public float Heard;
            public bool Loops;
            public bool Ending;
        }

        private readonly Voice[] _voices = new Voice[voices];

        // What a voice was playing when something else took its place, on its way out.
        private readonly Voice[] _leaving = new Voice[voices];
        private readonly Lock _gate = new();
        private float[] _sum = [];
        private float _gain = 1;
        private float _bend;

        public bool Play(int voice, Task<SoundClip?> clip, float volume, bool loops)
        {
            if (voice < 0 || voice >= _voices.Length || clip is { IsCompletedSuccessfully: true, Result: null })
                return false;

            lock (_gate)
            {
                Leave(voice);
                _voices[voice] = new Voice { Clip = clip, Volume = volume, Heard = volume, Loops = loops };
            }

            return true;
        }

        public bool IsPlaying(int voice)
        {
            if (voice < 0 || voice >= _voices.Length)
                return false;
            lock (_gate)
                return _voices[voice].Clip != null;
        }

        public void SetVolume(int voice, float volume)
        {
            if (voice < 0 || voice >= _voices.Length)
                return;
            lock (_gate)
                _voices[voice].Volume = volume;
        }

        public void Stop(int voice)
        {
            if (voice < 0 || voice >= _voices.Length)
                return;
            lock (_gate)
                Leave(voice);
        }

        public void StopAll()
        {
            lock (_gate)
            {
                for (int voice = 0; voice < _voices.Length; voice++)
                    Leave(voice);
            }
        }

        private void Leave(int voice)
        {
            ref var playing = ref _voices[voice];
            if (playing is { Position: > 0, Heard: > 0 })
                _leaving[voice] = playing with { Ending = true, Volume = 0 };
            playing = default;
        }

        /// <summary>Writes the next stretch of sound, as interleaved stereo.</summary>
        public void Render(Span<short> output)
        {
            if (_sum.Length < output.Length)
                _sum = new float[output.Length];
            var sum = _sum.AsSpan(0, output.Length);
            sum.Clear();

            lock (_gate)
            {
                for (int index = 0; index < _voices.Length; index++)
                {
                    Add(ref _voices[index], sum);
                    Add(ref _leaving[index], sum);
                }
            }

            Level(sum, output);
        }

        // Many voices at once add up to more than fits. All of it is turned down together, which
        // keeps its shape, and comes back slowly, which is not noticed.
        private void Level(ReadOnlySpan<float> sum, Span<short> output)
        {
            float peak = 0;
            foreach (float sample in sum)
                peak = Math.Max(peak, Math.Abs(sample));

            float wanted = peak > Full ? Full / peak : 1;
            float recovered = Math.Min(1, _gain + (float)(output.Length / (double)SoundClip.Channels / SoundClip.Rate / ReleaseSeconds));
            float end = Math.Min(wanted, recovered);
            float start = Math.Min(_gain, 1);
            float bendFrom = _bend;
            float bendTo = peak > Full || end < 1 ? 1 : 0;
            int ramp = Math.Min(output.Length, FadeFrames / 2 * SoundClip.Channels);

            for (int index = 0; index < output.Length; index++)
            {
                float gain = index < ramp ? start + (end - start) * index / ramp : end;
                float level = sum[index] * gain / Full;
                float size = Math.Abs(level);
                float bend = index < ramp ? bendFrom + (bendTo - bendFrom) * index / ramp : bendTo;
                if (size > Knee && bend > 0)
                    level = MathF.CopySign(size + (Knee + (1 - Knee) * MathF.Tanh((size - Knee) / (1 - Knee)) - size) * bend, level);
                output[index] = (short)Math.Clamp(MathF.Round(level * Full), short.MinValue, short.MaxValue);
            }

            _gain = end;
            _bend = bendTo;
        }

        private static void Add(ref Voice voice, Span<float> sum)
        {
            if (voice.Clip is not { } loading)
                return;

            if (!loading.IsCompleted)
            {
                voice.Waited += sum.Length;
                if (!voice.Loops && voice.Waited > LongestWaitSeconds * SoundClip.Rate * SoundClip.Channels)
                    voice = default;
                return;
            }

            if (!loading.IsCompletedSuccessfully || loading.Result is not { Samples.Length: > 0 } clip)
            {
                voice = default;
                return;
            }

            var samples = clip.Samples;
            for (int index = 0; index + 1 < sum.Length; index += SoundClip.Channels)
            {
                if (voice.Position >= samples.Length)
                {
                    if (!voice.Loops)
                    {
                        voice = default;
                        return;
                    }

                    voice.Position = 0;
                }

                sum[index] += samples[voice.Position] * voice.Heard;
                sum[index + 1] += samples[voice.Position + 1] * voice.Heard;
                voice.Position += SoundClip.Channels;

                if (voice.Heard == voice.Volume)
                    continue;

                voice.Heard = voice.Heard < voice.Volume
                    ? Math.Min(voice.Volume, voice.Heard + FadeStep)
                    : Math.Max(voice.Volume, voice.Heard - FadeStep);
                if (voice is not { Ending: true, Heard: 0 })
                    continue;

                voice = default;
                return;
            }

            // Over, and known to be over before the next stretch is asked for.
            if (!voice.Loops && voice.Position >= samples.Length)
                voice = default;
        }
    }
}
