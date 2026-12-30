using System.Diagnostics;

namespace GameEngine.Core;

internal enum Metric
{
    Ticks,
    SelfTicks,
    Bytes,
    PauseTicks,
    CompileTicks,
    Calls,

    /// <summary>Times the clock was read for a scope opened or closed here, which is time measuring cannot leave out.</summary>
    Readings,
    Lookups,
    Created,
    ComponentChanges,
    EntityScans,
    EntitiesVisited,
    QueryRebuilds,
    AssetDecodes,
    FileReads,
    CollisionPairs,
    Contacts,
    Length
}

internal enum Cost
{
    Count,
    Ticks,
    Bytes,
    Visited,
    Misses,
    LoopTicks,

    /// <summary>Uses that asked again for something already asked for.</summary>
    Repeats,
    Length
}

internal readonly record struct OperationStart(int Depth, long Bytes, long Ticks);

internal readonly record struct LoopStart(long Serial, long Ticks);

public sealed partial class ScriptStats
{
    private static readonly double SecondsPerTick = 1.0 / Stopwatch.Frequency;

    private record struct OpenScope(int Scope, long Serial, long Bytes, long PauseTicks, long CompileTicks, long Ticks, bool Runs, long Excluded = 0);

    // The boxes of the frame that tested the most pairs, which is the one worth explaining.
    private readonly record struct Crowd(long Pairs, int Colliders, double Largest, double NextLargest, double Average, string LargestTag);

    private sealed class Scope(int parent, object key, ScriptScopeKind kind)
    {
        public int Parent => parent;
        public ScriptScopeKind Kind => kind;

        public string Name { get; } = key switch
        {
            Type type when kind == ScriptScopeKind.Scene => $"{type.Name}.Update",
            Type type => type.Name,
            _ => key.ToString() ?? string.Empty
        };

        public bool Matches(int otherParent, object otherKey, ScriptScopeKind otherKind) =>
            parent == otherParent && kind == otherKind
            && (ReferenceEquals(key, otherKey) || (key is string name && otherKey is string other && name == other));
    }

    private sealed class Operation(int scope, ScriptOperation kind, string caller, int line)
    {
        public int Scope => scope;
        public ScriptOperation Kind => kind;
        public string? Method => caller.Length == 0 ? null : caller;
        public int? Line => line == 0 ? null : line;

        /// <summary>The tag, component, asset or file last asked for.</summary>
        public string? Detail { get; set; }

        private const int MostRemembered = 512;
        private readonly HashSet<string> asked = [];
        private int lastFrame;

        // A query is cached, so asking twice in one frame means the answer was thrown away between.
        // A file or an image is not, so asking again at any time repeats the work.
        public bool HasSeen(string detail, int frame)
        {
            if (kind is not (ScriptOperation.AssetDecode or ScriptOperation.FileRead) && frame != lastFrame) asked.Clear();
            (Detail, lastFrame) = (detail, frame);
            return asked.Contains(detail) || (asked.Count < MostRemembered && !asked.Add(detail));
        }

        public bool Matches(int otherScope, ScriptOperation otherKind, string otherCaller, int otherLine) =>
            line == otherLine && scope == otherScope && kind == otherKind && caller == otherCaller;
    }

    // One row of counters per scope and per operation. Rows are added as scopes are first seen,
    // so once a scene has settled a frame is recorded without allocating.
    private sealed class Recording
    {
        private long[] scopeValues = [];
        private long[] operationValues = [];
        private readonly long[] totals = new long[(int)Metric.Length];

        public int Number;
        public double SimulatedSeconds;

        /// <summary>The frame as a whole. Counts here are what game code asked for.</summary>
        public ReadOnlySpan<long> Totals => totals;

        /// <summary>Time in game logic, without what .NET spent compiling it.</summary>
        public long WorkTicks => totals[(int)Metric.Ticks];

        public Span<long> Scope(int index) => Row(ref scopeValues, index, (int)Metric.Length);

        public Span<long> Operation(int index) => Row(ref operationValues, index, (int)Cost.Length);

        public void Clear()
        {
            Array.Clear(scopeValues);
            Array.Clear(operationValues);
            Array.Clear(totals);
        }

        // Turns what was read at each scope's edges into what each scope did itself. A child is
        // always added after its parent, so one pass is enough.
        public void Summarize(List<Scope> scopes, List<Operation> operations)
        {
            for (int i = 0; i < operations.Count; i++)
            {
                var used = Operation(i);
                var scope = Scope(operations[i].Scope);
                long count = used[(int)Cost.Count];
                scope[(int)Metric.EntitiesVisited] += used[(int)Cost.Visited];
                switch (operations[i].Kind)
                {
                    case ScriptOperation.TagSearch or ScriptOperation.EntityWalk: scope[(int)Metric.EntityScans] += count; break;
                    case ScriptOperation.QueryRebuild: scope[(int)Metric.QueryRebuilds] += count; break;
                    case ScriptOperation.AssetDecode: scope[(int)Metric.AssetDecodes] += count; break;
                    case ScriptOperation.FileRead: scope[(int)Metric.FileReads] += count; break;
                }
            }

            for (int i = 0; i < scopes.Count; i++)
            {
                var values = Scope(i);
                values[(int)Metric.Ticks] = Math.Max(0, values[(int)Metric.Ticks] - values[(int)Metric.CompileTicks]);
                values[(int)Metric.SelfTicks] = values[(int)Metric.Ticks] - values[(int)Metric.PauseTicks];
                int parent = scopes[i].Parent;
                if (parent < 0)
                {
                    totals[(int)Metric.Ticks] += values[(int)Metric.Ticks];
                    totals[(int)Metric.PauseTicks] += values[(int)Metric.PauseTicks];
                    totals[(int)Metric.CompileTicks] += values[(int)Metric.CompileTicks];
                    continue;
                }

                var outer = Scope(parent);
                outer[(int)Metric.SelfTicks] -= values[(int)Metric.SelfTicks];
                outer[(int)Metric.Bytes] -= values[(int)Metric.Bytes];
            }

            for (int i = 0; i < scopes.Count; i++)
            {
                var values = Scope(i);
                totals[(int)Metric.CollisionPairs] += values[(int)Metric.CollisionPairs];
                totals[(int)Metric.Contacts] += values[(int)Metric.Contacts];
                if (scopes[i].Kind is ScriptScopeKind.EngineSystem or ScriptScopeKind.EngineWork) continue;
                totals[(int)Metric.Bytes] += values[(int)Metric.Bytes];
                for (int metric = (int)Metric.Lookups; metric < (int)Metric.CollisionPairs; metric++)
                    totals[metric] += values[metric];
            }
        }

        public void Add(Recording other)
        {
            Match(other);
            for (int i = 0; i < other.scopeValues.Length; i++) scopeValues[i] += other.scopeValues[i];
            for (int i = 0; i < other.operationValues.Length; i++) operationValues[i] += other.operationValues[i];
            for (int i = 0; i < totals.Length; i++) totals[i] += other.totals[i];
        }

        public void TakeLargest(Recording other)
        {
            Match(other);
            for (int i = 0; i < other.scopeValues.Length; i++) scopeValues[i] = Math.Max(scopeValues[i], other.scopeValues[i]);
            for (int i = 0; i < other.operationValues.Length; i++) operationValues[i] = Math.Max(operationValues[i], other.operationValues[i]);
            for (int i = 0; i < totals.Length; i++) totals[i] = Math.Max(totals[i], other.totals[i]);
        }

        private void Match(Recording other)
        {
            if (scopeValues.Length < other.scopeValues.Length) Array.Resize(ref scopeValues, other.scopeValues.Length);
            if (operationValues.Length < other.operationValues.Length) Array.Resize(ref operationValues, other.operationValues.Length);
        }

        private static Span<long> Row(ref long[] values, int index, int width)
        {
            if (values.Length < (index + 1) * width) Array.Resize(ref values, Math.Max(8, index + 1) * 2 * width);
            return values.AsSpan(index * width, width);
        }
    }
}
