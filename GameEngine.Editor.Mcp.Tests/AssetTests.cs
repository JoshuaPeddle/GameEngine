using System.Net;
using System.Text;
using System.Text.Json;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Art;
using GameEngine.Editor.Operations.Catalog;
using SkiaSharp;

namespace GameEngine.Editor.Mcp.Tests;

public class AssetTests
{
    private const string ComfyUi = "GAMEENGINE_COMFYUI_URL";

    private TemporaryFolder _temporary = null!;
    private EditorSession _session = null!;
    private Dictionary<string, Operation> _operations = null!;

    [SetUp]
    public async Task OpenAProject()
    {
        _temporary = new TemporaryFolder();
        _temporary.Write("games/Art/Art.slnx", "<Solution />");
        _temporary.Write("games/Art/Art.csproj", "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
        _temporary.Write("games/Art/assets.json", """{ "$schema": "./kept.json", "textures": {}, "animations": {}, "sounds": {} }""");
        _temporary.Write("downloads/readme.txt", "x");
        _session = new EditorSession(new EditorSessionOptions
        {
            ProjectsFolder = Path.Combine(_temporary.Path, "games"),
            StateFolder = Path.Combine(_temporary.Path, "state"),
            ImportFolders = [Path.Combine(_temporary.Path, "downloads")]
        });
        _operations = OperationCatalog.For(_session).ToDictionary(operation => operation.Name);
        await Call("project_open", new { name = "Art" });
    }

    [TearDown]
    public async Task Close()
    {
        Environment.SetEnvironmentVariable(ComfyUi, null);
        await _session.DisposeAsync();
        _temporary.Dispose();
    }

    private string Asset(string path) => Path.Combine(_temporary.Path, "games", "Art", "assets", path);

    private string Manifest => File.ReadAllText(Path.Combine(_temporary.Path, "games", "Art", "assets.json"));

    private Task<OperationResult> Call(string operation, object arguments) =>
        _operations[operation].InvokeAsync(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(arguments))!, default);

    private static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Test]
    public async Task PixelArtBecomesAnAnimationTheGameCanName()
    {
        var added = await Call("asset_add", new
        {
            name = "Coin",
            pixels = new
            {
                palette = new Dictionary<string, string> { ["#"] = "#ff0000", ["o"] = "#00ff00" },
                frames = new[] { new[] { "#.", "o#" }, new[] { ".#", "#o" } },
                scale = 3
            }
        });

        using var image = SKBitmap.Decode(Asset("images/Coin.png"));
        Assert.Multiple(() =>
        {
            Assert.That((image.Width, image.Height), Is.EqualTo((12, 6)));
            Assert.That(image.GetPixel(0, 0), Is.EqualTo(SKColors.Red));
            Assert.That(image.GetPixel(4, 0).Alpha, Is.Zero);
            Assert.That(image.GetPixel(10, 4), Is.EqualTo(new SKColor(0, 255, 0)));
            Assert.That(added.Images, Has.Count.EqualTo(1));
            Assert.That(Manifest, Does.Contain("\"frames\": 2").And.Contain("\"frameDelayMs\": 120").And.Contain("./kept.json"));
        });
    }

    [Test]
    public async Task ShapesAreDrawn()
    {
        await Call("asset_add", new
        {
            name = "Ship",
            shapes = new
            {
                width = 40,
                height = 40,
                frames = new[]
                {
                    new object[]
                    {
                        new { kind = "polygon", points = new[] { 20, 0, 40, 40, 0, 40 }, fill = "#0000ff", fillTo = "#0000ff" },
                        new { kind = "text", x = 20, y = 38, text = "I", size = 10, fill = "#ffffff" }
                    }
                }
            }
        });

        using var image = SKBitmap.Decode(Asset("images/Ship.png"));
        Assert.That((image.GetPixel(20, 20), image.GetPixel(1, 1).Alpha), Is.EqualTo((SKColors.Blue, (byte)0)));
    }

    [Test]
    public async Task TonesBecomeASoundFileAndUndoRemovesBoth()
    {
        await Call("asset_add", new { name = "Jump", tones = new[] { new { wave = "square", frequency = 300, toFrequency = 900, seconds = 0.2 } } });
        var made = await File.ReadAllBytesAsync(Asset("sounds/Jump.wav"));
        await Call("undo", new { });

        Assert.Multiple(() =>
        {
            Assert.That(ToneMaker.KindOf(made), Is.EqualTo(".wav"));
            Assert.That(made, Has.Length.EqualTo(44 + (int)(0.2 * 44100) * 2));
            Assert.That(BitConverter.ToInt16(made, 44), Is.Zero, "it starts from silence, so it does not click");
            Assert.That(File.Exists(Asset("sounds/Jump.wav")), Is.False);
            Assert.That(Manifest, Does.Not.Contain("Jump"));
        });
    }

    [Test]
    public async Task FilesComeFromTheProjectFromImportFoldersAndInline()
    {
        await File.WriteAllBytesAsync(Path.Combine(_temporary.Path, "downloads", "strip.png"), Png(90, 30));

        await Call("asset_add", new { name = "Runner", file = Path.Combine(_temporary.Path, "downloads", "strip.png"), frames = 3, frameDelayMs = 80 });
        await Call("asset_add", new { name = "Block", base64 = Convert.ToBase64String(Png(8, 8)) });
        var listed = await Call("assets_list", new { });

        Assert.That(listed.Data["animations"]!.AsArray().Select(animation => (animation!["name"]!.GetValue<string>(), animation["frameSize"]!.GetValue<string>())),
            Is.EqualTo(new[] { ("Runner", "30x30"), ("Block", "8x8") }));
    }

    [Test]
    public async Task ANameIsNotTakenOverByAccident()
    {
        await Call("asset_add", new { name = "Block", base64 = Convert.ToBase64String(Png(8, 8)) });

        Assert.That(async () => await Call("asset_add", new { name = "Block", base64 = Convert.ToBase64String(Png(9, 9)) }),
            Throws.TypeOf<OperationException>().With.Message.Contains("already exists"));
        Assert.That(async () => await Call("asset_add", new { name = "Block", replace = true, base64 = Convert.ToBase64String(Png(9, 9)) }), Throws.Nothing);
    }

    private static IEnumerable<TestCaseData> Mistakes()
    {
        yield return new TestCaseData(new { name = "A" }, "Give exactly one of file");
        yield return new TestCaseData(new { name = "my coin", base64 = "" }, "letters, digits and underscores");
        yield return new TestCaseData(new { name = "A", base64 = "data:image/png;base64,xx" }, "without a 'data:' prefix");
        yield return new TestCaseData(new { name = "A", base64 = Convert.ToBase64String("hello"u8.ToArray()) }, "not a PNG or JPEG");
        yield return new TestCaseData(new { name = "A", base64 = Convert.ToBase64String(Png(10, 4)), frames = 3 }, "does not divide into 3");
        yield return new TestCaseData(new { name = "A", file = "/etc/hosts" }, "outside the folders this server may read");
        yield return new TestCaseData(new { name = "A", file = "../../x.png" }, "cannot contain '..'");
        yield return new TestCaseData(new { name = "A", pixels = new { palette = new { x = "#fff" }, frames = new[] { new[] { "xy" } } } }, "uses 'y', which is not in the palette");
        yield return new TestCaseData(new { name = "A", pixels = new { palette = new { x = "reddish" }, frames = new[] { new[] { "x" } } } }, "not a colour");
        yield return new TestCaseData(new { name = "A", pixels = new { palette = new { x = "#fff" }, frames = new[] { new[] { "xx", "x" } } } }, "the first row is 2");
        yield return new TestCaseData(new { name = "A", shapes = new { width = 9, height = 9, frames = new[] { new[] { new { kind = "rect", x = 1, y = 1, fill = "#fff" } } } } }, "needs 'width'");
        yield return new TestCaseData(new { name = "A", tones = new[] { new { wave = "sine", frequency = 5, seconds = 1 } } }, "tones[0] is out of range");
    }

    [TestCaseSource(nameof(Mistakes))]
    public void AMistakeSaysWhatIsAllowedAndAddsNothing(object arguments, string expected)
    {
        var before = Manifest;

        Assert.That(async () => await Call("asset_add", arguments), Throws.TypeOf<OperationException>().With.Message.Contains(expected));
        Assert.That(Manifest, Is.EqualTo(before));
    }

    [Test]
    public void WithoutComfyUiTheReasonAndTheAlternativesAreGiven()
    {
        Environment.SetEnvironmentVariable(ComfyUi, "http://127.0.0.1:9");

        Assert.That(async () => await Call("asset_add", new { name = "Dragon", generate = new { prompt = "a dragon" } }),
            Throws.TypeOf<OperationException>().With.Message.Contains("Nothing answered at http://127.0.0.1:9").And.Message.Contains("draw with pixels or shapes"));
    }

    [Test]
    public async Task AnImageFromComfyUiIsAddedLikeAnyOther()
    {
        using var listener = new HttpListener();
        var port = Random.Shared.Next(20_000, 60_000);
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var asked = string.Empty;
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                var context = await listener.GetContextAsync();
                if (context.Request.HttpMethod == "POST")
                    asked = await new StreamReader(context.Request.InputStream).ReadToEndAsync();

                var answer = context.Request.Url!.AbsolutePath switch
                {
                    "/system_stats" => "{}"u8.ToArray(),
                    "/prompt" => """{ "prompt_id": "1" }"""u8.ToArray(),
                    "/history/1" => """{ "1": { "outputs": { "7": { "images": [ { "filename": "made.png" } ] } } } }"""u8.ToArray(),
                    _ => Png(64, 64)
                };
                await context.Response.OutputStream.WriteAsync(answer);
                context.Response.Close();
            }
        });
        Environment.SetEnvironmentVariable(ComfyUi, $"http://127.0.0.1:{port}");

        await Call("asset_add", new { name = "Dragon", generate = new { prompt = "a small dragon" } });

        Assert.Multiple(() =>
        {
            Assert.That(asked, Does.Contain("a small dragon"));
            Assert.That(File.Exists(Asset("images/Dragon.png")), Is.True);
        });
    }
}
