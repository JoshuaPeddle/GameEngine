using System.Text.Json;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Art;
using GameEngine.Editor.Operations.Catalog;
using SkiaSharp;

namespace GameEngine.Editor.Mcp.Tests;

// The tools must not suit one assistant better than another. Every call in here that is taken
// was sent by a real one that had never seen these tools, and was refused at the time.
public class NeutralClientTests
{
    private TemporaryFolder _temporary = null!;
    private EditorSession _session = null!;
    private Dictionary<string, Operation> _operations = null!;

    [SetUp]
    public async Task OpenAProject()
    {
        _temporary = new TemporaryFolder();
        _temporary.Write("games/Any/Any.slnx", "<Solution />");
        _temporary.Write("games/Any/Any.csproj", "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
        _temporary.Write("games/Any/assets.json", """{ "textures": {}, "animations": {}, "sounds": {} }""");
        _temporary.Write("games/Any/a.cs", "int one = 1;\nint two = 2;\n");
        _temporary.Write("games/Any/b.cs", "class B\n{\n    void Run()\n    {\n        Go(1);\n    }\n}\n");
        _temporary.Write("games/Any/tests/SceneHarness.cs", "class SceneHarness;");
        _session = new EditorSession(new EditorSessionOptions
        {
            ProjectsFolder = Path.Combine(_temporary.Path, "games"), StateFolder = Path.Combine(_temporary.Path, "state")
        });
        _operations = OperationCatalog.For(_session).ToDictionary(operation => operation.Name);
        await Call("project_open", """{ "name": "Any" }""");
    }

    [TearDown]
    public async Task Close()
    {
        await _session.DisposeAsync();
        _temporary.Dispose();
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_temporary.Path, "games", "Any", path));

    private Task<OperationResult> Call(string operation, string arguments) =>
        _operations[operation].InvokeAsync(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!, default);

    private async Task<string> Refused(string operation, string arguments)
    {
        try
        {
            return (await Call(operation, arguments)).ToJson() + " WAS ACCEPTED";
        }
        catch (OperationException problem)
        {
            return problem.Message;
        }
    }

    [TestCase("""{ "path": "a.cs", "edits": [{ "old_string": "one = 1", "new_string": "one = 9" }] }""")]
    [TestCase("""{ "path": "a.cs", "edits": [{ "path": "a.cs", "old": "one = 1", "new": "one = 9" }] }""")]
    [TestCase("""{ "edits": [{ "file_path": "a.cs", "oldText": "one = 1", "newText": "one = 9", "replace_all": "false" }] }""")]
    [TestCase("""{ "file_path": "a.cs", "old_string": "one = 1", "new_string": "one = 9" }""")]
    [TestCase("""{ "file_path": "a.cs", "old_string": "one = 1", "new_string": "one = 9", "expected_replacements": 1 }""")]
    [TestCase("""{ "command": "str_replace", "path": "a.cs", "old_str": "one = 1", "new_str": "one = 9" }""")]
    [TestCase("""{ "file": "a.cs", "edits": "[{\"find\": \"one = 1\", \"replace\": \"one = 9\"}]" }""")]
    [TestCase("""{ "path": "a.cs", "edits": { "find": "one = 1", "replace": "one = 9" } }""")]
    public async Task AnEditInTheWordsOfOtherToolsIsTheSameEdit(string arguments)
    {
        await Call("files_edit", arguments);

        Assert.That(Read("a.cs"), Is.EqualTo("int one = 9;\nint two = 2;\n"));
    }

    // These could be about lines, positions or anything else, so nothing is guessed.
    [TestCase("""{ "path": "n.txt", "edits": [{ "from": 10, "to": 20 }] }""", "edits[0] has no 'from'")]
    [TestCase("""{ "path": "n.txt", "edits": [{ "from": "10", "to": "20" }] }""", "edits[0] has no 'from'")]
    [TestCase("""{ "path": "n.txt", "edits": [{ "before": "10", "after": "20" }] }""", "edits[0] has no 'before'")]
    [TestCase("""{ "path": "n.txt", "edits": [{ "find": 10, "replace": 20 }] }""", "edits[0].find must be a string, but was 10")]
    [TestCase("""{ "path": "n.txt", "old_string": "1", "new_string": "9", "expected_replacements": 2 }""", "occurs 3 times in n.txt, not 2")]
    [TestCase("""{ "command": "insert", "path": "n.txt", "old_str": "10", "new_str": "20" }""", "has no 'command'")]
    public async Task AnEditThatCouldMeanSomethingElseIsRefused(string arguments, string expected)
    {
        _temporary.Write("games/Any/n.txt", "10 11 of 30");
        await Call("files_read", """{ "path": "n.txt" }""");

        Assert.That(await Refused("files_edit", arguments), Does.Contain(expected));
        Assert.That(Read("n.txt"), Is.EqualTo("10 11 of 30"));
    }

    [Test]
    public async Task AnEditCanSayHowOftenItsTextOccurs()
    {
        _temporary.Write("games/Any/n.txt", "10 10 of 30");

        await Call("files_edit", """{ "path": "n.txt", "old_string": "10", "new_string": "12", "expected_replacements": 2 }""");

        Assert.That(Read("n.txt"), Is.EqualTo("12 12 of 30"));
    }

    private const string DoorMap = """{ "action": "map", "map": { "tileSize": 32, "rows": ["...", ".D.", "###"], "legend": { "#": { "tag": "floor", "components": [{ "type": "CBoundingBox", "size": { "x": 32, "y": 32 }, "blockVision": true, "blockMovement": true }] }, "D": { "tag": "door", ALIGN "components": [{ "type": "CTransform", "position": { "x": 0, "y": 0 }, "layer": 3 }, { "type": "CBoundingBox", "size": { "x": 32, "y": 64 }, "blockVision": false, "blockMovement": false }] } } } }""";

    // A door two cells tall. Its cell is from 32 to 64, and the floor starts at 64.
    [TestCase("", 16, true)]
    [TestCase("\"align\": \"center\",", 16, false)]
    [TestCase("\"align\": \"bottom\",", 0, false)]
    [TestCase("\"align\": \"topLeft\",", 32, false)]
    public async Task ABoxLargerThanACellStandsWhereItIsToldTo(string align, double top, bool warned)
    {
        var answer = (await Call("level_edit", $$"""{ "level": "levels/one.json", "create": true, "changes": [{{DoorMap.Replace("ALIGN", align)}}] }""")).ToJson();
        var level = GameEngine.Core.Utils.LevelFile.LoadFromJson(Read(answer.Contains("\"path\":\"levels/one.json\"") ? "levels/one.json" : "missing"));
        var transform = level.Entities.Single(entity => entity.Tag == "door").Components.Single(component => component.Type == "CTransform").Data;

        Assert.Multiple(() =>
        {
            Assert.That(transform.GetProperty("position").GetProperty("x").GetDouble(), Is.EqualTo(32));
            Assert.That(transform.GetProperty("position").GetProperty("y").GetDouble(), Is.EqualTo(top));
            Assert.That(transform.GetProperty("layer").GetInt32(), Is.EqualTo(3), "the rest of a CTransform is kept");
            Assert.That(answer, Does.Contain("was not used, because the cell gives it"));
            Assert.That(answer.Contains("larger than a cell of 32"), Is.EqualTo(warned));
        });
    }

    [Test]
    public async Task AListSentAsTextIsReadAndSaysWhereItIsBroken()
    {
        var text = JsonSerializer.Serialize($"[{DoorMap.Replace("ALIGN", string.Empty)}]");
        var broken = JsonSerializer.Serialize("[" + DoorMap.Replace("ALIGN", string.Empty) + "}]");

        var refused = await Refused("level_edit", $$"""{ "level": "levels/two.json", "create": true, "changes": {{broken}} }""");
        await Call("level_edit", $$"""{ "level": "levels/two.json", "create": true, "changes": {{text}} }""");

        Assert.That(refused, Does.Contain("not valid JSON").And.Contain("Brackets that do not match").And.Contain("\"blockMovement\": false }] } } } }"));
        Assert.That(Read("levels/two.json"), Does.Contain("door"));
    }

    [Test]
    public async Task ALevelWhoseTextDoesNotMatchPointsToTheToolForLevels()
    {
        await Call("level_edit", $$"""{ "level": "levels/one.json", "create": true, "changes": [{{DoorMap.Replace("ALIGN", string.Empty)}}] }""");

        Assert.That(await Refused("files_edit", """{ "path": "levels/one.json", "old_string": "..D..", "new_string": "D...." }"""), Does.Contain("level_edit is easier"));
        Assert.That(await Refused("files_edit", """{ "path": "b.cs", "old_string": "Go(12)", "new_string": "" }"""), Does.Not.Contain("level_edit"));
    }

    [Test]
    public async Task WhatWasAddedIsNamedByAPathThatCanBePassedOn()
    {
        var added = System.Text.Json.Nodes.JsonNode.Parse((await Call("asset_add", """{ "name": "Dot", "pixels": { "palette": { "#": "#1d2b53" }, "frames": [["##", "##"]] } }""")).ToJson())!;

        Assert.That((await Call("files_read", $$"""{ "path": "{{added["file"]}}" }""")).ToJson(), Does.Not.Contain("does not exist"));
    }

    [Test]
    public async Task SeveralFilesChangeTogetherOrNotAtAll()
    {
        var refused = await Refused("files_edit", """{ "edits": [{ "path": "a.cs", "find": "one = 1", "replace": "one = 9" }, { "path": "b.cs", "find": "Stop()", "replace": "" }] }""");
        Assert.That(Read("a.cs"), Does.Contain("one = 1"), refused);

        await Call("files_edit", """{ "edits": [{ "path": "a.cs", "find": "one = 1", "replace": "one = 9" }, { "path": "b.cs", "find": "Go(1)", "replace": "Go(2)" }] }""");
        await Call("undo", "{}");

        Assert.That((Read("a.cs"), Read("b.cs")), Is.EqualTo(("int one = 1;\nint two = 2;\n", "class B\n{\n    void Run()\n    {\n        Go(1);\n    }\n}\n")));
    }

    [Test]
    public async Task TextThatIsNearlyThereIsShown()
    {
        var spaces = await Refused("files_edit", """{ "path": "b.cs", "edits": [{ "find": "void Run()\n{\n    Go(1);", "replace": "" }] }""");
        var other = await Refused("files_edit", """{ "path": "b.cs", "edits": [{ "find": "        Go(12);", "replace": "" }] }""");

        Assert.Multiple(() =>
        {
            Assert.That(spaces, Does.Contain("only in indentation").And.Contain("    void Run()\n    {\n        Go(1);"));
            Assert.That(other, Does.Contain("nearest text in the file is:\n        Go(1);"));
        });
    }

    private async Task<SKBitmap> Drawn(string shapes)
    {
        await Call("asset_add", $$"""{ "name": "Shape", "replace": "True", "shapes": {{shapes}} }""");
        return SKBitmap.Decode(Path.Combine(_temporary.Path, "games", "Any", "assets", "images", "Shape.png"));
    }

    [TestCase("""{ "size": [64, 64], "frames": [[{ "type": "circle", "cx": 32, "cy": 32, "r": 16, "fill": "#ffcc00" }]] }""")]
    [TestCase("""{ "width": 64, "shapes": [{ "kind": "circle", "x": 32, "y": 32, "radius": 16, "color": "#ffcc00" }] }""")]
    [TestCase("""{ "size": 64, "frames": [{ "kind": "ellipse", "cx": 32, "cy": 32, "rx": 16, "ry": 16, "fill": "#ffcc00" }] }""")]
    [TestCase("""{ "width": "64", "height": "64", "frames": [[{ "kind": "Oval", "x": 16, "y": 16, "width": 32, "height": 32, "fill": "#ffcc00" }]] }""")]
    public async Task ACircleIsACircleInAnyOfTheCommonWords(string shapes)
    {
        using var image = await Drawn(shapes);

        Assert.Multiple(() =>
        {
            Assert.That((image.Width, image.Height), Is.EqualTo((64, 64)));
            Assert.That(image.GetPixel(32, 32), Is.EqualTo(new SKColor(0xFF, 0xCC, 0x00)));
            Assert.That(image.GetPixel(32, 18).Alpha, Is.EqualTo(255));
            Assert.That((image.GetPixel(18, 18).Alpha, image.GetPixel(32, 12).Alpha), Is.EqualTo(((byte)0, (byte)0)));
        });
    }

    [Test]
    public async Task APictureIsAlsoDescribedForWhoeverIsNotShownIt()
    {
        var added = await Call("asset_add", """{ "name": "Half", "shapes": { "size": 64, "shapes": [{ "kind": "rect", "x": 0, "y": 32, "width": 64, "height": 32, "fill": "#ff0000" }] } }""");
        var blank = await Call("asset_add", """{ "name": "Blank", "shapes": { "size": 64, "shapes": [{ "kind": "rect", "x": 90, "y": 90, "width": 5, "height": 5, "fill": "#ff0000" }] } }""");

        Assert.That(added.Data["looks"]!.ToJsonString(), Is.EqualTo("""{"size":"64x64","paintedPercent":50,"paintedArea":"x 0 to 64, y 32 to 64","mainColours":["#ff0000 100%"]}"""));
        Assert.That(blank.Data["looks"]!["paintedPercent"]!.GetValue<int>(), Is.Zero, "a picture drawn outside its frame is noticed without seeing it");
    }

    // Two answers to one question. Picking one of them would draw something nobody asked for.
    [TestCase("""{ "size": 64, "shapes": [{ "kind": "circle", "cx": 32, "cy": 32, "r": 16, "width": 10, "fill": "#ffffff" }] }""", "shapes.frames[0][0] has r 16 and width / 2 5, which contradict")]
    [TestCase("""{ "size": 64, "shapes": [{ "kind": "circle", "cx": 32, "x": 10, "cy": 32, "r": 16, "fill": "#ffffff" }] }""", "shapes.frames[0][0] has cx 32 and x 10, which contradict")]
    [TestCase("""{ "size": 64, "width": 32, "shapes": [{ "kind": "circle", "cx": 32, "cy": 32, "r": 16, "fill": "#ffffff" }] }""", "size is 64 and its width is 32, which contradict")]
    [TestCase("""{ "size": 64, "shapes": [{ "kind": "circle", "cx": 32, "cy": 32, "r": 16, "fill": "none" }] }""", "needs a fill or a stroke")]
    public async Task AContradictionIsRefusedAndNotSettled(string shapes, string expected) =>
        Assert.That(await Refused("asset_add", $$"""{ "name": "Odd", "shapes": {{shapes}} }"""), Does.Contain(expected));

    [Test]
    public async Task ACircleWithoutAPlaceIsInTheMiddleAndThatIsSaid()
    {
        var answer = await Call("asset_add", """{ "name": "Dot", "shapes": { "size": 28, "shapes": [{ "kind": "circle", "r": 14, "fill": "#ffcc00" }] } }""");
        using var image = SKBitmap.Decode(answer.Images[0].Bytes);

        Assert.That((image.GetPixel(14, 14).Alpha, image.GetPixel(14, 1).Alpha, image.GetPixel(0, 0).Alpha), Is.EqualTo(((byte)255, (byte)255, (byte)0)));
        Assert.That(answer.Summary, Does.Contain("without cx and cy, so it was put in the middle"));
    }

    [TestCase("""{ "kind": "circle", "x": 32, "y": 32, "width": 32, "fill": "#ffcc00", "stroke": "none" }""")]
    [TestCase("""{ "kind": "circle", "cx": 32, "cy": 32, "r": 16, "x": 32, "width": 32, "fill": "#ffcc00" }""")]
    public async Task ACirclesPositionIsAlwaysItsMiddle(string circle)
    {
        using var image = await Drawn($$"""{ "size": 64, "shapes": [{{circle}}] }""");

        Assert.That((image.GetPixel(32, 18).Alpha, image.GetPixel(46, 32).Alpha, image.GetPixel(32, 50).Alpha), Is.EqualTo(((byte)255, (byte)255, (byte)0)));
    }

    [TestCase("""[{ "frequency": 440, "duration": 250 }]""", "tones[0].seconds is 250, and has to be from 0.01 to 5. For 250 milliseconds, write 0.25.")]
    [TestCase("""[{ "frequency": 440, "ms": 100, "seconds": 0.2 }]""", "A tone has ms 100 and seconds 0.2, which contradict")]
    [TestCase("""[{ "frequency": 440, "seconds": 0.2, "volume": 80 }]""", "tones[0].volume is 80, and has to be from 0 to 1")]
    public async Task AToneSaysWhichNumberIsWrong(string tones, string expected) =>
        Assert.That(await Refused("asset_add", $$"""{ "name": "Odd", "tones": {{tones}} }"""), Does.Contain(expected));

    [Test]
    public async Task LinesAndSvgPointsAreDrawn()
    {
        using var image = await Drawn("""
            { "size": 40, "shapes": [
                { "type": "line", "x1": 0, "y1": 5, "x2": 40, "y2": 5, "stroke": "#ff0000", "stroke-width": 4 },
                { "kind": "line", "points": [0, 38, 40, 38], "stroke": "#ffffff", "strokeWidth": 2 },
                { "type": "polygon", "points": "0,20 40,20 40,40 0,40", "fill": "#0000ff" },
                { "type": "polygon", "points": [[0, 12], [40, 12], [40, 16], [0, 16]], "fill": "#00ff00" } ] }
            """);

        Assert.That((image.GetPixel(20, 5), image.GetPixel(20, 30), image.GetPixel(20, 14)), Is.EqualTo((SKColors.Red, SKColors.Blue, new SKColor(0, 255, 0))));
    }

    [TestCase("""[{ "wave": "square", "frequency": 660, "duration": 0.07 }]""", 0.07)]
    [TestCase("""[{ "type": "sawtooth", "freq": "440", "durationMs": 100 }]""", 0.1)]
    [TestCase("""{ "frequency": 440, "seconds": 0.2 }""", 0.2)]
    [TestCase("""[{ "wave": "noise", "seconds": 0.1 }]""", 0.1)]
    public async Task TonesAreUnderstoodInTheWordsOfWebAudio(string tones, double seconds)
    {
        await Call("asset_add", $$"""{ "name": "Beep", "tones": {{tones}} }""");

        var made = await File.ReadAllBytesAsync(Path.Combine(_temporary.Path, "games", "Any", "assets", "sounds", "Beep.wav"));
        Assert.That((made.Length - 44) / 2 / 44_100.0, Is.EqualTo(seconds).Within(0.001));
    }

    [TestCase("""{ "rows": ["#.", ".#"], "colors": { "#": "#ffffff" }, "scale": 1 }""", 2)]
    [TestCase("""{ "frames": ["#.\n.#", ".#\n#."], "palette": { "#": "#ffffff" }, "scale": 1 }""", 4)]
    public async Task PixelsComeAsRowsOrAsText(string pixels, int width)
    {
        await Call("asset_add", $$"""{ "name": "Dots", "pixels": {{pixels}} }""");

        using var image = SKBitmap.Decode(Path.Combine(_temporary.Path, "games", "Any", "assets", "images", "Dots.png"));
        Assert.That((image.Width, image.Height), Is.EqualTo((width, 2)));
    }

    [Test]
    public async Task EveryMistakeOfACallIsNamedAtOnceWithACompleteExample()
    {
        var refused = await Refused("asset_add", """{ "name": "A", "tones": [{ "wave": "wobbly", "loudness": 3 }], "frames": "many" }""");

        Assert.Multiple(() =>
        {
            Assert.That(refused, Does.Contain("tones[0].wave must be one of"));
            Assert.That(refused, Does.Contain("tones[0] has no 'loudness'"));
            Assert.That(refused, Does.Contain("tones[0] needs 'frequency'"));
            Assert.That(refused, Does.Contain("frames must be a whole number"));
            Assert.That(refused, Does.Contain("A complete call looks like {\"name\":\"Coin\""));
        });
    }

    [Test]
    public async Task WhatIsKnownIsAnsweredBesideWhatIsNot()
    {
        var answer = (await Call("engine_reference", """{ "topics": ["Entity", "SKBitmap", "SceneHarness", "Nonsense"] }""")).Data;

        Assert.Multiple(() =>
        {
            Assert.That(answer["text"]!.GetValue<string>(), Does.Contain("# Entity").And.Contain("namespace SkiaSharp"));
            Assert.That(string.Join(" ", answer["notFound"]!.AsArray()), Does.Contain("tests/SceneHarness.cs").And.Contain("'Nonsense'"));
        });
    }

    [Test]
    public async Task ALevelIsDrawnWithCharacters()
    {
        const string map = """
            { "level": "one", "create": true, "changes": [{ "action": "map", "map": { "tileSize": 32, "rows": ["##.", "#o#"], "replace": true, "legend": {
                "#": { "tag": "wall", "components": [{ "type": "CBoundingBox", "size": { "x": 32, "y": 32 }, "blockMovement": true, "blockVision": false }] },
                "o": { "tag": "pickup", "components": [{ "type": "CBoundingBox", "size": { "x": 16, "y": 16 }, "blockMovement": false, "blockVision": false }] } } } }] }
            """;
        await Call("level_edit", map);
        await Call("level_edit", map);

        var level = await Call("level_read", """{ "level": "one", "limit": 50 }""");
        var pickup = level.Data["entities"]!.AsArray().Single(entity => entity!["tag"]!.GetValue<string>() == "pickup")!;
        Assert.Multiple(() =>
        {
            Assert.That(level.Data["tags"]!.ToJsonString(), Is.EqualTo("""{"pickup":1,"wall":4}"""), "sending the map again replaces it");
            Assert.That(pickup["components"]![0]!["position"]!.ToJsonString(), Is.EqualTo("""{"x":40,"y":40}"""), "a smaller box stands in the middle of its cell");
        });

        var refused = await Refused("level_edit", """{ "level": "one", "changes": [{ "action": "map", "map": { "tileSize": 32, "rows": ["#x"], "legend": { "#": { "tag": "wall" } } } }] }""");
        Assert.That(refused, Does.Contain("map.rows[0] has 'x' at column 2"));
    }

    // Some clients cannot read these, drop them, or refuse the whole tool because of them.
    [Test]
    public void EverySchemaUsesOnlyWhatEveryClientUnderstands()
    {
        string[] allowed = ["type", "properties", "required", "items", "enum", "description", "additionalProperties"];
        var strange = new List<string>();

        void Look(JsonNode? node, string where)
        {
            if (node is not JsonObject schema)
                return;

            strange.AddRange(schema.Select(property => property.Key).Except(allowed).Select(word => $"{where}: {word}"));
            if (schema["type"] is not JsonValue)
                strange.Add($"{where}: no single type");
            foreach (var (name, property) in schema["properties"]?.AsObject() ?? [])
                Look(property, $"{where}.{name}");
            Look(schema["items"], $"{where}[]");
            Look(schema["additionalProperties"] as JsonObject, $"{where}{{}}");
        }

        foreach (var operation in _operations.Values)
            Look(operation.Schema, operation.Name);

        Assert.That(strange, Is.Empty);
    }

    [Test]
    public void EveryToolIsNamedAndDescribedForAnyClient()
    {
        string[] onlyOneClientHas = ["Claude", "Codex", "your Bash", "TodoWrite", "subagent", "slash command"];

        Assert.Multiple(() =>
        {
            Assert.That(_operations, Has.Count.LessThanOrEqualTo(30), "some clients take 40 tools in all, from every server together");
            foreach (var operation in _operations.Values)
            {
                Assert.That(operation.Name, Does.Match("^[a-z][a-z_]{2,40}$"));
                Assert.That(operation.Description, Has.Length.LessThanOrEqualTo(1900), operation.Name);
                foreach (var word in onlyOneClientHas)
                    Assert.That(operation.Description + operation.Schema.ToJsonString(), Does.Not.Contain(word), operation.Name);
            }
        });
    }

    [Test]
    public void EveryExampleIsACallThatWouldBeTaken()
    {
        foreach (var operation in _operations.Values.Where(operation => operation.Facts.Example != null))
        {
            foreach (var example in operation.Facts.Example!.Split(" or {").Select((part, index) => index == 0 ? part : "{" + part))
            {
                var given = JsonSerializer.Deserialize<JsonElement>(example);
                Assert.That(OperationSchema.Problems(operation.Schema, given, operation.Name), Is.Empty, $"{operation.Name}: {example}");
            }
        }
    }
}
