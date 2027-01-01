using GameEngine.Editor.ViewModels;

namespace GameEngine.Editor.Tests;

/// <summary>The form shows the usual members of a component. Changing one must not drop the others.</summary>
public class HandWrittenMembersTests
{
    [Test]
    public void AChangeInTheFormKeepsWhatTheFormDoesNotShow()
    {
        var place = new LevelComponentViewModel();
        place.ApplyTypeWithDefaults("CTransform");
        place.RawJson = """{ "type": "CTransform", "position": { "x": 10, "y": 20 }, "onScreen": true }""";
        place.PosX = 30;
        var picture = new LevelComponentViewModel();
        picture.ApplyTypeWithDefaults("CAnimation");
        picture.RawJson = """{ "type": "CAnimation", "animationName": "Hero", "flipX": true }""";
        picture.AnimationName = "Hero2";

        Assert.Multiple(() =>
        {
            Assert.That(place.RawJson, Does.Contain("\"onScreen\": true").And.Contain("\"x\": 30"));
            Assert.That(picture.RawJson, Does.Contain("\"flipX\": true").And.Contain("Hero2"));
        });
    }

    [Test]
    public void AnotherTypeStartsClean()
    {
        var component = new LevelComponentViewModel();
        component.ApplyTypeWithDefaults("CTransform");
        component.RawJson = """{ "type": "CTransform", "position": { "x": 10, "y": 20 }, "onScreen": true }""";
        component.Type = "CAnimation";

        Assert.That(component.RawJson, Does.Not.Contain("onScreen").And.Not.Contain("position"));
    }
}
