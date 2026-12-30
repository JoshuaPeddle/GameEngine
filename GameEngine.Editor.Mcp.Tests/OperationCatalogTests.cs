using System.Text.Json;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;

namespace GameEngine.Editor.Mcp.Tests;

public class OperationCatalogTests
{
    private TemporaryFolder _temporary = null!;
    private EditorSession _session = null!;
    private Dictionary<string, Operation> _operations = null!;

    [SetUp]
    public void OpenASession()
    {
        _temporary = new TemporaryFolder();
        _session = new EditorSession(new EditorSessionOptions
        {
            ProjectsFolder = _temporary.Path, StateFolder = Path.Combine(_temporary.Path, ".state")
        });
        _operations = OperationCatalog.For(_session).ToDictionary(operation => operation.Name);
    }

    [TearDown]
    public async Task Close()
    {
        await _session.DisposeAsync();
        _temporary.Dispose();
    }

    private Task<OperationResult> Call(string operation, string arguments) =>
        _operations[operation].InvokeAsync(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!, default);

    [Test]
    public void EveryOperationIsDescribedAndHonestlyLabelled()
    {
        Assert.Multiple(() =>
        {
            foreach (var operation in _operations.Values)
            {
                Assert.That(operation.Description, Has.Length.GreaterThan(40), operation.Name);
                Assert.That(operation.Description, Does.Not.Contain("{components}"), operation.Name);
                Assert.That(operation.Facts is { ReadOnly: true, Destructive: true }, Is.False, operation.Name);
                Assert.That(operation.Schema.ToJsonString(), Does.Not.Contain("$ref"), $"{operation.Name}: a reference would point nowhere once nested");
            }
        });
    }

    [TestCase("files_read", """{ "pth": "x" }""", "files_read (arguments) has no 'pth'. Known: path, fromLine, lines, fromCharacter. Did you mean 'path'?")]
    [TestCase("files_read", "{}", "files_read (arguments) needs 'path'. Path relative to the project")]
    [TestCase("files_read", """{ "path": [5] }""", "path must be a string, but was [5].")]
    [TestCase("level_edit", """{ "level": "a", "changes": [{ "action": "explode" }] }""", "changes[0].action must be one of add, remove, set")]
    [TestCase("level_edit", """{ "level": "a", "changes": [{ "action": "add", "repeat": { "columns": 1.5 } }] }""", "changes[0].repeat.columns must be a whole number, but was 1.5.")]
    [TestCase("play_step", """{ "steps": [{ "tap": { "x": 1 } }] }""", "steps[0].tap needs 'y'.")]
    [TestCase("play_stop", """{ "now": true }""", "takes no arguments")]
    [TestCase("project_inspect", "{}", "No project is open. Open one with project_open")]
    [TestCase("project_open", """{ "name": "Nope" }""", "There is no project 'Nope'. Projects here: none yet.")]
    [TestCase("engine_reference", """{ "topics": ["Camera"] }""", "Types with that in their name: CameraEffects")]
    public void AWrongCallSaysWhatWasAllowed(string operation, string arguments, string expected)
    {
        Assert.That(async () => await Call(operation, arguments),
            Throws.TypeOf<OperationException>().With.Message.Contains(expected));
    }

    [TestCase("overview", "class CatchScene")]
    [TestCase("components", "animationName (text, required)")]
    [TestCase("Entity", "T GetComponent<T>()")]
    [TestCase("ParticleOptions", "required SKImage Texture { get; init; }")]
    [TestCase("PointerEvent", "new Pointer.PointerEvent(Vec2 position)")]
    [TestCase("GeKeys", "Space, Up, Down")]
    [TestCase("types", "GameEngine.Core.Components: CAnimation")]
    public async Task TheReferenceAnswersTopicsAndTypes(string topic, string expected)
    {
        var result = await Call("engine_reference", JsonSerializer.Serialize(new { topics = new[] { topic } }));

        Assert.That(result.Data["text"]!.GetValue<string>(), Does.Contain(expected));
    }

    [Test]
    public async Task AProjectIsNotClosedUnderARunningJob()
    {
        foreach (var name in new[] { "One", "Two" })
        {
            _temporary.Write($"{name}/{name}.slnx", "<Solution />");
            _temporary.Write($"{name}/{name}.csproj", "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
        }

        await Call("project_open", """{ "name": "One" }""");
        var finish = new TaskCompletionSource();
        var job = await _session.Jobs.RunAsync("Baking", null, 0, async (_, _) =>
        {
            await finish.Task;
            return OperationResult.Of("Baked.");
        }, default);

        Assert.That(async () => await Call("project_open", """{ "name": "Two" }"""),
            Throws.TypeOf<OperationException>().With.Message.Contains("(Baking) is still running"));
        finish.SetResult();
        await _session.Jobs.WaitAsync(job.Data["job"]!.GetValue<string>(), null, 10, default);
        Assert.That(async () => await Call("project_open", """{ "name": "Two" }"""), Throws.Nothing);
    }

    [TestCase("applicationId", "nodots", "applicationId 'nodots' is not allowed")]
    [TestCase("displayName", "   ", "displayName must be")]
    public void AProjectWithABadSettingIsNotMade(string setting, string value, string expected)
    {
        Assert.That(async () => await Call("project_create", $$"""{ "name": "Fresh", "{{setting}}": "{{value}}" }"""),
            Throws.TypeOf<OperationException>().With.Message.Contains(expected));
        Assert.That(Directory.Exists(Path.Combine(_temporary.Path, "Fresh")), Is.False);
    }

    [Test]
    public void TheWholeHomeFolderIsTooBroad()
    {
        Assert.That(() => new EditorSession(new EditorSessionOptions
        {
            ProjectsFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        }), Throws.TypeOf<OperationException>().With.Message.Contains("too broad"));
    }
}
