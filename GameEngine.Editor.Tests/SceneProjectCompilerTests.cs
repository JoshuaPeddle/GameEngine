using System.Reflection;
using GameEngine.Core;
using GameEngine.Editor.Magic;

namespace GameEngine.Editor.Tests;

// Against the repository's own demo project, because it has what a small fixture would not:
// a reference to another project whose assembly has to be found at load time.
public class SceneProjectCompilerTests
{
    private static string DemoProject => Path.Combine(
        typeof(SceneProjectCompilerTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(fact => fact.Key == "RepositoryRoot").Value!,
        "GameEngine.Demo", "GameEngine.Demo.csproj");

    [Test]
    public async Task AProjectThatReferencesAnotherProjectLoads()
    {
        await using var compiler = new SceneProjectCompiler(DemoProject);

        var compiled = await compiler.CompileAsync();

        Assert.Multiple(() =>
        {
            Assert.That(compiled.SceneTypes.Select(type => type.Name), Does.Contain("ScenePong"));
            Assert.That(compiled.SceneTypes.All(type => type.IsSubclassOf(typeof(Scene))), Is.True,
                "the engine is the editor's own copy, or a preview could not run the scene");
        });
    }

    [Test]
    public async Task AnEditedSceneCompilesAndIsTheOneThatRuns()
    {
        await using var compiler = new SceneProjectCompiler(DemoProject);
        var pong = (await compiler.DiscoverScenesAsync()).Single(scene => scene.Name == "ScenePong");
        var brace = pong.Source.IndexOf('{', pong.Source.IndexOf("class ScenePong", StringComparison.Ordinal));

        var compiled = await compiler.UpdateSceneAsync(pong, pong.Source.Insert(brace + 1, " public static int Edited => 42; "));

        var edited = compiled.SceneTypes.Single(type => type.Name == "ScenePong").GetProperty("Edited")!;
        Assert.That(edited.GetValue(null), Is.EqualTo(42));
    }
}
