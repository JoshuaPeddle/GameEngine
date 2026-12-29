using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace GameEngine.Core
{
    // An entity holds a handful of components and every system asks for them every frame, so
    // comparing a few type references costs less than hashing one. It also costs one small
    // array per entity where a dictionary costs two and a set of buckets.
    internal sealed class ComponentMap : IReadOnlyDictionary<Type, Component>
    {
        private const int InitialCapacity = 4;

        private KeyValuePair<Type, Component>[] entries = [];

        public int Count { get; private set; }

        public ReadOnlySpan<KeyValuePair<Type, Component>> Entries => entries.AsSpan(0, Count);

        public Component? Find(Type type)
        {
            var span = Entries;
            for (int i = 0; i < span.Length; i++)
            {
                if (ReferenceEquals(span[i].Key, type))
                    return span[i].Value;
            }

            return null;
        }

        public void Set(Type type, Component component)
        {
            var entry = new KeyValuePair<Type, Component>(type, component);
            int index = IndexOf(type);
            if (index >= 0)
            {
                entries[index] = entry;
                return;
            }

            if (Count == entries.Length)
                Array.Resize(ref entries, Math.Max(InitialCapacity, entries.Length * 2));
            entries[Count++] = entry;
        }

        public bool Remove(Type type)
        {
            int index = IndexOf(type);
            if (index < 0)
                return false;

            Count--;
            Array.Copy(entries, index + 1, entries, index, Count - index);
            entries[Count] = default;
            return true;
        }

        private int IndexOf(Type type)
        {
            for (int i = 0; i < Count; i++)
            {
                if (ReferenceEquals(entries[i].Key, type))
                    return i;
            }

            return -1;
        }

        public Component this[Type key] =>
            Find(key) ?? throw new KeyNotFoundException($"No component of type {key}.");

        public IEnumerable<Type> Keys => this.Select(entry => entry.Key);

        public IEnumerable<Component> Values => this.Select(entry => entry.Value);

        public bool ContainsKey(Type key) => Find(key) != null;

        public bool TryGetValue(Type key, [MaybeNullWhen(false)] out Component value)
        {
            value = Find(key);
            return value != null;
        }

        public IEnumerator<KeyValuePair<Type, Component>> GetEnumerator()
        {
            for (int i = 0; i < Count; i++)
                yield return entries[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
