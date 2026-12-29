using System.Diagnostics;
using System.Reflection;
using static GameEngine.Core.ScriptReportText;

namespace GameEngine.Core;

public sealed partial class ScriptStats
{
    private const int MaxCulprits = 5;
    private const double SmallestShare = 0.1;

    // The least each of these can cost on a fast machine. A fix is offered only when even that
    // much accounts for a good part of the time, so a guess is never presented as a cause.
    private const double SecondsPerLookup = 2e-9;
    private const double SecondsPerCreation = 150e-9;
    private const double ShareThatExplains = 0.15;

    private ScriptReport BuildReport() => new()
    {
        Scene = scene?.Name,
        DebugBuild = scene?.Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled ?? false,
        Frames = frames,
        SlowFrames = slowFrames,
        BudgetSeconds = Round(BudgetSeconds),
        AverageSeconds = Seconds(total.WorkTicks, frames),
        WorstSeconds = Seconds(worstTicks),
        PeakCounts = CountsOf(peak.Totals),
        Culprits = RankCulprits(slow, slowFrames),
        WorstFrames = [.. worst.OrderByDescending(candidate => candidate.WorkTicks).Select(BuildFrame)],
        Scopes = DescribeScopes(total, frames, peak, hideSmall: false),
        Operations = DescribeOperations()
    };

    private ScriptFrame BuildFrame(Recording recorded) => new()
    {
        Number = recorded.Number,
        SimulatedSeconds = Round(recorded.SimulatedSeconds),
        Seconds = Seconds(recorded.WorkTicks),
        GarbageCollectionSeconds = Seconds(recorded.Totals[(int)Metric.PauseTicks]),
        CompilationSeconds = Seconds(recorded.Totals[(int)Metric.CompileTicks]),
        Counts = CountsOf(recorded.Totals),
        Culprits = RankCulprits(recorded, 1),
        Scopes = DescribeScopes(recorded, 1, recorded, hideSmall: true)
    };

    private List<ScriptScope> DescribeScopes(Recording recorded, int frameCount, Recording largest, bool hideSmall)
    {
        var described = new List<ScriptScope>();
        for (int i = 0; i < scopes.Count; i++)
        {
            var values = recorded.Scope(i);
            long ticks = values[(int)Metric.Ticks];
            if (values[(int)Metric.Calls] == 0 || ((hideSmall || scopes[i].Parent >= 0) && ticks * 100 < recorded.WorkTicks)) continue;
            described.Add(new ScriptScope
            {
                Name = PathOf(i),
                Kind = scopes[i].Kind,
                Seconds = Seconds(ticks, frameCount),
                SelfSeconds = Seconds(Math.Max(0, values[(int)Metric.SelfTicks]), frameCount),
                WorstSeconds = Seconds(largest.Scope(i)[(int)Metric.Ticks]),
                Counts = CountsOf(largest.Scope(i))
            });
        }

        return [.. described.OrderByDescending(scope => scope.Seconds)];
    }

    private List<ScriptOperationUse> DescribeOperations()
    {
        var described = new List<ScriptOperationUse>();
        for (int i = 0; i < operations.Count; i++)
        {
            var used = total.Operation(i);
            if (used[(int)Cost.Count] == 0) continue;
            described.Add(new ScriptOperationUse
            {
                Operation = operations[i].Kind,
                Scope = PathOf(operations[i].Scope),
                Method = operations[i].Method,
                Line = operations[i].Line,
                Detail = operations[i].Detail,
                Count = used[(int)Cost.Count],
                MostInOneFrame = peak.Operation(i)[(int)Cost.Count],
                EntitiesVisited = used[(int)Cost.Visited],
                Misses = used[(int)Cost.Misses],
                Seconds = Seconds(used[(int)Cost.Ticks])
            });
        }

        return [.. described.OrderByDescending(use => use.Seconds).ThenByDescending(use => use.EntitiesVisited)];
    }

    private List<ScriptCulprit> RankCulprits(Recording recorded, int frameCount)
    {
        if (frameCount == 0 || recorded.WorkTicks == 0) return [];

        var found = new List<ScriptCulprit>();
        var selfTicks = new long[scopes.Count];
        for (int i = 0; i < scopes.Count; i++) selfTicks[i] = recorded.Scope(i)[(int)Metric.SelfTicks];

        for (int i = 0; i < operations.Count; i++)
        {
            long ticks = recorded.Operation(i)[(int)Cost.Ticks];
            selfTicks[operations[i].Scope] -= ticks;
            if (IsWorthNaming(ticks)) found.Add(DescribeOperation(i, ticks));
        }

        for (int i = 0; i < scopes.Count; i++)
            if (IsWorthNaming(selfTicks[i])) found.Add(DescribeCode(i, selfTicks[i]));

        long pause = recorded.Totals[(int)Metric.PauseTicks];
        if (IsWorthNaming(pause)) found.Add(DescribeCollection(pause));

        return [.. found.OrderByDescending(culprit => culprit.Share).Take(MaxCulprits)];

        bool IsWorthNaming(long ticks) => ticks > 0 && ticks >= recorded.WorkTicks * SmallestShare;

        double Share(long ticks) => Math.Round(Math.Min(1, (double)ticks / recorded.WorkTicks), 3);

        long PerFrame(long count) => (long)Math.Round((double)count / frameCount);

        ScriptCulprit DescribeOperation(int index, long ticks)
        {
            var operation = operations[index];
            var used = recorded.Operation(index);
            long count = PerFrame(used[(int)Cost.Count]);
            string where = WhereIs(operation);
            string times = Count(Math.Max(1, count), "time");
            string cost = $"{Milliseconds(Seconds(ticks, frameCount))} a frame";
            string last = operation.Detail == null ? string.Empty : $" The last was '{operation.Detail}'.";

            string message = operation.Kind switch
            {
                ScriptOperation.TagSearch =>
                    $"{where} searched every entity for a tag {times} a frame, looking at "
                    + $"{Count(PerFrame(used[(int)Cost.Visited]), "entity", "entities")}: {cost}.{last}",
                ScriptOperation.QueryRebuild =>
                    $"{where} rebuilt a {operation.Detail} query {times} a frame, collecting "
                    + $"{Count(PerFrame(used[(int)Cost.Visited]), "entity", "entities")}: {cost}.",
                ScriptOperation.AssetDecode =>
                    $"{where} decoded or resized an image {times} a frame: {cost}.{last}",
                _ => $"{where} read a file {times} a frame: {cost}.{last}"
            };

            return new ScriptCulprit
            {
                Kind = ScriptCulpritKind.Operation,
                Scope = PathOf(operation.Scope),
                Method = operation.Method,
                Line = operation.Line,
                Operation = operation.Kind,
                Seconds = Seconds(ticks, frameCount),
                Share = Share(ticks),
                Message = message + OnlyOnce(),
                Fix = FixFor(operation, used[(int)Cost.Count], used[(int)Cost.Misses], count)
            };
        }

        ScriptCulprit DescribeCode(int index, long ticks)
        {
            var scope = scopes[index];
            var values = recorded.Scope(index);
            double seconds = ticks * SecondsPerTick;
            string path = PathOf(index);
            string cost = $"{Milliseconds(Seconds(ticks, frameCount))} a frame";
            bool ownedByEngine = scope.Kind is ScriptScopeKind.EngineSystem or ScriptScopeKind.EngineWork;

            string message = $"{path} spent {cost} in {(ownedByEngine ? "the engine" : "its own code")}.";
            string? fix = null;
            Operation? walk = null;

            if (scope.Kind == ScriptScopeKind.EngineWork)
                message = $"Adding and removing entities took {cost}. Game code created "
                    + $"{Count(PerFrame(recorded.Totals[(int)Metric.Created]), "entity", "entities")} a frame.";
            else if (values[(int)Metric.CollisionPairs] > 0)
                (message, fix) = DescribeCollisions(path, cost, values);
            else if (!ownedByEngine)
                (message, fix, walk) = ExplainGameCode(index, message, values, seconds);

            return new ScriptCulprit
            {
                Kind = ownedByEngine ? ScriptCulpritKind.EngineSystem : ScriptCulpritKind.GameCode,
                Scope = path,
                Method = walk?.Method,
                Line = walk?.Line,
                Operation = walk?.Kind,
                Seconds = Seconds(ticks, frameCount),
                Share = Share(ticks),
                Message = message + OnlyOnce(),
                Fix = fix
            };
        }

        (string, string?, Operation?) ExplainGameCode(int index, string message, ReadOnlySpan<long> values, double seconds)
        {
            int widest = -1;
            for (int i = 0; i < operations.Count; i++)
            {
                if (operations[i].Scope != index || operations[i].Kind != ScriptOperation.EntityWalk) continue;
                if (widest < 0 || recorded.Operation(i)[(int)Cost.Visited] > recorded.Operation(widest)[(int)Cost.Visited]) widest = i;
            }

            if (widest >= 0 && PerFrame(recorded.Operation(widest)[(int)Cost.Count]) > 1
                && Explains(recorded.Operation(widest)[(int)Cost.LoopTicks] * SecondsPerTick))
            {
                var used = recorded.Operation(widest);
                return ($"{message} In it, {WhereIs(operations[widest])} walked every entity "
                    + $"{Count(PerFrame(used[(int)Cost.Count]), "time")} a frame, visiting "
                    + $"{Count(PerFrame(used[(int)Cost.Visited]), "entity", "entities")}. Those loops, with what they did for each entity, took "
                    + $"{Milliseconds(Seconds(used[(int)Cost.LoopTicks], frameCount))}.",
                    "Walk the entities once, outside the loop, or ask only for the ones you need with "
                    + "GetEntitiesWithComponents<T1, T2>() or GetEntitiesWithTag(tag), which are cached.",
                    operations[widest]);
            }

            if (Explains(values[(int)Metric.Lookups] * SecondsPerLookup))
                return ($"{message} It looked up a component {Number(PerFrame(values[(int)Metric.Lookups]))} times a frame.",
                    "Look each component up once and keep it in a local before the inner loop, or read it from the "
                    + "tuples GetEntitiesWithComponents<T1, T2>() returns.", null);

            if (Explains(values[(int)Metric.Created] * SecondsPerCreation))
                return ($"{message} It created {Count(PerFrame(values[(int)Metric.Created]), "entity", "entities")} a frame.",
                    "Use ParticleSystem or a SpriteBatch for large numbers of short-lived sprites.", null);

            return ($"{message} Nothing it asked of the engine accounts for that. "
                + "Put 'using var _ = Measure();' at the top of the methods it calls to see which one it is.", null, null);

            bool Explains(double leastSeconds) => leastSeconds >= seconds * ShareThatExplains;
        }

        (string, string?) DescribeCollisions(string path, string cost, ReadOnlySpan<long> values)
        {
            long pairs = PerFrame(values[(int)Metric.CollisionPairs]);
            long contacts = PerFrame(values[(int)Metric.Contacts]);
            string message = $"{path} took {cost}, testing {Count(pairs, "pair")} of {Number(crowd.Colliders)} boxes "
                + $"and finding {Count(contacts, "contact")}.";
            bool oneBoxSetsTheGrid = pairs > crowd.Colliders * 8L && contacts * 4 < pairs && crowd.Largest > crowd.Average * 8;
            return (message, oneBoxSetsTheGrid
                ? $"Split the box tagged '{crowd.LargestTag}' into smaller ones. It is {Number((long)crowd.Largest)} across where the average is "
                    + $"{Number((long)crowd.Average)}, and the largest box sets the distance within which every pair is tested."
                : null);
        }

        ScriptCulprit DescribeCollection(long ticks)
        {
            int greediest = -1;
            for (int i = 0; i < scopes.Count; i++)
                if (greediest < 0 || recorded.Scope(i)[(int)Metric.Bytes] > recorded.Scope(greediest)[(int)Metric.Bytes]) greediest = i;
            string path = PathOf(greediest);
            string bytes = Size(PerFrame(recorded.Scope(greediest)[(int)Metric.Bytes]));
            return new ScriptCulprit
            {
                Kind = ScriptCulpritKind.GarbageCollection,
                Scope = path,
                Seconds = Seconds(ticks, frameCount),
                Share = Share(ticks),
                Message = $"Garbage collection paused the game for {Milliseconds(Seconds(ticks, frameCount))} a frame. "
                    + $"{path} allocated the most, {bytes} a frame.{OnlyOnce()}"
            };
        }

        string OnlyOnce() => recorded == slow && slowFrames == 1 && frames >= 60
            ? " Only one frame was slow, so this may be the machine and not the game." : string.Empty;
    }

    private string? FixFor(Operation operation, long uses, long misses, long perFrame) => operation.Kind switch
    {
        ScriptOperation.TagSearch when misses * 2 > uses =>
            $"Most of these searches found nothing, and a search that finds nothing is never cached.{SuggestTag(operation.Detail)} "
            + "Keep the Entity that CreateEntity returned, or mark the entities with a component and use "
            + "GetEntitiesWithComponents<T>(), which is cached even while it is empty.",
        ScriptOperation.TagSearch when perFrame > 1 =>
            "Search once and keep the result in a local. A cached result is dropped whenever an entity with that tag is created, removed or renamed.",
        ScriptOperation.QueryRebuild when perFrame > 1 =>
            "Query once, before the loop that adds or removes components. To mark an entity, set a field on a component it already has.",
        ScriptOperation.AssetDecode =>
            "Get images in Initialize, through LoadAssets(), and keep the Animation in a field.",
        ScriptOperation.FileRead => "Read files in Initialize and keep what you need in a field.",
        _ => null
    };

    private string SuggestTag(string? tag)
    {
        if (tag == null) return string.Empty;
        var tags = engine.EntityManager.GetEntities().Select(entity => entity.Tag).ToHashSet();
        return tags.Contains(tag) ? string.Empty : $" Nothing is tagged '{tag}'.{Components.Suggest.Hint(tag, tags)}";
    }

    private string WhereIs(Operation operation)
    {
        string path = PathOf(operation.Scope);
        if (operation.Method is not { } method) return path;
        string line = operation.Line is { } number ? $"line {number}" : string.Empty;
        return path == method || path.EndsWith("." + method, StringComparison.Ordinal) || path.EndsWith("> " + method, StringComparison.Ordinal)
            ? $"{path} ({line})"
            : $"{method} ({line}, in {path})";
    }

    private string PathOf(int scope) => scopes[scope].Parent < 0
        ? scopes[scope].Name
        : $"{PathOf(scopes[scope].Parent)} > {scopes[scope].Name}";

    private static ScriptCounts CountsOf(ReadOnlySpan<long> values) => new()
    {
        EntityScans = values[(int)Metric.EntityScans],
        EntitiesVisited = values[(int)Metric.EntitiesVisited],
        QueryRebuilds = values[(int)Metric.QueryRebuilds],
        ComponentLookups = values[(int)Metric.Lookups],
        EntitiesCreated = values[(int)Metric.Created],
        ComponentChanges = values[(int)Metric.ComponentChanges],
        AssetDecodes = values[(int)Metric.AssetDecodes],
        FileReads = values[(int)Metric.FileReads],
        CollisionPairs = values[(int)Metric.CollisionPairs],
        Contacts = values[(int)Metric.Contacts],
        AllocatedBytes = values[(int)Metric.Bytes]
    };

    private static double Seconds(long ticks, int frameCount = 1) => Round(ticks * SecondsPerTick / Math.Max(1, frameCount));

    private static double Round(double seconds) => Math.Round(seconds, 7);
}
