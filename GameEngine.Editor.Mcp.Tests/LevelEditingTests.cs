using System.Text.Json.Nodes;
using GameEngine.Core.Utils;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Levels;
using GameEngine.Editor.Operations.Projects;

namespace GameEngine.Editor.Mcp.Tests;

public class LevelEditingTests
{
    private const string ThreeEntities = """
        { "$schema": "x", "metadata": { "name": "Kept", "properties": { "music": "calm" } }, "entities": [
          { "tag": "wall", "components": [ { "type": "CTransform", "Position": { "x": 1, "y": 2 }, "layer": 3 } ] },
          { "tag": "coin", "components": [ { "type": "CTransform", "position": { "x": 5, "y": 5 } } ] },
          { "tag": "coin", "components": [ { "type": "CTransform", "position": { "x": 6, "y": 6 } } ] } ] }
        """;

    private static LevelFile Apply(params LevelChange[] changes) =>
        LevelEditing.Apply(ContentCheck.ParseLevel(ThreeEntities), changes);

    private static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();

    private static string Component(LevelFile level, int entity) => level.Entities[entity].Components[0].Data.GetRawText();

    [Test]
    public void SettingOnePropertyKeepsTheOthersAndItsSpelling()
    {
        var level = Apply(new LevelChange
        {
            Action = LevelAction.Set, Entity = 1, Component = Json("""{ "type": "CTransform", "position": { "x": 9, "y": 9 } }""")
        });

        Assert.That(Component(level, 0), Is.EqualTo("""{"type":"CTransform","Position":{"x":9,"y":9},"layer":3}"""));
    }

    [Test]
    public void NullClearsAProperty()
    {
        var level = Apply(new LevelChange
        {
            Action = LevelAction.Set, Entity = 1, Component = Json("""{ "type": "CTransform", "layer": null }""")
        });

        Assert.That(Component(level, 0), Does.Not.Contain("layer"));
    }

    [Test]
    public void NumbersMeanTheLevelAsItWasBeforeTheCall()
    {
        var level = Apply(
            new LevelChange { Action = LevelAction.Remove, Entity = 1 },
            new LevelChange { Action = LevelAction.Retag, Entity = 3, NewTag = "gem" });

        Assert.That(level.Entities.Select(entity => entity.Tag), Is.EqualTo(new[] { "coin", "gem" }));
    }

    [Test]
    public void ATagActsOnEveryEntityThatHasIt()
    {
        var level = Apply(new LevelChange
        {
            Action = LevelAction.Set, Tag = "coin", Component = Json("""{ "type": "CGravity", "acceleration": 10 }""")
        });

        Assert.That(level.Entities.Skip(1).All(entity => entity.Components.Count == 2), Is.True);
    }

    [Test]
    public void AGridLaysOutCopies()
    {
        var level = Apply(new LevelChange
        {
            Action = LevelAction.Add,
            Tag = "tile",
            To = 1,
            Components = [Json("""{ "type": "CTransform", "position": { "x": 10, "y": 20 } }""")],
            Repeat = new LevelGrid { Columns = 2, Rows = 2, StepX = 32, StepY = 16 }
        });

        Assert.Multiple(() =>
        {
            Assert.That(level.Entities.Take(5).Select(entity => entity.Tag), Is.EqualTo(new[] { "tile", "tile", "tile", "tile", "wall" }));
            Assert.That(Component(level, 3), Does.Contain("""{"x":42,"y":36}"""));
        });
    }

    [Test]
    public void EverythingNotEditedSurvives()
    {
        var level = Apply(new LevelChange { Action = LevelAction.Metadata, Metadata = Json("""{ "version": "2.0" }""") });

        Assert.Multiple(() =>
        {
            Assert.That(level.Schema, Is.EqualTo("x"));
            Assert.That((level.Metadata.Name, level.Metadata.Version), Is.EqualTo(("Kept", "2.0")));
            Assert.That(level.ToJson(), Does.Contain("\"music\": \"calm\""));
        });
    }

    private static IEnumerable<TestCaseData> Mistakes()
    {
        yield return new TestCaseData(new LevelChange { Action = LevelAction.Remove, Entity = 9 }, "There is no entity 9");
        yield return new TestCaseData(new LevelChange { Action = LevelAction.Remove, Tag = "ghost" }, "Tags in this level: coin, wall");
        yield return new TestCaseData(new LevelChange { Action = LevelAction.Remove }, "Say what to act on");
        yield return new TestCaseData(new LevelChange { Action = LevelAction.Remove, Entity = 1, Tag = "coin" }, "tagged 'wall', not 'coin'");
        yield return new TestCaseData(new LevelChange { Action = LevelAction.Unset, Entity = 1, Type = "CText" }, "It has: CTransform");
        yield return new TestCaseData(new LevelChange { Action = LevelAction.Add, Tag = "x", Components = [Json("{}")] }, "needs a \"type\"");
        yield return new TestCaseData(new LevelChange { Action = LevelAction.Move, Entity = 1, To = 7 }, "'to' must be from 1 to 3");
        yield return new TestCaseData(new LevelChange { Action = LevelAction.Metadata, Metadata = Json("""{ "colour": 1 }""") }, "Known keys: name");
        yield return new TestCaseData(
            new LevelChange { Action = LevelAction.Add, Tag = "x", Repeat = new LevelGrid { Columns = 100000 } }, "at most 5000 copies");
    }

    [TestCaseSource(nameof(Mistakes))]
    public void AMistakeSaysWhichChangeAndWhatIsAllowed(LevelChange change, string expected)
    {
        Assert.That(() => Apply(change),
            Throws.TypeOf<OperationException>().With.Message.Contains(expected).And.Message.StartsWith("changes[0]"));
    }
}
