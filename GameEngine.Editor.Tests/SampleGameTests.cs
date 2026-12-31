using System.Text.Json;
using Avalonia.Headless.NUnit;
using Avalonia.Platform;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Services;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GameEngine.Editor.Tests;

public class SampleGameTests
{
    private string _folder = null!;

    [SetUp]
    public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("ge-sample-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    private static IEnumerable<SampleGame> Samples => SampleGames.All;

    [TestCaseSource(nameof(Samples))]
    public void ASampleIsAWholeGameThatCompilesByItself(SampleGame sample)
    {
        SampleGames.Fill(sample, _folder);

        var compilation = CSharpCompilation.Create(sample.Key,
            Directory.GetFiles(_folder, "*.cs").Append(null).Select(file => CSharpSyntaxTree.ParseText(
                file == null ? "global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq;" : File.ReadAllText(file))),
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        Assert.That(compilation.GetDiagnostics().Where(problem => problem.Severity == DiagnosticSeverity.Error), Is.Empty);
        Assert.That(compilation.GetTypeByMetadataName($"{sample.Key}.MainScene"), Is.Not.Null);
    }

    // They are played at once, without the word about saves that other games get.
    [TestCaseSource(nameof(Samples))]
    public void ASampleSavesNothing(SampleGame sample)
    {
        SampleGames.Fill(sample, _folder);

        var code = string.Concat(Directory.GetFiles(_folder, "*.cs").Select(File.ReadAllText));
        Assert.That(System.Text.RegularExpressions.Regex.Matches(code, @"\b(File|Directory|FileStream|StreamWriter|GetFolderPath|ApplicationData)\b").Select(match => match.Value), Is.Empty);
    }

    [TestCaseSource(nameof(Samples))]
    public void ASampleNamesEveryFileItHasAndNoOther(SampleGame sample)
    {
        SampleGames.Fill(sample, _folder);

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, "assets.json")));
        var sounds = manifest.RootElement.GetProperty("sounds").EnumerateObject().Select(sound => sound.Value.GetString()!);
        var textures = manifest.RootElement.GetProperty("textures").EnumerateObject().ToDictionary(texture => texture.Name, texture => texture.Value.GetString()!);
        var used = manifest.RootElement.GetProperty("animations").EnumerateObject().Select(animation => animation.Value.GetProperty("texture").GetString()!).ToHashSet();
        var files = Directory.GetFiles(Path.Combine(_folder, "assets"), "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(Path.Combine(_folder, "assets"), file).Replace('\\', '/'));

        Assert.Multiple(() =>
        {
            Assert.That(textures.Values.Concat(sounds).Order(), Is.EqualTo(files.Order()));
            Assert.That(used.Order(), Is.EqualTo(textures.Keys.Order()));
        });
    }

    // Read from the code, because a picture that is missing shows only once the game is played.
    [TestCaseSource(nameof(Samples))]
    public void EveryPictureTheCodeAsksForByNameIsThere(SampleGame sample)
    {
        SampleGames.Fill(sample, _folder);

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, "assets.json")));
        var animations = manifest.RootElement.GetProperty("animations").EnumerateObject().Select(animation => animation.Name).ToHashSet();
        var code = string.Concat(Directory.GetFiles(_folder, "*.cs").Select(File.ReadAllText));
        var asked = System.Text.RegularExpressions.Regex.Matches(code, "GetAnimation\\(\"(?<name>\\w+)\"").Select(match => match.Groups["name"].Value)
            .Where(name => !code.Contains($"\"{name}\" +"));
        var begun = System.Text.RegularExpressions.Regex.Matches(code, "GetAnimation\\((\"(?<name>\\w+)\" \\+|\\$\"(?<name>\\w+)\\{)").Select(match => match.Groups["name"].Value);

        Assert.That(asked.Where(name => !animations.Contains(name)), Is.Empty);
        Assert.That(begun.Where(name => !animations.Any(animation => animation.StartsWith(name, StringComparison.Ordinal))), Is.Empty);
    }

    [Test]
    public async Task ASampleThatWasLeftHalfMadeIsFinishedNextTime()
    {
        var sample = SampleGames.All.Single(one => one.Key == "Snake");
        var project = ProjectCreator.ProjectPathFor(_folder, sample.Key);
        Directory.CreateDirectory(Path.GetDirectoryName(project)!);
        File.WriteAllText(project, "<Project />");
        File.WriteAllText(Path.Combine(_folder, "Snake.unfinished"), "");

        var made = await SampleGames.PrepareAsync(sample, _folder, null);
        var scene = Path.Combine(Path.GetDirectoryName(project)!, "MainScene.cs");
        Assert.That((made.Success, File.Exists(scene)), Is.EqualTo((true, true)));

        File.WriteAllText(scene, "// mine");
        await SampleGames.PrepareAsync(sample, _folder, null);
        Assert.That(File.ReadAllText(scene), Is.EqualTo("// mine"), "a whole sample belongs to whoever plays with it");
    }

    [TestCaseSource(nameof(Samples))]
    public void ASampleNamedLikeAGameCanBeMade(SampleGame sample) => Assert.That(ProjectCreator.Validate(sample.Key), Is.Null);

    [AvaloniaTest]
    public void EverySampleHasAPicture() => Assert.That(SampleGames.All.Where(sample => !AssetLoader.Exists(sample.Picture)), Is.Empty);

    [Test]
    public void TheEntryForAnyOtherAssistantIsWholeAndNeedsNoShell()
    {
        using var entry = JsonDocument.Parse(Product.ConnectOther(_folder));
        var server = entry.RootElement.GetProperty("mcpServers").GetProperty(Product.Tool);

        Assert.Multiple(() =>
        {
            Assert.That(Path.IsPathFullyQualified(server.GetProperty("command").GetString()!), Is.True);
            Assert.That(server.GetProperty("args").EnumerateArray().Select(argument => argument.GetString()), Is.EqualTo(new[] { "mcp", "--projects", _folder }));
        });
    }
}
