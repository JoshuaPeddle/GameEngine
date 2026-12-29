using GameEngine.Core.Components;
using SkiaSharp;

namespace GameEngine.Core
{
    // Owns every texture it decodes and every scaled animation it derives, and outlives the
    // engines that draw from it: a render snapshot the host is still painting holds these
    // bitmaps by reference, so nothing here is released when an entity, an animation or a
    // whole scene goes away. Dispose an Assets only after the engines using it are disposed.
    public class Assets : IDisposable
    {
        private readonly Dictionary<string, SKBitmap> textures = [];
        private readonly Dictionary<string, Sound> sounds = [];
        private readonly Dictionary<string, Animation> animations = [];
        private readonly Dictionary<string, Animation> scaledAnimations = [];

        private readonly IAssetSource source;
        private bool disposed;
        private bool retired;

        // Set by an engine that is finished with these but is waiting for the last snapshot that
        // draws them. A scene that held on to them must hear about it now, while it is loading,
        // and not when its textures vanish a frame later.
        internal void Retire() => retired = true;

        public Assets(string manifestPath, IAssetSource source)
        {
            ArgumentNullException.ThrowIfNull(source);
            this.source = source;
            Load(AssetManifest.Load(manifestPath, source));
        }

        public IAssetSource Source => source;

        public Stream Open(string path) => source.Open(path);

        private void Load(AssetManifest manifest)
        {
            foreach (var texture in manifest.Textures)
                LoadTexture(texture.Name, texture.Path);

            foreach (var animation in manifest.Animations)
                LoadAnimation(animation);

            foreach (var sound in manifest.Sounds)
                sounds.Add(sound.Name, new Sound(sound.Name, sound.Path));
        }

        public SKBitmap GetTexture(string name)
        {
            return Find(textures, name, "texture");
        }
        public SKBitmap GetFont(string name)
        {
            throw new NotImplementedException();
            //return fonts[name];
        }
        public Animation GetAnimation(string name)
        {
            return Find(animations, name, "animation");
        }

        // Scaled variants are cached rather than rebuilt, because each one decodes a bitmap of
        // its own: without this, every scene reload leaked one per scaled entity.
        public Animation GetAnimation(string name, Vec2 scaleSize)
        {
            var source = GetAnimation(name);
            var key = $"{name}@{scaleSize.X}x{scaleSize.Y}";

            if (!scaledAnimations.TryGetValue(key, out var scaled))
            {
                var stats = ScriptStats.Current;
                var began = stats?.Begin() ?? default;
                try { scaled = source.AsScaledAnimation(scaleSize); }
                finally { stats?.End(began, ScriptOperation.AssetDecode, key, count: 0); }
                scaledAnimations[key] = scaled;
            }

            return scaled;
        }

        public Sound GetSound(string name)
        {
            return Find(sounds, name, "sound");
        }

        private T Find<T>(Dictionary<string, T> assets, string name, string kind) =>
            retired || disposed
                ? throw new ObjectDisposedException(nameof(Assets),
                    $"Cannot find the {kind} '{name}': these assets have been released. An engine releases what "
                    + "LoadAssets returned when a host replaces the scene or disposes the engine, so call "
                    + "LoadAssets in every Initialize instead of keeping an earlier result.")
                : assets.TryGetValue(name, out var asset)
                ? asset
                : throw new AssetNotFoundException(
                    $"The manifest declares no {kind} named '{name}'.{Suggest.Hint(name, assets.Keys)}");

        private void LoadTexture(string name, string path)
        {
            var stats = ScriptStats.Current;
            var began = stats?.Begin() ?? default;
            try
            {
                using var stream = source.Open(path);
                var bitmap = SKBitmap.Decode(stream)
                    ?? throw new FailedToLoadTextureException($"Failed to load texture {name} from {path}");
                textures.Add(name, bitmap);
            }
            finally { stats?.End(began, ScriptOperation.AssetDecode, name); }
        }

        private void LoadAnimation(AnimationEntry entry)
        {
            if (!textures.TryGetValue(entry.Texture, out var texture))
                throw new InvalidDataException(
                    $"Animation '{entry.Name}' needs texture '{entry.Texture}', which the manifest does not declare. "
                    + $"Declared textures: {string.Join(", ", textures.Keys)}.");

            animations.Add(entry.Name, new Animation(texture, entry.Frames, entry.FrameDelayMs));
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;

            foreach (var scaled in scaledAnimations.Values)
                scaled.Dispose();
            scaledAnimations.Clear();

            foreach (var texture in textures.Values)
                texture.Dispose();
            textures.Clear();

            animations.Clear();
            sounds.Clear();

            GC.SuppressFinalize(this);
        }
    }
}
