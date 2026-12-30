using System.Text.Json;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;

namespace GameEngine.Editor.Mcp.Tests;

// A project can come from anyone. Looking at it must not show anything from outside it, and
// one odd file in it must not stop the rest from working.
[Platform(Exclude = "Win", Reason = "Making a symbolic link needs a privilege there.")]
public class HostileProjectTests
{
    private const string OutsideLevel = """{ "entities": [ { "tag": "outside-secret", "components": [] } ] }""";

    private TemporaryFolder _temporary = null!;
    private EditorSession _session = null!;
    private Dictionary<string, Operation> _operations = null!;

    [SetUp]
    public void MakeAProjectBesideSomethingPrivate()
    {
        _temporary = new TemporaryFolder();
        _temporary.Write("outside/assets.json", """{ "textures": { "T": "t.png" }, "animations": { "OutsideSecret": { "texture": "T", "frames": 1 } }, "sounds": {} }""");
        _temporary.Write("outside/level.json", OutsideLevel);
        _temporary.Write("games/Odd/Odd.slnx", "<Solution />");
        _temporary.Write("games/Odd/Odd.csproj", "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
        _temporary.Write("games/Odd/levels/good.json", """{ "entities": [ { "tag": "fine", "components": [] } ] }""");
        _session = new EditorSession(new EditorSessionOptions
        {
            ProjectsFolder = Path.Combine(_temporary.Path, "games"), StateFolder = Path.Combine(_temporary.Path, "state")
        });
        _operations = OperationCatalog.For(_session).ToDictionary(operation => operation.Name);
    }

    [TearDown]
    public async Task Clean()
    {
        await _session.DisposeAsync();
        _temporary.Dispose();
    }

    private string In(string path) => Path.Combine(_temporary.Path, "games", "Odd", path);

    private string Outside(string path) => Path.Combine(_temporary.Path, "outside", path);

    private async Task<string> Call(string operation, object arguments) =>
        (await _operations[operation].InvokeAsync(
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(arguments))!, default)).ToJson();

    [Test]
    public async Task ALinkedManifestIsNotRead()
    {
        File.CreateSymbolicLink(In("assets.json"), Outside("assets.json"));

        var opened = await Call("project_open", new { name = "Odd" });
        var inspected = await Call("project_inspect", new { });

        Assert.Multiple(() =>
        {
            Assert.That(opened + inspected, Does.Not.Contain("OutsideSecret"));
            Assert.That(inspected, Does.Contain("link that leads outside"));
        });
    }

    [Test]
    public async Task ALinkedLevelIsReportedAndTheRestStillWorks()
    {
        await Call("project_open", new { name = "Odd" });
        File.CreateSymbolicLink(In("levels/linked.json"), Outside("level.json"));

        var inspected = await Call("project_inspect", new { });

        Assert.Multiple(() =>
        {
            Assert.That(inspected, Does.Contain("good.json"));
            Assert.That(inspected, Does.Contain("levels/linked.json").And.Contain("link that leads outside"));
            Assert.That(inspected, Does.Not.Contain("outside-secret"));
        });
    }

    [Test]
    public async Task ALinkedLevelsFolderIsNotLookedInto()
    {
        Directory.Delete(In("levels"), recursive: true);
        Directory.CreateSymbolicLink(In("levels"), Path.Combine(_temporary.Path, "outside"));

        var opened = await Call("project_open", new { name = "Odd" });
        var inspected = await Call("project_inspect", new { });

        Assert.That(opened + inspected, Does.Not.Contain("level.json"));
    }

    [TestCase("/etc/hosts")]
    [TestCase("../../../outside/secret.png")]
    [TestCase("images/../../../../outside/secret.png")]
    [TestCase("C:\\\\secret.png")]
    public async Task AManifestMayNotNameAFileOutsideTheAssets(string path)
    {
        _temporary.Write("games/Odd/assets.json", """{ "textures": {}, "animations": {}, "sounds": {} }""");
        await Call("project_open", new { name = "Odd" });
        await Call("files_read", new { path = "assets.json" });

        foreach (var section in new[] { "textures", "sounds" })
        {
            Assert.That(async () => await Call("files_write", new { path = "assets.json", content = $$"""{ "{{section}}": { "X": "{{path}}" } }""" }),
                Throws.TypeOf<OperationException>().With.Message.Contains("below the assets folder"), section);
        }

        await File.WriteAllTextAsync(In("assets.json"), $$"""{ "textures": { "X": "{{path}}" } }""");
        Assert.That(await Call("project_inspect", new { }), Does.Contain("below the assets folder"));
    }

    [Test]
    public async Task ARecordingMayNotNameALevelOutside()
    {
        await Call("project_open", new { name = "Odd" });

        foreach (var level in new[] { Outside("level.json"), "../../outside/level.json", "levels/../../../outside/level.json" })
        {
            await File.WriteAllTextAsync(In("recording.json"), JsonSerializer.Serialize(new { level, tickRate = 60, steps = Array.Empty<object>() }));
            Assert.That(async () => await Call("play_start", new { recording = "recording.json" }),
                Throws.TypeOf<OperationException>().With.Message.Contains("is not allowed"), level);
        }
    }

    [Test]
    public async Task ARecordingWithImpossibleNumbersIsRefused()
    {
        await Call("project_open", new { name = "Odd" });
        await File.WriteAllTextAsync(In("recording.json"), """{ "level": "levels/good.json", "width": -5, "height": 900000, "tickRate": 60, "steps": [] }""");

        Assert.That(async () => await Call("play_start", new { recording = "recording.json" }),
            Throws.TypeOf<OperationException>().With.Message.Contains("width and height must be from 16 to 8192"));
    }
}
