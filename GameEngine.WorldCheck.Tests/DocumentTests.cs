using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameEngine.WorldCheck.Tests;

// Whoever writes a capture command or a layer set has only the document, so it must name every key and its examples must load.
public partial class DocumentTests
{
    private static readonly string Text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "21-world-check.md"));

    [GeneratedRegex("```json\\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex Block();

    private static string Example(string holding) => Block().Matches(Text).Select(m => m.Groups[1].Value).Single(b => b.Contains(holding, StringComparison.Ordinal));

    [TestCase(typeof(CaptureRequest), "stratum", "weight")]
    [TestCase(typeof(LayerInfo))]
    [TestCase(typeof(CheckConfig))]
    public void EveryKeyIsNamed(Type type, params string[] own)
    {
        var keys = type.GetProperties().Where(p => p.SetMethod is not null && p.GetMethod?.IsStatic == false).Select(p => JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name)).Except(own);
        Assert.That(keys.Where(k => !Text.Contains($"`{k}`", StringComparison.Ordinal) && !Text.Contains($"\"{k}\"", StringComparison.Ordinal)), Is.Empty);
    }

    [TestCase("mask")]
    [TestCase("(column + 0.5) * size_m / pixels")]
    [TestCase("(row + 0.5) * size_m / pixels")]
    [TestCase("(index + 1)")]
    public void TheRulesThatCannotBeGuessedAreThere(string words) => Assert.That(Text, Does.Contain(words));

    [Test]
    public void TheExampleRequestsAndLayersAreRead()
    {
        string folder = Directory.CreateTempSubdirectory("worldcheck-doc").FullName;
        try
        {
            string At(string name) => Path.Combine(folder, name);
            File.WriteAllText(At("requests.json"), Example("world-check-requests"));
            var requests = RequestFile.Load(At("requests.json")).Requests;
            File.WriteAllText(At("layers.json"), Example("world-check-layers"));
            File.WriteAllText(At("roads.geojson"), Example("LineString"));
            File.WriteAllText(At("photos.geojson"), """{"type":"FeatureCollection","features":[]}""");
            using (var zip = new System.IO.Compression.GZipStream(File.Create(At("ground.u16.gz")), System.IO.Compression.CompressionLevel.Fastest)) zip.Write(new byte[2001 * 2001 * 2]);
            var set = LayerSet.Load(At("layers.json"));
            Assert.Multiple(() =>
            {
                Assert.That(requests.Select(q => q.Size()), Is.EqualTo(new[] { (1024, 1024), (1280, 720) }));
                Assert.That(set.Layers.Select(l => l.Theme), Is.EqualTo(new[] { "roads", "terrain", "photos" }));
                Assert.That(set.Layers[0].Features.Single().Number("width"), Is.EqualTo(8.4));
            });
        }
        finally { Directory.Delete(folder, true); }
    }
}
