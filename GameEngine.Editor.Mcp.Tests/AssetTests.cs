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
            Assert.That(SoundFile.KindOf(made), Is.EqualTo(".wav"));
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

    private string[] Files(string folder) =>
        [.. Directory.EnumerateFiles(Path.Combine(_temporary.Path, "games", "Art", "assets", folder)).Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal)];

    // On a Mac the two spellings are one file, so replacing it and then deleting "the old one"
    // deleted the new one.
    [TestCase("Hero", "hero")]
    [TestCase("hero", "HERO")]
    public async Task ReplacingUnderAnotherSpellingKeepsTheFileAndUndoBringsTheOldOneBack(string first, string second)
    {
        await Call("asset_add", new { name = first, base64 = Convert.ToBase64String(Png(8, 8)) });
        var original = await File.ReadAllBytesAsync(Asset($"images/{first}.png"));

        Assert.That(async () => await Call("asset_add", new { name = second, base64 = Convert.ToBase64String(Png(9, 9)) }),
            Throws.TypeOf<OperationException>().With.Message.Contains($"'{first}' already exists").And.Message.Contains("differ only in case"));
        var replaced = await Call("asset_add", new { name = second, base64 = Convert.ToBase64String(Png(9, 9)), replace = true });

        Assert.Multiple(() =>
        {
            Assert.That(Files("images"), Is.EqualTo(new[] { $"{first}.png" }));
            Assert.That(replaced.Data["animation"]!.GetValue<string>(), Is.EqualTo(first), "the game goes on finding it under the name it uses");
            using var image = SKBitmap.Decode(Asset($"images/{first}.png"));
            Assert.That(image.Width, Is.EqualTo(9));
        });

        await Call("undo", new { });
        Assert.That(await File.ReadAllBytesAsync(Asset($"images/{first}.png")), Is.EqualTo(original));
    }

    [Test]
    public async Task ATemplatePictureWithItsOwnSpellingIsReplacedInPlace()
    {
        _temporary.Write("games/Art/assets.json", """{ "textures": { "TexPlayer": "images/player.png" }, "animations": { "Player": { "texture": "TexPlayer", "frames": 1 } }, "sounds": {} }""");
        Directory.CreateDirectory(Path.GetDirectoryName(Asset("images/player.png"))!);
        await File.WriteAllBytesAsync(Asset("images/player.png"), Png(8, 8));

        await Call("asset_add", new { name = "Player", replace = true, base64 = Convert.ToBase64String(Png(9, 9)) });

        Assert.That(Files("images"), Is.EqualTo(new[] { "player.png" }));
        Assert.That((await Call("assets_list", new { })).Data["problems"]!.AsArray(), Is.Empty);
    }

    [Test]
    public async Task AFileThatNothingNamesIsNotOverwrittenByAccident()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Asset("images/hero.png"))!);
        await File.WriteAllBytesAsync(Asset("images/hero.png"), Png(8, 8));

        Assert.That(async () => await Call("asset_add", new { name = "Hero", base64 = Convert.ToBase64String(Png(9, 9)) }),
            Throws.TypeOf<OperationException>().With.Message.Contains("images/hero.png already exists"));
        Assert.That(await File.ReadAllBytesAsync(Asset("images/hero.png")), Is.EqualTo(Png(8, 8)));
    }

    [Test]
    public async Task APictureThatTwoAnimationsShareStaysForTheOther()
    {
        _temporary.Write("games/Art/assets.json", """
            { "textures": { "TexAll": "images/all.png" }, "animations": { "One": { "texture": "TexAll", "frames": 1 }, "Two": { "texture": "TexAll", "frames": 1 } }, "sounds": {} }
            """);
        Directory.CreateDirectory(Path.GetDirectoryName(Asset("images/all.png"))!);
        await File.WriteAllBytesAsync(Asset("images/all.png"), Png(8, 8));

        await Call("asset_add", new { name = "One", replace = true, base64 = Convert.ToBase64String(Png(9, 9)) });

        var listed = (await Call("assets_list", new { })).Data["animations"]!.AsArray();
        Assert.That(listed.Select(animation => animation!["frameSize"]!.GetValue<string>()), Is.EqualTo(new[] { "9x9", "8x8" }));
    }

    [Test]
    public async Task ATextureThatOnlySoundsLikeTheNewNameKeepsItsPicture()
    {
        _temporary.Write("games/Art/assets.json", """{ "textures": { "TexFoo": "images/bar.png" }, "animations": { "Bar": { "texture": "TexFoo", "frames": 1 } }, "sounds": {} }""");
        Directory.CreateDirectory(Path.GetDirectoryName(Asset("images/bar.png"))!);
        await File.WriteAllBytesAsync(Asset("images/bar.png"), Png(8, 8));

        await Call("asset_add", new { name = "Foo", replace = true, base64 = Convert.ToBase64String(Png(9, 9)) });

        var listed = (await Call("assets_list", new { })).Data["animations"]!.AsArray();
        Assert.That(listed.Select(animation => (animation!["name"]!.GetValue<string>(), animation["frameSize"]!.GetValue<string>())),
            Is.EqualTo(new[] { ("Bar", "8x8"), ("Foo", "9x9") }));
    }

    [Test]
    public async Task ManyAtOnceAreAllKept()
    {
        await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            Task.Run(() => Call("asset_add", new { name = $"Coin{index}", base64 = Convert.ToBase64String(Png(8, 8)) }))));

        Assert.That((await Call("assets_list", new { })).Data["animations"]!.AsArray(), Has.Count.EqualTo(8));
    }

    private static byte[] Noisy(int side)
    {
        using var bitmap = new SKBitmap(side, side);
        var random = new Random(1);
        for (var pixel = 0; pixel < side * side; pixel++)
            bitmap.SetPixel(pixel % side, pixel / side, new SKColor((uint)random.Next() | 0xFF000000));
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] Mp3(int frames) =>
        [.. Enumerable.Repeat((byte[])[0xFF, 0xFB, 0x90, 0x00, .. new byte[413]], frames).SelectMany(frame => frame)];

    private static IEnumerable<TestCaseData> Broken()
    {
        var wav = ToneMaker.ToWav([new Tone { Wave = Wave.Sine, Frequency = 440, Seconds = 0.1 }]);
        yield return new TestCaseData(Noisy(64)[..3000], "cut off").SetArgDisplayNames("half a PNG");
        yield return new TestCaseData(Png(8192, 8192), "million pixels").SetArgDisplayNames("a PNG that fills a phone's memory");
        yield return new TestCaseData("ID3 is how this sentence starts, and it goes on for a while."u8.ToArray(), "cannot be used").SetArgDisplayNames("text that starts like an MP3");
        yield return new TestCaseData(wav[..2000], "cut off").SetArgDisplayNames("half a WAV");
        yield return new TestCaseData(wav[..44], "cut off").SetArgDisplayNames("a WAV with only its header");
        yield return new TestCaseData((byte[])[.. "OggS"u8, .. new byte[40]], "cannot be used").SetArgDisplayNames("an empty OGG page");
        yield return new TestCaseData(Mp3(1), "no MP3 frames").SetArgDisplayNames("one MP3 frame");
    }

    [TestCaseSource(nameof(Broken))]
    public void AFileThatIsNotWholeIsRefused(byte[] content, string expected)
    {
        Assert.That(async () => await Call("asset_add", new { name = "Broken", base64 = Convert.ToBase64String(content) }),
            Throws.TypeOf<OperationException>().With.Message.Contains(expected));
    }

    [Test]
    public async Task AWholeMp3IsTaken()
    {
        await Call("asset_add", new { name = "Song", base64 = Convert.ToBase64String(Mp3(5)) });

        Assert.That(Files("sounds"), Is.EqualTo(new[] { "Song.mp3" }));
    }

    [Test, CancelAfter(5000)]
    public void PixelArtThatWouldBeHugeIsRefusedBeforeItIsDrawn()
    {
        var frame = Enumerable.Repeat(new string('x', 128), 128).ToArray();

        Assert.That(async () => await Call("asset_add", new
        {
            name = "Huge", pixels = new { palette = new { x = "#ffffff" }, frames = Enumerable.Repeat(frame, 64).ToArray(), scale = 8 }
        }), Throws.TypeOf<OperationException>().With.Message.Contains("65536x1024"));
    }

    [Test]
    public async Task WhereEachFileCameFromIsWrittenDown()
    {
        await File.WriteAllBytesAsync(Path.Combine(_temporary.Path, "downloads", "tree.png"), Png(8, 8));
        await Call("asset_add", new { name = "Tree", file = Path.Combine(_temporary.Path, "downloads", "tree.png") });
        var missing = await Call("assets_list", new { });
        await Call("asset_add", new { name = "Tree", file = Path.Combine(_temporary.Path, "downloads", "tree.png"), replace = true, credit = "Kenney, kenney.nl, CC0" });
        await Call("asset_add", new { name = "Beep", tones = new[] { new { wave = "sine", frequency = 440, seconds = 0.1 } } });
        var known = await Call("assets_list", new { });

        var kept = File.ReadAllText(Path.Combine(_temporary.Path, "games", "Art", "asset-sources.json"));
        Assert.Multiple(() =>
        {
            Assert.That(missing.Data["withoutCredit"]!.ToJsonString(), Does.Contain("Tree"));
            Assert.That(known.Data["withoutCredit"], Is.Null);
            Assert.That(kept, Does.Contain("Kenney, kenney.nl, CC0").And.Contain("tree.png").And.Contain("made from tones"));
        });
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
        yield return new TestCaseData(new { name = "A", pixels = new { palette = new { x = "#fff" }, frames = new[] { new[] { "xxxx", "xxxx", "x" } } } }, "most rows have 4");
        yield return new TestCaseData(new { name = "A", shapes = new { width = 9, height = 9, frames = new[] { new[] { new { kind = "rect", x = 1, y = 1, fill = "#fff" } } } } }, "needs 'width'");
        yield return new TestCaseData(new { name = "A", tones = new[] { new { wave = "sine", frequency = 5, seconds = 1 } } }, "tones[0].frequency is 5, and has to be from 20 to 12000 hertz");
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
            Assert.That(File.ReadAllText(Path.Combine(_temporary.Path, "games", "Art", "asset-sources.json")),
                Does.Contain("a small dragon").And.Contain("\"seed\""), "enough to make it again");
        });
    }
}
