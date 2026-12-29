namespace GameEngine.Core;

public partial class Engine
{
    private ScriptStats? _scriptStats;

    /// <summary>What <see cref="StartScriptStats"/> is measuring, or null when nothing is.</summary>
    public ScriptStats? ScriptStats => Volatile.Read(ref _scriptStats);

    /// <summary>
    /// Starts timing game logic and counting what it asks of the engine, from the next frame. It
    /// changes nothing about how the game runs. Starting again forgets the earlier frames.
    /// </summary>
    public ScriptStats StartScriptStats(ScriptStatsOptions? options = null)
    {
        lock (_frameLock)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            var started = new ScriptStats(this, _frameLock, options ?? new ScriptStatsOptions());
            StopScriptStats();
            Volatile.Write(ref _scriptStats, started);
            return started;
        }
    }

    /// <summary>Stops measuring and returns the last report, or null when nothing was being measured.</summary>
    public ScriptReport? StopScriptStats()
    {
        lock (_frameLock)
        {
            if (ScriptStats is not { } stats) return null;
            Volatile.Write(ref _scriptStats, null);
            ScriptStats.Release();
            return stats.CreateReport();
        }
    }
}
