using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GameEngine.Core
{
    // The signatures from before queries recorded who asked. New code never binds to them; they
    // keep a game that was compiled earlier, or that uses a query as a delegate, working.
    public partial class EntityManager
    {
        private const int Superseded = -1;

        [OverloadResolutionPriority(Superseded), EditorBrowsable(EditorBrowsableState.Never)]
        public IReadOnlyList<Entity> GetEntities() => GetEntities("", 0);

        [OverloadResolutionPriority(Superseded), EditorBrowsable(EditorBrowsableState.Never)]
        public Entity? GetEntityWithTag(string tag) => GetEntityWithTag(tag, "", 0);

        [OverloadResolutionPriority(Superseded), EditorBrowsable(EditorBrowsableState.Never)]
        public Entity RequireEntityWithTag(string tag) => RequireEntityWithTag(tag, "", 0);

        [OverloadResolutionPriority(Superseded), EditorBrowsable(EditorBrowsableState.Never)]
        public IReadOnlyList<Entity> GetEntitiesWithTag(string tag) => GetEntitiesWithTag(tag, "", 0);

        [OverloadResolutionPriority(Superseded), EditorBrowsable(EditorBrowsableState.Never)]
        public IReadOnlyList<Entity> GetEntitiesWith<T>() where T : Component => GetEntitiesWith<T>("", 0);

        [OverloadResolutionPriority(Superseded), EditorBrowsable(EditorBrowsableState.Never)]
        public IReadOnlyList<Entity> GetEntitiesWithComponent<T>() where T : Component =>
            GetEntitiesWithComponent<T>("", 0);

        [OverloadResolutionPriority(Superseded), EditorBrowsable(EditorBrowsableState.Never)]
        public IReadOnlyList<(Entity, T)> GetEntitiesWithComponents<T>() where T : Component =>
            GetEntitiesWithComponents<T>("", 0);

        [OverloadResolutionPriority(Superseded), EditorBrowsable(EditorBrowsableState.Never)]
        public IReadOnlyList<(Entity, T1, T2)> GetEntitiesWithComponents<T1, T2>()
            where T1 : Component where T2 : Component => GetEntitiesWithComponents<T1, T2>("", 0);
    }
}
