using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameEngine.Editor.Operations.Workspace;

// Builds, tests and packages can outlast a client's patience for one call, so they run as jobs:
// a call waits a little while and then hands back an id to ask about. One runs at a time,
// because two builds of the same project fight over its obj folder.
public sealed class JobBoard(SigningFiles signing) : IAsyncDisposable
{
    public const int DefaultWaitSeconds = 45;
    public const int MaxWaitSeconds = 300;

    private readonly ConcurrentDictionary<string, Job> _jobs = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly CancellationTokenSource _closing = new();

    public sealed class Progress
    {
        private volatile string _latest = "Waiting for an earlier job to finish.";

        public string Latest
        {
            get => _latest;
            set => _latest = value;
        }
    }

    private sealed record Job(
        string Id, string Title, DateTimeOffset Started, Progress Progress, Task<OperationResult> Work,
        CancellationTokenSource Cancellation);

    public (string Id, string Title)? Running =>
        _jobs.Values.Where(job => !job.Work.IsCompleted).OrderBy(job => job.Started)
            .Select(job => ((string, string)?)(job.Id, job.Title)).FirstOrDefault();

    public async Task<OperationResult> RunAsync(
        string title, string? resultFolder, int? waitSeconds,
        Func<Progress, CancellationToken, Task<OperationResult>> work, CancellationToken cancellation)
    {
        var wait = CheckWait(waitSeconds);
        var id = Guid.NewGuid().ToString("n")[..8];
        var stop = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var progress = new Progress();
        var resultFile = resultFolder == null ? null : Path.Combine(resultFolder, id + ".json");

        var task = Task.Run(async () =>
        {
            await _turn.WaitAsync(stop.Token);
            try
            {
                progress.Latest = "Started.";
                var result = await work(progress, stop.Token);
                Keep(resultFile, result.Data.DeepClone().AsObject());
                return result;
            }
            catch (OperationException problem)
            {
                Keep(resultFile, new JsonObject { ["error"] = problem.Message });
                throw;
            }
            finally
            {
                _turn.Release();
            }
        }, CancellationToken.None);

        var job = new Job(id, title, DateTimeOffset.UtcNow, progress, task, stop);
        _jobs[id] = job;
        Forget();

        try
        {
            return await AwaitAsync(job, wait, cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The caller gave up on the call that started the work, before it had an id to
            // come back with, so nobody can ever collect it.
            stop.Cancel();
            throw;
        }
    }

    public Task<OperationResult> WaitAsync(string id, string? resultFolder, int? waitSeconds, CancellationToken cancellation)
    {
        var wait = CheckWait(waitSeconds);
        return _jobs.TryGetValue(id, out var job)
            ? AwaitAsync(job, wait, cancellation)
            : Task.FromResult(FromEarlierSession(id, resultFolder));
    }

    public void WhenFinished(string id, Action<Task<OperationResult>> then)
    {
        if (_jobs.TryGetValue(id, out var job))
            _ = job.Work.ContinueWith(then, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public OperationResult Cancel(string id)
    {
        if (!_jobs.TryGetValue(id, out var job))
            throw new OperationException(Unknown(id));

        if (job.Work.IsCompleted)
            return OperationResult.Of($"Job {id} ({job.Title}) had already finished.");

        job.Cancellation.Cancel();
        return OperationResult.Of($"Stopped job {id} ({job.Title}).");
    }

    private static async Task<OperationResult> AwaitAsync(Job job, TimeSpan wait, CancellationToken cancellation)
    {
        try
        {
            return await job.Work.WaitAsync(wait, cancellation);
        }
        catch (TimeoutException) when (!job.Work.IsCompleted)
        {
            return OperationResult.Of($"{job.Title} is still running. Ask for job '{job.Id}' with job_wait.", new
            {
                status = "running",
                job = job.Id,
                elapsedSeconds = (int)(DateTimeOffset.UtcNow - job.Started).TotalSeconds,
                latest = job.Progress.Latest
            });
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested)
        {
            throw new OperationException($"Job {job.Id} ({job.Title}) was cancelled.");
        }
    }

    private static TimeSpan CheckWait(int? seconds)
    {
        if (seconds is < 0 or > MaxWaitSeconds)
            throw new OperationException($"waitSeconds must be from 0 to {MaxWaitSeconds}, but was {seconds}.");

        return TimeSpan.FromSeconds(seconds ?? DefaultWaitSeconds);
    }

    private OperationResult FromEarlierSession(string id, string? resultFolder)
    {
        var file = resultFolder == null || id.Any(c => !char.IsAsciiHexDigit(c)) ? null : Path.Combine(resultFolder, id + ".json");
        if (file == null || !File.Exists(file))
            throw new OperationException(Unknown(id));

        return OperationResult.Of($"Job {id} finished in an earlier session.",
            new JsonObject { ["result"] = JsonNode.Parse(File.ReadAllText(file)) });
    }

    private string Unknown(string id)
    {
        var known = _jobs.Values.Where(job => !job.Work.IsCompleted).Select(job => job.Id).ToArray();
        return $"There is no job '{id}'. "
            + (known.Length == 0 ? "No job is running; a job stops when the session that started it ends." : $"Running jobs: {string.Join(", ", known)}.");
    }

    private void Keep(string? file, JsonObject result)
    {
        if (file == null)
            return;

        ChangeJournal.Replace(file, JsonSerializer.SerializeToUtf8Bytes(signing.Hide(result), OperationJson.Options));
        foreach (var old in new DirectoryInfo(Path.GetDirectoryName(file)!).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(20))
            old.Delete();
    }

    private void Forget()
    {
        foreach (var job in _jobs.Values.Where(job => job.Work.IsCompleted).OrderByDescending(job => job.Started).Skip(20))
            _jobs.TryRemove(job.Id, out _);
    }

    public async ValueTask DisposeAsync()
    {
        _closing.Cancel();
        try
        {
            await Task.WhenAll(_jobs.Values.Select(job => job.Work)).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception)
        {
            // Already reported to whoever waited on the job, or cancelled just now.
        }
    }
}
