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

        private struct Voice
        {
            public Task<SoundClip?>? Clip;
            public int Position;
            public int Waited;
            public float Volume;
            public bool Loops;
        }

        private readonly Voice[] _voices = new Voice[voices];
        private readonly Lock _gate = new();
        private float[] _sum = [];

        public bool Play(int voice, Task<SoundClip?> clip, float volume, bool loops)
        {
            if (voice < 0 || voice >= _voices.Length || clip is { IsCompletedSuccessfully: true, Result: null })
                return false;

            lock (_gate)
                _voices[voice] = new Voice { Clip = clip, Volume = volume, Loops = loops };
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
                _voices[voice] = default;
        }

        public void StopAll()
        {
            lock (_gate)
                Array.Clear(_voices);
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
                    Add(ref _voices[index], sum);
            }

            for (int index = 0; index < output.Length; index++)
                output[index] = (short)Math.Clamp(sum[index], short.MinValue, short.MaxValue);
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

            for (int written = 0; written < sum.Length;)
            {
                int count = Math.Min(sum.Length - written, clip.Samples.Length - voice.Position);
                var samples = clip.Samples.AsSpan(voice.Position, count);
                for (int index = 0; index < count; index++)
                    sum[written + index] += samples[index] * voice.Volume;

                written += count;
                voice.Position += count;
                if (voice.Position < clip.Samples.Length)
                    continue;

                if (!voice.Loops)
                {
                    voice = default;
                    return;
                }

                voice.Position = 0;
            }
        }
    }
}
