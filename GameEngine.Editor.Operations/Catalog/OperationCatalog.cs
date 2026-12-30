using System.ComponentModel;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameEngine.Core.Components;
using GameEngine.Editor.Operations.Surface;

namespace GameEngine.Editor.Operations.Catalog;

public sealed class Operation
{
    // Past this a client starts dropping or spilling results, which looks like a broken tool.
    private const int MaxResultCharacters = 60_000;

    private readonly EditorSession _session;
    private readonly MethodInfo _method;
    private readonly object _owner;
    private readonly ParameterInfo[] _arguments;
    private readonly MethodInfo? _tidy;

    internal Operation(EditorSession session, object owner, MethodInfo method, OperationAttribute facts)
    {
        _session = session;
        _owner = owner;
        _method = method;
        _arguments = [.. method.GetParameters().Where(parameter => parameter.ParameterType != typeof(CancellationToken))];
        Facts = facts;
        _tidy = method.DeclaringType!.GetMethod("Tidy" + method.Name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Description = method.GetCustomAttribute<DescriptionAttribute>()!.Description.Replace("{components}", Components)
            + (facts.Example == null ? string.Empty : $" Example: {facts.Example}");
        Schema = OperationSchema.For(_arguments);
    }

    public OperationAttribute Facts { get; }

    public string Name => Facts.Name;

    public string Description { get; }

    public JsonObject Schema { get; }

    /// <summary>
    /// Runs the operation. A problem the caller can fix is an <see cref="OperationException"/>;
    /// everything that happens is written to the project's activity log.
    /// </summary>
    public async Task<OperationResult> InvokeAsync(
        IReadOnlyDictionary<string, JsonElement> arguments, CancellationToken cancellation)
    {
        try
        {
            var result = await RunAsync(Bind(arguments, cancellation), cancellation);
            _session.Signing.Hide(result.Data);

            // A job is worth one line, saying how it ended, whenever that is.
            if (result.Data["status"]?.GetValue<string>() == "running" && !Facts.ReadOnly)
                _session.Jobs.WhenFinished(result.Data["job"]!.GetValue<string>(), Record);
            else
                Record(true, result.Summary, Changed(result));
            return result.ToJson().Length <= MaxResultCharacters
                ? result
                : throw new OperationException($"{result.Summary} The full answer is too long to return. Ask for less at a time.");
        }
        catch (OperationException problem)
        {
            Record(false, problem.Message, []);
            var hidden = _session.Signing.Hide(problem.Message);
            if (hidden == problem.Message)
                throw;
            throw new OperationException(hidden);
        }
        catch (Exception problem) when (problem is not OperationCanceledException)
        {
            var message = _session.Signing.Hide($"{Name} failed unexpectedly: {problem.GetType().Name}: {problem.Message}");
            Record(false, message, []);
            throw new UnexpectedException(message, _session.Signing.Hide(problem.ToString()));
        }
    }

    private object?[] Bind(IReadOnlyDictionary<string, JsonElement> arguments, CancellationToken cancellation)
    {
        var given = JsonSerializer.SerializeToElement(ArgumentReader.Read(_arguments, arguments, _tidy));
        var problems = OperationSchema.Problems(Schema, given, $"{Name} (arguments)");
        if (problems.Count > 0)
            throw new OperationException(Explain(problems));

        return [.. _method.GetParameters().Select(parameter =>
        {
            if (parameter.ParameterType == typeof(CancellationToken))
                return cancellation;

            if (!given.TryGetProperty(parameter.Name!, out var value) || value.ValueKind == JsonValueKind.Null)
                return parameter.DefaultValue;

            try
            {
                return value.Deserialize(parameter.ParameterType, OperationJson.Options);
            }
            catch (JsonException problem)
            {
                throw new OperationException($"{parameter.Name} could not be read: {problem.Message}");
            }
        })];
    }

    private string Explain(IReadOnlyList<string> problems)
    {
        const int most = 8;
        var text = problems.Count == 1 ? problems[0]
            : $"{problems.Count} things are wrong with this call:\n- {string.Join("\n- ", problems.Take(most))}{(problems.Count > most ? $"\n- and {problems.Count - most} more" : string.Empty)}";
        return Facts.Example == null ? text : $"{text}\nA complete call looks like {Facts.Example}";
    }

    private async Task<OperationResult> RunAsync(object?[] arguments, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        object? returned;
        try
        {
            returned = _method.Invoke(_owner, arguments);
        }
        catch (TargetInvocationException wrapper) when (wrapper.InnerException is { } inner)
        {
            ExceptionDispatchInfo.Throw(inner);
            throw;
        }

        return returned is Task<OperationResult> running ? await running : (OperationResult)returned!;
    }

    private void Record(Task<OperationResult> job)
    {
        if (job.IsCompletedSuccessfully)
            Record(true, job.Result.Summary, Changed(job.Result));
        else
            Record(false, job.Exception?.GetBaseException().Message ?? $"{Facts.Title}: cancelled.", []);
    }

    // Reading leaves no trace: a log of what was looked at buries what was done.
    private void Record(bool succeeded, string summary, IReadOnlyList<string> files)
    {
        if (!Facts.ReadOnly)
            _session.Current?.Activity.Record(Name, succeeded, _session.Signing.Hide(summary), files);
    }

    private static string[] Changed(OperationResult result) =>
        result.Data["changed"] is JsonArray changed ? [.. changed.Select(file => file!.GetValue<string>())]
        : result.Data["path"] is JsonValue path ? [path.GetValue<string>()]
        : [];

    private static string Components => string.Join("; ", ComponentSchemas.Known.Select(schema =>
        schema.Properties.Count == 0
            ? schema.Type
            : $"{schema.Type} ({string.Join(", ", schema.Properties.Select(p => p.Name + (p.Required ? "*" : string.Empty)))})"));
}

// Every operation there is, for a client to offer in its own way: as MCP tools, as commands
// or behind buttons. Adding one here adds it to all of them.
public static class OperationCatalog
{
    /// <summary>Uses the catalogue to say what there is, where no project is needed or named.</summary>
    public static T Describe<T>(Func<IReadOnlyList<Operation>, T> say)
    {
        var nowhere = Directory.CreateTempSubdirectory("gameengine-");
        try
        {
            return say(For(new EditorSession(new EditorSessionOptions { ProjectsFolder = nowhere.FullName, StateFolder = nowhere.FullName })));
        }
        finally
        {
            nowhere.Delete(recursive: true);
        }
    }

    public static IReadOnlyList<Operation> For(EditorSession session)
    {
        object[] surfaces =
        [
            new ProjectOperations(session),
            new FileOperations(session),
            new LevelOperations(session),
            new AssetOperations(session),
            new RunOperations(session),
            new ReleaseOperations(session),
            new HistoryOperations(session)
        ];

        return [.. surfaces.SelectMany(surface => surface.GetType()
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Select(method => (method, facts: method.GetCustomAttribute<OperationAttribute>()))
            .Where(candidate => candidate.facts != null)
            .Select(candidate => new Operation(session, surface, candidate.method, candidate.facts!)))];
    }
}
