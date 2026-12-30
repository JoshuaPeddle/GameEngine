using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using GameEngine.Core.Systems;
using static SDL2.SDL;

namespace GameEngine.Audio.Sdl
{
    /// <summary>
    /// Desktop sound: SDL2 opens the device, and the decoding and mixing happen here, so a game
    /// needs no library its player would have to install. Register it on a desktop head:
    /// <c>AudioBackends.Factory = SdlAudioBackend.Create;</c>. It never throws on a machine
    /// without a sound device. It says that it is unavailable and the game runs silently.
    /// </summary>
    public sealed class SdlAudioBackend : IAudioBackend
    {
        private const int Voices = 32;
        private const ushort FramesPerCallback = 512;

        private readonly ConcurrentDictionary<string, Task<SoundClip?>> _clips = new();
        private readonly SoundMixer _mixer = new(Voices);
        private readonly string _assetRoot;
        private readonly SDL_AudioCallback _callback;
        private readonly string? _unavailableReason;
        private volatile string? _problem;
        private uint _device;
        private bool _disposed;

        /// <param name="assetRoot">Where sound paths start. Relative to the program, not to the folder it was started from.</param>
        public SdlAudioBackend(string assetRoot = "assets")
        {
            _assetRoot = Path.Combine(AppContext.BaseDirectory, assetRoot);
            _callback = Fill;
            _unavailableReason = TryOpenDevice();
        }

        /// <summary>Always returns a backend. An unusable one carries the reason.</summary>
        public static IAudioBackend Create() => IsSupportedPlatform
            ? new SdlAudioBackend()
            : new UnavailableAudioBackend("SDL2", "SDL2 is the desktop's sound. This platform has a backend of its own.");

        public static bool IsSupportedPlatform =>
            !OperatingSystem.IsBrowser()
            && !OperatingSystem.IsAndroid()
            && !OperatingSystem.IsIOS();

        public string Name => "SDL2";

        public bool IsAvailable => !_disposed && _unavailableReason == null;

        /// <summary>Why there is no sound at all, or else what went wrong with the latest file.</summary>
        public string? UnavailableReason => _disposed
            ? "The SDL audio backend has been disposed."
            : _unavailableReason ?? _problem;

        private string? TryOpenDevice()
        {
            try
            {
                if (SDL_InitSubSystem(SDL_INIT_AUDIO) != 0)
                    return $"SDL could not start its audio subsystem: {SDL_GetError()}";

                var wanted = new SDL_AudioSpec
                {
                    freq = SoundClip.Rate, format = AUDIO_S16SYS, channels = SoundClip.Channels, samples = FramesPerCallback, callback = _callback
                };

                // No changes allowed: SDL converts to whatever the device really wants.
                _device = SDL_OpenAudioDevice(IntPtr.Zero, 0, ref wanted, out _, 0);
                if (_device == 0)
                {
                    var reason = $"SDL could not open an audio device: {SDL_GetError()}";
                    SDL_QuitSubSystem(SDL_INIT_AUDIO);
                    return reason;
                }

                SDL_PauseAudioDevice(_device, 0);
                return null;
            }
            catch (DllNotFoundException exception)
            {
                // SDL2 comes with the package for every desktop but this one.
                return OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                    ? "SDL2 is not installed. On ARM Linux it comes from the system: sudo apt install libsdl2-2.0-0"
                    : $"The SDL2 native library is not present: {exception.Message}";
            }
            catch (Exception exception)
            {
                return $"SDL2 audio failed to start: {exception.Message}";
            }
        }

        // Called on SDL's own thread. An exception must not cross into native code.
        private unsafe void Fill(IntPtr user, IntPtr stream, int bytes)
        {
            var output = new Span<short>((void*)stream, bytes / sizeof(short));
            try
            {
                _mixer.Render(output);
            }
            catch (Exception exception)
            {
                output.Clear();
                _problem = $"Mixing failed: {exception.Message}";
            }
        }

        public void Preload(string soundName, string path, SoundType soundType)
        {
            if (IsAvailable)
                Load(path);
        }

        public bool TryPlay(int voice, string soundName, string path, SoundType soundType, float volume, int priority) =>
            IsAvailable && _mixer.Play(voice, Load(path), volume, loops: soundType == SoundType.BGM);

        public bool IsPlaying(int voice) => IsAvailable && _mixer.IsPlaying(voice);

        public void SetVolume(int voice, float volume) => _mixer.SetVolume(voice, volume);

        public void StopVoice(int voice) => _mixer.Stop(voice);

        public void StopAll() => _mixer.StopAll();

        // Decoded once per file, away from the game's thread: a song takes long enough to drop frames.
        private Task<SoundClip?> Load(string path) => _clips.GetOrAdd(path, wanted => !Exists(wanted) ? Task.FromResult<SoundClip?>(null) : Task.Run(() =>
        {
            try
            {
                return SoundClip.Decode(File.ReadAllBytes(Path.Combine(_assetRoot, wanted)));
            }
            catch (Exception exception)
            {
                _problem = $"{wanted} cannot be played: {exception.Message}";
                return null;
            }
        }));

        // Said at once, so that a caller learns that nothing will be heard.
        private bool Exists(string path)
        {
            if (File.Exists(Path.Combine(_assetRoot, path)))
                return true;

            _problem = $"{path} cannot be played: there is no such file in {_assetRoot}.";
            return false;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            _mixer.StopAll();
            if (_unavailableReason != null)
                return;

            // Returns only when the callback is no longer running.
            SDL_CloseAudioDevice(_device);
            SDL_QuitSubSystem(SDL_INIT_AUDIO);
            _clips.Clear();
        }
    }
}
