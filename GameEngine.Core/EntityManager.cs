using GameEngine.Core.Components;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace GameEngine.Core
{
    public partial class EntityManager
    {
        /// <summary>Tag the renderer looks for when picking the active camera.</summary>
        private const string CameraTag = "camera";

        private readonly List<Entity> entities = [];
        private readonly List<Entity> entitiesToAdd = [];
        private readonly List<Entity> inactiveBuffer = [];
        private readonly Dictionary<Type, ComponentIndex> componentIndexes = [];
        private readonly Dictionary<int, Entity> entitiesById = [];

        private int nextEntityId;

        // A list handed to game code is never written to again: a scene may add or remove
        // components while walking one, so a change makes the next query build a new list.
        private sealed class CachedQuery<T>(ComponentIndex first, ComponentIndex second)
        {
            private int firstVersion = -1;
            private int secondVersion = -1;

            public ComponentIndex First => first;
            public List<T> Items { get; private set; } = [];
            public bool IsCurrent => firstVersion == first.Version && secondVersion == second.Version;

            public List<T> Store(List<T> items)
            {
                firstVersion = first.Version;
                secondVersion = second.Version;
                return Items = items;
            }
        }

        // One of these exists for each tag a live entity has, and for no other, so a tag nobody has
        // is answered without a search and without being remembered.
        private sealed class TagIndex
        {
            public int Count;
            public Entity? First;
            public List<Entity>? Items;
        }

        private readonly Dictionary<Type, object> cachedEntityLists = [];
        private readonly Dictionary<Type, object> cachedTupleLists = [];
        private readonly Dictionary<Type, object> cachedTuple2Lists = [];
        private readonly Dictionary<string, TagIndex> liveTags = [];

        private readonly List<SpriteBatch> _spriteBatches = [];

        public SpriteBatch CreateSpriteBatch(SkiaSharp.SKImage texture, int capacity,
            int layer = 0, SpriteBlend blend = SpriteBlend.Normal)
        {
            var batch = new SpriteBatch(texture, capacity, layer, blend);
            _spriteBatches.Add(batch);
            return batch;
        }

        public bool RemoveSpriteBatch(SpriteBatch batch) => _spriteBatches.Remove(batch);

        public EntityManager() { }

        public void Update()
        {
            if (entitiesToAdd.Count > 0)
            {
                foreach (var entity in entitiesToAdd)
                {
                    entities.Add(entity);
                    entity.State = EntityState.Live;
                    AddTag(entity.Tag);
                    foreach (var component in entity.ComponentEntries)
                        AddToIndex(component.Key, entity);
                }
                entitiesToAdd.Clear();
            }

            inactiveBuffer.Clear();
            foreach (var e in entities)
            {
                if (!e.Active)
                    inactiveBuffer.Add(e);
            }

            if (inactiveBuffer.Count == 0)
                return;

            foreach (var entity in inactiveBuffer)
            {
                entitiesById.Remove(entity.Id);
                entity.State = EntityState.Detached;
                RemoveTag(entity.Tag);
                foreach (var component in entity.ComponentEntries)
                    RemoveFromIndex(component.Key, entity);
            }

            CompactActiveEntities();
        }

        internal ComponentIndex IndexFor(Type componentType)
        {
            if (!componentIndexes.TryGetValue(componentType, out var index))
            {
                index = new ComponentIndex();
                componentIndexes[componentType] = index;
            }

            return index;
        }

        private void AddToIndex(Type componentType, Entity entity)
        {
            var index = IndexFor(componentType);
            index.Entities.Add(entity);
            index.Version++;
        }

        // A set hands out freed slots in reverse, so an emptied one is cleared to make the
        // next entities enumerate in the order they were added.
        private void RemoveFromIndex(Type componentType, Entity entity)
        {
            if (!componentIndexes.TryGetValue(componentType, out var index) || !index.Entities.Remove(entity))
                return;

            if (index.Entities.Count == 0)
                index.Entities.Clear();
            index.Version++;
        }

        private void CompactActiveEntities()
        {
            int write = 0;
            for (int read = 0; read < entities.Count; read++)
            {
                if (entities[read].Active)
                    entities[write++] = entities[read];
            }

            entities.RemoveRange(write, entities.Count - write);
        }

        public Entity CreateEntity(string tag)
        {
            Entity entity = new(nextEntityId++, tag, this);
            ScriptStats.Current?.Add(Metric.Created, 1);
            entitiesToAdd.Add(entity);
            entitiesById[entity.Id] = entity;
            return entity;
        }

        public IReadOnlyList<Entity> GetEntities(
            [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0)
        {
            return ScriptStats.Current?.Watch(entities, caller, line) ?? entities;
        }

        public Entity GetEntity(int id)
        {
            if (entitiesById.TryGetValue(id, out var entity))
                return entity;

            throw new EntityNotFoundException($"No entity with id {id}.");
        }

        public bool TryGetEntity(int id, [NotNullWhen(true)] out Entity? entity)
        {
            return entitiesById.TryGetValue(id, out entity);
        }

        public IReadOnlyList<Entity> GetEntitiesWith<T>(
            [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0) where T : Component
        {
            return GetCachedEntityList<T>(caller, line);
        }

        // The type says a tag is never null, but a level file or an older game can still supply
        // one. Such an entity lives normally and is only left out of the tag index.
        private void AddTag(string? tag)
        {
            if (tag == null)
                return;

            if (!liveTags.TryGetValue(tag, out var index))
                liveTags[tag] = index = new TagIndex();

            index.Count++;
            index.First = null;
            index.Items = null;
        }

        private void RemoveTag(string? tag)
        {
            if (tag == null)
                return;

            var index = liveTags[tag];
            if (--index.Count == 0)
                liveTags.Remove(tag);

            index.First = null;
            index.Items = null;
        }

        public Entity? GetEntityWithTag(string tag,
            [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0)
        {
            if (tag == null)
                return FindFirst(tag, caller, line);
            if (!liveTags.TryGetValue(tag, out var index))
            {
                ScriptStats.Current?.Missed(tag, caller, line);
                return null;
            }

            return index.First ??= FindFirst(tag, caller, line);
        }

        private Entity? FindFirst(string? tag, string caller, int line)
        {
            var stats = ScriptStats.Current;
            var began = stats?.Begin() ?? default;
            Entity? match = null;
            int visited = 0;
            while (match == null && visited < entities.Count)
            {
                var entity = entities[visited++];
                if (entity.Tag == tag)
                    match = entity;
            }

            stats?.End(began, ScriptOperation.TagSearch, tag, caller, line, visited: visited);
            return match;
        }

        /// <summary>The entity a scene cannot work without, or an error saying why it is not there.</summary>
        public Entity RequireEntityWithTag(string tag,
            [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0)
        {
            if (GetEntityWithTag(tag, caller, line) is { } entity)
                return entity;

            if (entitiesToAdd.Exists(pending => pending.Tag == tag))
                throw new EntityNotFoundException(
                    $"The entity tagged '{tag}' was created this frame and is not visible to queries until the frame ends. "
                    + "Keep the reference CreateEntity returned instead of looking it up.");

            throw new EntityNotFoundException(
                $"No entity is tagged '{tag}'.{Suggest.Hint(tag, entities.Select(candidate => candidate.Tag ?? string.Empty))}");
        }

        public IReadOnlyList<Entity> GetEntitiesWithTag(string tag,
            [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0)
        {
            if (!liveTags.TryGetValue(tag, out var index))
            {
                ScriptStats.Current?.Missed(tag, caller, line);
                return Array.Empty<Entity>();
            }

            return index.Items ??= CollectTagged(tag, index.Count, caller, line);
        }

        // Kept apart from the lookup above so that a cached answer stays a small, fast method.
        private List<Entity> CollectTagged(string tag, int count, string caller, int line)
        {
            var stats = ScriptStats.Current;
            var began = stats?.Begin() ?? default;
            var matches = new List<Entity>(count);
            foreach (var entity in entities)
            {
                if (entity.Tag == tag)
                    matches.Add(entity);
            }

            stats?.End(began, ScriptOperation.TagSearch, tag, caller, line, visited: entities.Count);
            return matches;
        }

        public IReadOnlyList<Entity> GetEntitiesWithComponent<T>(
            [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0) where T : Component
        {
            return GetCachedEntityList<T>(caller, line);
        }

        public IReadOnlyList<(Entity, T)> GetEntitiesWithComponents<T>(
            [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0) where T : Component
        {
            var cache = CacheFor<(Entity, T)>(cachedTupleLists, typeof(T), typeof(T), typeof(T));
            return cache.IsCurrent ? cache.Items : Rebuild(cache, caller, line);
        }

        private static List<(Entity, T)> Rebuild<T>(CachedQuery<(Entity, T)> cache, string caller, int line) where T : Component
        {
            using var _ = Rebuilding<T>(cache.First, caller, line);
            var rebuilt = new List<(Entity, T)>(cache.First.Entities.Count);
            Collect(cache.First, rebuilt);
            return cache.Store(rebuilt);
        }

        private CachedQuery<T> CacheFor<T>(Dictionary<Type, object> caches, Type key, Type first, Type second)
        {
            if (caches.TryGetValue(key, out var cached))
                return (CachedQuery<T>)cached;

            var created = new CachedQuery<T>(IndexFor(first), IndexFor(second));
            caches[key] = created;
            return created;
        }

        internal static void Collect<T>(ComponentIndex index, List<(Entity, T)> matches) where T : Component
        {
            foreach (var entity in index.Entities)
            {
                if (entity.TryPeek<T>(out var component))
                    matches.Add((entity, component));
            }
        }

        internal static void Collect<T1, T2>(ComponentIndex index, List<(Entity, T1, T2)> matches)
            where T1 : Component where T2 : Component
        {
            foreach (var entity in index.Entities)
            {
                if (entity.TryPeek<T2>(out var second) && entity.TryPeek<T1>(out var first))
                    matches.Add((entity, first, second));
            }
        }

        public IReadOnlyList<(Entity, T1, T2)> GetEntitiesWithComponents<T1, T2>(
            [CallerMemberName] string caller = "", [CallerLineNumber] int line = 0)
            where T1 : Component where T2 : Component
        {
            var cache = CacheFor<(Entity, T1, T2)>(cachedTuple2Lists, typeof((T1, T2)), typeof(T1), typeof(T2));
            return cache.IsCurrent ? cache.Items : Rebuild(cache, caller, line);
        }

        private static List<(Entity, T1, T2)> Rebuild<T1, T2>(CachedQuery<(Entity, T1, T2)> cache, string caller, int line)
            where T1 : Component where T2 : Component
        {
            using var _ = Rebuilding<T1>(cache.First, caller, line);
            var rebuilt = new List<(Entity, T1, T2)>(cache.First.Entities.Count);
            Collect(cache.First, rebuilt);
            return cache.Store(rebuilt);
        }

        public void Clear()
        {
            foreach (var entity in entities)
                entity.State = EntityState.Detached;
            foreach (var entity in entitiesToAdd)
                entity.State = EntityState.Detached;

            _spriteBatches.Clear();
            entities.Clear();
            entitiesToAdd.Clear();
            entitiesById.Clear();
            componentIndexes.Clear();
            ClearCaches();
        }

        // Replacing a component changes what a cached tuple holds even though the component
        // set is unchanged, so every add invalidates — a set membership test is not enough.
        internal void ComponentAdded(Type componentType, Entity entity)
        {
            if (entity.State != EntityState.Live)
                return;

            ScriptStats.Current?.Add(Metric.ComponentChanges, 1);
            AddToIndex(componentType, entity);
        }

        internal void ComponentRemoved(Type componentType, Entity entity)
        {
            if (entity.State != EntityState.Live)
                return;

            ScriptStats.Current?.Add(Metric.ComponentChanges, 1);
            RemoveFromIndex(componentType, entity);
        }

        internal void TagChanged(Entity entity, string previous)
        {
            if (entity.State != EntityState.Live)
                return;

            RemoveTag(previous);
            AddTag(entity.Tag);
        }

        private IReadOnlyList<Entity> GetCachedEntityList<T>(string caller, int line) where T : Component
        {
            var cache = CacheFor<Entity>(cachedEntityLists, typeof(T), typeof(T), typeof(T));
            return cache.IsCurrent ? cache.Items : Rebuild<T>(cache, caller, line);
        }

        private static List<Entity> Rebuild<T>(CachedQuery<Entity> cache, string caller, int line) where T : Component
        {
            using var _ = Rebuilding<T>(cache.First, caller, line);
            return cache.Store([.. cache.First.Entities]);
        }

        private static QueryRebuild Rebuilding<T>(ComponentIndex index, string caller, int line) =>
            ScriptStats.Current is { } stats
                ? new QueryRebuild(stats, stats.Begin(), typeof(T).Name, index.Entities.Count, caller, line)
                : default;

        private readonly struct QueryRebuild(
            ScriptStats? stats, OperationStart began, string component, int visited, string caller, int line) : IDisposable
        {
            public void Dispose() =>
                stats?.End(began, ScriptOperation.QueryRebuild, component, caller, line, visited: visited);
        }

        private void ClearCaches()
        {
            cachedEntityLists.Clear();
            cachedTupleLists.Clear();
            cachedTuple2Lists.Clear();
            liveTags.Clear();
        }

        // A camera entity is not required to carry a CTransform (none of the demo scenes give it
        // one), so it has to be found through its own component set rather than while walking the
        // transforms. The entity tagged "camera" wins, as in the legacy renderer. Any other camera
        // is a fallback, so untagged setups still render through one.
        internal CCamera? ActiveCamera
        {
            get
            {
                if (!componentIndexes.TryGetValue(typeof(CCamera), out var cameras))
                    return null;

                CCamera? any = null;
                foreach (var entity in cameras.Entities)
                {
                    if (!entity.TryPeek<CCamera>(out var camera))
                        continue;
                    if (entity.Tag == CameraTag)
                        return camera;
                    any ??= camera;
                }

                return any;
            }
        }

        /// Fill <paramref name="buffer"/> with all renderable entity state.
        /// Called on the engine thread after Update() so all deferred adds/removes are applied.
        /// The buffer is reused frame to frame, so this allocates nothing once its backing
        /// array has grown to fit the scene.
        public void BuildRenderSnapshot(RenderSnapshot buffer) => BuildRenderSnapshot(buffer, null);

        public void BuildRenderSnapshot(RenderSnapshot buffer, Systems.ParticleSystem? particles)
        {
            buffer.Reset(entities.Count);

            if (ActiveCamera is { } camera)
                buffer.SetCamera(new RenderSnapshot.CameraData(camera));

            bool anyNonDefaultLayer = false;

            foreach (var entity in entities)
            {
                if (!entity.TryPeek<CTransform>(out var transform))
                    continue;

                if (transform.Layer != 0)
                    anyNonDefaultLayer = true;

                if (entity.TryPeek<CLight>(out var light) && light.Strength > 0 && light.Radius > 0)
                    buffer.AddLight(new(entity.Id, entity.Center, (float)light.Radius, light.Color, (float)Math.Min(light.Strength, 1), (float)Math.Clamp(light.Flicker, 0, 1), light.CastsShadows));

                RenderSnapshot.AnimationData? animData = null;
                if (entity.TryPeek<CAnimation>(out var anim))
                    animData = new RenderSnapshot.AnimationData(anim);

                RenderSnapshot.TextData? textData = null;
                if (entity.TryPeek<CText>(out var text))
                    textData = new RenderSnapshot.TextData(text);

                RenderSnapshot.BoundingBoxData? bboxData = null;
                if (entity.TryPeek<CBoundingBox>(out var bbox))
                    bboxData = new RenderSnapshot.BoundingBoxData(bbox);

                buffer.Add(new RenderSnapshot.Entry(
                    entity.Id,
                    entity.Tag,
                    transform.Layer,
                    new RenderSnapshot.TransformData(transform),
                    animData,
                    textData,
                    bboxData
                ));
            }

            if (anyNonDefaultLayer)
                buffer.SortByLayer();

            foreach (var batch in _spriteBatches) batch.CopyTo(buffer);
            particles?.CopyTo(buffer);
            buffer.SortAtlasBatches();
        }
    }
}
