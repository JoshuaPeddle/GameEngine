using System.Runtime.CompilerServices;
using GameEngine.Editor.Graph.Extraction;
using Microsoft.CodeAnalysis;

namespace GameEngine.Editor.Graph.Runtime;

// Reads and compiles away from the caller's thread, once per version of the code. Failures come
// back as a message: code being typed is broken most of the time, and that is not an error here.
public sealed class LogicWorkspace
{
    public sealed record Result<T>(T? Value, string? Problem) where T : class;

    private sealed class Version
    {
        public Dictionary<string, Task<Result<ExtractedScene>>> Scenes { get; } = [];
        public Dictionary<string, Task<Result<TracedScene>>> Traces { get; } = [];
    }

    private readonly ConditionalWeakTable<Compilation, Version> versions = [];

    public Task<Result<ExtractedScene>> ReadAsync(LogicProject project, string sceneName, CancellationToken cancel = default)
    {
        var known = versions.GetOrCreateValue(project.Compilation);
        return Once(known.Scenes, sceneName, token => Guarded(() => project.Extract(sceneName, token), "This scene could not be read"), cancel);
    }

    public Task<Result<TracedScene>> CompileAsync(LogicProject project, string sceneName, CancellationToken cancel = default)
    {
        var known = versions.GetOrCreateValue(project.Compilation);
        return Once(known.Traces, sceneName, async token =>
        {
            var scene = await ReadAsync(project, sceneName, token);
            return scene.Value == null ? new Result<TracedScene>(null, scene.Problem)
                : Guarded(() => TracedScene.Compile(project.Compilation, scene.Value, project.Folder, token), "This scene could not be prepared for playing");
        }, cancel);
    }

    private static async Task<Result<T>> Once<T>(Dictionary<string, Task<Result<T>>> cache, string key, Func<CancellationToken, Task<Result<T>>> work, CancellationToken cancel) where T : class
    {
        Task<Result<T>>? task;
        lock (cache)
        {
            // Work somebody gave up on is not an answer for the next caller.
            if (!cache.TryGetValue(key, out task) || task.IsCanceled || task.IsFaulted) cache[key] = task = Task.Run(() => work(cancel), cancel);
        }
        try { return await task.WaitAsync(cancel); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return await Once(cache, key, work, cancel); }
    }

    private static Task<Result<T>> Once<T>(Dictionary<string, Task<Result<T>>> cache, string key, Func<CancellationToken, Result<T>> work, CancellationToken cancel) where T : class =>
        Once(cache, key, token => Task.FromResult(work(token)), cancel);

    private static Result<T> Guarded<T>(Func<T> work, string failure) where T : class
    {
        try { return new Result<T>(work(), null); }
        catch (OperationCanceledException) { throw; }
        catch (TraceException problem) { return new Result<T>(null, problem.Message); }
        catch (Exception problem) { return new Result<T>(null, $"{failure}: {problem.Message}"); }
    }
}
