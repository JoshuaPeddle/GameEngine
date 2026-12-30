using System.Collections;
using System.Diagnostics;

namespace GameEngine.Core;

// What GetEntities hands out while stats are kept: the same live list, counting the walks over it.
internal sealed class WatchedEntities(ScriptStats stats, List<Entity> entities, string caller, int line)
    : IReadOnlyList<Entity>, IList<Entity>
{
    private int indexedReads;
    private int indexedFrame;
    private long indexingBegan;

    public bool Matches(List<Entity> otherEntities, string otherCaller, int otherLine) =>
        line == otherLine && entities == otherEntities && caller == otherCaller;

    public int Count => entities.Count;
    public bool IsReadOnly => true;

    // A loop over an index is a walk once it has read as many entities as there are.
    public Entity this[int index]
    {
        get
        {
            var entity = entities[index];
            if (indexedFrame != stats.FrameNumber) (indexedFrame, indexedReads) = (stats.FrameNumber, 0);
            if (indexedReads == 0) indexingBegan = Stopwatch.GetTimestamp();
            if (++indexedReads < entities.Count) return entity;
            stats.Walked(caller, line, indexedReads, indexingBegan);
            indexedReads = 0;
            return entity;
        }
        set => throw new NotSupportedException();
    }

    public IEnumerator<Entity> GetEnumerator()
    {
        long began = Stopwatch.GetTimestamp();
        long visited = 0;
        try
        {
            foreach (var entity in entities)
            {
                visited++;
                yield return entity;
            }
        }
        finally { stats.Walked(caller, line, visited, began); }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Contains(Entity item) => IndexOf(item) >= 0;

    public int IndexOf(Entity item)
    {
        long began = Stopwatch.GetTimestamp();
        int index = entities.IndexOf(item);
        stats.Walked(caller, line, entities.Count, began);
        return index;
    }

    public void CopyTo(Entity[] array, int arrayIndex)
    {
        long began = Stopwatch.GetTimestamp();
        entities.CopyTo(array, arrayIndex);
        stats.Walked(caller, line, entities.Count, began);
    }

    public void Add(Entity item) => throw new NotSupportedException();
    public void Insert(int index, Entity item) => throw new NotSupportedException();
    public bool Remove(Entity item) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
}
