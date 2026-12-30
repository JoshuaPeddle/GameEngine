using System.Diagnostics;
using System.Runtime.CompilerServices;
using GameEngine.Core.Components;

namespace GameEngine.Core;

public sealed record ScriptStatsOptions
{
    /// <summary>
    /// Seconds of game logic a frame may take before it counts as slow. When null it is half of
    /// <see cref="Engine.FixedTimeStep"/>, which leaves the other half for drawing.
    /// </summary>
    public double? BudgetSeconds { get; init; }

    /// <summary>How many of the slowest frames to keep in full.</summary>
    public int WorstFrames { get; init; } = 5;

    /// <summary>
    /// Told about a slow frame as it ends, at most once per simulated second. It runs on the
    /// engine thread, so keep it short. If it throws, the engine faults as it does for a scene.
    /// </summary>
    public Action<ScriptFrame>? OnSlowFrame { get; init; }
}

/// <summary>Ends a measured stretch of game code when disposed.</summary>
public readonly struct ScriptMeasurement : IDisposable
{
    private readonly ScriptStats? stats;
    private readonly int depth;
    private readonly long serial;

    internal ScriptMeasurement(ScriptStats stats, int depth, long serial) =>
        (this.stats, this.depth, this.serial) = (stats, depth, serial);

    public void Dispose() => stats?.EndMeasurement(depth, serial);
}

/// <summary>
/// Times game logic and counts the costly things it asks of the engine, frame by frame. Get one
/// from <see cref="Engine.StartScriptStats"/>. It only observes: nothing is skipped or delayed.
/// </summary>
public sealed partial class ScriptStats
{
    private const int MaxScopes = 256;
    private const int MaxOperations = 512;
    private const double SecondsBetweenNotices = 1;

    private static int running;

    // Read on every component lookup, so it is a plain static the JIT can test in one load.
    internal static bool Counting;

    [ThreadStatic] internal static long Lookups;
    [ThreadStatic] private static ScriptStats? attached;

    /// <summary>The stats of the engine running game code on this thread, if any are being kept.</summary>
    internal static ScriptStats? Current => Counting ? attached : null;

    private readonly Engine engine;
    private readonly object frameLock;
    private readonly ScriptStatsOptions options;

    private readonly List<Scope> scopes = [];
    private readonly List<Operation> operations = [];
    private readonly List<WatchedEntities> watched = [];
    private OpenScope[] open = new OpenScope[16];
    private int depth;
    private int operationDepth;
    private long lookupsCharged;
    private long ownBytes;
    private long ownTicks;
    private long serial;
    private long clockTicks;
    private long clockReadings;

    private Recording frame = new();
    private Recording total = new();
    private Recording peak = new();
    private Recording slow = new();
    private readonly List<Recording> worst = [];
    private Crowd crowd;
    private int frames;
    private int slowFrames;
    private long worstTicks;
    private double simulatedSeconds;
    private double nextNotice;
    private Type? scene;

    internal ScriptStats(Engine engine, object frameLock, ScriptStatsOptions options)
    {
        if (options.BudgetSeconds is { } budget && !(double.IsFinite(budget) && budget > 0))
            throw new ArgumentOutOfRangeException(nameof(options), budget, "BudgetSeconds must be a positive number of seconds.");
        ArgumentOutOfRangeException.ThrowIfNegative(options.WorstFrames);

        this.engine = engine;
        this.frameLock = frameLock;
        this.options = options;
        Interlocked.Increment(ref running);
        Counting = true;
    }

    internal static void Release()
    {
        if (Interlocked.Decrement(ref running) == 0)
            Counting = false;
    }

    public double BudgetSeconds => options.BudgetSeconds ?? engine.FixedTimeStep / 2;

    /// <summary>What the frames measured so far add up to. Safe to call from any thread.</summary>
    public ScriptReport CreateReport()
    {
        lock (frameLock) return BuildReport();
    }

    /// <summary>Forgets every frame measured so far and keeps measuring.</summary>
    public void Reset()
    {
        lock (frameLock)
        {
            total.Clear();
            peak.Clear();
            slow.Clear();
            worst.Clear();
            crowd = default;
            frames = slowFrames = 0;
            worstTicks = 0;
            simulatedSeconds = nextNotice = 0;
        }
    }

    /// <summary>
    /// Times the rest of the enclosing block under the name of the method it is in, or a name of
    /// your own: <c>using var _ = Measure();</c>
    /// </summary>
    public ScriptMeasurement Measure([CallerMemberName] string name = "")
    {
        if (attached != this) return default;
        return new ScriptMeasurement(this, Enter(name, ScriptScopeKind.Measured), serial);
    }

    // One kept past the end of its scope, as an iterator can, is already closed. What is open at
    // that depth by then belongs to someone else.
    internal void EndMeasurement(int target, long opened)
    {
        if (attached == this && depth > target && open[target].Serial == opened) ExitTo(target);
    }

    internal void Attach()
    {
        attached = this;
        depth = operationDepth = 0;
        lookupsCharged = Lookups;
    }

    internal void Detach() => attached = null;

    internal void DiscardFrame() => frame.Clear();

    /// <summary>Opens a scope and returns how deep the stack was, which is what closes it again.</summary>
    internal int Enter(object key, ScriptScopeKind kind)
    {
        long entered = Stopwatch.GetTimestamp();
        int parent = CurrentScope;
        int scope = FindScope(parent, key, kind);
        ChargeLookups(parent);
        if (depth == open.Length) Array.Resize(ref open, depth * 2);
        long bytes = Bytes(), pause = PauseTicks(), compile = CompileTicks();
        long now = Stopwatch.GetTimestamp();
        if ((++serial & 63) == 0)
        {
            long again = Stopwatch.GetTimestamp();
            clockTicks += again - now;
            clockReadings++;
            now = again;
        }

        ownTicks += now - entered;
        bool runs = scope != parent || (scope >= 0 && scopes[scope].Matches(scopes[scope].Parent, key, kind));
        open[depth] = new OpenScope(scope, serial, bytes, pause, compile, now - ownTicks, runs);
        return depth++;
    }

    internal void EnterSystem(ISystem system)
    {
        var type = system.GetType();
        Enter(type, type.Assembly == typeof(ScriptStats).Assembly ? ScriptScopeKind.EngineSystem : ScriptScopeKind.System);
    }

    private void Exit()
    {
        long now = Stopwatch.GetTimestamp();
        Close(open[--depth], now - ownTicks);
        ownTicks += Stopwatch.GetTimestamp() - now;
    }

    private void Close(OpenScope ended, long now)
    {
        operationDepth = 0;
        ChargeLookups(ended.Scope);
        Add(Metric.Readings, 1);
        if (ended.Scope < 0) return;
        frame.Scope(ended.Scope)[(int)Metric.Readings]++;
        if (ended.Runs) frame.Scope(ended.Scope)[(int)Metric.Calls]++;
        if (ended.Scope == CurrentScope) return;

        long pause = PauseTicks() - ended.PauseTicks, compile = CompileTicks() - ended.CompileTicks;
        var values = frame.Scope(ended.Scope);
        values[(int)Metric.Ticks] += now - ended.Ticks;
        values[(int)Metric.Bytes] += Bytes() - ended.Bytes;
        values[(int)Metric.PauseTicks] += pause;
        values[(int)Metric.CompileTicks] += compile;
        Exclude(now - ended.Ticks - pause - compile);
    }

    // Time the open scope is not charged for as its own code: an inner scope's, or an operation's.
    private void Exclude(long ticks)
    {
        if (depth > 0) open[depth - 1].Excluded += ticks;
    }

    // Runs only while the open scope's own code does, as its self time is reckoned.
    private long OwnCodeClock() => Stopwatch.GetTimestamp() - ownTicks - PauseTicks() - CompileTicks() - open[depth - 1].Excluded;

    internal LoopStart StartLoop() => attached == this && depth > 0 ? new LoopStart(open[depth - 1].Serial, OwnCodeClock()) : default;

    internal void ExitTo(int target)
    {
        while (attached == this && depth > target) Exit();
    }

    internal void Add(Metric metric, long amount)
    {
        int scope = CurrentScope;
        if (scope >= 0) frame.Scope(scope)[(int)metric] += amount;
    }

    internal OperationStart Begin() =>
        new(operationDepth++, Bytes(), Stopwatch.GetTimestamp() - ownTicks);

    // Only the outermost operation is timed, so reading a file inside a decode is not paid for twice.
    internal void End(OperationStart start, ScriptOperation kind, string? detail, string caller = "", int line = 0,
        int count = 1, long visited = 0)
    {
        long ended = Stopwatch.GetTimestamp();
        long bytes = Bytes();
        operationDepth = start.Depth;
        if (CurrentScope < 0) return;

        int index = FindOperation(CurrentScope, kind, caller, line);
        if (index < 0) return;

        var values = frame.Operation(index);
        if (detail != null && operations[index].HasSeen(detail, frames)) values[(int)Cost.Repeats]++;
        ownBytes += GC.GetAllocatedBytesForCurrentThread() - ownBytes - bytes;
        values[(int)Cost.Count] += count;
        values[(int)Cost.Visited] += visited;
        if (start.Depth > 0) return;
        long ticks = ended - ownTicks - start.Ticks;
        values[(int)Cost.Ticks] += ticks;
        Exclude(ticks);
        values[(int)Cost.Bytes] += bytes - start.Bytes;
        ownTicks += Stopwatch.GetTimestamp() - ended;
    }

    // Asking for a tag nobody has costs nothing, but it is how a misspelled one shows itself.
    internal void Missed(string tag, string caller, int line)
    {
        if (CurrentScope < 0) return;
        int index = FindOperation(CurrentScope, ScriptOperation.TagSearch, caller, line);
        if (index < 0) return;
        operations[index].Detail = tag;
        frame.Operation(index)[(int)Cost.Misses]++;
    }

    // The source counts the file. Whoever parses it charges the time that takes to the same row.
    internal static Stream Read(string path, Func<string, Stream> open)
    {
        if (Current is not { } stats) return open(path);
        var began = stats.Begin();
        try { return open(path); }
        finally { stats.End(began, ScriptOperation.FileRead, path); }
    }

    internal static FileReading Reading() => Current is { } stats ? new FileReading(stats, stats.Begin()) : default;

    internal readonly struct FileReading(ScriptStats? stats, OperationStart began) : IDisposable
    {
        public void Dispose() => stats?.End(began, ScriptOperation.FileRead, detail: null, count: 0);
    }

    // The loop's time includes its body, so it is kept as evidence and never taken off the scope.
    internal void Walked(string caller, int line, long visited, LoopStart began)
    {
        if (attached != this || CurrentScope < 0) return;
        int index = FindOperation(CurrentScope, ScriptOperation.EntityWalk, caller, line);
        if (index < 0) return;
        var values = frame.Operation(index);
        values[(int)Cost.Count]++;
        values[(int)Cost.Visited] += visited;
        if (open[depth - 1].Serial == began.Serial) values[(int)Cost.LoopTicks] += OwnCodeClock() - began.Ticks;
    }

    internal void Collided(ReadOnlySpan<(Entity Entity, CBoundingBox Box, CTransform Transform)> colliders, long pairs, int contacts)
    {
        Add(Metric.CollisionPairs, pairs);
        Add(Metric.Contacts, contacts);
        if (pairs < crowd.Pairs) return;

        double sum = 0;
        double largest = -1;
        string tag = string.Empty;
        double nextLargest = -1;
        foreach (var (entity, box, _) in colliders)
        {
            double extent = Math.Max(box.Size.X, box.Size.Y);
            sum += extent;
            if (extent > largest) (nextLargest, largest, tag) = (largest, extent, entity.Tag);
            else if (extent > nextLargest) nextLargest = extent;
        }

        crowd = new Crowd(pairs, colliders.Length, largest, nextLargest, colliders.Length == 0 ? 0 : sum / colliders.Length, tag);
    }

    internal IReadOnlyList<Entity> Watch(List<Entity> entities, string caller, int line)
    {
        foreach (var candidate in watched)
            if (candidate.Matches(entities, caller, line)) return candidate;

        long before = GC.GetAllocatedBytesForCurrentThread();
        var created = new WatchedEntities(this, entities, caller, line);
        watched.Add(created);
        ownBytes += GC.GetAllocatedBytesForCurrentThread() - before;
        return created;
    }

    internal int FrameNumber => frames;

    internal void EndFrame(double deltaSeconds, Type? sceneType)
    {
        while (depth > 0) Exit();
        Detach();
        scene = sceneType;
        simulatedSeconds += deltaSeconds;
        frame.Summarize(scopes, operations);
        frame.Number = ++frames;
        frame.SimulatedSeconds = simulatedSeconds;

        try { Keep(); }
        finally { frame.Clear(); }
    }

    private void Keep()
    {
        total.Add(frame);
        peak.TakeLargest(frame);
        worstTicks = Math.Max(worstTicks, frame.WorkTicks);
        if (frame.WorkTicks * SecondsPerTick > BudgetSeconds)
        {
            slowFrames++;
            slow.Add(frame);
            var notice = options.OnSlowFrame != null && simulatedSeconds >= nextNotice ? BuildFrame(frame) : null;
            KeepIfWorst();
            if (notice == null) return;
            nextNotice = simulatedSeconds + SecondsBetweenNotices;
            options.OnSlowFrame!(notice);
        }
    }

    private void KeepIfWorst()
    {
        if (worst.Count < options.WorstFrames)
        {
            worst.Add(frame);
            frame = new Recording();
            return;
        }

        int mildest = -1;
        for (int i = 0; i < worst.Count; i++)
            if (mildest < 0 || worst[i].WorkTicks < worst[mildest].WorkTicks) mildest = i;
        if (mildest >= 0 && frame.WorkTicks > worst[mildest].WorkTicks)
            (worst[mildest], frame) = (frame, worst[mildest]);
    }

    private int CurrentScope => depth > 0 ? open[depth - 1].Scope : -1;

    private void ChargeLookups(int scope)
    {
        if (scope >= 0) frame.Scope(scope)[(int)Metric.Lookups] += Lookups - lookupsCharged;
        lookupsCharged = Lookups;
    }

    // A method that measures itself and recurses, or a scope past the limit, counts as its parent.
    private int FindScope(int parent, object key, ScriptScopeKind kind)
    {
        if (parent >= 0 && scopes[parent].Matches(scopes[parent].Parent, key, kind)) return parent;
        for (int i = 0; i < scopes.Count; i++)
            if (scopes[i].Matches(parent, key, kind)) return i;

        if (scopes.Count >= MaxScopes) return parent;

        long before = GC.GetAllocatedBytesForCurrentThread();
        scopes.Add(new Scope(parent, key, kind));
        frame.Scope(scopes.Count - 1);
        ownBytes += GC.GetAllocatedBytesForCurrentThread() - before;
        return scopes.Count - 1;
    }

    private int FindOperation(int scope, ScriptOperation kind, string caller, int line)
    {
        for (int i = 0; i < operations.Count; i++)
            if (operations[i].Matches(scope, kind, caller, line)) return i;

        if (operations.Count >= MaxOperations) return -1;

        long before = GC.GetAllocatedBytesForCurrentThread();
        operations.Add(new Operation(scope, kind, caller, line));
        frame.Operation(operations.Count - 1);
        ownBytes += GC.GetAllocatedBytesForCurrentThread() - before;
        return operations.Count - 1;
    }

    private long Bytes() => GC.GetAllocatedBytesForCurrentThread() - ownBytes;

    private static long PauseTicks() => ToStopwatchTicks(GC.GetTotalPauseDuration());

    private static long CompileTicks() => ToStopwatchTicks(System.Runtime.JitInfo.GetCompilationTime(currentThread: true));

    private static long ToStopwatchTicks(TimeSpan span) => (long)(span.TotalSeconds * Stopwatch.Frequency);
}
