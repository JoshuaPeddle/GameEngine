using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using GameEngine.Core;

namespace GameEngine.Editor.PlayWorker;

// The engine knows which line of a game takes its time. It costs next to nothing to watch, and
// whoever wrote the line is the last to look for it, so it is said without being asked for.
internal sealed class SlowScripts(Engine engine)
{
    private const int FewestTicks = 30;
    private const double SlowShare = 0.25;
    private const int MostCulprits = 3;

    private bool _watches;

    public void Start() => _watches = Supported(Begin);

    /// <summary>What was slow since the last time, or null when nothing was, or the game's engine cannot say.</summary>
    public JsonObject? Report()
    {
        JsonObject? report = null;
        if (_watches)
            _watches = Supported(() => report = Read());
        return report;
    }

    // A game keeps the engine it was made with, and older ones do not have this.
    private static bool Supported(Action ask)
    {
        try
        {
            ask();
            return true;
        }
        catch (Exception problem) when (problem is MissingMethodException or TypeLoadException)
        {
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Begin() => engine.StartScriptStats();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsonObject? Read()
    {
        if (engine.ScriptStats is not { } stats)
            return null;

        var report = stats.CreateReport();
        stats.Reset();
        if (report.Frames < FewestTicks || report.SlowFrames < report.Frames * SlowShare || report.Culprits.Count == 0)
            return null;

        return new JsonObject
        {
            ["slowTicks"] = report.SlowFrames,
            ["ticks"] = report.Frames,
            ["budgetMs"] = Milliseconds(report.BudgetSeconds),
            ["averageMs"] = Milliseconds(report.AverageSeconds),
            ["worstMs"] = Milliseconds(report.WorstSeconds),
            ["causes"] = new JsonArray([.. report.Culprits.Take(MostCulprits).Select(culprit =>
            {
                var cause = new JsonObject { ["share"] = Math.Round(culprit.Share, 2), ["what"] = culprit.Message };
                if (culprit.Fix != null)
                    cause["fix"] = culprit.Fix;
                return (JsonNode)cause;
            })])
        };
    }

    private static double Milliseconds(double seconds) => Math.Round(seconds * 1000, 2);
}
