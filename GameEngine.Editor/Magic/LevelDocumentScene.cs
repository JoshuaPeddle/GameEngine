using System;
using System.Collections.Generic;
using GameEngine.Core;
using GameEngine.Core.Systems;
using GameEngine.Core.Utils;

namespace GameEngine.Editor.Magic
{
    /// <summary>
    /// Previews the level document the author is editing, rather than a compiled scene. Every
    /// entity it creates comes from a document entry, and it remembers which, so a click in the
    /// viewport selects the row that produced it. An entity the running simulation spawns later
    /// has no document identity and maps to nothing.
    /// </summary>
    public sealed class LevelDocumentScene : Scene
    {
        private readonly LevelFile _level;
        private readonly IReadOnlyList<Guid> _documentIds;
        private readonly Func<Assets> _assets;
        private volatile IReadOnlyDictionary<int, Guid> _runtimeToDocument = new Dictionary<int, Guid>();

        public LevelDocumentScene(
            LevelFile level, IReadOnlyList<Guid> documentIds, Func<Assets> assets, (int Width, int Height)? size = null)
        {
            (VirtualWidth, VirtualHeight) = size ?? (1600, 1600);
            ArgumentNullException.ThrowIfNull(level);
            ArgumentNullException.ThrowIfNull(documentIds);
            ArgumentNullException.ThrowIfNull(assets);

            _level = level;
            _documentIds = documentIds;
            _assets = assets;
        }

        /// <summary>The pictures are read, so that the level can be shown in a moment.</summary>
        public bool IsPrepared { get; private set; }

        /// <summary>Reads the pictures the level is drawn with, on whichever thread has time for it.</summary>
        public void Prepare()
        {
            try
            {
                _assets();
            }
            catch (Exception)
            {
                // Showing the level runs into the same problem, and tells it.
            }

            IsPrepared = true;
        }

        public override int VirtualWidth { get; }

        public override int VirtualHeight { get; }

        public override void Initialize(
            EntityManager entityManager,
            InputManager inputManager,
            AudioSystem? audioPlayer,
            Action<Scene?> resetScene)
        {
            var runtimeToDocument = new Dictionary<int, Guid>();

            var loader = LevelManager.CreateLoader(_assets());
            loader.LoadLevel(_level, entityManager, inputManager, audioPlayer, (index, entity) =>
            {
                if (index < _documentIds.Count)
                    runtimeToDocument[entity.Id] = _documentIds[index];
            });

            // Published whole, because the paint thread reads it to place highlights.
            _runtimeToDocument = runtimeToDocument;
        }

        public Guid? DocumentIdOf(int runtimeEntityId) =>
            _runtimeToDocument.TryGetValue(runtimeEntityId, out var documentId) ? documentId : null;
    }
}
