using GameEngine.Core.Systems;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace GameEngine.Core
{
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)]
    public abstract class Scene
    {
        private bool? hasCustomUpdate;
        public virtual FrameActivity FrameActivity =>
            (hasCustomUpdate ??= GetType().GetMethod(nameof(Update), [typeof(EntityManager), typeof(SystemContainer), typeof(double)])?.DeclaringType != typeof(Scene))
                ? FrameActivity.Active : FrameActivity.Idle;

        public Engine? Engine { get; internal set; }

        protected IAssetSource AssetSource => Engine?.AssetSource
            ?? throw new InvalidOperationException(
                $"{GetType().Name} has no engine yet; assets are only available from Initialize onwards.");

        protected EntityManager Entities => Running.EntityManager;
        protected InputManager Input => Running.InputManager;
        protected AudioSystem? Audio => Running.Systems.TryGet<AudioSystem>();

        /// <summary>What the game keeps for its player: <c>Saves.Write("progress", json)</c>.</summary>
        protected Saves Saves => Running.Saves;

        private Engine Running => Engine
            ?? throw new InvalidOperationException(
                $"{GetType().Name} has no engine yet; this is only available from Initialize onwards.");

        /// <summary>
        /// The assets a manifest names, decoded once and shared by every scene the game moves
        /// through. The engine owns them, so do not dispose them. Call this in every Initialize
        /// rather than keeping a result across them: a host that replaces the scene or disposes the
        /// engine releases them.
        /// </summary>
        protected Assets LoadAssets(string manifestPath = AssetManifest.DefaultFileName) =>
            Running.LoadAssets(manifestPath);

        /// <summary>
        /// Names the rest of the enclosing block in a script report, after the method it is in:
        /// <c>using var _ = Measure();</c> It does nothing until the engine keeps script stats.
        /// </summary>
        protected ScriptMeasurement Measure([CallerMemberName] string name = "") =>
            Engine?.ScriptStats?.Measure(name) ?? default;

        /// <summary>
        /// Moves the game to another scene before the next frame. Does nothing once this scene is
        /// being unloaded or has been replaced, so neither Unload nor a late callback can interrupt
        /// the scene that follows it.
        /// </summary>
        protected void ChangeScene(Scene scene) => Running.ContinueWith(scene, from: this);

        public virtual int VirtualWidth => 1600;
        public virtual int VirtualHeight => 1600;

        public abstract void Initialize(EntityManager entityManager, InputManager inputManager, AudioSystem? audioPlayer, Action<Scene?> ResetScene);
        public virtual void Update(EntityManager entityManager, SystemContainer systems, double deltaSeconds) { }

        /// <summary>
        /// Runs once when an initialized scene is replaced, reset or its engine is disposed.
        /// Undo here what outlives the scene, such as a subscription to an event it does not own.
        /// </summary>
        public virtual void Unload() { }
    }
}
