using System.Runtime.InteropServices;

namespace GameEngine.Core
{
    // The live entities holding one component type, stamped so a query can tell whether the
    // types it asked about changed rather than whether anything in the world did.
    internal sealed class ComponentIndex
    {
        public readonly HashSet<Entity> Entities = [];
        public int Version;
    }

    // A query result an engine system keeps for itself. It refills one list in place, which
    // the lists handed to game code cannot do: a scene may still be walking the old one.
    internal sealed class ComponentQuery<T> where T : Component
    {
        private ComponentIndex? index;
        private int version;

        private readonly List<(Entity, T)> items = [];

        public ReadOnlySpan<(Entity Entity, T Component)> Items => CollectionsMarshal.AsSpan(items);

        public void Refresh(EntityManager entities)
        {
            var current = entities.IndexFor(typeof(T));
            if (current == index && current.Version == version)
                return;

            index = current;
            version = current.Version;
            items.Clear();
            EntityManager.Collect(current, items);
        }
    }

    internal sealed class ComponentQuery<T1, T2> where T1 : Component where T2 : Component
    {
        private ComponentIndex? first;
        private ComponentIndex? second;
        private int firstVersion;
        private int secondVersion;

        private readonly List<(Entity, T1, T2)> items = [];

        public ReadOnlySpan<(Entity Entity, T1 First, T2 Second)> Items => CollectionsMarshal.AsSpan(items);

        public void Refresh(EntityManager entities)
        {
            var currentFirst = entities.IndexFor(typeof(T1));
            var currentSecond = entities.IndexFor(typeof(T2));
            if (currentFirst == first && currentFirst.Version == firstVersion
                && currentSecond == second && currentSecond.Version == secondVersion)
                return;

            first = currentFirst;
            firstVersion = currentFirst.Version;
            second = currentSecond;
            secondVersion = currentSecond.Version;
            items.Clear();
            EntityManager.Collect(currentFirst, items);
        }
    }
}
