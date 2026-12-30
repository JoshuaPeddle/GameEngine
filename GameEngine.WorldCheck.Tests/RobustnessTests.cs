using System.Diagnostics;
using GameEngine.WorldCheck.Synthetic;
using SkiaSharp;

namespace GameEngine.WorldCheck.Tests;

public class RobustnessTests
{
    private string _folder = "";

    [SetUp]
    public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("worldcheck-robust").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_folder, true);

    private string Write(string name, string text)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private string Package(string projection = "", string roads = """{"type":"FeatureCollection","features":[]}""")
    {
        Write("roads.geojson", roads);
        return Write("package.json", $$"""{"format":"world-check-layers","version":1,"projection":"{{projection}}","layers":[{"id":"roads","theme":"roads","type":"lines","file":"roads.geojson"}]}""");
    }

    private static (int Code, string Error) Tool(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardError = true, RedirectStandardOutput = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "worldcheck.dll"));
        foreach (string a in arguments) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        output.Wait();
        return (process.ExitCode, error);
    }

    [Test]
    public void AMalformedLayerEndsWithCodeTwoAndOneLine()
    {
        Package(roads: "{ not json");
        var (code, error) = Tool("run", Write("check.json", """{"package":"package.json"}"""), "--out", Path.Combine(_folder, "out"));
        Assert.Multiple(() => { Assert.That(code, Is.EqualTo(2)); Assert.That(error, Does.Contain("roads").And.Not.Contain("   at ")); });
    }

    [Test]
    public void UnknownFlagsThemesAndSettingsAreRefused()
    {
        Package();
        string check = Write("check.json", """{"package":"package.json"}""");
        string report = Path.Combine(_folder, "report.json");
        new Report().Save(report);
        var flag = Tool("run", check, "--out", _folder, "--quik");
        var theme = Tool("run", check, "--out", _folder, "--only", "rodes");
        Assert.Multiple(() =>
        {
            Assert.That(flag.Code, Is.EqualTo(2));
            Assert.That(flag.Error, Does.Contain("--quik"));
            Assert.That(theme.Code, Is.EqualTo(2));
            Assert.That(theme.Error, Does.Contain("rodes"));
            Assert.That(Tool("test", report, "--limits", Write("limits.json", """{"limts":[]}""")).Code, Is.EqualTo(2));
            Assert.That(Tool("test", report, "--limits", Write("empty.json", "{}")).Code, Is.EqualTo(2));
            Assert.That(Tool("run", Write("typo.json", """{"package":"package.json","sorces":"x"}"""), "--out", _folder).Code, Is.EqualTo(2));
        });
    }

    [Test, Platform(Exclude = "Win")]
    public void AGameThatNeverFinishesIsStopped()
    {
        var clock = Stopwatch.StartNew();
        Assert.That(() => WorldChecker.Capture(["/bin/sleep", "60"], Write("r.json", "{}"), Path.Combine(_folder, "c"), TimeSpan.FromSeconds(1), pass: false), Throws.InvalidOperationException.With.Message.Contains("1 seconds"));
        Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(20));
    }

    [Test]
    public void PicturesOfTheWrongSizeOrCutShortAreRefused()
    {
        var notes = new List<string>();
        var frame = new ModelRenderer(SyntheticWorld.Create(3).Package()).Top("a", default, 64, 128);
        frame.Save(_folder);
        Assert.That(CaptureFrame.Load(_folder, CaptureRequest.Top("a", default, 64, 256), notes), Is.Null);
        string file = Path.Combine(_folder, "a.class.png");
        File.WriteAllBytes(file, File.ReadAllBytes(file)[..^(int)(new FileInfo(file).Length / 2)]);
        Assert.That(CaptureFrame.Load(_folder, CaptureRequest.Top("a", default, 64, 128), notes), Is.Null);
        Assert.That(notes, Has.Count.EqualTo(2).And.Some.Contains("128 x 128").And.Some.Contains("cut short"));
    }

    [Test]
    public void SetsInDifferentProjectionsAreRefused()
    {
        Package("+proj=tmerc +lat_0=48 +lon_0=-54");
        Write("other.json", """{"format":"world-check-layers","version":1,"projection":"+proj=tmerc +lat_0=10 +lon_0=20","layers":[]}""");
        var config = CheckConfig.Load(Write("check.json", """{"package":"package.json","references":["other.json"]}"""));
        Assert.That(() => config.Open(), Throws.TypeOf<InvalidDataException>().With.Message.Contains("projection"));
    }

    [Test]
    public void DifferentHeightDatumsAreNoted()
    {
        Package();
        File.WriteAllText(Path.Combine(_folder, "package.json"), File.ReadAllText(Path.Combine(_folder, "package.json")).Replace("\"version\":1", "\"version\":1,\"height_datum\":\"CGVD2013\",\"datum\":\"NAD83(CSRS)\""));
        Write("other.json", """{"format":"world-check-layers","version":1,"height_datum":"WGS84 ellipsoid","datum":"WGS84","layers":[]}""");
        var context = CheckConfig.Load(Write("check.json", """{"package":"package.json","references":["other.json"]}""")).Open();
        Assert.That(context.Notes, Has.Some.Contains("CGVD2013").And.Some.Contains("NAD83(CSRS)"));
    }
}
